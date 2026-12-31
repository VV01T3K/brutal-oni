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
            ["buildings"] = Buildings,
            ["power"] = Power,
            ["geysers"] = Geysers,
            ["production"] = Production,
            ["life"] = Life,
            ["inspect"] = Inspect,
            ["lookup"] = Lookup,
            ["codex"] = Codex,
        };

        internal static JToken Run(string method, JObject args)
        {
            if (method == "status") return Status();
            if (!Methods.TryGetValue(method, out Func<JObject, JToken> read))
                throw new BridgeException($"Unknown method '{method}'. Known: status, log, wait, batch, {string.Join(", ", Methods.Keys)}.");
            if (!ColonyReady) throw new BridgeException("No colony is loaded.");

            if (method == "lookup" || method == "codex") return read(args);
            return ApplySince(method, args, read(args), Text(args, "since"));
        }

        private static bool ColonyReady => Game.Instance != null && GameClock.Instance != null && ClusterManager.Instance != null
            && ClusterManager.Instance.activeWorld != null && SaveGame.Instance != null && SpeedControlScreen.Instance != null;

        private static JToken Status()
        {
            var status = new JObject { ["game_build"] = KleiVersion.ChangeList, ["colony_loaded"] = ColonyReady };
            if (!ColonyReady) return status;
            status["colony"] = SaveGame.Instance.BaseName;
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

        // ---- Change tracking (since) ----

        private const int MaxSnapshots = 24;
        private static readonly string[] ArrayIdentityKeys = { "id", "world", "name", "prefab", "title", "circuit" };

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
            if (Snapshots.Count >= MaxSnapshots) Snapshots.RemoveAt(0);
            Snapshots.Add(new Snapshot { Rev = newRev, Key = key, Data = current });

            if (since == null)
            {
                current["rev"] = newRev;
                return current;
            }

            if (previous == null)
                return new JObject { ["rev"] = newRev, ["since_expired"] = true, ["full"] = current };

            JToken diff = DiffTokens(previous.Data, current);
            if (diff == null)
                return new JObject { ["rev"] = newRev, ["unchanged"] = true };
            return new JObject { ["rev"] = newRev, ["unchanged"] = false, ["changed"] = diff };
        }

        private static JToken DiffTokens(JToken prev, JToken curr)
        {
            if (JToken.DeepEquals(prev, curr)) return null;
            if (prev is JObject prevObj && curr is JObject currObj)
            {
                var diff = new JObject();
                var removed = new JArray();
                foreach (JProperty prop in currObj.Properties())
                {
                    if (prop.Name == "rev") continue;
                    JToken oldVal = prevObj[prop.Name];
                    if (oldVal == null) diff[prop.Name] = prop.Value;
                    else
                    {
                        JToken child = DiffTokens(oldVal, prop.Value);
                        if (child != null) diff[prop.Name] = child;
                    }
                }
                foreach (JProperty prop in prevObj.Properties())
                    if (prop.Name != "rev" && currObj[prop.Name] == null) removed.Add(prop.Name);
                if (removed.Count > 0) diff["_removed"] = removed;
                return diff.Count == 0 ? null : diff;
            }
            if (prev is JArray prevArr && curr is JArray currArr)
            {
                if (IsTable(prevArr) && IsTable(currArr)) return DiffRows(prevArr, currArr);
                string idKey = FindArrayIdentityKey(prevArr, currArr);
                if (idKey != null) return DiffKeyedArray(prevArr, currArr, idKey);
            }
            return curr;
        }

        private static bool IsTable(JArray rows) => rows.Count > 0 && rows.All(row => row is JArray);

        /// <summary>Rows that are new or different, and the old version of rows that are gone; or the whole table when that is shorter.</summary>
        private static JToken DiffRows(JArray prev, JArray curr)
        {
            var added = new JArray(curr.Except(prev, JToken.EqualityComparer));
            var gone = new JArray(prev.Except(curr, JToken.EqualityComparer));
            if (added.Count + gone.Count >= curr.Count) return curr;
            return new JObject { ["rows_added"] = added, ["rows_gone"] = gone };
        }

        private static string FindArrayIdentityKey(JArray a, JArray b)
        {
            if (a.Count == 0 && b.Count == 0) return null;
            for (int k = 0; k < ArrayIdentityKeys.Length; k++)
            {
                string key = ArrayIdentityKeys[k];
                if (HasUniqueKey(a, key) && HasUniqueKey(b, key)) return key;
            }
            return null;
        }

        private static bool HasUniqueKey(JArray arr, string key)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < arr.Count; i++)
            {
                if (!(arr[i] is JObject obj)) return false;
                JToken val = obj[key];
                if (val == null || val.Type == JTokenType.Null || val.Type == JTokenType.Object || val.Type == JTokenType.Array) return false;
                if (!seen.Add(val.ToString())) return false;
            }
            return true;
        }

        private static JToken DiffKeyedArray(JArray prevArr, JArray currArr, string idKey)
        {
            var prevById = new Dictionary<string, JObject>(prevArr.Count, StringComparer.Ordinal);
            for (int i = 0; i < prevArr.Count; i++)
            {
                var obj = (JObject)prevArr[i];
                prevById[obj[idKey].ToString()] = obj;
            }
            var changed = new JArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < currArr.Count; i++)
            {
                var currObj = (JObject)currArr[i];
                string idStr = currObj[idKey].ToString();
                seen.Add(idStr);
                if (!prevById.TryGetValue(idStr, out JObject prevObj))
                {
                    changed.Add(currObj);
                    continue;
                }
                if (DiffTokens(prevObj, currObj) is JObject itemDiff)
                {
                    var entry = new JObject { [idKey] = currObj[idKey] };
                    foreach (JProperty prop in itemDiff.Properties()) entry[prop.Name] = prop.Value;
                    changed.Add(entry);
                }
            }
            var removed = new JArray();
            for (int i = 0; i < prevArr.Count; i++)
            {
                var prevObj = (JObject)prevArr[i];
                if (!seen.Contains(prevObj[idKey].ToString())) removed.Add(prevObj[idKey]);
            }
            if (changed.Count == 0 && removed.Count == 0) return null;
            var result = new JObject();
            if (changed.Count > 0) result["changed"] = changed;
            if (removed.Count > 0) result["removed"] = removed;
            return result;
        }
    }
}
