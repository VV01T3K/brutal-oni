using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    /// <summary>
    /// Every method here only reads. Positions are relative to the planetoid: x from its left edge,
    /// y from its bottom. Anything the player cannot see yet is left out or marked as unexplored.
    /// </summary>
    internal static partial class Reads
    {
        private static readonly Dictionary<string, Func<JObject, JToken>> Methods = new Dictionary<string, Func<JObject, JToken>>
        {
            ["overview"] = Overview,
            ["worlds"] = Worlds,
            ["resources"] = Resources,
            ["dupes"] = Dupes,
            ["alerts"] = Alerts,
            ["research"] = ResearchState,
            ["rockets"] = Rockets,
            ["starmap"] = Starmap,
            ["area"] = Area,
            ["plan"] = Plan,
            ["watch"] = Watch,
            ["diagnose"] = Diagnose,
            ["layer"] = Layer,
            ["design"] = Design,
            ["trip"] = Trip,
            ["history"] = History,
            ["runway"] = Runway,
            ["dupe_time"] = DupeTime,
            ["dupe_walking"] = DupeWalking,
            ["dupe_reach"] = DupeReach,
            ["buildings"] = Buildings,
            ["power"] = Power,
            ["geysers"] = Geysers,
            ["production"] = Production,
            ["life"] = Life,
            ["inspect"] = Inspect,
            ["lookup"] = Lookup,
            ["codex"] = Codex,
        };

        /// <summary>Reads that never change, change the rules themselves, or are drawn, so "since" has no use.</summary>
        private static readonly HashSet<string> NoRevisions = new HashSet<string>
        {
            "lookup", "codex", "watch", "layer", "plan", "design", "history", "dupe_walking", "dupe_reach",
        };

        internal static JToken Run(string method, JObject args)
        {
            if (method == "status") return ApplyFields(Status(), args);
            if (!Methods.TryGetValue(method, out Func<JObject, JToken> read))
                throw new BridgeException($"Unknown method '{method}'. Known: status, log, wait, batch, {string.Join(", ", Methods.Keys)}.");
            if (!ColonyReady) throw new BridgeException("No colony is loaded.");

            JToken result = ApplyFields(read(args), args);
            if (NoRevisions.Contains(method)) return result;
            return ApplySince(method, args, result, Text(args, "since"));
        }

        private static bool ColonyReady => Game.Instance != null && GameClock.Instance != null && ClusterManager.Instance != null
            && ClusterManager.Instance.activeWorld != null && SaveGame.Instance != null && SpeedControlScreen.Instance != null;

        private static JToken Status()
        {
            var status = new JObject { ["game_build"] = KleiVersion.ChangeList, ["colony_loaded"] = ColonyReady };
            if (!ColonyReady) return status;
            status["colony"] = SaveGame.Instance.BaseName;
            status["colony_id"] = ColonyId();
            status["cycle"] = GameClock.Instance.GetCycle() + 1;
            status["cycle_percent"] = Num(GameClock.Instance.GetCurrentCycleAsPercentage() * 100f, 0);
            status["paused"] = SpeedControlScreen.Instance.IsPaused;
            status["speed_setting"] = SpeedControlScreen.Instance.GetSpeed() + 1;
            status["spaced_out"] = DlcManager.IsExpansion1Active();
            status["dlcs"] = new JArray(DlcManager.GetActiveDLCIds());
            status["sandbox"] = SaveGame.Instance.sandboxEnabled;
            status["player_is_viewing"] = WorldName(ClusterManager.Instance.activeWorld);
            status["dupes"] = Components.LiveMinionIdentities.Count;
            return status;
        }

        // ---- Shared helpers ----

        private static readonly Regex RichText = new Regex(@"</?(link|color|b|i|u|size|style|sprite|sub|sup|smallcaps|indent|alpha)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static string Clean(string text)
        {
            if (text == null) return null;
            return text.IndexOf('<') < 0 ? text.Trim() : RichText.Replace(text, "").Trim();
        }

        /// <summary>True while stock numbers may be too low after loading. The game never marks an empty world as counted.</summary>
        private static bool StillCounting(WorldContainer world) =>
            world.worldInventory != null && !world.worldInventory.HasValidCount && StockByTag(world.worldInventory).Count > 0;

        private static string TagName(Tag tag) => Clean(tag.ProperName());

        /// <summary>JSON has no infinity or NaN, so those become null. Whole numbers serialize without .0.</summary>
        private static JToken Num(float value, int digits = 1)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return JValue.CreateNull();
            double rounded = Math.Round((double)value, digits);
            if (rounded == 0.0) return new JValue(0L);
            if (rounded == Math.Truncate(rounded) && rounded >= long.MinValue && rounded <= long.MaxValue)
                return new JValue((long)rounded);
            return new JValue(rounded);
        }

        private static JToken Celsius(float kelvin, int digits = 1) => Num(kelvin - 273.15f, digits);

        private static JToken Cycles(float seconds, int digits = 2) => Num(seconds / 600f, digits);

        internal static string Text(JObject args, string key)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return null;
            string text = value.ToString().Trim();
            return text.Length == 0 ? null : text;
        }

        internal static int Int(JObject args, string key, int fallback, int min, int max)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return fallback;
            if (value.Type != JTokenType.Integer) throw new BridgeException($"'{key}' must be a whole number.");
            if (!(((JValue)value).Value is long number) || number < min || number > max) throw new BridgeException($"'{key}' must be from {min} to {max}.");
            return (int)number;
        }

        internal static bool Flag(JObject args, string key)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return false;
            if (value.Type != JTokenType.Boolean) throw new BridgeException($"'{key}' must be true or false.");
            return (bool)value;
        }

        private static bool Has(string text, string query) => text != null && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        private static string WorldName(WorldContainer world) => Clean(world.GetProperName());

        private static List<WorldContainer> KnownWorlds()
        {
            IList<WorldContainer> all = ClusterManager.Instance.WorldContainers;
            var known = new List<WorldContainer>(all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                WorldContainer world = all[i];
                if (world != null && world.IsDiscovered) known.Add(world);
            }
            known.Sort((a, b) => a.id.CompareTo(b.id));
            return known;
        }

        /// <summary>The planetoid named by the 'world' argument (id or name), or null if there is none.</summary>
        private static WorldContainer FindWorld(JObject args)
        {
            string wanted = Text(args, "world");
            if (wanted == null) return null;
            List<WorldContainer> known = KnownWorlds();
            bool byId = int.TryParse(wanted, out int id);
            WorldContainer match = null;
            int count = 0;
            for (int i = 0; i < known.Count; i++)
            {
                WorldContainer w = known[i];
                if (byId ? w.id == id : string.Equals(WorldName(w), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    match = w;
                    count++;
                }
            }
            if (count == 1) return match;
            string choices = string.Join(", ", known.Select(w => $"{w.id} = {WorldName(w)}"));
            throw new BridgeException($"{(count == 0 ? "No" : "More than one")} known world matches '{wanted}'. Worlds: {choices}.");
        }

        private static List<WorldContainer> WantedWorlds(JObject args)
        {
            WorldContainer world = FindWorld(args);
            return world == null ? KnownWorlds() : new List<WorldContainer> { world };
        }

        /// <summary>The registered items of a world. GetItems alone would add an empty entry to the game's registry.</summary>
        private static List<T> ItemsOn<T>(Components.CmpsByWorld<T> registry, int worldId) =>
            registry.GetWorldsIds().Contains(worldId) ? registry.GetItems(worldId) : new List<T>();

        private static void PutPosition(JObject into, WorldContainer world, int cell)
        {
            Grid.CellToXY(cell, out int x, out int y);
            into["x"] = x - world.WorldOffset.x;
            into["y"] = y - world.WorldOffset.y;
        }

        private static JArray StatusItems(GameObject go)
        {
            var names = new JArray();
            StatusItemGroup group = go.TryGetComponent(out KSelectable selectable) ? selectable.GetStatusItemGroup() : null;
            if (group == null) return names;
            foreach (StatusItemGroup.Entry entry in group) names.Add(Clean(entry.GetName()));
            return names;
        }

        private static bool HasProblem(GameObject go)
        {
            StatusItemGroup group = go.TryGetComponent(out KSelectable selectable) ? selectable.GetStatusItemGroup() : null;
            if (group == null) return false;
            foreach (StatusItemGroup.Entry entry in group)
                if (IsProblemStatus(entry.item.notificationType)) return true;
            return false;
        }

        private static bool IsProblemStatus(NotificationType type) =>
            type == NotificationType.Bad || type == NotificationType.BadMinor || type == NotificationType.DuplicantThreatening;

        // ---- Field projection (fields) ----

        internal static JToken ApplyFields(JToken data, JObject args)
        {
            HashSet<string> fields = ParseFields(args);
            if (fields == null || data == null) return data;
            JToken projected = ProjectToken(data, fields);
            var absent = new HashSet<string>(fields, StringComparer.Ordinal);
            RemovePresent(data, absent);
            if (absent.Count == 0) return projected;
            if (projected is JArray list) projected = new JObject { ["list"] = list };
            projected["fields_absent"] = $"{string.Join(", ", absent)}: no such field here, or left out because it is normal or empty. Fields differ per read; read once without 'fields' to see them.";
            return projected;
        }

        private static void RemovePresent(JToken token, HashSet<string> absent)
        {
            if (token is JArray list)
            {
                foreach (JToken item in list) RemovePresent(item, absent);
            }
            else if (token is JObject obj)
            {
                foreach (JProperty prop in obj.Properties())
                {
                    absent.Remove(prop.Name);
                    if (prop.Name == "cols" && prop.Value is JArray cols) foreach (JToken col in cols) absent.Remove(col.ToString());
                    else RemovePresent(prop.Value, absent);
                }
            }
        }

        /// <summary>What says that an answer is incomplete or how to read it stays, whichever fields are asked for.</summary>
        private static readonly HashSet<string> AlwaysKept = new HashSet<string>(StringComparer.Ordinal)
        {
            "still_counting", "total", "shown", "matching", "omitted", "normal_omitted", "truncated", "truncated_note", "hint", "note",
            "format", "layout", "statuses", "each_total", "each_shown", "objects_total", "objects_shown", "more_types", "more_notifications",
        };

        private static HashSet<string> ParseFields(JObject args)
        {
            JToken raw = args?["fields"];
            if (raw == null || raw.Type == JTokenType.Null) return null;
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (raw.Type == JTokenType.String)
            {
                string[] parts = ((string)raw).Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    string name = parts[i].Trim();
                    if (name.Length > 0) set.Add(name);
                }
            }
            else if (raw is JArray arr)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i].Type != JTokenType.String)
                        throw new BridgeException("'fields' entries must be field names.");
                    string name = ((string)arr[i]).Trim();
                    if (name.Length > 0) set.Add(name);
                }
            }
            else
            {
                throw new BridgeException("'fields' must be a list of field names or comma-separated text.");
            }
            if (set.Count == 0) throw new BridgeException("'fields' must name at least one field.");
            return set;
        }

        private static JToken ProjectToken(JToken token, HashSet<string> fields)
        {
            if (token is JArray arr)
            {
                var projected = new JArray();
                for (int i = 0; i < arr.Count; i++) projected.Add(ProjectToken(arr[i], fields));
                return projected;
            }
            if (!(token is JObject obj)) return token;

            if (IsColsRowsTable(obj, out JArray cols, out JArray rows))
            {
                var keepIdx = new List<int>(cols.Count);
                var newCols = new JArray();
                for (int i = 0; i < cols.Count; i++)
                {
                    string col = (string)cols[i];
                    if (fields.Contains(col)) { keepIdx.Add(i); newCols.Add(col); }
                }
                var newRows = new JArray();
                if (keepIdx.Count > 0)
                {
                    for (int r = 0; r < rows.Count; r++)
                    {
                        var row = (JArray)rows[r];
                        var newRow = new JArray();
                        for (int k = 0; k < keepIdx.Count; k++)
                        {
                            int idx = keepIdx[k];
                            newRow.Add(idx < row.Count ? row[idx] : JValue.CreateNull());
                        }
                        newRows.Add(newRow);
                    }
                }
                var tableOut = new JObject();
                foreach (JProperty prop in obj.Properties())
                {
                    if (prop.Name == "cols") tableOut["cols"] = newCols;
                    else if (prop.Name == "rows") tableOut["rows"] = newRows;
                    else if (fields.Contains(prop.Name) || AlwaysKept.Contains(prop.Name) || (prop.Name == "worlds" && fields.Contains("w")))
                        tableOut[prop.Name] = prop.Value;
                }
                return tableOut;
            }

            bool anyMatch = false;
            foreach (JProperty prop in obj.Properties())
            {
                if (fields.Contains(prop.Name)) { anyMatch = true; break; }
            }
            if (anyMatch)
            {
                var filtered = new JObject();
                foreach (JProperty prop in obj.Properties())
                    if (fields.Contains(prop.Name) || AlwaysKept.Contains(prop.Name)) filtered[prop.Name] = prop.Value;
                return filtered;
            }

            // Wrapper object (e.g. {dupes:[...]}, {worlds:[...]}, {from,places:[...]}) — project nested lists/tables.
            var wrapped = new JObject();
            foreach (JProperty prop in obj.Properties())
            {
                if (AlwaysKept.Contains(prop.Name)) wrapped[prop.Name] = prop.Value;
                else if (prop.Value is JArray childArr)
                {
                    if (childArr.Count > 0 && childArr[0] is JObject)
                        wrapped[prop.Name] = ProjectToken(childArr, fields);
                }
                else if (prop.Value is JObject childObj)
                {
                    if (IsColsRowsTable(childObj, out _, out _))
                        wrapped[prop.Name] = ProjectToken(childObj, fields);
                    else if (prop.Name == "worlds" && fields.Contains("w"))
                        wrapped[prop.Name] = childObj;
                }
            }
            return wrapped.Count > 0 ? wrapped : new JObject();
        }

        // ---- Change tracking (since) ----

        private const int MaxSnapshots = 24;
        private static readonly string[] ArrayIdentityKeys = { "id", "world", "name", "prefab", "title", "circuit", "hex", "kind", "what" };
        private static readonly (string a, string b)[] CompositeIdentityKeys = { ("title", "type"), ("world", "what") };
        private static readonly string[] TableSingleKeys = { "id", "name", "prefab", "title", "circuit", "hex" };
        private static readonly string[][] TableCompositeKeys =
        {
            new[] { "w", "id" },
            new[] { "w", "prefab" },
            new[] { "w", "name" },
            new[] { "w", "prefab", "problem" },
        };

        private sealed class Snapshot
        {
            internal string Rev;
            internal string Key;
            internal JToken Data;
        }

        private static Game _snapshotGame;
        /// <summary>Part of every 'rev' and 'seq', so one from before a game restart is recognised as old.</summary>
        internal static readonly string Launch = Guid.NewGuid().ToString("N").Substring(0, 6);
        private static int _lastRev;
        private static readonly List<Snapshot> Snapshots = new List<Snapshot>(MaxSnapshots);

        private static string SnapshotKey(string method, JObject args)
        {
            if (args == null || args.Count == 0) return method;
            var parts = new List<string>(args.Count);
            foreach (JProperty prop in args.Properties())
            {
                if (prop.Name == "since" || prop.Value.Type == JTokenType.Null) continue;
                parts.Add($"{prop.Name}={prop.Value.ToString(Newtonsoft.Json.Formatting.None)}");
            }
            if (parts.Count == 0) return method;
            parts.Sort(StringComparer.Ordinal);
            return method + "|" + string.Join("&", parts);
        }

        private static JToken ApplySince(string method, JObject args, JToken current, string since)
        {
            if (!ReferenceEquals(_snapshotGame, Game.Instance))
            {
                _snapshotGame = Game.Instance;
                Snapshots.Clear();
            }

            if (current is JArray list) current = new JObject { ["list"] = list };
            string key = SnapshotKey(method, args);
            Snapshot previous = null;
            if (since != null)
                for (int i = Snapshots.Count - 1; i >= 0; i--)
                    if (Snapshots[i].Rev == since && Snapshots[i].Key == key) { previous = Snapshots[i]; break; }

            string newRev = $"{Launch}-{++_lastRev}";

            if (since == null)
            {
                StoreSnapshot(newRev, key, current);
                current["rev"] = newRev;
                return current;
            }

            if (previous == null)
            {
                StoreSnapshot(newRev, key, current);
                return new JObject { ["rev"] = newRev, ["since_expired"] = true, ["full"] = current };
            }

            JToken diff = DiffTokens(previous.Data, current, null, out JToken effective);
            // Store the effective state (what the caller now has), so ignored small drift
            // still accumulates against the value the caller last received.
            StoreSnapshot(newRev, key, diff == null ? previous.Data : effective);
            if (diff == null)
                return new JObject { ["rev"] = newRev, ["unchanged"] = true };
            return new JObject { ["rev"] = newRev, ["changed"] = diff };
        }

        private static void StoreSnapshot(string rev, string key, JToken data)
        {
            if (Snapshots.Count >= MaxSnapshots) Snapshots.RemoveAt(0);
            Snapshots.Add(new Snapshot { Rev = rev, Key = key, Data = data });
        }

        private static JToken DiffTokens(JToken prev, JToken curr, string fieldName, out JToken effective)
        {
            if (JToken.DeepEquals(prev, curr))
            {
                effective = prev;
                return null;
            }
            if (IsNumber(prev) && IsNumber(curr) && ShouldIgnoreDrift(fieldName, (double)prev, (double)curr))
            {
                effective = prev;
                return null;
            }
            if (prev is JObject prevObj && curr is JObject currObj)
            {
                if (TryDiffTable(prevObj, currObj, out JToken tableDiff, out JToken tableEffective))
                {
                    effective = tableEffective;
                    return tableDiff;
                }
                var diff = new JObject();
                var effObj = new JObject();
                var removed = new JArray();
                foreach (JProperty prop in currObj.Properties())
                {
                    if (prop.Name == "rev") continue;
                    JToken oldVal = prevObj[prop.Name];
                    if (oldVal == null)
                    {
                        diff[prop.Name] = prop.Value;
                        effObj[prop.Name] = prop.Value;
                    }
                    else
                    {
                        JToken child = DiffTokens(oldVal, prop.Value, prop.Name, out JToken childEff);
                        effObj[prop.Name] = childEff;
                        if (child != null) diff[prop.Name] = child;
                    }
                }
                foreach (JProperty prop in prevObj.Properties())
                    if (prop.Name != "rev" && currObj[prop.Name] == null) removed.Add(prop.Name);
                if (removed.Count > 0) diff["_removed"] = removed;
                effective = diff.Count == 0 ? prev : effObj;
                return diff.Count == 0 ? null : diff;
            }
            if (prev is JArray prevArr && curr is JArray currArr)
            {
                if (IsTable(prevArr) && IsTable(currArr))
                {
                    effective = curr;
                    return DiffRows(prevArr, currArr);
                }
                if (fieldName == "about" && IsStringArray(prevArr) && IsStringArray(currArr))
                {
                    effective = curr;
                    return DiffStringArray(prevArr, currArr);
                }
                string idKey = FindArrayIdentityKey(prevArr, currArr);
                if (idKey != null) return DiffKeyedArray(prevArr, currArr, idKey, null, out effective);
                if (FindCompositeIdentityKey(prevArr, currArr, out string keyA, out string keyB))
                    return DiffKeyedArray(prevArr, currArr, keyA, keyB, out effective);
            }
            effective = curr;
            return curr;
        }

        private static bool IsNumber(JToken token) =>
            token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float);

        /// <summary>
        /// Suppresses small continuous numeric drift when values are safely away from danger thresholds.
        /// Never suppresses a change that enters, leaves, or occurs inside a danger zone.
        /// </summary>
        private static bool ShouldIgnoreDrift(string field, double prev, double curr)
        {
            if (field == null) return false;
            double delta = Math.Abs(curr - prev);
            switch (field)
            {
                case "cycle_pct":
                case "cycle_percent":
                    return curr >= prev && delta < 5.0;
                case "kcal":
                    return prev >= 1500.0 && curr >= 1500.0 && delta < Math.Max(100.0, 0.02 * Math.Abs(prev));
                case "food_kcal":
                case "today_net":
                case "yesterday_net":
                case "today_net_kcal":
                case "yesterday_net_kcal":
                    if ((prev < 0.0) != (curr < 0.0)) return false;
                    if (field == "food_kcal" && (prev < 2000.0 || curr < 2000.0)) return false;
                    return delta < Math.Max(200.0, 0.02 * Math.Abs(prev));
                case "cycles_left":
                    return prev >= 5.0 && curr >= 5.0 && delta < 1.0;
                case "today_net_kg":
                case "yesterday_net_kg":
                    if ((prev < 0.0) != (curr < 0.0)) return false;
                    return delta < Math.Max(2.0, 0.05 * Math.Abs(prev));
                case "breathability_pct":
                case "breathability_percent":
                    return prev >= 80.0 && curr >= 80.0 && delta < 5.0;
                case "hp_pct":
                case "health_percent":
                    return prev >= 70.0 && curr >= 70.0 && delta < 5.0;
                case "stress_pct":
                case "stress_percent":
                    return prev < 50.0 && curr < 50.0 && delta < 5.0;
                case "breath_pct":
                case "breath_percent":
                    return prev >= 60.0 && curr >= 60.0 && delta < 5.0;
                case "stamina_pct":
                case "stamina_percent":
                    return prev >= 20.0 && curr >= 20.0 && delta < 5.0;
                case "bionic_o2_pct":
                case "bionic_oxygen_percent":
                    return prev >= 35.0 && curr >= 35.0 && delta < 5.0;
                case "bionic_bat_pct":
                case "bionic_battery_percent":
                    return prev >= 30.0 && curr >= 30.0 && delta < 5.0;
                case "radiation":
                    return prev < 80.0 && curr < 80.0 && delta < 10.0;
                case "kg":
                    return prev >= 50.0 && curr >= 50.0 && delta < Math.Max(5.0, 0.02 * Math.Abs(prev));
                case "battery_kj":
                case "bat_kj":
                    return prev >= 10.0 && curr >= 10.0 && delta < Math.Max(5.0, 0.05 * Math.Abs(prev));
                case "sun_lux":
                case "sunlight_lux_now":
                    if ((prev == 0.0) != (curr == 0.0)) return false;
                    return delta < Math.Max(2000.0, 0.15 * Math.Abs(prev));
                case "c":
                case "temperature_c":
                    return prev > 0.0 && curr > 0.0 && prev < 65.0 && curr < 65.0 && delta < 2.0;
                default:
                    return false;
            }
        }

        private static bool IsColsRowsTable(JObject obj, out JArray cols, out JArray rows)
        {
            cols = obj["cols"] as JArray;
            rows = obj["rows"] as JArray;
            if (cols == null || rows == null || cols.Count == 0) return false;
            for (int i = 0; i < cols.Count; i++)
                if (cols[i].Type != JTokenType.String) return false;
            for (int i = 0; i < rows.Count; i++)
                if (!(rows[i] is JArray)) return false;
            return true;
        }

        /// <summary>
        /// Diffs {cols, rows} tables by key column(s) when a unique key exists, emitting only
        /// key + changed columns per updated row instead of full old+new rows.
        /// </summary>
        private static bool TryDiffTable(JObject prevObj, JObject currObj, out JToken diff, out JToken effective)
        {
            diff = null;
            effective = currObj;
            if (!IsColsRowsTable(prevObj, out JArray prevCols, out JArray prevRows)
                || !IsColsRowsTable(currObj, out JArray currCols, out JArray currRows)
                || !JToken.DeepEquals(prevCols, currCols))
                return false;

            int[] keyIdx = FindTableKeyColumns(prevCols, prevRows, currRows);
            if (keyIdx == null) return false;

            var colNames = new string[currCols.Count];
            for (int c = 0; c < currCols.Count; c++) colNames[c] = (string)currCols[c];
            var isKeyCol = new bool[colNames.Length];
            for (int k = 0; k < keyIdx.Length; k++) isKeyCol[keyIdx[k]] = true;

            var prevByKey = new Dictionary<string, JArray>(prevRows.Count, StringComparer.Ordinal);
            for (int i = 0; i < prevRows.Count; i++)
            {
                var row = (JArray)prevRows[i];
                prevByKey[RowKey(row, keyIdx)] = row;
            }

            var changed = new JArray();
            var effRows = new JArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < currRows.Count; i++)
            {
                var currRow = (JArray)currRows[i];
                string rowKey = RowKey(currRow, keyIdx);
                seen.Add(rowKey);
                if (!prevByKey.TryGetValue(rowKey, out JArray prevRow))
                {
                    var addedObj = new JObject();
                    for (int c = 0; c < colNames.Length && c < currRow.Count; c++)
                        if (currRow[c].Type != JTokenType.Null) addedObj[colNames[c]] = currRow[c];
                    changed.Add(addedObj);
                    effRows.Add(currRow);
                    continue;
                }

                JObject rowDiff = null;
                var effRow = new JArray();
                int maxCols = Math.Max(prevRow.Count, currRow.Count);
                for (int c = 0; c < maxCols && c < colNames.Length; c++)
                {
                    JToken oldCell = c < prevRow.Count ? prevRow[c] : null;
                    JToken newCell = c < currRow.Count ? currRow[c] : null;
                    if (isKeyCol[c])
                    {
                        effRow.Add(newCell ?? JValue.CreateNull());
                        continue;
                    }
                    if (oldCell == null && newCell == null) continue;
                    if (oldCell == null || oldCell.Type == JTokenType.Null)
                    {
                        if (newCell != null && newCell.Type != JTokenType.Null)
                        {
                            rowDiff ??= NewTableKeyObject(currRow, colNames, keyIdx);
                            rowDiff[colNames[c]] = newCell;
                        }
                        if (c < currRow.Count) effRow.Add(newCell);
                    }
                    else if (newCell == null || newCell.Type == JTokenType.Null)
                    {
                        rowDiff ??= NewTableKeyObject(currRow, colNames, keyIdx);
                        rowDiff[colNames[c]] = JValue.CreateNull();
                        if (c < currRow.Count) effRow.Add(newCell);
                    }
                    else
                    {
                        JToken cellDiff = DiffTokens(oldCell, newCell, colNames[c], out JToken cellEff);
                        effRow.Add(cellEff);
                        if (cellDiff != null)
                        {
                            rowDiff ??= NewTableKeyObject(currRow, colNames, keyIdx);
                            rowDiff[colNames[c]] = cellDiff;
                        }
                    }
                }

                if (rowDiff != null)
                {
                    changed.Add(rowDiff);
                    effRows.Add(effRow);
                }
                else
                {
                    effRows.Add(prevRow);
                }
            }

            var removed = new JArray();
            for (int i = 0; i < prevRows.Count; i++)
            {
                var prevRow = (JArray)prevRows[i];
                if (seen.Contains(RowKey(prevRow, keyIdx))) continue;
                if (keyIdx.Length == 1) removed.Add(prevRow[keyIdx[0]]);
                else removed.Add(NewTableKeyObject(prevRow, colNames, keyIdx));
            }

            // Also diff any sibling properties on the table wrapper (e.g. worlds, omitted, total).
            var result = new JObject();
            var effObj = new JObject();
            var removedProps = new JArray();
            foreach (JProperty prop in currObj.Properties())
            {
                if (prop.Name == "rev") continue;
                if (prop.Name == "cols") { effObj["cols"] = currCols; continue; }
                if (prop.Name == "rows") { effObj["rows"] = effRows; continue; }
                JToken oldVal = prevObj[prop.Name];
                if (oldVal == null) { result[prop.Name] = prop.Value; effObj[prop.Name] = prop.Value; }
                else
                {
                    JToken child = DiffTokens(oldVal, prop.Value, prop.Name, out JToken childEff);
                    effObj[prop.Name] = childEff;
                    if (child != null) result[prop.Name] = child;
                }
            }
            foreach (JProperty prop in prevObj.Properties())
                if (prop.Name != "rev" && prop.Name != "cols" && prop.Name != "rows" && currObj[prop.Name] == null)
                    removedProps.Add(prop.Name);
            if (removedProps.Count > 0) result["_removed"] = removedProps;
            if (changed.Count > 0) result["changed"] = changed;
            if (removed.Count > 0) result["removed"] = removed;

            effective = result.Count == 0 ? prevObj : effObj;
            diff = result.Count == 0 ? null : result;
            return true;
        }

        private static JObject NewTableKeyObject(JArray row, string[] colNames, int[] keyIdx)
        {
            var obj = new JObject();
            for (int k = 0; k < keyIdx.Length; k++) obj[colNames[keyIdx[k]]] = row[keyIdx[k]];
            return obj;
        }

        private static int[] FindTableKeyColumns(JArray cols, JArray prevRows, JArray currRows)
        {
            if (prevRows.Count == 0 && currRows.Count == 0) return null;
            var colIndex = new Dictionary<string, int>(cols.Count, StringComparer.Ordinal);
            for (int i = 0; i < cols.Count; i++) colIndex[(string)cols[i]] = i;

            for (int k = 0; k < TableSingleKeys.Length; k++)
            {
                if (colIndex.TryGetValue(TableSingleKeys[k], out int idx))
                {
                    var cand = new[] { idx };
                    if (HasUniqueRowKey(prevRows, cand) && HasUniqueRowKey(currRows, cand)) return cand;
                }
            }
            for (int k = 0; k < TableCompositeKeys.Length; k++)
            {
                string[] names = TableCompositeKeys[k];
                var cand = new int[names.Length];
                bool allPresent = true;
                for (int j = 0; j < names.Length; j++)
                {
                    if (!colIndex.TryGetValue(names[j], out cand[j])) { allPresent = false; break; }
                }
                if (allPresent && HasUniqueRowKey(prevRows, cand) && HasUniqueRowKey(currRows, cand)) return cand;
            }
            return null;
        }

        private static bool HasUniqueRowKey(JArray rows, int[] keyIdx)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                var row = (JArray)rows[i];
                for (int k = 0; k < keyIdx.Length; k++)
                {
                    int idx = keyIdx[k];
                    if (idx >= row.Count) return false;
                    JToken val = row[idx];
                    if (val == null || val.Type == JTokenType.Null || val.Type == JTokenType.Object || val.Type == JTokenType.Array) return false;
                }
                if (!seen.Add(RowKey(row, keyIdx))) return false;
            }
            return true;
        }

        private static string RowKey(JArray row, int[] keyIdx)
        {
            if (keyIdx.Length == 1) return row[keyIdx[0]].ToString();
            var parts = new string[keyIdx.Length];
            for (int k = 0; k < keyIdx.Length; k++) parts[k] = row[keyIdx[k]].ToString();
            return string.Join("\0", parts);
        }

        private static bool IsTable(JArray rows) => rows.Count > 0 && rows.All(row => row is JArray);

        private static bool IsStringArray(JArray arr) =>
            arr.Count > 0 && arr.All(item => item.Type == JTokenType.String);

        /// <summary>For a list whose order means nothing. When it changes by a few items, emit {added, removed} instead of resending the whole list.</summary>
        private static JToken DiffStringArray(JArray prev, JArray curr)
        {
            var prevSet = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < prev.Count; i++) prevSet.Add((string)prev[i]);
            var currSet = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < curr.Count; i++) currSet.Add((string)curr[i]);

            var added = new JArray();
            for (int i = 0; i < curr.Count; i++)
            {
                string s = (string)curr[i];
                if (!prevSet.Contains(s)) added.Add(s);
            }
            var removed = new JArray();
            for (int i = 0; i < prev.Count; i++)
            {
                string s = (string)prev[i];
                if (!currSet.Contains(s)) removed.Add(s);
            }

            if (added.Count == 0 && removed.Count == 0) return curr;
            if (curr.Count < 3 || added.Count + removed.Count >= curr.Count) return curr;
            var diff = new JObject();
            if (added.Count > 0) diff["added"] = added;
            if (removed.Count > 0) diff["removed"] = removed;
            return diff;
        }

        /// <summary>Rows that are new or different, and the old version of rows that are gone; or the whole table when that is shorter.</summary>
        private static JToken DiffRows(JArray prev, JArray curr)
        {
            var added = new JArray(curr.Except(prev, JToken.EqualityComparer));
            var gone = new JArray(prev.Except(curr, JToken.EqualityComparer));
            if (added.Count + gone.Count >= curr.Count) return curr;
            var result = new JObject();
            if (added.Count > 0) result["rows_added"] = added;
            if (gone.Count > 0) result["rows_gone"] = gone;
            return result;
        }

        private static string FindArrayIdentityKey(JArray a, JArray b)
        {
            if (a.Count == 0 && b.Count == 0) return null;
            for (int k = 0; k < ArrayIdentityKeys.Length; k++)
            {
                string key = ArrayIdentityKeys[k];
                if (HasUniqueKey(a, key, null) && HasUniqueKey(b, key, null)) return key;
            }
            return null;
        }

        private static bool FindCompositeIdentityKey(JArray a, JArray b, out string keyA, out string keyB)
        {
            keyA = keyB = null;
            if (a.Count == 0 && b.Count == 0) return false;
            for (int k = 0; k < CompositeIdentityKeys.Length; k++)
            {
                (string ca, string cb) = CompositeIdentityKeys[k];
                if (HasUniqueKey(a, ca, cb) && HasUniqueKey(b, ca, cb))
                {
                    keyA = ca;
                    keyB = cb;
                    return true;
                }
            }
            return false;
        }

        private static bool HasUniqueKey(JArray arr, string keyA, string keyB)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < arr.Count; i++)
            {
                if (!(arr[i] is JObject obj)) return false;
                JToken valA = obj[keyA];
                if (valA == null || valA.Type == JTokenType.Null || valA.Type == JTokenType.Object || valA.Type == JTokenType.Array) return false;
                string composite = valA.ToString();
                if (keyB != null)
                {
                    JToken valB = obj[keyB];
                    if (valB == null || valB.Type == JTokenType.Null || valB.Type == JTokenType.Object || valB.Type == JTokenType.Array) return false;
                    composite += "\0" + valB.ToString();
                }
                if (!seen.Add(composite)) return false;
            }
            return true;
        }

        private static string ItemKey(JObject obj, string keyA, string keyB) =>
            keyB == null ? obj[keyA].ToString() : obj[keyA].ToString() + "\0" + obj[keyB].ToString();

        private static JToken DiffKeyedArray(JArray prevArr, JArray currArr, string keyA, string keyB, out JToken effective)
        {
            var prevById = new Dictionary<string, JObject>(prevArr.Count, StringComparer.Ordinal);
            for (int i = 0; i < prevArr.Count; i++)
            {
                var obj = (JObject)prevArr[i];
                prevById[ItemKey(obj, keyA, keyB)] = obj;
            }
            var changed = new JArray();
            var effArr = new JArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < currArr.Count; i++)
            {
                var currObj = (JObject)currArr[i];
                string idStr = ItemKey(currObj, keyA, keyB);
                seen.Add(idStr);
                if (!prevById.TryGetValue(idStr, out JObject prevObj))
                {
                    changed.Add(currObj);
                    effArr.Add(currObj);
                    continue;
                }
                if (DiffTokens(prevObj, currObj, null, out JToken itemEff) is JObject itemDiff)
                {
                    var entry = new JObject { [keyA] = currObj[keyA] };
                    if (keyB != null) entry[keyB] = currObj[keyB];
                    foreach (JProperty prop in itemDiff.Properties()) entry[prop.Name] = prop.Value;
                    changed.Add(entry);
                    effArr.Add(itemEff);
                }
                else
                {
                    effArr.Add(prevObj);
                }
            }
            var removed = new JArray();
            for (int i = 0; i < prevArr.Count; i++)
            {
                var prevObj = (JObject)prevArr[i];
                if (seen.Contains(ItemKey(prevObj, keyA, keyB))) continue;
                if (keyB == null) removed.Add(prevObj[keyA]);
                else removed.Add(new JObject { [keyA] = prevObj[keyA], [keyB] = prevObj[keyB] });
            }
            if (changed.Count == 0 && removed.Count == 0)
            {
                effective = prevArr;
                return null;
            }
            effective = effArr;
            var result = new JObject();
            if (changed.Count > 0) result["changed"] = changed;
            if (removed.Count > 0) result["removed"] = removed;
            return result;
        }
    }
}
