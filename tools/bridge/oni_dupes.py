#!/usr/bin/env python3
"""Duplicant time, walking heat-map, and reachability formatters and PNG renderers.

Python standard library only (no Pillow/matplotlib). Drawing primitives (PNG encoding,
lines, rectangles, bitmap text) are kept in small standalone functions so they can be
shared across bridge visualization modules.
"""
from __future__ import annotations

import math
import re
import struct
import zlib
from pathlib import Path

MAX_IMAGE_SIDE = 1568
MAX_IMAGE_PIXELS = 1_150_000

# ============================================================================
# Modular drawing primitives (PNG, shapes, 5x7 bitmap text)
# ============================================================================

# Compact 5x7 ASCII bitmap font (each glyph is 7 rows of 5-bit integers, MSB left).
_FONT_5X7: dict[str, tuple[int, ...]] = {
    " ": (0, 0, 0, 0, 0, 0, 0),
    "!": (4, 4, 4, 4, 4, 0, 4),
    '"': (10, 10, 0, 0, 0, 0, 0),
    "#": (10, 31, 10, 10, 31, 10, 0),
    "$": (4, 15, 20, 14, 5, 30, 4),
    "%": (24, 25, 2, 4, 8, 19, 3),
    "&": (12, 18, 20, 8, 21, 18, 13),
    "'": (4, 4, 0, 0, 0, 0, 0),
    "(": (2, 4, 8, 8, 8, 4, 2),
    ")": (8, 4, 2, 2, 2, 4, 8),
    "*": (0, 4, 21, 14, 21, 4, 0),
    "+": (0, 4, 4, 31, 4, 4, 0),
    ",": (0, 0, 0, 0, 0, 4, 8),
    "-": (0, 0, 0, 31, 0, 0, 0),
    ".": (0, 0, 0, 0, 0, 6, 6),
    "/": (1, 1, 2, 4, 8, 16, 16),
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
    ":": (0, 6, 6, 0, 6, 6, 0),
    ";": (0, 6, 6, 0, 6, 4, 8),
    "<": (2, 4, 8, 16, 8, 4, 2),
    "=": (0, 0, 31, 0, 31, 0, 0),
    ">": (8, 4, 2, 1, 2, 4, 8),
    "?": (14, 17, 1, 6, 4, 0, 4),
    "@": (14, 17, 23, 21, 23, 16, 14),
    "A": (14, 17, 17, 31, 17, 17, 17),
    "B": (30, 17, 17, 30, 17, 17, 30),
    "C": (14, 17, 16, 16, 16, 17, 14),
    "D": (28, 18, 17, 17, 17, 18, 28),
    "E": (31, 16, 16, 30, 16, 16, 31),
    "F": (31, 16, 16, 30, 16, 16, 16),
    "G": (14, 17, 16, 23, 17, 17, 15),
    "H": (17, 17, 17, 31, 17, 17, 17),
    "I": (14, 4, 4, 4, 4, 4, 14),
    "J": (7, 2, 2, 2, 18, 18, 12),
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
    "\\": (16, 16, 8, 4, 2, 1, 1),
    "]": (14, 2, 2, 2, 2, 2, 14),
    "^": (4, 10, 17, 0, 0, 0, 0),
    "_": (0, 0, 0, 0, 0, 0, 31),
    "`": (8, 4, 0, 0, 0, 0, 0),
    "a": (0, 0, 14, 1, 15, 17, 15),
    "b": (16, 16, 30, 17, 17, 17, 30),
    "c": (0, 0, 15, 16, 16, 16, 15),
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
    "u": (0, 0, 17, 17, 17, 17, 15),
    "v": (0, 0, 17, 17, 17, 10, 4),
    "w": (0, 0, 17, 17, 21, 21, 10),
    "x": (0, 0, 17, 10, 4, 10, 17),
    "y": (0, 0, 17, 17, 15, 1, 14),
    "z": (0, 0, 31, 2, 4, 8, 31),
    "{": (6, 8, 8, 16, 8, 8, 6),
    "|": (4, 4, 4, 4, 4, 4, 4),
    "}": (12, 2, 2, 1, 2, 2, 12),
    "~": (0, 0, 13, 22, 0, 0, 0),
}


def make_canvas(width: int, height: int, bg: tuple[int, int, int] = (18, 20, 26)) -> bytearray:
    """Create a flat RGB bytearray canvas filled with bg."""
    row = bytes(bg) * width
    return bytearray(row * height)


def set_pixel(buf: bytearray, w: int, h: int, x: int, y: int, color: tuple[int, int, int]) -> None:
    if 0 <= x < w and 0 <= y < h:
        idx = (y * w + x) * 3
        buf[idx] = color[0]
        buf[idx + 1] = color[1]
        buf[idx + 2] = color[2]


def fill_rect(buf: bytearray, w: int, h: int, x: int, y: int, rw: int, rh: int, color: tuple[int, int, int]) -> None:
    x0 = max(0, x)
    y0 = max(0, y)
    x1 = min(w, x + rw)
    y1 = min(h, y + rh)
    if x0 >= x1 or y0 >= y1:
        return
    span = bytes(color) * (x1 - x0)
    span_len = len(span)
    for row_y in range(y0, y1):
        start = (row_y * w + x0) * 3
        buf[start:start + span_len] = span


def draw_rect(
    buf: bytearray, w: int, h: int, x: int, y: int, rw: int, rh: int, color: tuple[int, int, int], thickness: int = 1
) -> None:
    fill_rect(buf, w, h, x, y, rw, thickness, color)
    fill_rect(buf, w, h, x, y + rh - thickness, rw, thickness, color)
    fill_rect(buf, w, h, x, y, thickness, rh, color)
    fill_rect(buf, w, h, x + rw - thickness, y, thickness, rh, color)


def draw_line(buf: bytearray, w: int, h: int, x0: int, y0: int, x1: int, y1: int, color: tuple[int, int, int]) -> None:
    """Bresenham integer line drawing."""
    dx = abs(x1 - x0)
    dy = -abs(y1 - y0)
    sx = 1 if x0 < x1 else -1
    sy = 1 if y0 < y1 else -1
    err = dx + dy
    while True:
        set_pixel(buf, w, h, x0, y0, color)
        if x0 == x1 and y0 == y1:
            break
        e2 = 2 * err
        if e2 >= dy:
            err += dy
            x0 += sx
        if e2 <= dx:
            err += dx
            y0 += sy


def measure_text(text: str, scale: int = 1) -> tuple[int, int]:
    if not text:
        return (0, 7 * scale)
    return (len(text) * 6 * scale - scale, 7 * scale)


def draw_text(
    buf: bytearray, w: int, h: int, x: int, y: int, text: str, color: tuple[int, int, int], scale: int = 1
) -> None:
    cx = x
    for ch in text:
        glyph = _FONT_5X7.get(ch) or _FONT_5X7.get(ch.upper()) or _FONT_5X7["?"]
        for gy, bits in enumerate(glyph):
            if bits == 0:
                continue
            for gx in range(5):
                if bits & (16 >> gx):
                    if scale == 1:
                        set_pixel(buf, w, h, cx + gx, y + gy, color)
                    else:
                        fill_rect(buf, w, h, cx + gx * scale, y + gy * scale, scale, scale, color)
        cx += 6 * scale


def _png_chunk(chunk_type: bytes, payload: bytes) -> bytes:
    crc = zlib.crc32(chunk_type + payload) & 0xFFFFFFFF
    return struct.pack(">I", len(payload)) + chunk_type + payload + struct.pack(">I", crc)


def encode_png(width: int, height: int, rgb_bytes: bytearray | bytes) -> bytes:
    """Encode an RGB buffer (width * height * 3 bytes) to a valid PNG byte string."""
    raw = bytearray()
    stride = width * 3
    for y in range(height):
        raw.append(0)  # Filter type 0 (None)
        start = y * stride
        raw.extend(rgb_bytes[start:start + stride])
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)  # 8-bit RGB
    idat = zlib.compress(bytes(raw), level=6)
    return b"\x89PNG\r\n\x1a\n" + _png_chunk(b"IHDR", ihdr) + _png_chunk(b"IDAT", idat) + _png_chunk(b"IEND", b"")


def write_png(path: str | Path, width: int, height: int, rgb_bytes: bytearray | bytes) -> Path:
    out = Path(path)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(encode_png(width, height, rgb_bytes))
    return out


def parse_hex_color(hex_str: str | None, fallback: tuple[int, int, int]) -> tuple[int, int, int]:
    if not hex_str:
        return fallback
    s = hex_str.lstrip("#")
    if len(s) != 6:
        return fallback
    try:
        return (int(s[0:2], 16), int(s[2:4], 16), int(s[4:6], 16))
    except ValueError:
        return fallback


def fit_tile_scale(
    grid_w: int,
    grid_h: int,
    extra_w: int,
    extra_h: int,
    max_tile: int = 8,
    max_side: int = MAX_IMAGE_SIDE,
    max_pixels: int = MAX_IMAGE_PIXELS,
) -> int:
    """Pick the largest integer pixel-per-tile scale that fits within max_side and max_pixels."""
    for scale in range(max_tile, 0, -1):
        w = grid_w * scale + extra_w
        h = grid_h * scale + extra_h
        if w <= max_side and h <= max_side and w * h <= max_pixels:
            return scale
    return 1


# ============================================================================
# Shared RLE decoding helper (matches AreaReads / DupeReads AppendRunChar)
# ============================================================================

_RLE_RE = re.compile(r"(\d*)([^\d])")


def decode_rle(encoded: str) -> str:
    """Decode compact run-length strings like '14W2T3I' -> 'WWWWWWWWWWWWWWTTIII'."""
    if not encoded:
        return ""
    parts = []
    for count_s, ch in _RLE_RE.findall(encoded):
        parts.append(ch * (int(count_s) if count_s else 1))
    return "".join(parts)


# ============================================================================
# Task 1: Duplicant time — text summary & cycle timeline PNG
# ============================================================================

ACTIVITY_COLORS: dict[str, tuple[int, int, int]] = {
    "W": (74, 172, 232),   # Working (blue)
    "T": (240, 178, 66),   # Walking / travel (amber)
    "I": (224, 72, 72),    # Idle (red)
    "S": (78, 96, 178),    # Sleeping (indigo)
    "E": (110, 204, 118),  # Eating (green)
    "P": (120, 212, 216),  # Toilet / hygiene (cyan)
    "B": (196, 128, 224),  # Break / recreation (purple)
    "O": (132, 138, 150),  # Other (gray)
    ".": (42, 46, 56),     # Unrecorded (dark slate)
}

ACTIVITY_LABELS: list[tuple[str, str]] = [
    ("W", "Work"),
    ("T", "Walk"),
    ("I", "Idle"),
    ("S", "Sleep"),
    ("E", "Eat"),
    ("P", "Toilet"),
    ("B", "Break"),
    ("O", "Other"),
    (".", "Unrecorded"),
]

DEFAULT_SCHEDULE_COLORS: dict[str, tuple[int, int, int]] = {
    "Worktime": (255, 166, 73),
    "Hygene": (90, 141, 175),
    "Recreation": (112, 223, 173),
    "Sleep": (39, 52, 105),
}


def format_dupe_time(data: dict) -> str:
    """Format dupe_time result: one-line headline first, idle diagnosis, per-dupe breakdown, unknowns."""
    lines = [data.get("summary", "No summary.")]
    dupes = data.get("dupes") or []
    rec = data.get("timeline_recording") or {}

    # Idle diagnosis section (who idles and why).
    idle_lines = []
    for d in dupes:
        idle = d.get("idle") or {}
        parts = []
        if idle.get("idle_now"):
            reason = idle.get("reason_now", "unknown")
            detail = idle.get("detail") or {}
            extra = []
            if detail.get("not_permitted"):
                grps = detail.get("blocked_groups") or []
                gtxt = f" ({', '.join(grps)})" if grps else ""
                extra.append(f"not_permitted:{detail['not_permitted']}{gtxt}")
            if detail.get("unreachable"):
                extra.append(f"unreachable:{detail['unreachable']}")
            if detail.get("schedule"):
                extra.append(f"schedule:{detail['schedule']}")
            if detail.get("already_taken"):
                extra.append(f"taken:{detail['already_taken']}")
            if "world_errands" in detail:
                extra.append(f"world_errands:{detail['world_errands']}")
            parts.append(f"NOW={reason}" + (f" [{', '.join(extra)}]" if extra else ""))
        rec_idle = idle.get("recorded_idle_samples") or {}
        if rec_idle:
            rtxt = ", ".join(f"{k}:{v}" for k, v in rec_idle.items())
            parts.append(f"recorded_idle=[{rtxt}]")
        if parts or (idle.get("idle_pct") or 0) >= 5:
            idle_lines.append(f"  {d['name']} ({idle.get('idle_pct', 0)}% idle): " + ("; ".join(parts) if parts else "historical report idle only"))

    if idle_lines:
        lines.append("Idle diagnosis:")
        lines.extend(idle_lines)
    elif dupes:
        lines.append("Idle diagnosis: no Duplicants currently idling or >=5% idle.")

    # Per-Duplicant table.
    if dupes:
        lines.append("name|sched|work%|walk%|pers%(S/E/P/B)|idle%|top_work_errands")
        for d in dupes:
            t = d.get("totals") or {}
            pb = d.get("personal_breakdown_s") or {}
            pers_detail = f"{pb.get('sleep', 0)}/{pb.get('eat', 0)}/{pb.get('toilet', 0)}/{pb.get('break', 0)}s"
            top_w = ", ".join(f"{e['errand']}:{e['s']}s" for e in (d.get("top_work_errands") or [])[:3]) or "-"
            lines.append(
                f"{d['name']}|{d.get('schedule') or '-'}|{t.get('work_pct', 0)}|{t.get('walk_pct', 0)}|"
                f"{t.get('personal_pct', 0)} ({pers_detail})|{t.get('idle_pct', 0)}|{top_w}"
            )

    if rec:
        lines.append(
            f"Recording: {rec.get('cycles_recorded', 0)} cycles ({rec.get('sim_seconds_recorded', 0)}s @ {rec.get('interval_s', 2.5)}s/slot)."
        )
    for unk in data.get("unknowns") or []:
        lines.append(f"Note/unknown: {unk}")
    return "\n".join(lines)


def render_dupe_time_png(data: dict, path: str | Path | None = None) -> bytes:
    """Render one coloured activity strip per Duplicant over the cycle with schedule blocks above."""
    dupes = data.get("dupes") or []
    schedules = {s["name"]: s for s in (data.get("schedules") or []) if s.get("name")}
    slots = int((data.get("timeline_recording") or {}).get("slots_per_cycle") or 240)
    cycle = data.get("cycle", "?")
    cycle_pct = float(data.get("cycle_percent") or 0.0)

    # Group dupes by schedule so each schedule's 24-block strip sits directly above its dupes.
    groups: list[tuple[str, list[dict]]] = []
    by_sched: dict[str, list[dict]] = {}
    for d in dupes:
        sname = d.get("schedule") or "Default"
        by_sched.setdefault(sname, []).append(d)
    for sname, dlist in by_sched.items():
        groups.append((sname, dlist))
    if not groups:
        groups.append(("Default", []))

    left_margin = 135
    right_margin = 145
    strip_w = 720  # 3 px per slot for 240 slots, 30 px per schedule block
    width = left_margin + strip_w + right_margin  # 1000 px (well within 1568px)

    header_h = 46
    axis_h = 24
    sched_h = 20
    row_h = 24
    row_gap = 4
    group_gap = 12
    legend_h = 54
    bottom_pad = 14

    body_h = 0
    for _, dlist in groups:
        body_h += sched_h + 6 + max(1, len(dlist)) * (row_h + row_gap) + group_gap
    height = header_h + axis_h + body_h + legend_h + bottom_pad
    if width * height > MAX_IMAGE_PIXELS:
        # Clamp height cleanly if there are very many dupes.
        row_h = max(14, row_h - 6)
        body_h = sum(sched_h + 4 + max(1, len(dl)) * (row_h + 2) + 8 for _, dl in groups)
        height = min(MAX_IMAGE_SIDE, header_h + axis_h + body_h + legend_h + bottom_pad)

    bg = (18, 20, 26)
    panel = (28, 32, 42)
    fg = (232, 236, 244)
    muted = (150, 158, 174)
    grid_col = (54, 60, 74)

    buf = make_canvas(width, height, bg)

    # Title bar.
    title = f"DUPLICANT TIME - CYCLE {cycle} ({cycle_pct:.0f}%)"
    draw_text(buf, width, height, 14, 10, title, fg, scale=2)
    summary = str(data.get("summary") or "")
    if len(summary) > 150:
        summary = summary[:147] + "..."
    draw_text(buf, width, height, 14, 29, summary, muted, scale=1)

    # X-axis labels (Schedule Blocks 0..23 / cycle %).
    axis_y = header_h
    draw_text(buf, width, height, 14, axis_y + 4, "DUPLICANT", muted, scale=1)
    draw_text(buf, width, height, left_margin + strip_w + 10, axis_y + 4, "WORK / WALK / IDLE", muted, scale=1)
    for blk in range(0, 25, 2):
        bx = left_margin + int(round(blk * strip_w / 24.0))
        lbl = str(blk)
        tw, _ = measure_text(lbl, 1)
        draw_text(buf, width, height, bx - tw // 2, axis_y + 2, lbl, muted, scale=1)
        draw_line(buf, width, height, bx, axis_y + 14, bx, axis_y + axis_h - 1, grid_col)
    draw_text(buf, width, height, left_margin + strip_w // 2 - 48, axis_y + 13, "CYCLE BLOCKS (0-24)", muted, scale=1)

    cur_y = header_h + axis_h + 2
    now_x = left_margin + int(round(max(0.0, min(100.0, cycle_pct)) / 100.0 * strip_w))

    for sname, dlist in groups:
        sched = schedules.get(sname) or {}
        blocks = sched.get("blocks") or ["Worktime"] * 24
        scolors = sched.get("colors") or {}

        # Schedule header strip.
        slabel = f"SCHED: {sname[:14]}"
        draw_text(buf, width, height, 14, cur_y + 6, slabel, (200, 210, 228), scale=1)
        n_blk = max(1, len(blocks))
        for b_idx, gid in enumerate(blocks):
            bx0 = left_margin + int(round(b_idx * strip_w / n_blk))
            bx1 = left_margin + int(round((b_idx + 1) * strip_w / n_blk))
            col = parse_hex_color(scolors.get(gid), DEFAULT_SCHEDULE_COLORS.get(gid, (120, 120, 140)))
            fill_rect(buf, width, height, bx0, cur_y, max(1, bx1 - bx0 - 1), sched_h, col)
            # Short block letter inside schedule bar.
            bch = gid[0].upper() if gid else "?"
            draw_text(buf, width, height, bx0 + max(2, (bx1 - bx0 - 5) // 2), cur_y + 6, bch, (15, 18, 24), scale=1)
        cur_y += sched_h + 5

        for d in dlist:
            fill_rect(buf, width, height, left_margin, cur_y, strip_w, row_h, panel)
            name = str(d.get("name") or "?")[:18]
            idle_now = bool((d.get("idle") or {}).get("idle_now"))
            name_col = (248, 120, 120) if idle_now else fg
            draw_text(buf, width, height, 14, cur_y + (row_h - 7) // 2, name, name_col, scale=1)

            decoded = decode_rle(d.get("timeline_rle") or "")
            if decoded:
                n_s = max(slots, len(decoded))
                for s_idx, ch in enumerate(decoded):
                    sx0 = left_margin + int(round(s_idx * strip_w / n_s))
                    sx1 = left_margin + int(round((s_idx + 1) * strip_w / n_s))
                    col = ACTIVITY_COLORS.get(ch, ACTIVITY_COLORS["."])
                    fill_rect(buf, width, height, sx0, cur_y + 1, max(1, sx1 - sx0), row_h - 2, col)

            # Subtle 2-block vertical gridlines over strip.
            for blk in range(2, 24, 2):
                bx = left_margin + int(round(blk * strip_w / 24.0))
                draw_line(buf, width, height, bx, cur_y, bx, cur_y + row_h - 1, (30, 34, 44))

            # Current cycle-time marker line.
            draw_line(buf, width, height, now_x, cur_y - 1, now_x, cur_y + row_h, (255, 255, 255))

            totals = d.get("totals") or {}
            stats = f"{totals.get('work_pct', 0):.0f}% / {totals.get('walk_pct', 0):.0f}% / {totals.get('idle_pct', 0):.0f}%"
            draw_text(buf, width, height, left_margin + strip_w + 10, cur_y + (row_h - 7) // 2, stats, fg, scale=1)
            cur_y += row_h + row_gap

        cur_y += group_gap

    # Legend / key at bottom.
    leg_y = height - legend_h - bottom_pad + 4
    draw_line(buf, width, height, 14, leg_y - 4, width - 14, leg_y - 4, grid_col)
    draw_text(buf, width, height, 14, leg_y + 2, "ACTIVITY KEY:", muted, scale=1)
    lx = 104
    for code, label in ACTIVITY_LABELS:
        fill_rect(buf, width, height, lx, leg_y + 1, 10, 10, ACTIVITY_COLORS[code])
        draw_text(buf, width, height, lx + 14, leg_y + 2, label, fg, scale=1)
        lx += 14 + measure_text(label, 1)[0] + 14

    leg_y2 = leg_y + 22
    draw_text(buf, width, height, 14, leg_y2 + 2, "SCHEDULE KEY:", muted, scale=1)
    lx = 104
    for gid, label in [("Worktime", "W=Work"), ("Hygene", "H=Bathtime"), ("Recreation", "R=Downtime"), ("Sleep", "S=Sleep")]:
        fill_rect(buf, width, height, lx, leg_y2 + 1, 10, 10, DEFAULT_SCHEDULE_COLORS[gid])
        draw_text(buf, width, height, lx + 14, leg_y2 + 2, label, fg, scale=1)
        lx += 14 + measure_text(label, 1)[0] + 16
    draw_text(buf, width, height, lx + 6, leg_y2 + 2, "| WHITE LINE = NOW", fg, scale=1)

    png = encode_png(width, height, buf)
    if path is not None:
        write_png(path, width, height, buf)
    return png


# ============================================================================
# Task 2: Walking heat map — text summary & heat-map PNG
# ============================================================================

def _heat_color(norm: float) -> tuple[int, int, int]:
    """Map normalized intensity [0..1] to a dark-blue -> cyan -> yellow -> orange -> red/white ramp."""
    t = max(0.0, min(1.0, norm))
    stops = [
        (0.00, (28, 52, 118)),
        (0.25, (32, 148, 198)),
        (0.55, (238, 214, 68)),
        (0.80, (242, 114, 42)),
        (1.00, (255, 236, 224)),
    ]
    for i in range(len(stops) - 1):
        t0, c0 = stops[i]
        t1, c1 = stops[i + 1]
        if t <= t1:
            f = (t - t0) / max(1e-6, t1 - t0)
            return (
                int(round(c0[0] + (c1[0] - c0[0]) * f)),
                int(round(c0[1] + (c1[1] - c0[1]) * f)),
                int(round(c0[2] + (c1[2] - c0[2]) * f)),
            )
    return stops[-1][1]


def format_dupe_walking(data: dict) -> str:
    """Format dupe_walking result: one-line headline first, busiest stretches table, unknowns."""
    lines = [data.get("summary", "No summary.")]
    rec = data.get("recording") or {}
    lines.append(
        f"World: {data.get('world', '?')} ({data.get('width', '?')}x{data.get('height', '?')}), "
        f"{rec.get('cycles_recorded', 0)} cycles recorded, {rec.get('total_walking_samples', 0)} samples "
        f"across {rec.get('unique_tiles', 0)} tiles (~{rec.get('memory_bytes_est', 0)} bytes)."
    )
    stretches = data.get("stretches") or []
    if stretches:
        lines.append("#|place|orient|span|tiles|%walk|transit|suggestion")
        for idx, s in enumerate(stretches, 1):
            transit = []
            if s.get("has_ladder"):
                transit.append("ladder")
            if s.get("has_pole"):
                transit.append("pole")
            if s.get("has_tube"):
                transit.append("tube")
            lines.append(
                f"{idx}|{s.get('place', '?')}|{s.get('orientation', '?')}|{s.get('span', '?')}|"
                f"{s.get('tiles', 0)}|{s.get('pct_of_walking', 0)}%|{','.join(transit) or 'none'}|{s.get('suggestion', '')}"
            )
    for unk in data.get("unknowns") or []:
        lines.append(f"Note/unknown: {unk}")
    return "\n".join(lines)


def render_dupe_walking_png(data: dict, path: str | Path | None = None) -> bytes:
    """Render a planetoid walking heat map with labelled axes, colorbar key, and numbered hot stretches."""
    cells = data.get("cells") or []
    stretches = data.get("stretches") or []
    bounds = data.get("bounds")
    if bounds:
        min_x = max(0, int(bounds["min_x"]) - 3)
        max_x = min(int(data.get("width", bounds["max_x"] + 1)) - 1, int(bounds["max_x"]) + 3)
        min_y = max(0, int(bounds["min_y"]) - 3)
        max_y = min(int(data.get("height", bounds["max_y"] + 1)) - 1, int(bounds["max_y"]) + 3)
    else:
        min_x, max_x = 0, max(1, int(data.get("width") or 40) - 1)
        min_y, max_y = 0, max(1, int(data.get("height") or 40) - 1)

    grid_w = max(1, max_x - min_x + 1)
    grid_h = max(1, max_y - min_y + 1)

    left_margin = 52
    right_panel = 340
    top_margin = 48
    bottom_margin = 58

    scale = fit_tile_scale(grid_w, grid_h, left_margin + right_panel + 16, top_margin + bottom_margin, max_tile=10)
    map_w = grid_w * scale
    map_h = grid_h * scale
    width = max(620, left_margin + map_w + right_panel + 16)
    height = max(360, top_margin + map_h + bottom_margin)
    if width > MAX_IMAGE_SIDE:
        width = MAX_IMAGE_SIDE
    if height > MAX_IMAGE_SIDE:
        height = MAX_IMAGE_SIDE

    bg = (16, 18, 24)
    map_bg = (24, 28, 36)
    fg = (232, 236, 244)
    muted = (150, 158, 174)
    grid_col = (44, 50, 64)

    buf = make_canvas(width, height, bg)

    # Title bar.
    rec = data.get("recording") or {}
    title = f"WALKING HEAT MAP - {str(data.get('world', '?')).upper()} ({rec.get('cycles_recorded', 0)} CYCLES)"
    draw_text(buf, width, height, 14, 10, title, fg, scale=2)
    sub = f"{rec.get('total_walking_samples', 0)} moving samples across {rec.get('unique_tiles', 0)} tiles"
    draw_text(buf, width, height, 14, 29, sub, muted, scale=1)

    # Map background & border.
    fill_rect(buf, width, height, left_margin, top_margin, map_w, map_h, map_bg)
    draw_rect(buf, width, height, left_margin - 1, top_margin - 1, map_w + 2, map_h + 2, grid_col)

    # Grid lines and axis labels (X left-to-right, Y bottom-to-top).
    step_x = max(5, ((grid_w // 6) // 5 + 1) * 5)
    step_y = max(5, ((grid_h // 6) // 5 + 1) * 5)
    for gx in range((min_x // step_x) * step_x, max_x + 1, step_x):
        if gx < min_x:
            continue
        px = left_margin + (gx - min_x) * scale
        draw_line(buf, width, height, px, top_margin, px, top_margin + map_h - 1, (32, 37, 48))
        lbl = str(gx)
        draw_text(buf, width, height, px - measure_text(lbl, 1)[0] // 2, top_margin + map_h + 5, lbl, muted, scale=1)

    for gy in range((min_y // step_y) * step_y, max_y + 1, step_y):
        if gy < min_y:
            continue
        py = top_margin + (max_y - gy) * scale
        draw_line(buf, width, height, left_margin, py, left_margin + map_w - 1, py, (32, 37, 48))
        lbl = str(gy)
        draw_text(buf, width, height, left_margin - measure_text(lbl, 1)[0] - 6, py - 3, lbl, muted, scale=1)

    draw_text(buf, width, height, left_margin + map_w // 2 - 20, top_margin + map_h + 18, "X (TILES)", muted, scale=1)
    draw_text(buf, width, height, 6, top_margin - 12, "Y", muted, scale=1)

    # Paint heat cells (log-scaled so both corridors and hubs are visible).
    max_count = max((int(c[2]) for c in cells), default=1)
    log_max = math.log1p(max(1, max_count))
    for rx, ry, cnt in cells:
        if rx < min_x or rx > max_x or ry < min_y or ry > max_y:
            continue
        norm = math.log1p(max(0, int(cnt))) / log_max if log_max > 0 else 0.0
        col = _heat_color(norm)
        px = left_margin + (int(rx) - min_x) * scale
        py = top_margin + (max_y - int(ry)) * scale
        fill_rect(buf, width, height, px, py, scale, scale, col)

    # Outline & number top stretches on the map.
    for idx, s in enumerate(stretches[:8], 1):
        fxy = s.get("from")
        txy = s.get("to")
        if not (isinstance(fxy, list) and isinstance(txy, list) and len(fxy) == 2 and len(txy) == 2):
            continue
        sx0 = left_margin + (min(fxy[0], txy[0]) - min_x) * scale - 1
        sy0 = top_margin + (max_y - max(fxy[1], txy[1])) * scale - 1
        sw = (abs(txy[0] - fxy[0]) + 1) * scale + 2
        sh = (abs(txy[1] - fxy[1]) + 1) * scale + 2
        draw_rect(buf, width, height, sx0, sy0, sw, sh, (255, 255, 255), thickness=1)
        tag = f"#{idx}"
        fill_rect(buf, width, height, sx0, max(top_margin, sy0 - 11), measure_text(tag, 1)[0] + 4, 10, (18, 20, 26))
        draw_text(buf, width, height, sx0 + 2, max(top_margin + 1, sy0 - 10), tag, (255, 240, 120), scale=1)

    # Right side panel: busiest stretches list.
    panel_x = left_margin + map_w + 16
    draw_text(buf, width, height, panel_x, top_margin, "BUSIEST STRETCHES", (255, 240, 120), scale=1)
    py = top_margin + 16
    for idx, s in enumerate(stretches[:8], 1):
        if py + 28 > height - bottom_margin:
            break
        line1 = f"#{idx} {s.get('place', '?')[:22]} ({s.get('pct_of_walking', 0)}%)"
        line2 = f"   {s.get('orientation', '?')} {s.get('span', '')}"
        line3 = f"   -> {s.get('suggestion', '')[:42]}"
        draw_text(buf, width, height, panel_x, py, line1, fg, scale=1)
        draw_text(buf, width, height, panel_x, py + 10, line2, muted, scale=1)
        draw_text(buf, width, height, panel_x, py + 20, line3, (130, 218, 172), scale=1)
        py += 34

    # Colorbar key at bottom.
    cb_y = height - 26
    draw_text(buf, width, height, left_margin, cb_y + 2, "HEAT KEY: LOW", muted, scale=1)
    bar_x = left_margin + 86
    bar_w = 180
    for i in range(bar_w):
        fill_rect(buf, width, height, bar_x + i, cb_y, 1, 10, _heat_color(i / max(1, bar_w - 1)))
    draw_rect(buf, width, height, bar_x - 1, cb_y - 1, bar_w + 2, 12, grid_col)
    draw_text(buf, width, height, bar_x + bar_w + 8, cb_y + 2, f"HIGH ({max_count} samples, log scale)", fg, scale=1)

    png = encode_png(width, height, buf)
    if path is not None:
        write_png(path, width, height, buf)
    return png


# ============================================================================
# Task 3: Reachability — text summary & reach-map PNG
# ============================================================================

REACH_COLORS: dict[str, tuple[int, int, int]] = {
    "R": (56, 198, 152),   # Reachable (single mode)
    "A": (56, 198, 152),   # Reachable by all dupes
    "P": (236, 184, 62),   # Reachable by some dupes (door/suit/split)
    "S": (48, 54, 66),     # Solid tile
    ".": (94, 44, 48),     # Empty unreachable
    "?": (16, 18, 24),     # Unexplored fog of war
}

MARKER_COLORS: dict[str, tuple[int, int, int]] = {
    "dupe": (255, 255, 255),
    "dupe_risk": (255, 72, 72),
    "bed": (92, 154, 255),
    "toilet": (92, 224, 236),
    "food": (146, 236, 98),
    "suit_checkpoint": (255, 146, 48),
}


def format_dupe_reach(data: dict) -> str:
    """Format dupe_reach result: safety verdict first, at-risk dupes, per-dupe table, unknowns."""
    lines = [data.get("summary", "No summary.")]
    at_risk = data.get("at_risk") or []
    if at_risk:
        lines.append("At risk / unverified:")
        for r in at_risk:
            issues = ", ".join(r.get("issues") or [])
            tiles = r.get("reachable_tiles")
            t_str = f" ({tiles} reachable tiles)" if tiles is not None else ""
            lines.append(f"  - {r['name']}{t_str}: {issues}")

    dupes = data.get("dupes") or []
    if dupes:
        lines.append("name|pos|place|tiles|suit|bed|toilet|food|air")
        for d in dupes:
            pos = f"{d['x']},{d['y']}" if "x" in d and "y" in d else "?"
            tiles = "unknown" if not d.get("nav_ready") else str(d.get("reachable_tiles", "?"))
            lines.append(
                f"{d['name']}|{pos}|{d.get('place') or '?'}|{tiles}|{d.get('wearing_suit') or '-'}|"
                f"{d.get('bed', 'unknown')}|{d.get('toilet', 'unknown')}|{d.get('food', 'unknown')}|{d.get('breathable_air', 'unknown')}"
            )

    for unk in data.get("unknowns") or []:
        lines.append(f"Unknown/caveat: {unk}")
    return "\n".join(lines)


def render_dupe_reach_png(data: dict, path: str | Path | None = None) -> bytes:
    """Render reachable tiles map with vital-need markers, labelled axes, key, and safety banner."""
    rmap = data.get("map") or {}
    rows_rle = rmap.get("rows") or []
    bounds = rmap.get("bounds") or {"min_x": 0, "max_x": 1, "min_y": 0, "max_y": 1}
    min_x, max_x = int(bounds["min_x"]), int(bounds["max_x"])
    min_y, max_y = int(bounds["min_y"]), int(bounds["max_y"])
    grid_w = max(1, max_x - min_x + 1)
    grid_h = max(1, max_y - min_y + 1)
    mode = rmap.get("mode", "all")

    left_margin = 52
    right_panel = 300
    top_margin = 52
    bottom_margin = 62

    scale = fit_tile_scale(grid_w, grid_h, left_margin + right_panel + 16, top_margin + bottom_margin, max_tile=10)
    map_w = grid_w * scale
    map_h = grid_h * scale
    width = max(680, left_margin + map_w + right_panel + 16)
    height = max(380, top_margin + map_h + bottom_margin)
    if width > MAX_IMAGE_SIDE:
        width = MAX_IMAGE_SIDE
    if height > MAX_IMAGE_SIDE:
        height = MAX_IMAGE_SIDE

    bg = (16, 18, 24)
    fg = (232, 236, 244)
    muted = (150, 158, 174)
    grid_col = (54, 60, 74)

    buf = make_canvas(width, height, bg)

    # Banner color reflects safety verdict.
    safe = bool(data.get("safe"))
    summary = str(data.get("summary") or "")
    if summary.startswith("UNKNOWN"):
        banner_col = (236, 184, 62)
    elif safe:
        banner_col = (84, 214, 146)
    else:
        banner_col = (242, 82, 82)

    title = f"REACHABILITY - {str(data.get('world', '?')).upper()} ({mode.upper()})"
    draw_text(buf, width, height, 14, 10, title, banner_col, scale=2)
    draw_text(buf, width, height, 14, 30, summary[:125], fg, scale=1)

    # Decode and draw reachability grid (rows run from max_y down to min_y).
    draw_rect(buf, width, height, left_margin - 1, top_margin - 1, map_w + 2, map_h + 2, grid_col)
    for row_idx, rle in enumerate(rows_rle):
        decoded = decode_rle(rle)
        py = top_margin + row_idx * scale
        for col_idx, ch in enumerate(decoded):
            if col_idx >= grid_w:
                break
            col = REACH_COLORS.get(ch, REACH_COLORS["?"])
            fill_rect(buf, width, height, left_margin + col_idx * scale, py, scale, scale, col)

    # Labelled X/Y axes.
    step_x = max(5, ((grid_w // 6) // 5 + 1) * 5)
    step_y = max(5, ((grid_h // 6) // 5 + 1) * 5)
    for gx in range((min_x // step_x) * step_x, max_x + 1, step_x):
        if gx < min_x:
            continue
        px = left_margin + (gx - min_x) * scale
        draw_line(buf, width, height, px, top_margin + map_h, px, top_margin + map_h + 3, muted)
        lbl = str(gx)
        draw_text(buf, width, height, px - measure_text(lbl, 1)[0] // 2, top_margin + map_h + 6, lbl, muted, scale=1)
    for gy in range((min_y // step_y) * step_y, max_y + 1, step_y):
        if gy < min_y:
            continue
        py = top_margin + (max_y - gy) * scale
        draw_line(buf, width, height, left_margin - 4, py, left_margin - 1, py, muted)
        lbl = str(gy)
        draw_text(buf, width, height, left_margin - measure_text(lbl, 1)[0] - 6, py - 3, lbl, muted, scale=1)
    draw_text(buf, width, height, left_margin + map_w // 2 - 20, top_margin + map_h + 18, "X (TILES)", muted, scale=1)
    draw_text(buf, width, height, 6, top_margin - 12, "Y", muted, scale=1)

    # Draw markers (facilities first, then dupes on top).
    at_risk_names = {r.get("name") for r in (data.get("at_risk") or [])}
    markers = rmap.get("markers") or []
    for m in markers:
        kind = m.get("kind")
        if kind == "dupe":
            continue
        mx, my = int(m["x"]), int(m["y"])
        if mx < min_x or mx > max_x or my < min_y or my > max_y:
            continue
        px = left_margin + (mx - min_x) * scale + scale // 2
        py = top_margin + (max_y - my) * scale + scale // 2
        col = MARKER_COLORS.get(kind, (220, 220, 220))
        r = max(2, scale // 2)
        fill_rect(buf, width, height, px - r, py - r, r * 2, r * 2, col)

    for m in markers:
        if m.get("kind") != "dupe":
            continue
        mx, my = int(m["x"]), int(m["y"])
        if mx < min_x or mx > max_x or my < min_y or my > max_y:
            continue
        label = str(m.get("label") or "")
        risky = label in at_risk_names
        px = left_margin + (mx - min_x) * scale + scale // 2
        py = top_margin + (max_y - my) * scale + scale // 2
        col = MARKER_COLORS["dupe_risk"] if risky else MARKER_COLORS["dupe"]
        r = max(3, scale // 2 + 1)
        draw_rect(buf, width, height, px - r, py - r, r * 2 + 1, r * 2 + 1, (16, 18, 24), thickness=1)
        fill_rect(buf, width, height, px - r + 1, py - r + 1, r * 2 - 1, r * 2 - 1, col)
        if label:
            short = label[:8]
            tx = min(left_margin + map_w - measure_text(short, 1)[0] - 2, max(left_margin + 2, px + r + 3))
            ty = max(top_margin + 2, py - 4)
            fill_rect(buf, width, height, tx - 1, ty - 1, measure_text(short, 1)[0] + 2, 9, (16, 18, 24))
            draw_text(buf, width, height, tx, ty, short, col, scale=1)

    # Right side panel: per-dupe vital checks.
    panel_x = left_margin + map_w + 16
    draw_text(buf, width, height, panel_x, top_margin, "VITAL NEEDS (BED/TOIL/FOOD/AIR)", (200, 212, 232), scale=1)
    py = top_margin + 16
    for d in (data.get("dupes") or [])[:14]:
        if py + 22 > height - bottom_margin:
            break
        risky = d["name"] in at_risk_names
        ncol = (255, 110, 110) if risky else fg
        tiles_s = "?" if not d.get("nav_ready") else str(d.get("reachable_tiles", 0))
        draw_text(buf, width, height, panel_x, py, f"{d['name'][:14]} ({tiles_s}t)", ncol, scale=1)
        needs = f"  B:{d.get('bed','?')[:6]} T:{d.get('toilet','?')[:6]} F:{d.get('food','?')[:6]} A:{d.get('breathable_air','?')[:6]}"
        draw_text(buf, width, height, panel_x, py + 10, needs[:46], muted if not risky else (255, 180, 120), scale=1)
        py += 24

    # Bottom key / legend.
    leg_y = height - 42
    draw_line(buf, width, height, 14, leg_y - 5, width - 14, leg_y - 5, grid_col)
    tiles_key = (
        [("R", "Reachable"), ("S", "Solid"), (".", "Unreachable"), ("?", "Unexplored")]
        if mode == "single"
        else [("A", "All dupes"), ("P", "Some (door/suit)"), ("S", "Solid"), (".", "Unreachable"), ("?", "Unexplored")]
    )
    lx = 14
    for code, label in tiles_key:
        fill_rect(buf, width, height, lx, leg_y, 10, 10, REACH_COLORS[code])
        draw_text(buf, width, height, lx + 14, leg_y + 1, label, fg, scale=1)
        lx += 14 + measure_text(label, 1)[0] + 14

    leg_y2 = leg_y + 18
    lx = 14
    for mk, label in [
        ("dupe", "Dupe OK"),
        ("dupe_risk", "Dupe AT RISK"),
        ("bed", "Bed"),
        ("toilet", "Toilet"),
        ("food", "Food"),
        ("suit_checkpoint", "Suit checkpoint"),
    ]:
        fill_rect(buf, width, height, lx, leg_y2, 8, 8, MARKER_COLORS[mk])
        draw_text(buf, width, height, lx + 12, leg_y2 + 1, label, fg, scale=1)
        lx += 12 + measure_text(label, 1)[0] + 14

    png = encode_png(width, height, buf)
    if path is not None:
        write_png(path, width, height, buf)
    return png
