import json
import struct
import tempfile
import unittest
from pathlib import Path

import oni_chart


def _png_dimensions(png_bytes):
    assert png_bytes[:8] == b"\x89PNG\r\n\x1a\n"
    length, chunk_type = struct.unpack("!I4s", png_bytes[8:16])
    assert chunk_type == b"IHDR" and length == 13
    width, height = struct.unpack("!II", png_bytes[16:24])
    return width, height


def _sample_history():
    daily_cols = [
        "cycle", "dupes",
        "food_made_kcal", "food_used_kcal", "food_net_kcal",
        "o2_made_kg", "o2_used_kg", "o2_net_kg",
        "power_made_kj", "power_used_kj", "power_wasted_kj",
        "stress_up_pct", "stress_down_pct",
        "work_pct", "travel_pct", "personal_pct", "idle_pct",
        "tame_critters", "wild_critters", "rockets",
    ]
    rows = []
    for c in range(21, 41):
        i = c - 21
        rows.append([
            c, 8,
            7800 - i * 35, 8100 + i * 10, -300 - i * 45,
            490 + i * 2, 480, 10 + i * 2,
            1400 + i * 15, 1320 + i * 20, 80 + (i % 4) * 15,
            12 + (i % 5) * 2, 10,
            62, 18, 14, 6 + (i % 3),
            16 + i // 5, 22 - i // 8, 1,
        ])

    # Slow fall in food stock from 120,000 kcal down to 108,000 kcal over 4 cycles.
    food_pts = [[round(37.0 + k * 0.2, 2), round(120000 - k * 600, 0)] for k in range(21)]
    coal_pts = [[round(37.0 + k * 0.2, 2), round(24000 - k * 140, 1)] for k in range(21)]
    breath_pts = [[round(37.0 + k * 0.2, 2), 96 - (k % 3)] for k in range(21)]

    return {
        "cycle": 41,
        "cycle_percent": 45,
        "daily": {"total_completed": 40, "shown": len(rows), "cols": daily_cols, "rows": rows},
        "worlds": [
            {
                "world": 0,
                "name": "Terra",
                "trackers": [
                    {"metric": "food_kcal", "unit": "kcal", "points": food_pts},
                    {"metric": "breathability_pct", "unit": "%", "points": breath_pts},
                ],
                "materials": [
                    {"metric": "Carbon", "name": "Coal", "unit": "kg", "points": coal_pts},
                ],
            }
        ],
    }


class TestOniChart(unittest.TestCase):
    def test_png_primitives_roundtrip(self):
        self.assertIn("&", oni_chart.FONT_5X7)
        buf = oni_chart.make_canvas(80, 40)
        oni_chart.draw_line(buf, 80, 40, 2, 2, 75, 35, (200, 30, 30), thickness=2)
        oni_chart.draw_text(buf, 80, 40, 5, 5, "Cycle 42", (10, 10, 10), scale=1)
        data = oni_chart.encode_png(buf, 80, 40)
        self.assertEqual(_png_dimensions(data), (80, 40))
        self.assertTrue(data.endswith(b"IEND\xaeB`\x82"))

    def test_canvas_size_limits(self):
        for n in range(1, 10):
            w, h, cols, rows = oni_chart.choose_canvas_size(n)
            self.assertLessEqual(max(w, h), oni_chart.MAX_SIDE)
            self.assertLessEqual(w * h, oni_chart.MAX_PIXELS)
            self.assertGreaterEqual(cols * rows, n)

    def test_slow_fall_zooms_y_axis(self):
        # 100k -> 92k is an 8% drop (< 35% of peak): must zoom so the fall is obvious.
        lo, hi, zoomed = oni_chart.compute_y_bounds([100000, 98000, 95000, 92000], unit="kcal")
        self.assertTrue(zoomed)
        self.assertGreater(lo, 80000)
        self.assertLess(hi, 105000)

        # Wide drop from 100 -> 20: should include 0 naturally.
        lo2, hi2, zoomed2 = oni_chart.compute_y_bounds([100, 60, 20], unit="kg")
        self.assertFalse(zoomed2)
        self.assertEqual(lo2, 0.0)

    def test_format_value(self):
        self.assertEqual(oni_chart.format_value(125000), "125k")
        self.assertEqual(oni_chart.format_value(1500000), "1.5M")
        self.assertEqual(oni_chart.format_value(95, "%"), "95%")
        self.assertEqual(oni_chart.format_value(0), "0")

    def test_panels_group_by_unit_never_mix_units(self):
        hist = _sample_history()
        panels = oni_chart.panels_from_history(hist, metrics=["food_made_kcal", "food_used_kcal", "o2_made_kg", "Carbon"])
        self.assertEqual(len(panels), 3)
        self.assertEqual([p["unit"] for p in panels], ["kcal", "kg", "kg"])
        self.assertEqual(len(panels[0]["series"]), 2)

    def test_auto_chart_from_history(self):
        hist = _sample_history()
        png, w, h = oni_chart.chart_from_history(hist)
        self.assertEqual(_png_dimensions(png), (w, h))
        self.assertLessEqual(max(w, h), oni_chart.MAX_SIDE)
        self.assertLessEqual(w * h, oni_chart.MAX_PIXELS)

    def test_cli_writes_png(self):
        hist = _sample_history()
        with tempfile.TemporaryDirectory() as tmp:
            in_path = Path(tmp) / "hist.json"
            out_path = Path(tmp) / "chart.png"
            in_path.write_text(json.dumps(hist), encoding="utf-8")
            oni_chart.main([str(in_path), str(out_path), "--metrics", "food_kcal,Carbon", "--source", "trackers"])
            self.assertTrue(out_path.exists())
            w, h = _png_dimensions(out_path.read_bytes())
            self.assertGreater(w, 400)
            self.assertGreater(h, 200)


if __name__ == "__main__":
    unittest.main()
