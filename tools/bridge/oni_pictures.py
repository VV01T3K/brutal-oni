"""Turns the answers of some reads into a picture plus a short text that explains it."""
import collections
import re

import oni_change
import oni_chart
import oni_dupes
import oni_image
import oni_plan
import oni_starmap
from bridge_errors import BridgeError

CHANGE_LAYERS = ("temperature", "oxygen", "light", "radiation", "decor")
MAX_HISTORIES = 12
MAX_SPOTS = 100
_histories = collections.OrderedDict()


def _layer(data, args, client):
    remember(data)
    png, text, _ = oni_image.render_layer(data)
    if args.get("at") is not None:
        text += "\n" + _values_at(data, args["at"])
    return text, png


def _values_at(data, at):
    """The exact values of the asked tiles, since a colour only gives a rough one."""
    spots = re.findall(r"(-?\d+)\s*,\s*(-?\d+)", str(at))
    if not spots:
        raise BridgeError("'at' must be tiles such as '100,170 60,95'.")
    layer = oni_image.decode_layer(data)
    names = {entry[0]: entry[1] for entry in layer["palette"]}
    found = []
    for x, y in ((int(a), int(b)) for a, b in spots[:MAX_SPOTS]):
        row, col = layer["y"] + layer["h"] - 1 - y, x - layer["x"]
        if not (0 <= row < layer["h"] and 0 <= col < layer["w"]):
            found.append(f"({x},{y})=outside")
            continue
        value = layer["rows"][row][col]
        if layer["layer"] == "materials":
            value = names.get(value)
        found.append(f"({x},{y})=" + ("none" if value is None else value if isinstance(value, str) else f"{value:g}{layer['unit']}"))
    return "at: " + ", ".join(found)


def _plan(data, args, client):
    png, text, _ = oni_plan.render_plan(data)
    return text, png


def _starmap(data, args, client):
    world = {"world": args["world"]} if args.get("world") is not None else {}
    full = client.read("starmap", {**world, "hexes": True})
    rockets = client.read("rockets", {})
    width, height, pixels = oni_starmap.render_starmap(_star_places(full), [_star_rocket(r) for r in _rows(rockets)])
    return None, oni_starmap.encode_png(width, height, pixels)


def _rows(value):
    """The items of a list answer, whether it came as a list, in 'list', or as a table."""
    if isinstance(value, dict) and "rows" in value:
        return [dict(zip(value["cols"], row)) for row in value["rows"]]
    if isinstance(value, dict):
        return _rows(value.get("list", []))
    return value


def _hex(text):
    """{'q': .., 'r': ..} of a text that starts with a hex such as '3,-1 (Oozela)', or None."""
    match = re.match(r"(-?\d+),(-?\d+)", str(text or ""))
    return {"q": int(match[1]), "r": int(match[2])} if match else None


def _star_places(data):
    seen, _, total = str(data.get("revealed", "0/0")).partition("/")
    places = []
    for place in _rows(data["places"]):
        kind = place.get("kind") or "POI"
        places.append({**place, **_hex(place["hex"]), "kind": kind.split(" ")[0], "undiscovered": "undiscovered" in kind,
                       "harvestable_kg_now": place.get("harvest_kg")})
    return {"distances_from": data.get("from"), "revealed_hexes": int(seen), "total_hexes": int(total), "revealed": data.get("hexes"), "places": places}


def _star_rocket(rocket):
    return {**rocket, "at": _hex(rocket.get("at")), "destination": _hex(rocket.get("destination")), "range_hexes_now": rocket.get("range")}


def _history(data, args, client):
    metrics = [m.strip() for m in str(args.get("metrics") or "").split(",") if m.strip()] or None
    panels = oni_chart.panels_from_history(data, metrics=metrics, world=args.get("world"))
    if not panels:
        return "Nothing to draw: the game keeps no such history (pass picture:false for the raw numbers).", None
    png, _, _ = oni_chart.render_chart(panels, title=f"Colony history, cycle {data.get('cycle')}")
    lines = [data.get("summary", ""), "series (unit): first -> last, lowest..highest"]
    for panel in panels:
        for series in panel["series"]:
            values = [p[1] for p in series["points"]]
            span = f"cycle {series['points'][0][0]:g}..{series['points'][-1][0]:g}"
            lines.append(f"{panel['title']}, {series['label']} ({panel['unit']}): {values[0]:g} -> {values[-1]:g}, {min(values):g}..{max(values):g}, {span}")
    return "\n".join(lines), png


# read: (keys the answer must have, drawing function, drawn unless picture:false)
PICTURES = {
    "layer": (("mask_z",), _layer, True),
    "plan": (("buildings", "tiles"), _plan, True),
    "history": (("daily", "worlds"), _history, True),
    "starmap": (("places",), _starmap, False),
    "dupe_time": (("dupes",), lambda d, a, c: (oni_dupes.format_dupe_time(d), oni_dupes.render_dupe_time_png(d)), False),
    "dupe_walking": (("stretches",), lambda d, a, c: (oni_dupes.format_dupe_walking(d), oni_dupes.render_dupe_walking_png(d)), True),
    "dupe_reach": (("dupes", "map"), lambda d, a, c: (oni_dupes.format_dupe_reach(d), oni_dupes.render_dupe_reach_png(d)), True),
}


def draw(read, data, args, client):
    """(text or None, png or None); None when this answer has no picture."""
    if read not in PICTURES:
        return None
    keys, function, default = PICTURES[read]
    if not args.get("picture", default) or not isinstance(data, dict) or not all(key in data for key in keys):
        return None
    return function(data, args, client)


def words(read, data):
    """The short text of a read whose raw answer is long, or None."""
    form = {"dupe_time": oni_dupes.format_dupe_time, "dupe_walking": oni_dupes.format_dupe_walking, "dupe_reach": oni_dupes.format_dupe_reach}.get(read)
    return form(data) if form and isinstance(data, dict) and "summary" in data else None


def remember(data):
    """Keeps a drawn layer, so that a later 'change' can compare against it. Returns its history, or None."""
    if data["layer"] not in CHANGE_LAYERS or "time_s" not in data:
        return None
    layer = oni_image.decode_layer(data)
    key = (data["colony_id"], data["world"], layer["layer"], layer["x"], layer["y"], layer["w"], layer["h"])
    history = _histories.pop(key, None)
    times = [s.time_s for s in history.snapshots()] if history else []
    if times and data["time_s"] < times[-1]:
        history, times = None, []  # An older save was loaded.
    if history is None:
        history = oni_change.GridHistory(layer["w"], layer["h"], x=layer["x"], y=layer["y"])
    if not times or data["time_s"] > times[-1]:
        history.add(data["time_s"], layer["rows"])
    _histories[key] = history
    while len(_histories) > MAX_HISTORIES:
        _histories.popitem(last=False)
    return history


def change(args, client):
    """What changed in a layer since the earlier looks at the same area in this session: (text, png or None)."""
    layer = args.get("layer", "temperature")
    if layer not in CHANGE_LAYERS:
        raise BridgeError(f"'layer' must be one of: {', '.join(CHANGE_LAYERS)}.")
    limit = args.get("limit")
    if limit is not None and (isinstance(limit, bool) or not isinstance(limit, (int, float))):
        raise BridgeError("'limit' must be a number: the value to estimate the time to.")
    data = client.read("layer", {**{k: v for k, v in args.items() if k in ("world", "x", "y", "width", "height")}, "layer": layer})
    history = remember(data)
    if history is None:
        raise BridgeError("This version of the mod does not report the game time; update it.")
    if len(history) < 2:
        return f"First look at {layer} here saved at {data['time_s']:.0f} s of game time. Ask again once the game has run for a while (600 s is one cycle).", None
    unit = {"oxygen": "kg"}.get(layer, data.get("unit", ""))
    result = oni_change.analyze_change(history.snapshots(), x=history.x, y=history.y, unit=unit, label=layer, limit=limit)
    return result.text, result.png
