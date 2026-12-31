#!/usr/bin/env python3
"""Render a colony plan read into a PNG image and a compact text legend. Python 3.10+, stdlib only.

Drawing primitives (Canvas, PNG encoder, lines/shapes, bitmap font) are kept in small standalone
functions so shared drawing code can be factored out alongside oni_image.py later.
"""
from __future__ import annotations

import base64
import math
import struct
import zlib

MAX_LONG_SIDE = 1568
MAX_PIXELS = 1_150_000
MAX_TILE_PX = 48

# ---------------------------------------------------------------------------
# Color palette (dark architectural blueprint)
# ---------------------------------------------------------------------------

BG_OUTER = (15, 19, 27)
BG_EXPLORED = (25, 32, 45)
BG_UNEXPLORED = (8, 10, 14)
HATCH_UNEXPLORED = (16, 20, 28)

GRID_MINOR = (34, 43, 59)
GRID_MAJOR = (48, 60, 82)
AXIS_TEXT = (170, 184, 206)
TITLE_TEXT = (226, 234, 245)

TILE_SOLID = (76, 87, 106)
TILE_SOLID_EDGE = (108, 122, 146)
TILE_PERM = (60, 74, 94)
TILE_PERM_DOT = (118, 138, 166)
TILE_FARM = (76, 98, 64)
TILE_FARM_TOP = (118, 152, 92)
TILE_BACKWALL = (34, 44, 61)
TILE_LADDER = (178, 146, 94)
TILE_POLE = (134, 176, 198)

BLDG_FILL = (40, 56, 80)
BLDG_OUTLINE = (146, 176, 212)
BLDG_BUILD = (104, 168, 214)
BLDG_DISABLED = (128, 136, 150)
BLDG_DOOR_FILL = (72, 64, 42)
BLDG_DOOR_OUTLINE = (218, 176, 78)
BLDG_GATE_FILL = (56, 46, 78)
BLDG_GATE_OUTLINE = (182, 148, 230)
BLDG_PROBLEM = (255, 76, 76)
BLDG_PROBLEM_FILL = (84, 34, 38)

LABEL_BG = (14, 18, 26)
LABEL_TEXT = (238, 244, 252)
LABEL_PROBLEM = (255, 110, 110)

PORT_IN = (245, 248, 252)
PORT_OUT = (46, 214, 104)
PORT_BAT = (96, 216, 250)
PORT_CTRL = (250, 204, 64)
PORT_DARK = (14, 18, 26)
PORT_UNCONNECTED = (255, 92, 92)

NET_UNCONNECTED = (136, 146, 164)

# High-contrast, colorblind-friendly network palette (name, RGB).
NET_PALETTE = [
    ("yellow", (255, 212, 59)),
    ("cyan", (34, 211, 238)),
    ("pink", (244, 114, 182)),
    ("green", (74, 222, 128)),
    ("orange", (251, 146, 60)),
    ("blue", (96, 165, 250)),
    ("violet", (192, 132, 252)),
    ("coral", (251, 113, 133)),
    ("mint", (45, 212, 191)),
    ("lime", (190, 242, 100)),
]

# ---------------------------------------------------------------------------
# Standalone PNG encoder (stdlib only)
# ---------------------------------------------------------------------------


def _png_chunk(tag: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(tag)
    crc = zlib.crc32(data, crc) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)


def encode_png(width: int, height: int, rgb: bytes | bytearray) -> bytes:
    """Encode packed 24-bit RGB rows into a valid PNG byte string."""
    stride = width * 3
    if len(rgb) != stride * height:
        raise ValueError(f"Expected {stride * height} RGB bytes, got {len(rgb)}.")
    raw = bytearray((stride + 1) * height)
    mv = memoryview(rgb)
    for y in range(height):
        dst = y * (stride + 1)
        raw[dst] = 0  # Filter type 0 (None)
        raw[dst + 1 : dst + 1 + stride] = mv[y * stride : (y + 1) * stride]
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    idat = zlib.compress(bytes(raw), level=6)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", idat)
        + _png_chunk(b"IEND", b"")
    )


# ---------------------------------------------------------------------------
# Standalone raster Canvas & drawing primitives
# ---------------------------------------------------------------------------


class Canvas:
    """Minimal RGB pixel buffer with fast rectangle, line, circle and text helpers."""

    def __init__(self, width: int, height: int, bg: tuple[int, int, int] = BG_OUTER):
        self.width = width
        self.height = height
        self.buf = bytearray(bytes(bg) * (width * height))

    def set_px(self, x: int, y: int, color: tuple[int, int, int]) -> None:
        if 0 <= x < self.width and 0 <= y < self.height:
            idx = (y * self.width + x) * 3
            self.buf[idx] = color[0]
            self.buf[idx + 1] = color[1]
            self.buf[idx + 2] = color[2]

    def blend_px(self, x: int, y: int, color: tuple[int, int, int], alpha: float) -> None:
        if 0 <= x < self.width and 0 <= y < self.height:
            idx = (y * self.width + x) * 3
            inv = 1.0 - alpha
            self.buf[idx] = int(self.buf[idx] * inv + color[0] * alpha)
            self.buf[idx + 1] = int(self.buf[idx + 1] * inv + color[1] * alpha)
            self.buf[idx + 2] = int(self.buf[idx + 2] * inv + color[2] * alpha)

    def fill_rect(self, x: int, y: int, w: int, h: int, color: tuple[int, int, int]) -> None:
        x0 = max(0, x)
        y0 = max(0, y)
        x1 = min(self.width, x + w)
        y1 = min(self.height, y + h)
        if x0 >= x1 or y0 >= y1:
            return
        row = bytes(color) * (x1 - x0)
        stride = self.width * 3
        left = x0 * 3
        span = (x1 - x0) * 3
        for py in range(y0, y1):
            start = py * stride + left
            self.buf[start : start + span] = row

    def blend_rect(self, x: int, y: int, w: int, h: int, color: tuple[int, int, int], alpha: float) -> None:
        x0 = max(0, x)
        y0 = max(0, y)
        x1 = min(self.width, x + w)
        y1 = min(self.height, y + h)
        if x0 >= x1 or y0 >= y1:
            return
        inv = 1.0 - alpha
        cr, cg, cb = color[0] * alpha, color[1] * alpha, color[2] * alpha
        buf = self.buf
        stride = self.width * 3
        for py in range(y0, y1):
            idx = py * stride + x0 * 3
            for _ in range(x0, x1):
                buf[idx] = int(buf[idx] * inv + cr)
                buf[idx + 1] = int(buf[idx + 1] * inv + cg)
                buf[idx + 2] = int(buf[idx + 2] * inv + cb)
                idx += 3

    def to_png(self) -> bytes:
        return encode_png(self.width, self.height, self.buf)


def stroke_rect(
    canvas: Canvas,
    x: int,
    y: int,
    w: int,
    h: int,
    color: tuple[int, int, int],
    thickness: int = 1,
) -> None:
    if w <= 0 or h <= 0 or thickness <= 0:
        return
    t = min(thickness, w, h)
    canvas.fill_rect(x, y, w, t, color)
    canvas.fill_rect(x, y + h - t, w, t, color)
    canvas.fill_rect(x, y, t, h, color)
    canvas.fill_rect(x + w - t, y, t, h, color)


def draw_line(
    canvas: Canvas,
    x0: int,
    y0: int,
    x1: int,
    y1: int,
    color: tuple[int, int, int],
    thickness: int = 1,
) -> None:
    """Draw a line segment with integer thickness (fast-pathed for axis-aligned lines)."""
    if x0 == x1:
        lo, hi = (y0, y1) if y0 <= y1 else (y1, y0)
        off = thickness // 2
        canvas.fill_rect(x0 - off, lo, thickness, hi - lo + 1, color)
        return
    if y0 == y1:
        lo, hi = (x0, x1) if x0 <= x1 else (x1, x0)
        off = thickness // 2
        canvas.fill_rect(lo, y0 - off, hi - lo + 1, thickness, color)
        return
    dx = abs(x1 - x0)
    dy = abs(y1 - y0)
    sx = 1 if x0 < x1 else -1
    sy = 1 if y0 < y1 else -1
    err = dx - dy
    off = thickness // 2
    x, y = x0, y0
    while True:
        if thickness <= 1:
            canvas.set_px(x, y, color)
        else:
            canvas.fill_rect(x - off, y - off, thickness, thickness, color)
        if x == x1 and y == y1:
            break
        e2 = 2 * err
        if e2 > -dy:
            err -= dy
            x += sx
        if e2 < dx:
            err += dx
            y += sy


def draw_dashed_line(
    canvas: Canvas,
    x0: int,
    y0: int,
    x1: int,
    y1: int,
    color: tuple[int, int, int],
    dash: int = 4,
    gap: int = 3,
    thickness: int = 1,
) -> None:
    dist = math.hypot(x1 - x0, y1 - y0)
    if dist < 1:
        canvas.fill_rect(x0 - thickness // 2, y0 - thickness // 2, thickness, thickness, color)
        return
    step = dash + gap
    ux, uy = (x1 - x0) / dist, (y1 - y0) / dist
    pos = 0.0
    while pos < dist:
        end = min(dist, pos + dash)
        draw_line(
            canvas,
            int(round(x0 + ux * pos)),
            int(round(y0 + uy * pos)),
            int(round(x0 + ux * end)),
            int(round(y0 + uy * end)),
            color,
            thickness=thickness,
        )
        pos += step


def draw_circle(
    canvas: Canvas,
    cx: int,
    cy: int,
    r: int,
    fill: tuple[int, int, int] | None = None,
    stroke: tuple[int, int, int] | None = None,
    stroke_w: int = 1,
) -> None:
    if r <= 0:
        if fill is not None:
            canvas.set_px(cx, cy, fill)
        elif stroke is not None:
            canvas.set_px(cx, cy, stroke)
        return
    r_out_sq = (r + 0.4) ** 2
    r_in_sq = max(0.0, (r - stroke_w + 0.4)) ** 2
    for dy in range(-r, r + 1):
        for dx in range(-r, r + 1):
            d2 = dx * dx + dy * dy
            if d2 <= r_out_sq:
                if stroke is not None and d2 >= r_in_sq:
                    canvas.set_px(cx + dx, cy + dy, stroke)
                elif fill is not None:
                    canvas.set_px(cx + dx, cy + dy, fill)


def draw_diamond(
    canvas: Canvas,
    cx: int,
    cy: int,
    r: int,
    fill: tuple[int, int, int] | None = None,
    stroke: tuple[int, int, int] | None = None,
) -> None:
    for dy in range(-r, r + 1):
        span = r - abs(dy)
        for dx in range(-span, span + 1):
            if stroke is not None and (abs(dx) == span or abs(dy) == r):
                canvas.set_px(cx + dx, cy + dy, stroke)
            elif fill is not None:
                canvas.set_px(cx + dx, cy + dy, fill)


def draw_arrowhead(
    canvas: Canvas,
    tip_x: float,
    tip_y: float,
    dx: float,
    dy: float,
    color: tuple[int, int, int],
    size: float = 5.0,
    thickness: int = 2,
) -> None:
    length = math.hypot(dx, dy)
    if length < 1e-6:
        return
    ux, uy = dx / length, dy / length
    px, py = -uy, ux
    bx, by = tip_x - ux * size, tip_y - uy * size
    w = size * 0.65
    draw_line(canvas, int(round(tip_x)), int(round(tip_y)), int(round(bx + px * w)), int(round(by + py * w)), color, thickness)
    draw_line(canvas, int(round(tip_x)), int(round(tip_y)), int(round(bx - px * w)), int(round(by - py * w)), color, thickness)


# ---------------------------------------------------------------------------
# Standalone 3x5 and 5x7 bitmap fonts & text drawing
# ---------------------------------------------------------------------------

# 3x5 uppercase + digits + punctuation (each glyph is 5 rows of 3 bits, MSB left).
FONT_3X5: dict[str, tuple[int, ...]] = {
    " ": (0, 0, 0, 0, 0),
    "0": (7, 5, 5, 5, 7),
    "1": (2, 6, 2, 2, 7),
    "2": (7, 1, 7, 4, 7),
    "3": (7, 1, 7, 1, 7),
    "4": (5, 5, 7, 1, 1),
    "5": (7, 4, 7, 1, 7),
    "6": (7, 4, 7, 5, 7),
    "7": (7, 1, 2, 2, 2),
    "8": (7, 5, 7, 5, 7),
    "9": (7, 5, 7, 1, 7),
    "A": (2, 5, 7, 5, 5),
    "B": (6, 5, 6, 5, 6),
    "C": (7, 4, 4, 4, 7),
    "D": (6, 5, 5, 5, 6),
    "E": (7, 4, 6, 4, 7),
    "F": (7, 4, 6, 4, 4),
    "G": (7, 4, 5, 5, 7),
    "H": (5, 5, 7, 5, 5),
    "I": (7, 2, 2, 2, 7),
    "J": (1, 1, 1, 5, 7),
    "K": (5, 5, 6, 5, 5),
    "L": (4, 4, 4, 4, 7),
    "M": (5, 7, 7, 5, 5),
    "N": (5, 7, 7, 7, 5),
    "O": (7, 5, 5, 5, 7),
    "P": (7, 5, 7, 4, 4),
    "Q": (7, 5, 5, 7, 1),
    "R": (6, 5, 6, 5, 5),
    "S": (7, 4, 7, 1, 7),
    "T": (7, 2, 2, 2, 2),
    "U": (5, 5, 5, 5, 7),
    "V": (5, 5, 5, 5, 2),
    "W": (5, 5, 7, 7, 5),
    "X": (5, 5, 2, 5, 5),
    "Y": (5, 5, 2, 2, 2),
    "Z": (7, 1, 2, 4, 7),
    "-": (0, 0, 7, 0, 0),
    "+": (0, 2, 7, 2, 0),
    ".": (0, 0, 0, 0, 2),
    ",": (0, 0, 0, 2, 4),
    ":": (0, 2, 0, 2, 0),
    "/": (1, 1, 2, 4, 4),
    "#": (5, 7, 5, 7, 5),
    "!": (2, 2, 2, 0, 2),
    "?": (7, 1, 2, 0, 2),
    "[": (6, 4, 4, 4, 6),
    "]": (3, 1, 1, 1, 3),
    "(": (2, 4, 4, 4, 2),
    ")": (2, 1, 1, 1, 2),
    "_": (0, 0, 0, 0, 7),
}

# 5x7 crisp font (each glyph is 7 rows of 5 bits, MSB left).
FONT_5X7: dict[str, tuple[int, ...]] = {
    " ": (0, 0, 0, 0, 0, 0, 0),
    "0": (14, 17, 19, 21, 25, 17, 14),
    "1": (4, 12, 4, 4, 4, 4, 14),
    "2": (14, 17, 1, 2, 4, 8, 31),
    "3": (14, 17, 1, 6, 1, 17, 14),
    "4": (2, 6, 10, 18, 31, 2, 2),
    "5": (31, 16, 30, 1, 1, 17, 14),
    "6": (6, 8, 16, 30, 17, 17, 14),
    "7": (31, 1, 2, 4, 8, 8, 8),
    "8": (14, 17, 17, 14, 17, 17, 14),
    "9": (14, 17, 17, 15, 1, 2, 12),
    "A": (14, 17, 17, 31, 17, 17, 17),
    "B": (30, 17, 17, 30, 17, 17, 30),
    "C": (14, 17, 16, 16, 16, 17, 14),
    "D": (28, 18, 17, 17, 17, 18, 28),
    "E": (31, 16, 16, 30, 16, 16, 31),
    "F": (31, 16, 16, 30, 16, 16, 16),
    "G": (14, 17, 16, 23, 17, 17, 15),
    "H": (17, 17, 17, 31, 17, 17, 17),
    "I": (14, 4, 4, 4, 4, 4, 14),
    "J": (7, 2, 2, 2, 2, 18, 12),
    "K": (17, 18, 20, 24, 20, 18, 17),
    "L": (16, 16, 16, 16, 16, 16, 31),
    "M": (17, 27, 21, 21, 17, 17, 17),
    "N": (17, 25, 21, 19, 17, 17, 17),
    "O": (14, 17, 17, 17, 17, 17, 14),
    "P": (30, 17, 17, 30, 16, 16, 16),
    "Q": (14, 17, 17, 17, 21, 18, 13),
    "R": (30, 17, 17, 30, 20, 18, 17),
    "S": (14, 17, 16, 14, 1, 17, 14),
    "T": (31, 4, 4, 4, 4, 4, 4),
    "U": (17, 17, 17, 17, 17, 17, 14),
    "V": (17, 17, 17, 17, 17, 10, 4),
    "W": (17, 17, 17, 21, 21, 27, 17),
    "X": (17, 17, 10, 4, 10, 17, 17),
    "Y": (17, 17, 10, 4, 4, 4, 4),
    "Z": (31, 1, 2, 4, 8, 16, 31),
    "-": (0, 0, 0, 31, 0, 0, 0),
    "+": (0, 4, 4, 31, 4, 4, 0),
    ".": (0, 0, 0, 0, 0, 12, 12),
    ",": (0, 0, 0, 0, 0, 4, 8),
    ":": (0, 4, 0, 0, 0, 4, 0),
    "/": (1, 1, 2, 4, 8, 16, 16),
    "#": (10, 31, 10, 10, 31, 10, 0),
    "!": (4, 4, 4, 4, 4, 0, 4),
    "?": (14, 17, 1, 2, 4, 0, 4),
    "[": (14, 8, 8, 8, 8, 8, 14),
    "]": (14, 2, 2, 2, 2, 2, 14),
    "(": (2, 4, 8, 8, 8, 4, 2),
    ")": (8, 4, 2, 2, 2, 4, 8),
    "_": (0, 0, 0, 0, 0, 0, 31),
    "=": (0, 0, 31, 0, 31, 0, 0),
    "x": (0, 0, 17, 10, 4, 10, 17),
}


def measure_text(text: str, scale: int = 1, small: bool = False) -> tuple[int, int]:
    if not text:
        return 0, 0
    gw, gh = (3, 5) if small else (5, 7)
    return (len(text) * (gw + 1) - 1) * scale, gh * scale


def draw_text(
    canvas: Canvas,
    x: int,
    y: int,
    text: str,
    color: tuple[int, int, int],
    scale: int = 1,
    small: bool = False,
    bg: tuple[int, int, int] | None = None,
    pad: int = 1,
) -> None:
    if not text:
        return
    font = FONT_3X5 if small else FONT_5X7
    gw, gh = (3, 5) if small else (5, 7)
    if bg is not None:
        tw, th = measure_text(text, scale=scale, small=small)
        canvas.fill_rect(x - pad, y - pad, tw + pad * 2, th + pad * 2, bg)
    cx = x
    for ch in text:
        glyph = font.get(ch) or font.get(ch.upper()) or font["?"]
        for row_idx, bits in enumerate(glyph):
            if bits == 0:
                continue
            py = y + row_idx * scale
            for col_idx in range(gw):
                if bits & (1 << (gw - 1 - col_idx)):
                    if scale == 1:
                        canvas.set_px(cx + col_idx, py, color)
                    else:
                        canvas.fill_rect(cx + col_idx * scale, py, scale, scale, color)
        cx += (gw + 1) * scale


# ---------------------------------------------------------------------------
# Compact data decoders (matching PlanReads.cs / MapReads.cs)
# ---------------------------------------------------------------------------


def parse_rle(row: str) -> str:
    out: list[str] = []
    num = 0
    for ch in row:
        if "0" <= ch <= "9":
            num = num * 10 + (ord(ch) - 48)
        else:
            out.append(ch * (num if num > 0 else 1))
            num = 0
    return "".join(out)


def parse_coords(text: str) -> list[tuple[int, int]]:
    if not text:
        return []
    pts: list[tuple[int, int]] = []
    for token in text.split():
        if "," not in token:
            continue
        x_part, y_part = token.split(",", 1)
        x0, x1 = (int(p) for p in x_part.split("-", 1)) if "-" in x_part else (int(x_part), int(x_part))
        y0, y1 = (int(p) for p in y_part.split("-", 1)) if "-" in y_part else (int(y_part), int(y_part))
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                pts.append((x, y))
    return pts


# ---------------------------------------------------------------------------
# Plan layout & scaling
# ---------------------------------------------------------------------------


def choose_tile_px(
    w: int,
    h: int,
    margin_x: int,
    margin_y: int,
    max_side: int = MAX_LONG_SIDE,
    max_pixels: int = MAX_PIXELS,
    max_tile: int = MAX_TILE_PX,
) -> int:
    """Largest integer pixels/tile keeping image within max_side and max_pixels."""
    best = 1
    for t in range(1, max_tile + 1):
        iw = w * t + margin_x
        ih = h * t + margin_y
        if iw <= max_side and ih <= max_side and iw * ih <= max_pixels:
            best = t
        else:
            break
    return best


def _short_label(name: str, prefab: str, max_chars: int) -> str:
    """Compact readable building name that fits inside max_chars."""
    text = (name or prefab or "").strip()
    if len(text) <= max_chars:
        return text
    # Drop common filler words first.
    words = [w for w in text.replace("-", " ").split() if w.lower() not in ("of", "the", "a")]
    if len(words) >= 2:
        joined = " ".join(w[:4] for w in words)
        if len(joined) <= max_chars:
            return joined
        acronym = "".join(w[:3] for w in words[:2])
        if len(acronym) <= max_chars:
            return acronym
    return text[:max_chars]


def _net_color_map(net: dict | None) -> dict[int, tuple[str, tuple[int, int, int]]]:
    if not net:
        return {}
    ids: set[int] = set()
    for cell in net.get("cells") or ():
        if cell[3] >= 0:
            ids.add(int(cell[3]))
    for br in net.get("bridges") or ():
        if br[5] >= 0:
            ids.add(int(br[5]))
        if br[6] >= 0:
            ids.add(int(br[6]))
    for pt in net.get("ports") or ():
        if pt[3] >= 0:
            ids.add(int(pt[3]))
    ordered = sorted(ids)
    return {nid: NET_PALETTE[i % len(NET_PALETTE)] for i, nid in enumerate(ordered)}


# ---------------------------------------------------------------------------
# Plan renderer
# ---------------------------------------------------------------------------


def _draw_bridge(
    canvas: Canvas,
    x1: int,
    y1: int,
    x2: int,
    y2: int,
    directed: bool,
    color1: tuple[int, int, int],
    color2: tuple[int, int, int],
    tile_px: int,
    has_problem: bool,
) -> None:
    """Draw a bowed jump from (x1, y1) to (x2, y2) so it visually hops over middle tiles."""
    dx = x2 - x1
    dy = y2 - y1
    dist = math.hypot(dx, dy)
    if dist < 1:
        return
    # Perpendicular bow so the bridge clearly arcs over any wire/pipe in the middle cell.
    ux, uy = dx / dist, dy / dist
    px, py = -uy, ux
    bow = max(3.0, tile_px * 0.34)
    mx = (x1 + x2) * 0.5 + px * bow
    my = (y1 + y2) * 0.5 + py * bow

    steps = max(8, int(dist / 3))
    pts = []
    for i in range(steps + 1):
        t = i / steps
        omt = 1.0 - t
        qx = omt * omt * x1 + 2.0 * omt * t * mx + t * t * x2
        qy = omt * omt * y1 + 2.0 * omt * t * my + t * t * y2
        pts.append((int(round(qx)), int(round(qy))))

    line_w = max(2, tile_px // 8)
    # Dark casing under the bridge arch for clear over-crossing separation.
    for a, b in zip(pts, pts[1:]):
        draw_line(canvas, a[0], a[1], b[0], b[1], PORT_DARK, thickness=line_w + 2)

    mid = len(pts) // 2
    for i in range(len(pts) - 1):
        seg_col = BLDG_PROBLEM if has_problem else (color1 if i < mid else color2)
        draw_line(canvas, pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1], seg_col, thickness=line_w)

    end_r = max(2, tile_px // 6)
    if directed:
        # Input ring (white), output filled (green), plus arrowhead at midpoint.
        draw_circle(canvas, x1, y1, end_r, fill=PORT_IN, stroke=PORT_DARK, stroke_w=1)
        draw_circle(canvas, x2, y2, end_r, fill=PORT_OUT, stroke=PORT_DARK, stroke_w=1)
        a_prev = pts[max(0, mid - 1)]
        a_tip = pts[min(len(pts) - 1, mid + 1)]
        draw_arrowhead(
            canvas,
            a_tip[0],
            a_tip[1],
            a_tip[0] - a_prev[0],
            a_tip[1] - a_prev[1],
            PORT_OUT if not has_problem else BLDG_PROBLEM,
            size=max(4.0, tile_px * 0.28),
            thickness=max(1, line_w),
        )
    else:
        draw_circle(canvas, x1, y1, end_r, fill=color1, stroke=PORT_DARK, stroke_w=1)
        draw_circle(canvas, x2, y2, end_r, fill=color2, stroke=PORT_DARK, stroke_w=1)


def _draw_port(
    canvas: Canvas,
    cx: int,
    cy: int,
    io: str,
    net_id: int,
    net_colors: dict[int, tuple[str, tuple[int, int, int]]],
    tile_px: int,
) -> None:
    r = max(2, min(7, tile_px // 4))
    connected = net_id >= 0 and net_id in net_colors
    outer = net_colors[net_id][1] if connected else PORT_UNCONNECTED

    if io == "in":
        # White square with colored/red outer frame.
        s = r
        canvas.fill_rect(cx - s - 1, cy - s - 1, (s + 1) * 2 + 1, (s + 1) * 2 + 1, PORT_DARK)
        canvas.fill_rect(cx - s, cy - s, s * 2 + 1, s * 2 + 1, PORT_IN)
        stroke_rect(canvas, cx - s, cy - s, s * 2 + 1, s * 2 + 1, outer, thickness=1)
    elif io == "out":
        # Green filled circle with dark outline + colored halo if connected.
        draw_circle(canvas, cx, cy, r + 1, fill=PORT_DARK)
        draw_circle(canvas, cx, cy, r, fill=PORT_OUT, stroke=outer, stroke_w=1)
    elif io == "bat":
        draw_diamond(canvas, cx, cy, r + 1, fill=PORT_DARK)
        draw_diamond(canvas, cx, cy, r, fill=PORT_BAT, stroke=outer)
    else:
        draw_diamond(canvas, cx, cy, r + 1, fill=PORT_DARK)
        draw_diamond(canvas, cx, cy, r, fill=PORT_CTRL, stroke=outer)


def render_plan(data: dict) -> tuple[bytes, str, dict]:
    """Render plan JSON from PlanReads.cs into (png_bytes, summary_text, meta)."""
    left = int(data["x"])
    bottom = int(data["y"])
    w = int(data["w"])
    h = int(data["h"])
    world_name = data.get("world_name") or f"world {data.get('world', 0)}"
    network = data.get("network") or (data.get("net") or {}).get("kind")

    # Margins for world-relative coordinate axes and title.
    margin_left = 34
    margin_right = 10
    margin_top = 24
    margin_bottom = 22
    tile_px = choose_tile_px(w, h, margin_left + margin_right, margin_top + margin_bottom)

    img_w = w * tile_px + margin_left + margin_right
    img_h = h * tile_px + margin_top + margin_bottom
    canvas = Canvas(img_w, img_h, bg=BG_OUTER)

    grid_x0 = margin_left
    grid_y0 = margin_top
    grid_w = w * tile_px
    grid_h = h * tile_px

    def tile_rect(tx: int, ty: int) -> tuple[int, int]:
        px = grid_x0 + (tx - left) * tile_px
        py = grid_y0 + (bottom + h - 1 - ty) * tile_px
        return px, py

    def tile_center(tx: int, ty: int) -> tuple[int, int]:
        px, py = tile_rect(tx, ty)
        return px + tile_px // 2, py + tile_px // 2

    def in_view(tx: int, ty: int) -> bool:
        return left <= tx < left + w and bottom <= ty < bottom + h

    # 1. Explored background + grid lines.
    canvas.fill_rect(grid_x0, grid_y0, grid_w, grid_h, BG_EXPLORED)
    if tile_px >= 8:
        for i in range(w + 1):
            col = GRID_MAJOR if (left + i) % 5 == 0 else GRID_MINOR
            canvas.fill_rect(grid_x0 + i * tile_px, grid_y0, 1, grid_h, col)
        for j in range(h + 1):
            wy = bottom + h - j
            col = GRID_MAJOR if wy % 5 == 0 else GRID_MINOR
            canvas.fill_rect(grid_x0, grid_y0 + j * tile_px, grid_w, 1, col)
    else:
        for i in range(0, w + 1, 10):
            canvas.fill_rect(grid_x0 + i * tile_px, grid_y0, 1, grid_h, GRID_MINOR)
        for j in range(0, h + 1, 10):
            canvas.fill_rect(grid_x0, grid_y0 + j * tile_px, grid_w, 1, GRID_MINOR)

    # 2. Structure layers (backwalls, solid/permeable/farm tiles, ladders, poles).
    tiles = data.get("tiles") or {}
    for tx, ty in parse_coords(tiles.get("backwall", "")):
        if in_view(tx, ty):
            px, py = tile_rect(tx, ty)
            canvas.fill_rect(px + 1, py + 1, max(1, tile_px - 1), max(1, tile_px - 1), TILE_BACKWALL)

    for tx, ty in parse_coords(tiles.get("solid", "")):
        if in_view(tx, ty):
            px, py = tile_rect(tx, ty)
            canvas.fill_rect(px, py, tile_px, tile_px, TILE_SOLID)
            if tile_px >= 6:
                stroke_rect(canvas, px, py, tile_px, tile_px, TILE_SOLID_EDGE, thickness=1)

    for tx, ty in parse_coords(tiles.get("permeable", "")):
        if in_view(tx, ty):
            px, py = tile_rect(tx, ty)
            canvas.fill_rect(px, py, tile_px, tile_px, TILE_PERM)
            if tile_px >= 6:
                stroke_rect(canvas, px, py, tile_px, tile_px, TILE_SOLID_EDGE, thickness=1)
                step = max(3, tile_px // 3)
                for dy in range(2, tile_px - 1, step):
                    for dx in range(2, tile_px - 1, step):
                        canvas.set_px(px + dx, py + dy, TILE_PERM_DOT)

    for tx, ty in parse_coords(tiles.get("farm", "")):
        if in_view(tx, ty):
            px, py = tile_rect(tx, ty)
            canvas.fill_rect(px, py, tile_px, tile_px, TILE_FARM)
            if tile_px >= 6:
                canvas.fill_rect(px, py, tile_px, max(2, tile_px // 5), TILE_FARM_TOP)
                stroke_rect(canvas, px, py, tile_px, tile_px, TILE_SOLID_EDGE, thickness=1)

    for tx, ty in parse_coords(tiles.get("ladder", "")):
        if in_view(tx, ty):
            px, py = tile_rect(tx, ty)
            rail_off = max(1, tile_px // 4)
            canvas.fill_rect(px + rail_off, py, 1, tile_px, TILE_LADDER)
            canvas.fill_rect(px + tile_px - 1 - rail_off, py, 1, tile_px, TILE_LADDER)
            if tile_px >= 6:
                rung_step = max(3, tile_px // 3)
                for ry in range(py + 2, py + tile_px - 1, rung_step):
                    canvas.fill_rect(px + rail_off, ry, tile_px - 2 * rail_off, 1, TILE_LADDER)

    for tx, ty in parse_coords(tiles.get("pole", "")):
        if in_view(tx, ty):
            px, py = tile_rect(tx, ty)
            pw = max(1, tile_px // 8)
            canvas.fill_rect(px + tile_px // 2 - pw // 2, py, pw, tile_px, TILE_POLE)

    # 3. Buildings (outlines at true size, sorted top-to-bottom, left-to-right).
    raw_buildings = data.get("buildings") or []
    parsed_buildings = []
    for row in raw_buildings:
        bid = row[0]
        prefab = row[1]
        name = row[2] if len(row) > 2 and row[2] else prefab
        bx, by, bw, bh = int(row[3]), int(row[4]), int(row[5]), int(row[6])
        state = row[7] if len(row) > 7 else None
        problem = row[8] if len(row) > 8 else None
        kind = row[9] if len(row) > 9 else None
        parsed_buildings.append(
            {
                "id": bid,
                "prefab": prefab,
                "name": name,
                "x": bx,
                "y": by,
                "w": bw,
                "h": bh,
                "state": state,
                "problem": problem,
                "kind": kind,
            }
        )
    parsed_buildings.sort(key=lambda b: (-b["y"], b["x"], b["prefab"]))

    show_labels = tile_px >= 10
    labeled_buildings: list[tuple[int, dict]] = []
    label_num = 0

    for b in parsed_buildings:
        # Clip building footprint to viewport.
        vx0 = max(left, b["x"])
        vy0 = max(bottom, b["y"])
        vx1 = min(left + w, b["x"] + b["w"])
        vy1 = min(bottom + h, b["y"] + b["h"])
        if vx0 >= vx1 or vy0 >= vy1:
            continue

        px0, py1_top = tile_rect(vx0, vy1 - 1)
        pw = (vx1 - vx0) * tile_px
        ph = (vy1 - vy0) * tile_px

        has_problem = bool(b["problem"])
        kind = b["kind"]
        if has_problem:
            fill, outline = BLDG_PROBLEM_FILL, BLDG_PROBLEM
            border_w = 2 if tile_px >= 8 else 1
        elif kind == "door":
            fill, outline = BLDG_DOOR_FILL, BLDG_DOOR_OUTLINE
            border_w = 2 if tile_px >= 12 else 1
        elif kind == "gate":
            fill, outline = BLDG_GATE_FILL, BLDG_GATE_OUTLINE
            border_w = 1
        elif b["state"] == "build":
            fill, outline = BLDG_FILL, BLDG_BUILD
            border_w = 1
        elif b["state"] == "disabled":
            fill, outline = BLDG_FILL, BLDG_DISABLED
            border_w = 1
        else:
            fill, outline = BLDG_FILL, BLDG_OUTLINE
            border_w = 2 if tile_px >= 20 else 1

        canvas.blend_rect(px0, py1_top, pw, ph, fill, alpha=0.55)
        stroke_rect(canvas, px0, py1_top, pw, ph, outline, thickness=border_w)

        if kind == "door" and tile_px >= 8:
            # Draw center seam on doors so they read unmistakably as doors.
            if pw <= ph:
                canvas.fill_rect(px0 + pw // 2, py1_top + 2, 1, max(1, ph - 4), outline)
            else:
                canvas.fill_rect(px0 + 2, py1_top + ph // 2, max(1, pw - 4), 1, outline)

        # Number non-door buildings (and doors that have problems) when labels are enabled.
        if show_labels and (kind != "door" or has_problem):
            label_num += 1
            labeled_buildings.append((label_num, b))

    # 4. Network overlay (wires/pipes/rails/automation, bridges, ports).
    net = data.get("net")
    net_colors = _net_color_map(net)
    if net:
        cells = net.get("cells") or []
        base_thick = max(2, tile_px // 7)
        half = tile_px // 2

        for cell in cells:
            tx, ty, mask, nid = int(cell[0]), int(cell[1]), int(cell[2]), int(cell[3])
            tier = int(cell[4]) if len(cell) > 4 else 0
            if not in_view(tx, ty):
                continue
            cx, cy = tile_center(tx, ty)
            col = net_colors[nid][1] if nid in net_colors else NET_UNCONNECTED
            thick = base_thick + (1 if tier >= 2 or (network == "automation" and tier >= 1) else 0)
            if tile_px >= 24 and tier >= 2:
                thick = max(thick, base_thick + 2)

            # Draw ONLY actual connection bits from the game's UtilityConnections mask:
            # 1=Left, 2=Right, 4=Up, 8=Down.
            # Missing bit between neighboring tiles leaves a clear visible gap!
            px_left, py_top = tile_rect(tx, ty)
            px_right = px_left + tile_px - 1
            py_bottom = py_top + tile_px - 1
            if mask & 1:
                draw_line(canvas, cx, cy, px_left, cy, col, thickness=thick)
            if mask & 2:
                draw_line(canvas, cx, cy, px_right, cy, col, thickness=thick)
            if mask & 4:
                draw_line(canvas, cx, cy, cx, py_top, col, thickness=thick)
            if mask & 8:
                draw_line(canvas, cx, cy, cx, py_bottom, col, thickness=thick)

            # Center node: small dot on straight runs, larger on junctions (3+ edges) or isolated 0-edge stubs.
            deg = (mask & 1) + ((mask >> 1) & 1) + ((mask >> 2) & 1) + ((mask >> 3) & 1)
            if deg == 0:
                draw_circle(canvas, cx, cy, max(2, thick), fill=col, stroke=PORT_DARK, stroke_w=1)
            elif deg >= 3:
                draw_circle(canvas, cx, cy, max(2, thick), fill=col)
            else:
                canvas.fill_rect(cx - thick // 2, cy - thick // 2, thick, thick, col)

        # Bridges (drawn above wires so jumps over middle tiles are unmistakable).
        for br in net.get("bridges") or []:
            x1, y1, x2, y2 = int(br[0]), int(br[1]), int(br[2]), int(br[3])
            directed = bool(br[4])
            id1, id2 = int(br[5]), int(br[6])
            has_prob = len(br) > 8 and bool(br[8])
            if not (in_view(x1, y1) or in_view(x2, y2)):
                continue
            cx1, cy1 = tile_center(x1, y1)
            cx2, cy2 = tile_center(x2, y2)
            c1 = net_colors[id1][1] if id1 in net_colors else NET_UNCONNECTED
            c2 = net_colors[id2][1] if id2 in net_colors else NET_UNCONNECTED
            _draw_bridge(canvas, cx1, cy1, cx2, cy2, directed, c1, c2, tile_px, has_prob)

        # Building ports (drawn above wires so input/output sockets stay legible).
        for pt in net.get("ports") or []:
            tx, ty, io, nid = int(pt[0]), int(pt[1]), str(pt[2]), int(pt[3])
            if not in_view(tx, ty):
                continue
            cx, cy = tile_center(tx, ty)
            _draw_port(canvas, cx, cy, io, nid, net_colors, tile_px)

    # 5. Building labels (drawn above wires so numbers/names remain readable, tucked near top-left of building).
    if show_labels:
        use_small = tile_px < 24
        for num, b in labeled_buildings:
            vx0 = max(left, b["x"])
            vy0 = max(bottom, b["y"])
            vx1 = min(left + w, b["x"] + b["w"])
            vy1 = min(bottom + h, b["y"] + b["h"])
            px0, py0 = tile_rect(vx0, vy1 - 1)
            pw = (vx1 - vx0) * tile_px
            ph = (vy1 - vy0) * tile_px
            has_prob = bool(b["problem"])
            tag = f"!{num}" if has_prob else str(num)
            txt_col = LABEL_PROBLEM if has_prob else LABEL_TEXT

            # Fit "<num> <name>" cleanly; wrap onto 2 lines inside tall buildings instead of choppy truncation.
            gw = 4 if use_small else 6
            gh = 5 if use_small else 7
            avail_chars = max(0, (pw - 6) // gw)
            name_text = (b["name"] or b["prefab"] or "").strip()
            lines_to_draw: list[str]
            if avail_chars >= len(tag) + 1 + len(name_text) and ph >= gh + 6:
                lines_to_draw = [f"{tag} {name_text}"]
            elif not use_small and b["h"] >= 2 and ph >= gh * 2 + 12 and avail_chars >= len(tag) + 3 and " " in name_text:
                first_word, rest = name_text.split(" ", 1)
                line1 = f"{tag} {first_word}"[:avail_chars]
                line2 = rest[:avail_chars]
                lines_to_draw = [line1, line2]
            elif avail_chars >= len(tag) + 4 and ph >= gh + 6:
                short = _short_label(b["name"], b["prefab"], avail_chars - len(tag) - 1)
                lines_to_draw = [f"{tag} {short}" if short else tag]
            else:
                lines_to_draw = [tag]

            ly = py0 + 3
            for line in lines_to_draw:
                tw, th = measure_text(line, scale=1, small=use_small)
                lx = px0 + max(2, (pw - tw) // 2) if pw >= tw + 4 else px0 + 2
                draw_text(canvas, lx, ly, line, txt_col, scale=1, small=use_small, bg=LABEL_BG, pad=1)
                ly += th + 2

    # 6. Fog of war mask on top so nothing unexplored is ever shown.
    vis_rows = data.get("vis")
    if vis_rows:
        for row_idx, rle in enumerate(vis_rows):
            expanded = parse_rle(rle)
            ty = bottom + h - 1 - row_idx
            for col_idx, ch in enumerate(expanded):
                if ch == "?":
                    px, py = tile_rect(left + col_idx, ty)
                    canvas.fill_rect(px, py, tile_px, tile_px, BG_UNEXPLORED)
                    if tile_px >= 6:
                        draw_line(canvas, px, py + tile_px - 1, px + tile_px - 1, py, HATCH_UNEXPLORED, thickness=1)

    # 7. Border, title, and world-relative coordinate axes.
    stroke_rect(canvas, grid_x0 - 1, grid_y0 - 1, grid_w + 2, grid_h + 2, GRID_MAJOR, thickness=1)
    title = f"{world_name} [{left}..{left + w - 1}, {bottom}..{bottom + h - 1}] {w}x{h}"
    if network:
        title += f"  NET:{network.upper()}"
    draw_text(canvas, grid_x0, 7, title, TITLE_TEXT, scale=1, small=False)

    # Choose tick spacing so labels never overlap (~40+ px apart).
    tick_step = 5
    for candidate in (5, 10, 20, 25, 50):
        if candidate * tile_px >= 42:
            tick_step = candidate
            break
    else:
        tick_step = 50

    # X axis (bottom)
    first_x = ((left + tick_step - 1) // tick_step) * tick_step
    for wx in range(first_x, left + w, tick_step):
        tx_px = grid_x0 + (wx - left) * tile_px + tile_px // 2
        canvas.fill_rect(tx_px, grid_y0 + grid_h + 1, 1, 3, AXIS_TEXT)
        lbl = str(wx)
        tw, _ = measure_text(lbl, scale=1, small=True)
        draw_text(canvas, tx_px - tw // 2, grid_y0 + grid_h + 6, lbl, AXIS_TEXT, scale=1, small=True)

    # Y axis (left)
    first_y = ((bottom + tick_step - 1) // tick_step) * tick_step
    for wy in range(first_y, bottom + h, tick_step):
        ty_px = grid_y0 + (bottom + h - 1 - wy) * tile_px + tile_px // 2
        canvas.fill_rect(grid_x0 - 4, ty_px, 3, 1, AXIS_TEXT)
        lbl = str(wy)
        tw, th = measure_text(lbl, scale=1, small=True)
        draw_text(canvas, max(2, grid_x0 - 6 - tw), ty_px - th // 2, lbl, AXIS_TEXT, scale=1, small=True)

    png_bytes = canvas.to_png()
    summary = format_plan_text(data, labeled_buildings, parsed_buildings, net_colors, tile_px, img_w, img_h)
    meta = {
        "width": img_w,
        "height": img_h,
        "tile_px": tile_px,
        "pixels": img_w * img_h,
        "png_bytes": len(png_bytes),
    }
    return png_bytes, summary, meta


def format_plan_text(
    data: dict,
    labeled_buildings: list[tuple[int, dict]],
    all_buildings: list[dict],
    net_colors: dict[int, tuple[str, tuple[int, int, int]]],
    tile_px: int,
    img_w: int,
    img_h: int,
) -> str:
    """Short, clear text legend paired with the MCP image."""
    left, bottom, w, h = int(data["x"]), int(data["y"]), int(data["w"]), int(data["h"])
    world = data.get("world_name") or f"world {data.get('world', 0)}"
    network = data.get("network") or (data.get("net") or {}).get("kind")
    lines = [
        f"Plan: {world} x={left}..{left + w - 1} y={bottom}..{bottom + h - 1} ({w}x{h} tiles, {tile_px}px/tile, {img_w}x{img_h}px)"
        + (f" network={network}" if network else ""),
    ]
    unexp = data.get("unexplored", 0)
    if unexp:
        lines.append(f"Unexplored: {unexp} cells (dark hatch, hidden)")
    if data.get("rev"):
        lines.append(f"rev: {data['rev']}")

    key = "Symbols: gray=tile, dotted=mesh/airflow, olive=farm, tan=ladder, amber=door, red border=problem"
    if network:
        key += "; ports: white square=in, green circle=out, cyan diamond=battery, red rim=unconnected; curved arch=bridge"
    lines.append(key)

    if net_colors:
        net_info = (data.get("net") or {}).get("info") or {}
        parts = []
        for nid, (cname, _) in net_colors.items():
            info = net_info.get(str(nid))
            if info:
                parts.append(f"#{nid}({cname} {info.get('use_w', 0)}/{info.get('limit_w', 0)}W)")
            else:
                parts.append(f"#{nid}({cname})")
        lines.append("Networks: " + ", ".join(parts))

    if labeled_buildings:
        lines.append("Buildings (#|prefab|at|size|state|problem):")
        for num, b in labeled_buildings:
            row = [str(num), b["prefab"], f"{b['x']},{b['y']}", f"{b['w']}x{b['h']}"]
            if b["state"] or b["problem"]:
                row.append(b["state"] or "")
            if b["problem"]:
                row.append(b["problem"])
            lines.append("|".join(row))
    elif all_buildings:
        # Whole-planetoid overview mode (tile_px < 10): summarize counts + list problem buildings.
        counts: dict[str, int] = {}
        problems = []
        for b in all_buildings:
            counts[b["prefab"]] = counts.get(b["prefab"], 0) + 1
            if b["problem"]:
                problems.append(f"{b['prefab']}@{b['x']},{b['y']}({b['problem']})")
        top = sorted(counts.items(), key=lambda kv: (-kv[1], kv[0]))[:12]
        lines.append(
            f"Overview ({len(all_buildings)} buildings; zoom to 20x20..64x64 for labels): "
            + ", ".join(f"{k}:{v}" for k, v in top)
        )
        if problems:
            lines.append("Problems: " + "; ".join(problems[:20]))

    return "\n".join(lines)


def mcp_content(data: dict) -> list[dict]:
    """Build MCP tool content list: [image, short text]."""
    png_bytes, summary, _ = render_plan(data)
    return [
        {"type": "image", "data": base64.b64encode(png_bytes).decode("ascii"), "mimeType": "image/png"},
        {"type": "text", "text": summary},
    ]
