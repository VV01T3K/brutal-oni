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
        private const int DefaultQueryLimit = 60;
        private const int MaxQueryLimit = 500;
        private const int MaxQueryElementsShown = 12;

        private static bool IsAreaQuery(JObject args)
        {
            return Text(args, "element") != null
                || HasArg(args, "min_c")
                || HasArg(args, "max_c")
                || HasArg(args, "min_kg")
                || HasArg(args, "max_kg")
                || Text(args, "line") != null;
        }

        private static bool HasArg(JObject args, string key)
        {
            JToken value = args[key];
            return value != null && value.Type != JTokenType.Null;
        }

        private static float? OptionalFloat(JObject args, string key)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type != JTokenType.Integer && value.Type != JTokenType.Float)
                throw new BridgeException($"'{key}' must be a number.");
            float num = value.Value<float>();
            if (float.IsNaN(num) || float.IsInfinity(num))
                throw new BridgeException($"'{key}' must be a finite number.");
            return num;
        }

        private static JToken AreaQuery(JObject args)
        {
            if (HasArg(args, "layers"))
                throw new BridgeException("'layers' chooses map layers and cannot be combined with query filters (element, min_c, max_c, min_kg, max_kg, line).");

            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            int left = Int(args, "x", 0, 0, world.Width - 1);
            int bottom = Int(args, "y", 0, 0, world.Height - 1);
            int width = Math.Min(Int(args, "width", world.Width - left, 1, world.Width), world.Width - left);
            int height = Math.Min(Int(args, "height", world.Height - bottom, 1, world.Height), world.Height - bottom);
            int right = left + width;
            int top = bottom + height;
            int limit = Int(args, "limit", DefaultQueryLimit, 1, MaxQueryLimit);

            string elementQuery = Text(args, "element");
            float? minC = OptionalFloat(args, "min_c");
            float? maxC = OptionalFloat(args, "max_c");
            float? minKg = OptionalFloat(args, "min_kg");
            float? maxKg = OptionalFloat(args, "max_kg");
            string lineQuery = Text(args, "line");

            if (minC.HasValue && maxC.HasValue && minC.Value > maxC.Value)
                throw new BridgeException("'min_c' cannot be greater than 'max_c'.");
            if (minKg.HasValue && maxKg.HasValue && minKg.Value > maxKg.Value)
                throw new BridgeException("'min_kg' cannot be greater than 'max_kg'.");

            List<Element> allElements = ElementLoader.elements;
            int elemCount = allElements.Count;
            ushort vacuumIdx = ushort.MaxValue;
            for (int i = 0; i < elemCount; i++)
            {
                if (allElements[i].IsVacuum) { vacuumIdx = (ushort)i; break; }
            }

            bool[] elemMask = null;
            bool elemExplicitlyMatchesVacuum = false;
            if (elementQuery != null)
                elemMask = BuildElementMask(allElements, elementQuery, out elemExplicitlyMatchesVacuum);

            List<(ObjectLayer layer, string name)> selectedLines = lineQuery != null ? ParseLineFilter(lineQuery) : null;

            bool hasTempFilter = minC.HasValue || maxC.HasValue;
            bool excludeVacuumForTemp = hasTempFilter && !elemExplicitlyMatchesVacuum;
            float minK = minC.HasValue ? minC.Value + 273.15f : float.NegativeInfinity;
            float maxK = maxC.HasValue ? maxC.Value + 273.15f : float.PositiveInfinity;
            bool hasMassFilter = minKg.HasValue || maxKg.HasValue;
            float loKg = minKg.HasValue ? minKg.Value : float.NegativeInfinity;
            float hiKg = maxKg.HasValue ? maxKg.Value : float.PositiveInfinity;

            bool fog = PropertyTextures.IsFogOfWarEnabled;
            byte[] visible = Grid.Visible;
            int worldOffsetX = world.WorldOffset.x;
            int worldOffsetY = world.WorldOffset.y;
            int gridWidth = Grid.WidthInCells;

            var queryEcho = new JObject();
            if (elementQuery != null) queryEcho["element"] = elementQuery;
            if (minC.HasValue) queryEcho["min_c"] = Num(minC.Value, 1);
            if (maxC.HasValue) queryEcho["max_c"] = Num(maxC.Value, 1);
            if (minKg.HasValue) queryEcho["min_kg"] = Num(minKg.Value, 2);
            if (maxKg.HasValue) queryEcho["max_kg"] = Num(maxKg.Value, 2);
            if (lineQuery != null) queryEcho["line"] = lineQuery;

            var result = new JObject
            {
                ["world"] = world.id,
                ["world_name"] = WorldName(world),
                ["scope"] = new JObject { ["x"] = left, ["y"] = bottom, ["w"] = width, ["h"] = height },
                ["query"] = queryEcho,
            };

            if (selectedLines != null)
            {
                RunLineQuery(result, world, left, bottom, right, top, limit, selectedLines,
                    elemMask, elemCount, vacuumIdx, excludeVacuumForTemp, hasTempFilter, minK, maxK,
                    hasMassFilter, loKg, hiKg, fog, visible, worldOffsetX, worldOffsetY, allElements);
                return result;
            }

            // Full-grid streaming scan: zero allocations in inner loop, O(cells) time, O(width + limit) memory.
            int scanned = 0;
            int unexplored = 0;
            int matched = 0;
            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
            float foundMinK = float.PositiveInfinity, foundMaxK = float.NegativeInfinity;
            float foundMinKg = float.PositiveInfinity, foundMaxKg = float.NegativeInfinity;
            bool hasNonVacuumStats = false;
            var elemCounts = new int[elemCount];
            var runs = new RunAccumulator(limit);

            for (int y = bottom; y < top; y++)
            {
                int rowBase = (worldOffsetY + y) * gridWidth + worldOffsetX;
                int runStart = -1;

                for (int x = left; x < right; x++)
                {
                    int cell = rowBase + x;
                    if (fog && visible[cell] == 0)
                    {
                        unexplored++;
                        if (runStart >= 0) { runs.AddHorizontal(runStart, x - 1, y); runStart = -1; }
                        continue;
                    }
                    scanned++;

                    ushort elemIdx = Grid.ElementIdx[cell];
                    if (elemIdx >= elemCount)
                    {
                        if (runStart >= 0) { runs.AddHorizontal(runStart, x - 1, y); runStart = -1; }
                        continue;
                    }
                    if (elemMask != null && !elemMask[elemIdx])
                    {
                        if (runStart >= 0) { runs.AddHorizontal(runStart, x - 1, y); runStart = -1; }
                        continue;
                    }
                    if (excludeVacuumForTemp && elemIdx == vacuumIdx)
                    {
                        if (runStart >= 0) { runs.AddHorizontal(runStart, x - 1, y); runStart = -1; }
                        continue;
                    }

                    float tempK = Grid.Temperature[cell];
                    if (hasTempFilter && (tempK < minK || tempK > maxK))
                    {
                        if (runStart >= 0) { runs.AddHorizontal(runStart, x - 1, y); runStart = -1; }
                        continue;
                    }

                    float mass = Grid.Mass[cell];
                    if (hasMassFilter && (mass < loKg || mass > hiKg))
                    {
                        if (runStart >= 0) { runs.AddHorizontal(runStart, x - 1, y); runStart = -1; }
                        continue;
                    }

                    matched++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    elemCounts[elemIdx]++;

                    if (elemIdx != vacuumIdx)
                    {
                        hasNonVacuumStats = true;
                        if (tempK < foundMinK) foundMinK = tempK;
                        if (tempK > foundMaxK) foundMaxK = tempK;
                        if (mass < foundMinKg) foundMinKg = mass;
                        if (mass > foundMaxKg) foundMaxKg = mass;
                    }

                    if (runStart < 0) runStart = x;
                }

                if (runStart >= 0) runs.AddHorizontal(runStart, right - 1, y);
                runs.FinishRow(y);
            }

            runs.FinishAll();

            result["scanned"] = scanned;
            if (unexplored > 0) result["unexplored"] = unexplored;
            result["matched"] = matched;
            if (matched == 0) return result;

            AppendMatchStats(result, minX, maxX, minY, maxY, hasNonVacuumStats, foundMinK, foundMaxK, foundMinKg, foundMaxKg, elemCounts, allElements);
            result["runs"] = runs.Format(out bool truncated);
            result["format"] = excludeVacuumForTemp
                ? "runs: x,y | x1-x2,y | x,y1-y2 | x1-x2,y1-y2; temp filter excludes vacuum"
                : "runs: x,y | x1-x2,y | x,y1-y2 | x1-x2,y1-y2";
            if (truncated)
                result["truncated"] = $"runs capped at limit={limit}; pass higher limit (up to {MaxQueryLimit}) or narrower x,y,width,height";
            return result;
        }

        private static void RunLineQuery(
            JObject result, WorldContainer world, int left, int bottom, int right, int top, int limit,
            List<(ObjectLayer layer, string name)> selectedLines,
            bool[] elemMask, int elemCount, ushort vacuumIdx, bool excludeVacuumForTemp,
            bool hasTempFilter, float minK, float maxK, bool hasMassFilter, float loKg, float hiKg,
            bool fog, byte[] visible, int worldOffsetX, int worldOffsetY, List<Element> allElements)
        {
            byte worldId = (byte)world.id;
            byte[] worldIdx = Grid.WorldIdx;
            int matched = 0;
            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
            float foundMinK = float.PositiveInfinity, foundMaxK = float.NegativeInfinity;
            float foundMinKg = float.PositiveInfinity, foundMaxKg = float.NegativeInfinity;
            bool hasNonVacuumStats = false;
            var elemCounts = new int[elemCount];
            HashSet<int> countedCells = selectedLines.Count > 1 ? new HashSet<int>() : null;

            var byLayer = new SortedDictionary<string, SortedDictionary<string, List<(int x, int y)>>>(StringComparer.Ordinal);

            for (int l = 0; l < selectedLines.Count; l++)
            {
                (ObjectLayer layer, string layerName) = selectedLines[l];
                Dictionary<int, GameObject> layerDict = Grid.ObjectLayers[(int)layer];
                if (layerDict == null || layerDict.Count == 0) continue;

                SortedDictionary<string, List<(int x, int y)>> byPrefab = null;

                foreach (KeyValuePair<int, GameObject> kv in layerDict)
                {
                    int cell = kv.Key;
                    GameObject go = kv.Value;
                    if (go == null || (uint)cell >= (uint)worldIdx.Length) continue;
                    if (worldIdx[cell] != worldId) continue;

                    Grid.CellToXY(cell, out int gx, out int gy);
                    int x = gx - worldOffsetX;
                    int y = gy - worldOffsetY;
                    if (x < left || x >= right || y < bottom || y >= top) continue;
                    if (fog && visible[cell] == 0) continue;

                    ushort elemIdx = Grid.ElementIdx[cell];
                    if (elemIdx >= elemCount) continue;
                    if (elemMask != null && !elemMask[elemIdx]) continue;
                    if (excludeVacuumForTemp && elemIdx == vacuumIdx) continue;

                    float tempK = Grid.Temperature[cell];
                    if (hasTempFilter && (tempK < minK || tempK > maxK)) continue;

                    float mass = Grid.Mass[cell];
                    if (hasMassFilter && (mass < loKg || mass > hiKg)) continue;

                    string prefab = go.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : go.name;
                    if (byPrefab == null)
                    {
                        if (!byLayer.TryGetValue(layerName, out byPrefab))
                            byLayer[layerName] = byPrefab = new SortedDictionary<string, List<(int x, int y)>>(StringComparer.Ordinal);
                    }
                    if (!byPrefab.TryGetValue(prefab, out var pts))
                        byPrefab[prefab] = pts = new List<(int x, int y)>();
                    pts.Add((x, y));

                    if (countedCells == null || countedCells.Add(cell))
                    {
                        matched++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                        elemCounts[elemIdx]++;
                        if (elemIdx != vacuumIdx)
                        {
                            hasNonVacuumStats = true;
                            if (tempK < foundMinK) foundMinK = tempK;
                            if (tempK > foundMaxK) foundMaxK = tempK;
                            if (mass < foundMinKg) foundMinKg = mass;
                            if (mass > foundMaxKg) foundMaxKg = mass;
                        }
                    }
                }
            }

            result["matched"] = matched;
            if (matched == 0) return;

            AppendMatchStats(result, minX, maxX, minY, maxY, hasNonVacuumStats, foundMinK, foundMaxK, foundMinKg, foundMaxKg, elemCounts, allElements);

            bool anyTruncated = false;
            var linesObj = new JObject();
            foreach (var layerPair in byLayer)
            {
                var prefabObj = new JObject();
                foreach (var prefabPair in layerPair.Value)
                {
                    List<(int x, int y)> pts = prefabPair.Value;
                    string runsText;
                    bool truncated;
                    if (pts.Count <= 4096)
                    {
                        runsText = CompressCoords(pts, limit);
                        truncated = runsText.IndexOf("... (+", StringComparison.Ordinal) >= 0;
                    }
                    else
                    {
                        runsText = CompressPointsFast(pts, limit, out truncated);
                    }
                    if (truncated) anyTruncated = true;
                    prefabObj[prefabPair.Key] = new JObject
                    {
                        ["count"] = pts.Count,
                        ["runs"] = runsText,
                    };
                }
                linesObj[layerPair.Key] = prefabObj;
            }
            result["lines"] = linesObj;
            result["format"] = excludeVacuumForTemp
                ? "runs: x,y | x1-x2,y | x,y1-y2; temperature, mass and element are those of the tile around the line, not of its contents; vacuum left out"
                : "runs: x,y | x1-x2,y | x,y1-y2; temperature, mass and element are those of the tile around the line, not of its contents";
            if (anyTruncated)
                result["truncated"] = $"runs capped at limit={limit} per prefab; pass higher limit (up to {MaxQueryLimit}) or narrower x,y,width,height";
        }

        private static void AppendMatchStats(JObject result, int minX, int maxX, int minY, int maxY,
            bool hasNonVacuumStats, float foundMinK, float foundMaxK, float foundMinKg, float foundMaxKg,
            int[] elemCounts, List<Element> allElements)
        {
            result["bounds"] = (minX == maxX && minY == maxY)
                ? $"{minX},{minY}"
                : $"{minX}-{maxX},{minY}-{maxY}";

            if (hasNonVacuumStats)
            {
                result["temp_c"] = new JArray(Celsius(foundMinK, 1), Celsius(foundMaxK, 1));
                result["mass_kg"] = new JArray(Num(foundMinKg, 2), Num(foundMaxKg, 2));
            }

            var nonZero = new List<(string id, int count)>();
            for (int i = 0; i < elemCounts.Length; i++)
            {
                if (elemCounts[i] > 0) nonZero.Add((allElements[i].id.ToString(), elemCounts[i]));
            }
            nonZero.Sort((a, b) => b.count != a.count ? b.count.CompareTo(a.count) : string.CompareOrdinal(a.id, b.id));

            var elemObj = new JObject();
            int shown = Math.Min(nonZero.Count, MaxQueryElementsShown);
            for (int i = 0; i < shown; i++)
                elemObj[nonZero[i].id] = nonZero[i].count;
            if (nonZero.Count > shown)
            {
                int otherCells = 0;
                for (int i = shown; i < nonZero.Count; i++) otherCells += nonZero[i].count;
                elemObj[$"_other_{nonZero.Count - shown}_elements"] = otherCells;
            }
            result["elements"] = elemObj;
        }

        private static bool[] BuildElementMask(List<Element> allElements, string query, out bool matchesVacuum)
        {
            var mask = new bool[allElements.Count];
            matchesVacuum = false;
            string lower = query.ToLowerInvariant();
            bool byState = lower == "solid" || lower == "liquid" || lower == "gas" || lower == "vacuum";
            int matchedCount = 0;

            if (byState)
            {
                for (int i = 0; i < allElements.Count; i++)
                {
                    Element e = allElements[i];
                    bool hit = (lower == "solid" && e.IsSolid)
                        || (lower == "liquid" && e.IsLiquid)
                        || (lower == "gas" && e.IsGas)
                        || (lower == "vacuum" && e.IsVacuum);
                    if (hit)
                    {
                        mask[i] = true;
                        matchedCount++;
                        if (e.IsVacuum) matchesVacuum = true;
                    }
                }
                return mask;
            }

            // First try exact case-insensitive match on element id or cleaned display name.
            for (int i = 0; i < allElements.Count; i++)
            {
                Element e = allElements[i];
                if (string.Equals(e.id.ToString(), query, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Clean(e.name), query, StringComparison.OrdinalIgnoreCase))
                {
                    mask[i] = true;
                    matchedCount++;
                    if (e.IsVacuum) matchesVacuum = true;
                }
            }

            // Fallback to case-insensitive substring match.
            if (matchedCount == 0)
            {
                for (int i = 0; i < allElements.Count; i++)
                {
                    Element e = allElements[i];
                    if (Has(e.id.ToString(), query) || Has(Clean(e.name), query))
                    {
                        mask[i] = true;
                        matchedCount++;
                        if (e.IsVacuum) matchesVacuum = true;
                    }
                }
            }

            if (matchedCount == 0)
                throw new BridgeException($"No element matches '{query}'. Use an element id/name (e.g. Oxygen, DirtyWater) or state (solid, liquid, gas, vacuum).");
            return mask;
        }

        private static List<(ObjectLayer layer, string name)> ParseLineFilter(string query)
        {
            string[] parts = query.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                throw new BridgeException("'line' cannot be empty. Valid: wire, liquid_pipe, gas_pipe, rail, automation_wire, transit_tube, any.");

            var selected = new List<(ObjectLayer layer, string name)>(LineLayers.Length);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < parts.Length; i++)
            {
                string tok = parts[i].Trim().ToLowerInvariant();
                if (tok == "any" || tok == "all")
                {
                    selected.Clear();
                    selected.AddRange(LineLayers);
                    return selected;
                }
                bool found = false;
                for (int j = 0; j < LineLayers.Length; j++)
                {
                    if (LineLayers[j].name == tok)
                    {
                        if (seen.Add(tok)) selected.Add(LineLayers[j]);
                        found = true;
                        break;
                    }
                }
                if (!found)
                    throw new BridgeException($"Unknown line '{parts[i]}'. Valid: wire, liquid_pipe, gas_pipe, rail, automation_wire, transit_tube, any.");
            }
            return selected;
        }

        private static string CompressPointsFast(List<(int x, int y)> pts, int limit, out bool truncated)
        {
            pts.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            var acc = new RunAccumulator(limit);
            int curY = pts[0].y;
            int runStart = pts[0].x;
            int runEnd = pts[0].x;
            for (int i = 1; i < pts.Count; i++)
            {
                (int x, int y) = pts[i];
                if (y == curY && x == runEnd) continue;
                if (y == curY && x == runEnd + 1)
                {
                    runEnd = x;
                }
                else
                {
                    acc.AddHorizontal(runStart, runEnd, curY);
                    if (y != curY)
                    {
                        acc.FinishRow(curY);
                        curY = y;
                    }
                    runStart = runEnd = x;
                }
            }
            acc.AddHorizontal(runStart, runEnd, curY);
            acc.FinishRow(curY);
            acc.FinishAll();
            return acc.Format(out truncated);
        }

        /// <summary>
        /// Streaming row-by-row merger that joins contiguous horizontal runs and stacks identical
        /// [x1..x2] spans across consecutive y rows into vertical runs or 2D boxes (x1-x2,y1-y2).
        /// </summary>
        private sealed class RunAccumulator
        {
            private struct Box
            {
                internal int X1, X2, Y1, Y2;
            }

            private readonly int _limit;
            private readonly List<Box> _finished;
            private List<Box> _active;
            private List<Box> _next;
            private int _activeCursor;
            private int _activeY;
            private int _omittedCells;

            internal RunAccumulator(int limit)
            {
                _limit = limit;
                _finished = new List<Box>(Math.Min(limit, 64));
                _active = new List<Box>(32);
                _next = new List<Box>(32);
                _activeY = int.MinValue;
            }

            internal void AddHorizontal(int x1, int x2, int y)
            {
                // Flush any active spans from earlier rows if we jumped past y - 1.
                if (_active.Count > 0 && _activeY != y - 1)
                    FlushRemainingActive();

                // Advance active cursor past spans strictly before (x1, x2).
                while (_activeCursor < _active.Count && _active[_activeCursor].X1 < x1)
                {
                    EmitFinished(_active[_activeCursor]);
                    _activeCursor++;
                }

                if (_activeCursor < _active.Count && _active[_activeCursor].X1 == x1 && _active[_activeCursor].X2 == x2)
                {
                    Box extended = _active[_activeCursor];
                    extended.Y2 = y;
                    _next.Add(extended);
                    _activeCursor++;
                    return;
                }

                if (_finished.Count + _next.Count >= _limit)
                {
                    _omittedCells += x2 - x1 + 1;
                    return;
                }

                _next.Add(new Box { X1 = x1, X2 = x2, Y1 = y, Y2 = y });
            }

            internal void FinishRow(int y)
            {
                FlushRemainingActive();
                List<Box> swap = _active;
                _active = _next;
                _next = swap;
                _next.Clear();
                _activeCursor = 0;
                _activeY = y;
            }

            internal void FinishAll()
            {
                FlushRemainingActive();
            }

            private void FlushRemainingActive()
            {
                while (_activeCursor < _active.Count)
                {
                    EmitFinished(_active[_activeCursor]);
                    _activeCursor++;
                }
                _active.Clear();
                _activeCursor = 0;
            }

            private void EmitFinished(Box box)
            {
                if (_finished.Count < _limit)
                    _finished.Add(box);
                else
                    _omittedCells += (box.X2 - box.X1 + 1) * (box.Y2 - box.Y1 + 1);
            }

            internal string Format(out bool truncated)
            {
                truncated = _omittedCells > 0;
                var sb = new StringBuilder(_finished.Count * 12 + 24);
                for (int i = 0; i < _finished.Count; i++)
                {
                    if (i > 0) sb.Append(' ');
                    Box b = _finished[i];
                    sb.Append(b.X1);
                    if (b.X2 > b.X1) sb.Append('-').Append(b.X2);
                    sb.Append(',').Append(b.Y1);
                    if (b.Y2 > b.Y1) sb.Append('-').Append(b.Y2);
                }
                if (_omittedCells > 0)
                    sb.Append(" ... (+").Append(_omittedCells).Append(" more cells)");
                return sb.ToString();
            }
        }
    }
}
