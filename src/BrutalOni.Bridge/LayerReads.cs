using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        // Mask bits per cell (1 byte):
        //   0x00 = unexplored (fog of war; no layer data is sent for this cell)
        //   0x01 = explored
        //   0x02 = natural solid tile
        //   0x04 = built foundation/mesh/airflow/insulated tile
        //   0x08 = door
        //   0x10 = ladder / fire pole
        //   0x20 = building footprint
        //   0x40 = open liquid
        //   0x80 = vacuum
        private const byte MaskExplored = 0x01;
        private const byte MaskNaturalSolid = 0x02;
        private const byte MaskBuiltTile = 0x04;
        private const byte MaskDoor = 0x08;
        private const byte MaskLadder = 0x10;
        private const byte MaskBuilding = 0x20;
        private const byte MaskLiquid = 0x40;
        private const byte MaskVacuum = 0x80;

        private const short Int16NoData = short.MinValue;       // -32768
        private const short Int16SolidDecor = short.MinValue + 1; // -32767
        private const ushort UInt16NoData = ushort.MaxValue;    // 65535

        private static string CanonicalLayer(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "temperature":
                case "temp":
                    return "temperature";
                case "materials":
                case "material":
                case "elements":
                case "mat":
                    return "materials";
                case "oxygen":
                case "o2":
                case "gas":
                case "pressure":
                    return "oxygen";
                case "germs":
                case "germ":
                case "disease":
                    return "germs";
                case "light":
                case "lux":
                    return "light";
                case "radiation":
                case "rads":
                case "rad":
                    return "radiation";
                case "decor":
                    return "decor";
                default:
                    return null;
            }
        }

        private static JToken OptionalNumber(JObject args, string key)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float) return value;
            throw new BridgeException($"'{key}' must be a number.");
        }

        /// <summary>
        /// Reads one full-planetoid or cropped layer as compact deflate-compressed binary arrays.
        /// Purely read-only: never touches camera or overlay state, and omits all data for unexplored tiles.
        /// </summary>
        private static JToken Layer(JObject args)
        {
            string requested = Text(args, "layer");
            string layer = CanonicalLayer(requested);
            if (layer == null)
            {
                throw new BridgeException(
                    "Unknown or missing 'layer'. Valid: temperature, materials, oxygen, germs, light, radiation, decor.");
            }

            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            int left = Int(args, "x", 0, 0, world.Width - 1);
            int bottom = Int(args, "y", 0, 0, world.Height - 1);
            int width = Math.Min(Int(args, "width", world.Width - left, 1, world.Width), world.Width - left);
            int height = Math.Min(Int(args, "height", world.Height - bottom, 1, world.Height), world.Height - bottom);

            JToken minArg = OptionalNumber(args, "min");
            JToken maxArg = OptionalNumber(args, "max");

            int count = width * height;
            var mask = new byte[count];
            int unexplored = 0;

            int ox = world.WorldOffset.x;
            int oy = world.WorldOffset.y;

            var result = new JObject
            {
                ["layer"] = layer,
                ["colony_id"] = ColonyId(),
                ["time_s"] = Num(GameClock.Instance.GetTime(), 1),
                ["world"] = world.id,
                ["world_name"] = WorldName(world),
                ["world_w"] = world.Width,
                ["world_h"] = world.Height,
                ["x"] = left,
                ["y"] = bottom,
                ["w"] = width,
                ["h"] = height,
                ["encoding"] = "deflate_b64",
            };
            if (minArg != null) result["min"] = minArg;
            if (maxArg != null) result["max"] = maxArg;

            switch (layer)
            {
                case "temperature":
                    ReadTemperature(ox, oy, left, bottom, width, height, mask, ref unexplored, result);
                    break;
                case "materials":
                    ReadMaterials(ox, oy, left, bottom, width, height, mask, ref unexplored, result);
                    break;
                case "oxygen":
                    ReadOxygen(ox, oy, left, bottom, width, height, mask, ref unexplored, result);
                    break;
                case "germs":
                    ReadGerms(ox, oy, left, bottom, width, height, mask, ref unexplored, result);
                    break;
                case "light":
                    ReadLight(ox, oy, left, bottom, width, height, mask, ref unexplored, result);
                    break;
                case "radiation":
                    ReadRadiation(ox, oy, left, bottom, width, height, mask, ref unexplored, result);
                    break;
                case "decor":
                    ReadDecor(ox, oy, left, bottom, width, height, mask, ref unexplored, result);
                    break;
            }

            result["unexplored"] = unexplored;
            result["mask_z"] = CompressBase64(mask);

            // Revealed geysers inside the viewport serve as useful geographic landmarks.
            var landmarks = CollectLandmarks(world, left, bottom, width, height);
            if (landmarks.Count > 0) result["landmarks"] = landmarks;

            return result;
        }

        private static byte ComputeMask(int cell, Element element)
        {
            byte m = MaskExplored;
            bool builtTile = Grid.Objects[cell, (int)ObjectLayer.FoundationTile] != null;
            if (builtTile) m |= MaskBuiltTile;
            else if (Grid.Solid[cell]) m |= MaskNaturalSolid;

            if (Grid.HasDoor[cell]) m |= MaskDoor;
            if (Grid.Objects[cell, (int)ObjectLayer.LadderTile] != null) m |= MaskLadder;
            if (Grid.Objects[cell, (int)ObjectLayer.Building] != null) m |= MaskBuilding;

            if (element.IsVacuum) m |= MaskVacuum;
            else if (!Grid.Solid[cell] && element.IsLiquid) m |= MaskLiquid;
            return m;
        }

        private static void ReadTemperature(
            int ox, int oy, int left, int bottom, int width, int height,
            byte[] mask, ref int unexplored, JObject result)
        {
            var raw = new byte[width * height * 2];
            int idx = 0;
            for (int row = 0; row < height; row++)
            {
                int worldY = oy + bottom + height - 1 - row;
                int rowBase = Grid.XYToCell(ox + left, worldY);
                for (int col = 0; col < width; col++, idx++)
                {
                    int cell = rowBase + col;
                    short val;
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        val = Int16NoData;
                    }
                    else
                    {
                        Element el = Grid.Element[cell];
                        mask[idx] = ComputeMask(cell, el);
                        // Neutronium is always near absolute zero and passes no heat on; its value would only stretch the scale.
                        if (el.IsVacuum || el.id == SimHashes.Unobtanium)
                        {
                            val = Int16NoData;
                        }
                        else
                        {
                            float scaled = (Grid.Temperature[cell] - 273.15f) * 10f;
                            if (scaled < -32766f) val = -32766;
                            else if (scaled > 32767f) val = 32767;
                            else val = (short)Math.Round(scaled);
                        }
                    }
                    int off = idx * 2;
                    raw[off] = (byte)(val & 0xFF);
                    raw[off + 1] = (byte)((val >> 8) & 0xFF);
                }
            }
            result["fmt"] = "i16";
            result["scale"] = 0.1;
            result["unit"] = "C";
            result["nodata"] = Int16NoData;
            result["values_z"] = CompressBase64(raw);
        }

        private static void ReadMaterials(
            int ox, int oy, int left, int bottom, int width, int height,
            byte[] mask, ref int unexplored, JObject result)
        {
            var raw = new byte[width * height];
            var indexOf = new Dictionary<Element, byte>();
            var elements = new List<Element>();
            var counts = new List<int>();

            int idx = 0;
            for (int row = 0; row < height; row++)
            {
                int worldY = oy + bottom + height - 1 - row;
                int rowBase = Grid.XYToCell(ox + left, worldY);
                for (int col = 0; col < width; col++, idx++)
                {
                    int cell = rowBase + col;
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        raw[idx] = 0;
                        continue;
                    }
                    Element el = Grid.Element[cell];
                    mask[idx] = ComputeMask(cell, el);
                    if (!indexOf.TryGetValue(el, out byte palIdx))
                    {
                        if (elements.Count < 254)
                        {
                            palIdx = (byte)(elements.Count + 1);
                            indexOf[el] = palIdx;
                            elements.Add(el);
                            counts.Add(1);
                        }
                        else
                        {
                            palIdx = 255;
                        }
                    }
                    else
                    {
                        counts[palIdx - 1]++;
                    }
                    raw[idx] = palIdx;
                }
            }

            var palette = new JArray();
            for (int i = 0; i < elements.Count; i++)
            {
                Element el = elements[i];
                string state = el.IsSolid ? "s" : el.IsLiquid ? "l" : el.IsGas ? "g" : "v";
                Color32 c = el.substance != null ? el.substance.uiColour : new Color32(160, 160, 160, 255);
                if (c.r == 0 && c.g == 0 && c.b == 0 && el.substance != null) c = el.substance.colour;
                palette.Add(new JArray(i + 1, el.id.ToString(), state, c.r, c.g, c.b, counts[i]));
            }
            result["fmt"] = "u8";
            result["palette"] = palette;
            result["values_z"] = CompressBase64(raw);
        }

        private static byte GasCategory(Element el)
        {
            if (el.IsVacuum) return 3;
            if (el.IsSolid) return 1;
            if (el.IsLiquid) return 2;
            switch (el.id)
            {
                case SimHashes.Oxygen: return 4;
                case SimHashes.ContaminatedOxygen: return 5;
                case SimHashes.CarbonDioxide: return 6;
                case SimHashes.Hydrogen: return 7;
                case SimHashes.ChlorineGas: return 8;
                case SimHashes.Methane: return 9;
                case SimHashes.Steam: return 10;
                default: return 11;
            }
        }

        private static void ReadOxygen(
            int ox, int oy, int left, int bottom, int width, int height,
            byte[] mask, ref int unexplored, JObject result)
        {
            var massRaw = new byte[width * height * 2];
            var catRaw = new byte[width * height];
            int idx = 0;
            for (int row = 0; row < height; row++)
            {
                int worldY = oy + bottom + height - 1 - row;
                int rowBase = Grid.XYToCell(ox + left, worldY);
                for (int col = 0; col < width; col++, idx++)
                {
                    int cell = rowBase + col;
                    ushort grams = 0;
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        catRaw[idx] = 0;
                    }
                    else
                    {
                        Element el = Grid.Element[cell];
                        mask[idx] = ComputeMask(cell, el);
                        byte cat = GasCategory(el);
                        catRaw[idx] = cat;
                        if (cat >= 4)
                        {
                            float g = Grid.Mass[cell] * 1000f;
                            if (g <= 0f) grams = 0;
                            else if (g >= 65535f) grams = 65535;
                            else grams = (ushort)Math.Round(g);
                        }
                    }
                    int off = idx * 2;
                    massRaw[off] = (byte)(grams & 0xFF);
                    massRaw[off + 1] = (byte)((grams >> 8) & 0xFF);
                }
            }
            result["fmt"] = "u16";
            result["scale"] = 1;
            result["unit"] = "g";
            result["values_z"] = CompressBase64(massRaw);
            result["cat_z"] = CompressBase64(catRaw);
        }

        private static void ReadGerms(
            int ox, int oy, int left, int bottom, int width, int height,
            byte[] mask, ref int unexplored, JObject result)
        {
            var countRaw = new byte[width * height * 4];
            var catRaw = new byte[width * height];
            var diseases = Db.Get().Diseases;
            var cellCounts = new int[diseases.Count];
            var maxCounts = new int[diseases.Count];

            int idx = 0;
            for (int row = 0; row < height; row++)
            {
                int worldY = oy + bottom + height - 1 - row;
                int rowBase = Grid.XYToCell(ox + left, worldY);
                for (int col = 0; col < width; col++, idx++)
                {
                    int cell = rowBase + col;
                    int germs = 0;
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        catRaw[idx] = 0;
                    }
                    else
                    {
                        Element el = Grid.Element[cell];
                        mask[idx] = ComputeMask(cell, el);
                        byte dIdx = Grid.DiseaseIdx[cell];
                        int dCount = Grid.DiseaseCount[cell];
                        if (dIdx != byte.MaxValue && dIdx < diseases.Count && dCount > 0)
                        {
                            catRaw[idx] = (byte)(dIdx + 1);
                            germs = dCount;
                            cellCounts[dIdx]++;
                            if (dCount > maxCounts[dIdx]) maxCounts[dIdx] = dCount;
                        }
                    }
                    int off = idx * 4;
                    countRaw[off] = (byte)(germs & 0xFF);
                    countRaw[off + 1] = (byte)((germs >> 8) & 0xFF);
                    countRaw[off + 2] = (byte)((germs >> 16) & 0xFF);
                    countRaw[off + 3] = (byte)((germs >> 24) & 0xFF);
                }
            }

            var palette = new JArray();
            for (int i = 0; i < diseases.Count; i++)
            {
                if (cellCounts[i] == 0) continue;
                palette.Add(new JArray(i + 1, diseases[i].Id, Clean(diseases[i].Name), cellCounts[i], maxCounts[i]));
            }
            result["fmt"] = "i32";
            result["scale"] = 1;
            result["unit"] = "germs";
            result["palette"] = palette;
            result["values_z"] = CompressBase64(countRaw);
            result["cat_z"] = CompressBase64(catRaw);
        }

        private static void ReadLight(
            int ox, int oy, int left, int bottom, int width, int height,
            byte[] mask, ref int unexplored, JObject result)
        {
            var raw = new byte[width * height * 4];
            int idx = 0;
            for (int row = 0; row < height; row++)
            {
                int worldY = oy + bottom + height - 1 - row;
                int rowBase = Grid.XYToCell(ox + left, worldY);
                for (int col = 0; col < width; col++, idx++)
                {
                    int cell = rowBase + col;
                    int lux;
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        lux = -1;
                    }
                    else
                    {
                        mask[idx] = ComputeMask(cell, Grid.Element[cell]);
                        lux = Grid.LightIntensity[cell];
                    }
                    int off = idx * 4;
                    raw[off] = (byte)(lux & 0xFF);
                    raw[off + 1] = (byte)((lux >> 8) & 0xFF);
                    raw[off + 2] = (byte)((lux >> 16) & 0xFF);
                    raw[off + 3] = (byte)((lux >> 24) & 0xFF);
                }
            }
            result["fmt"] = "i32";
            result["scale"] = 1;
            result["unit"] = "lux";
            result["nodata"] = -1;
            result["values_z"] = CompressBase64(raw);
        }

        private static void ReadRadiation(
            int ox, int oy, int left, int bottom, int width, int height,
            byte[] mask, ref int unexplored, JObject result)
        {
            var raw = new byte[width * height * 2];
            int idx = 0;
            for (int row = 0; row < height; row++)
            {
                int worldY = oy + bottom + height - 1 - row;
                int rowBase = Grid.XYToCell(ox + left, worldY);
                for (int col = 0; col < width; col++, idx++)
                {
                    int cell = rowBase + col;
                    ushort val;
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        val = UInt16NoData;
                    }
                    else
                    {
                        mask[idx] = ComputeMask(cell, Grid.Element[cell]);
                        float scaled = Grid.Radiation[cell] * 10f;
                        if (scaled <= 0f) val = 0;
                        else if (scaled >= 65534f) val = 65534;
                        else val = (ushort)Math.Round(scaled);
                    }
                    int off = idx * 2;
                    raw[off] = (byte)(val & 0xFF);
                    raw[off + 1] = (byte)((val >> 8) & 0xFF);
                }
            }
            result["fmt"] = "u16";
            result["scale"] = 0.1;
            result["unit"] = "rads";
            result["nodata"] = UInt16NoData;
            result["values_z"] = CompressBase64(raw);
        }

        private static void ReadDecor(
            int ox, int oy, int left, int bottom, int width, int height,
            byte[] mask, ref int unexplored, JObject result)
        {
            var raw = new byte[width * height * 2];
            int idx = 0;
            for (int row = 0; row < height; row++)
            {
                int worldY = oy + bottom + height - 1 - row;
                int rowBase = Grid.XYToCell(ox + left, worldY);
                for (int col = 0; col < width; col++, idx++)
                {
                    int cell = rowBase + col;
                    short val;
                    if (!Grid.IsVisible(cell))
                    {
                        unexplored++;
                        val = Int16NoData;
                    }
                    else
                    {
                        Element el = Grid.Element[cell];
                        mask[idx] = ComputeMask(cell, el);
                        if (Grid.Solid[cell])
                        {
                            val = Int16SolidDecor;
                        }
                        else
                        {
                            float d = GameUtil.GetDecorAtCell(cell);
                            if (d < -32766f) val = -32766;
                            else if (d > 32767f) val = 32767;
                            else val = (short)Math.Round(d);
                        }
                    }
                    int off = idx * 2;
                    raw[off] = (byte)(val & 0xFF);
                    raw[off + 1] = (byte)((val >> 8) & 0xFF);
                }
            }
            result["fmt"] = "i16";
            result["scale"] = 1;
            result["unit"] = "decor";
            result["nodata"] = Int16NoData;
            result["solid_nodata"] = Int16SolidDecor;
            result["values_z"] = CompressBase64(raw);
        }

        private static JArray CollectLandmarks(WorldContainer world, int left, int bottom, int width, int height)
        {
            var landmarks = new JArray();
            int right = left + width;
            int top = bottom + height;
            foreach (Geyser geyser in ItemsOn(Components.Geysers, world.id))
            {
                int cell = Grid.PosToCell(geyser);
                if (!Grid.IsVisible(cell)) continue;
                Grid.CellToXY(cell, out int gx, out int gy);
                int lx = gx - world.WorldOffset.x;
                int ly = gy - world.WorldOffset.y;
                if (lx >= left && lx < right && ly >= bottom && ly < top)
                    landmarks.Add(new JArray(lx, ly, Clean(geyser.GetProperName())));
            }
            return landmarks;
        }

        private static string CompressBase64(byte[] data)
        {
            using (var ms = new MemoryStream(data.Length / 3 + 64))
            {
                using (var ds = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                {
                    ds.Write(data, 0, data.Length);
                }
                return Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
    }
}
