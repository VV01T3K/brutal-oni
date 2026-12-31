using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private const int MaxAreaSide = 64;
        private const int DefaultTempToleranceC = 2;
        private const float DefaultMassToleranceFraction = 0.10f;
        // Letters only (no digits) so run-length counts like "14D" in element rows are unambiguous.
        private const string Symbols = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyzαβγδεζηθικλμνξπρστυφχψω";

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

        [Flags]
        private enum AreaLayers
        {
            None = 0,
            Elements = 1 << 0,
            Temperature = 1 << 1,
            Mass = 1 << 2,
            Objects = 1 << 3,
            Structure = 1 << 4,
            Plants = 1 << 5,
            Lines = 1 << 6,
            Default = Elements | Objects | Structure | Plants | Lines,
        }

        private readonly struct AreaObject
        {
            internal readonly int Id;
            internal readonly string GroupKey;
            internal readonly int X;
            internal readonly int Y;
            internal readonly bool HasTemp;
            internal readonly int TempC;
            internal readonly string State;
            internal readonly string Rot;
            internal readonly int Priority;
            internal readonly string[] StatusParts;

            internal AreaObject(int id, string groupKey, int x, int y, bool hasTemp, int tempC,
                string state, string rot, int priority, string[] statusParts)
            {
                Id = id;
                GroupKey = groupKey;
                X = x;
                Y = y;
                HasTemp = hasTemp;
                TempC = tempC;
                State = state;
                Rot = rot;
                Priority = priority;
                StatusParts = statusParts;
            }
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

        private static void AddRowWithDedup(JArray rows, string line, ref string previous)
        {
            if (previous != null && string.Equals(line, previous, StringComparison.Ordinal))
            {
                rows.Add("=");
            }
            else
            {
                rows.Add(line);
                previous = line;
            }
        }

        private static string FormatMass(float mass)
        {
            if (mass >= 10f) return ((int)Math.Round(mass)).ToString(CultureInfo.InvariantCulture);
            if (mass >= 1f) return Math.Round(mass, 1).ToString("0.#", CultureInfo.InvariantCulture);
            return Math.Round(mass, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static AreaLayers ParseAreaLayers(JObject args, bool wantNumbers)
        {
            JToken raw = args["layers"];
            if (raw == null || raw.Type == JTokenType.Null)
            {
                AreaLayers defaults = AreaLayers.Default;
                if (wantNumbers) defaults |= AreaLayers.Temperature | AreaLayers.Mass;
                return defaults;
            }

            var tokens = new List<string>();
            if (raw.Type == JTokenType.String)
            {
                string[] parts = raw.ToString().Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++) tokens.Add(parts[i].Trim());
            }
            else if (raw is JArray arr)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i].Type != JTokenType.String)
                        throw new BridgeException("'layers' entries must be strings.");
                    string part = arr[i].ToString().Trim();
                    if (part.Length > 0) tokens.Add(part);
                }
            }
            else
            {
                throw new BridgeException("'layers' must be a comma-separated string or array of layer names.");
            }

            if (tokens.Count == 0)
                throw new BridgeException("'layers' cannot be empty. Valid: elements, temperature, mass, objects, structure, plants, lines.");

            AreaLayers result = AreaLayers.None;
            for (int i = 0; i < tokens.Count; i++)
            {
                switch (tokens[i].ToLowerInvariant())
                {
                    case "elements": result |= AreaLayers.Elements; break;
                    case "temperature": case "temp": result |= AreaLayers.Temperature; break;
                    case "mass": result |= AreaLayers.Mass; break;
                    case "objects": result |= AreaLayers.Objects; break;
                    case "structure": result |= AreaLayers.Structure; break;
                    case "plants": result |= AreaLayers.Plants; break;
                    case "lines": result |= AreaLayers.Lines; break;
                    default:
                        throw new BridgeException($"Unknown layer '{tokens[i]}'. Valid: elements, temperature, mass, objects, structure, plants, lines.");
                }
            }
            return result;
        }

        private static JToken Area(JObject args)
        {
            if (IsAreaQuery(args)) return AreaQuery(args);

            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            int left = Int(args, "x", 0, 0, world.Width - 1);
            int bottom = Int(args, "y", 0, 0, world.Height - 1);
            int width = Math.Min(Int(args, "width", 32, 1, MaxAreaSide), world.Width - left);
            int height = Math.Min(Int(args, "height", 32, 1, MaxAreaSide), world.Height - bottom);
            bool exact = Flag(args, "exact");
            bool wantNumbers = Flag(args, "numbers") || exact;
            AreaLayers layers = ParseAreaLayers(args, wantNumbers);

            bool wantElements = (layers & AreaLayers.Elements) != 0;
            bool wantTemp = (layers & AreaLayers.Temperature) != 0;
            bool wantMass = (layers & AreaLayers.Mass) != 0;
            bool wantObjects = (layers & AreaLayers.Objects) != 0;
            bool wantStructure = (layers & AreaLayers.Structure) != 0;
            bool wantPlants = (layers & AreaLayers.Plants) != 0;
            bool wantSolids = wantObjects || wantStructure || wantPlants;
            bool wantLines = (layers & AreaLayers.Lines) != 0;

            var symbolOf = wantElements ? new Dictionary<Element, char>() : null;
            var cellsOf = wantElements ? new Dictionary<Element, int>() : null;
            var rows = wantElements ? new JArray() : null;
            var temperatures = wantTemp ? new JArray() : null;
            var masses = wantMass ? new JArray() : null;
            var objects = wantSolids ? new Dictionary<GameObject, (int x, int y, bool isPlant)>() : null;
            var lines = wantLines ? new Dictionary<string, Dictionary<string, List<(int x, int y)>>>(LineLayers.Length) : null;
            int unexplored = 0;

            var rowSb = wantElements ? new StringBuilder(width * 2) : null;
            var tempSb = wantTemp ? new StringBuilder(width * 4) : null;
            var massSb = wantMass ? new StringBuilder(width * 4) : null;

            string prevElemRow = null;
            string prevTempRow = null;
            string prevMassRow = null;

            const float massLo = 1f - DefaultMassToleranceFraction;
            const float massHi = 1f + DefaultMassToleranceFraction;

            for (int y = bottom + height - 1; y >= bottom; y--)
            {
                char runChar = '\0';
                int runCharCount = 0;
                if (wantElements) rowSb.Clear();

                // Temperature run state
                string runTempSpecial = null;
                int runTempMin = 0;
                int runTempMax = 0;
                int runTempCount = 0;
                if (wantTemp) tempSb.Clear();

                // Mass run state
                string runMassSpecial = null;
                float runMassMin = 0f;
                float runMassMax = 0f;
                string runMassExact = null;
                int runMassCount = 0;
                if (wantMass) massSb.Clear();

                int worldY = world.WorldOffset.y + y;
                for (int x = left; x < left + width; x++)
                {
                    int cell = Grid.XYToCell(world.WorldOffset.x + x, worldY);
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        if (wantElements)
                        {
                            if (runCharCount == 0) { runChar = '?'; runCharCount = 1; }
                            else if (runChar == '?') runCharCount++;
                            else { AppendRunChar(rowSb, runChar, runCharCount); runChar = '?'; runCharCount = 1; }
                        }
                        if (wantTemp)
                            PushTempSpecial(tempSb, "?", ref runTempSpecial, ref runTempMin, ref runTempMax, ref runTempCount);
                        if (wantMass)
                            PushMassSpecial(massSb, "?", exact, ref runMassSpecial, ref runMassMin, ref runMassMax, ref runMassExact, ref runMassCount);
                        continue;
                    }

                    Element element = (wantElements || wantTemp || wantMass) ? Grid.Element[cell] : null;
                    if (wantElements)
                    {
                        if (!symbolOf.TryGetValue(element, out char symbol))
                        {
                            symbol = element.IsVacuum ? '.' : symbolOf.Count < Symbols.Length ? Symbols[symbolOf.Count] : '#';
                            symbolOf[element] = symbol;
                        }
                        cellsOf[element] = cellsOf.TryGetValue(element, out int count) ? count + 1 : 1;
                        if (runCharCount == 0) { runChar = symbol; runCharCount = 1; }
                        else if (symbol == runChar) runCharCount++;
                        else { AppendRunChar(rowSb, runChar, runCharCount); runChar = symbol; runCharCount = 1; }
                    }

                    if (wantTemp)
                    {
                        if (element.IsVacuum)
                            PushTempSpecial(tempSb, "-", ref runTempSpecial, ref runTempMin, ref runTempMax, ref runTempCount);
                        else
                        {
                            int tempC = (int)Math.Round(Grid.Temperature[cell] - 273.15f);
                            if (runTempCount > 0 && runTempSpecial == null)
                            {
                                int nMin = tempC < runTempMin ? tempC : runTempMin;
                                int nMax = tempC > runTempMax ? tempC : runTempMax;
                                if (exact ? (nMin == nMax) : (nMax - nMin <= DefaultTempToleranceC * 2))
                                {
                                    runTempMin = nMin;
                                    runTempMax = nMax;
                                    runTempCount++;
                                }
                                else
                                {
                                    FlushTempRun(tempSb, runTempSpecial, runTempMin, runTempMax, runTempCount);
                                    runTempMin = runTempMax = tempC;
                                    runTempCount = 1;
                                }
                            }
                            else
                            {
                                if (runTempCount > 0) FlushTempRun(tempSb, runTempSpecial, runTempMin, runTempMax, runTempCount);
                                runTempSpecial = null;
                                runTempMin = runTempMax = tempC;
                                runTempCount = 1;
                            }
                        }
                    }

                    if (wantMass)
                    {
                        if (element.IsVacuum)
                            PushMassSpecial(massSb, "-", exact, ref runMassSpecial, ref runMassMin, ref runMassMax, ref runMassExact, ref runMassCount);
                        else
                        {
                            float mass = Grid.Mass[cell];
                            if (exact)
                            {
                                string tok = FormatMass(mass);
                                if (runMassCount > 0 && runMassSpecial == null && string.Equals(runMassExact, tok, StringComparison.Ordinal))
                                {
                                    runMassCount++;
                                }
                                else
                                {
                                    if (runMassCount > 0) FlushMassRun(massSb, true, runMassSpecial, runMassMin, runMassMax, runMassExact, runMassCount);
                                    runMassSpecial = null;
                                    runMassExact = tok;
                                    runMassCount = 1;
                                }
                            }
                            else
                            {
                                bool canMerge = false;
                                if (runMassCount > 0 && runMassSpecial == null)
                                {
                                    if (mass == 0f && runMassMin == 0f && runMassMax == 0f)
                                    {
                                        canMerge = true;
                                    }
                                    else if (mass > 0f && runMassMin > 0f)
                                    {
                                        float nMin = mass < runMassMin ? mass : runMassMin;
                                        float nMax = mass > runMassMax ? mass : runMassMax;
                                        if (nMax * massLo <= nMin * massHi)
                                        {
                                            runMassMin = nMin;
                                            runMassMax = nMax;
                                            canMerge = true;
                                        }
                                    }
                                }
                                if (canMerge)
                                {
                                    runMassCount++;
                                }
                                else
                                {
                                    if (runMassCount > 0) FlushMassRun(massSb, false, runMassSpecial, runMassMin, runMassMax, runMassExact, runMassCount);
                                    runMassSpecial = null;
                                    runMassMin = runMassMax = mass;
                                    runMassCount = 1;
                                }
                            }
                        }
                    }

                    if (wantSolids)
                    {
                        for (int i = 0; i < SolidLayers.Length; i++)
                        {
                            ObjectLayer layer = SolidLayers[i];
                            GameObject go = Grid.Objects[cell, (int)layer];
                            if (go != null && !objects.ContainsKey(go))
                                objects[go] = (x, y, layer == ObjectLayer.Plants);
                        }
                    }

                    if (wantLines)
                    {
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
                }

                if (wantElements)
                {
                    if (runCharCount > 0) AppendRunChar(rowSb, runChar, runCharCount);
                    AddRowWithDedup(rows, rowSb.ToString(), ref prevElemRow);
                }
                if (wantTemp)
                {
                    if (runTempCount > 0) FlushTempRun(tempSb, runTempSpecial, runTempMin, runTempMax, runTempCount);
                    AddRowWithDedup(temperatures, tempSb.ToString(), ref prevTempRow);
                }
                if (wantMass)
                {
                    if (runMassCount > 0) FlushMassRun(massSb, exact, runMassSpecial, runMassMin, runMassMax, runMassExact, runMassCount);
                    AddRowWithDedup(masses, massSb.ToString(), ref prevMassRow);
                }
            }

            // Build object groups, structure, and plants
            var structure = wantStructure ? new SortedDictionary<string, List<(int x, int y)>>(StringComparer.Ordinal) : null;
            var plants = wantPlants ? new SortedDictionary<string, List<(int x, int y)>>(StringComparer.Ordinal) : null;
            var detailed = wantObjects ? new List<AreaObject>() : null;
            var statusCounts = wantObjects ? new Dictionary<string, int>(StringComparer.Ordinal) : null;

            if (wantSolids)
            {
                foreach (KeyValuePair<GameObject, (int x, int y, bool isPlant)> pair in objects)
                {
                    GameObject go = pair.Key;
                    go.TryGetComponent(out KPrefabID kpid);
                    StatusInfo(go, out string statusText, out bool hasProblem, out _);
                    bool isPlant = pair.Value.isPlant || (kpid != null && (kpid.HasTag(GameTags.Plant) || kpid.HasTag(GameTags.PlantBranch)));

                    if (!hasProblem && isPlant)
                    {
                        if (wantPlants)
                        {
                            string id = kpid != null ? kpid.PrefabTag.Name : go.name;
                            if (!plants.TryGetValue(id, out var at)) plants[id] = at = new List<(int x, int y)>();
                            at.Add((pair.Value.x, pair.Value.y));
                        }
                    }
                    else if (!hasProblem && go.TryGetComponent(out BuildingComplete building) && IsStructure(building.Def))
                    {
                        if (wantStructure)
                        {
                            string id = kpid != null ? kpid.PrefabTag.Name : go.name;
                            if (!structure.TryGetValue(id, out var at)) structure[id] = at = new List<(int x, int y)>();
                            at.Add((pair.Value.x, pair.Value.y));
                        }
                    }
                    else if (wantObjects)
                    {
                        AreaObject item = BuildAreaObject(go, kpid, world, statusText, statusCounts);
                        detailed.Add(item);
                    }
                }
            }

            bool hasGrid = wantElements || wantTemp || wantMass;
            bool hasObjectsOut = detailed != null && detailed.Count > 0;
            bool hasStructureOut = structure != null && structure.Count > 0;
            bool hasPlantsOut = plants != null && plants.Count > 0;
            bool hasLinesOut = lines != null && lines.Count > 0;

            var result = new JObject
            {
                ["world"] = world.id,
                ["world_name"] = WorldName(world),
                ["x"] = left, ["y"] = bottom, ["w"] = width, ["h"] = height,
                ["layout"] = "",
            };
            if (unexplored > 0) result["unexplored"] = unexplored;

            if (wantElements)
            {
                var legend = new JObject();
                foreach (KeyValuePair<Element, char> pair in symbolOf)
                {
                    Element e = pair.Key;
                    string state = e.IsSolid ? "s" : e.IsLiquid ? "l" : e.IsGas ? "g" : "v";
                    legend[pair.Value.ToString()] = new JArray(e.id.ToString(), state, cellsOf[e]);
                }
                result["legend"] = legend;
                result["elements"] = rows;
            }
            if (wantTemp) result["temperature_c"] = temperatures;
            if (wantMass) result["mass_kg"] = masses;

            bool hasStatusCodes = hasObjectsOut && AppendGroupedObjects(result, detailed, statusCounts);
            result["layout"] = BuildLayoutNote(hasGrid, wantElements, wantTemp, wantMass, exact, hasObjectsOut, hasStatusCodes, hasStructureOut || hasPlantsOut || hasLinesOut);

            if (hasStructureOut)
            {
                var obj = new JObject();
                foreach (var s in structure) obj[s.Key] = CompressCoords(s.Value);
                result["structure"] = obj;
            }
            if (hasPlantsOut)
            {
                var obj = new JObject();
                foreach (var p in plants) obj[p.Key] = CompressCoords(p.Value);
                result["plants"] = obj;
            }
            if (hasLinesOut)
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

        private static string BuildLayoutNote(bool hasGrid, bool wantElements, bool wantTemp, bool wantMass, bool exact,
            bool hasObjects, bool hasStatusCodes, bool hasRuns)
        {
            var parts = new List<string>(5);
            if (hasGrid) parts.Add("First row is y+h-1, last is y; columns start at x; = repeats previous row");
            if (wantElements) parts.Add("?=unexplored .=vacuum; legend=[id,state,cells]; RLE: nC in elements");
            if (wantTemp || wantMass)
            {
                parts.Add(exact
                    ? "v*n in numbers (exact; inspect x,y for decimals)"
                    : $"v*n in numbers (merged within ±{DefaultTempToleranceC}C / ±{(int)(DefaultMassToleranceFraction * 100)}% mass; pass exact=true for exact values)");
            }
            if (hasObjects)
            {
                parts.Add(hasStatusCodes
                    ? "objects: prefab mat size -> id@x,y tempC state rot pN status (sN in statuses, pri defaults 5)"
                    : "objects: prefab mat size -> id@x,y tempC state rot pN status (pri defaults 5)");
            }
            if (hasRuns) parts.Add("runs: x1-x2,y or x,y1-y2");
            return parts.Count > 0 ? string.Join("; ", parts) + "." : "Empty selection.";
        }

        private static void PushTempSpecial(StringBuilder sb, string special, ref string runSpecial,
            ref int runMin, ref int runMax, ref int runCount)
        {
            if (runCount > 0 && runSpecial == special) { runCount++; return; }
            if (runCount > 0) FlushTempRun(sb, runSpecial, runMin, runMax, runCount);
            runSpecial = special;
            runCount = 1;
        }

        private static void FlushTempRun(StringBuilder sb, string runSpecial, int runMin, int runMax, int runCount)
        {
            string tok = runSpecial ?? ((int)Math.Round((runMin + runMax) * 0.5)).ToString(CultureInfo.InvariantCulture);
            AppendRunToken(sb, tok, runCount);
        }

        private static void PushMassSpecial(StringBuilder sb, string special, bool exact, ref string runSpecial,
            ref float runMin, ref float runMax, ref string runExact, ref int runCount)
        {
            if (runCount > 0 && runSpecial == special) { runCount++; return; }
            if (runCount > 0) FlushMassRun(sb, exact, runSpecial, runMin, runMax, runExact, runCount);
            runSpecial = special;
            runExact = null;
            runCount = 1;
        }

        private static void FlushMassRun(StringBuilder sb, bool exact, string runSpecial,
            float runMin, float runMax, string runExact, int runCount)
        {
            string tok = runSpecial ?? (exact ? runExact : FormatMass((runMin + runMax) * 0.5f));
            AppendRunToken(sb, tok, runCount);
        }

        private static AreaObject BuildAreaObject(GameObject go, KPrefabID kpid, WorldContainer world,
            string statusText, Dictionary<string, int> statusCounts)
        {
            int id = kpid != null ? kpid.InstanceID : 0;
            string prefab = kpid != null ? kpid.PrefabTag.Name : go.name;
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
            bool hasTemp = false;
            int tempC = 0;
            if (go.TryGetComponent(out PrimaryElement material))
            {
                mat = material.ElementID.ToString();
                float kelvin = material.Temperature;
                if (!float.IsNaN(kelvin) && !float.IsInfinity(kelvin))
                {
                    hasTemp = true;
                    tempC = (int)Math.Round(kelvin - 273.15f);
                }
            }

            int pri = 5;
            if (go.TryGetComponent(out Prioritizable prioritizable) && prioritizable.IsPrioritizable())
                pri = prioritizable.GetMasterPriority().priority_value;

            string[] statusParts = null;
            if (!string.IsNullOrEmpty(statusText))
            {
                statusParts = statusText.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < statusParts.Length; i++)
                {
                    string part = statusParts[i];
                    statusCounts[part] = statusCounts.TryGetValue(part, out int cnt) ? cnt + 1 : 1;
                }
            }

            var keySb = new StringBuilder(prefab);
            if (!string.IsNullOrEmpty(mat)) { keySb.Append(' '); keySb.Append(mat); }
            if (!string.IsNullOrEmpty(size)) { keySb.Append(' '); keySb.Append(size); }

            return new AreaObject(id, keySb.ToString(), gx - world.WorldOffset.x, gy - world.WorldOffset.y,
                hasTemp, tempC, state, rot, pri, statusParts);
        }

        private static bool AppendGroupedObjects(JObject result, List<AreaObject> detailed, Dictionary<string, int> statusCounts)
        {
            // Deduplicate repeated status clauses with deterministic alphabetical codes so `since` stays stable.
            var repeatedStatuses = new List<string>();
            foreach (KeyValuePair<string, int> kv in statusCounts)
            {
                int count = kv.Value;
                if (count < 2) continue;
                if (kv.Key.Length * count > kv.Key.Length + 4 * (count + 1) + 3)
                    repeatedStatuses.Add(kv.Key);
            }
            repeatedStatuses.Sort(StringComparer.Ordinal);

            var statusCode = new Dictionary<string, string>(repeatedStatuses.Count, StringComparer.Ordinal);
            if (repeatedStatuses.Count > 0)
            {
                var legend = new JObject();
                for (int i = 0; i < repeatedStatuses.Count; i++)
                {
                    string code = "s" + (i + 1).ToString(CultureInfo.InvariantCulture);
                    statusCode[repeatedStatuses[i]] = code;
                    legend[code] = repeatedStatuses[i];
                }
                result["statuses"] = legend;
            }

            var groups = new SortedDictionary<string, List<AreaObject>>(StringComparer.Ordinal);
            for (int i = 0; i < detailed.Count; i++)
            {
                AreaObject item = detailed[i];
                if (!groups.TryGetValue(item.GroupKey, out var list))
                    groups[item.GroupKey] = list = new List<AreaObject>();
                list.Add(item);
            }

            var objectsObj = new JObject();
            var entrySb = new StringBuilder(64);
            foreach (KeyValuePair<string, List<AreaObject>> group in groups)
            {
                List<AreaObject> items = group.Value;
                items.Sort((a, b) =>
                {
                    int cmp = b.Y.CompareTo(a.Y);
                    if (cmp != 0) return cmp;
                    cmp = a.X.CompareTo(b.X);
                    return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
                });

                var arr = new JArray();
                for (int i = 0; i < items.Count; i++)
                {
                    AreaObject item = items[i];
                    entrySb.Clear();
                    entrySb.Append(item.Id).Append('@').Append(item.X).Append(',').Append(item.Y);
                    if (item.HasTemp) entrySb.Append(' ').Append(item.TempC).Append('C');
                    if (item.State != null) entrySb.Append(' ').Append(item.State);
                    if (item.Rot != null) entrySb.Append(' ').Append(item.Rot);
                    if (item.Priority != 5) entrySb.Append(" p").Append(item.Priority);
                    if (item.StatusParts != null && item.StatusParts.Length > 0)
                    {
                        entrySb.Append(' ');
                        for (int s = 0; s < item.StatusParts.Length; s++)
                        {
                            if (s > 0) entrySb.Append("; ");
                            string part = item.StatusParts[s];
                            entrySb.Append(statusCode.TryGetValue(part, out string code) ? code : part);
                        }
                    }
                    arr.Add(entrySb.ToString());
                }
                objectsObj[group.Key] = arr;
            }
            result["objects"] = objectsObj;
            return repeatedStatuses.Count > 0;
        }

        /// <summary>Tiles, back walls, ladders and poles: what matters is only where they are.</summary>
        private static bool IsStructure(BuildingDef def) => def.IsTilePiece || def.ObjectLayer == ObjectLayer.Backwall
            || def.BuildingComplete.TryGetComponent(out Ladder _);
    }
}
