using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private static readonly string[] ObjectCols = { "id", "prefab", "x", "y", "mat", "c", "state", "size", "rot", "pri", "status" };
        private static readonly string[] ObjectWorldCols = { "id", "prefab", "w", "x", "y", "mat", "c", "state", "size", "rot", "pri", "status" };

        // ---- Compact formatting helpers shared with InspectReads and KnowledgeReads ----

        private static string CollapseSpace(string text)
        {
            string cleaned = Clean(text);
            if (string.IsNullOrEmpty(cleaned)) return cleaned;
            var sb = new StringBuilder(cleaned.Length);
            bool inSpace = false;
            for (int i = 0; i < cleaned.Length; i++)
            {
                char ch = cleaned[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (!inSpace) { sb.Append(' '); inSpace = true; }
                }
                else
                {
                    sb.Append(ch);
                    inSpace = false;
                }
            }
            return sb.ToString();
        }

        private static void TrimTrailingNulls(JArray row)
        {
            while (row.Count > 0 && row[row.Count - 1].Type == JTokenType.Null)
                row.RemoveAt(row.Count - 1);
        }

        private static JObject MakeTable(string[] cols, JArray rows) => new JObject
        {
            ["cols"] = new JArray(cols),
            ["rows"] = rows,
        };

        private static void StatusInfo(GameObject go, out string statusText, out bool hasProblem, out string problemText)
        {
            statusText = null;
            hasProblem = false;
            problemText = null;
            if (!go.TryGetComponent(out KSelectable selectable)) return;
            StatusItemGroup group = selectable.GetStatusItemGroup();
            if (group == null) return;
            StringBuilder all = null;
            StringBuilder bad = null;
            foreach (StatusItemGroup.Entry entry in group)
            {
                string name = CollapseSpace(entry.GetName());
                if (string.IsNullOrEmpty(name)) continue;
                if (all == null) all = new StringBuilder(name);
                else { all.Append("; "); all.Append(name); }

                NotificationType kind = entry.item.notificationType;
                if (kind == NotificationType.Bad || kind == NotificationType.BadMinor || kind == NotificationType.DuplicantThreatening)
                {
                    hasProblem = true;
                    if (bad == null) bad = new StringBuilder(name);
                    else { bad.Append("; "); bad.Append(name); }
                }
            }
            if (all != null) statusText = all.ToString();
            if (bad != null) problemText = bad.ToString();
        }

        private static string CompressCoords(List<(int x, int y)> pts, int maxSegments = int.MaxValue)
        {
            if (pts == null || pts.Count == 0) return "";
            var remaining = new HashSet<(int x, int y)>(pts);
            var ordered = new List<(int x, int y)>(remaining);
            ordered.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));

            var sb = new StringBuilder(pts.Count * 4);
            int emitted = 0;
            int remainingCount = remaining.Count;
            for (int i = 0; i < ordered.Count; i++)
            {
                (int x, int y) = ordered[i];
                if (!remaining.Contains((x, y))) continue;
                if (emitted >= maxSegments)
                {
                    sb.Append(" ... (+").Append(remainingCount).Append(" more)");
                    break;
                }
                int hx = x;
                while (remaining.Contains((hx + 1, y))) hx++;
                int vy = y;
                while (remaining.Contains((x, vy + 1))) vy++;

                if (emitted > 0) sb.Append(' ');
                if (hx - x >= vy - y && hx > x)
                {
                    for (int cx = x; cx <= hx; cx++) { remaining.Remove((cx, y)); remainingCount--; }
                    sb.Append(x).Append('-').Append(hx).Append(',').Append(y);
                }
                else if (vy > y)
                {
                    for (int cy = y; cy <= vy; cy++) { remaining.Remove((x, cy)); remainingCount--; }
                    sb.Append(x).Append(',').Append(y).Append('-').Append(vy);
                }
                else
                {
                    remaining.Remove((x, y));
                    remainingCount--;
                    sb.Append(x).Append(',').Append(y);
                }
                emitted++;
            }
            return sb.ToString();
        }

        private static JArray ObjectRow(GameObject go, WorldContainer world, bool includeWorld, bool hasPrecomputedStatus = false, string precomputedStatus = null)
        {
            KPrefabID kpid = go.GetComponent<KPrefabID>();
            int cell = Grid.PosToCell(go);
            Grid.CellToXY(cell, out int gx, out int gy);

            string size = null;
            string rot = null;
            string state = null;
            if (go.TryGetComponent(out Building building))
            {
                if (building.Def.WidthInCells > 1 || building.Def.HeightInCells > 1)
                    size = $"{building.Def.WidthInCells}x{building.Def.HeightInCells}";
                if (building.Orientation != Orientation.Neutral)
                    rot = building.Orientation.ToString();
                if (building is BuildingUnderConstruction)
                    state = "build";
            }
            if (state == null && go.TryGetComponent(out BuildingEnabledButton button) && !button.IsEnabled)
                state = "disabled";
            if (state == null && go.TryGetComponent(out Operational operational))
                state = !operational.IsOperational ? "off" : operational.IsActive ? "on" : "idle";

            string mat = null;
            JToken temp = JValue.CreateNull();
            if (go.TryGetComponent(out PrimaryElement material))
            {
                mat = material.ElementID.ToString();
                temp = Celsius(material.Temperature, 0);
            }

            JToken pri = JValue.CreateNull();
            if (go.TryGetComponent(out Prioritizable prioritizable) && prioritizable.IsPrioritizable())
            {
                int pv = prioritizable.GetMasterPriority().priority_value;
                if (pv != 5) pri = pv;
            }

            string status = hasPrecomputedStatus ? precomputedStatus : null;
            if (!hasPrecomputedStatus)
                StatusInfo(go, out status, out _, out _);

            var row = new JArray { kpid != null ? kpid.InstanceID : 0, kpid != null ? kpid.PrefabTag.Name : go.name };
            if (includeWorld) row.Add(world.id);
            row.Add(gx - world.WorldOffset.x);
            row.Add(gy - world.WorldOffset.y);
            row.Add(mat);
            row.Add(temp);
            row.Add(state);
            row.Add(size);
            row.Add(rot);
            row.Add(pri);
            row.Add(string.IsNullOrEmpty(status) ? JValue.CreateNull() : (JToken)status);
            TrimTrailingNulls(row);
            return row;
        }

        private static JObject DescribeObject(GameObject go, WorldContainer world)
        {
            KPrefabID kpid = go.GetComponent<KPrefabID>();
            var item = new JObject
            {
                ["id"] = kpid != null ? kpid.InstanceID : 0,
                ["prefab"] = kpid != null ? kpid.PrefabTag.Name : go.name,
                ["name"] = Clean(go.GetProperName()),
            };
            PutPosition(item, world, Grid.PosToCell(go));
            if (go.TryGetComponent(out Building building))
            {
                if (building.Def.WidthInCells > 1 || building.Def.HeightInCells > 1) item["size"] = $"{building.Def.WidthInCells}x{building.Def.HeightInCells}";
                if (building.Orientation != Orientation.Neutral) item["orientation"] = building.Orientation.ToString();
                if (building is BuildingUnderConstruction) item["under_construction"] = true;
            }
            if (go.TryGetComponent(out PrimaryElement material))
            {
                item["material"] = material.ElementID.ToString();
                item["temperature_c"] = Celsius(material.Temperature);
            }
            if (go.TryGetComponent(out Operational operational))
            {
                item["operational"] = operational.IsOperational;
                item["active"] = operational.IsActive;
            }
            if (go.TryGetComponent(out BuildingEnabledButton button) && !button.IsEnabled) item["disabled_by_player"] = true;
            if (go.TryGetComponent(out Prioritizable prioritizable) && prioritizable.IsPrioritizable()) item["priority"] = prioritizable.GetMasterPriority().priority_value;
            StatusInfo(go, out string status, out _, out _);
            if (!string.IsNullOrEmpty(status)) item["status"] = status;
            return item;
        }

        private static readonly string[] LifeEachCols = { "id", "prefab", "w", "x", "y", "c", "status" };
        private static readonly string[] BuildingQueryCols = { "w", "prefab", "n", "at", "mat", "c", "state", "status", "size", "rot", "pri" };
        private static readonly string[] PowerCols = { "w", "id", "use_w", "max_w", "gen_w", "pot_w", "limit_w", "bat_kj", "cap_kj", "gen", "use" };
        private static readonly string[] PowerAttentionCols = { "w", "id", "why", "near", "use_w", "max_w", "gen_w", "pot_w", "limit_w", "bat_kj", "cap_kj", "gen", "use" };
        private static readonly string[] PowerHealthyCols = { "w", "circuits", "use_w", "gen_w", "pot_w", "bat_kj", "cap_kj", "over_max" };
        private static readonly string[] ProductionCols = { "id", "prefab", "w", "x", "y", "c", "state", "making", "queue", "status" };

        private static string StripStatusParts(string status, params string[] drop)
        {
            if (string.IsNullOrEmpty(status)) return null;
            string[] parts = status.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries);
            StringBuilder sb = null;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0) continue;
                bool skip = false;
                for (int j = 0; j < drop.Length; j++)
                    if (string.Equals(part, drop[j], StringComparison.Ordinal)) { skip = true; break; }
                if (skip) continue;
                if (sb == null) sb = new StringBuilder(part);
                else { sb.Append("; "); sb.Append(part); }
            }
            return sb?.ToString();
        }

        private static JToken Buildings(JObject args)
        {
            string query = Text(args, "query");
            bool problemsOnly = Flag(args, "problems_only");
            int defaultLimit = query == null ? (problemsOnly ? 25 : 15) : 60;
            int limit = Int(args, "limit", defaultLimit, 1, 500);
            List<WorldContainer> worlds = WantedWorlds(args);

            if (query == null && !problemsOnly)
            {
                var summary = new JArray();
                bool anyCut = false;
                foreach (WorldContainer world in worlds)
                {
                    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(world.id))
                    {
                        if (!Grid.IsVisible(Grid.PosToCell(b))) continue;
                        string id = b.PrefabID().Name;
                        counts[id] = counts.TryGetValue(id, out int c) ? c + 1 : 1;
                    }
                    if (counts.Count == 0) continue;
                    var countsObj = new JObject();
                    foreach (var pair in counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(limit))
                        countsObj[pair.Key] = pair.Value;
                    var entry = new JObject { ["world"] = world.id, ["name"] = WorldName(world), ["counts"] = countsObj };
                    if (counts.Count > limit)
                    {
                        entry["more_types"] = counts.Count - limit;
                        anyCut = true;
                    }
                    summary.Add(entry);
                }
                var res = new JObject { ["worlds"] = summary };
                if (anyCut)
                    res["hint"] = $"Top {limit} types per world; pass query=<name> or raise limit for the rest.";
                return res;
            }

            if (problemsOnly && query == null)
            {
                var groups = new Dictionary<(int world, string prefab, string problem), (int sampleId, List<(int x, int y)> pts)>();
                int totalMatching = 0;
                foreach (WorldContainer world in worlds)
                {
                    foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(world.id))
                    {
                        int cell = Grid.PosToCell(b);
                        if (!Grid.IsVisible(cell)) continue;
                        StatusInfo(b.gameObject, out _, out bool hasProblem, out string problemText);
                        if (!hasProblem) continue;
                        totalMatching++;
                        KPrefabID kpid = b.GetComponent<KPrefabID>();
                        string prefab = kpid != null ? kpid.PrefabTag.Name : b.name;
                        var key = (world.id, prefab, problemText ?? "");
                        if (!groups.TryGetValue(key, out var g))
                            groups[key] = g = (kpid != null ? kpid.InstanceID : 0, new List<(int x, int y)>());
                        Grid.CellToXY(cell, out int gx, out int gy);
                        g.pts.Add((gx - world.WorldOffset.x, gy - world.WorldOffset.y));
                    }
                }
                var rows = new JArray();
                foreach (var entry in groups.OrderByDescending(e => e.Value.pts.Count)
                    .ThenBy(e => e.Key.world)
                    .ThenBy(e => e.Key.prefab, StringComparer.Ordinal)
                    .ThenBy(e => e.Key.problem, StringComparer.Ordinal)
                    .Take(limit))
                {
                    rows.Add(new JArray
                    {
                        entry.Key.world,
                        entry.Key.prefab,
                        entry.Value.pts.Count,
                        entry.Key.problem,
                        entry.Value.sampleId,
                        CompressCoords(entry.Value.pts, 3),
                    });
                }
                return new JObject
                {
                    ["matching"] = totalMatching,
                    ["groups"] = groups.Count,
                    ["shown"] = rows.Count,
                    ["hint"] = "Grouped by (world, prefab, problem). Pass query=<prefab> with problems_only=true for each, or raise limit.",
                    ["cols"] = new JArray("w", "prefab", "count", "problem", "sample_id", "at"),
                    ["rows"] = rows,
                };
            }

            var grouped = new Dictionary<(int w, string prefab, string mat, string state, string size, string rot, int pri, string status), (List<string> pts, bool hasTemp, int minC, int maxC)>();
            var groupOrder = new List<(int w, string prefab, string mat, string state, string size, string rot, int pri, string status)>();
            int matching = 0;
            int shown = 0;
            foreach (WorldContainer world in worlds)
            {
                foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(world.id))
                {
                    int cell = Grid.PosToCell(b);
                    if (!Grid.IsVisible(cell)) continue;
                    string prefab = b.PrefabID().Name;
                    if (!Has(prefab, query) && !Has(Clean(b.GetProperName()), query)) continue;
                    GameObject go = b.gameObject;
                    StatusInfo(go, out string statusText, out bool hasProblem, out _);
                    if (problemsOnly && !hasProblem) continue;
                    matching++;
                    if (shown >= limit) continue;
                    shown++;

                    KPrefabID kpid = go.GetComponent<KPrefabID>();
                    int id = kpid != null ? kpid.InstanceID : 0;
                    Grid.CellToXY(cell, out int gx, out int gy);
                    int x = gx - world.WorldOffset.x;
                    int y = gy - world.WorldOffset.y;

                    string size = b.Def.WidthInCells > 1 || b.Def.HeightInCells > 1 ? $"{b.Def.WidthInCells}x{b.Def.HeightInCells}" : null;
                    string rot = b.Orientation != Orientation.Neutral ? b.Orientation.ToString() : null;
                    string state = null;
                    if (go.TryGetComponent(out BuildingEnabledButton button) && !button.IsEnabled) state = "disabled";
                    else if (go.TryGetComponent(out Operational operational)) state = !operational.IsOperational ? "off" : operational.IsActive ? "on" : "idle";

                    string mat = null;
                    bool hasTemp = false;
                    int tempC = 0;
                    if (go.TryGetComponent(out PrimaryElement material))
                    {
                        mat = material.ElementID.ToString();
                        float cVal = material.Temperature - 273.15f;
                        if (!float.IsNaN(cVal) && !float.IsInfinity(cVal))
                        {
                            hasTemp = true;
                            tempC = (int)Math.Round(cVal);
                        }
                    }

                    int pri = -1;
                    if (go.TryGetComponent(out Prioritizable prioritizable) && prioritizable.IsPrioritizable())
                    {
                        int pv = prioritizable.GetMasterPriority().priority_value;
                        if (pv != 5) pri = pv;
                    }

                    string normStatus = string.IsNullOrEmpty(statusText) ? null : statusText;
                    var key = (world.id, prefab, mat, state, size, rot, pri, normStatus);
                    if (!grouped.TryGetValue(key, out var g))
                    {
                        g = (new List<string>(), hasTemp, tempC, tempC);
                        groupOrder.Add(key);
                    }
                    else if (hasTemp)
                    {
                        if (!g.hasTemp) { g.hasTemp = true; g.minC = tempC; g.maxC = tempC; }
                        else
                        {
                            if (tempC < g.minC) g.minC = tempC;
                            if (tempC > g.maxC) g.maxC = tempC;
                        }
                    }
                    g.pts.Add($"{x},{y}#{id}");
                    grouped[key] = g;
                }
            }

            var matchingRows = new JArray();
            for (int i = 0; i < groupOrder.Count; i++)
            {
                var key = groupOrder[i];
                var g = grouped[key];
                JToken cToken = !g.hasTemp ? JValue.CreateNull() : g.minC == g.maxC ? (JToken)g.minC : $"{g.minC}..{g.maxC}";
                var row = new JArray
                {
                    key.w,
                    key.prefab,
                    g.pts.Count,
                    string.Join(" ", g.pts),
                    key.mat,
                    cToken,
                    key.state,
                    key.status,
                    key.size,
                    key.rot,
                    key.pri < 0 ? JValue.CreateNull() : (JToken)key.pri,
                };
                TrimTrailingNulls(row);
                matchingRows.Add(row);
            }
            var result = new JObject
            {
                ["matching"] = matching,
                ["shown"] = shown,
            };
            if (matchingRows.Count > 0)
                result["note"] = "Identical buildings grouped; at is x,y#id; c is min..max when temperatures differ.";
            result["cols"] = new JArray(BuildingQueryCols);
            result["rows"] = matchingRows;
            if (matching > shown)
                result["hint"] = "Narrow 'query', filter by 'world', or raise 'limit' to see the rest.";
            return result;
        }

        /// <summary>A transformer also has a Battery component for its input side; that is not storage.</summary>
        private static bool IsStorage(Battery battery) => battery != null && battery.GetComponent<PowerTransformer>() == null;

        private static JToken Power(JObject args)
        {
            CircuitManager circuits = Game.Instance.circuitManager;
            bool showAll = Flag(args, "all");
            var worldNames = new JObject();
            var allRows = showAll ? new JArray() : null;
            var attentionRows = showAll ? null : new JArray();
            var healthyRows = showAll ? null : new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                var ids = new SortedSet<ushort>();
                var spots = new Dictionary<ushort, string>();
                var storageByCircuit = new Dictionary<ushort, (float available, float capacity)>();
                foreach (Battery b in Components.Batteries.GetWorldItems(world.id))
                {
                    ushort cid = b.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    ids.Add(cid);
                    if (!spots.ContainsKey(cid)) spots[cid] = Spot(world, b);
                    if (!IsStorage(b)) continue;
                    storageByCircuit.TryGetValue(cid, out var cur);
                    storageByCircuit[cid] = (cur.available + b.JoulesAvailable, cur.capacity + b.Capacity);
                }
                var gensByCircuit = new Dictionary<ushort, Dictionary<string, int>>();
                var transformerCircuits = new HashSet<ushort>();
                foreach (Generator g in Components.Generators.GetWorldItems(world.id))
                {
                    ushort cid = g.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    ids.Add(cid);
                    AddCount(gensByCircuit, cid, g.PrefabID().Name);
                    if (!spots.ContainsKey(cid)) spots[cid] = Spot(world, g);
                    if (g.GetComponent<PowerTransformer>() != null) transformerCircuits.Add(cid);
                }
                var unpowered = new HashSet<ushort>();
                var consByCircuit = new Dictionary<ushort, Dictionary<string, int>>();
                foreach (EnergyConsumer c in Components.EnergyConsumers.GetWorldItems(world.id))
                {
                    ushort cid = c.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    ids.Add(cid);
                    AddCount(consByCircuit, cid, c.PrefabID().Name);
                    if (!c.IsPowered && unpowered.Add(cid)) spots[cid] = Spot(world, c);
                    else if (!spots.ContainsKey(cid)) spots[cid] = Spot(world, c);
                }

                if (ids.Count == 0) continue;
                worldNames[world.id.ToString(CultureInfo.InvariantCulture)] = WorldName(world);

                int hCount = 0;
                float hUse = 0f, hGen = 0f, hPot = 0f, hBat = 0f, hCap = 0f;
                int hOverMax = 0;

                foreach (ushort id in ids)
                {
                    float useW = circuits.GetWattsUsedByCircuit(id);
                    float maxW = circuits.GetWattsNeededWhenActive(id);
                    float genW = circuits.GetWattsGeneratedByCircuit(id);
                    float potW = circuits.GetPotentialWattsGeneratedByCircuit(id);
                    float limitW = circuits.GetMaxSafeWattageForCircuit(id);
                    bool hasStorage = storageByCircuit.TryGetValue(id, out var st) && st.capacity > 0f;
                    float batKj = hasStorage ? st.available / 1000f : 0f;
                    float capKj = hasStorage ? st.capacity / 1000f : 0f;

                    if (showAll)
                    {
                        var row = new JArray
                        {
                            world.id,
                            id,
                            Num(useW, 0),
                            Num(maxW, 0),
                            Num(genW, 0),
                            Num(potW, 0),
                            Num(limitW, 0),
                            hasStorage ? Num(batKj, 1) : JValue.CreateNull(),
                            hasStorage ? Num(capKj, 0) : JValue.CreateNull(),
                            gensByCircuit.TryGetValue(id, out var gm) ? (JToken)CountsObject(gm) : JValue.CreateNull(),
                            consByCircuit.TryGetValue(id, out var cm) ? (JToken)CountsObject(cm) : JValue.CreateNull(),
                        };
                        TrimTrailingNulls(row);
                        allRows.Add(row);
                        continue;
                    }

                    var reasons = new List<string>(4);
                    // A dead circuit uses 0 W, so its load alone would make it look healthy.
                    if (unpowered.Contains(id)) reasons.Add("no_power");
                    if (useW > limitW) reasons.Add("overloaded");
                    if (hasStorage && batKj <= 0.01f) reasons.Add("empty_bat");
                    else if (hasStorage && batKj / capKj < 0.1f) reasons.Add("low_bat");
                    if (useW > 0f && genW < useW && !transformerCircuits.Contains(id) && (!hasStorage || batKj <= 0.01f))
                        reasons.Add("short");

                    if (reasons.Count > 0)
                    {
                        var row = new JArray
                        {
                            world.id,
                            id,
                            string.Join(",", reasons),
                            spots.TryGetValue(id, out string spot) ? (JToken)spot : JValue.CreateNull(),
                            Num(useW, 0),
                            Num(maxW, 0),
                            Num(genW, 0),
                            Num(potW, 0),
                            Num(limitW, 0),
                            hasStorage ? Num(batKj, 1) : JValue.CreateNull(),
                            hasStorage ? Num(capKj, 0) : JValue.CreateNull(),
                            gensByCircuit.TryGetValue(id, out var gm) ? (JToken)CountsObject(gm) : JValue.CreateNull(),
                            consByCircuit.TryGetValue(id, out var cm) ? (JToken)CountsObject(cm) : JValue.CreateNull(),
                        };
                        TrimTrailingNulls(row);
                        attentionRows.Add(row);
                    }
                    else
                    {
                        hCount++;
                        hUse += useW;
                        hGen += genW;
                        hPot += potW;
                        if (hasStorage) { hBat += batKj; hCap += capKj; }
                        if (maxW > limitW) hOverMax++;
                    }
                }

                if (!showAll && hCount > 0)
                {
                    var hRow = new JArray
                    {
                        world.id,
                        hCount,
                        Num(hUse, 0),
                        Num(hGen, 0),
                        Num(hPot, 0),
                        hCap > 0f ? Num(hBat, 1) : JValue.CreateNull(),
                        hCap > 0f ? Num(hCap, 0) : JValue.CreateNull(),
                        hOverMax > 0 ? (JToken)hOverMax : JValue.CreateNull(),
                    };
                    TrimTrailingNulls(hRow);
                    healthyRows.Add(hRow);
                }
            }

            if (showAll)
            {
                return new JObject
                {
                    ["worlds"] = worldNames,
                    ["cols"] = new JArray(PowerCols),
                    ["rows"] = allRows,
                };
            }

            var result = new JObject { ["worlds"] = worldNames };
            if (attentionRows.Count > 0)
            {
                result["attention"] = MakeTable(PowerAttentionCols, attentionRows);
                result["near"] = "one building on the circuit; an unpowered one if any";
            }
            if (healthyRows.Count > 0)
            {
                result["healthy"] = MakeTable(PowerHealthyCols, healthyRows);
                result["hint"] = "Healthy circuits summed per world (over_max = circuits with max_w > limit_w); pass all=true for every circuit.";
            }
            return result;
        }

        private static string Spot(WorldContainer world, KMonoBehaviour building)
        {
            Grid.CellToXY(Grid.PosToCell(building), out int x, out int y);
            return $"{x - world.WorldOffset.x},{y - world.WorldOffset.y}";
        }

        private static void AddCount(Dictionary<ushort, Dictionary<string, int>> map, ushort cid, string name)
        {
            if (!map.TryGetValue(cid, out var counts)) map[cid] = counts = new Dictionary<string, int>(StringComparer.Ordinal);
            counts[name] = counts.TryGetValue(name, out int c) ? c + 1 : 1;
        }

        private static JObject CountsObject(Dictionary<string, int> counts)
        {
            var obj = new JObject();
            foreach (var pair in counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)) obj[pair.Key] = pair.Value;
            return obj;
        }

        private static JToken Geysers(JObject args)
        {
            var rows = new JArray();
            var noFieldResearchWorlds = new SortedSet<int>();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                foreach (Geyser geyser in ItemsOn(Components.Geysers, world.id))
                {
                    int cell = Grid.PosToCell(geyser);
                    if (!Grid.IsVisible(cell)) continue;
                    Grid.CellToXY(cell, out int gx, out int gy);
                    GeyserConfigurator.GeyserInstanceConfiguration output = geyser.configuration;
                    bool analyzed = geyser.GetComponent<Studyable>().Studied;
                    bool buried = geyser.TryGetComponent(out Uncoverable cover) && !cover.IsUncovered;
                    StatusInfo(geyser.gameObject, out string status, out _, out _);
                    if (!string.IsNullOrEmpty(status))
                    {
                        if (status.IndexOf("Local Colony Lacks Field Research Skill", StringComparison.Ordinal) >= 0)
                            noFieldResearchWorlds.Add(world.id);
                        status = analyzed
                            ? StripStatusParts(status, "Analysis Complete", "Skill-Required Operation", "Local Colony Lacks Field Research Skill")
                            : StripStatusParts(status, "Skill-Required Operation", "Local Colony Lacks Field Research Skill");
                    }

                    var row = new JArray
                    {
                        geyser.GetComponent<KPrefabID>().InstanceID,
                        world.id,
                        gx - world.WorldOffset.x,
                        gy - world.WorldOffset.y,
                        Clean(geyser.GetProperName()),
                        output.GetElement().ToString(),
                        Celsius(output.GetTemperature(), 0),
                        Num(output.GetEmitRate(), 2),
                        Num(output.GetOnDuration(), 0),
                        Num(output.GetIterationLength(), 0),
                        buried,
                        string.IsNullOrEmpty(status) ? JValue.CreateNull() : (JToken)status,
                    };
                    // The game hides the long cycle until a Duplicant has analyzed the geyser.
                    if (analyzed)
                    {
                        float activeLeft = geyser.RemainingActiveTime();
                        string next = activeLeft > 0f
                            ? $"dormant in {Cycles(activeLeft, 1).ToString(Newtonsoft.Json.Formatting.None)}"
                            : $"active in {Cycles(geyser.RemainingDormantTime(), 1).ToString(Newtonsoft.Json.Formatting.None)}";
                        row.Add(Num(output.GetAverageEmission(), 3));
                        row.Add(Cycles(output.GetYearOnDuration(), 1));
                        row.Add(Cycles(output.GetYearLength(), 1));
                        row.Add(next);
                    }
                    TrimTrailingNulls(row);
                    rows.Add(row);
                }
            }
            var result = new JObject
            {
                ["cols"] = new JArray("id", "w", "x", "y", "name", "elem", "c", "kg_s", "on_s", "every_s", "buried", "status", "avg_kg_s", "act_cyc", "cyc_len", "next"),
                ["rows"] = rows,
            };
            if (noFieldResearchWorlds.Count > 0)
                result["no_field_research_worlds"] = new JArray(noFieldResearchWorlds);
            return result;
        }

        private static JToken Production(JObject args)
        {
            string query = Text(args, "query");
            bool showAll = Flag(args, "all") || query != null;
            var rows = new JArray();
            var idleByWorld = showAll ? null : new SortedDictionary<int, Dictionary<string, int>>();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                foreach (ComplexFabricator fabricator in Components.ComplexFabricators.GetWorldItems(world.id))
                {
                    string prefab = fabricator.PrefabID().Name;
                    if (query != null && !Has(prefab, query) && !Has(Clean(fabricator.GetProperName()), query)) continue;
                    GameObject go = fabricator.gameObject;

                    string state = null;
                    if (go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled) state = "disabled";
                    else if (go.TryGetComponent(out Operational op)) state = !op.IsOperational ? "off" : op.IsActive ? "on" : "idle";

                    string making = fabricator.CurrentWorkingOrder == null ? null : Clean(fabricator.CurrentWorkingOrder.GetUIName(false));

                    JArray queue = null;
                    foreach (ComplexRecipe recipe in fabricator.GetRecipes())
                    {
                        int count = fabricator.GetRecipeQueueCount(recipe);
                        if (count == 0) continue;
                        if (queue == null) queue = new JArray();
                        string countText = count == ComplexFabricator.QUEUE_INFINITE ? "forever" : count.ToString(CultureInfo.InvariantCulture);
                        queue.Add($"{Clean(recipe.GetUIName(false))}: {countText}");
                    }

                    if (!showAll && making == null && queue == null && state != "on")
                    {
                        if (!idleByWorld.TryGetValue(world.id, out var counts))
                            idleByWorld[world.id] = counts = new Dictionary<string, int>(StringComparer.Ordinal);
                        counts[prefab] = counts.TryGetValue(prefab, out int c) ? c + 1 : 1;
                        continue;
                    }

                    int cell = Grid.PosToCell(fabricator);
                    Grid.CellToXY(cell, out int gx, out int gy);
                    JToken temp = go.TryGetComponent(out PrimaryElement pe) ? Celsius(pe.Temperature, 0) : JValue.CreateNull();
                    StatusInfo(go, out string status, out _, out _);
                    status = StripStatusParts(status, "Fabricator accepts mutant seeds", "Skill-Required Operation");

                    var row = new JArray
                    {
                        fabricator.GetComponent<KPrefabID>().InstanceID,
                        prefab,
                        world.id,
                        gx - world.WorldOffset.x,
                        gy - world.WorldOffset.y,
                        temp,
                        state,
                        making,
                        (JToken)queue ?? JValue.CreateNull(),
                        status,
                    };
                    TrimTrailingNulls(row);
                    rows.Add(row);
                }
            }
            var result = new JObject();
            if (rows.Count > 0 || showAll || idleByWorld == null || idleByWorld.Count == 0)
            {
                result["cols"] = new JArray(ProductionCols);
                result["rows"] = rows;
            }
            if (idleByWorld != null && idleByWorld.Count > 0)
            {
                var idleObj = new JObject();
                foreach (var kv in idleByWorld)
                {
                    idleObj[kv.Key.ToString(CultureInfo.InvariantCulture)] = string.Join(", ",
                        kv.Value.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
                            .Select(p => p.Value > 1 ? $"{p.Key} x{p.Value}" : p.Key));
                }
                result["idle"] = idleObj;
                result["hint"] = "Stations with no queue are summarized in idle by world; pass query=<prefab> or all=true for their ids and details.";
            }
            return result;
        }

        private static JArray LifeEachRow(GameObject go, WorldContainer world)
        {
            KPrefabID kpid = go.GetComponent<KPrefabID>();
            int cell = Grid.PosToCell(go);
            Grid.CellToXY(cell, out int gx, out int gy);
            JToken temp = go.TryGetComponent(out PrimaryElement material) ? Celsius(material.Temperature, 0) : JValue.CreateNull();
            StatusInfo(go, out string status, out _, out _);
            var row = new JArray
            {
                kpid != null ? kpid.InstanceID : 0,
                kpid != null ? kpid.PrefabTag.Name : go.name,
                world.id,
                gx - world.WorldOffset.x,
                gy - world.WorldOffset.y,
                temp,
                string.IsNullOrEmpty(status) ? JValue.CreateNull() : (JToken)status,
            };
            TrimTrailingNulls(row);
            return row;
        }

        private static JToken Life(JObject args)
        {
            string query = Text(args, "query");
            var worldNames = new JObject();
            var critterRows = new JArray();
            var plantRows = new JArray();
            var eachRows = query != null ? new JArray() : null;
            int eachTotal = 0;

            foreach (WorldContainer world in WantedWorlds(args))
            {
                bool anyInWorld = false;
                var critterGroups = new Dictionary<string, (string name, int count, int wild)>(StringComparer.Ordinal);
                foreach (Brain brain in Components.Brains.GetWorldItems(world.id))
                {
                    if (!(brain is CreatureBrain creature)) continue;
                    if (!Grid.IsVisible(Grid.PosToCell(creature))) continue;
                    string prefab = creature.PrefabID().Name;
                    string name = Clean(creature.GetProperName());
                    if (query != null && !Has(prefab, query) && !Has(name, query)) continue;
                    anyInWorld = true;
                    critterGroups.TryGetValue(prefab, out var g);
                    critterGroups[prefab] = (g.name ?? name, g.count + 1, g.wild + (creature.HasTag(GameTags.Creatures.Wild) ? 1 : 0));
                    if (query != null)
                    {
                        eachTotal++;
                        if (eachRows.Count < 50) eachRows.Add(LifeEachRow(creature.gameObject, world));
                    }
                }
                var critterNameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var pair in critterGroups)
                    critterNameCounts[pair.Value.name] = critterNameCounts.TryGetValue(pair.Value.name, out int c) ? c + 1 : 1;
                foreach (var pair in critterGroups.OrderByDescending(p => p.Value.count).ThenBy(p => p.Value.name, StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal))
                {
                    string label = critterNameCounts[pair.Value.name] > 1 ? $"{pair.Value.name} ({pair.Key})" : pair.Value.name;
                    critterRows.Add(new JArray(world.id, label, pair.Value.count, pair.Value.wild));
                }

                var plantGroups = new Dictionary<string, (string name, int count, int wild, int grown, int wilting, HashSet<string> why)>(StringComparer.Ordinal);
                foreach (Crop crop in Components.Crops.GetWorldItems(world.id))
                {
                    if (crop == null || !Grid.IsVisible(Grid.PosToCell(crop))) continue;
                    string prefab = crop.PrefabID().Name;
                    string name = Clean(crop.GetProperName());
                    if (query != null && !Has(prefab, query) && !Has(name, query)) continue;
                    anyInWorld = true;
                    if (!plantGroups.TryGetValue(prefab, out var g)) g = (name, 0, 0, 0, 0, null);
                    int wild = g.wild;
                    int grown = g.grown;
                    if (crop.TryGetComponent(out Growing growing))
                    {
                        if (growing.IsWildPlanted()) wild++;
                        if (growing.IsGrown()) grown++;
                    }
                    int wilting = g.wilting;
                    HashSet<string> why = g.why;
                    if (crop.TryGetComponent(out WiltCondition wilt) && wilt.IsWilting())
                    {
                        wilting++;
                        if (why == null) why = new HashSet<string>(StringComparer.Ordinal);
                        if (why.Count < 5)
                        {
                            string cause = CollapseSpace(wilt.WiltCausesString());
                            if (!string.IsNullOrEmpty(cause))
                            {
                                cause = cause.TrimStart('•', ' ');
                                if (!string.IsNullOrEmpty(cause)) why.Add(cause);
                            }
                        }
                    }
                    plantGroups[prefab] = (g.name, g.count + 1, wild, grown, wilting, why);
                    if (query != null)
                    {
                        eachTotal++;
                        if (eachRows.Count < 50) eachRows.Add(LifeEachRow(crop.gameObject, world));
                    }
                }
                var plantNameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var pair in plantGroups)
                    plantNameCounts[pair.Value.name] = plantNameCounts.TryGetValue(pair.Value.name, out int c) ? c + 1 : 1;
                foreach (var pair in plantGroups.OrderByDescending(p => p.Value.count).ThenBy(p => p.Value.name, StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal))
                {
                    string label = plantNameCounts[pair.Value.name] > 1 ? $"{pair.Value.name} ({pair.Key})" : pair.Value.name;
                    var row = new JArray(world.id, label, pair.Value.count, pair.Value.wild, pair.Value.grown, pair.Value.wilting);
                    if (pair.Value.why != null && pair.Value.why.Count > 0) row.Add(new JArray(pair.Value.why.OrderBy(s => s, StringComparer.Ordinal)));
                    plantRows.Add(row);
                }

                if (anyInWorld)
                    worldNames[world.id.ToString(CultureInfo.InvariantCulture)] = WorldName(world);
            }

            var result = new JObject { ["worlds"] = worldNames };
            if (critterRows.Count > 0)
                result["critters"] = MakeTable(new[] { "w", "name", "n", "wild" }, critterRows);
            if (plantRows.Count > 0)
                result["plants"] = MakeTable(new[] { "w", "name", "n", "wild", "grown", "wilt", "why" }, plantRows);
            if (eachRows != null && eachRows.Count > 0)
            {
                result["each"] = MakeTable(LifeEachCols, eachRows);
                if (eachTotal > eachRows.Count)
                {
                    result["each_total"] = eachTotal;
                    result["each_shown"] = eachRows.Count;
                    result["hint"] = "Narrow 'query' or filter by 'world' to see more individual members.";
                }
            }
            return result;
        }
    }
}
