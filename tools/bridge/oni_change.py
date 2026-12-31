"""Detect, summarize, and visualize spatial trends across ONI map snapshots.

Pure Python standard library (3.10+). Takes two or more numeric grids of the same
area (rows top-to-bottom, None for unexplored/vacuum), their game timestamps in
seconds, and the area's bottom-left (x, y) world coordinates.
"""
from __future__ import annotations

import array
from collections import deque
from dataclasses import dataclass
import math
import struct
import zlib

CYCLE_SECONDS = 600.0
MIN_CYCLES_FOR_RATE = 0.25  # looks closer together than this show the change itself
MAX_IMAGE_SIDE = 1568
MAX_IMAGE_PIXELS = 1_150_000

# Tile status codes
STATUS_OK = "ok"
STATUS_UNEXPLORED = "unexplored"
STATUS_NEW = "new"
STATUS_VACATED = "vacated"
STATUS_STEP = "step"
STATUS_NOISE = "noise"

# Colors (R, G, B)
_BG_COLOR = (250, 250, 252)
_TEXT_COLOR = (28, 32, 38)
_SUBTEXT_COLOR = (86, 94, 106)
_BORDER_COLOR = (120, 128, 140)
_GRID_COLOR = (196, 200, 208)
_NEUTRAL_COLOR = (238, 238, 238)
_UNEXPLORED_COLOR = (40, 40, 46)
_CONTOUR_COLOR = (55, 58, 66)
_HATCH_A = (164, 170, 180)
_HATCH_B = (132, 138, 148)

# Diverging color stops: neutral -> vivid rising (amber/orange/crimson), falling (ice/blue/navy)
_RISE_STOPS = (
    (0.00, (238, 238, 238)),
    (0.22, (254, 217, 166)),
    (0.50, (246, 138, 60)),
    (0.78, (212, 42, 38)),
    (1.00, (128, 0, 28)),
)
_FALL_STOPS = (
    (0.00, (238, 238, 238)),
    (0.22, (186, 224, 250)),
    (0.50, (66, 146, 214)),
    (0.78, (22, 78, 168)),
    (1.00, (10, 28, 96)),
)

# 5x7 bitmap font (each char is 7 rows of 5-bit masks, MSB on the left).
_FONT_5X7: dict[str, tuple[int, ...]] = {
    " ": (0, 0, 0, 0, 0, 0, 0),
    "0": (0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E),
    "1": (0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E),
    "2": (0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F),
    "3": (0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E),
    "4": (0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02),
    "5": (0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E),
    "6": (0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E),
    "7": (0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08),
    "8": (0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E),
    "9": (0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C),
    "A": (0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11),
    "B": (0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E),
    "C": (0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E),
    "D": (0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C),
    "E": (0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F),
    "F": (0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10),
    "G": (0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F),
    "H": (0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11),
    "I": (0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E),
    "J": (0x07, 0x02, 0x02, 0x02, 0x02, 0x12, 0x0C),
    "K": (0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11),
    "L": (0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F),
    "M": (0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11),
    "N": (0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11),
    "O": (0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E),
    "P": (0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10),
    "Q": (0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D),
    "R": (0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11),
    "S": (0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E),
    "T": (0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04),
    "U": (0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E),
    "V": (0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04),
    "W": (0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11),
    "X": (0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11),
    "Y": (0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04),
    "Z": (0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F),
    "+": (0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00),
    "-": (0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00),
    ".": (0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C),
    ",": (0x00, 0x00, 0x00, 0x00, 0x04, 0x04, 0x08),
    ":": (0x00, 0x0C, 0x0C, 0x00, 0x0C, 0x0C, 0x00),
    "/": (0x01, 0x01, 0x02, 0x04, 0x08, 0x10, 0x10),
    "(": (0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02),
    ")": (0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08),
    "=": (0x00, 0x00, 0x1F, 0x00, 0x1F, 0x00, 0x00),
    "%": (0x19, 0x19, 0x02, 0x04, 0x08, 0x13, 0x13),
    "~": (0x00, 0x08, 0x15, 0x02, 0x00, 0x00, 0x00),
    ">": (0x10, 0x08, 0x04, 0x02, 0x04, 0x08, 0x10),
    "<": (0x02, 0x04, 0x08, 0x10, 0x08, 0x04, 0x02),
    "?": (0x0E, 0x11, 0x01, 0x02, 0x04, 0x00, 0x04),
    "_": (0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F),
}


@dataclass(frozen=True)
class Snapshot:
    """One grid observation at a game timestamp in seconds."""

    time_s: float
    grid: list[list[float | None]]


@dataclass(frozen=True)
class ChangeRegion:
    """A connected multi-tile area with a sustained rising or falling trend."""

    direction: str  # "rising" or "falling"
    x_min: int
    x_max: int
    y_min: int
    y_max: int
    width: int
    height: int
    tiles: int
    avg_rate: float
    peak_rate: float
    peak_x: int
    peak_y: int
    current_avg: float
    current_extreme: float
    cycles_to_limit: float | None = None
    limit_status: str | None = None  # "eta", "at", "past", or None


@dataclass(frozen=True)
class ChangeResult:
    """Full output of change analysis: per-tile rates, top regions, summary text, and PNG."""

    x: int
    y: int
    width: int
    height: int
    dt_seconds: float
    dt_cycles: float
    snapshot_count: int
    unit: str
    label: str
    limit: float | None
    scale_max: float
    rates: list[list[float | None]]
    status: list[list[str]]
    regions: list[ChangeRegion]
    total_regions: int
    ignored_single_tiles: int
    newly_explored: int
    vacated_tiles: int
    step_adjusted_tiles: int
    text: str
    png: bytes


def decode_rle_grid(rows: list[str]) -> list[list[float | None]]:
    """Decode run-length encoded numeric rows from the bridge `area` read.

    Tokens are space-separated `val` or `val*count`, with `?` (unexplored) and
    `-` (vacuum) mapped to None.
    """
    grid: list[list[float | None]] = []
    for line in rows:
        row: list[float | None] = []
        for token in line.split():
            if "*" in token:
                raw, count_s = token.split("*", 1)
                count = int(count_s)
            else:
                raw, count = token, 1
            if raw in ("?", "-"):
                val: float | None = None
            else:
                val = float(raw)
            row.extend([val] * count)
        grid.append(row)
    return grid


class GridHistory:
    """Compact ring buffer of full-area numeric grids using 32-bit float arrays.

    Stores None as NaN so a 160x274 planetoid snapshot uses ~171 KiB instead of
    ~1.4 MiB as nested Python lists.
    """

    def __init__(self, width: int, height: int, *, x: int = 0, y: int = 0, max_snapshots: int = 8):
        if width <= 0 or height <= 0:
            raise ValueError("GridHistory width and height must be positive.")
        if max_snapshots < 2:
            raise ValueError("max_snapshots must be at least 2.")
        self.width = width
        self.height = height
        self.x = x
        self.y = y
        self.max_snapshots = max_snapshots
        self._items: deque[tuple[float, array.array]] = deque(maxlen=max_snapshots)

    def __len__(self) -> int:
        return len(self._items)

    def add(self, time_s: float, grid: list[list[float | None]]) -> None:
        if len(grid) != self.height or any(len(row) != self.width for row in grid):
            raise ValueError(f"Expected {self.height}x{self.width} grid.")
        if self._items and time_s <= self._items[-1][0]:
            raise ValueError("Snapshot time_s must strictly increase.")
        buf = array.array("f", (math.nan if v is None else float(v) for row in grid for v in row))
        self._items.append((float(time_s), buf))

    def snapshots(
        self,
        *,
        x: int | None = None,
        y: int | None = None,
        width: int | None = None,
        height: int | None = None,
    ) -> list[Snapshot]:
        """Return stored snapshots (optionally sliced to a world-coordinate sub-area)."""
        sx = self.x if x is None else x
        sy = self.y if y is None else y
        sw = self.width if width is None else width
        sh = self.height if height is None else height
        col0 = sx - self.x
        col1 = col0 + sw
        # Row 0 is top (world y = self.y + self.height - 1)
        row0 = (self.y + self.height) - (sy + sh)
        row1 = row0 + sh
        if col0 < 0 or row0 < 0 or col1 > self.width or row1 > self.height or sw <= 0 or sh <= 0:
            raise ValueError("Requested sub-area is outside stored grid bounds.")

        out: list[Snapshot] = []
        w = self.width
        for time_s, buf in self._items:
            rows: list[list[float | None]] = []
            for r in range(row0, row1):
                base = r * w
                rows.append([None if math.isnan(v) else v for v in buf[base + col0 : base + col1]])
            out.append(Snapshot(time_s=time_s, grid=rows))
        return out

    def memory_bytes(self) -> int:
        """Approximate memory in bytes for all buffered float arrays."""
        return sum(buf.buffer_info()[1] * buf.itemsize for _, buf in self._items)


def _normalize_snapshots(snapshots) -> list[Snapshot]:
    items: list[Snapshot] = []
    for snap in snapshots:
        if isinstance(snap, Snapshot):
            items.append(snap)
        elif isinstance(snap, dict):
            items.append(Snapshot(float(snap["time_s"]), snap["grid"]))
        elif isinstance(snap, (tuple, list)) and len(snap) == 2:
            items.append(Snapshot(float(snap[0]), snap[1]))
        else:
            raise TypeError("Each snapshot must be a Snapshot, (time_s, grid), or {'time_s', 'grid'}.")
    if len(items) < 2:
        raise ValueError("At least two snapshots are required to compute change.")
    items.sort(key=lambda s: s.time_s)
    for i in range(1, len(items)):
        if items[i].time_s <= items[i - 1].time_s:
            raise ValueError("Snapshot timestamps must be strictly distinct.")
    height = len(items[0].grid)
    if height == 0:
        raise ValueError("Grid must have at least one row.")
    width = len(items[0].grid[0])
    if width == 0:
        raise ValueError("Grid must have at least one column.")
    for snap in items:
        if len(snap.grid) != height or any(len(row) != width for row in snap.grid):
            raise ValueError("All snapshots must have identical rectangular grid dimensions.")
    return items


def _ols_rate_per_cycle(ts: list[float], vs: list[float]) -> float:
    n = len(ts)
    if n == 2:
        return (vs[1] - vs[0]) / (ts[1] - ts[0]) * CYCLE_SECONDS
    t_mean = sum(ts) / n
    v_mean = sum(vs) / n
    num = 0.0
    den = 0.0
    for t, v in zip(ts, vs):
        dt = t - t_mean
        num += dt * (v - v_mean)
        den += dt * dt
    if den <= 0.0:
        return 0.0
    return (num / den) * CYCLE_SECONDS


def _detect_step_jump(ts: list[float], vs: list[float], min_step_delta: float) -> int | None:
    """Detect a single abrupt step discontinuity (e.g. a tile dug out in between).

    Returns the index k (1..m-1) where the step occurred, or None if the series
    looks like a smooth trend (including quantized integer steps).
    """
    m = len(ts)
    if m < 3:
        return None
    dvs = [vs[i] - vs[i - 1] for i in range(1, m)]
    rates = [abs(dvs[i - 1]) / (ts[i] - ts[i - 1]) * CYCLE_SECONDS for i in range(1, m)]
    max_idx = max(range(len(rates)), key=lambda i: rates[i])
    max_r = rates[max_idx]
    max_dv = abs(dvs[max_idx])
    if max_dv < min_step_delta:
        return None
    other_r = [rates[i] for i in range(len(rates)) if i != max_idx]
    max_other_r = max(other_r) if other_r else 0.0
    if max_other_r == 0.0:
        return max_idx + 1
    if max_r >= 6.0 * max_other_r:
        return max_idx + 1
    return None


def _estimate_step_floor(snapshots: list[Snapshot]) -> float:
    """Estimate a scale-aware minimum jump size for step/dig-out detection.

    For integer-quantized grids (like temperature in C), a +/-1 or +/-2 step is
    normal rounding, so we require at least 5.0. For fractional grids (like
    gas pressure in kg), scale to the observed non-zero value spread.
    """
    latest = snapshots[-1].grid
    vals: list[float] = []
    all_int = True
    for row in latest:
        for v in row:
            if v is not None:
                fv = float(v)
                vals.append(fv)
                if all_int and fv != int(fv):
                    all_int = False
    if not vals:
        return 5.0
    if all_int:
        return 5.0
    spread = max(vals) - min(vals)
    return max(0.25, 0.15 * spread) if spread > 0 else 0.25


def _nice_scale(value: float) -> float:
    """Round a positive scale ceiling up slightly to a clean human-readable value."""
    if value <= 0.0 or not math.isfinite(value):
        return 1.0
    exp = math.floor(math.log10(value))
    base = 10.0 ** exp
    norm = value / base
    for step in (1.0, 1.2, 1.5, 2.0, 2.5, 3.0, 4.0, 5.0, 6.0, 8.0, 10.0):
        if norm <= step + 1e-9:
            return step * base
    return 10.0 * base


def _fmt_num(value: float, signed: bool = False) -> str:
    if abs(value) < 1e-9:
        value = 0.0
    mag = abs(value)
    if mag >= 100.0:
        s = f"{value:.0f}"
    elif mag >= 10.0:
        s = f"{value:.1f}"
    elif mag >= 1.0:
        s = f"{value:.1f}"
    else:
        s = f"{value:.2f}"
    if "." in s:
        s = s.rstrip("0").rstrip(".")
    if s == "-0":
        s = "0"
    if signed and value > 0.0:
        s = "+" + s
    return s


def _compute_region_limit(
    cells: list[tuple[int, int]],
    latest_grid: list[list[float | None]],
    rates: list[list[float | None]],
    direction: str,
    limit: float | None,
    limit_kind: str,
) -> tuple[float | None, str | None]:
    if limit is None:
        return None, None
    best_eta: float | None = None
    best_status: str | None = None
    for r, c in cells:
        cur = latest_grid[r][c]
        rate = rates[r][c]
        if cur is None or rate is None or rate == 0.0:
            continue
        cur_f = float(cur)
        if direction == "rising" and rate > 0.0:
            if cur_f < limit:
                eta = (limit - cur_f) / rate
                if best_eta is None or eta < best_eta:
                    best_eta = eta
                    best_status = "eta"
            elif cur_f == limit:
                return 0.0, "at"
            elif limit_kind == "high":
                return 0.0, "past"
        elif direction == "falling" and rate < 0.0:
            if cur_f > limit:
                eta = (cur_f - limit) / (-rate)
                if best_eta is None or eta < best_eta:
                    best_eta = eta
                    best_status = "eta"
            elif cur_f == limit:
                return 0.0, "at"
            elif limit_kind == "low":
                return 0.0, "past"
    return best_eta, best_status


def _extract_components(
    mask: list[list[bool]],
    rates: list[list[float | None]],
    latest_grid: list[list[float | None]],
    direction: str,
    x_origin: int,
    y_origin: int,
    limit: float | None,
    limit_kind: str,
) -> tuple[list[ChangeRegion], int]:
    """Find 8-connected components in `mask`, ignoring 1-tile noise."""
    height = len(mask)
    width = len(mask[0])
    visited = [[False] * width for _ in range(height)]
    regions: list[ChangeRegion] = []
    single_count = 0

    for r0 in range(height):
        for c0 in range(width):
            if not mask[r0][c0] or visited[r0][c0]:
                continue
            q: deque[tuple[int, int]] = deque([(r0, c0)])
            visited[r0][c0] = True
            cells: list[tuple[int, int]] = []
            while q:
                r, c = q.popleft()
                cells.append((r, c))
                for dr in (-1, 0, 1):
                    nr = r + dr
                    if nr < 0 or nr >= height:
                        continue
                    for dc in (-1, 0, 1):
                        if dr == 0 and dc == 0:
                            continue
                        nc = c + dc
                        if 0 <= nc < width and mask[nr][nc] and not visited[nr][nc]:
                            visited[nr][nc] = True
                            q.append((nr, nc))
            if len(cells) < 2:
                single_count += 1
                continue

            regions.append(
                _build_region(cells, rates, latest_grid, direction, x_origin, y_origin, height, limit, limit_kind)
            )
            # If a large gentle region contains a much hotter/colder compact core,
            # surface that core too so a real small hot spot is never buried.
            parent = regions[-1]
            if len(cells) >= 25 and abs(parent.peak_rate) >= 2.5 * max(abs(parent.avg_rate), 1e-9):
                core_thresh = 0.5 * abs(parent.peak_rate)
                core_set = {
                    (r, c)
                    for r, c in cells
                    if rates[r][c] is not None and abs(rates[r][c]) >= core_thresh
                }
                if 2 <= len(core_set) <= int(0.4 * len(cells)):
                    # Find connected sub-cores inside core_set
                    seen_core: set[tuple[int, int]] = set()
                    for cr0, cc0 in core_set:
                        if (cr0, cc0) in seen_core:
                            continue
                        cq: deque[tuple[int, int]] = deque([(cr0, cc0)])
                        seen_core.add((cr0, cc0))
                        core_cells: list[tuple[int, int]] = []
                        while cq:
                            cr, cc = cq.popleft()
                            core_cells.append((cr, cc))
                            for dr in (-1, 0, 1):
                                for dc in (-1, 0, 1):
                                    if dr == 0 and dc == 0:
                                        continue
                                    nxt = (cr + dr, cc + dc)
                                    if nxt in core_set and nxt not in seen_core:
                                        seen_core.add(nxt)
                                        cq.append(nxt)
                        if len(core_cells) >= 2:
                            regions.append(
                                _build_region(
                                    core_cells, rates, latest_grid, direction, x_origin, y_origin, height, limit, limit_kind
                                )
                            )
    return regions, single_count


def _build_region(
    cells: list[tuple[int, int]],
    rates: list[list[float | None]],
    latest_grid: list[list[float | None]],
    direction: str,
    x_origin: int,
    y_origin: int,
    height: int,
    limit: float | None,
    limit_kind: str,
) -> ChangeRegion:
    xs = [x_origin + c for _, c in cells]
    ys = [y_origin + (height - 1 - r) for r, _ in cells]
    x_min, x_max = min(xs), max(xs)
    y_min, y_max = min(ys), max(ys)
    r_vals = [float(rates[r][c]) for r, c in cells if rates[r][c] is not None]
    avg_rate = sum(r_vals) / len(r_vals)
    r_center = sum(r for r, _ in cells) / len(cells)
    c_center = sum(c for _, c in cells) / len(cells)
    if direction == "rising":
        peak_cell = max(
            cells,
            key=lambda rc: (round(float(rates[rc[0]][rc[1]]), 6), -((rc[0] - r_center) ** 2 + (rc[1] - c_center) ** 2)),
        )
    else:
        peak_cell = min(
            cells,
            key=lambda rc: (round(float(rates[rc[0]][rc[1]]), 6), (rc[0] - r_center) ** 2 + (rc[1] - c_center) ** 2),
        )
    peak_rate = float(rates[peak_cell[0]][peak_cell[1]])
    peak_x = x_origin + peak_cell[1]
    peak_y = y_origin + (height - 1 - peak_cell[0])

    cur_vals = [float(latest_grid[r][c]) for r, c in cells if latest_grid[r][c] is not None]
    cur_avg = sum(cur_vals) / len(cur_vals)
    cur_ext = max(cur_vals) if direction == "rising" else min(cur_vals)

    eta, lim_status = _compute_region_limit(cells, latest_grid, rates, direction, limit, limit_kind)
    return ChangeRegion(
        direction=direction,
        x_min=x_min,
        x_max=x_max,
        y_min=y_min,
        y_max=y_max,
        width=x_max - x_min + 1,
        height=y_max - y_min + 1,
        tiles=len(cells),
        avg_rate=avg_rate,
        peak_rate=peak_rate,
        peak_x=peak_x,
        peak_y=peak_y,
        current_avg=cur_avg,
        current_extreme=cur_ext,
        cycles_to_limit=eta,
        limit_status=lim_status,
    )


def _shown_as(dt_cycles: float | None, unit: str) -> tuple[float, str]:
    """(factor from a rate per cycle to the shown number, what to write after it).

    A look over a small part of a cycle shows how much changed: a rate per cycle from
    40 seconds would read as thousands of degrees.
    """
    if dt_cycles is None or dt_cycles >= MIN_CYCLES_FOR_RATE:
        return 1.0, f"{unit}/cycle"
    return dt_cycles, f"{unit} in {_fmt_num(dt_cycles * CYCLE_SECONDS)}s"


def _format_summary(
    *,
    x: int,
    y: int,
    width: int,
    height: int,
    dt_seconds: float,
    dt_cycles: float,
    snapshot_count: int,
    unit: str,
    label: str,
    limit: float | None,
    regions: list[ChangeRegion],
    total_regions: int,
    ignored_single_tiles: int,
    newly_explored: int,
    vacated_tiles: int,
    step_adjusted_tiles: int,
) -> str:
    u_sp = f" {unit}" if unit else ""
    factor, per = _shown_as(dt_cycles, unit)
    u_rate = per if per.startswith("/") else f" {per.strip()}"
    title = f"{label} change" if label else "Change"
    header = (
        f"{title} over {_fmt_num(dt_cycles)} cycles ({_fmt_num(dt_seconds)}s, {snapshot_count} snapshots), "
        f"area x={x}..{x + width - 1} y={y}..{y + height - 1} (1 cycle = 600s):"
    )
    lines = [header]

    has_eta = False
    if not regions:
        lines.append("No sustained multi-tile change detected.")
    else:
        for idx, reg in enumerate(regions, 1):
            x_span = f"{reg.x_min}" if reg.x_min == reg.x_max else f"{reg.x_min}..{reg.x_max}"
            y_span = f"{reg.y_min}" if reg.y_min == reg.y_max else f"{reg.y_min}..{reg.y_max}"
            rate_str = f"avg {_fmt_num(reg.avg_rate * factor, signed=True)}"
            if abs(reg.peak_rate - reg.avg_rate) >= 0.15 * max(abs(reg.peak_rate), 1.0):
                rate_str += f", peak {_fmt_num(reg.peak_rate * factor, signed=True)} at ({reg.peak_x},{reg.peak_y})"
            rate_str += u_rate

            ext_label = "max" if reg.direction == "rising" else "min"
            now_str = f"now {_fmt_num(reg.current_avg)}"
            if abs(reg.current_extreme - reg.current_avg) >= 0.5:
                now_str += f" ({ext_label} {_fmt_num(reg.current_extreme)})"
            now_str += u_sp

            lim_str = ""
            if limit is not None and reg.limit_status is not None:
                lim_val = f"{_fmt_num(limit)}{u_sp}"
                if reg.limit_status == "eta" and reg.cycles_to_limit is not None:
                    lim_str = f", ~{_fmt_num(reg.cycles_to_limit)} cycles to {lim_val}"
                    has_eta = True
                elif reg.limit_status == "at":
                    lim_str = f", at limit {lim_val}"
                elif reg.limit_status == "past":
                    cmp_word = "above" if reg.direction == "rising" else "below"
                    lim_str = f", already {cmp_word} {lim_val}"

            lines.append(
                f"{idx}. {reg.direction} x={x_span} y={y_span} ({reg.width}x{reg.height}, {reg.tiles} tiles): "
                f"{rate_str}; {now_str}{lim_str}"
            )
        if total_regions > len(regions):
            lines.append(f"(+{total_regions - len(regions)} more smaller regions omitted; pass a higher max_regions to list all)")

    if has_eta and limit is not None:
        lines.append(
            f"Warning: times to {_fmt_num(limit)}{u_sp} are straight-line guesses assuming the present rate stays constant."
        )

    notes: list[str] = []
    if ignored_single_tiles:
        notes.append(f"{ignored_single_tiles} isolated single-tile spike(s) ignored")
    if newly_explored:
        notes.append(f"{newly_explored} newly explored tile(s)")
    if vacated_tiles:
        notes.append(f"{vacated_tiles} newly vacuum/vacated tile(s)")
    if step_adjusted_tiles:
        notes.append(f"{step_adjusted_tiles} dug-out/step-change tile(s) adjusted")
    if notes:
        lines.append("Notes: " + "; ".join(notes) + ".")

    return "\n".join(lines)


def analyze_change(
    snapshots,
    *,
    x: int = 0,
    y: int = 0,
    unit: str = "",
    label: str = "",
    limit: float | None = None,
    limit_kind: str = "auto",
    max_regions: int = 6,
    render: bool = True,
) -> ChangeResult:
    """Compute per-tile trend rates, top changing areas, summary text, and PNG image."""
    if limit_kind not in ("auto", "high", "low"):
        raise ValueError("limit_kind must be 'auto', 'high', or 'low'.")
    snaps = _normalize_snapshots(snapshots)
    n_snaps = len(snaps)
    height = len(snaps[0].grid)
    width = len(snaps[0].grid[0])
    times = [s.time_s for s in snaps]
    dt_seconds = times[-1] - times[0]
    dt_cycles = dt_seconds / CYCLE_SECONDS
    latest_grid = snaps[-1].grid
    min_step_delta = _estimate_step_floor(snaps)

    rates: list[list[float | None]] = [[None] * width for _ in range(height)]
    status: list[list[str]] = [[STATUS_UNEXPLORED] * width for _ in range(height)]
    newly_explored = 0
    vacated_tiles = 0
    step_adjusted_tiles = 0

    for r in range(height):
        for c in range(width):
            vals = [snaps[k].grid[r][c] for k in range(n_snaps)]
            if vals[-1] is None:
                if any(v is not None for v in vals[:-1]):
                    status[r][c] = STATUS_VACATED
                    vacated_tiles += 1
                else:
                    status[r][c] = STATUS_UNEXPLORED
                continue

            # Contiguous suffix of valid numeric samples ending at the latest snapshot
            start = n_snaps - 1
            while start > 0 and vals[start - 1] is not None:
                start -= 1
            if start > 0 and all(v is None for v in vals[:start]):
                newly_explored += 1

            ts_use = times[start:]
            vs_use = [float(v) for v in vals[start:]]
            if len(ts_use) < 2:
                status[r][c] = STATUS_NEW
                continue

            step_k = _detect_step_jump(ts_use, vs_use, min_step_delta)
            if step_k is not None:
                step_adjusted_tiles += 1
                if len(ts_use) - step_k >= 2:
                    rates[r][c] = _ols_rate_per_cycle(ts_use[step_k:], vs_use[step_k:])
                    status[r][c] = STATUS_OK
                else:
                    status[r][c] = STATUS_STEP
                continue

            rates[r][c] = _ols_rate_per_cycle(ts_use, vs_use)
            status[r][c] = STATUS_OK

    # Suppress isolated single-tile spikes so they neither skew the color scale
    # nor pollute the trend map, while keeping any >=2-tile hot/cold spot intact.
    ignored_single_tiles = 0
    noise_coords: list[tuple[int, int]] = []
    for r in range(height):
        for c in range(width):
            if status[r][c] != STATUS_OK:
                continue
            rate = rates[r][c]
            if rate is None or abs(rate) < 1e-9:
                continue
            has_peer = False
            min_peer = 0.10 * abs(rate)
            for dr in (-1, 0, 1):
                nr = r + dr
                if nr < 0 or nr >= height:
                    continue
                for dc in (-1, 0, 1):
                    if dr == 0 and dc == 0:
                        continue
                    nc = c + dc
                    if 0 <= nc < width and status[nr][nc] == STATUS_OK:
                        nr_val = rates[nr][nc]
                        if nr_val is not None and nr_val * rate > 0.0 and abs(nr_val) >= min_peer:
                            has_peer = True
                            break
                if has_peer:
                    break
            if not has_peer:
                noise_coords.append((r, c))

    for r, c in noise_coords:
        status[r][c] = STATUS_NOISE
        rates[r][c] = 0.0
        ignored_single_tiles += 1

    mags = [
        abs(rates[r][c])
        for r in range(height)
        for c in range(width)
        if status[r][c] == STATUS_OK and rates[r][c] is not None and abs(rates[r][c]) > 1e-9
    ]
    max_mag = max(mags) if mags else 0.0
    factor = _shown_as(dt_cycles, unit)[0]
    scale_max = _nice_scale(max_mag * factor) / factor if max_mag > 0.0 else 1.0

    all_regions: list[ChangeRegion] = []
    if max_mag > 0.0:
        active_thresh = max(1e-6, 0.12 * max_mag)
        rise_mask = [
            [status[r][c] == STATUS_OK and rates[r][c] is not None and rates[r][c] >= active_thresh for c in range(width)]
            for r in range(height)
        ]
        fall_mask = [
            [status[r][c] == STATUS_OK and rates[r][c] is not None and rates[r][c] <= -active_thresh for c in range(width)]
            for r in range(height)
        ]
        rise_regs, s1 = _extract_components(rise_mask, rates, latest_grid, "rising", x, y, limit, limit_kind)
        fall_regs, s2 = _extract_components(fall_mask, rates, latest_grid, "falling", x, y, limit, limit_kind)
        ignored_single_tiles += s1 + s2
        all_regions = rise_regs + fall_regs
        all_regions.sort(key=lambda reg: (abs(reg.peak_rate), abs(reg.avg_rate), reg.tiles), reverse=True)

    shown_regions = all_regions[: max(0, max_regions)]
    text = _format_summary(
        x=x,
        y=y,
        width=width,
        height=height,
        dt_seconds=dt_seconds,
        dt_cycles=dt_cycles,
        snapshot_count=n_snaps,
        unit=unit,
        label=label,
        limit=limit,
        regions=shown_regions,
        total_regions=len(all_regions),
        ignored_single_tiles=ignored_single_tiles,
        newly_explored=newly_explored,
        vacated_tiles=vacated_tiles,
        step_adjusted_tiles=step_adjusted_tiles,
    )

    png = (
        render_change_png(
            rates,
            status,
            x=x,
            y=y,
            scale_max=scale_max,
            unit=unit,
            label=label,
            dt_cycles=dt_cycles,
            regions=shown_regions,
        )
        if render
        else b""
    )

    return ChangeResult(
        x=x,
        y=y,
        width=width,
        height=height,
        dt_seconds=dt_seconds,
        dt_cycles=dt_cycles,
        snapshot_count=n_snaps,
        unit=unit,
        label=label,
        limit=limit,
        scale_max=scale_max,
        rates=rates,
        status=status,
        regions=shown_regions,
        total_regions=len(all_regions),
        ignored_single_tiles=ignored_single_tiles,
        newly_explored=newly_explored,
        vacated_tiles=vacated_tiles,
        step_adjusted_tiles=step_adjusted_tiles,
        text=text,
        png=png,
    )


# ---- Pure-stdlib PNG rendering ----


def _interp_stops(t: float, stops: tuple[tuple[float, tuple[int, int, int]], ...]) -> tuple[int, int, int]:
    t = max(0.0, min(1.0, t))
    for i in range(1, len(stops)):
        t0, c0 = stops[i - 1]
        t1, c1 = stops[i]
        if t <= t1:
            f = 0.0 if t1 == t0 else (t - t0) / (t1 - t0)
            return (
                int(round(c0[0] + (c1[0] - c0[0]) * f)),
                int(round(c0[1] + (c1[1] - c0[1]) * f)),
                int(round(c0[2] + (c1[2] - c0[2]) * f)),
            )
    return stops[-1][1]


def _rate_to_rgb(rate: float, scale_max: float) -> tuple[int, int, int]:
    if scale_max <= 0.0 or abs(rate) < 1e-9:
        return _NEUTRAL_COLOR
    frac = min(1.0, abs(rate) / scale_max)
    # Slight gamma (< 1) keeps moderate trends clearly distinct from neutral
    # even when a small intense hot spot sets a high scale_max.
    curved = frac ** 0.72
    return _interp_stops(curved, _RISE_STOPS if rate > 0.0 else _FALL_STOPS)


def _choose_tick_step(span: int) -> int:
    if span <= 16:
        return 4
    if span <= 80:
        return 8
    if span <= 320:
        return 20
    return 40


def _contour_band(rate: float, scale_max: float) -> int:
    """Map rate onto 10 symmetric contour thresholds (+/-0.1, 0.3, 0.5, 0.7, 0.9 of scale_max)."""
    if scale_max <= 0.0:
        return 0
    norm = rate / scale_max
    mag = abs(norm)
    if mag < 0.1:
        return 0
    # 5 positive bands (1..5) and 5 negative bands (-1..-5) => 10 contour levels total
    band = min(5, int((mag - 0.1) / 0.2) + 1)
    return band if norm > 0.0 else -band


def _world_ticks(start: int, count: int) -> list[int]:
    end = start + count - 1
    step = _choose_tick_step(count)
    first = ((start + step - 1) // step) * step
    ticks = list(range(first, end + 1, step))
    if not ticks:
        ticks = [start] if start == end else [start, end]
    return ticks


class _Canvas:
    """Fast RGB canvas backed by a PNG-filter-prefixed bytearray."""

    def __init__(self, width: int, height: int, bg: tuple[int, int, int] = _BG_COLOR):
        self.width = width
        self.height = height
        self.stride = 1 + width * 3
        row = b"\x00" + bytes(bg) * width
        self.buf = bytearray(row * height)

    def set_pixel(self, x: int, y: int, rgb: tuple[int, int, int]) -> None:
        if 0 <= x < self.width and 0 <= y < self.height:
            off = y * self.stride + 1 + x * 3
            self.buf[off] = rgb[0]
            self.buf[off + 1] = rgb[1]
            self.buf[off + 2] = rgb[2]

    def fill_rect(self, x0: int, y0: int, w: int, h: int, rgb: tuple[int, int, int]) -> None:
        x1 = min(self.width, x0 + w)
        y1 = min(self.height, y0 + h)
        x0 = max(0, x0)
        y0 = max(0, y0)
        if x0 >= x1 or y0 >= y1:
            return
        span = bytes(rgb) * (x1 - x0)
        stride = self.stride
        x_off = 1 + x0 * 3
        span_len = len(span)
        for y in range(y0, y1):
            off = y * stride + x_off
            self.buf[off : off + span_len] = span

    def draw_rect_outline(self, x0: int, y0: int, w: int, h: int, rgb: tuple[int, int, int]) -> None:
        self.fill_rect(x0, y0, w, 1, rgb)
        self.fill_rect(x0, y0 + h - 1, w, 1, rgb)
        self.fill_rect(x0, y0, 1, h, rgb)
        self.fill_rect(x0 + w - 1, y0, 1, h, rgb)

    def draw_text(
        self,
        x: int,
        y: int,
        text: str,
        rgb: tuple[int, int, int] = _TEXT_COLOR,
        scale: int = 2,
        align: str = "left",
    ) -> None:
        up = text.upper()
        char_w = 6 * scale
        total_w = max(0, len(up) * char_w - scale)
        if align == "right":
            x -= total_w
        elif align == "center":
            x -= total_w // 2
        cx = x
        for ch in up:
            glyph = _FONT_5X7.get(ch, _FONT_5X7["?"])
            for row_i, bits in enumerate(glyph):
                if not bits:
                    continue
                py = y + row_i * scale
                for col_i in range(5):
                    if bits & (1 << (4 - col_i)):
                        self.fill_rect(cx + col_i * scale, py, scale, scale, rgb)
            cx += char_w

    def encode_png(self) -> bytes:
        def chunk(tag: bytes, data: bytes) -> bytes:
            return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

        ihdr = struct.pack(">IIBBBBB", self.width, self.height, 8, 2, 0, 0, 0)
        idat = zlib.compress(bytes(self.buf), level=6)
        return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def _choose_tile_layout(
    grid_w: int,
    grid_h: int,
    margin_left: int,
    margin_right: int,
    margin_top: int,
    margin_bottom: int,
) -> tuple[int, int]:
    """Choose (tile_px, stride_tiles) so final image fits MAX_IMAGE_SIDE and MAX_IMAGE_PIXELS.

    Targets 8 px/tile for ~64x64 areas and 3 px/tile for full planetoids (~160x274).
    """
    avail_w = MAX_IMAGE_SIDE - margin_left - margin_right
    avail_h = MAX_IMAGE_SIDE - margin_top - margin_bottom
    longest = max(grid_w, grid_h)
    if longest <= 32:
        pref_cap = 12
    elif longest <= 96:
        pref_cap = 8
    else:
        pref_cap = 3
    max_tp = min(pref_cap, max(1, avail_w // grid_w), max(1, avail_h // grid_h))
    for tp in range(max_tp, 0, -1):
        img_w = margin_left + grid_w * tp + margin_right
        img_h = margin_top + grid_h * tp + margin_bottom
        if max(img_w, img_h) <= MAX_IMAGE_SIDE and img_w * img_h <= MAX_IMAGE_PIXELS:
            return tp, 1
    # Extremely large grid: downsample by integer stride
    stride = 2
    while True:
        sw = (grid_w + stride - 1) // stride
        sh = (grid_h + stride - 1) // stride
        img_w = margin_left + sw + margin_right
        img_h = margin_top + sh + margin_bottom
        if max(img_w, img_h) <= MAX_IMAGE_SIDE and img_w * img_h <= MAX_IMAGE_PIXELS:
            return 1, stride
        stride += 1


def _blend_rgb(a: tuple[int, int, int], b: tuple[int, int, int], alpha: float) -> tuple[int, int, int]:
    return (
        int(round(a[0] * (1.0 - alpha) + b[0] * alpha)),
        int(round(a[1] * (1.0 - alpha) + b[1] * alpha)),
        int(round(a[2] * (1.0 - alpha) + b[2] * alpha)),
    )


def render_change_png(
    rates: list[list[float | None]],
    status: list[list[str]],
    *,
    x: int = 0,
    y: int = 0,
    scale_max: float = 1.0,
    unit: str = "",
    label: str = "",
    dt_cycles: float | None = None,
    regions: list[ChangeRegion] | None = None,
) -> bytes:
    """Render a change heatmap PNG with contour lines, 4-sided world axes, peak crosshairs, and color key."""
    grid_h = len(rates)
    grid_w = len(rates[0]) if grid_h else 0
    if grid_w == 0 or grid_h == 0:
        raise ValueError("Cannot render an empty grid.")

    margin_left = 68
    right_axis_w = 58
    colorbar_area_w = 136
    margin_right = right_axis_w + colorbar_area_w
    margin_top = 64
    margin_bottom = 52

    tile_px, stride = _choose_tile_layout(grid_w, grid_h, margin_left, margin_right, margin_top, margin_bottom)
    disp_w = (grid_w + stride - 1) // stride
    disp_h = (grid_h + stride - 1) // stride
    map_w = disp_w * tile_px
    map_h = disp_h * tile_px

    # Ensure enough vertical room for the color key even on very short maps
    min_map_h = 220
    img_w = margin_left + map_w + margin_right
    img_h = margin_top + max(map_h, min_map_h) + margin_bottom
    canvas = _Canvas(img_w, img_h, _BG_COLOR)

    # Title (above top X coordinate labels)
    factor, per = _shown_as(dt_cycles, unit)
    unit_lbl = f"{unit}/CYC" if factor == 1.0 else per.strip()
    title_parts = [f"CHANGE: {label.upper()}" if label else "CHANGE", f"({unit_lbl})"]
    if dt_cycles is not None and factor == 1.0:
        title_parts.append(f"{_fmt_num(dt_cycles)} CYC")
    title = "  ".join(title_parts)
    canvas.draw_text(margin_left, 10, title, _TEXT_COLOR, scale=2)

    # Precompute display bands for 10 contour levels
    disp_bands: list[list[int | None]] = [[None] * disp_w for _ in range(disp_h)]
    disp_rgbs: list[list[tuple[int, int, int]]] = [[_NEUTRAL_COLOR] * disp_w for _ in range(disp_h)]

    map_x0 = margin_left
    map_y0 = margin_top
    for dr in range(disp_h):
        r = min(grid_h - 1, dr * stride)
        py = map_y0 + dr * tile_px
        row_rates = rates[r]
        row_status = status[r]
        for dc in range(disp_w):
            c = min(grid_w - 1, dc * stride)
            px = map_x0 + dc * tile_px
            st = row_status[c]
            if st == STATUS_UNEXPLORED:
                canvas.fill_rect(px, py, tile_px, tile_px, _UNEXPLORED_COLOR)
                disp_rgbs[dr][dc] = _UNEXPLORED_COLOR
            elif st in (STATUS_NEW, STATUS_VACATED, STATUS_STEP):
                if tile_px >= 4:
                    canvas.fill_rect(px, py, tile_px, tile_px, _HATCH_A)
                    for oy in range(tile_px):
                        for ox in range(tile_px):
                            if ((ox + oy) // 2) % 2 == 0:
                                canvas.set_pixel(px + ox, py + oy, _HATCH_B)
                else:
                    canvas.fill_rect(px, py, tile_px, tile_px, _HATCH_B)
                disp_rgbs[dr][dc] = _HATCH_B
            else:
                rate = 0.0 if row_rates[c] is None else float(row_rates[c])
                rgb = _rate_to_rgb(rate, scale_max)
                canvas.fill_rect(px, py, tile_px, tile_px, rgb)
                disp_rgbs[dr][dc] = rgb
                disp_bands[dr][dc] = _contour_band(rate, scale_max)

    # Draw 10-level contour lines along boundaries where adjacent valid tiles cross a level
    for dr in range(disp_h):
        py = map_y0 + dr * tile_px
        for dc in range(disp_w):
            b0 = disp_bands[dr][dc]
            if b0 is None:
                continue
            px = map_x0 + dc * tile_px
            if dc + 1 < disp_w:
                b_right = disp_bands[dr][dc + 1]
                if b_right is not None and b_right != b0:
                    line_rgb = _blend_rgb(disp_rgbs[dr][dc], _CONTOUR_COLOR, 0.45)
                    canvas.fill_rect(px + tile_px - 1, py, 1, tile_px, line_rgb)
            if dr + 1 < disp_h:
                b_down = disp_bands[dr + 1][dc]
                if b_down is not None and b_down != b0:
                    line_rgb = _blend_rgb(disp_rgbs[dr][dc], _CONTOUR_COLOR, 0.45)
                    canvas.fill_rect(px, py + tile_px - 1, tile_px, 1, line_rgb)

    # World-aligned gridlines + labels on all four sides (every 8 for 64x64, every 20 for planetoid)
    x_ticks = _world_ticks(x, grid_w)
    y_ticks = _world_ticks(y, grid_h)
    text_scale = 1 if tile_px <= 4 and len(x_ticks) > 9 else 2
    lbl_half_h = 4 if text_scale == 1 else 7

    for wx in x_ticks:
        col = wx - x
        px = map_x0 + (col // stride) * tile_px
        if map_x0 < px < map_x0 + map_w:
            for gy in range(map_y0, map_y0 + map_h, 2):
                canvas.set_pixel(px, gy, _GRID_COLOR)
        tick_x = min(map_x0 + map_w - 1, px + tile_px // 2)
        # Bottom edge tick + label
        canvas.fill_rect(tick_x, map_y0 + map_h, 1, 5, _BORDER_COLOR)
        canvas.draw_text(tick_x, map_y0 + map_h + 9, str(wx), _TEXT_COLOR, scale=text_scale, align="center")
        # Top edge tick + label
        canvas.fill_rect(tick_x, map_y0 - 5, 1, 5, _BORDER_COLOR)
        canvas.draw_text(tick_x, map_y0 - 7 - 7 * text_scale, str(wx), _TEXT_COLOR, scale=text_scale, align="center")

    for wy in y_ticks:
        row = (grid_h - 1) - (wy - y)
        py = map_y0 + (row // stride) * tile_px
        grid_y = py + tile_px
        if map_y0 < grid_y < map_y0 + map_h:
            for gx in range(map_x0, map_x0 + map_w, 2):
                canvas.set_pixel(gx, grid_y, _GRID_COLOR)
        tick_y = min(map_y0 + map_h - 1, py + tile_px // 2)
        # Left edge tick + label
        canvas.fill_rect(map_x0 - 5, tick_y, 5, 1, _BORDER_COLOR)
        canvas.draw_text(map_x0 - 9, tick_y - lbl_half_h, str(wy), _TEXT_COLOR, scale=text_scale, align="right")
        # Right edge tick + label
        canvas.fill_rect(map_x0 + map_w, tick_y, 5, 1, _BORDER_COLOR)
        canvas.draw_text(map_x0 + map_w + 9, tick_y - lbl_half_h, str(wy), _TEXT_COLOR, scale=text_scale, align="left")

    # Axis titles
    canvas.draw_text(map_x0 + map_w // 2, map_y0 + map_h + 30, "WORLD X", _SUBTEXT_COLOR, scale=2, align="center")
    canvas.draw_text(8, map_y0 - 20, "Y", _SUBTEXT_COLOR, scale=2)

    # Map border
    canvas.draw_rect_outline(map_x0 - 1, map_y0 - 1, map_w + 2, map_h + 2, _BORDER_COLOR)

    # Crosshair + printed value at the strongest spots (up to 5, avoiding overlapping labels)
    if regions:
        placed_boxes: list[tuple[int, int, int, int]] = []
        for reg in regions[:5]:
            col = reg.peak_x - x
            row = (grid_h - 1) - (reg.peak_y - y)
            if not (0 <= col < grid_w and 0 <= row < grid_h):
                continue
            cx = map_x0 + (col // stride) * tile_px + tile_px // 2
            cy = map_y0 + (row // stride) * tile_px + tile_px // 2
            arm = max(5, min(9, tile_px + 2))
            # Dark halo + crisp white crosshair so it reads cleanly over any color
            canvas.fill_rect(cx - arm, cy - 1, arm * 2 + 1, 3, _TEXT_COLOR)
            canvas.fill_rect(cx - 1, cy - arm, 3, arm * 2 + 1, _TEXT_COLOR)
            canvas.fill_rect(cx - arm + 1, cy, arm * 2 - 1, 1, (255, 255, 255))
            canvas.fill_rect(cx, cy - arm + 1, 1, arm * 2 - 1, (255, 255, 255))

            val_txt = _fmt_num(reg.peak_rate * factor, signed=True)
            lbl_scale = 2 if tile_px >= 6 else 1
            tw = len(val_txt) * 6 * lbl_scale - lbl_scale
            th = 7 * lbl_scale
            bw = tw + 8
            bh = th + 6

            candidates = (
                (cx + arm + 3, cy - bh // 2),
                (cx - arm - 3 - bw, cy - bh // 2),
                (cx - bw // 2, cy - arm - 3 - bh),
                (cx - bw // 2, cy + arm + 3),
            )
            chosen: tuple[int, int] | None = None
            for bx, by in candidates:
                bx = max(map_x0 + 2, min(map_x0 + map_w - bw - 2, bx))
                by = max(map_y0 + 2, min(map_y0 + map_h - bh - 2, by))
                overlap = any(
                    not (bx + bw + 2 <= px0 or bx >= px1 + 2 or by + bh + 2 <= py0 or by >= py1 + 2)
                    for px0, py0, px1, py1 in placed_boxes
                )
                if not overlap:
                    chosen = (bx, by)
                    break
            if chosen is not None:
                bx, by = chosen
                placed_boxes.append((bx, by, bx + bw, by + bh))
                canvas.fill_rect(bx, by, bw, bh, (255, 255, 255))
                canvas.draw_rect_outline(bx, by, bw, bh, _TEXT_COLOR)
                canvas.draw_text(bx + 4, by + 3, val_txt, _TEXT_COLOR, scale=lbl_scale)

    # Diverging color key on the right (clear of right-side Y labels)
    bar_x = map_x0 + map_w + right_axis_w + 10
    bar_w = 22
    bar_y = map_y0 + 28
    bar_h = max(140, min(map_h - 90, 360))
    canvas.draw_text(bar_x, map_y0, unit_lbl, _SUBTEXT_COLOR, scale=2)

    for dy in range(bar_h):
        # Top = +scale_max, middle = 0, bottom = -scale_max
        norm = 1.0 - 2.0 * (dy / max(1, bar_h - 1))
        rgb = _rate_to_rgb(norm * scale_max, scale_max)
        canvas.fill_rect(bar_x, bar_y + dy, bar_w, 1, rgb)
    # Mark the 10 contour levels subtly on the colorbar
    for lvl in (-0.9, -0.7, -0.5, -0.3, -0.1, 0.1, 0.3, 0.5, 0.7, 0.9):
        ly = bar_y + int(round((1.0 - lvl) * 0.5 * (bar_h - 1)))
        canvas.fill_rect(bar_x, ly, 4, 1, _CONTOUR_COLOR)
        canvas.fill_rect(bar_x + bar_w - 4, ly, 4, 1, _CONTOUR_COLOR)
    canvas.draw_rect_outline(bar_x - 1, bar_y - 1, bar_w + 2, bar_h + 2, _BORDER_COLOR)

    # Key numeric ticks
    key_ticks = (
        (0.0, _fmt_num(scale_max * factor, signed=True)),
        (0.25, _fmt_num(scale_max * factor * 0.5, signed=True)),
        (0.5, "0"),
        (0.75, _fmt_num(-scale_max * factor * 0.5, signed=True)),
        (1.0, _fmt_num(-scale_max * factor, signed=True)),
    )
    for frac, txt in key_ticks:
        ty = bar_y + int(round(frac * (bar_h - 1)))
        canvas.fill_rect(bar_x + bar_w + 1, ty, 4, 1, _BORDER_COLOR)
        canvas.draw_text(bar_x + bar_w + 8, ty - 7, txt, _TEXT_COLOR, scale=2)

    # Swatches for unexplored/vacuum and newly explored/dug-out tiles
    sw_y = bar_y + bar_h + 22
    sw_size = 14
    canvas.fill_rect(bar_x, sw_y, sw_size, sw_size, _UNEXPLORED_COLOR)
    canvas.draw_rect_outline(bar_x, sw_y, sw_size, sw_size, _BORDER_COLOR)
    canvas.draw_text(bar_x + sw_size + 6, sw_y, "FOG/VAC", _SUBTEXT_COLOR, scale=2)

    sw_y2 = sw_y + 22
    canvas.fill_rect(bar_x, sw_y2, sw_size, sw_size, _HATCH_A)
    for oy in range(sw_size):
        for ox in range(sw_size):
            if ((ox + oy) // 2) % 2 == 0:
                canvas.set_pixel(bar_x + ox, sw_y2 + oy, _HATCH_B)
    canvas.draw_rect_outline(bar_x, sw_y2, sw_size, sw_size, _BORDER_COLOR)
    canvas.draw_text(bar_x + sw_size + 6, sw_y2, "NEW/DUG", _SUBTEXT_COLOR, scale=2)

    return canvas.encode_png()
