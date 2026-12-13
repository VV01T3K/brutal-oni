#!/usr/bin/env python3
"""Summarize BrutalOni.BenchMod JSONL runs (bench-windows.ps1 / bench-moono.sh output).

Steady-state rows are the same as the bench scripts use: not paused and more than 5 frames.
Runs named NAME-<n> are grouped as NAME (e.g. final6x-1..3 -> final6x).

  python scripts/summarize-bench.py DIR [--csv-runs FILE] [--csv-groups FILE] [--exclude NAME ...]
"""
import argparse, csv, glob, json, os, re, statistics, sys

METRICS = [
    ("effective_speed_x", "eff_speed_x"),
    ("fps", "fps"),
    ("frame_ms_avg", "frame_ms_avg"),
    ("frame_ms_p50", "frame_ms_p50"),
    ("frame_ms_p95", "frame_ms_p95"),
    ("frame_ms_p99", "frame_ms_p99"),
    ("sim_every_tick_ms_avg", "sim_every_tick_ms"),
    ("step_the_sim_ms_avg", "step_the_sim_ms"),
    ("unsafe_sim_200ms_avg", "unsafe_sim_200ms_ms"),
    ("brains_ms_avg", "brain_scheduler_ms"),
]


def load(path):
    rows = []
    for line in open(path, encoding="utf-8-sig"):
        line = line.strip().lstrip("﻿")
        if line:
            try:
                rows.append(json.loads(line))
            except json.JSONDecodeError:
                pass
    return [r for r in rows if not r.get("paused") and r.get("frames", 0) > 5], rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("dir")
    ap.add_argument("--csv-runs")
    ap.add_argument("--csv-groups")
    ap.add_argument("--exclude", nargs="*", default=[], help="run names left out of group means")
    a = ap.parse_args()

    runs = []
    for f in sorted(glob.glob(os.path.join(a.dir, "*.jsonl"))):
        name = os.path.basename(f)[:-6]
        steady, rows = load(f)
        if not steady:
            print(f"{name}: no steady-state rows ({len(rows)} rows)", file=sys.stderr)
            continue
        r = {"run": name, "group": re.sub(r"-\d+$", "", name), "windows": len(steady),
             "cycle_start": steady[0].get("cycle"), "cycle_end": steady[-1].get("cycle"),
             "speed_setting": steady[0].get("speed_setting"), "runtime": steady[0].get("runtime")}
        for key, col in METRICS:
            vals = [x[key] for x in steady if key in x]
            r[col] = round(statistics.mean(vals), 3) if vals else None
        runs.append(r)

    cols = [c for _, c in METRICS]
    groups = {}
    for r in runs:
        if r["run"] not in a.exclude:
            groups.setdefault(r["group"], []).append(r)
    grows = []
    for g, rs in groups.items():
        gr = {"group": g, "n": len(rs)}
        for c in cols:
            vals = [x[c] for x in rs if x[c] is not None]
            gr[c] = round(statistics.mean(vals), 3) if vals else None
            gr[c + "_sd"] = round(statistics.stdev(vals), 3) if len(vals) > 1 else None
        grows.append(gr)

    short = ["eff_speed_x", "fps", "frame_ms_p95", "sim_every_tick_ms", "step_the_sim_ms", "brain_scheduler_ms"]
    print(f"{'run':18} {'win':>3} " + " ".join(f"{c[:12]:>12}" for c in short))
    for r in runs:
        mark = " (excluded)" if r["run"] in a.exclude else ""
        print(f"{r['run']:18} {r['windows']:>3} " + " ".join(f"{r[c]:12.2f}" for c in short) + mark)
    print(f"\n{'group':18} {'n':>3} " + " ".join(f"{c[:12]:>12}" for c in short))
    for g in grows:
        print(f"{g['group']:18} {g['n']:>3} " + " ".join(f"{g[c]:12.2f}" for c in short))

    if a.csv_runs:
        with open(a.csv_runs, "w", newline="", encoding="utf-8") as fh:
            w = csv.DictWriter(fh, fieldnames=list(runs[0].keys()) + ["excluded_from_group_mean"])
            w.writeheader()
            for r in runs:
                w.writerow(r | {"excluded_from_group_mean": r["run"] in a.exclude})
    if a.csv_groups:
        with open(a.csv_groups, "w", newline="", encoding="utf-8") as fh:
            w = csv.DictWriter(fh, fieldnames=list(grows[0].keys()))
            w.writeheader()
            w.writerows(grows)


if __name__ == "__main__":
    main()
