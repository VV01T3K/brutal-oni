"""Tests for oni_change.py (trend detection, noise/dig-out handling, PNG rendering, history buffer).

Run with: python -m unittest discover tools/bridge
"""
import copy
import json
import struct
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import oni_change  # noqa: E402

ROUND2_AREA = Path(tempfile.gettempdir()) / "oni-bridge-work/round2/area_x-60_y-100_width-64_height-64_numbers-True.json"


def _png_size(data: bytes) -> tuple[int, int]:
    assert data[:8] == b"\x89PNG\r\n\x1a\n", "invalid PNG signature"
    assert data[12:16] == b"IHDR", "missing IHDR"
    width, height = struct.unpack(">II", data[16:24])
    return width, height


def _world_to_rc(wx: int, wy: int, x0: int, y0: int, height: int) -> tuple[int, int]:
    return (height - 1) - (wy - y0), wx - x0


def _load_real_or_fallback_grid() -> tuple[list[list[float | None]], int, int]:
    if ROUND2_AREA.exists():
        data = json.loads(ROUND2_AREA.read_text(encoding="utf-8"))
        grid = oni_change.decode_rle_grid(data["temperature_c"])
        return grid, int(data["x"]), int(data["y"])
    # Fallback synthetic 64x64 grid if the temp fixture is absent
    return [[20.0 for _ in range(64)] for _ in range(64)], 60, 100


class TestShortLook(unittest.TestCase):
    def test_a_short_look_reports_the_change_itself(self):
        before = [[20.0] * 6 for _ in range(6)]
        after = copy.deepcopy(before)
        for r in (2, 3):
            for c in (2, 3):
                after[r][c] = 26.0
        short = oni_change.analyze_change([(0, before), (60, after)], unit="C", render=False).text
        self.assertIn("+6 C in 60s", short)
        self.assertNotIn("C/cycle", short)
        long = oni_change.analyze_change([(0, before), (600, after)], unit="C", render=False).text
        self.assertIn("+6 C/cycle", long)


class TestDecodeAndValidation(unittest.TestCase):
    def test_decode_rle_grid(self):
        rows = [
            "-31*2 -30 ? -*2 12.5",
            "0*3 1*2 2*2",
        ]
        grid = oni_change.decode_rle_grid(rows)
        self.assertEqual(grid[0], [-31.0, -31.0, -30.0, None, None, None, 12.5])
        self.assertEqual(grid[1], [0.0, 0.0, 0.0, 1.0, 1.0, 2.0, 2.0])

    def test_requires_two_distinct_snapshots(self):
        g = [[10.0, 10.0], [10.0, 10.0]]
        with self.assertRaises(ValueError):
            oni_change.analyze_change([(0.0, g)], render=False)
        with self.assertRaises(ValueError):
            oni_change.analyze_change([(600.0, g), (600.0, g)], render=False)

    def test_zero_change_grid(self):
        g = [[20.0] * 10 for _ in range(10)]
        res = oni_change.analyze_change([(0.0, g), (600.0, g)], x=10, y=20, unit="C")
        self.assertEqual(res.regions, [])
        self.assertEqual(res.scale_max, 1.0)
        self.assertIn("No sustained multi-tile change", res.text)
        w, h = _png_size(res.png)
        self.assertLessEqual(max(w, h), oni_change.MAX_IMAGE_SIDE)
        self.assertLessEqual(w * h, oni_change.MAX_IMAGE_PIXELS)


class TestNoiseAndHotspots(unittest.TestCase):
    def test_ignores_single_tile_noise_but_keeps_small_hotspot(self):
        h, w = 24, 24
        x0, y0 = 10, 50
        g0 = [[20.0] * w for _ in range(h)]
        g1 = copy.deepcopy(g0)

        # Real small 2x2 hot spot at world x=18..19, y=60..61 (+10 C/cycle)
        for wx in (18, 19):
            for wy in (60, 61):
                r, c = _world_to_rc(wx, wy, x0, y0, h)
                g1[r][c] = 30.0

        # Scattered isolated single-tile noise spikes (+25 C and -22 C)
        noise_pts = [(12, 52, 45.0), (25, 55, -2.0), (30, 70, 42.0), (14, 68, -5.0)]
        for wx, wy, val in noise_pts:
            r, c = _world_to_rc(wx, wy, x0, y0, h)
            g1[r][c] = val

        res = oni_change.analyze_change(
            [(0.0, g0), (600.0, g1)],
            x=x0,
            y=y0,
            unit="C",
            label="temperature",
            limit=75.0,
            render=False,
        )
        self.assertEqual(len(res.regions), 1)
        reg = res.regions[0]
        self.assertEqual(reg.direction, "rising")
        self.assertEqual((reg.x_min, reg.x_max, reg.y_min, reg.y_max), (18, 19, 60, 61))
        self.assertEqual(reg.tiles, 4)
        self.assertAlmostEqual(reg.avg_rate, 10.0, places=3)
        # (75 - 30) / 10 = 4.5 cycles
        self.assertAlmostEqual(reg.cycles_to_limit, 4.5, places=3)
        self.assertEqual(res.ignored_single_tiles, len(noise_pts))
        # Color scale must fit the real +10 hotspot, not the +25 noise spike
        self.assertLessEqual(res.scale_max, 12.0)
        self.assertIn("straight-line", res.text.lower())

    def test_quantized_slow_trend_detected_with_ols(self):
        # 4 snapshots with integer quantization: 20, 20, 20, 21 over 3 cycles => +0.3 C/cycle
        h, w = 8, 8
        snaps = []
        vals = [20.0, 20.0, 20.0, 21.0]
        for i, v in enumerate(vals):
            g = [[20.0] * w for _ in range(h)]
            for r in range(2, 5):
                for c in range(2, 5):
                    g[r][c] = v
            snaps.append((i * 600.0, g))

        res = oni_change.analyze_change(snaps, x=0, y=0, unit="C", render=False)
        self.assertEqual(len(res.regions), 1)
        self.assertGreater(res.regions[0].avg_rate, 0.25)
        self.assertLess(res.regions[0].avg_rate, 0.35)


class TestExploredAndDugOut(unittest.TestCase):
    def test_newly_explored_two_vs_three_snapshots(self):
        # 2 snapshots: None -> 25 is marked NEW (not a fake +25 jump)
        g0 = [[None, None, 20.0, 20.0] for _ in range(4)]
        g1 = [[25.0, 25.0, 20.0, 20.0] for _ in range(4)]
        res2 = oni_change.analyze_change([(0.0, g0), (600.0, g1)], render=False)
        self.assertEqual(res2.regions, [])
        self.assertEqual(res2.newly_explored, 8)
        self.assertEqual(res2.status[0][0], oni_change.STATUS_NEW)

        # 3 snapshots: None -> 25 -> 30 has 2 valid samples => +5/cycle!
        g2 = [[30.0, 30.0, 20.0, 20.0] for _ in range(4)]
        res3 = oni_change.analyze_change([(0.0, g0), (600.0, g1), (1200.0, g2)], render=False)
        self.assertEqual(len(res3.regions), 1)
        self.assertAlmostEqual(res3.regions[0].avg_rate, 5.0, places=3)

    def test_dug_out_to_vacuum_and_solid_to_gas_step(self):
        h, w = 12, 12
        # 4 snapshots:
        # - (2..4, 2..4): dug out to vacuum at t2 (becomes None)
        # - (6..9, 6..8): dug out from -30C rock to 20C oxygen between t0 and t1, then stable at 20C
        # - (1..2, 8..9): dug out from -30C rock to 20C oxygen between t0 and t1, then warming +3C/cycle
        snaps = []
        for idx in range(4):
            g = [[20.0] * w for _ in range(h)]
            # Dug to vacuum from idx >= 2
            if idx >= 2:
                for r in range(2, 5):
                    for c in range(2, 5):
                        g[r][c] = None
            # Dug solid->gas then flat
            for r in range(6, 9):
                for c in range(6, 10):
                    g[r][c] = -30.0 if idx == 0 else 20.0
            # Dug solid->gas then warming +3C/cycle
            for r in range(1, 3):
                for c in range(8, 10):
                    g[r][c] = -30.0 if idx == 0 else 20.0 + 3.0 * (idx - 1)
            snaps.append((idx * 600.0, g))

        res = oni_change.analyze_change(snaps, x=0, y=0, unit="C", render=False)
        self.assertEqual(res.vacated_tiles, 9)
        self.assertEqual(res.step_adjusted_tiles, 12 + 4)
        # Only the truly warming post-dig region (4 tiles at +3 C/cycle) should be reported!
        self.assertEqual(len(res.regions), 1)
        self.assertEqual(res.regions[0].tiles, 4)
        self.assertAlmostEqual(res.regions[0].avg_rate, 3.0, places=3)


class TestLimitPredictions(unittest.TestCase):
    def test_limit_rising_falling_and_past(self):
        h, w = 10, 10
        g0 = [[20.0] * w for _ in range(h)]
        g1 = [[20.0] * w for _ in range(h)]
        # Rising region already at 80C (+5/cycle)
        for r in range(1, 3):
            for c in range(1, 3):
                g0[r][c] = 75.0
                g1[r][c] = 80.0
        # Falling region at 10C (-5/cycle)
        for r in range(6, 8):
            for c in range(6, 8):
                g0[r][c] = 15.0
                g1[r][c] = 10.0

        res_high = oni_change.analyze_change(
            [(0.0, g0), (600.0, g1)], unit="C", limit=75.0, limit_kind="high", render=False
        )
        rising = next(r for r in res_high.regions if r.direction == "rising")
        falling = next(r for r in res_high.regions if r.direction == "falling")
        self.assertEqual(rising.limit_status, "past")
        self.assertIsNone(falling.limit_status)

        res_low = oni_change.analyze_change(
            [(0.0, g0), (600.0, g1)], unit="C", limit=0.0, limit_kind="low", render=False
        )
        falling_low = next(r for r in res_low.regions if r.direction == "falling")
        self.assertEqual(falling_low.limit_status, "eta")
        self.assertAlmostEqual(falling_low.cycles_to_limit, 2.0, places=3)


class TestRealRound2Fixture(unittest.TestCase):
    def test_controlled_changes_on_real_temperatures(self):
        base, x0, y0 = _load_real_or_fallback_grid()
        h, w = len(base), len(base[0])

        # Build 4 snapshots over 3 cycles (0, 600, 1200, 1800s)
        snaps = []
        for idx in range(4):
            g = copy.deepcopy(base)
            # 1. Small 3x3 real hot spot at world x=92..94, y=132..134 (+12 C/cycle, starting at 24 C)
            for wx in range(92, 95):
                for wy in range(132, 135):
                    r, c = _world_to_rc(wx, wy, x0, y0, h)
                    g[r][c] = 24.0 + 12.0 * idx
            # 2. Cooling 10x8 room at world x=70..79, y=110..117 (-6 C/cycle)
            for wx in range(70, 80):
                for wy in range(110, 118):
                    r, c = _world_to_rc(wx, wy, x0, y0, h)
                    if g[r][c] is not None:
                        g[r][c] = g[r][c] - 6.0 * idx
            # 3. Tiny 2x2 real hot spot at world x=110..111, y=148..149 (+5 C/cycle, starting at 20 C)
            for wx in (110, 111):
                for wy in (148, 149):
                    r, c = _world_to_rc(wx, wy, x0, y0, h)
                    g[r][c] = 20.0 + 5.0 * idx
            # 4. Unexplored top-right corner x=114..123, y=154..163
            for wx in range(114, 124):
                for wy in range(154, 164):
                    r, c = _world_to_rc(wx, wy, x0, y0, h)
                    g[r][c] = None
            # 5. Newly explored strip at final snapshot only: x=112..113, y=154..163
            if idx < 3:
                for wx in (112, 113):
                    for wy in range(154, 164):
                        r, c = _world_to_rc(wx, wy, x0, y0, h)
                        g[r][c] = None
            # 6. Dug-out corridor x=64..69, y=140..141: jumps +45 C after idx==0, then flat
            if idx >= 1:
                for wx in range(64, 70):
                    for wy in (140, 141):
                        r, c = _world_to_rc(wx, wy, x0, y0, h)
                        if g[r][c] is not None:
                            g[r][c] = g[r][c] + 45.0
            # 7. Isolated single-tile noise spikes (+20 C/cycle or -18 C/cycle)
            for wx, wy, rate in (
                (63, 105, 20.0),
                (85, 155, -18.0),
                (105, 120, 22.0),
                (75, 150, -15.0),
                (118, 110, 19.0),
            ):
                r, c = _world_to_rc(wx, wy, x0, y0, h)
                if g[r][c] is not None:
                    g[r][c] = g[r][c] + rate * idx
            snaps.append((idx * 600.0, g))

        res = oni_change.analyze_change(
            snaps,
            x=x0,
            y=y0,
            unit="C",
            label="temperature",
            limit=75.0,
        )

        # Verify all 3 real regions found, in order of speed, and noise/dug-out excluded
        self.assertEqual(len(res.regions), 3)
        r0, r1, r2 = res.regions
        self.assertEqual((r0.direction, r0.x_min, r0.x_max, r0.y_min, r0.y_max), ("rising", 92, 94, 132, 134))
        self.assertAlmostEqual(r0.avg_rate, 12.0, places=3)
        self.assertAlmostEqual(r0.cycles_to_limit, 1.25, places=3)  # (75 - 60) / 12

        self.assertEqual((r1.direction, r1.x_min, r1.x_max, r1.y_min, r1.y_max), ("falling", 70, 79, 110, 117))
        self.assertAlmostEqual(r1.avg_rate, -6.0, places=3)

        self.assertEqual((r2.direction, r2.x_min, r2.x_max, r2.y_min, r2.y_max), ("rising", 110, 111, 148, 149))
        self.assertAlmostEqual(r2.avg_rate, 5.0, places=3)
        self.assertAlmostEqual(r2.cycles_to_limit, 8.0, places=3)  # (75 - 35) / 5

        self.assertEqual(res.ignored_single_tiles, 5)
        self.assertEqual(res.newly_explored, 20)
        self.assertEqual(res.step_adjusted_tiles, 12)

        pw, ph = _png_size(res.png)
        self.assertLessEqual(max(pw, ph), oni_change.MAX_IMAGE_SIDE)
        self.assertLessEqual(pw * ph, oni_change.MAX_IMAGE_PIXELS)

    def test_embedded_hotspot_surfaced_inside_broad_drift(self):
        base, x0, y0 = _load_real_or_fallback_grid()
        h, w = len(base), len(base[0])

        snaps = []
        for idx in range(5):
            g = copy.deepcopy(base)
            # Broad 28x24 slow warming (+2 C/cycle) at x=68..95, y=112..135
            for wx in range(68, 96):
                for wy in range(112, 136):
                    r, c = _world_to_rc(wx, wy, x0, y0, h)
                    g[r][c] = 20.0 + 2.0 * idx
            # Embedded 3x3 intense hot spot (+14 C/cycle) at x=80..82, y=122..124
            for wx in range(80, 83):
                for wy in range(122, 125):
                    r, c = _world_to_rc(wx, wy, x0, y0, h)
                    g[r][c] = 15.0 + 14.0 * idx
            snaps.append((idx * 600.0, g))

        res = oni_change.analyze_change(snaps, x=x0, y=y0, unit="C", label="temperature", limit=75.0, render=False)
        # Should surface both the 3x3 hot core and the broader warming zone
        cores = [r for r in res.regions if (r.x_min, r.x_max, r.y_min, r.y_max) == (80, 82, 122, 124)]
        self.assertEqual(len(cores), 1)
        self.assertAlmostEqual(cores[0].avg_rate, 14.0, places=3)
        self.assertAlmostEqual(cores[0].cycles_to_limit, (75.0 - 71.0) / 14.0, places=3)


class TestImageBoundsAndHistory(unittest.TestCase):
    def test_style_layout_ticks_contours_and_fog_color(self):
        # 64x64 -> step 8, tile_px 8; 160x274 -> step 20, tile_px 3
        self.assertEqual(oni_change._choose_tick_step(64), 8)
        self.assertEqual(oni_change._choose_tick_step(160), 20)
        self.assertEqual(oni_change._choose_tick_step(274), 20)
        self.assertEqual(oni_change._choose_tile_layout(64, 64, 68, 194, 64, 52), (8, 1))
        self.assertEqual(oni_change._choose_tile_layout(160, 274, 68, 194, 64, 52), (3, 1))
        self.assertEqual(oni_change._UNEXPLORED_COLOR, (0x28, 0x28, 0x2E))
        # 10 contour levels: 5 positive bands + 5 negative bands + 0 neutral
        bands = {oni_change._contour_band(v, 10.0) for v in (-9.5, -7.5, -5.5, -3.5, -1.5, 0.0, 1.5, 3.5, 5.5, 7.5, 9.5)}
        self.assertEqual(bands, {-5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5})

    def test_full_planetoid_png_within_limits(self):
        # Full planetoid 160x274
        w, h = 160, 274
        rates = [[0.0] * w for _ in range(h)]
        status = [[oni_change.STATUS_OK] * w for _ in range(h)]
        for r in range(50, 70):
            for c in range(40, 60):
                rates[r][c] = 8.0
        png = oni_change.render_change_png(rates, status, x=0, y=0, scale_max=10.0, unit="C", label="temp", dt_cycles=2.0)
        pw, ph = _png_size(png)
        self.assertLessEqual(max(pw, ph), oni_change.MAX_IMAGE_SIDE)
        self.assertLessEqual(pw * ph, oni_change.MAX_IMAGE_PIXELS)

    def test_grid_history_memory_and_slicing(self):
        hist = oni_change.GridHistory(160, 274, x=0, y=0, max_snapshots=8)
        g0 = [[20.0] * 160 for _ in range(274)]
        g1 = [[22.0] * 160 for _ in range(274)]
        g1[0][0] = None  # top-left (world x=0, y=273)
        hist.add(0.0, g0)
        hist.add(600.0, g1)
        self.assertEqual(len(hist), 2)
        # 160 * 274 * 4 bytes * 2 snapshots = 350,720 bytes
        self.assertEqual(hist.memory_bytes(), 160 * 274 * 4 * 2)

        sliced = hist.snapshots(x=0, y=270, width=4, height=4)
        self.assertEqual(len(sliced), 2)
        self.assertEqual(len(sliced[1].grid), 4)
        self.assertEqual(len(sliced[1].grid[0]), 4)
        self.assertIsNone(sliced[1].grid[0][0])
        self.assertAlmostEqual(sliced[1].grid[0][1], 22.0, places=5)


if __name__ == "__main__":
    unittest.main()
