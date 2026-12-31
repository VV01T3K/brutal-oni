#!/usr/bin/env python3
"""Render an Oxygen Not Included Spaced Out starmap + rockets as a PNG image.

Python 3.10+ standard library only.

Usage:
  python tools/bridge/oni_starmap.py starmap.json rockets.json out.png
"""
from collections import deque
import json
import math
from pathlib import Path
import struct
import sys
import zlib

# ---- Small reusable drawing primitives (RGB bytearray) ----

FONT_5X7 = {
    " ": (0, 0, 0, 0, 0, 0, 0),
    "!": (4, 4, 4, 4, 4, 0, 4),
    '"': (10, 10, 0, 0, 0, 0, 0),
    "#": (10, 31, 10, 10, 31, 10, 0),
    "$": (4, 15, 20, 14, 5, 30, 4),
    "%": (25, 26, 4, 4, 11, 19, 0),
    "&": (12, 18, 20, 8, 21, 18, 13),
    "'": (4, 4, 0, 0, 0, 0, 0),
    "(": (2, 4, 8, 8, 8, 4, 2),
    ")": (8, 4, 2, 2, 2, 4, 8),
    "*": (0, 4, 21, 14, 21, 4, 0),
    "+": (0, 4, 4, 31, 4, 4, 0),
    ",": (0, 0, 0, 0, 0, 4, 8),
    "-": (0, 0, 0, 31, 0, 0, 0),
    ".": (0, 0, 0, 0, 0, 12, 12),
    "/": (1, 2, 4, 4, 8, 16, 0),
    "0": (14, 17, 19, 21, 25, 17, 14),
    "1": (4, 12, 4, 4, 4, 4, 14),
    "2": (14, 17, 1, 6, 8, 16, 31),
    "3": (30, 1, 1, 14, 1, 1, 30),
    "4": (2, 6, 10, 18, 31, 2, 2),
    "5": (31, 16, 30, 1, 1, 17, 14),
    "6": (6, 8, 16, 30, 17, 17, 14),
    "7": (31, 1, 2, 4, 8, 8, 8),
    "8": (14, 17, 17, 14, 17, 17, 14),
    "9": (14, 17, 17, 15, 1, 2, 12),
    ":": (0, 12, 12, 0, 12, 12, 0),
    ";": (0, 4, 4, 0, 4, 4, 8),
    "<": (2, 4, 8, 16, 8, 4, 2),
    "=": (0, 0, 31, 0, 31, 0, 0),
    ">": (8, 4, 2, 1, 2, 4, 8),
    "?": (14, 17, 1, 2, 4, 0, 4),
    "@": (14, 17, 23, 21, 23, 16, 14),
    "A": (14, 17, 17, 31, 17, 17, 17),
    "B": (30, 17, 17, 30, 17, 17, 30),
    "C": (14, 17, 16, 16, 16, 17, 14),
    "D": (30, 17, 17, 17, 17, 17, 30),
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
    "S": (15, 16, 16, 14, 1, 1, 30),
    "T": (31, 4, 4, 4, 4, 4, 4),
    "U": (17, 17, 17, 17, 17, 17, 14),
    "V": (17, 17, 17, 17, 17, 10, 4),
    "W": (17, 17, 17, 21, 21, 27, 17),
    "X": (17, 17, 10, 4, 10, 17, 17),
    "Y": (17, 17, 10, 4, 4, 4, 4),
    "Z": (31, 1, 2, 4, 8, 16, 31),
    "[": (14, 8, 8, 8, 8, 8, 14),
    "\\": (16, 8, 4, 4, 2, 1, 0),
    "]": (14, 2, 2, 2, 2, 2, 14),
    "^": (4, 10, 17, 0, 0, 0, 0),
    "_": (0, 0, 0, 0, 0, 0, 31),
    "`": (8, 4, 0, 0, 0, 0, 0),
    "a": (0, 0, 14, 1, 15, 17, 15),
    "b": (16, 16, 30, 17, 17, 17, 30),
    "c": (0, 0, 14, 16, 16, 17, 14),
    "d": (1, 1, 15, 17, 17, 17, 15),
    "e": (0, 0, 14, 17, 31, 16, 14),
    "f": (6, 8, 30, 8, 8, 8, 8),
    "g": (0, 0, 15, 17, 15, 1, 14),
    "h": (16, 16, 30, 17, 17, 17, 17),
    "i": (4, 0, 12, 4, 4, 4, 14),
    "j": (2, 0, 6, 2, 2, 18, 12),
    "k": (16, 16, 18, 20, 24, 20, 18),
    "l": (12, 4, 4, 4, 4, 4, 14),
    "m": (0, 0, 26, 21, 21, 17, 17),
    "n": (0, 0, 30, 17, 17, 17, 17),
    "o": (0, 0, 14, 17, 17, 17, 14),
    "p": (0, 0, 30, 17, 30, 16, 16),
    "q": (0, 0, 15, 17, 15, 1, 1),
    "r": (0, 0, 22, 24, 16, 16, 16),
    "s": (0, 0, 15, 16, 14, 1, 30),
    "t": (8, 8, 30, 8, 8, 9, 6),
    "u": (0, 0, 17, 17, 17, 19, 13),
    "v": (0, 0, 17, 17, 17, 10, 4),
    "w": (0, 0, 17, 17, 21, 21, 10),
    "x": (0, 0, 17, 10, 4, 10, 17),
    "y": (0, 0, 17, 17, 15, 1, 14),
    "z": (0, 0, 31, 2, 4, 8, 31),
    "{": (6, 8, 8, 16, 8, 8, 6),
    "|": (4, 4, 4, 4, 4, 4, 4),
    "}": (12, 2, 2, 1, 2, 2, 12),
    "~": (0, 0, 10, 21, 0, 0, 0),
}


def make_canvas(width, height, bg=(15, 18, 28)):
    buf = bytearray(width * height * 3)
    r, g, b = bg
    row = bytes((r, g, b)) * width
    for y in range(height):
        start = y * width * 3
        buf[start:start + width * 3] = row
    return buf


def set_pixel(buf, width, height, x, y, color, alpha=1.0):
    if x < 0 or x >= width or y < 0 or y >= height:
        return
    idx = (y * width + x) * 3
    if alpha >= 1.0:
        buf[idx] = color[0]
        buf[idx + 1] = color[1]
        buf[idx + 2] = color[2]
    else:
        inv = 1.0 - alpha
        buf[idx] = int(buf[idx] * inv + color[0] * alpha)
        buf[idx + 1] = int(buf[idx + 1] * inv + color[1] * alpha)
        buf[idx + 2] = int(buf[idx + 2] * inv + color[2] * alpha)


def fill_rect(buf, width, height, x0, y0, x1, y1, color, alpha=1.0):
    xa = max(0, int(min(x0, x1)))
    xb = min(width - 1, int(max(x0, x1)))
    ya = max(0, int(min(y0, y1)))
    yb = min(height - 1, int(max(y0, y1)))
    for y in range(ya, yb + 1):
        for x in range(xa, xb + 1):
            set_pixel(buf, width, height, x, y, color, alpha)


def draw_rect(buf, width, height, x0, y0, x1, y1, color):
    draw_line(buf, width, height, x0, y0, x1, y0, color)
    draw_line(buf, width, height, x1, y0, x1, y1, color)
    draw_line(buf, width, height, x1, y1, x0, y1, color)
    draw_line(buf, width, height, x0, y1, x0, y0, color)


def draw_line(buf, width, height, x0, y0, x1, y1, color, thickness=1, dash=0, alpha=1.0):
    x0i, y0i, x1i, y1i = int(round(x0)), int(round(y0)), int(round(x1)), int(round(y1))
    dx = abs(x1i - x0i)
    dy = abs(y1i - y0i)
    sx = 1 if x0i < x1i else -1
    sy = 1 if y0i < y1i else -1
    err = dx - dy
    step = 0
    rad = max(0, thickness // 2)
    while True:
        if dash <= 0 or (step // dash) % 2 == 0:
            if rad == 0:
                set_pixel(buf, width, height, x0i, y0i, color, alpha)
            else:
                for oy in range(-rad, rad + 1):
                    for ox in range(-rad, rad + 1):
                        if ox * ox + oy * oy <= rad * rad + 1:
                            set_pixel(buf, width, height, x0i + ox, y0i + oy, color, alpha)
        if x0i == x1i and y0i == y1i:
            break
        e2 = 2 * err
        if e2 > -dy:
            err -= dy
            x0i += sx
        if e2 < dx:
            err += dx
            y0i += sy
        step += 1


def draw_polygon(buf, width, height, points, fill=None, outline=None, outline_thickness=1, fill_alpha=1.0):
    if len(points) < 3:
        return
    if fill is not None:
        ys = [p[1] for p in points]
        y_min = max(0, int(math.floor(min(ys))))
        y_max = min(height - 1, int(math.ceil(max(ys))))
        n = len(points)
        for y in range(y_min, y_max + 1):
            yf = y + 0.5
            xs = []
            for i in range(n):
                x1, y1 = points[i]
                x2, y2 = points[(i + 1) % n]
                if (y1 <= yf < y2) or (y2 <= yf < y1):
                    xs.append(x1 + (yf - y1) * (x2 - x1) / (y2 - y1))
            xs.sort()
            for i in range(0, len(xs) - 1, 2):
                xa = max(0, int(math.ceil(xs[i])))
                xb = min(width - 1, int(math.floor(xs[i + 1])))
                for x in range(xa, xb + 1):
                    set_pixel(buf, width, height, x, y, fill, fill_alpha)
    if outline is not None:
        n = len(points)
        for i in range(n):
            x1, y1 = points[i]
            x2, y2 = points[(i + 1) % n]
            draw_line(buf, width, height, x1, y1, x2, y2, outline, thickness=outline_thickness)


def draw_circle(buf, width, height, cx, cy, radius, fill=None, outline=None, outline_thickness=1):
    r = int(round(radius))
    cxi, cyi = int(round(cx)), int(round(cy))
    if fill is not None:
        r2 = radius * radius
        for oy in range(-r, r + 1):
            for ox in range(-r, r + 1):
                if ox * ox + oy * oy <= r2:
                    set_pixel(buf, width, height, cxi + ox, cyi + oy, fill)
    if outline is not None:
        steps = max(24, int(2 * math.pi * max(radius, 1)))
        pts = [
            (cx + radius * math.cos(2 * math.pi * i / steps), cy + radius * math.sin(2 * math.pi * i / steps))
            for i in range(steps)
        ]
        for i in range(steps):
            x1, y1 = pts[i]
            x2, y2 = pts[(i + 1) % steps]
            draw_line(buf, width, height, x1, y1, x2, y2, outline, thickness=outline_thickness)


def text_size(text, scale=1):
    if not text:
        return (0, 7 * scale)
    return (len(text) * 6 * scale - scale, 7 * scale)


def draw_text(buf, width, height, x, y, text, color, scale=1, bg=None, pad=2):
    if not text:
        return
    tw, th = text_size(text, scale)
    xi, yi = int(round(x)), int(round(y))
    if bg is not None:
        fill_rect(buf, width, height, xi - pad, yi - pad, xi + tw + pad, yi + th + pad, bg, alpha=0.82)
    cx = xi
    for ch in text:
        glyph = FONT_5X7.get(ch, FONT_5X7["?"])
        for row_i, bits in enumerate(glyph):
            for col_i in range(5):
                if bits & (1 << (4 - col_i)):
                    for sy in range(scale):
                        for sx in range(scale):
                            set_pixel(buf, width, height, cx + col_i * scale + sx, yi + row_i * scale + sy, color)
        cx += 6 * scale


def encode_png(width, height, rgb_bytes):
    def chunk(tag, data):
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    stride = width * 3
    raw = bytearray((stride + 1) * height)
    for y in range(height):
        raw[y * (stride + 1)] = 0
        raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)] = rgb_bytes[y * stride:(y + 1) * stride]
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", ihdr)
        + chunk(b"IDAT", zlib.compress(bytes(raw), level=6))
        + chunk(b"IEND", b"")
    )


def write_png(path, width, height, rgb_bytes):
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    Path(path).write_bytes(encode_png(width, height, rgb_bytes))


# ---- Hex grid geometry matching ONI AxialUtil.AxialToWorld(r, q) ----

AXIAL_DIRS = ((1, 0), (1, -1), (0, -1), (-1, 0), (-1, 1), (0, 1))
SQRT3 = math.sqrt(3.0)


def hex_distance(a, b):
    dq = a[0] - b[0]
    dr = a[1] - b[1]
    ds = (-a[0] - a[1]) - (-b[0] - b[1])
    return (abs(dq) + abs(dr) + abs(ds)) // 2


def grid_radius_from_total(total_hexes):
    """Solve 1 + 3*R*(R+1) == total_hexes for R (ClusterGrid.GenerateGrid)."""
    if not total_hexes or total_hexes <= 1:
        return 0
    r = int(round((-3.0 + math.sqrt(9.0 + 12.0 * (total_hexes - 1))) / 6.0))
    return max(0, r)


def all_hexes_in_radius(radius):
    out = []
    for q in range(-radius, radius + 1):
        r_min = max(-radius, -q - radius)
        r_max = min(radius, -q + radius)
        for r in range(r_min, r_max + 1):
            out.append((q, r))
    return out


def axial_to_world(q, r):
    """Matches ONI AxialUtil.AxialToWorld(r, q): pointy-top hexes with r horizontal, q vertical."""
    wx = SQRT3 * r + (SQRT3 / 2.0) * q
    wy = 1.5 * q
    return wx, wy


def hex_corners(cx, cy, size):
    """Pointy-top hex vertices matching AxialUtil.AxialToWorld."""
    pts = []
    for i in range(6):
        angle = math.radians(60 * i - 30)
        pts.append((cx + size * math.cos(angle), cy + size * math.sin(angle)))
    return pts


def hex_path(start, end, valid_set, blocked_asteroids=()):
    """Shortest axial path matching ClusterGrid.GetPath (avoids intermediate asteroids)."""
    if start == end:
        return [start]
    blocked = set(blocked_asteroids) - {start, end}
    queue = deque([start])
    prev = {start: None}
    while queue:
        cur = queue.popleft()
        for dq, dr in AXIAL_DIRS:
            nxt = (cur[0] + dq, cur[1] + dr)
            if nxt in prev or nxt not in valid_set or nxt in blocked:
                continue
            prev[nxt] = cur
            if nxt == end:
                path = []
                node = end
                while node is not None:
                    path.append(node)
                    node = prev[node]
                path.reverse()
                return path
            queue.append(nxt)
    return None


def hex_region_boundary_edges(center, radius, valid_set, hex_to_px, size, inset=0.0):
    """Outer boundary segments of the set of hexes within hex_distance <= radius."""
    if radius < 0:
        return []
    region = {h for h in valid_set if hex_distance(center, h) <= radius}
    # Pointy-top hex edge i (from corner i to corner (i+1)%6) borders neighbor direction edge_dirs[i].
    # Corner angles: -30, 30, 90, 150, 210, 270 deg (in screen coords where +y is down).
    # Edge mid-angles: 0 (E), 60 (SE), 120 (SW), 180 (W), 240 (NW), 300 (NE).
    # With wx = sqrt3*r + sqrt3/2*q, wy = 1.5*q:
    #   E  = (q=0, r=+1), SE = (q=+1, r=0), SW = (q=+1, r=-1),
    #   W  = (q=0, r=-1), NW = (q=-1, r=0), NE = (q=-1, r=+1).
    edge_dirs = ((0, 1), (1, 0), (1, -1), (0, -1), (-1, 0), (-1, 1))
    edges = []
    draw_size = max(2.0, size - inset)
    for h in region:
        cx, cy = hex_to_px(h[0], h[1])
        corners = hex_corners(cx, cy, draw_size)
        for i, (dq, dr) in enumerate(edge_dirs):
            nb = (h[0] + dq, h[1] + dr)
            if nb not in region:
                edges.append((corners[i], corners[(i + 1) % 6]))
    return edges


# ---- Starmap rendering ----

ROCKET_COLORS = (
    (56, 189, 248),   # cyan
    (251, 146, 60),   # orange
    (163, 230, 53),   # lime
    (232, 121, 249),  # magenta
    (250, 204, 21),   # yellow
    (248, 113, 113),  # coral
)

BG_COLOR = (12, 16, 26)
PANEL_BG = (19, 25, 38)
BORDER_COLOR = (52, 66, 92)
HEX_UNREVEALED_FILL = (20, 25, 38)
HEX_UNREVEALED_EDGE = (36, 45, 64)
HEX_REVEALED_FILL = (32, 46, 70)
HEX_REVEALED_EDGE = (74, 102, 142)
HEX_PLACE_FILL = (40, 58, 86)

ASTEROID_KNOWN_COLOR = (74, 222, 128)
ASTEROID_UNKNOWN_COLOR = (250, 204, 21)
POI_HARVEST_COLOR = (167, 139, 250)
POI_OTHER_COLOR = (148, 163, 184)
TEXT_MAIN = (232, 238, 248)
TEXT_MUTED = (156, 170, 194)
TEXT_BG = (14, 19, 30)


def _normalize_rockets(rockets_data):
    if isinstance(rockets_data, dict):
        return rockets_data.get("list", [])
    if isinstance(rockets_data, list):
        return rockets_data
    return []


def _short_label(name, max_len=18):
    if len(name) <= max_len:
        return name
    return name[:max_len - 1] + "."


def _draw_arrow(buf, w, h, x0, y0, x1, y1, color, head_len=9.0):
    ang = math.atan2(y1 - y0, x1 - x0)
    for delta in (2.6, -2.6):
        ax = x1 + head_len * math.cos(ang + delta)
        ay = y1 + head_len * math.sin(ang + delta)
        draw_line(buf, w, h, x1, y1, ax, ay, color, thickness=2)


def render_starmap(starmap_data, rockets_data, width=1200, height=920):
    """Render starmap + rockets into an RGB bytearray of size width*height*3."""
    if max(width, height) > 1568:
        raise ValueError("Longest side must be at most 1568 pixels.")

    places = starmap_data.get("places") or []
    rockets = _normalize_rockets(rockets_data)
    total_hexes = int(starmap_data.get("total_hexes") or 0)
    revealed_count = int(starmap_data.get("revealed_hexes") or 0)
    distances_from = starmap_data.get("distances_from") or "Origin"

    radius = grid_radius_from_total(total_hexes)
    for p in places:
        radius = max(radius, hex_distance((0, 0), (int(p["q"]), int(p["r"]))))
    for rk in rockets:
        at = rk.get("at") or {}
        if "q" in at and "r" in at:
            radius = max(radius, hex_distance((0, 0), (int(at["q"]), int(at["r"]))))
        dst = rk.get("destination") or {}
        if "q" in dst and "r" in dst:
            radius = max(radius, hex_distance((0, 0), (int(dst["q"]), int(dst["r"]))))
    radius = max(radius, 3)

    all_hexes = all_hexes_in_radius(radius)
    valid_set = set(all_hexes)

    # Revealed hexes: use explicit 'revealed' list if present; otherwise confirmed place/rocket hexes.
    explicit_revealed = starmap_data.get("revealed")
    revealed_set = set()
    has_explicit_revealed = isinstance(explicit_revealed, list) and len(explicit_revealed) > 0
    if has_explicit_revealed:
        for item in explicit_revealed:
            if isinstance(item, (list, tuple)) and len(item) == 2:
                revealed_set.add((int(item[0]), int(item[1])))
            elif isinstance(item, dict) and "q" in item and "r" in item:
                revealed_set.add((int(item["q"]), int(item["r"])))
    place_by_hex = {}
    asteroid_hexes = set()
    for p in places:
        h = (int(p["q"]), int(p["r"]))
        revealed_set.add(h)
        place_by_hex[h] = p
        if p.get("kind") == "Asteroid":
            asteroid_hexes.add(h)
    for rk in rockets:
        at = rk.get("at") or {}
        if "q" in at and "r" in at:
            revealed_set.add((int(at["q"]), int(at["r"])))

    # Layout: title bar at top, map with axes on left, key + rockets on right.
    map_left, map_top = 66, 62
    map_right, map_bottom = width - 294, height - 54
    map_w = map_right - map_left
    map_h = map_bottom - map_top

    world_pts = [axial_to_world(q, r) for q, r in all_hexes]
    min_wx = min(p[0] for p in world_pts) - SQRT3 / 2.0
    max_wx = max(p[0] for p in world_pts) + SQRT3 / 2.0
    min_wy = min(p[1] for p in world_pts) - 1.0
    max_wy = max(p[1] for p in world_pts) + 1.0

    scale_px = min((map_w - 28) / (max_wx - min_wx), (map_h - 28) / (max_wy - min_wy))
    cx_map = (map_left + map_right) / 2.0
    cy_map = (map_top + map_bottom) / 2.0
    mid_wx = (min_wx + max_wx) / 2.0
    mid_wy = (min_wy + max_wy) / 2.0

    def hex_to_px(q, r):
        wx, wy = axial_to_world(q, r)
        return (cx_map + (wx - mid_wx) * scale_px, cy_map + (wy - mid_wy) * scale_px)

    hex_size = scale_px * 0.96
    buf = make_canvas(width, height, BG_COLOR)

    # Header bar
    fill_rect(buf, width, height, 0, 0, width - 1, 44, PANEL_BG)
    draw_line(buf, width, height, 0, 44, width - 1, 44, BORDER_COLOR)
    title = f"ONI STARMAP  |  Origin: {distances_from}  |  Revealed: {revealed_count}/{total_hexes or len(all_hexes)} hexes  |  Rockets: {len(rockets)}"
    draw_text(buf, width, height, 18, 15, title, TEXT_MAIN, scale=2)

    # Map frame
    fill_rect(buf, width, height, map_left, map_top, map_right, map_bottom, (14, 18, 29))
    draw_rect(buf, width, height, map_left, map_top, map_right, map_bottom, BORDER_COLOR)

    # Draw axes (q vertical on left, r horizontal on bottom)
    draw_text(buf, width, height, 10, (map_top + map_bottom) // 2 - 14, "q", TEXT_MAIN, scale=2)
    draw_text(buf, width, height, (map_left + map_right) // 2 - 60, height - 22, "r (axial hex coord)", TEXT_MAIN, scale=1)
    tick_step = 2 if radius > 6 else 1
    for q in range(-radius, radius + 1, tick_step):
        _, py = hex_to_px(q, 0)
        if map_top + 8 <= py <= map_bottom - 8:
            draw_line(buf, width, height, map_left - 5, py, map_left, py, TEXT_MUTED)
            lbl = f"{q:+d}" if q != 0 else " 0"
            draw_text(buf, width, height, map_left - 34, py - 3, lbl, TEXT_MUTED, scale=1)
    for r in range(-radius, radius + 1, tick_step):
        px, _ = hex_to_px(0, r)
        if map_left + 12 <= px <= map_right - 12:
            draw_line(buf, width, height, px, map_bottom, px, map_bottom + 5, TEXT_MUTED)
            lbl = f"{r:+d}" if r != 0 else "0"
            tw, _ = text_size(lbl, 1)
            draw_text(buf, width, height, px - tw // 2, map_bottom + 9, lbl, TEXT_MUTED, scale=1)

    # Draw hex tiles
    for q, r in all_hexes:
        cx, cy = hex_to_px(q, r)
        corners = hex_corners(cx, cy, hex_size)
        is_rev = (q, r) in revealed_set
        is_place = (q, r) in place_by_hex
        fill = HEX_PLACE_FILL if is_place else (HEX_REVEALED_FILL if is_rev else HEX_UNREVEALED_FILL)
        edge = HEX_REVEALED_EDGE if is_rev else HEX_UNREVEALED_EDGE
        draw_polygon(buf, width, height, corners, fill=fill, outline=edge)

    # Draw rocket round-trip return range rings (floor(range_hexes_now / 2))
    for idx, rk in enumerate(rockets):
        color = ROCKET_COLORS[idx % len(ROCKET_COLORS)]
        at = rk.get("at") or {}
        if "q" not in at or "r" not in at:
            continue
        origin = (int(at["q"]), int(at["r"]))
        one_way = int(rk.get("range_hexes_now") or 0)
        return_radius = one_way // 2
        if return_radius > 0:
            inset = 1.5 + idx * 2.5
            edges = hex_region_boundary_edges(origin, return_radius, valid_set, hex_to_px, hex_size, inset=inset)
            for p1, p2 in edges:
                draw_line(buf, width, height, p1[0], p1[1], p2[0], p2[1], color, thickness=2)

    # Draw rocket routes (at -> destination)
    for idx, rk in enumerate(rockets):
        color = ROCKET_COLORS[idx % len(ROCKET_COLORS)]
        at = rk.get("at") or {}
        dst = rk.get("destination") or {}
        if "q" not in at or "r" not in at or "q" not in dst or "r" not in dst:
            continue
        start = (int(at["q"]), int(at["r"]))
        end = (int(dst["q"]), int(dst["r"]))
        if start == end:
            continue
        path = hex_path(start, end, valid_set, blocked_asteroids=asteroid_hexes) or [start, end]
        for i in range(len(path) - 1):
            x0, y0 = hex_to_px(*path[i])
            x1, y1 = hex_to_px(*path[i + 1])
            draw_line(buf, width, height, x0, y0, x1, y1, color, thickness=2, dash=6)
        x0, y0 = hex_to_px(*path[-2])
        x1, y1 = hex_to_px(*path[-1])
        _draw_arrow(buf, width, height, x0, y0, x1, y1, color)
        if rk.get("round_trip"):
            rx0, ry0 = hex_to_px(*path[1])
            rx1, ry1 = hex_to_px(*path[0])
            _draw_arrow(buf, width, height, rx0, ry0, rx1, ry1, color)

    # Draw places (asteroids & POIs) and their names
    for p in places:
        q, r = int(p["q"]), int(p["r"])
        cx, cy = hex_to_px(q, r)
        kind = p.get("kind") or "POI"
        if kind == "Asteroid":
            color = ASTEROID_UNKNOWN_COLOR if p.get("undiscovered") else ASTEROID_KNOWN_COLOR
            draw_circle(buf, width, height, cx, cy, max(6.0, hex_size * 0.42), fill=color, outline=(12, 16, 26))
        elif p.get("harvestable_kg_now") is not None:
            r_d = max(5.0, hex_size * 0.36)
            diamond = [(cx, cy - r_d), (cx + r_d, cy), (cx, cy + r_d), (cx - r_d, cy)]
            draw_polygon(buf, width, height, diamond, fill=POI_HARVEST_COLOR, outline=(12, 16, 26))
        else:
            r_s = max(4.0, hex_size * 0.28)
            fill_rect(buf, width, height, cx - r_s, cy - r_s, cx + r_s, cy + r_s, POI_OTHER_COLOR)

        label = _short_label(str(p.get("name") or ""), 18)
        tw, th = text_size(label, 1)
        lx = max(map_left + 4, min(map_right - tw - 4, int(round(cx - tw / 2))))
        ly = int(round(cy + hex_size * 0.50))
        if ly + th > map_bottom - 4:
            ly = int(round(cy - hex_size * 0.50 - th))
        draw_text(buf, width, height, lx, ly, label, TEXT_MAIN, scale=1, bg=TEXT_BG, pad=1)

    # Draw rocket markers (offset around hex if multiple share a hex)
    by_hex = {}
    for idx, rk in enumerate(rockets):
        at = rk.get("at") or {}
        if "q" in at and "r" in at:
            by_hex.setdefault((int(at["q"]), int(at["r"])), []).append((idx, rk))
    for h, items in by_hex.items():
        cx, cy = hex_to_px(*h)
        for slot, (idx, rk) in enumerate(items):
            color = ROCKET_COLORS[idx % len(ROCKET_COLORS)]
            ang = -math.pi / 2.0 + slot * (2.0 * math.pi / max(len(items), 1))
            off = hex_size * 0.45 if (len(items) > 1 or h in place_by_hex) else 0.0
            rx = cx + off * math.cos(ang)
            ry = cy + off * math.sin(ang)
            tri = [(rx, ry - 7), (rx + 6, ry + 5), (rx - 6, ry + 5)]
            draw_polygon(buf, width, height, tri, fill=color, outline=(10, 12, 18))
            tag = f"R{idx + 1}"
            draw_text(buf, width, height, rx + 7, ry - 5, tag, color, scale=1, bg=TEXT_BG, pad=1)

    # Right side panel: Key & Rockets list
    px0, py0, px1, py1 = map_right + 14, map_top, width - 16, map_bottom
    fill_rect(buf, width, height, px0, py0, px1, py1, PANEL_BG)
    draw_rect(buf, width, height, px0, py0, px1, py1, BORDER_COLOR)

    y = py0 + 14
    draw_text(buf, width, height, px0 + 12, y, "KEY", TEXT_MAIN, scale=2)
    y += 26

    # Key entries
    draw_circle(buf, width, height, px0 + 20, y + 4, 6, fill=ASTEROID_KNOWN_COLOR)
    draw_text(buf, width, height, px0 + 34, y, "Asteroid (discovered)", TEXT_MAIN)
    y += 18

    draw_circle(buf, width, height, px0 + 20, y + 4, 6, fill=ASTEROID_UNKNOWN_COLOR)
    draw_text(buf, width, height, px0 + 34, y, "Asteroid (undiscovered)", TEXT_MAIN)
    y += 18

    diamond = [(px0 + 20, y - 2), (px0 + 26, y + 4), (px0 + 20, y + 10), (px0 + 14, y + 4)]
    draw_polygon(buf, width, height, diamond, fill=POI_HARVEST_COLOR)
    draw_text(buf, width, height, px0 + 34, y, "Harvestable POI", TEXT_MAIN)
    y += 18

    fill_rect(buf, width, height, px0 + 16, y, px0 + 24, y + 8, POI_OTHER_COLOR)
    draw_text(buf, width, height, px0 + 34, y, "Satellite / Debris POI", TEXT_MAIN)
    y += 18

    fill_rect(buf, width, height, px0 + 14, y, px0 + 26, y + 8, HEX_REVEALED_FILL)
    draw_rect(buf, width, height, px0 + 14, y, px0 + 26, y + 8, HEX_REVEALED_EDGE)
    draw_text(buf, width, height, px0 + 34, y, "Revealed hex", TEXT_MAIN)
    y += 18

    fill_rect(buf, width, height, px0 + 14, y, px0 + 26, y + 8, HEX_UNREVEALED_FILL)
    draw_rect(buf, width, height, px0 + 14, y, px0 + 26, y + 8, HEX_UNREVEALED_EDGE)
    draw_text(buf, width, height, px0 + 34, y, "Unrevealed / empty hex", TEXT_MUTED)
    y += 18

    draw_line(buf, width, height, px0 + 12, y + 4, px0 + 28, y + 4, ROCKET_COLORS[0], thickness=2)
    draw_text(buf, width, height, px0 + 34, y, "Return range by fuel only", TEXT_MAIN)
    y += 18

    draw_line(buf, width, height, px0 + 12, y + 4, px0 + 28, y + 4, ROCKET_COLORS[0], thickness=2, dash=4)
    draw_text(buf, width, height, px0 + 34, y, "Active route (to dest)", TEXT_MAIN)
    y += 22

    if not has_explicit_revealed:
        draw_text(buf, width, height, px0 + 12, y, f"Note: {revealed_count}/{total_hexes or len(all_hexes)} hexes", TEXT_MUTED)
        y += 12
        draw_text(buf, width, height, px0 + 12, y, "revealed in game; empty", TEXT_MUTED)
        y += 12
        draw_text(buf, width, height, px0 + 12, y, "revealed coords omitted", TEXT_MUTED)
        y += 12
        draw_text(buf, width, height, px0 + 12, y, "by starmap read.", TEXT_MUTED)
        y += 18

    draw_line(buf, width, height, px0 + 10, y, px1 - 10, y, BORDER_COLOR)
    y += 12
    draw_text(buf, width, height, px0 + 12, y, "ROCKETS", TEXT_MAIN, scale=2)
    y += 26

    if not rockets:
        draw_text(buf, width, height, px0 + 12, y, "(no rockets)", TEXT_MUTED)
    for idx, rk in enumerate(rockets):
        if y > py1 - 56:
            break
        color = ROCKET_COLORS[idx % len(ROCKET_COLORS)]
        name = _short_label(str(rk.get("name") or f"Rocket {idx + 1}"), 24)
        status = str(rk.get("status") or "?")
        at = rk.get("at") or {}
        at_str = f"({at.get('q', '?')},{at.get('r', '?')})"
        if at.get("place"):
            at_str = f"{_short_label(at['place'], 12)} {at_str}"
        one_way = int(rk.get("range_hexes_now") or 0)
        ret = one_way // 2

        tri = [(px0 + 18, y + 1), (px0 + 23, y + 9), (px0 + 13, y + 9)]
        draw_polygon(buf, width, height, tri, fill=color)
        draw_text(buf, width, height, px0 + 28, y + 1, f"R{idx + 1}: {name}", color)
        y += 14
        draw_text(buf, width, height, px0 + 16, y, f"{status} @ {at_str}", TEXT_MAIN)
        y += 12
        draw_text(buf, width, height, px0 + 16, y, f"Return: {ret} hex (1-way {one_way})", TEXT_MAIN)
        y += 12
        dst = rk.get("destination")
        if isinstance(dst, dict) and "q" in dst and "r" in dst:
            dst_str = f"({dst['q']},{dst['r']})"
            if dst.get("place"):
                dst_str = f"{_short_label(dst['place'], 12)} {dst_str}"
            eta = rk.get("eta_cycles")
            eta_s = f" ETA {eta}c" if eta is not None else ""
            draw_text(buf, width, height, px0 + 16, y, f"To: {dst_str}{eta_s}", TEXT_MUTED)
            y += 12
        y += 10

    return width, height, buf


def render_starmap_to_file(starmap_data, rockets_data, out_path, width=1200, height=920):
    w, h, buf = render_starmap(starmap_data, rockets_data, width=width, height=height)
    write_png(out_path, w, h, buf)
    return {"path": str(out_path), "width": w, "height": h, "pixels": w * h}


def main(argv):
    if len(argv) != 3:
        print("Usage: python oni_starmap.py <starmap.json> <rockets.json> <out.png>", file=sys.stderr)
        return 2
    starmap_data = json.loads(Path(argv[0]).read_text(encoding="utf-8"))
    rockets_data = json.loads(Path(argv[1]).read_text(encoding="utf-8"))
    info = render_starmap_to_file(starmap_data, rockets_data, argv[2])
    print(json.dumps(info))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
