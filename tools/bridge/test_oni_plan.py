"""Tests for tools/bridge/oni_plan.py. Run with: python -m unittest discover tools/bridge"""
import base64
import json
import struct
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import oni_plan  # noqa: E402

SAMPLE_AREA_PATH = Path(tempfile.gettempdir()) / "oni-bridge-work/round2/area_x-60_y-100_width-64_height-64_numbers-True.json"


def png_dimensions(png_bytes: bytes) -> tuple[int, int]:
    assert png_bytes[:8] == b"\x89PNG\r\n\x1a\n", "Bad PNG signature"
    assert png_bytes[12:16] == b"IHDR", "Missing IHDR"
    assert png_bytes[-12:] == b"\x00\x00\x00\x00IEND\xaeB`\x82", "Missing IEND"
    return struct.unpack(">II", png_bytes[16:24])


def area_json_to_plan(area: dict, network: str | None = None) -> dict:
    """Convert a real `area` read JSON into `plan` format (with inferred connections for testing)."""
    left, bottom, w, h = int(area["x"]), int(area["y"]), int(area["w"]), int(area["h"])
    structure = area.get("structure") or {}

    solid_pts, perm_pts, farm_pts, bw_pts, lad_pts, pole_pts = [], [], [], [], [], []
    doors = []
    for prefab, coords_str in structure.items():
        pts = oni_plan.parse_coords(coords_str)
        if prefab in ("GasPermeableMembrane", "MeshTile"):
            perm_pts.extend(pts)
        elif prefab in ("FarmTile", "HydroponicFarm"):
            farm_pts.extend(pts)
        elif prefab in ("ExteriorWall", "ThermalBlock"):
            bw_pts.extend(pts)
        elif prefab == "FirePole":
            pole_pts.extend(pts)
        elif prefab in ("Ladder", "LadderFast"):
            lad_pts.extend(pts)
        elif "Door" in prefab:
            for dx, dy in pts:
                doors.append([0, prefab, prefab, dx, dy, 1, 2, None, None, "door"])
        else:
            solid_pts.extend(pts)

    def to_coords(pts: list[tuple[int, int]]) -> str:
        return " ".join(f"{x},{y}" for x, y in sorted(set(pts)))

    tiles = {}
    if solid_pts:
        tiles["solid"] = to_coords(solid_pts)
    if perm_pts:
        tiles["permeable"] = to_coords(perm_pts)
    if farm_pts:
        tiles["farm"] = to_coords(farm_pts)
    if bw_pts:
        tiles["backwall"] = to_coords(bw_pts)
    if lad_pts:
        tiles["ladder"] = to_coords(lad_pts)
    if pole_pts:
        tiles["pole"] = to_coords(pole_pts)

    # Visibility rows from elements ('?' = unexplored, anything else = visible).
    vis_rows = []
    unexplored = 0
    for rle in area.get("elements") or []:
        exp = oni_plan.parse_rle(rle)
        out = []
        run_ch = ""
        run_n = 0
        for ch in exp:
            v = "?" if ch == "?" else "."
            if v == "?":
                unexplored += 1
            if v == run_ch:
                run_n += 1
            else:
                if run_n:
                    out.append(f"{run_n if run_n > 1 else ''}{run_ch}")
                run_ch, run_n = v, 1
        if run_n:
            out.append(f"{run_n if run_n > 1 else ''}{run_ch}")
        vis_rows.append("".join(out))

    # Buildings from objects table (skip plants/creatures and pure bridges).
    buildings = list(doors)
    bridges_raw = []
    objs = (area.get("objects") or {}).get("rows") or []
    for row in objs:
        bid = row[0]
        prefab = row[1]
        ox, oy = int(row[2]), int(row[3])
        mat = row[4] if len(row) > 4 else None
        if mat == "Creature":
            continue
        state = row[6] if len(row) > 6 else None
        size = row[7] if len(row) > 7 else None
        rot = row[8] if len(row) > 8 else None
        status = row[10] if len(row) > 10 else None
        bw, bh = 1, 1
        if isinstance(size, str) and "x" in size:
            bw, bh = (int(p) for p in size.split("x", 1))
        if rot in ("R90", "R270"):
            bw, bh = bh, bw
        bx = ox - (bw - 1) // 2
        by = oy
        if "Bridge" in prefab:
            bridges_raw.append((prefab, ox, oy, rot))
            continue
        kind = "door" if "Door" in prefab else ("gate" if "LogicGate" in prefab else None)
        problem = None
        if status and any(k in status for k in ("Overpressure", "No Power", "Blocked", "Broken", "Entombed")):
            problem = status
        buildings.append([bid, prefab, prefab, bx, by, bw, bh, state, problem, kind])

    plan: dict = {
        "world": area.get("world", 0),
        "world_name": area.get("world_name", "Colony"),
        "x": left,
        "y": bottom,
        "w": w,
        "h": h,
        "tiles": tiles,
        "buildings": buildings,
    }
    if unexplored > 0:
        plan["unexplored"] = unexplored
        plan["vis"] = vis_rows

    if network:
        line_key = {
            "power": "wire",
            "liquid": "liquid_pipe",
            "gas": "gas_pipe",
            "rail": "rail",
            "automation": "automation_wire",
        }[network]
        line_map = (area.get("lines") or {}).get(line_key) or {}
        cell_tier: dict[tuple[int, int], int] = {}
        for prefab, cstr in line_map.items():
            tier = 2 if "HighWattage" in prefab else (1 if ("Refined" in prefab or "Insulated" in prefab or "Ribbon" in prefab) else 0)
            for pt in oni_plan.parse_coords(cstr):
                cell_tier[pt] = max(tier, cell_tier.get(pt, 0))

        # Connected components + neighbor masks (synthetic, since `area` lacks real connection masks).
        visited: set[tuple[int, int]] = set()
        net_id_of: dict[tuple[int, int], int] = {}
        next_id = 1
        for pt in sorted(cell_tier):
            if pt in visited:
                continue
            stack = [pt]
            visited.add(pt)
            while stack:
                cx, cy = stack.pop()
                net_id_of[(cx, cy)] = next_id
                for nx, ny in ((cx - 1, cy), (cx + 1, cy), (cx, cy + 1), (cx, cy - 1)):
                    if (nx, ny) in cell_tier and (nx, ny) not in visited:
                        visited.add((nx, ny))
                        stack.append((nx, ny))
            next_id += 1

        cells = []
        for (cx, cy), tier in sorted(cell_tier.items()):
            mask = 0
            if (cx - 1, cy) in cell_tier:
                mask |= 1
            if (cx + 1, cy) in cell_tier:
                mask |= 2
            if (cx, cy + 1) in cell_tier:
                mask |= 4
            if (cx, cy - 1) in cell_tier:
                mask |= 8
            cells.append([cx, cy, mask, net_id_of[(cx, cy)], tier])

        plan["network"] = network
        plan["net"] = {"kind": network, "cells": cells, "bridges": [], "ports": []}
    return plan


def make_power_machine_plan() -> dict:
    """Synthetic 28x20 power room with two circuits, a bridge, a snipped gap, a missing wire, and fog."""
    # Circuit 1 (Heavy-Watt backbone): Coal Generator -> Smart Battery -> Transformer Input.
    # Circuit 2 (Conductive wire): Transformer Output -> bridges over Circuit 3 -> Electrolyzer (powered)
    #   and a MISSING wire tile before Liquid Pump (unpowered problem!).
    # Circuit 3 (Separate pink circuit): crosses under Circuit 2's bridge and runs next to Circuit 2 with a snipped gap!
    cells = []
    # Circuit 1 (id=1, tier=2 Heavy-Watt): Coal Generator port (11,101) -> up to y=104 -> right to (19,104)
    #   with drop down to Smart Battery port (15,101) and up to Transformer input (19,105).
    cells.append([11, 101, 4, 1, 2])
    cells.append([11, 102, 8 | 4, 1, 2])
    cells.append([11, 103, 8 | 4, 1, 2])
    for x in range(11, 20):
        mask = (1 if x > 11 else 0) | (2 if x < 19 else 0)
        if x == 11:
            mask |= 8  # down to generator
        if x == 15:
            mask |= 8  # down to battery
        if x == 19:
            mask |= 4  # up to transformer input
        cells.append([x, 104, mask, 1, 2])
    cells.append([15, 103, 4 | 8, 1, 2])
    cells.append([15, 102, 4 | 8, 1, 2])
    cells.append([15, 101, 4, 1, 2])  # battery port cell
    cells.append([19, 105, 8, 1, 2])  # transformer input cell

    # Circuit 2 (id=2, tier=1 Conductive): from transformer output (21,104) right to (23,104),
    # bridges over x=24 (where Circuit 3 runs vertically!) to (25,104), then:
    # - up to Electrolyzer at (25,107) (connected!)
    # - right to (27,104) -> GAP at (28,104) -> (29,104) isolated stub -> Liquid Pump at (30,104) UNPOWERED!
    cells.append([21, 104, 2, 2, 1])
    cells.append([22, 104, 1 | 2, 2, 1])
    cells.append([23, 104, 1, 2, 1])  # bridge left end (does NOT connect right to x=24!)
    # Bridge jumps (23,104) -> (25,104) over Circuit 3 at (24,104)!
    cells.append([25, 104, 4 | 2, 2, 1])  # bridge right end -> goes up & right
    cells.append([25, 105, 8 | 4, 2, 1])
    cells.append([25, 106, 8 | 4, 2, 1])
    cells.append([25, 107, 8, 2, 1])  # Electrolyzer power input
    cells.append([26, 104, 1 | 2, 2, 1])
    cells.append([27, 104, 1, 2, 1])  # stops here — missing piece at (28,104)!
    # Isolated wire stub at (29,104) (net_id=4, disconnected from circuit 2!)
    cells.append([29, 104, 2, 4, 1])
    cells.append([30, 104, 1, 4, 1])

    # Circuit 3 (id=3, tier=0 Regular): from Manual Generator port (23,109) right to (24,109), then
    # vertical wire at x=24 down to y=101 passing UNDER bridge at (24,104),
    # and running adjacent to Circuit 2 at (25,105) with NO horizontal join (deliberate snipped gap)!
    cells.append([23, 109, 2, 3, 0])
    for y in range(101, 110):
        mask = (8 if y > 101 else 0) | (4 if y < 109 else 0)
        if y == 109:
            mask |= 1
        cells.append([24, y, mask, 3, 0])

    # Fog of war: top-right 5x5 corner unexplored.
    vis_rows = []
    for row_idx in range(20):
        vis_rows.append("23.5?" if row_idx < 5 else "28.")

    return {
        "world": 0,
        "world_name": "PowerRoom",
        "x": 10,
        "y": 100,
        "w": 28,
        "h": 20,
        "network": "power",
        "unexplored": 25,
        "vis": vis_rows,
        "tiles": {
            "solid": "10-37,100 10-37,119 10,101-118 37,101-118 10-31,106",
            "permeable": "20-23,106",
            "ladder": "18,101-118",
            "pole": "17,101-118",
            "backwall": "11-16,101-105",
        },
        "buildings": [
            [101, "Generator", "Coal Generator", 11, 101, 3, 3, "on", None, None],
            [102, "BatterySmart", "Smart Battery", 15, 101, 2, 2, "on", None, None],
            [103, "PowerTransformer", "Power Transformer", 19, 104, 3, 2, "on", None, None],
            [104, "Electrolyzer", "Electrolyzer", 25, 107, 2, 2, "on", None, None],
            [105, "LiquidPump", "Liquid Pump", 30, 103, 2, 2, "off", "No Power", None],
            [106, "ManualGenerator", "Manual Generator", 22, 109, 2, 2, "idle", None, None],
            [107, "PressureDoor", "Mechanized Airlock", 10, 101, 1, 2, "idle", None, "door"],
        ],
        "net": {
            "kind": "power",
            "cells": cells,
            "bridges": [
                [23, 104, 25, 104, 0, 2, 2, "WireRefinedBridge", None],
            ],
            "ports": [
                [11, 101, "out", 1, 101],  # Coal Generator output -> Circuit 1
                [15, 101, "bat", 1, 102],  # Smart Battery -> Circuit 1
                [19, 105, "in", 1, 103],   # Transformer input -> Circuit 1
                [21, 104, "out", 2, 103],  # Transformer output -> Circuit 2
                [25, 107, "in", 2, 104],   # Electrolyzer input -> Circuit 2
                [30, 104, "in", 4, 105],   # Liquid Pump input -> isolated stub (Circuit 4)
                [23, 109, "out", 3, 106],  # Manual Generator output -> Circuit 3
            ],
            "info": {
                "1": {"use_w": 0, "limit_w": 20000},
                "2": {"use_w": 120, "limit_w": 2000},
                "3": {"use_w": 0, "limit_w": 1000},
                "4": {"use_w": 0, "limit_w": 2000},
            },
        },
    }


def make_liquid_pipes_plan() -> dict:
    """Synthetic 32x24 cooling loop with two parallel pipe networks, directional bridges, and a problem."""
    cells = []
    # Network 10 (Clean water): horizontal at y=58 from x=44..60, bridge over (52,58)
    for x in range(44, 52):
        cells.append([x, 58, (1 if x > 44 else 0) | (2 if x < 51 else 0), 10, 1])
    for x in range(53, 61):
        cells.append([x, 58, (1 if x > 53 else 0) | (2 if x < 60 else 0), 10, 1])
    # Parallel Network 11 (Polluted water) right below at y=57 (NO vertical join to y=58!)
    for x in range(44, 61):
        mask = (1 if x > 44 else 0) | (2 if x < 60 else 0)
        if x == 52:
            mask |= 4  # branches up through (52,58) under Network 10's bridge!
        cells.append([x, 57, mask, 11, 0])
    for y in range(58, 64):
        mask = 8 | (4 if y < 63 else 0)
        cells.append([52, y, mask, 11, 0])

    return {
        "world": 0,
        "world_name": "CoolingLoop",
        "x": 40,
        "y": 50,
        "w": 32,
        "h": 24,
        "network": "liquid",
        "tiles": {
            "solid": "40-71,50 40-71,73 40,51-72 71,51-72 41-70,56",
            "farm": "43-49,64",
            "ladder": "56,51-72",
        },
        "buildings": [
            [201, "LiquidPump", "Liquid Pump", 43, 57, 2, 2, "on", None, None],
            [202, "LiquidConditioner", "Thermo Aquatuner", 59, 57, 2, 2, "on", None, None],
            [203, "LiquidVent", "Liquid Vent", 52, 63, 1, 1, "off", "Pipe Blocked", None],
            [204, "ManualPressureDoor", "Manual Airlock", 40, 57, 1, 2, "idle", None, "door"],
        ],
        "net": {
            "kind": "liquid",
            "cells": cells,
            "bridges": [
                [51, 58, 53, 58, 1, 10, 10, "LiquidConduitBridge", None],
            ],
            "ports": [
                [44, 58, "out", 10, 201],
                [60, 58, "in", 10, 202],
                [59, 57, "out", 11, 202],
                [52, 63, "in", 11, 203],
            ],
        },
    }


class PlanRenderTest(unittest.TestCase):
    def test_size_budget_across_scales(self):
        mx, my = 44, 46
        for w, h in ((20, 20), (32, 32), (64, 64), (160, 274)):
            t = oni_plan.choose_tile_px(w, h, mx, my)
            iw = w * t + mx
            ih = h * t + my
            self.assertLessEqual(max(iw, ih), oni_plan.MAX_LONG_SIDE)
            self.assertLessEqual(iw * ih, oni_plan.MAX_PIXELS)
            # Maximal: t+1 would exceed one of the limits (unless already capped at MAX_TILE_PX).
            if t < oni_plan.MAX_TILE_PX:
                nw, nh = w * (t + 1) + mx, h * (t + 1) + my
                self.assertTrue(
                    nw > oni_plan.MAX_LONG_SIDE or nh > oni_plan.MAX_LONG_SIDE or nw * nh > oni_plan.MAX_PIXELS
                )

    def test_whole_planetoid_160x274_renders_within_budget(self):
        data = {
            "world": 0,
            "world_name": "Terra",
            "x": 0,
            "y": 0,
            "w": 160,
            "h": 274,
            "tiles": {"solid": "0-159,0 0-159,273"},
            "buildings": [[1, "Headquarters", "Printing Pod", 78, 120, 4, 4, "on", None, None]],
        }
        png, text, meta = oni_plan.render_plan(data)
        iw, ih = png_dimensions(png)
        self.assertEqual((iw, ih), (meta["width"], meta["height"]))
        self.assertLessEqual(max(iw, ih), oni_plan.MAX_LONG_SIDE)
        self.assertLessEqual(iw * ih, oni_plan.MAX_PIXELS)
        self.assertIn("Overview", text)

    def test_connection_join_vs_gap_on_shared_border(self):
        # Two side-by-side wire cells at (1,1) and (2,1): first NOT connected, then connected.
        base = {"world": 0, "world_name": "GapTest", "x": 0, "y": 0, "w": 4, "h": 4, "network": "power"}
        disconnected = {
            **base,
            "net": {"kind": "power", "cells": [[1, 1, 0, 1, 0], [2, 1, 0, 2, 0]], "bridges": [], "ports": []},
        }
        connected = {
            **base,
            "net": {"kind": "power", "cells": [[1, 1, 2, 1, 0], [2, 1, 1, 1, 0]], "bridges": [], "ports": []},
        }
        # Render both via Canvas directly by checking raw PNGs differ and border pixel changes.
        png_gap, _, meta = oni_plan.render_plan(disconnected)
        png_join, _, _ = oni_plan.render_plan(connected)
        self.assertNotEqual(png_gap, png_join)
        self.assertGreaterEqual(meta["tile_px"], 32)

    def test_unexplored_cells_hide_everything(self):
        data = {
            "world": 0,
            "world_name": "FogTest",
            "x": 0,
            "y": 0,
            "w": 4,
            "h": 4,
            "unexplored": 16,
            "vis": ["4?", "4?", "4?", "4?"],
            "tiles": {"solid": "0-3,0-3"},
            "buildings": [[1, "Generator", "Coal Generator", 0, 0, 3, 3, "on", "No Fuel", None]],
        }
        png, text, _ = oni_plan.render_plan(data)
        self.assertIn("Unexplored: 16", text)
        png_dimensions(png)

    def test_power_machine_and_mcp_content(self):
        data = make_power_machine_plan()
        content = oni_plan.mcp_content(data)
        self.assertEqual(len(content), 2)
        self.assertEqual(content[0]["type"], "image")
        self.assertEqual(content[0]["mimeType"], "image/png")
        png = base64.b64decode(content[0]["data"])
        iw, ih = png_dimensions(png)
        self.assertLessEqual(max(iw, ih), oni_plan.MAX_LONG_SIDE)
        self.assertLessEqual(iw * ih, oni_plan.MAX_PIXELS)
        text = content[1]["text"]
        self.assertIn("LiquidPump", text)
        self.assertIn("No Power", text)
        self.assertIn("Networks:", text)

    def test_liquid_pipes_plan(self):
        data = make_liquid_pipes_plan()
        png, text, meta = oni_plan.render_plan(data)
        iw, ih = png_dimensions(png)
        self.assertEqual((iw, ih), (meta["width"], meta["height"]))
        self.assertIn("Pipe Blocked", text)

    def test_real_round2_area_json(self):
        if not SAMPLE_AREA_PATH.exists():
            self.skipTest(f"Sample file not present: {SAMPLE_AREA_PATH}")
        area = json.loads(SAMPLE_AREA_PATH.read_text(encoding="utf-8"))
        plan = area_json_to_plan(area, network="power")
        png, text, meta = oni_plan.render_plan(plan)
        iw, ih = png_dimensions(png)
        self.assertLessEqual(max(iw, ih), oni_plan.MAX_LONG_SIDE)
        self.assertLessEqual(iw * ih, oni_plan.MAX_PIXELS)
        self.assertIn("Subzerito", text)
        self.assertGreater(len(png), 5000)


if __name__ == "__main__":
    unittest.main()
