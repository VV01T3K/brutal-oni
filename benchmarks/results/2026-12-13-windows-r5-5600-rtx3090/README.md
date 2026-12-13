# Windows validation & benchmark — Ryzen 5 5600 + RTX 3090 (2026-12-13)

First Windows run of the full brutal-oni stack: fresh-machine setup via `scripts/setup-windows.ps1`, unit tests,
and an isolated, Steam-detached benchmark of vanilla Moono vs. the brutal-oni final stack at 3×, 6× and 10×,
plus an OPT-0018 shadow-verification run and a Windows PGO A/B.

## TL;DR

- **brutal-oni 10× Turbo holds 9.87× effective speed at ~106 FPS** (p95 12.2 ms) on this save; vanilla tops out at 3×.
- At 3× (where vanilla is already at full speed on this light colony) the stack gives **+12% FPS, −12% p95,
  −18% `StepTheSim`, −17% `SimEveryTick`, −15% `BrainScheduler`**.
- **OPT-0018 shadow verify: `divergences=0`** over 15,301 shadow-checked calls; **0 exception lines** in all 30 run logs.
- **Rust unit tests: 369/369 pass** (c2_physics 209, c_simulation 136, d3_rayon 24). All 3 C# mods build with 0 warnings / 0 errors.
- **Windows PGO: no gain** (equal at 6×, slightly worse at 10×) → keep the plain `-C target-cpu=native` build.

## Machine & software

See [`environment.json`](environment.json) for exact versions and SHA-256s of every binary used.

| | |
|---|---|
| CPU | AMD Ryzen 5 5600 (6C/12T, Zen 3) |
| GPU | NVIDIA GeForce RTX 3090 (driver 32.0.16.2147) |
| RAM | 16 GB (2× DDR4-3600) |
| OS | Windows 11 Home 10.0.26300, High Performance power plan, single 1920×1080 display |
| Game | Oxygen Not Included `U60-766861` (Steam) |
| Moono | v2026.12.10.01 (`ff49217`), SHA-256-verified release |
| SimDLL | ONI-SimDLL_Rust RC-4.4 `1f22299` + `patches/simdll-rust-rc44-opt0006-0035.patch`, `--features d3-rayon`, `-C target-cpu=native` |
| Toolchain | rustc 1.100.1, MSVC 14.44 + Win SDK 10.0.26100, .NET SDK 10.0.401 |

## Save

`Lumas Shadow` (player save, **not committed**): save v7.36, cycle 338, 9 dupes, 212 critters,
`dlc4::clusters/PrehistoricSpacedOutCluster` with Spaced Out + DLC2/3/4. A light colony — vanilla already reaches
its 3× cap, so this save measures turbo headroom and per-frame cost rather than a 3× speed gap.

## Method

- Runner: [`scripts/bench-windows.ps1`](../../../scripts/bench-windows.ps1) (exact args/env per run in [`launch/`](launch/)).
- **Isolation:** save copied into a per-run Moono `--run-home` (Documents/AppData/LocalLow redirected). The real
  `Documents\Klei\OxygenNotIncluded` was snapshotted before and compared after: 2,550 files, **0 differences**.
- **Steam-detached:** Moono's offline `steam_api64.dll` stub (`tools/SteamStub/gen.py --dlc` at the release tag) via
  `--native-override steam_api64=…`; `SteamAppId`/`SteamGameId` unset; `ONI_HOST_NO_DIALOG=1`. Log confirms
  *"Steam not started or waited for"*.
- **Harness:** `BrutalOni.BenchMod`, `BRUTAL_ONI_AUTO_SPEED=2` (3× setting), warmup 5 s, 20 s measured in 5 s windows,
  auto-quit; `--vsync-count 0 --frame-stats --no-focus`, 1280×720 windowed, audio muted.
- **Configs:**
  - `vanilla` — Moono, stock `SimDLL.dll`, BenchMod only.
  - `final3x` — + native `SimDLL.dll` + `BrutalOni.Perf` + OPT-0024 tweaks
    (`--game-tweak all fetch-by-cell -off-screen-conveyors off-world-fallers critter-needs-first -brain-rate -low-fps-timing`).
  - `final6x` / `final10x` — + `BrutalOni.TurboSpeed` (`BRUTAL_ONI_TURBO_SPEED=6` / `10`).
- **Interleaved:** 3 rounds of vanilla → final3x → final6x → final10x back-to-back, so drift hits all configs equally.
- Steady-state = windows not paused with > 5 frames. Values are per-run means of 5 s windows; tables show mean ± SD over runs.

## Results — main matrix (n = 3 each)

| Config | Eff. speed | FPS | p95 ms | p99 ms | SimEveryTick ms/frame | StepTheSim ms/step | UnsafeSim200ms ms/step | BrainScheduler ms/frame |
|---|---|---|---|---|---|---|---|---|
| Vanilla 3× | 2.96 ± 0.01 | 144 ± 18 | 9.30 ± 1.08 | 11.71 | 0.58 ± 0.10 | 1.01 ± 0.04 | 1.37 | 0.66 ± 0.12 |
| brutal-oni 3× | 2.97 ± 0.00 | **162 ± 22** | **8.17 ± 1.50** | 10.18 | **0.48 ± 0.10** | **0.83 ± 0.04** | 1.28 | **0.56 ± 0.07** |
| brutal-oni 6× | 5.97 ± 0.01 | 135 ± 9 | 10.24 ± 0.42 | 14.84 | 0.96 ± 0.07 | 0.89 ± 0.08 | 1.19 | 0.96 ± 0.04 |
| brutal-oni 10× | **9.87 ± 0.00** | 106 ± 3 | 12.24 ± 0.81 | 17.73 | 1.76 ± 0.17 | 0.84 ± 0.14 | 1.11 | 1.61 ± 0.04 |
| 6× + `SHADOW_VERIFY=1` (n=1) | 5.99 | 140 | 9.52 | 11.95 | 0.88 | 0.84 | 1.13 | 0.94 |

Notes:
- Not directly comparable with the Linux `lumas-shadow-cycle-341.sav` numbers in `docs/optimization-ledger.md`
  (e.g. 75 FPS @ 6×, 83.6 FPS @ 3×): those ran on the same ONI `U60-766861` build (with Moono `origin/master`
  `751dc92d`), on an Intel i5-13500H with Intel Iris Xe integrated graphics, so they were GPU-bound at a much lower
  frame rate than the RTX 3090 here.
- FPS varies a lot run-to-run (±18–22 at 3×) with a desktop in use; the sim timings are much tighter.
- `SimEveryTick` and `BrainScheduler` are per *frame*, so they scale with turbo speed (more sim per frame);
  `StepTheSim` is per 200 ms sim step and stays flat (~0.84 ms) from 3× to 10× — the native SimDLL has headroom.

## Windows PGO A/B (n = 3 each, interleaved plain/PGO)

Instrumented build (`-C profile-generate`, `--features d3-rayon,pgo-flush`), trained on this save for 60 s at 6× and
30 s at 10× (`pgo-train-*` runs; those numbers are instrumented and **not** performance data), merged with
`llvm-profdata` 23.1.5, rebuilt with `-C profile-use` (`--features d3-rayon`).

| Config | Eff. speed | FPS | p95 ms | SimEveryTick | StepTheSim | BrainScheduler |
|---|---|---|---|---|---|---|
| plain 6× | 5.99 | **146 ± 7** | **9.50** | **0.84** | 0.83 | **0.91** |
| PGO 6× | 5.97 | 131 ± 5 | 10.59 | 0.98 | 0.85 | 1.00 |
| plain 10× | 9.87 | **106 ± 4** | **12.24** | **1.74** | **0.78** | 1.65 |
| PGO 10× (n=2*) | 9.88 | 103 ± 2 | 14.04 | 1.95 | 0.94 | 1.62 |

\* `ab-pgo10x-2` (StepTheSim 2.62 ms, 72 FPS) is a clear outlier — most likely desktop activity during the run —
and is excluded from the group mean (kept in `runs.csv`). Including it makes PGO look worse still.

**Conclusion:** PGO is within noise at 6× and slightly worse at 10×. Likely cause: this light save gives a narrow
training profile. The PGO DLL was not adopted; retry with a heavier colony before drawing a general conclusion.

## Other runs

| Run | What | Result |
|---|---|---|
| `behind6x` | First "window behind" version (30 ms poll) | 5.99×, 140 FPS — no throttling when covered, but the window still flashed on top briefly |
| `behind6x-hook` | WinEvent-hook version (10 s) — the committed default | 5.98×, 134 FPS; no visible flash (confirmed by user) |
| `headless-6x` | `--headless` smoke test (10 s) | 6.00×; FPS pinned at ~60 by design (no rendering) — sim metrics only |
| `pgo-train-6x/10x` | Instrumented PGO training | Not performance data (instrumentation overhead: 10× fell to 7.3×) |

## Correctness checks

- [`checks.csv`](checks.csv): exception lines and the OPT-0018 summary line for every run. All runs: 0 exception
  lines, `divergences=0`. Normal runs skip 99.4–99.8% of `RequireInputs` calls; the shadow run checked 15,301 of them
  against vanilla with **0 divergences**.
- [`tests/`](tests/): full `cargo test --features d3-rayon --lib <module>:: -- --test-threads=1` output.

## Files

| Path | Contents |
|---|---|
| `runs.csv` | Per-run means of every metric (+ cycle range, window count, excluded flag) |
| `groups.csv` | Per-config means and SDs (outlier excluded) |
| `checks.csv` | Exceptions + OPT-0018 counters per run |
| `environment.json` | Hardware, OS, toolchain versions, commits, SHA-256 of SimDLL/stub/patch |
| `jsonl/` | Raw BenchMod output (one JSON object per 5 s window, incl. dupes/critters/mass/temperature) |
| `logs/` | Full Moono player logs |
| `launch/` | Exact command line and environment per run |
| `tests/` | Rust unit-test output |

Paths in logs and launch files are rewritten from the user's profile folder to `%USERPROFILE%`. The save itself and
per-run home folders (which contain save copies) stay in the git-ignored `benchmarks/raw/`.

Re-summarize: `python scripts/summarize-bench.py benchmarks/results/2026-12-13-windows-r5-5600-rtx3090/jsonl --exclude ab-pgo10x-2`
