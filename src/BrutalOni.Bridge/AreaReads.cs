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
                    ? "Rows top-to-bottom from x; ?=unexplored .=vacuum; legend=[id,state,cells]; RLE: nC in elements, v*n in numbers (inspect x,y for exact values); runs: x1-x2,y or x,y1-y2; pri defaults 5."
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
    }
}
