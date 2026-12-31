#!/usr/bin/env python3
"""Pure-stdlib PNG line-chart renderer for BrutalOni.Bridge history reads.

Small, separate drawing primitives (canvas, pixel, rect, line, text, PNG) are kept
modular so they can be shared across tools. Enforces <= 1568 px longest side and
<= 1.15 megapixels.

CLI:
  python tools/bridge/oni_chart.py history.json out.png [--metrics m1,m2] [--world 0] [--source auto|daily|trackers]
"""
import argparse
import json
import math
import struct
import zlib
from pathlib import Path

MAX_SIDE = 1568
MAX_PIXELS = 1_150_000

BG_COLOR = (250, 250, 250)
PANEL_BG = (255, 255, 255)
BORDER_COLOR = (210, 214, 220)
GRID_COLOR = (232, 235, 240)
ZERO_LINE_COLOR = (175, 180, 190)
AXIS_COLOR = (55, 62, 72)
TEXT_COLOR = (28, 32, 38)
MUTED_TEXT = (105, 112, 122)

# Colorblind-friendly series palette (RGB).
PALETTE = [
    (31, 119, 180),   # blue
    (217, 95, 2),     # orange
    (44, 160, 44),    # green
    (214, 39, 40),    # red
    (117, 112, 179),  # purple
    (23, 158, 175),   # teal
]

# Crisp 5x7 bitmap font (rows top-to-bottom, 5 bits MSB-left).
FONT_5X7 = {
    " ": (0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00),
    "!": (0x04, 0x04, 0x04, 0x04, 0x04, 0x00, 0x04),
    "%": (0x19, 0x19, 0x02, 0x04, 0x08, 0x13, 0x13),
    "&": (0x0C, 0x12, 0x14, 0x08, 0x15, 0x12, 0x0D),
    "'": (0x04, 0x04, 0x08, 0x00, 0x00, 0x00, 0x00),
    "(": (0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02),
    ")": (0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08),
    "*": (0x00, 0x04, 0x15, 0x0E, 0x15, 0x04, 0x00),
    "+": (0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00),
    ",": (0x00, 0x00, 0x00, 0x00, 0x04, 0x04, 0x08),
    "-": (0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00),
    ".": (0x00, 0x00, 0x00, 0x00, 0x00, 0x06, 0x06),
    "/": (0x01, 0x01, 0x02, 0x04, 0x08, 0x10, 0x10),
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
    ":": (0x00, 0x06, 0x06, 0x00, 0x06, 0x06, 0x00),
    ";": (0x00, 0x06, 0x06, 0x00, 0x06, 0x06, 0x08),
    "=": (0x00, 0x00, 0x1F, 0x00, 0x1F, 0x00, 0x00),
    "?": (0x0E, 0x11, 0x01, 0x02, 0x04, 0x00, 0x04),
    "[": (0x0E, 0x08, 0x08, 0x08, 0x08, 0x08, 0x0E),
    "]": (0x0E, 0x02, 0x02, 0x02, 0x02, 0x02, 0x0E),
    "_": (0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F),
    "|": (0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04),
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
    "a": (0x00, 0x00, 0x0E, 0x01, 0x0F, 0x11, 0x0F),
    "b": (0x10, 0x10, 0x1E, 0x11, 0x11, 0x11, 0x1E),
    "c": (0x00, 0x00, 0x0E, 0x10, 0x10, 0x11, 0x0E),
    "d": (0x01, 0x01, 0x0F, 0x11, 0x11, 0x11, 0x0F),
    "e": (0x00, 0x00, 0x0E, 0x11, 0x1F, 0x10, 0x0E),
    "f": (0x06, 0x08, 0x1E, 0x08, 0x08, 0x08, 0x08),
    "g": (0x00, 0x00, 0x0F, 0x11, 0x0F, 0x01, 0x0E),
    "h": (0x10, 0x10, 0x1E, 0x11, 0x11, 0x11, 0x11),
    "i": (0x04, 0x00, 0x0C, 0x04, 0x04, 0x04, 0x0E),
    "j": (0x02, 0x00, 0x06, 0x02, 0x02, 0x12, 0x0C),
    "k": (0x10, 0x10, 0x12, 0x14, 0x18, 0x14, 0x12),
    "l": (0x0C, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E),
    "m": (0x00, 0x00, 0x1A, 0x15, 0x15, 0x15, 0x15),
    "n": (0x00, 0x00, 0x1E, 0x11, 0x11, 0x11, 0x11),
    "o": (0x00, 0x00, 0x0E, 0x11, 0x11, 0x11, 0x0E),
    "p": (0x00, 0x00, 0x1E, 0x11, 0x1E, 0x10, 0x10),
    "q": (0x00, 0x00, 0x0F, 0x11, 0x0F, 0x01, 0x01),
    "r": (0x00, 0x00, 0x16, 0x19, 0x10, 0x10, 0x10),
    "s": (0x00, 0x00, 0x0F, 0x10, 0x0E, 0x01, 0x1E),
    "t": (0x08, 0x08, 0x1E, 0x08, 0x08, 0x09, 0x06),
    "u": (0x00, 0x00, 0x11, 0x11, 0x11, 0x13, 0x0D),
    "v": (0x00, 0x00, 0x11, 0x11, 0x11, 0x0A, 0x04),
    "w": (0x00, 0x00, 0x11, 0x11, 0x15, 0x15, 0x0A),
    "x": (0x00, 0x00, 0x11, 0x0A, 0x04, 0x0A, 0x11),
    "y": (0x00, 0x00, 0x11, 0x11, 0x0F, 0x01, 0x0E),
    "z": (0x00, 0x00, 0x1F, 0x02, 0x04, 0x08, 0x1F),
}


# =============================================================================
# Modular drawing & PNG primitives (shared-friendly, pure stdlib)
# =============================================================================

def make_canvas(width, height, bg=BG_COLOR):
    """Create an RGB bytearray canvas filled with bg=(r,g,b)."""
    return bytearray(bytes(bg) * (width * height))


def set_pixel(buf, width, height, x, y, color):
    if 0 <= x < width and 0 <= y < height:
        idx = (y * width + x) * 3
        buf[idx] = color[0]
        buf[idx + 1] = color[1]
        buf[idx + 2] = color[2]


def fill_rect(buf, width, height, x0, y0, x1, y1, color):
    x0 = max(0, int(x0))
    y0 = max(0, int(y0))
    x1 = min(width, int(x1))
    y1 = min(height, int(y1))
    if x0 >= x1 or y0 >= y1:
        return
    row_bytes = bytes(color) * (x1 - x0)
    stride = width * 3
    for y in range(y0, y1):
        start = y * stride + x0 * 3
        buf[start:start + len(row_bytes)] = row_bytes


def draw_rect(buf, width, height, x0, y0, x1, y1, color):
    draw_hline(buf, width, height, x0, x1 - 1, y0, color)
    draw_hline(buf, width, height, x0, x1 - 1, y1 - 1, color)
    draw_vline(buf, width, height, x0, y0, y1 - 1, color)
    draw_vline(buf, width, height, x1 - 1, y0, y1 - 1, color)


def draw_hline(buf, width, height, x0, x1, y, color, dash=0):
    y = int(y)
    if y < 0 or y >= height:
        return
    xa, xb = int(min(x0, x1)), int(max(x0, x1))
    xa, xb = max(0, xa), min(width - 1, xb)
    if dash <= 0:
        fill_rect(buf, width, height, xa, y, xb + 1, y + 1, color)
        return
    for x in range(xa, xb + 1):
        if ((x - xa) // dash) % 2 == 0:
            set_pixel(buf, width, height, x, y, color)


def draw_vline(buf, width, height, x, y0, y1, color, dash=0):
    x = int(x)
    if x < 0 or x >= width:
        return
    ya, yb = int(min(y0, y1)), int(max(y0, y1))
    ya, yb = max(0, ya), min(height - 1, yb)
    if dash <= 0:
        for y in range(ya, yb + 1):
            set_pixel(buf, width, height, x, y, color)
        return
    for y in range(ya, yb + 1):
        if ((y - ya) // dash) % 2 == 0:
            set_pixel(buf, width, height, x, y, color)


def draw_line(buf, width, height, x0, y0, x1, y1, color, thickness=1):
    """Bresenham integer line with optional square brush thickness."""
    x0, y0, x1, y1 = int(round(x0)), int(round(y0)), int(round(x1)), int(round(y1))
    dx = abs(x1 - x0)
    dy = -abs(y1 - y0)
    sx = 1 if x0 < x1 else -1
    sy = 1 if y0 < y1 else -1
    err = dx + dy
    r0 = -(thickness // 2)
    r1 = r0 + thickness
    while True:
        if thickness <= 1:
            set_pixel(buf, width, height, x0, y0, color)
        else:
            fill_rect(buf, width, height, x0 + r0, y0 + r0, x0 + r1, y0 + r1, color)
        if x0 == x1 and y0 == y1:
            break
        e2 = 2 * err
        if e2 >= dy:
            err += dy
            x0 += sx
        if e2 <= dx:
            err += dx
            y0 += sy


def measure_text(text, scale=1):
    if not text:
        return 0, 7 * scale
    return (len(text) * 6 - 1) * scale, 7 * scale


def draw_text(buf, width, height, x, y, text, color, scale=1, align="left"):
    if not text:
        return
    tw, _ = measure_text(text, scale)
    if align == "right":
        x = int(x) - tw
    elif align == "center":
        x = int(x) - tw // 2
    else:
        x = int(x)
    y = int(y)
    for ch in text:
        glyph = FONT_5X7.get(ch) or FONT_5X7.get(ch.upper()) or FONT_5X7["?"]
        for row_idx, bits in enumerate(glyph):
            for col_idx in range(5):
                if bits & (1 << (4 - col_idx)):
                    if scale == 1:
                        set_pixel(buf, width, height, x + col_idx, y + row_idx, color)
                    else:
                        fill_rect(
                            buf, width, height,
                            x + col_idx * scale, y + row_idx * scale,
                            x + (col_idx + 1) * scale, y + (row_idx + 1) * scale,
                            color,
                        )
        x += 6 * scale


def _png_chunk(chunk_type, data):
    return (
        struct.pack("!I", len(data))
        + chunk_type
        + data
        + struct.pack("!I", zlib.crc32(chunk_type + data) & 0xFFFFFFFF)
    )


def encode_png(buf, width, height):
    """Encode an RGB bytearray into PNG bytes (pure stdlib)."""
    stride = width * 3
    raw = bytearray()
    for y in range(height):
        raw.append(0)  # filter type 0 (None)
        raw.extend(buf[y * stride:(y + 1) * stride])
    ihdr = struct.pack("!IIBBBBB", width, height, 8, 2, 0, 0, 0)
    idat = zlib.compress(bytes(raw), level=6)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", idat)
        + _png_chunk(b"IEND", b"")
    )


def write_png(path, buf, width, height):
    out = Path(path)
    out.parent.mkdir(parents=True, exist_ok=True)
    data = encode_png(buf, width, height)
    out.write_bytes(data)
    return data


# =============================================================================
# Axis scaling, formatting & layout
# =============================================================================

def nice_ticks(lo, hi, target_count=5):
    """Return human-friendly tick values spanning [lo, hi]."""
    if hi <= lo:
        pad = abs(lo) * 0.1 if lo != 0 else 1.0
        lo, hi = lo - pad, hi + pad
    span = hi - lo
    raw_step = span / max(1, target_count - 1)
    mag = 10.0 ** math.floor(math.log10(raw_step))
    norm = raw_step / mag
    if norm <= 1.2:
        step = 1.0 * mag
    elif norm <= 2.2:
        step = 2.0 * mag
    elif norm <= 3.0:
        step = 2.5 * mag
    elif norm <= 6.0:
        step = 5.0 * mag
    else:
        step = 10.0 * mag
    start = math.floor(lo / step) * step
    end = math.ceil(hi / step) * step
    ticks = []
    cur = start
    guard = 0
    while cur <= end + step * 1e-6 and guard < 20:
        val = 0.0 if abs(cur) < step * 1e-9 else cur
        ticks.append(val)
        cur += step
        guard += 1
    return ticks, ticks[0], ticks[-1]


def format_value(val, unit=""):
    """Compact human-readable number for axis ticks and legends."""
    if not math.isfinite(val):
        return "?"
    av = abs(val)
    if av >= 1_000_000:
        s = f"{val / 1_000_000:.2f}".rstrip("0").rstrip(".") + "M"
    elif av >= 10_000:
        s = f"{val / 1_000:.1f}".rstrip("0").rstrip(".") + "k"
    elif av >= 1_000:
        s = f"{val / 1_000:.2f}".rstrip("0").rstrip(".") + "k"
    elif av >= 100 or av == 0:
        s = f"{val:.0f}"
    elif av >= 10:
        s = f"{val:.1f}".rstrip("0").rstrip(".")
    else:
        s = f"{val:.2f}".rstrip("0").rstrip(".")
    if unit == "%":
        return s + "%"
    return s


def compute_y_bounds(values, unit=""):
    """Choose Y bounds that make slow falls immediately visible without hiding zero when natural."""
    if not values:
        return 0.0, 1.0, False
    vmin, vmax = min(values), max(values)
    if vmin == vmax:
        if vmin == 0:
            return 0.0, 1.0, False
        pad = abs(vmin) * 0.1
        return max(0.0, vmin - pad) if vmin > 0 else vmin - pad, vmax + pad, vmin > 0

    span = vmax - vmin
    # Zoom tightly when all values are positive and variation is small (<35% of peak),
    # so a slow decline (e.g. 100k -> 92k) spans the full plot height instead of looking flat.
    if vmin > 0 and (span / vmax) < 0.35:
        pad = span * 0.15
        return max(0.0, vmin - pad), vmax + pad, True

    # Percentage metrics that are near 0..100: include 0 naturally.
    if vmin >= 0:
        lo = 0.0
        hi = vmax + span * 0.1
        if unit == "%" and hi <= 105.0 and vmax >= 50.0:
            hi = 100.0
        return lo, hi, False

    pad = span * 0.1
    return vmin - pad, vmax + pad, False


def choose_canvas_size(num_panels):
    """Return (width, height, cols, rows) respecting MAX_SIDE and MAX_PIXELS."""
    if num_panels <= 1:
        w, h, cols, rows = 960, 520, 1, 1
    elif num_panels == 2:
        w, h, cols, rows = 1280, 520, 2, 1
    elif num_panels <= 4:
        w, h, cols, rows = 1280, 840, 2, 2
    else:
        cols = 3
        rows = math.ceil(num_panels / cols)
        w = 1440
        h = min(780, max(500, rows * 380 + 40))
    if max(w, h) > MAX_SIDE:
        scale = MAX_SIDE / max(w, h)
        w, h = int(w * scale), int(h * scale)
    if w * h > MAX_PIXELS:
        scale = math.sqrt(MAX_PIXELS / (w * h))
        w, h = int(w * scale), int(h * scale)
    return w, h, cols, rows


# =============================================================================
# Panel & chart rendering
# =============================================================================

def draw_panel(buf, width, height, rect, panel):
    """Draw one labelled chart panel inside rect=(x0, y0, x1, y1)."""
    px0, py0, px1, py1 = rect
    fill_rect(buf, width, height, px0, py0, px1, py1, PANEL_BG)
    draw_rect(buf, width, height, px0, py0, px1, py1, BORDER_COLOR)

    series_list = [s for s in panel.get("series", []) if s.get("points")]
    unit = panel.get("unit", "")
    title = panel.get("title", "Series")

    # Compute bounds across all series in this panel.
    all_x = [p[0] for s in series_list for p in s["points"]]
    all_y = [p[1] for s in series_list for p in s["points"]]

    if not all_x or not all_y:
        draw_text(buf, width, height, px0 + 12, py0 + 10, f"{title} ({unit})" if unit else title, TEXT_COLOR, scale=2)
        draw_text(buf, width, height, (px0 + px1) // 2, (py0 + py1) // 2, "No data", MUTED_TEXT, scale=2, align="center")
        return

    y_lo_raw, y_hi_raw, zoomed = compute_y_bounds(all_y, unit=unit)
    y_ticks, y_lo, y_hi = nice_ticks(y_lo_raw, y_hi_raw, target_count=5)
    x_min, x_max = min(all_x), max(all_x)
    x_ticks, x_lo, x_hi = nice_ticks(x_min, x_max, target_count=6)
    if x_hi <= x_lo:
        x_lo, x_hi = x_min - 0.5, x_max + 0.5

    # Panel title (with unit & zoomed indicator so scale is never misread).
    header_title = f"{title} [{unit}]" if unit else title
    if zoomed:
        header_title += " (zoomed Y)"
    draw_text(buf, width, height, px0 + 12, py0 + 10, header_title, TEXT_COLOR, scale=2)

    # Legend rows below title.
    legend_y = py0 + 30
    lx = px0 + 12
    for idx, s in enumerate(series_list):
        color = s.get("color") or PALETTE[idx % len(PALETTE)]
        pts = s["points"]
        first_v, last_v = pts[0][1], pts[-1][1]
        delta = last_v - first_v
        sign = "+" if delta > 0 else ""
        label = f"{s['label']} {format_value(last_v, unit)} ({sign}{format_value(delta, unit)})"
        item_w = 14 + measure_text(label, scale=1)[0] + 12
        if lx + item_w > px1 - 10 and lx > px0 + 12:
            lx = px0 + 12
            legend_y += 13
        fill_rect(buf, width, height, lx, legend_y + 2, lx + 10, legend_y + 6, color)
        draw_text(buf, width, height, lx + 14, legend_y, label, TEXT_COLOR, scale=1)
        lx += item_w

    # Plot area margins.
    max_ylabel_w = max(measure_text(format_value(t, unit), scale=1)[0] for t in y_ticks)
    plot_x0 = px0 + max(52, max_ylabel_w + 18)
    plot_y0 = legend_y + 18
    plot_x1 = px1 - 16
    plot_y1 = py1 - 34

    if plot_x1 - plot_x0 < 40 or plot_y1 - plot_y0 < 40:
        return

    def map_x(xv):
        return plot_x0 + (xv - x_lo) / (x_hi - x_lo) * (plot_x1 - plot_x0)

    def map_y(yv):
        return plot_y1 - (yv - y_lo) / (y_hi - y_lo) * (plot_y1 - plot_y0)

    # Horizontal gridlines + Y ticks.
    for t in y_ticks:
        if t < y_lo - 1e-9 or t > y_hi + 1e-9:
            continue
        yy = int(round(map_y(t)))
        if plot_y0 <= yy <= plot_y1:
            is_zero = abs(t) < 1e-9 and y_lo < 0 < y_hi
            draw_hline(buf, width, height, plot_x0, plot_x1, yy, ZERO_LINE_COLOR if is_zero else GRID_COLOR, dash=0 if is_zero else 3)
            draw_hline(buf, width, height, plot_x0 - 4, plot_x0, yy, AXIS_COLOR)
            draw_text(buf, width, height, plot_x0 - 7, yy - 3, format_value(t, unit), MUTED_TEXT, scale=1, align="right")

    # Vertical gridlines + X ticks (cycles).
    last_label_right = -1000
    for t in x_ticks:
        if t < x_lo - 1e-9 or t > x_hi + 1e-9:
            continue
        xx = int(round(map_x(t)))
        if plot_x0 <= xx <= plot_x1:
            draw_vline(buf, width, height, xx, plot_y0, plot_y1, GRID_COLOR, dash=3)
            draw_vline(buf, width, height, xx, plot_y1, plot_y1 + 4, AXIS_COLOR)
            lbl = format_value(t)
            lw = measure_text(lbl, scale=1)[0]
            if xx - lw // 2 > last_label_right + 6:
                draw_text(buf, width, height, xx, plot_y1 + 7, lbl, MUTED_TEXT, scale=1, align="center")
                last_label_right = xx + lw // 2

    # Axes & X-axis label.
    draw_vline(buf, width, height, plot_x0, plot_y0, plot_y1, AXIS_COLOR)
    draw_hline(buf, width, height, plot_x0, plot_x1, plot_y1, AXIS_COLOR)
    draw_text(buf, width, height, (plot_x0 + plot_x1) // 2, py1 - 14, "Cycle", AXIS_COLOR, scale=1, align="center")

    # Draw series lines & markers.
    for idx, s in enumerate(series_list):
        color = s.get("color") or PALETTE[idx % len(PALETTE)]
        pts = sorted(s["points"], key=lambda p: p[0])
        coords = [(map_x(p[0]), map_y(p[1])) for p in pts]
        for i in range(len(coords) - 1):
            draw_line(buf, width, height, coords[i][0], coords[i][1], coords[i + 1][0], coords[i + 1][1], color, thickness=2)
        if len(coords) <= 30:
            for cx, cy in coords:
                fill_rect(buf, width, height, int(round(cx)) - 2, int(round(cy)) - 2, int(round(cx)) + 3, int(round(cy)) + 3, color)


def render_chart(panels, title=""):
    """Render 1..N panels into a single PNG image. Returns (png_bytes, width, height)."""
    if not panels:
        panels = [{"title": "No series selected", "unit": "", "series": []}]
    width, height, cols, rows = choose_canvas_size(len(panels))
    buf = make_canvas(width, height, BG_COLOR)

    top_margin = 34 if title else 12
    if title:
        draw_text(buf, width, height, 14, 10, title, TEXT_COLOR, scale=2)

    gap = 12
    usable_w = width - gap * (cols + 1)
    usable_h = height - top_margin - gap * (rows + 1)
    cell_w = usable_w // cols
    cell_h = usable_h // rows

    for idx, panel in enumerate(panels):
        r = idx // cols
        c = idx % cols
        x0 = gap + c * (cell_w + gap)
        y0 = top_margin + gap + r * (cell_h + gap)
        draw_panel(buf, width, height, (x0, y0, x0 + cell_w, y0 + cell_h), panel)

    return encode_png(buf, width, height), width, height


# =============================================================================
# Adapter: history read JSON -> unit-grouped small-multiple panels
# =============================================================================

DAILY_METRIC_META = {
    "food_made_kcal": ("Food (daily)", "kcal", "made"),
    "food_used_kcal": ("Food (daily)", "kcal", "used"),
    "food_net_kcal": ("Food (daily)", "kcal", "net"),
    "o2_made_kg": ("Oxygen (daily)", "kg", "made"),
    "o2_used_kg": ("Oxygen (daily)", "kg", "used"),
    "o2_net_kg": ("Oxygen (daily)", "kg", "net"),
    "power_made_kj": ("Power (daily)", "kJ", "made"),
    "power_used_kj": ("Power (daily)", "kJ", "used"),
    "power_wasted_kj": ("Power (daily)", "kJ", "wasted"),
    "stress_up_pct": ("Stress & Idle (daily)", "%", "stress+"),
    "stress_down_pct": ("Stress & Idle (daily)", "%", "stress-"),
    "idle_pct": ("Stress & Idle (daily)", "%", "idle"),
    "work_pct": ("Time Spent (daily)", "%", "work"),
    "travel_pct": ("Time Spent (daily)", "%", "travel"),
    "personal_pct": ("Time Spent (daily)", "%", "personal"),
    "tame_critters": ("Critters (daily)", "count", "tame"),
    "wild_critters": ("Critters (daily)", "count", "wild"),
    "dupes": ("Duplicants (daily)", "count", "dupes"),
    "rockets": ("Rockets (daily)", "count", "in flight"),
}

DEFAULT_DAILY_GROUPS = [
    ("Food (daily)", "kcal", ["food_made_kcal", "food_used_kcal"]),
    ("Oxygen (daily)", "kg", ["o2_made_kg", "o2_used_kg"]),
    ("Power (daily)", "kJ", ["power_made_kj", "power_used_kj", "power_wasted_kj"]),
    ("Stress & Idle (daily)", "%", ["stress_up_pct", "idle_pct"]),
    ("Critters (daily)", "count", ["tame_critters", "wild_critters"]),
]


def _pick_world(history_data, world_filter):
    worlds = history_data.get("worlds") or []
    if not worlds:
        return None
    if world_filter is None:
        return worlds[0]
    wf = str(world_filter).strip().lower()
    for w in worlds:
        if str(w.get("world")) == wf or str(w.get("name", "")).lower() == wf:
            return w
    return worlds[0]


def _extract_daily_series(daily, col_name):
    cols = daily.get("cols") or []
    rows = daily.get("rows") or []
    if "cycle" not in cols or col_name not in cols:
        return []
    ci = cols.index("cycle")
    vi = cols.index(col_name)
    return [(float(r[ci]), float(r[vi])) for r in rows if len(r) > max(ci, vi) and r[ci] is not None and r[vi] is not None]


def panels_from_history(history_data, metrics=None, world=None, source="auto"):
    """Build unit-grouped chart panels from a BrutalOni.Bridge 'history' JSON payload."""
    panels = []
    daily = history_data.get("daily") or {}
    has_daily = bool(daily.get("rows"))
    w_entry = _pick_world(history_data, world)
    w_trackers = (w_entry.get("trackers") or []) + (w_entry.get("materials") or []) if w_entry else []
    tracker_by_metric = {t["metric"]: t for t in w_trackers if "metric" in t and t.get("points")}

    if metrics:
        # Group requested metrics by (panel_title, unit) so different units never share an axis.
        grouped = {}
        order = []
        for m in metrics:
            m = m.strip()
            if not m:
                continue
            if source != "trackers" and m in DAILY_METRIC_META and has_daily:
                pts = _extract_daily_series(daily, m)
                if pts:
                    ptitle, unit, label = DAILY_METRIC_META[m]
                    key = (ptitle, unit)
                    if key not in grouped:
                        grouped[key] = []
                        order.append(key)
                    grouped[key].append({"label": label, "points": pts})
                    continue
            if source != "daily" and m in tracker_by_metric:
                t = tracker_by_metric[m]
                unit = t.get("unit", "")
                label = t.get("name") or m
                wname = w_entry.get("name", f"W{w_entry.get('world', 0)}")
                key = (f"{label} ({wname})", unit)
                if key not in grouped:
                    grouped[key] = []
                    order.append(key)
                grouped[key].append({"label": label, "points": [(float(p[0]), float(p[1])) for p in t["points"]]})
        for ptitle, unit in order:
            panels.append({"title": ptitle, "unit": unit, "series": grouped[(ptitle, unit)]})
        return panels

    # Auto mode: side-by-side small multiples with one unit per panel.
    if source in ("auto", "daily") and has_daily:
        for ptitle, unit, cols in DEFAULT_DAILY_GROUPS:
            series = []
            for c in cols:
                pts = _extract_daily_series(daily, c)
                if pts and any(p[1] != 0 for p in pts):
                    series.append({"label": DAILY_METRIC_META[c][2], "points": pts})
            if series:
                panels.append({"title": ptitle, "unit": unit, "series": series})

    # Add per-world stock / breathability tracker panels if space allows or if daily is empty.
    if source in ("auto", "trackers") and w_entry and w_trackers:
        wname = w_entry.get("name", f"W{w_entry.get('world', 0)}")
        want_trackers = [
            ("food_kcal", f"Food Stock ({wname})"),
            ("breathability_pct", f"Breathability ({wname})"),
            ("battery_kj", f"Battery ({wname})"),
            ("power_used_w", f"Power Used ({wname})"),
            ("stress_max_pct", f"Max Stress ({wname})"),
        ]
        limit = 6
        for key, ptitle in want_trackers:
            if len(panels) >= limit:
                break
            if key in tracker_by_metric:
                t = tracker_by_metric[key]
                pts = [(float(p[0]), float(p[1])) for p in t["points"]]
                if len(pts) > 1:
                    panels.append({"title": ptitle, "unit": t.get("unit", ""), "series": [{"label": key, "points": pts}]})

    return panels[:6]


def chart_from_history(history_data, metrics=None, world=None, source="auto", title=None):
    """High-level entry point: history JSON dict -> (png_bytes, width, height)."""
    panels = panels_from_history(history_data, metrics=metrics, world=world, source=source)
    if title is None:
        cyc = history_data.get("cycle")
        title = f"Colony History (Cycle {cyc})" if cyc is not None else "Colony History"
    return render_chart(panels, title=title)


def main(argv=None):
    parser = argparse.ArgumentParser(description="Render ONI history JSON to a PNG chart.")
    parser.add_argument("input_json", help="Path to JSON output from the 'history' read.")
    parser.add_argument("output_png", help="Destination PNG file path.")
    parser.add_argument("--metrics", help="Comma-separated metric names to plot.")
    parser.add_argument("--world", help="World id or name for per-world trackers.")
    parser.add_argument("--source", choices=("auto", "daily", "trackers"), default="auto")
    parser.add_argument("--title", help="Optional chart title.")
    args = parser.parse_args(argv)

    data = json.loads(Path(args.input_json).read_text(encoding="utf-8"))
    metrics = [m.strip() for m in args.metrics.split(",") if m.strip()] if args.metrics else None
    png_bytes, w, h = chart_from_history(data, metrics=metrics, world=args.world, source=args.source, title=args.title)
    out = Path(args.output_png)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(png_bytes)
    print(f"Wrote {out} ({w}x{h}, {len(png_bytes)} bytes)")


if __name__ == "__main__":
    main()
