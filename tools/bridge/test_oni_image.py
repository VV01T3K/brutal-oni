"""Unit tests for tools/bridge/oni_image.py. Run: python -m unittest discover tools/bridge"""
import base64
import json
import math
import re
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import oni_image  # noqa: E402

ROUND2_AREA = Path(tempfile.gettempdir()) / "oni-bridge-work/round2/area_x-60_y-100_width-64_height-64_numbers-True.json"


def _png_dimensions(png_bytes):
    assert png_bytes[:8] == b"\x89PNG\r\n\x1a\n", "Invalid PNG signature"
    assert png_bytes[12:16] == b"IHDR", "Missing IHDR chunk"
    w, h = struct.unpack(">II", png_bytes[16:24])
    assert png_bytes[-12:] == b"\x00\x00\x00\x00IEND\xaeB`\x82", "Missing IEND chunk"
    return w, h


def _compress_b64(fmt, values):
    code = {"u8": "B", "i16": "h", "u16": "H", "i32": "i"}[fmt]
    raw = struct.pack(f"<{len(values)}{code}", *values)
    comp = zlib.compressobj(level=1, wbits=-15)
    data = comp.compress(raw) + comp.flush()
    return base64.b64encode(data).decode("ascii")


def _decode_rle_elements(row_str):
    out = []
    for count_s, ch in re.findall(r"(\d*)([^\d])", row_str):
        out.extend([ch] * (int(count_s) if count_s else 1))
    return out


def _decode_rle_numbers(row_str):
    out = []
    for tok in row_str.split():
        if "*" in tok:
            v, c = tok.split("*")
            n = int(c)
        else:
            v, n = tok, 1
        val = None if v in ("?", "-") else float(v)
        out.extend([val] * n)
    return out


def load_round2_area_as_grids(path=ROUND2_AREA):
    """Parse real round2 area JSON into plain temperature rows, materials rows, and structure mask."""
    data = json.loads(path.read_text(encoding="utf-8"))
    w, h = int(data["w"]), int(data["h"])
    legend = data["legend"]
    temp_rows = [_decode_rle_numbers(r) for r in data["temperature_c"]]
    elem_rows = [_decode_rle_elements(r) for r in data["elements"]]

    # Build built-tile & door coordinate sets from structure runs
    built_coords = set()
    ladder_coords = set()
    for prefab, runs in (data.get("structure") or {}).items():
        target = ladder_coords if "Ladder" in prefab or "FirePole" in prefab else built_coords
        for seg in runs.split():
            if "," not in seg:
                continue
            xs, ys = seg.split(",", 1)
            x1, x2 = (int(a) for a in xs.split("-")) if "-" in xs else (int(xs), int(xs))
            y1, y2 = (int(a) for a in ys.split("-")) if "-" in ys else (int(ys), int(ys))
            for cx in range(x1, x2 + 1):
                for cy in range(y1, y2 + 1):
                    target.add((cx, cy))

    x0, y0 = int(data["x"]), int(data["y"])
    mask = []
    for r in range(h):
        wy = y0 + h - 1 - r
        mrow = []
        for c in range(w):
            wx = x0 + c
            ch = elem_rows[r][c]
            if ch == "?":
                mrow.append(0)
                continue
            m = oni_image.MASK_EXPLORED
            state = legend.get(ch, ["", "v", 0])[1] if ch != "." else "v"
            if (wx, wy) in built_coords:
                m |= oni_image.MASK_BUILT_TILE
            elif state == "s":
                m |= oni_image.MASK_NATURAL_SOLID
            elif state == "l":
                m |= oni_image.MASK_LIQUID
            elif state == "v":
                m |= oni_image.MASK_VACUUM
            if (wx, wy) in ladder_coords:
                m |= oni_image.MASK_LADDER
            mrow.append(m)
        mask.append(mrow)

    # Also build materials index rows + palette with sensible element colors
    elem_colors = {
        "Ice": (140, 210, 245),
        "Snow": (220, 238, 250),
        "Granite": (142, 134, 146),
        "SandStone": (184, 162, 114),
        "IgneousRock": (124, 102, 104),
        "Katairite": (96, 78, 126),
        "Phosphorite": (148, 122, 166),
        "SolidMercury": (172, 180, 196),
        "Mercury": (196, 206, 224),
        "Ethanol": (82, 198, 178),
        "Water": (56, 152, 236),
        "DirtyWater": (128, 166, 78),
        "Oxygen": (118, 198, 248),
        "ContaminatedOxygen": (176, 204, 108),
        "CarbonDioxide": (128, 92, 114),
        "Hydrogen": (228, 126, 206),
        "Vacuum": (28, 31, 38),
    }
    sym_to_idx = {"?": 0}
    palette = []
    next_i = 1
    for sym, info in legend.items():
        name, state, cnt = info[0], info[1], int(info[2])
        sym_to_idx[sym] = next_i
        rgb = elem_colors.get(name, ((next_i * 73) % 180 + 50, (next_i * 131) % 180 + 50, (next_i * 197) % 180 + 50))
        palette.append([next_i, name, state, rgb[0], rgb[1], rgb[2], cnt])
        next_i += 1
    if "." not in sym_to_idx:
        sym_to_idx["."] = next_i
        palette.append([next_i, "Vacuum", "v", 28, 31, 38, 0])

    mat_rows = [[sym_to_idx.get(ch, 0) for ch in row] for row in elem_rows]
    return data, temp_rows, mat_rows, palette, mask


def make_synthetic_world(w=160, h=274):
    """Create a realistic synthetic 160x274 planetoid temperature grid + structure mask."""
    rows = []
    mask = []
    for r in range(h):
        wy = h - 1 - r  # world y (0 at bottom, h-1 at top)
        row = []
        mrow = []
        for c in range(w):
            # Unexplored top-right and bottom-left corners
            if (wy > 245 and c > 125) or (wy < 22 and c < 30):
                row.append(None)
                mrow.append(0)
                continue

            # Base vertical thermal profile: cold space/ice top (-45C), temperate mid (22C), warm oil (85C), magma bottom (1400C)
            if wy > 252:
                # Space vacuum band
                row.append(None)
                mrow.append(oni_image.MASK_EXPLORED | oni_image.MASK_VACUUM)
                continue
            elif wy < 18:
                # Magma core at very bottom (high outliers!)
                temp = 1350.0 + (18 - wy) * 15.0
                m = oni_image.MASK_EXPLORED | oni_image.MASK_LIQUID
            elif wy < 22:
                # Abyssalite barrier
                temp = 110.0 + (22 - wy) * 20.0
                m = oni_image.MASK_EXPLORED | oni_image.MASK_NATURAL_SOLID
            else:
                # Smooth biome gradient + sinusoidal biome pockets
                t_vert = (1.0 - (wy - 22) / 230.0)
                temp = -35.0 + t_vert * 115.0
                temp += 18.0 * math.sin(c / 22.0) * math.cos(wy / 30.0)

                # Insulated colony base in the center (x=55..105, y=125..168) held at ~21-24C
                in_base = 55 <= c <= 105 and 125 <= wy <= 168
                on_wall = in_base and (c in (55, 105) or wy in (125, 168) or (wy in (135, 145, 155) and c != 80))
                if on_wall:
                    m = oni_image.MASK_EXPLORED | oni_image.MASK_BUILT_TILE
                    temp = 22.0
                elif in_base:
                    m = oni_image.MASK_EXPLORED | (oni_image.MASK_LADDER if c == 80 else 0)
                    temp = 21.5 + (c - 55) * 0.06
                    # Warm industrial room in upper-right of base (x=84..104, y=156..167)
                    if 84 <= c <= 104 and 156 <= wy <= 167:
                        temp = 44.0 + (c - 84) * 0.4
                else:
                    # Natural rock vs open caverns
                    cavern = math.sin(c / 11.0 + wy / 13.0) + math.cos(c / 7.0 - wy / 9.0) > 0.85
                    m = oni_image.MASK_EXPLORED | (0 if cavern else oni_image.MASK_NATURAL_SOLID)

                # Cold slush biome pocket on the left (x=15..42, y=140..185)
                dx = (c - 28) / 14.0
                dy = (wy - 162) / 22.0
                if dx * dx + dy * dy < 1.0:
                    temp = -18.0 - 12.0 * (1.0 - dx * dx - dy * dy)

                # Hot steam vent pocket on the right (x=122..136, y=110..124)
                dx2 = (c - 129) / 7.0
                dy2 = (wy - 117) / 7.0
                if dx2 * dx2 + dy2 * dy2 < 1.0:
                    temp = 95.0 + 30.0 * (1.0 - dx2 * dx2 - dy2 * dy2)

            row.append(round(temp, 1))
            mrow.append(m)
        rows.append(row)
        mask.append(mrow)

    landmarks = [
        [129, 117, "Cool Steam Vent"],
        [28, 162, "Cool Slush Geyser"],
        [80, 148, "Printing Pod"],
    ]
    return rows, mask, landmarks


class OniImageTest(unittest.TestCase):
    def test_plain_scalar_grid_and_diverging(self):
        rows = [
            [None, None, -10.0, 0.0, 10.0, 25.0],
            [None, -5.0, -2.0, 0.0, 5.0, 15.0],
            [-20.0, -12.0, -1.0, 1.0, 8.0, 18.0],
        ]
        png, summary, meta = oni_image.render_scalar_grid(
            rows, x=10, y=20, unit="C", title="Temp delta", diverging=True
        )
        w, h = _png_dimensions(png)
        self.assertLessEqual(max(w, h), oni_image.DEFAULT_MAX_SIDE)
        self.assertLessEqual(w * h, oni_image.DEFAULT_MAX_PIXELS)
        self.assertAlmostEqual(meta["scale_min"], -meta["scale_max"])
        self.assertIn("Temp delta", summary)
        self.assertIn("scale:", summary)

    def test_outlier_protection_and_custom_range(self):
        # 99% of cells in 10..30, one extreme hot spike at 900 and one extreme cold at -250
        rows = [[10.0 + (r + c) * 0.5 for c in range(20)] for r in range(20)]
        rows[0][0] = -250.0
        rows[19][19] = 900.0

        png_auto, sum_auto, meta_auto = oni_image.render_scalar_grid(rows, unit="C")
        _png_dimensions(png_auto)
        self.assertTrue(meta_auto["clipped"])
        self.assertGreater(meta_auto["scale_min"], -50.0)
        self.assertLess(meta_auto["scale_max"], 100.0)
        self.assertGreaterEqual(meta_auto["low_outliers"], 1)
        self.assertLessEqual(meta_auto["low_outliers"], 4)
        self.assertGreaterEqual(meta_auto["high_outliers"], 1)
        self.assertLessEqual(meta_auto["high_outliers"], 4)
        self.assertIn("cyan<", sum_auto)
        self.assertIn("magenta>", sum_auto)

        # Caller-specified range overrides auto-fit for side-by-side comparison
        png_fixed, _, meta_fixed = oni_image.render_scalar_grid(rows, unit="C", min_val=0.0, max_val=40.0)
        _png_dimensions(png_fixed)
        self.assertEqual(meta_fixed["scale_min"], 0.0)
        self.assertEqual(meta_fixed["scale_max"], 40.0)

    def test_all_seven_wire_layers_and_mcp_content(self):
        w, h = 16, 12
        n = w * h
        mask_vals = [0 if i < 16 else (oni_image.MASK_EXPLORED | (oni_image.MASK_NATURAL_SOLID if i % 5 == 0 else 0)) for i in range(n)]
        mask_z = _compress_b64("u8", mask_vals)

        base = {"world": 0, "world_name": "Terra", "x": 4, "y": 8, "w": w, "h": h, "encoding": "deflate_b64", "mask_z": mask_z}

        # 1. temperature
        t_vals = [-32768 if i < 16 else int((15 + (i % 20)) * 10) for i in range(n)]
        payloads = [
            {**base, "layer": "temperature", "fmt": "i16", "scale": 0.1, "unit": "C", "nodata": -32768, "values_z": _compress_b64("i16", t_vals)},
            # 2. materials
            {**base, "layer": "materials", "fmt": "u8", "palette": [[1, "SandStone", "s", 180, 160, 110, 60], [2, "Water", "l", 50, 150, 230, 40], [3, "Oxygen", "g", 110, 195, 245, 76]], "values_z": _compress_b64("u8", [0 if i < 16 else (i % 3) + 1 for i in range(n)])},
            # 3. oxygen
            {**base, "layer": "oxygen", "fmt": "u16", "scale": 1, "unit": "g", "values_z": _compress_b64("u16", [0 if i < 16 else 400 + i * 10 for i in range(n)]), "cat_z": _compress_b64("u8", [0 if i < 16 else (4 if i % 4 else 6) for i in range(n)])},
            # 4. germs
            {**base, "layer": "germs", "fmt": "i32", "scale": 1, "unit": "germs", "palette": [[1, "FoodPoisoning", "Food Poisoning", 20, 50000]], "values_z": _compress_b64("i32", [0 if i < 40 else (i * 250) for i in range(n)]), "cat_z": _compress_b64("u8", [0 if i < 40 else 1 for i in range(n)])},
            # 5. light
            {**base, "layer": "light", "fmt": "i32", "scale": 1, "unit": "lux", "nodata": -1, "values_z": _compress_b64("i32", [-1 if i < 16 else (0 if i % 3 else 1800) for i in range(n)])},
            # 6. radiation
            {**base, "layer": "radiation", "fmt": "u16", "scale": 0.1, "unit": "rads", "nodata": 65535, "values_z": _compress_b64("u16", [65535 if i < 16 else (i * 15) for i in range(n)])},
            # 7. decor
            {**base, "layer": "decor", "fmt": "i16", "scale": 1, "unit": "decor", "nodata": -32768, "solid_nodata": -32767, "values_z": _compress_b64("i16", [-32768 if i < 16 else (-32767 if i % 5 == 0 else (i - 100)) for i in range(n)])},
        ]

        for p in payloads:
            content = oni_image.mcp_content(p)
            self.assertEqual(len(content), 2)
            self.assertEqual(content[0]["type"], "image")
            self.assertEqual(content[0]["mimeType"], "image/png")
            png = base64.b64decode(content[0]["data"])
            iw, ih = _png_dimensions(png)
            self.assertLessEqual(max(iw, ih), oni_image.DEFAULT_MAX_SIDE)
            self.assertLessEqual(iw * ih, oni_image.DEFAULT_MAX_PIXELS)
            self.assertEqual(content[1]["type"], "text")
            self.assertIn(p["layer"], content[1]["text"])

    def test_full_world_160x274_fits_ai_budget(self):
        rows, mask, landmarks = make_synthetic_world(160, 274)
        png, summary, meta = oni_image.render_scalar_grid(
            rows, x=0, y=0, unit="C", title="Synthetic 160x274 temperature",
            mask=mask, landmarks=landmarks,
        )
        w, h = _png_dimensions(png)
        self.assertLessEqual(max(w, h), 1568)
        self.assertLessEqual(w * h, 1_150_000)
        self.assertGreaterEqual(meta["tile_px"], 4)
        self.assertTrue(meta["clipped"])  # Magma core at bottom clipped as high outliers
        self.assertGreater(meta["high_outliers"], 0)
        self.assertIn("magenta>", summary)

    @unittest.skipUnless(ROUND2_AREA.exists(), "round2 real data fixture not present")
    def test_round2_real_subzerito_temperature(self):
        data, temp_rows, mat_rows, palette, mask = load_round2_area_as_grids(ROUND2_AREA)
        png, summary, meta = oni_image.render_scalar_grid(
            temp_rows, x=data["x"], y=data["y"], unit="C",
            title=f"{data['world_name']} temperature (60..123, 100..163)",
            mask=mask,
        )
        w, h = _png_dimensions(png)
        self.assertLessEqual(max(w, h), 1568)
        self.assertLessEqual(w * h, 1_150_000)
        # The -272C outlier must be clipped so the main -61..12C range gets full color spread
        self.assertGreaterEqual(meta["scale_min"], -65.0)
        self.assertLessEqual(meta["scale_max"], 15.0)
        self.assertGreater(meta["low_outliers"], 0)
        self.assertIn("scale:", summary)

        # Materials layer on the same real area
        mpng, msum, mmeta = oni_image.render_materials_grid(
            mat_rows, palette, x=data["x"], y=data["y"],
            title=f"{data['world_name']} materials (60..123, 100..163)",
            mask=mask,
        )
        mw, mh = _png_dimensions(mpng)
        self.assertLessEqual(max(mw, mh), 1568)
        self.assertLessEqual(mw * mh, 1_150_000)
        self.assertIn("solids", msum)


class ExactValues(unittest.TestCase):
    def test_at_gives_the_values_of_the_asked_tiles(self):
        import oni_pictures
        data = {"layer": "temperature", "x": 10, "y": 5, "w": 2, "h": 2, "unit": "C", "values": [[1.5, 2], [3, None]]}
        self.assertEqual(oni_pictures._values_at(data, "10,6 11,6 10,5 11,5 12,5"),
                         "at: (10,6)=1.5C, (11,6)=2C, (10,5)=3C, (11,5)=none, (12,5)=outside")


if __name__ == "__main__":
    unittest.main()
