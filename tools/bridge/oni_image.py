"""Pure-stdlib PNG renderer for ONI planetoid layers and plain numeric grids.

Zero external dependencies (uses only Python stdlib: base64, math, struct, zlib).

Two entry points:
- Low-level grid drawing (usable independently of the bridge, e.g. for change-over-time maps):
    render_scalar_grid(rows, *, x=0, y=0, unit="", title="", ...)
    render_materials_grid(rows, palette, *, x=0, y=0, ...)
    render_oxygen_grid(mass_rows, cat_rows, *, x=0, y=0, ...)
    render_germs_grid(count_rows, cat_rows, palette, *, x=0, y=0, ...)
- Bridge payload helpers:
    decode_layer(payload)
    render_layer(payload, *, min_val=None, max_val=None)
    mcp_content(payload, *, min_val=None, max_val=None)

All grids are row-major top-to-bottom (rows[0] is y + h - 1, rows[-1] is y), left-to-right
(row[0] is x, row[-1] is x + w - 1), matching ONI world-relative coordinates (y increases upward).
None represents an unexplored tile (drawn neutral hatched grey).
"""
import base64
import math
import struct
import zlib

# Image budget tuned for vision models without downscaling.
DEFAULT_MAX_SIDE = 1568
DEFAULT_MAX_PIXELS = 1_150_000

# Mask bits (matching LayerReads.cs)
MASK_EXPLORED = 0x01
MASK_NATURAL_SOLID = 0x02
MASK_BUILT_TILE = 0x04
MASK_DOOR = 0x08
MASK_LADDER = 0x10
MASK_BUILDING = 0x20
MASK_LIQUID = 0x40
MASK_VACUUM = 0x80

# UI chrome colors (RGB)
BG_COLOR = (20, 23, 30)
TEXT_COLOR = (232, 236, 242)
MUTED_TEXT = (158, 166, 180)
AXIS_COLOR = (110, 120, 136)
UNEXPLORED_A = (40, 40, 46)
UNEXPLORED_B = (36, 36, 42)
VACUUM_A = (22, 24, 30)
VACUUM_B = (28, 30, 38)
SOLID_BG = (52, 55, 62)
LIQUID_BG = (34, 48, 68)
LOW_OUTLIER = (196, 248, 255)
LOW_OUTLIER_DOT = (0, 140, 185)
HIGH_OUTLIER = (255, 42, 212)
HIGH_OUTLIER_DOT = (255, 255, 255)

# Empirically validated smooth thermal/scalar stops (position in [0, 1], RGB)
THERMAL_STOPS = [
    (0.00, (18, 28, 108)),    # #121C6C
    (0.14, (28, 92, 215)),    # #1C5CD7
    (0.28, (18, 185, 220)),   # #12B9DC
    (0.42, (48, 198, 92)),    # #30C65C
    (0.56, (235, 225, 45)),   # #EBE12D
    (0.70, (248, 140, 22)),   # #F88C16
    (0.84, (220, 36, 28)),    # #DC241C
    (0.94, (175, 16, 105)),   # #AF1069
    (1.00, (255, 238, 248)),  # #FFEEF8
]

# Smooth diverging stops centered at 0.5 (negative crimson/amber <-> neutral <-> positive emerald/teal)
DIVERGING_STOPS = [
    (0.00, (162, 18, 38)),
    (0.18, (224, 68, 44)),
    (0.36, (248, 164, 86)),
    (0.50, (226, 230, 234)),
    (0.64, (124, 214, 178)),
    (0.82, (28, 168, 118)),
    (1.00, (10, 82, 92)),
]

# Smooth light stops (dim indigo -> warm amber -> bright yellow-white)
LIGHT_STOPS = [
    (0.00, (36, 42, 74)),
    (0.25, (98, 76, 116)),
    (0.50, (196, 122, 62)),
    (0.78, (248, 202, 64)),
    (1.00, (255, 250, 214)),
]

# Smooth radiation stops (dark teal -> emerald -> bright yellow-green -> amber)
RAD_STOPS = [
    (0.00, (26, 62, 68)),
    (0.28, (30, 134, 88)),
    (0.58, (126, 212, 58)),
    (0.84, (244, 238, 62)),
    (1.00, (255, 152, 44)),
]

# Gas categories for oxygen & gas pressure layer (matching LayerReads.cs)
GAS_INFO = {
    4: ("O2", (36, 176, 255)),
    5: ("pO2", (156, 214, 52)),
    6: ("CO2", (166, 68, 128)),
    7: ("H2", (236, 98, 212)),
    8: ("Cl2", (202, 214, 42)),
    9: ("NatGas", (238, 138, 42)),
    10: ("Steam", (196, 206, 228)),
    11: ("OtherGas", (196, 158, 118)),
}

# Disease colors by ID
DISEASE_COLORS = {
    "FoodPoisoning": (78, 222, 92),
    "SlimeLung": (238, 198, 42),
    "ZombieSpores": (196, 72, 248),
    "PollenGerms": (244, 138, 204),
    "RadiationPoisoning": (132, 246, 72),
}
DISEASE_FALLBACK = [
    (78, 222, 92),
    (238, 198, 42),
    (196, 72, 248),
    (82, 206, 244),
    (244, 116, 96),
]

# Compact 5x7 bitmap font (each glyph is 7 rows of 5-bit masks, MSB on left)
_FONT_5X7 = {
    " ": (0, 0, 0, 0, 0, 0, 0),
    "0": (0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E),
    "1": (0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E),
    "2": (0x0E, 0x11, 0x01, 0x06, 0x08, 0x10, 0x1F),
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
    "J": (0x07, 0x02, 0x02, 0x02, 0x12, 0x12, 0x0C),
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
    "f": (0x06, 0x08, 0x1C, 0x08, 0x08, 0x08, 0x08),
    "g": (0x00, 0x0F, 0x11, 0x11, 0x0F, 0x01, 0x0E),
    "h": (0x10, 0x10, 0x1E, 0x11, 0x11, 0x11, 0x11),
    "i": (0x04, 0x00, 0x0C, 0x04, 0x04, 0x04, 0x0E),
    "j": (0x02, 0x00, 0x06, 0x02, 0x02, 0x12, 0x0C),
    "k": (0x10, 0x10, 0x12, 0x14, 0x18, 0x14, 0x12),
    "l": (0x0C, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E),
    "m": (0x00, 0x00, 0x1A, 0x15, 0x15, 0x11, 0x11),
    "n": (0x00, 0x00, 0x1E, 0x11, 0x11, 0x11, 0x11),
    "o": (0x00, 0x00, 0x0E, 0x11, 0x11, 0x11, 0x0E),
    "p": (0x00, 0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10),
    "q": (0x00, 0x0F, 0x11, 0x11, 0x0F, 0x01, 0x01),
    "r": (0x00, 0x00, 0x16, 0x19, 0x10, 0x10, 0x10),
    "s": (0x00, 0x00, 0x0F, 0x10, 0x0E, 0x01, 0x1E),
    "t": (0x08, 0x08, 0x1C, 0x08, 0x08, 0x09, 0x06),
    "u": (0x00, 0x00, 0x11, 0x11, 0x11, 0x13, 0x0D),
    "v": (0x00, 0x00, 0x11, 0x11, 0x11, 0x0A, 0x04),
    "w": (0x00, 0x00, 0x11, 0x11, 0x15, 0x15, 0x0A),
    "x": (0x00, 0x00, 0x11, 0x0A, 0x04, 0x0A, 0x11),
    "y": (0x00, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C),
    "z": (0x00, 0x00, 0x1F, 0x02, 0x04, 0x08, 0x1F),
    "-": (0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00),
    "+": (0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00),
    ".": (0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C),
    ",": (0x00, 0x00, 0x00, 0x00, 0x06, 0x04, 0x08),
    ":": (0x00, 0x0C, 0x0C, 0x00, 0x0C, 0x0C, 0x00),
    "/": (0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10),
    "%": (0x19, 0x19, 0x02, 0x04, 0x08, 0x13, 0x13),
    "(": (0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02),
    ")": (0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08),
    "[": (0x0E, 0x08, 0x08, 0x08, 0x08, 0x08, 0x0E),
    "]": (0x0E, 0x02, 0x02, 0x02, 0x02, 0x02, 0x0E),
    "<": (0x02, 0x04, 0x08, 0x10, 0x08, 0x04, 0x02),
    ">": (0x08, 0x04, 0x02, 0x01, 0x02, 0x04, 0x08),
    "=": (0x00, 0x00, 0x1F, 0x00, 0x1F, 0x00, 0x00),
    "?": (0x0E, 0x11, 0x02, 0x04, 0x04, 0x00, 0x04),
    "°": (0x06, 0x09, 0x09, 0x06, 0x00, 0x00, 0x00),
    "_": (0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F),
    "|": (0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04),
}


def _clamp_byte(v):
    iv = int(v)
    return 0 if iv < 0 else 255 if iv > 255 else iv


def _blend(c1, c2, t):
    it = 1.0 - t
    return (
        _clamp_byte(c1[0] * it + c2[0] * t),
        _clamp_byte(c1[1] * it + c2[1] * t),
        _clamp_byte(c1[2] * it + c2[2] * t),
    )


def _fmt_num(v, unit=""):
    if v is None or (isinstance(v, float) and not math.isfinite(v)):
        return "?"
    av = abs(v)
    if av >= 1_000_000:
        s = f"{v / 1_000_000:.1f}M"
    elif av >= 10_000:
        s = f"{v / 1000:.0f}k"
    elif av >= 1000 and unit in ("g", "lux", "germs"):
        s = f"{v / 1000:.1f}k"
    elif av >= 100 or abs(v - round(v)) < 0.05:
        s = f"{int(round(v))}"
    elif av >= 10:
        s = f"{v:.1f}"
    else:
        s = f"{v:.2g}"
    if unit == "C":
        return f"{s}°"
    return f"{s}{unit}" if unit else s


class Canvas:
    """Fast flat RGB24 framebuffer with primitives, 5x7 text, and pure-stdlib PNG encoding."""

    def __init__(self, width, height, bg=BG_COLOR):
        self.width = width
        self.height = height
        self.buf = bytearray(bytes(bg) * (width * height))

    def set_px(self, x, y, color):
        if 0 <= x < self.width and 0 <= y < self.height:
            off = (y * self.width + x) * 3
            self.buf[off] = color[0]
            self.buf[off + 1] = color[1]
            self.buf[off + 2] = color[2]

    def blend_px(self, x, y, color, alpha):
        if 0 <= x < self.width and 0 <= y < self.height:
            off = (y * self.width + x) * 3
            ia = 1.0 - alpha
            self.buf[off] = _clamp_byte(self.buf[off] * ia + color[0] * alpha)
            self.buf[off + 1] = _clamp_byte(self.buf[off + 1] * ia + color[1] * alpha)
            self.buf[off + 2] = _clamp_byte(self.buf[off + 2] * ia + color[2] * alpha)

    def fill_rect(self, x, y, w, h, color):
        x0 = max(0, x)
        y0 = max(0, y)
        x1 = min(self.width, x + w)
        y1 = min(self.height, y + h)
        if x0 >= x1 or y0 >= y1:
            return
        row_bytes = bytes(color) * (x1 - x0)
        stride = self.width * 3
        start = x0 * 3
        end = x1 * 3
        buf = self.buf
        for py in range(y0, y1):
            off = py * stride
            buf[off + start : off + end] = row_bytes

    def blend_hline(self, x0, x1, y, color, alpha):
        if not (0 <= y < self.height):
            return
        x0 = max(0, x0)
        x1 = min(self.width, x1)
        if x0 >= x1:
            return
        r, g, b = color
        ia = 1.0 - alpha
        buf = self.buf
        off = (y * self.width + x0) * 3
        for _ in range(x1 - x0):
            buf[off] = int(buf[off] * ia + r * alpha)
            buf[off + 1] = int(buf[off + 1] * ia + g * alpha)
            buf[off + 2] = int(buf[off + 2] * ia + b * alpha)
            off += 3

    def blend_vline(self, x, y0, y1, color, alpha):
        if not (0 <= x < self.width):
            return
        y0 = max(0, y0)
        y1 = min(self.height, y1)
        if y0 >= y1:
            return
        r, g, b = color
        ia = 1.0 - alpha
        buf = self.buf
        stride = self.width * 3
        off = (y0 * self.width + x) * 3
        for _ in range(y1 - y0):
            buf[off] = int(buf[off] * ia + r * alpha)
            buf[off + 1] = int(buf[off + 1] * ia + g * alpha)
            buf[off + 2] = int(buf[off + 2] * ia + b * alpha)
            off += stride

    def draw_rect_outline(self, x, y, w, h, color, alpha=1.0):
        if alpha >= 1.0:
            self.fill_rect(x, y, w, 1, color)
            self.fill_rect(x, y + h - 1, w, 1, color)
            self.fill_rect(x, y, 1, h, color)
            self.fill_rect(x + w - 1, y, 1, h, color)
        else:
            self.blend_hline(x, x + w, y, color, alpha)
            self.blend_hline(x, x + w, y + h - 1, color, alpha)
            self.blend_vline(x, y + 1, y + h - 1, color, alpha)
            self.blend_vline(x + w - 1, y + 1, y + h - 1, color, alpha)

    def draw_text(self, x, y, text, color=TEXT_COLOR, scale=1, bg=None, pad=1):
        if not text:
            return
        tw = len(text) * (6 * scale) - scale
        th = 7 * scale
        if bg is not None:
            self.fill_rect(x - pad, y - pad, tw + pad * 2, th + pad * 2, bg)
        cx = x
        for ch in text:
            glyph = _FONT_5X7.get(ch) or _FONT_5X7.get(ch.upper()) or _FONT_5X7["?"]
            for row_i, bits in enumerate(glyph):
                if bits == 0:
                    continue
                for col_i in range(5):
                    if bits & (1 << (4 - col_i)):
                        if scale == 1:
                            self.set_px(cx + col_i, y + row_i, color)
                        else:
                            self.fill_rect(cx + col_i * scale, y + row_i * scale, scale, scale, color)
            cx += 6 * scale

    def text_width(self, text, scale=1):
        return max(0, len(text) * 6 * scale - scale)

    def to_png(self):
        """Encode RGB24 framebuffer as a standard PNG byte string using zlib."""
        w, h = self.width, self.height
        stride = w * 3
        buf = self.buf
        raw = bytearray((stride + 1) * h)
        dst = 0
        for row in range(h):
            raw[dst] = 0  # Filter type 0 (None)
            src = row * stride
            raw[dst + 1 : dst + 1 + stride] = buf[src : src + stride]
            dst += stride + 1

        def chunk(tag, data):
            body = tag + data
            return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

        ihdr = struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)  # 8-bit RGB
        idat = zlib.compress(bytes(raw), level=6)
        return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def _sample_stops(stops, t):
    """Piecewise-linear RGB interpolation across sorted (pos, rgb) stops."""
    if t <= stops[0][0]:
        return stops[0][1]
    if t >= stops[-1][0]:
        return stops[-1][1]
    for i in range(len(stops) - 1):
        p0, c0 = stops[i]
        p1, c1 = stops[i + 1]
        if t <= p1:
            u = (t - p0) / (p1 - p0) if p1 > p0 else 0.0
            return _blend(c0, c1, u)
    return stops[-1][1]


def _choose_layout(w, h, *, right_margin=132, max_side=DEFAULT_MAX_SIDE, max_pixels=DEFAULT_MAX_PIXELS):
    """Choose the largest integer tile_px that fits within max_side and max_pixels."""
    left_m = 44
    top_m = 40
    bottom_m = 34
    right_m = right_margin

    max_tx = max(1, (max_side - left_m - right_m) // max(1, w))
    max_ty = max(1, (max_side - top_m - bottom_m) // max(1, h))
    tile_px = max(1, min(max_tx, max_ty, 36))

    while tile_px > 1:
        tw = left_m + w * tile_px + right_m
        th = top_m + h * tile_px + bottom_m
        if tw <= max_side and th <= max_side and tw * th <= max_pixels:
            break
        tile_px -= 1

    return tile_px, left_m, top_m, right_m, bottom_m


def _choose_tick_step(span_tiles, tile_px):
    """Pick clean world-coordinate tick spacing: 20 for whole planetoid, 8 for ~64x64, etc."""
    if span_tiles >= 120:
        preferred = (20, 25, 40, 50)
    elif span_tiles >= 40:
        preferred = (8, 10, 16, 20)
    else:
        preferred = (4, 5, 8, 10)
    for step in preferred:
        if step * tile_px >= 42:
            return step
    return preferred[-1]


def _draw_axes_and_grid(canvas, x0, y0, w, h, tile_px, left_m, top_m, title):
    map_w = w * tile_px
    map_h = h * tile_px

    # Title bar above top axis labels
    if title:
        canvas.draw_text(left_m, 6, title, color=TEXT_COLOR, scale=1)

    # Outer border around map
    canvas.draw_rect_outline(left_m - 1, top_m - 1, map_w + 2, map_h + 2, AXIS_COLOR)

    step_x = _choose_tick_step(w, tile_px)
    step_y = _choose_tick_step(h, tile_px)

    # Subtle gridlines + X ticks & labels on BOTH bottom and top edges
    first_x = math.ceil(x0 / step_x) * step_x
    for wx in range(first_x, x0 + w, step_x):
        col = wx - x0
        px = left_m + col * tile_px + tile_px // 2
        gx = left_m + col * tile_px
        if col > 0:
            canvas.blend_vline(gx, top_m, top_m + map_h, (255, 255, 255), 0.16)
        canvas.fill_rect(px, top_m + map_h + 1, 1, 4, AXIS_COLOR)
        canvas.fill_rect(px, top_m - 5, 1, 4, AXIS_COLOR)
        label = str(wx)
        lw = canvas.text_width(label)
        lx = max(left_m, min(left_m + map_w - lw, px - lw // 2))
        canvas.draw_text(lx, top_m + map_h + 8, label, color=TEXT_COLOR)
        canvas.draw_text(lx, top_m - 15, label, color=TEXT_COLOR)

    # Subtle gridlines + Y ticks & labels on BOTH left and right edges (world y increases UPWARD)
    first_y = math.ceil(y0 / step_y) * step_y
    for wy in range(first_y, y0 + h, step_y):
        row = (y0 + h - 1) - wy
        py = top_m + row * tile_px + tile_px // 2
        gy = top_m + (row + 1) * tile_px
        if 0 <= row < h - 1:
            canvas.blend_hline(left_m, left_m + map_w, gy, (255, 255, 255), 0.16)
        canvas.fill_rect(left_m - 5, py, 4, 1, AXIS_COLOR)
        canvas.fill_rect(left_m + map_w + 1, py, 4, 1, AXIS_COLOR)
        label = str(wy)
        lw = canvas.text_width(label)
        canvas.draw_text(left_m - 8 - lw, py - 3, label, color=TEXT_COLOR)
        canvas.draw_text(left_m + map_w + 7, py - 3, label, color=TEXT_COLOR)

    # Axis names
    canvas.draw_text(left_m + map_w // 2 - 3, top_m + map_h + 21, "x", color=MUTED_TEXT)
    canvas.draw_text(6, top_m + map_h // 2 - 3, "y", color=MUTED_TEXT)


def _draw_structure_overlay(canvas, mask, w, h, tile_px, left_m, top_m):
    """Draw solid-vs-open boundaries, built tiles, doors, ladders and building edges."""
    if mask is None:
        return
    solid_bits = MASK_NATURAL_SOLID | MASK_BUILT_TILE

    for row in range(h):
        mrow = mask[row]
        py = top_m + row * tile_px
        up_row = mask[row - 1] if row > 0 else None
        dn_row = mask[row + 1] if row + 1 < h else None
        for col in range(w):
            m = mrow[col]
            if m == 0:
                continue
            px = left_m + col * tile_px
            is_solid = (m & solid_bits) != 0

            if is_solid:
                # Crisp dark edge where solid meets explored non-solid
                if up_row is not None and up_row[col] != 0 and (up_row[col] & solid_bits) == 0:
                    canvas.blend_hline(px, px + tile_px, py, (12, 14, 18), 0.72)
                if dn_row is not None and dn_row[col] != 0 and (dn_row[col] & solid_bits) == 0:
                    canvas.blend_hline(px, px + tile_px, py + tile_px - 1, (12, 14, 18), 0.72)
                if col > 0 and mrow[col - 1] != 0 and (mrow[col - 1] & solid_bits) == 0:
                    canvas.blend_vline(px, py, py + tile_px, (12, 14, 18), 0.72)
                if col + 1 < w and mrow[col + 1] != 0 and (mrow[col + 1] & solid_bits) == 0:
                    canvas.blend_vline(px + tile_px - 1, py, py + tile_px, (12, 14, 18), 0.72)

                # Built tiles get a subtle light bevel so constructed rooms stand out from rock
                if (m & MASK_BUILT_TILE) and tile_px >= 5:
                    canvas.blend_hline(px + 1, px + tile_px - 1, py + 1, (255, 255, 255), 0.28)
                    canvas.blend_vline(px + 1, py + 1, py + tile_px - 1, (255, 255, 255), 0.20)

            if (m & MASK_DOOR) and tile_px >= 4:
                mid = px + tile_px // 2
                canvas.blend_vline(mid, py + 1, py + tile_px - 1, (255, 255, 255), 0.75)

            if (m & MASK_LADDER) and tile_px >= 4:
                mid = px + tile_px // 2
                canvas.blend_vline(mid, py, py + tile_px, (240, 224, 176), 0.45)

            if (m & MASK_BUILDING) and not is_solid and tile_px >= 6:
                # Subtle outline around building footprint boundary
                if up_row is None or (up_row[col] & MASK_BUILDING) == 0:
                    canvas.blend_hline(px, px + tile_px, py, (255, 255, 255), 0.35)
                if dn_row is None or (dn_row[col] & MASK_BUILDING) == 0:
                    canvas.blend_hline(px, px + tile_px, py + tile_px - 1, (255, 255, 255), 0.35)
                if col == 0 or (mrow[col - 1] & MASK_BUILDING) == 0:
                    canvas.blend_vline(px, py, py + tile_px, (255, 255, 255), 0.35)
                if col + 1 == w or (mrow[col + 1] & MASK_BUILDING) == 0:
                    canvas.blend_vline(px + tile_px - 1, py, py + tile_px, (255, 255, 255), 0.35)


def _draw_unexplored_tile(canvas, px, py, tile_px, row, col):
    color = UNEXPLORED_A if ((row + col) & 1) == 0 else UNEXPLORED_B
    canvas.fill_rect(px, py, tile_px, tile_px, color)


def _draw_vacuum_tile(canvas, px, py, tile_px, row, col):
    color = VACUUM_A if ((row + col) & 1) == 0 else VACUUM_B
    canvas.fill_rect(px, py, tile_px, tile_px, color)


def _percentile(sorted_vals, p):
    if not sorted_vals:
        return 0.0
    idx = int(round(p * (len(sorted_vals) - 1)))
    idx = max(0, min(len(sorted_vals) - 1, idx))
    return sorted_vals[idx]


def _auto_range(sorted_vals, *, diverging=False, log_scale=False, min_val=None, max_val=None):
    """Compute display [lo, hi] using IQR fencing so extreme pockets (e.g. magma, -272C) don't crush the scale."""
    if not sorted_vals:
        lo = 0.0 if min_val is None else float(min_val)
        hi = 1.0 if max_val is None else float(max_val)
        if hi <= lo:
            hi = lo + 1.0
        return lo, hi, False

    v_min, v_max = sorted_vals[0], sorted_vals[-1]
    clipped = False

    if min_val is not None and max_val is not None:
        lo, hi = float(min_val), float(max_val)
    elif diverging:
        q1 = _percentile(sorted_vals, 0.25)
        q3 = _percentile(sorted_vals, 0.75)
        iqr = q3 - q1
        if iqr > 0:
            fence = max(abs(q1 - 2.0 * iqr), abs(q3 + 2.0 * iqr))
            in_fence = [abs(v) for v in sorted_vals if abs(v) <= fence]
            span = max(in_fence) if in_fence else max(abs(v_min), abs(v_max))
            if span < max(abs(v_min), abs(v_max)):
                clipped = True
        else:
            p2 = _percentile(sorted_vals, 0.02)
            p98 = _percentile(sorted_vals, 0.98)
            span = max(abs(p2), abs(p98)) or max(abs(v_min), abs(v_max)) or 1.0
            clipped = span < max(abs(v_min), abs(v_max))
        lo = -span if min_val is None else float(min_val)
        hi = span if max_val is None else float(max_val)
    elif log_scale:
        pos = [v for v in sorted_vals if v > 0]
        if not pos:
            lo, hi = 0.0, 1.0
        else:
            p98 = _percentile(pos, 0.98)
            lo = pos[0] if min_val is None else float(min_val)
            if max_val is not None:
                hi = float(max_val)
            elif pos[-1] > p98 * 1.5 and p98 > lo:
                hi = p98
                clipped = True
            else:
                hi = pos[-1]
    else:
        full_span = v_max - v_min
        p1 = _percentile(sorted_vals, 0.01)
        p99 = _percentile(sorted_vals, 0.99)
        if full_span > 0 and (p99 - p1) < 0.40 * full_span:
            # Few extreme tiles stretch >60% of the range: clamp to p1..p99
            auto_lo, auto_hi = p1, p99
        else:
            # Also catch larger extreme biomes (e.g. ~5-8% magma core) via IQR fence
            q1 = _percentile(sorted_vals, 0.25)
            q3 = _percentile(sorted_vals, 0.75)
            iqr = q3 - q1
            if iqr > 0 and full_span > 0:
                fence_lo = q1 - 2.0 * iqr
                fence_hi = q3 + 2.0 * iqr
                in_fence = [v for v in sorted_vals if fence_lo <= v <= fence_hi]
                if in_fence and (in_fence[-1] - in_fence[0]) < 0.40 * full_span:
                    auto_lo, auto_hi = in_fence[0], in_fence[-1]
                else:
                    auto_lo, auto_hi = v_min, v_max
            else:
                auto_lo, auto_hi = v_min, v_max
        lo = auto_lo if min_val is None else float(min_val)
        hi = auto_hi if max_val is None else float(max_val)
        if (min_val is None and lo > v_min) or (max_val is None and hi < v_max):
            clipped = True

    if hi <= lo:
        hi = lo + 1.0
    return lo, hi, clipped


def _find_extrema_spots(rows, x0, y0, w, h, *, max_hot=3, max_cold=2):
    """Find well-separated global & local hot/cold spots for on-map callouts."""
    min_dist = max(6, min(w, h) // 5)
    points = []
    for r in range(h):
        row = rows[r]
        for c in range(w):
            v = row[c]
            if v is not None and not (isinstance(v, float) and math.isnan(v)):
                points.append((v, r, c))
    if not points:
        return [], []

    def pick(ordered, limit):
        chosen = []
        for v, r, c in ordered:
            if all((r - cr) ** 2 + (c - cc) ** 2 >= min_dist ** 2 for _, cr, cc in chosen):
                chosen.append((v, r, c))
                if len(chosen) >= limit:
                    break
        return [(x0 + c, y0 + h - 1 - r, r, c, v) for v, r, c in chosen]

    points.sort(key=lambda t: t[0])
    cold = pick(points, max_cold)
    hot = pick(reversed(points), max_hot)
    # Remove any duplicate if map is uniform
    if hot and cold and hot[0][4] == cold[0][4]:
        cold = []
    return hot, cold


def _draw_callout_labels(canvas, spots, unit, tile_px, left_m, top_m, map_w, map_h, *, accent):
    """Draw non-overlapping crosshair + compact value pills on key extrema."""
    placed = []
    for wx, wy, r, c, val in spots:
        cx = left_m + c * tile_px + tile_px // 2
        cy = top_m + r * tile_px + tile_px // 2
        # Crisp crosshair
        for d in (-3, -2, 2, 3):
            canvas.set_px(cx + d, cy, (0, 0, 0))
            canvas.set_px(cx, cy + d, (0, 0, 0))
        for d in (-2, 2):
            canvas.set_px(cx + d, cy, accent)
            canvas.set_px(cx, cy + d, accent)

        label = _fmt_num(val, unit)
        lw = canvas.text_width(label) + 4
        lh = 11
        # Try placing pill above-right, above-left, below-right, below-left
        candidates = [
            (cx + 4, cy - lh - 2),
            (cx - lw - 4, cy - lh - 2),
            (cx + 4, cy + 4),
            (cx - lw - 4, cy + 4),
        ]
        for lx, ly in candidates:
            lx = max(left_m + 1, min(left_m + map_w - lw - 1, lx))
            ly = max(top_m + 1, min(top_m + map_h - lh - 1, ly))
            box = (lx - 1, ly - 1, lx + lw + 1, ly + lh + 1)
            if not any(
                not (box[2] < b[0] or box[0] > b[2] or box[3] < b[1] or box[1] > b[3])
                for b in placed
            ):
                placed.append(box)
                canvas.fill_rect(lx, ly, lw, lh, (14, 16, 22))
                canvas.draw_rect_outline(lx, ly, lw, lh, accent)
                canvas.draw_text(lx + 2, ly + 2, label, color=TEXT_COLOR)
                break


def _draw_landmarks(canvas, landmarks, x0, y0, h, tile_px, left_m, top_m):
    if not landmarks:
        return
    for item in landmarks:
        if len(item) < 3:
            continue
        lx, ly, name = int(item[0]), int(item[1]), str(item[2])
        c = lx - x0
        r = (y0 + h - 1) - ly
        if not (0 <= r < h and c >= 0):
            continue
        px = left_m + c * tile_px + tile_px // 2
        py = top_m + r * tile_px + tile_px // 2
        # Diamond marker for geysers/landmarks
        for dy in range(-3, 4):
            span = 3 - abs(dy)
            for dx in range(-span, span + 1):
                col = (255, 255, 255) if abs(dx) == span else (255, 210, 40)
                canvas.set_px(px + dx, py + dy, col)
        if tile_px >= 10:
            short = name[:14]
            canvas.draw_text(px + 5, py - 4, short, color=(255, 232, 128), bg=(14, 16, 22))


def _draw_colorbar(
    canvas,
    stops,
    lo,
    hi,
    unit,
    bar_x,
    bar_y,
    bar_h,
    *,
    n_contours=10,
    log_scale=False,
    low_outliers=0,
    high_outliers=0,
    v_min=None,
    v_max=None,
    has_unexplored=False,
    has_vacuum=False,
):
    bar_w = 18
    extra_top = 18 if high_outliers > 0 else 0
    extra_bot = 18 if low_outliers > 0 else 0
    extra_bot += 15 if has_vacuum else 0
    extra_bot += 15 if has_unexplored else 0
    usable_h = max(n_contours * 10, bar_h - extra_top - extra_bot - 12)
    top_y = bar_y + extra_top

    if high_outliers > 0:
        canvas.fill_rect(bar_x, bar_y, bar_w, 12, HIGH_OUTLIER)
        canvas.draw_rect_outline(bar_x, bar_y, bar_w, 12, AXIS_COLOR)
        canvas.draw_text(bar_x + bar_w + 5, bar_y + 2, f"max {_fmt_num(v_max, unit)}", color=HIGH_OUTLIER)

    # Smooth continuous colorbar gradient with crisp contour tick lines
    for dy in range(usable_h):
        frac = 1.0 - (dy / max(1, usable_h - 1))
        col = _sample_stops(stops, frac)
        canvas.fill_rect(bar_x, top_y + dy, bar_w, 1, col)
    canvas.draw_rect_outline(bar_x, top_y, bar_w, usable_h, AXIS_COLOR)

    step = 1 if usable_h // n_contours >= 13 else 2
    for i in range(0, n_contours + 1, step):
        frac = 1.0 - (i / n_contours)
        if log_scale and lo > 0 and hi > lo:
            val = math.exp(math.log(lo) + frac * (math.log(hi) - math.log(lo)))
        else:
            val = lo + frac * (hi - lo)
        ty = top_y + (i * usable_h) // n_contours
        if 0 < i < n_contours:
            canvas.blend_hline(bar_x, bar_x + bar_w, ty, (12, 14, 20), 0.55)
        canvas.fill_rect(bar_x + bar_w, ty, 3, 1, AXIS_COLOR)
        canvas.draw_text(bar_x + bar_w + 5, ty - 3, _fmt_num(val, unit), color=TEXT_COLOR)

    cur_y = top_y + usable_h + 6
    if low_outliers > 0:
        canvas.fill_rect(bar_x, cur_y, bar_w, 12, LOW_OUTLIER)
        canvas.draw_rect_outline(bar_x, cur_y, bar_w, 12, AXIS_COLOR)
        canvas.draw_text(bar_x + bar_w + 5, cur_y + 2, f"min {_fmt_num(v_min, unit)}", color=LOW_OUTLIER)
        cur_y += 16

    if has_vacuum:
        canvas.fill_rect(bar_x, cur_y, bar_w, 10, VACUUM_A)
        canvas.draw_rect_outline(bar_x, cur_y, bar_w, 10, AXIS_COLOR)
        canvas.draw_text(bar_x + bar_w + 5, cur_y + 1, "vacuum", color=MUTED_TEXT)
        cur_y += 14

    if has_unexplored:
        canvas.fill_rect(bar_x, cur_y, bar_w, 10, UNEXPLORED_A)
        canvas.draw_rect_outline(bar_x, cur_y, bar_w, 10, AXIS_COLOR)
        canvas.draw_text(bar_x + bar_w + 5, cur_y + 1, "unexpl", color=MUTED_TEXT)


def render_scalar_grid(
    rows,
    *,
    x=0,
    y=0,
    unit="",
    title="",
    layer="temperature",
    mask=None,
    min_val=None,
    max_val=None,
    diverging=False,
    log_scale=False,
    zero_is_empty=False,
    landmarks=None,
    max_side=DEFAULT_MAX_SIDE,
    max_pixels=DEFAULT_MAX_PIXELS,
):
    """Render a 2D numeric grid (top-to-bottom, None=unexplored) to (png_bytes, summary_text, meta).

    Standalone drawing entry point: does not require a bridge payload, so callers (such as
    change-over-time diff renderers) can pass plain Python lists of numbers and None.
    """
    h = len(rows)
    w = len(rows[0]) if h > 0 else 0
    if w == 0 or h == 0:
        raise ValueError("Grid must be non-empty.")

    if layer == "decor" or diverging:
        stops = DIVERGING_STOPS
        diverging = True
    elif layer == "light":
        stops = LIGHT_STOPS
    elif layer == "radiation":
        stops = RAD_STOPS
    else:
        stops = THERMAL_STOPS

    # Gather valid numeric values
    valid_vals = []
    has_unexplored = False
    has_vacuum = False
    for r in range(h):
        row = rows[r]
        mrow = mask[r] if mask is not None else None
        for c in range(w):
            v = row[c]
            if v is None or (isinstance(v, float) and math.isnan(v)):
                if mrow is not None and mrow[c] != 0:
                    if mrow[c] & MASK_VACUUM:
                        has_vacuum = True
                else:
                    has_unexplored = True
            else:
                if zero_is_empty and v <= 0:
                    continue
                valid_vals.append(float(v))
    valid_vals.sort()
    v_min = valid_vals[0] if valid_vals else None
    v_max = valid_vals[-1] if valid_vals else None

    lo, hi, clipped = _auto_range(
        valid_vals,
        diverging=diverging,
        log_scale=log_scale,
        min_val=min_val,
        max_val=max_val,
    )

    tile_px, left_m, top_m, right_m, bottom_m = _choose_layout(
        w, h, right_margin=144, max_side=max_side, max_pixels=max_pixels
    )
    img_w = left_m + w * tile_px + right_m
    img_h = top_m + h * tile_px + bottom_m
    canvas = Canvas(img_w, img_h)

    n_contours = 10
    contour_grid = [[-2] * w for _ in range(h)]
    low_outliers = 0
    high_outliers = 0
    log_lo = math.log(max(lo, 1e-6)) if log_scale else 0.0
    log_hi = math.log(max(hi, lo + 1e-6)) if log_scale else 1.0
    log_span = max(1e-6, log_hi - log_lo)
    lin_span = max(1e-9, hi - lo)

    for r in range(h):
        row = rows[r]
        mrow = mask[r] if mask is not None else None
        py = top_m + r * tile_px
        cg_row = contour_grid[r]
        for c in range(w):
            v = row[c]
            px = left_m + c * tile_px
            if v is None or (isinstance(v, float) and math.isnan(v)):
                if mrow is not None and mrow[c] != 0:
                    if mrow[c] & MASK_VACUUM:
                        _draw_vacuum_tile(canvas, px, py, tile_px, r, c)
                    elif mrow[c] & (MASK_NATURAL_SOLID | MASK_BUILT_TILE):
                        canvas.fill_rect(px, py, tile_px, tile_px, SOLID_BG)
                    else:
                        _draw_vacuum_tile(canvas, px, py, tile_px, r, c)
                else:
                    _draw_unexplored_tile(canvas, px, py, tile_px, r, c)
                continue

            fv = float(v)
            if zero_is_empty and fv <= 0:
                bg_col = SOLID_BG if (mrow is not None and (mrow[c] & (MASK_NATURAL_SOLID | MASK_BUILT_TILE))) else VACUUM_A
                canvas.fill_rect(px, py, tile_px, tile_px, bg_col)
                cg_row[c] = -1
                continue

            if fv < lo - 1e-9:
                low_outliers += 1
                cg_row[c] = -3
                canvas.fill_rect(px, py, tile_px, tile_px, LOW_OUTLIER)
                if tile_px >= 5:
                    canvas.fill_rect(px + tile_px // 2 - 1, py + tile_px // 2 - 1, 2, 2, LOW_OUTLIER_DOT)
                continue
            if fv > hi + 1e-9:
                high_outliers += 1
                cg_row[c] = n_contours + 1
                canvas.fill_rect(px, py, tile_px, tile_px, HIGH_OUTLIER)
                if tile_px >= 5:
                    canvas.fill_rect(px + tile_px // 2 - 1, py + tile_px // 2 - 1, 2, 2, HIGH_OUTLIER_DOT)
                continue

            if log_scale:
                t = (math.log(max(fv, 1e-6)) - log_lo) / log_span
            else:
                t = (fv - lo) / lin_span
            t = 0.0 if t < 0.0 else 1.0 if t > 1.0 else t

            cg_row[c] = min(n_contours - 1, int(t * n_contours))
            col = _sample_stops(stops, t)
            canvas.fill_rect(px, py, tile_px, tile_px, col)

    # Crisp 1px iso-value contour lines at the 10 linear levels
    if tile_px >= 3:
        for r in range(h):
            cg_row = contour_grid[r]
            py = top_m + r * tile_px
            dn_row = contour_grid[r + 1] if r + 1 < h else None
            for c in range(w):
                b = cg_row[c]
                if b < 0:
                    continue
                px = left_m + c * tile_px
                if c + 1 < w and cg_row[c + 1] >= 0 and cg_row[c + 1] != b:
                    canvas.blend_vline(px + tile_px - 1, py, py + tile_px, (12, 14, 20), 0.50)
                if dn_row is not None and dn_row[c] >= 0 and dn_row[c] != b:
                    canvas.blend_hline(px, px + tile_px, py + tile_px - 1, (12, 14, 20), 0.50)

    # Structure boundaries (solid vs open space, built tiles, doors, ladders)
    _draw_structure_overlay(canvas, mask, w, h, tile_px, left_m, top_m)

    # Zoomed-in tile values when tiles are large enough
    if tile_px >= 22:
        step_v = 2 if tile_px < 30 else 1
        for r in range(0, h, step_v):
            for c in range(0, w, step_v):
                v = rows[r][c]
                if v is None or (isinstance(v, float) and math.isnan(v)):
                    continue
                if zero_is_empty and v <= 0:
                    continue
                txt = _fmt_num(v)
                if len(txt) <= 4:
                    px = left_m + c * tile_px + (tile_px - canvas.text_width(txt)) // 2
                    py = top_m + r * tile_px + (tile_px - 7) // 2
                    canvas.draw_text(px, py, txt, color=TEXT_COLOR, bg=(14, 16, 22))

    # Axes, coordinate grid on all four sides, landmarks, and extrema callouts
    full_title = title or f"{layer} ({x}..{x + w - 1}, {y}..{y + h - 1})"
    _draw_axes_and_grid(canvas, x, y, w, h, tile_px, left_m, top_m, full_title)
    _draw_landmarks(canvas, landmarks, x, y, h, tile_px, left_m, top_m)

    hot_spots, cold_spots = _find_extrema_spots(rows, x, y, w, h, max_hot=3, max_cold=2)
    if tile_px >= 3:
        _draw_callout_labels(canvas, hot_spots[:3], unit, tile_px, left_m, top_m, w * tile_px, h * tile_px, accent=(255, 110, 96))
        if not zero_is_empty:
            _draw_callout_labels(canvas, cold_spots[:2], unit, tile_px, left_m, top_m, w * tile_px, h * tile_px, accent=(120, 220, 255))

    # Smooth colorbar key to the right of the right-side Y labels
    _draw_colorbar(
        canvas,
        stops,
        lo,
        hi,
        unit,
        left_m + w * tile_px + 34,
        top_m,
        h * tile_px,
        n_contours=n_contours,
        log_scale=log_scale,
        low_outliers=low_outliers,
        high_outliers=high_outliers,
        v_min=v_min,
        v_max=v_max,
        has_unexplored=has_unexplored,
        has_vacuum=has_vacuum,
    )

    png_bytes = canvas.to_png()

    # Compact key text returned alongside the image
    contour_step = (hi - lo) / n_contours
    parts = [
        f"{full_title} | {w}x{h} tiles ({img_w}x{img_h}px, {tile_px}px/tile)",
        f"scale: {_fmt_num(lo, unit)}..{_fmt_num(hi, unit)} (smooth + {n_contours} {'log ' if log_scale else ''}contours, ~{_fmt_num(contour_step, unit)}/step)",
    ]
    if v_min is not None and v_max is not None:
        parts.append(f"actual: {_fmt_num(v_min, unit)}..{_fmt_num(v_max, unit)}")
    if low_outliers > 0:
        parts.append(f"cyan<{_fmt_num(lo, unit)}: {low_outliers} tiles (min {_fmt_num(v_min, unit)})")
    if high_outliers > 0:
        parts.append(f"magenta>{_fmt_num(hi, unit)}: {high_outliers} tiles (max {_fmt_num(v_max, unit)})")
    if hot_spots:
        parts.append("high: " + ", ".join(f"({sx},{sy})={_fmt_num(sv, unit)}" for sx, sy, _, _, sv in hot_spots[:3]))
    if cold_spots and not zero_is_empty:
        parts.append("low: " + ", ".join(f"({sx},{sy})={_fmt_num(sv, unit)}" for sx, sy, _, _, sv in cold_spots[:2]))
    if landmarks:
        parts.append("geysers: " + ", ".join(f"{name}@({lx},{ly})" for lx, ly, name in landmarks[:6]))
    summary = "\n".join(parts)

    meta = {
        "width": img_w,
        "height": img_h,
        "tile_px": tile_px,
        "scale_min": lo,
        "scale_max": hi,
        "actual_min": v_min,
        "actual_max": v_max,
        "low_outliers": low_outliers,
        "high_outliers": high_outliers,
        "clipped": clipped,
        "hot_spots": [(sx, sy, sv) for sx, sy, _, _, sv in hot_spots],
        "cold_spots": [(sx, sy, sv) for sx, sy, _, _, sv in cold_spots],
    }
    return png_bytes, summary, meta


def render_materials_grid(
    rows,
    palette,
    *,
    x=0,
    y=0,
    title="",
    mask=None,
    landmarks=None,
    max_side=DEFAULT_MAX_SIDE,
    max_pixels=DEFAULT_MAX_PIXELS,
):
    """Render a materials grid where solids, liquids, gases and vacuum are visually distinct.

    palette entries: [index, name, state('s'|'l'|'g'|'v'), r, g, b, count]
    """
    h = len(rows)
    w = len(rows[0]) if h > 0 else 0
    if w == 0 or h == 0:
        raise ValueError("Grid must be non-empty.")

    pal_by_idx = {}
    for entry in palette:
        idx, name, state, r, g, b, count = int(entry[0]), str(entry[1]), str(entry[2]), int(entry[3]), int(entry[4]), int(entry[5]), int(entry[6])
        # Adjust base RGB by state so solids, liquids, and gases are unmistakably distinct
        if state == "g":
            # Airy, lighter tint for gases
            rgb = _blend((r, g, b), (235, 240, 248), 0.38)
        elif state == "l":
            # Deep saturated tint for liquids
            rgb = (_clamp_byte(r * 0.85), _clamp_byte(g * 0.92), _clamp_byte(min(255, b * 1.08 + 18)))
        elif state == "v":
            rgb = VACUUM_A
        else:
            # Solids: slightly darkened rich tone
            rgb = (_clamp_byte(r * 0.88), _clamp_byte(g * 0.88), _clamp_byte(b * 0.88))
        pal_by_idx[idx] = (name, state, rgb, count)

    tile_px, left_m, top_m, right_m, bottom_m = _choose_layout(
        w, h, right_margin=156, max_side=max_side, max_pixels=max_pixels
    )
    img_w = left_m + w * tile_px + right_m
    img_h = top_m + h * tile_px + bottom_m
    canvas = Canvas(img_w, img_h)

    has_unexplored = False
    for r in range(h):
        row = rows[r]
        up_row = rows[r - 1] if r > 0 else None
        py = top_m + r * tile_px
        for c in range(w):
            idx = row[c]
            px = left_m + c * tile_px
            if idx is None or idx == 0:
                has_unexplored = True
                _draw_unexplored_tile(canvas, px, py, tile_px, r, c)
                continue
            info = pal_by_idx.get(idx)
            if info is None:
                canvas.fill_rect(px, py, tile_px, tile_px, (140, 140, 140))
                continue
            _, state, rgb, _ = info
            if state == "v":
                _draw_vacuum_tile(canvas, px, py, tile_px, r, c)
            elif state == "l":
                canvas.fill_rect(px, py, tile_px, tile_px, rgb)
                # Horizontal liquid ripple cue + bright surface meniscus if gas/vac above
                if tile_px >= 5:
                    canvas.blend_hline(px + 1, px + tile_px - 1, py + tile_px // 2, (255, 255, 255), 0.16)
                if up_row is not None:
                    up_info = pal_by_idx.get(up_row[c])
                    if up_info is not None and up_info[1] in ("g", "v"):
                        canvas.blend_hline(px, px + tile_px, py, (220, 245, 255), 0.75)
            elif state == "g":
                canvas.fill_rect(px, py, tile_px, tile_px, rgb)
                # Subtle airy stipple so gas reads as open atmosphere
                if tile_px >= 6 and ((r + c) & 1) == 0:
                    canvas.blend_px(px + tile_px // 2, py + tile_px // 2, (255, 255, 255), 0.25)
            else:
                canvas.fill_rect(px, py, tile_px, tile_px, rgb)

    _draw_structure_overlay(canvas, mask, w, h, tile_px, left_m, top_m)
    full_title = title or f"materials ({x}..{x + w - 1}, {y}..{y + h - 1})"
    _draw_axes_and_grid(canvas, x, y, w, h, tile_px, left_m, top_m, full_title)
    _draw_landmarks(canvas, landmarks, x, y, h, tile_px, left_m, top_m)

    # Categorical legend grouped by state (Solids, Liquids, Gases)
    leg_x = left_m + w * tile_px + 34
    cur_y = top_m
    max_y = top_m + h * tile_px - 12
    by_state = {"s": [], "l": [], "g": [], "v": []}
    for name, state, rgb, count in sorted(pal_by_idx.values(), key=lambda t: -t[3]):
        by_state.setdefault(state, []).append((name, rgb, count))

    for state_key, header in (("s", "SOLIDS"), ("l", "LIQUIDS"), ("g", "GASES")):
        items = by_state.get(state_key) or []
        if not items or cur_y + 14 > max_y:
            continue
        canvas.draw_text(leg_x, cur_y, header, color=MUTED_TEXT)
        cur_y += 11
        for name, rgb, _ in items[:10]:
            if cur_y + 11 > max_y:
                break
            canvas.fill_rect(leg_x, cur_y, 10, 9, rgb)
            canvas.draw_rect_outline(leg_x, cur_y, 10, 9, AXIS_COLOR)
            canvas.draw_text(leg_x + 13, cur_y + 1, name[:15], color=TEXT_COLOR)
            cur_y += 12
        cur_y += 4

    if has_unexplored and cur_y + 12 <= max_y:
        canvas.fill_rect(leg_x, cur_y, 10, 9, UNEXPLORED_A)
        canvas.draw_rect_outline(leg_x, cur_y, 10, 9, AXIS_COLOR)
        canvas.draw_text(leg_x + 13, cur_y + 1, "unexplored", color=MUTED_TEXT)

    png_bytes = canvas.to_png()
    top_s = ", ".join(f"{n}({cnt})" for n, _, cnt in by_state["s"][:5])
    top_l = ", ".join(f"{n}({cnt})" for n, _, cnt in by_state["l"][:4])
    top_g = ", ".join(f"{n}({cnt})" for n, _, cnt in by_state["g"][:4])
    lines = [f"{full_title} | {w}x{h} tiles ({img_w}x{img_h}px, {tile_px}px/tile)"]
    if top_s:
        lines.append(f"solids (dark borders): {top_s}")
    if top_l:
        lines.append(f"liquids (bright top edge): {top_l}")
    if top_g:
        lines.append(f"gases (airy pastel): {top_g}")
    return png_bytes, "\n".join(lines), {"width": img_w, "height": img_h, "tile_px": tile_px}


def render_oxygen_grid(
    mass_rows,
    cat_rows,
    *,
    x=0,
    y=0,
    title="",
    mask=None,
    min_val=None,
    max_val=None,
    landmarks=None,
    max_side=DEFAULT_MAX_SIDE,
    max_pixels=DEFAULT_MAX_PIXELS,
):
    """Render oxygen & gas pressure: hue = gas type, brightness/saturation = pressure (g)."""
    h = len(mass_rows)
    w = len(mass_rows[0]) if h > 0 else 0
    if w == 0 or h == 0:
        raise ValueError("Grid must be non-empty.")

    gas_masses = []
    cat_counts = {}
    for r in range(h):
        for c in range(w):
            cat = cat_rows[r][c]
            if cat is not None and cat >= 4:
                cat_counts[cat] = cat_counts.get(cat, 0) + 1
                m = mass_rows[r][c]
                if m is not None and m > 0:
                    gas_masses.append(float(m))
    gas_masses.sort()
    lo, hi, _ = _auto_range(
        gas_masses,
        min_val=0.0 if min_val is None else min_val,
        max_val=max_val,
    )
    span = max(1.0, hi - lo)

    tile_px, left_m, top_m, right_m, bottom_m = _choose_layout(
        w, h, right_margin=144, max_side=max_side, max_pixels=max_pixels
    )
    img_w = left_m + w * tile_px + right_m
    img_h = top_m + h * tile_px + bottom_m
    canvas = Canvas(img_w, img_h)

    high_outliers = 0
    for r in range(h):
        py = top_m + r * tile_px
        for c in range(w):
            cat = cat_rows[r][c]
            px = left_m + c * tile_px
            if cat is None or cat == 0:
                _draw_unexplored_tile(canvas, px, py, tile_px, r, c)
            elif cat == 1:
                canvas.fill_rect(px, py, tile_px, tile_px, SOLID_BG)
            elif cat == 2:
                canvas.fill_rect(px, py, tile_px, tile_px, LIQUID_BG)
            elif cat == 3:
                _draw_vacuum_tile(canvas, px, py, tile_px, r, c)
            else:
                base = GAS_INFO.get(cat, GAS_INFO[11])[1]
                m = float(mass_rows[r][c] or 0)
                if m > hi:
                    high_outliers += 1
                    col = _blend(base, (255, 255, 255), 0.45)
                    canvas.fill_rect(px, py, tile_px, tile_px, col)
                    if tile_px >= 5:
                        canvas.fill_rect(px + tile_px // 2 - 1, py + tile_px // 2 - 1, 2, 2, HIGH_OUTLIER)
                else:
                    t = max(0.0, min(1.0, (m - lo) / span))
                    # 5 pressure steps from dim (low pressure) to vivid bright (high pressure)
                    stepped = (int(t * 4.999) + 0.5) / 5.0
                    col = _blend((24, 28, 36), base, 0.25 + 0.75 * stepped)
                    canvas.fill_rect(px, py, tile_px, tile_px, col)

    _draw_structure_overlay(canvas, mask, w, h, tile_px, left_m, top_m)
    full_title = title or f"oxygen & pressure ({x}..{x + w - 1}, {y}..{y + h - 1})"
    _draw_axes_and_grid(canvas, x, y, w, h, tile_px, left_m, top_m, full_title)
    _draw_landmarks(canvas, landmarks, x, y, h, tile_px, left_m, top_m)

    # Legend: gas species + pressure brightness key
    leg_x = left_m + w * tile_px + 34
    cur_y = top_m
    canvas.draw_text(leg_x, cur_y, "GASES", color=MUTED_TEXT)
    cur_y += 12
    for cat, _ in sorted(cat_counts.items(), key=lambda kv: -kv[1]):
        name, rgb = GAS_INFO.get(cat, GAS_INFO[11])
        canvas.fill_rect(leg_x, cur_y, 12, 9, rgb)
        canvas.draw_rect_outline(leg_x, cur_y, 12, 9, AXIS_COLOR)
        canvas.draw_text(leg_x + 15, cur_y + 1, name, color=TEXT_COLOR)
        cur_y += 13

    cur_y += 6
    canvas.draw_text(leg_x, cur_y, "PRESSURE", color=MUTED_TEXT)
    cur_y += 12
    for frac, lbl in ((1.0, _fmt_num(hi, "g")), (0.5, _fmt_num((lo + hi) / 2, "g")), (0.15, _fmt_num(lo, "g"))):
        col = _blend((24, 28, 36), GAS_INFO[4][1], 0.25 + 0.75 * frac)
        canvas.fill_rect(leg_x, cur_y, 12, 9, col)
        canvas.draw_rect_outline(leg_x, cur_y, 12, 9, AXIS_COLOR)
        canvas.draw_text(leg_x + 15, cur_y + 1, lbl, color=TEXT_COLOR)
        cur_y += 13

    if high_outliers > 0:
        canvas.fill_rect(leg_x, cur_y, 12, 9, HIGH_OUTLIER)
        canvas.draw_text(leg_x + 15, cur_y + 1, f">{_fmt_num(hi, 'g')}", color=HIGH_OUTLIER)

    png_bytes = canvas.to_png()
    gases_txt = ", ".join(f"{GAS_INFO.get(c, GAS_INFO[11])[0]}({n})" for c, n in sorted(cat_counts.items(), key=lambda kv: -kv[1]))
    summary = "\n".join([
        f"{full_title} | {w}x{h} tiles ({img_w}x{img_h}px, {tile_px}px/tile)",
        f"pressure scale: {_fmt_num(lo, 'g')}..{_fmt_num(hi, 'g')} (darker=low, brighter=high)",
        f"gases: {gases_txt or 'none'}",
    ])
    return png_bytes, summary, {"width": img_w, "height": img_h, "tile_px": tile_px, "scale_min": lo, "scale_max": hi}


def render_germs_grid(
    count_rows,
    cat_rows,
    palette,
    *,
    x=0,
    y=0,
    title="",
    mask=None,
    min_val=None,
    max_val=None,
    landmarks=None,
    max_side=DEFAULT_MAX_SIDE,
    max_pixels=DEFAULT_MAX_PIXELS,
):
    """Render germs by disease species (hue) and log10 germ count (intensity)."""
    h = len(count_rows)
    w = len(count_rows[0]) if h > 0 else 0
    if w == 0 or h == 0:
        raise ValueError("Grid must be non-empty.")

    pal_by_idx = {}
    for i, entry in enumerate(palette):
        idx, did, name, cells, max_c = int(entry[0]), str(entry[1]), str(entry[2]), int(entry[3]), int(entry[4])
        rgb = DISEASE_COLORS.get(did, DISEASE_FALLBACK[i % len(DISEASE_FALLBACK)])
        pal_by_idx[idx] = (name, rgb, cells, max_c)

    counts = []
    for r in range(h):
        for c in range(w):
            v = count_rows[r][c]
            if v is not None and v > 0:
                counts.append(float(v))
    counts.sort()
    lo, hi, _ = _auto_range(counts, log_scale=True, min_val=min_val, max_val=max_val)
    log_lo = math.log(max(1.0, lo))
    log_hi = math.log(max(lo + 1.0, hi))
    log_span = max(1e-6, log_hi - log_lo)

    tile_px, left_m, top_m, right_m, bottom_m = _choose_layout(
        w, h, right_margin=148, max_side=max_side, max_pixels=max_pixels
    )
    img_w = left_m + w * tile_px + right_m
    img_h = top_m + h * tile_px + bottom_m
    canvas = Canvas(img_w, img_h)

    for r in range(h):
        py = top_m + r * tile_px
        mrow = mask[r] if mask is not None else None
        for c in range(w):
            px = left_m + c * tile_px
            if mrow is not None and mrow[c] == 0:
                _draw_unexplored_tile(canvas, px, py, tile_px, r, c)
                continue
            v = count_rows[r][c]
            cat = cat_rows[r][c]
            if v is None:
                _draw_unexplored_tile(canvas, px, py, tile_px, r, c)
            elif v <= 0 or not cat or cat not in pal_by_idx:
                bg = SOLID_BG if (mrow is not None and (mrow[c] & (MASK_NATURAL_SOLID | MASK_BUILT_TILE))) else VACUUM_A
                canvas.fill_rect(px, py, tile_px, tile_px, bg)
            else:
                _, rgb, _, _ = pal_by_idx[cat]
                t = max(0.0, min(1.0, (math.log(max(1.0, float(v))) - log_lo) / log_span))
                col = _blend((32, 34, 42), rgb, 0.25 + 0.75 * t)
                canvas.fill_rect(px, py, tile_px, tile_px, col)

    _draw_structure_overlay(canvas, mask, w, h, tile_px, left_m, top_m)
    full_title = title or f"germs ({x}..{x + w - 1}, {y}..{y + h - 1})"
    _draw_axes_and_grid(canvas, x, y, w, h, tile_px, left_m, top_m, full_title)
    _draw_landmarks(canvas, landmarks, x, y, h, tile_px, left_m, top_m)

    leg_x = left_m + w * tile_px + 34
    cur_y = top_m
    canvas.draw_text(leg_x, cur_y, "GERMS (log)", color=MUTED_TEXT)
    cur_y += 13
    for name, rgb, _, max_c in sorted(pal_by_idx.values(), key=lambda t: -t[2]):
        canvas.fill_rect(leg_x, cur_y, 12, 9, rgb)
        canvas.draw_rect_outline(leg_x, cur_y, 12, 9, AXIS_COLOR)
        canvas.draw_text(leg_x + 15, cur_y + 1, name[:13], color=TEXT_COLOR)
        cur_y += 11
        canvas.draw_text(leg_x + 15, cur_y, f"max {_fmt_num(max_c)}", color=MUTED_TEXT)
        cur_y += 13

    png_bytes = canvas.to_png()
    summary = "\n".join([
        f"{full_title} | {w}x{h} tiles ({img_w}x{img_h}px, {tile_px}px/tile)",
        f"log scale: {_fmt_num(lo)}..{_fmt_num(hi)} germs",
        "diseases: " + (", ".join(f"{n}({cells} tiles, max {_fmt_num(mx)})" for n, _, cells, mx in pal_by_idx.values()) or "none"),
    ])
    return png_bytes, summary, {"width": img_w, "height": img_h, "tile_px": tile_px}


def _decompress_array(b64_text, fmt, count):
    raw = zlib.decompress(base64.b64decode(b64_text), -15)
    struct_map = {"u8": "B", "i16": "h", "u16": "H", "i32": "i"}
    code = struct_map[fmt]
    return struct.unpack(f"<{count}{code}", raw)


def _to_grid(flat, w, h, *, scale=1.0, nodata=None, solid_nodata=None):
    rows = []
    idx = 0
    for _ in range(h):
        row = []
        for _ in range(w):
            v = flat[idx]
            idx += 1
            if (nodata is not None and v == nodata) or (solid_nodata is not None and v == solid_nodata):
                row.append(None)
            else:
                row.append(v * scale if scale != 1.0 else v)
        rows.append(row)
    return rows


def decode_layer(payload):
    """Unpack a LayerReads.cs JSON payload into plain Python grids + metadata."""
    w, h = int(payload["w"]), int(payload["h"])
    count = w * h
    mask = None
    if "mask_z" in payload:
        mflat = _decompress_array(payload["mask_z"], "u8", count)
        mask = [list(mflat[r * w : (r + 1) * w]) for r in range(h)]
    elif "mask" in payload:
        mask = payload["mask"]

    fmt = payload.get("fmt", "i16")
    scale = float(payload.get("scale", 1))
    nodata = payload.get("nodata")
    solid_nodata = payload.get("solid_nodata")

    if "values_z" in payload:
        vflat = _decompress_array(payload["values_z"], fmt, count)
        rows = _to_grid(vflat, w, h, scale=scale, nodata=nodata, solid_nodata=solid_nodata)
    else:
        rows = payload["values"]

    cat_rows = None
    if "cat_z" in payload:
        cflat = _decompress_array(payload["cat_z"], "u8", count)
        cat_rows = [list(cflat[r * w : (r + 1) * w]) for r in range(h)]
    elif "cat" in payload:
        cat_rows = payload["cat"]

    return {
        "layer": payload["layer"],
        "world_name": payload.get("world_name", ""),
        "x": int(payload.get("x", 0)),
        "y": int(payload.get("y", 0)),
        "w": w,
        "h": h,
        "unit": payload.get("unit", ""),
        "rows": rows,
        "cat_rows": cat_rows,
        "mask": mask,
        "palette": payload.get("palette", []),
        "landmarks": payload.get("landmarks", []),
        "min": payload.get("min"),
        "max": payload.get("max"),
    }


def render_layer(payload, *, min_val=None, max_val=None, max_side=DEFAULT_MAX_SIDE, max_pixels=DEFAULT_MAX_PIXELS):
    """Render any LayerReads.cs payload to (png_bytes, summary_text, meta)."""
    d = decode_layer(payload)
    layer = d["layer"]
    lo = min_val if min_val is not None else d["min"]
    hi = max_val if max_val is not None else d["max"]
    world_prefix = f"{d['world_name']} " if d["world_name"] else ""
    title = f"{world_prefix}{layer} ({d['x']}..{d['x'] + d['w'] - 1}, {d['y']}..{d['y'] + d['h'] - 1})"

    if layer == "materials":
        return render_materials_grid(
            d["rows"], d["palette"], x=d["x"], y=d["y"], title=title,
            mask=d["mask"], landmarks=d["landmarks"], max_side=max_side, max_pixels=max_pixels,
        )
    if layer == "oxygen":
        return render_oxygen_grid(
            d["rows"], d["cat_rows"], x=d["x"], y=d["y"], title=title,
            mask=d["mask"], min_val=lo, max_val=hi, landmarks=d["landmarks"],
            max_side=max_side, max_pixels=max_pixels,
        )
    if layer == "germs":
        return render_germs_grid(
            d["rows"], d["cat_rows"], d["palette"], x=d["x"], y=d["y"], title=title,
            mask=d["mask"], min_val=lo, max_val=hi, landmarks=d["landmarks"],
            max_side=max_side, max_pixels=max_pixels,
        )

    return render_scalar_grid(
        d["rows"],
        x=d["x"],
        y=d["y"],
        unit="" if layer == "decor" else d["unit"],
        title=title,
        layer=layer,
        mask=d["mask"],
        min_val=lo,
        max_val=hi,
        diverging=(layer == "decor"),
        log_scale=(layer == "light"),
        zero_is_empty=(layer in ("light", "radiation")),
        landmarks=d["landmarks"],
        max_side=max_side,
        max_pixels=max_pixels,
    )


def mcp_content(payload, *, min_val=None, max_val=None):
    """Build MCP tool content items: one PNG image plus a short text key."""
    png_bytes, summary, _ = render_layer(payload, min_val=min_val, max_val=max_val)
    return [
        {"type": "image", "data": base64.b64encode(png_bytes).decode("ascii"), "mimeType": "image/png"},
        {"type": "text", "text": summary},
    ]
