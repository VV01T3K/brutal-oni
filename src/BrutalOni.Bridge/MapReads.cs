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
        private const int MaxAreaSide = 64;
        // Letters only (no digits) so run-length counts like "14D" in element rows are unambiguous.
        private const string Symbols = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

        private static readonly string[] ObjectCols = { "id", "prefab", "x", "y", "mat", "c", "state", "size", "rot", "pri", "status" };
        private static readonly string[] ObjectWorldCols = { "id", "prefab", "w", "x", "y", "mat", "c", "state", "size", "rot", "pri", "status" };

        /// <summary>Lines the player lays through a cell, and the tile layers buildings can sit in.</summary>
        private static readonly (ObjectLayer layer, string name)[] LineLayers =
        {
            (ObjectLayer.Wire, "wire"), (ObjectLayer.LiquidConduit, "liquid_pipe"), (ObjectLayer.GasConduit, "gas_pipe"),
            (ObjectLayer.SolidConduit, "rail"), (ObjectLayer.LogicWire, "automation_wire"), (ObjectLayer.TravelTube, "transit_tube"),
        };

        private static readonly ObjectLayer[] SolidLayers =
        {
            ObjectLayer.Building, ObjectLayer.FoundationTile, ObjectLayer.PlasticTile, ObjectLayer.Backwall, ObjectLayer.LadderTile,
            ObjectLayer.Gantry, ObjectLayer.AttachableBuilding, ObjectLayer.LogicGate, ObjectLayer.WireConnectors,
            ObjectLayer.LiquidConduitConnection, ObjectLayer.GasConduitConnection, ObjectLayer.SolidConduitConnection,
            ObjectLayer.TravelTubeConnection, ObjectLayer.Plants,
        };

        // ---- Compact formatting helpers shared with InspectReads and KnowledgeReads ----

        private static string CleanFast(string text)
        {
            if (text == null) return null;
            return text.IndexOf('<') < 0 ? text.Trim() : Clean(text);
        }

        private static string CollapseSpace(string text)
        {
            string cleaned = CleanFast(text);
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

        private static JToken CompactNum(float value, int digits = 1)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return JValue.CreateNull();
            double rounded = Math.Round((double)value, digits);
            if (digits == 0 || rounded == Math.Truncate(rounded)) return new JValue((long)rounded);
            return new JValue(rounded);
        }

        private static JToken CompactCelsius(float kelvin, int digits = 1) => CompactNum(kelvin - 273.15f, digits);

        private static JToken CompactCycles(float seconds, int digits = 1) => CompactNum(seconds / 600f, digits);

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

        private static void AppendRunChar(StringBuilder sb, char ch, int count)
        {
            if (count > 1) sb.Append(count);
            sb.Append(ch);
        }

        private static void AppendRunToken(StringBuilder sb, string token, int count)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(token);
            if (count > 1) { sb.Append('*'); sb.Append(count); }
        }

        private static string FormatMass(float mass)
        {
            if (mass >= 10f) return ((int)Math.Round(mass)).ToString(CultureInfo.InvariantCulture);
            if (mass >= 1f) return Math.Round(mass, 1).ToString("0.#", CultureInfo.InvariantCulture);
            return Math.Round(mass, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static JToken Area(JObject args)
        {
            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            int left = Int(args, "x", 0, 0, world.Width - 1);
            int bottom = Int(args, "y", 0, 0, world.Height - 1);
            int width = Math.Min(Int(args, "width", 32, 1, MaxAreaSide), world.Width - left);
            int height = Math.Min(Int(args, "height", 32, 1, MaxAreaSide), world.Height - bottom);
            bool wantNumbers = Flag(args, "numbers");

            var symbolOf = new Dictionary<Element, char>();
            var cellsOf = new Dictionary<Element, int>();
            var rows = new JArray();
            var temperatures = wantNumbers ? new JArray() : null;
            var masses = wantNumbers ? new JArray() : null;
            var objects = new Dictionary<GameObject, (int x, int y, bool isPlant)>();
            var lines = new Dictionary<string, Dictionary<string, List<(int x, int y)>>>(LineLayers.Length);
            int unexplored = 0;

            var rowSb = new StringBuilder(width * 2);
            var tempSb = wantNumbers ? new StringBuilder(width * 4) : null;
            var massSb = wantNumbers ? new StringBuilder(width * 4) : null;

            for (int y = bottom + height - 1; y >= bottom; y--)
            {
                rowSb.Clear();
                char runChar = '\0';
                int runCharCount = 0;

                string runTemp = null;
                int runTempCount = 0;
                string runMass = null;
                int runMassCount = 0;
                if (wantNumbers) { tempSb.Clear(); massSb.Clear(); }

                int worldY = world.WorldOffset.y + y;
                for (int x = left; x < left + width; x++)
                {
                    int cell = Grid.XYToCell(world.WorldOffset.x + x, worldY);
                    char symbol;
                    string tempTok = null;
                    string massTok = null;

                    if (!Grid.IsVisible(cell))
                    {
                        symbol = '?';
                        if (wantNumbers) { tempTok = "?"; massTok = "?"; }
                        unexplored++;
                    }
                    else
                    {
                        Element element = Grid.Element[cell];
                        if (!symbolOf.TryGetValue(element, out symbol))
                        {
                            symbol = element.IsVacuum ? '.' : symbolOf.Count < Symbols.Length ? Symbols[symbolOf.Count] : '#';
                            symbolOf[element] = symbol;
                        }
                        cellsOf[element] = cellsOf.TryGetValue(element, out int count) ? count + 1 : 1;
                        if (wantNumbers)
                        {
                            if (element.IsVacuum) { tempTok = "-"; massTok = "-"; }
                            else
                            {
                                tempTok = ((int)Math.Round(Grid.Temperature[cell] - 273.15f)).ToString(CultureInfo.InvariantCulture);
                                massTok = FormatMass(Grid.Mass[cell]);
                            }
                        }
                        for (int i = 0; i < SolidLayers.Length; i++)
                        {
                            ObjectLayer layer = SolidLayers[i];
                            GameObject go = Grid.Objects[cell, (int)layer];
                            if (go != null && !objects.ContainsKey(go))
                                objects[go] = (x, y, layer == ObjectLayer.Plants);
                        }
                        for (int i = 0; i < LineLayers.Length; i++)
                        {
                            (ObjectLayer layer, string name) = LineLayers[i];
                            GameObject go = Grid.Objects[cell, (int)layer];
                            if (go == null) continue;
                            string id = go.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : go.name;
                            if (!lines.TryGetValue(name, out var byPrefab))
                                lines[name] = byPrefab = new Dictionary<string, List<(int x, int y)>>();
                            if (!byPrefab.TryGetValue(id, out var at))
                                byPrefab[id] = at = new List<(int x, int y)>();
                            at.Add((x, y));
                        }
                    }

                    if (runCharCount == 0) { runChar = symbol; runCharCount = 1; }
                    else if (symbol == runChar) runCharCount++;
                    else { AppendRunChar(rowSb, runChar, runCharCount); runChar = symbol; runCharCount = 1; }

                    if (wantNumbers)
                    {
                        if (runTempCount == 0) { runTemp = tempTok; runTempCount = 1; }
                        else if (tempTok == runTemp) runTempCount++;
                        else { AppendRunToken(tempSb, runTemp, runTempCount); runTemp = tempTok; runTempCount = 1; }

                        if (runMassCount == 0) { runMass = massTok; runMassCount = 1; }
                        else if (massTok == runMass) runMassCount++;
                        else { AppendRunToken(massSb, runMass, runMassCount); runMass = massTok; runMassCount = 1; }
                    }
                }

                if (runCharCount > 0) AppendRunChar(rowSb, runChar, runCharCount);
                rows.Add(rowSb.ToString());
                if (wantNumbers)
                {
                    if (runTempCount > 0) AppendRunToken(tempSb, runTemp, runTempCount);
                    if (runMassCount > 0) AppendRunToken(massSb, runMass, runMassCount);
                    temperatures.Add(tempSb.ToString());
                    masses.Add(massSb.ToString());
                }
            }

            var legend = new JObject();
            foreach (KeyValuePair<Element, char> pair in symbolOf)
            {
                Element e = pair.Key;
                string state = e.IsSolid ? "s" : e.IsLiquid ? "l" : e.IsGas ? "g" : "v";
                legend[pair.Value.ToString()] = new JArray(e.id.ToString(), state, cellsOf[e]);
            }

            var result = new JObject
            {
                ["world"] = world.id,
                ["world_name"] = WorldName(world),
                ["x"] = left, ["y"] = bottom, ["w"] = width, ["h"] = height,
                ["layout"] = wantNumbers
                    ? "Rows top-to-bottom from x; ?=unexplored .=vacuum; legend=[id,state,cells]; RLE: nC in elements, v*n in numbers; runs: x1-x2,y or x,y1-y2; pri defaults 5."
                    : "Rows top-to-bottom from x; ?=unexplored .=vacuum; legend=[id,state,cells]; RLE: nC in elements; runs: x1-x2,y or x,y1-y2; pri defaults 5.",
            };
            if (unexplored > 0) result["unexplored"] = unexplored;
            result["legend"] = legend;
            result["elements"] = rows;
            if (wantNumbers)
            {
                result["temperature_c"] = temperatures;
                result["mass_kg"] = masses;
            }

            // Healthy structure and healthy plants repeat heavily, so group them as coordinate runs unless they have a problem.
            var structure = new SortedDictionary<string, List<(int x, int y)>>(StringComparer.Ordinal);
            var plants = new SortedDictionary<string, List<(int x, int y)>>(StringComparer.Ordinal);
            var detailed = new JArray();
            foreach (KeyValuePair<GameObject, (int x, int y, bool isPlant)> pair in objects)
            {
                GameObject go = pair.Key;
                StatusInfo(go, out string statusText, out bool hasProblem, out _);
                if (!hasProblem && pair.Value.isPlant)
                {
                    string id = go.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : go.name;
                    if (!plants.TryGetValue(id, out var at)) plants[id] = at = new List<(int x, int y)>();
                    at.Add((pair.Value.x, pair.Value.y));
                }
                else if (!hasProblem && go.TryGetComponent(out BuildingComplete building) && IsStructure(building.Def))
                {
                    string id = go.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : go.name;
                    if (!structure.TryGetValue(id, out var at)) structure[id] = at = new List<(int x, int y)>();
                    at.Add((pair.Value.x, pair.Value.y));
                }
                else
                {
                    detailed.Add(ObjectRow(go, world, false, true, statusText));
                }
            }
            if (detailed.Count > 0) result["objects"] = MakeTable(ObjectCols, detailed);
            if (structure.Count > 0)
            {
                var obj = new JObject();
                foreach (var s in structure) obj[s.Key] = CompressCoords(s.Value);
                result["structure"] = obj;
            }
            if (plants.Count > 0)
            {
                var obj = new JObject();
                foreach (var p in plants) obj[p.Key] = CompressCoords(p.Value);
                result["plants"] = obj;
            }
            if (lines.Count > 0)
            {
                var linesObj = new JObject();
                foreach (var l in lines)
                {
                    var sub = new JObject();
                    foreach (var v in l.Value) sub[v.Key] = CompressCoords(v.Value);
                    linesObj[l.Key] = sub;
                }
                result["lines"] = linesObj;
            }
            return result;
        }

        /// <summary>Tiles, back walls, ladders and poles: what matters is only where they are.</summary>
        private static bool IsStructure(BuildingDef def) => def.IsTilePiece || def.ObjectLayer == ObjectLayer.Backwall
            || def.BuildingComplete.TryGetComponent(out Ladder _);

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
                temp = CompactCelsius(material.Temperature, 0);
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
                ["name"] = CleanFast(go.GetProperName()),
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
                item["temperature_c"] = CompactCelsius(material.Temperature);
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

        private static JToken Buildings(JObject args)
        {
            string query = Text(args, "query");
            bool problemsOnly = Flag(args, "problems_only");
            int limit = Int(args, "limit", 60, 1, 500);
            List<WorldContainer> worlds = WantedWorlds(args);

            if (query == null && !problemsOnly)
            {
                var summary = new JArray();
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
                    foreach (var pair in counts.OrderByDescending(p => p.Value)) countsObj[pair.Key] = pair.Value;
                    summary.Add(new JObject { ["world"] = world.id, ["name"] = WorldName(world), ["counts"] = countsObj });
                }
                return summary;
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
                foreach (var entry in groups.OrderByDescending(e => e.Value.pts.Count).Take(limit))
                {
                    rows.Add(new JArray
                    {
                        entry.Key.world,
                        entry.Key.prefab,
                        entry.Value.pts.Count,
                        entry.Key.problem,
                        entry.Value.sampleId,
                        CompressCoords(entry.Value.pts, 12),
                    });
                }
                var res = new JObject
                {
                    ["matching"] = totalMatching,
                    ["groups"] = groups.Count,
                    ["shown"] = rows.Count,
                    ["hint"] = "Grouped by (world, prefab, problem). Pass query=<prefab> with problems_only=true for individual buildings.",
                    ["cols"] = new JArray("w", "prefab", "count", "problem", "sample_id", "at"),
                    ["rows"] = rows,
                };
                return res;
            }

            var matchingRows = new JArray();
            int matching = 0;
            foreach (WorldContainer world in worlds)
            {
                foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(world.id))
                {
                    if (!Grid.IsVisible(Grid.PosToCell(b))) continue;
                    string prefab = b.PrefabID().Name;
                    if (!Has(prefab, query) && !Has(CleanFast(b.GetProperName()), query)) continue;
                    StatusInfo(b.gameObject, out string statusText, out bool hasProblem, out _);
                    if (problemsOnly && !hasProblem) continue;
                    matching++;
                    if (matchingRows.Count < limit)
                        matchingRows.Add(ObjectRow(b.gameObject, world, true, true, statusText));
                }
            }
            var result = new JObject
            {
                ["matching"] = matching,
                ["shown"] = matchingRows.Count,
                ["cols"] = new JArray(ObjectWorldCols),
                ["rows"] = matchingRows,
            };
            if (matching > matchingRows.Count)
                result["hint"] = "Narrow 'query', filter by 'world', or raise 'limit' to see the rest.";
            return result;
        }

        /// <summary>A transformer also has a Battery component for its input side; that is not storage.</summary>
        private static bool IsStorage(Battery battery) => battery != null && battery.GetComponent<PowerTransformer>() == null;

        private static JToken Power(JObject args)
        {
            CircuitManager circuits = Game.Instance.circuitManager;
            var worldNames = new JObject();
            var rows = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                worldNames[world.id.ToString(CultureInfo.InvariantCulture)] = WorldName(world);
                var ids = new SortedSet<ushort>();
                var storageByCircuit = new Dictionary<ushort, (float available, float capacity)>();
                foreach (Battery b in Components.Batteries.GetWorldItems(world.id))
                {
                    ushort cid = b.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    ids.Add(cid);
                    if (!IsStorage(b)) continue;
                    storageByCircuit.TryGetValue(cid, out var cur);
                    storageByCircuit[cid] = (cur.available + b.JoulesAvailable, cur.capacity + b.Capacity);
                }
                var gensByCircuit = new Dictionary<ushort, Dictionary<string, int>>();
                foreach (Generator g in Components.Generators.GetWorldItems(world.id))
                {
                    ushort cid = g.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    ids.Add(cid);
                    AddCount(gensByCircuit, cid, g.PrefabID().Name);
                }
                var consByCircuit = new Dictionary<ushort, Dictionary<string, int>>();
                foreach (EnergyConsumer c in Components.EnergyConsumers.GetWorldItems(world.id))
                {
                    ushort cid = c.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    ids.Add(cid);
                    AddCount(consByCircuit, cid, c.PrefabID().Name);
                }

                foreach (ushort id in ids)
                {
                    bool hasStorage = storageByCircuit.TryGetValue(id, out var st);
                    var row = new JArray
                    {
                        world.id,
                        id,
                        CompactNum(circuits.GetWattsUsedByCircuit(id), 0),
                        CompactNum(circuits.GetWattsNeededWhenActive(id), 0),
                        CompactNum(circuits.GetWattsGeneratedByCircuit(id), 0),
                        CompactNum(circuits.GetPotentialWattsGeneratedByCircuit(id), 0),
                        CompactNum(circuits.GetMaxSafeWattageForCircuit(id), 0),
                        hasStorage ? CompactNum(st.available / 1000f, 1) : JValue.CreateNull(),
                        hasStorage ? CompactNum(st.capacity / 1000f, 0) : JValue.CreateNull(),
                        gensByCircuit.TryGetValue(id, out var gm) ? (JToken)CountsObject(gm) : JValue.CreateNull(),
                        consByCircuit.TryGetValue(id, out var cm) ? (JToken)CountsObject(cm) : JValue.CreateNull(),
                    };
                    TrimTrailingNulls(row);
                    rows.Add(row);
                }
            }
            return new JObject
            {
                ["worlds"] = worldNames,
                ["cols"] = new JArray("w", "id", "use_w", "max_w", "gen_w", "pot_w", "limit_w", "bat_kj", "cap_kj", "gen", "use"),
                ["rows"] = rows,
            };
        }

        private static void AddCount(Dictionary<ushort, Dictionary<string, int>> map, ushort cid, string name)
        {
            if (!map.TryGetValue(cid, out var counts)) map[cid] = counts = new Dictionary<string, int>(StringComparer.Ordinal);
            counts[name] = counts.TryGetValue(name, out int c) ? c + 1 : 1;
        }

        private static JObject CountsObject(Dictionary<string, int> counts)
        {
            var obj = new JObject();
            foreach (var pair in counts.OrderByDescending(p => p.Value)) obj[pair.Key] = pair.Value;
            return obj;
        }

        private static JToken Geysers(JObject args)
        {
            var rows = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                foreach (Geyser geyser in Components.Geysers.GetItems(world.id))
                {
                    int cell = Grid.PosToCell(geyser);
                    if (!Grid.IsVisible(cell)) continue;
                    Grid.CellToXY(cell, out int gx, out int gy);
                    GeyserConfigurator.GeyserInstanceConfiguration output = geyser.configuration;
                    bool analyzed = geyser.GetComponent<Studyable>().Studied;
                    bool buried = geyser.TryGetComponent(out Uncoverable cover) && !cover.IsUncovered;
                    StatusInfo(geyser.gameObject, out string status, out _, out _);
                    if (analyzed && !string.IsNullOrEmpty(status))
                    {
                        // "Analysis Complete" is redundant once avg_kg_s / act_cyc are populated.
                        status = status.Replace("Analysis Complete; ", "").Replace("; Analysis Complete", "");
                        if (status == "Analysis Complete") status = null;
                    }

                    var row = new JArray
                    {
                        geyser.GetComponent<KPrefabID>().InstanceID,
                        world.id,
                        gx - world.WorldOffset.x,
                        gy - world.WorldOffset.y,
                        CleanFast(geyser.GetProperName()),
                        output.GetElement().ToString(),
                        CompactCelsius(output.GetTemperature()),
                        CompactNum(output.GetEmitRate(), 2),
                        CompactNum(output.GetOnDuration(), 0),
                        CompactNum(output.GetIterationLength(), 0),
                        buried,
                        string.IsNullOrEmpty(status) ? JValue.CreateNull() : (JToken)status,
                    };
                    // The game hides the long cycle until a Duplicant has analyzed the geyser.
                    if (analyzed)
                    {
                        float activeLeft = geyser.RemainingActiveTime();
                        string next = activeLeft > 0f
                            ? $"dormant in {CompactCycles(activeLeft)}"
                            : $"active in {CompactCycles(geyser.RemainingDormantTime())}";
                        row.Add(CompactNum(output.GetAverageEmission(), 3));
                        row.Add(CompactCycles(output.GetYearOnDuration()));
                        row.Add(CompactCycles(output.GetYearLength()));
                        row.Add(next);
                    }
                    TrimTrailingNulls(row);
                    rows.Add(row);
                }
            }
            return new JObject
            {
                ["cols"] = new JArray("id", "w", "x", "y", "name", "elem", "c", "kg_s", "on_s", "every_s", "buried", "status", "avg_kg_s", "act_cyc", "cyc_len", "next"),
                ["rows"] = rows,
            };
        }

        private static JToken Production(JObject args)
        {
            string query = Text(args, "query");
            var rows = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                foreach (ComplexFabricator fabricator in Components.ComplexFabricators.GetWorldItems(world.id))
                {
                    string prefab = fabricator.PrefabID().Name;
                    if (query != null && !Has(prefab, query) && !Has(CleanFast(fabricator.GetProperName()), query)) continue;
                    GameObject go = fabricator.gameObject;
                    int cell = Grid.PosToCell(fabricator);
                    Grid.CellToXY(cell, out int gx, out int gy);

                    string state = null;
                    if (go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled) state = "disabled";
                    else if (go.TryGetComponent(out Operational op)) state = !op.IsOperational ? "off" : op.IsActive ? "on" : "idle";

                    JToken temp = go.TryGetComponent(out PrimaryElement pe) ? CompactCelsius(pe.Temperature, 0) : JValue.CreateNull();
                    string making = fabricator.CurrentWorkingOrder == null ? null : CleanFast(fabricator.CurrentWorkingOrder.GetUIName(false));

                    JArray queue = null;
                    foreach (ComplexRecipe recipe in fabricator.GetRecipes())
                    {
                        int count = fabricator.GetRecipeQueueCount(recipe);
                        if (count == 0) continue;
                        if (queue == null) queue = new JArray();
                        string countText = count == ComplexFabricator.QUEUE_INFINITE ? "forever" : count.ToString(CultureInfo.InvariantCulture);
                        queue.Add($"{CleanFast(recipe.GetUIName(false))}: {countText}");
                    }
                    StatusInfo(go, out string status, out _, out _);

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
            return new JObject
            {
                ["cols"] = new JArray("id", "prefab", "w", "x", "y", "c", "state", "making", "queue", "status"),
                ["rows"] = rows,
            };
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
                    string name = CleanFast(creature.GetProperName());
                    if (query != null && !Has(prefab, query) && !Has(name, query)) continue;
                    anyInWorld = true;
                    critterGroups.TryGetValue(prefab, out var g);
                    critterGroups[prefab] = (g.name ?? name, g.count + 1, g.wild + (creature.HasTag(GameTags.Creatures.Wild) ? 1 : 0));
                    if (query != null)
                    {
                        eachTotal++;
                        if (eachRows.Count < 50) eachRows.Add(ObjectRow(creature.gameObject, world, true));
                    }
                }
                foreach (var pair in critterGroups)
                    critterRows.Add(new JArray(world.id, pair.Key, pair.Value.name, pair.Value.count, pair.Value.wild));

                var plantGroups = new Dictionary<string, (string name, int count, int wild, int grown, int wilting, HashSet<string> why)>(StringComparer.Ordinal);
                foreach (Crop crop in Components.Crops.GetWorldItems(world.id))
                {
                    if (crop == null || !Grid.IsVisible(Grid.PosToCell(crop))) continue;
                    string prefab = crop.PrefabID().Name;
                    string name = CleanFast(crop.GetProperName());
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
                            if (!string.IsNullOrEmpty(cause)) why.Add(cause);
                        }
                    }
                    plantGroups[prefab] = (g.name, g.count + 1, wild, grown, wilting, why);
                    if (query != null)
                    {
                        eachTotal++;
                        if (eachRows.Count < 50) eachRows.Add(ObjectRow(crop.gameObject, world, true));
                    }
                }
                foreach (var pair in plantGroups)
                {
                    var row = new JArray(world.id, pair.Key, pair.Value.name, pair.Value.count, pair.Value.wild, pair.Value.grown, pair.Value.wilting);
                    if (pair.Value.why != null && pair.Value.why.Count > 0) row.Add(new JArray(pair.Value.why));
                    plantRows.Add(row);
                }

                if (query == null || anyInWorld)
                    worldNames[world.id.ToString(CultureInfo.InvariantCulture)] = WorldName(world);
            }

            var result = new JObject { ["worlds"] = worldNames };
            if (critterRows.Count > 0)
                result["critters"] = MakeTable(new[] { "w", "prefab", "name", "n", "wild" }, critterRows);
            if (plantRows.Count > 0)
                result["plants"] = MakeTable(new[] { "w", "prefab", "name", "n", "wild", "grown", "wilt", "why" }, plantRows);
            if (eachRows != null && eachRows.Count > 0)
            {
                result["each"] = MakeTable(ObjectWorldCols, eachRows);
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
