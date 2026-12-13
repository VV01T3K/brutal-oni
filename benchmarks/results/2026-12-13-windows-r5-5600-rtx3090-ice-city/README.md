# Windows megabase benchmark & heavy-colony PGO A/B — `ice-city.sav` on Ryzen 5 5600 + RTX 3090 (2026-12-13)

Follow-up to [`2026-12-13-windows-r5-5600-rtx3090`](../2026-12-13-windows-r5-5600-rtx3090/README.md) (light colony):
the same isolated, Steam-detached method on the megabase `ice-city.sav`, plus a Windows PGO build trained on it.

## TL;DR

- **10× is close but not locked:** brutal-oni 10× averages **9.93× ± 0.04** over 6 plain-build runs
  (per-5 s windows 9.55–10.07×) at **~45 FPS** (p95 ~33 ms). 6× is locked at **5.99× / 79 FPS**.
- **At 3× vs vanilla:** **+19% FPS** (103 vs 86), **−13% p95**, **−22% `SimEveryTick`**, **−26% `BrainScheduler`**;
  `StepTheSim` only −5% (2.67 vs 2.81 ms, within run-to-run spread).
- **Heavy-colony PGO does not help on Windows:** tied with plain within noise at 6× and 10×, marginally worse on every
  mean → **plain `-C target-cpu=native` build kept** (same conclusion as the light-colony A/B).
- **Correctness:** OPT-0018 shadow verify **66,740 checks / 0 divergences**; **0 exception lines** in all 27 logs.
- **Isolation:** real `Documents\Klei\OxygenNotIncluded` hashed (SHA-256) before and after: 2,556 files, **0 changes**.
  First run's log: *"Steam not started or waited for (--native-override steam_api64)"*.

## Setup

- Machine, OS, toolchain: as in the [light-colony set](../2026-12-13-windows-r5-5600-rtx3090/README.md); exact versions and
  SHA-256 of every binary in [`environment.json`](environment.json).
- **Save** (not committed; kept in git-ignored `benchmarks/raw/`): `ice-city.sav`, save v7.39, cycle 1126, 21 dupes,
  161 critters, `dlc2::clusters/CeresSpacedOutCluster` with Spaced Out + DLC2/3/4. SHA-256 in `environment.json`.
- **Runner:** [`scripts/bench-windows.ps1`](../../../scripts/bench-windows.ps1) only (window kept behind other windows);
  `BRUTAL_ONI_AUTO_SPEED=2`, warmup 5 s, 20 s measured in 5 s windows, 1280×720, `--vsync-count 0`. Exact args/env per
  run in [`launch/`](launch/).
- **Configs:** `ice-vanilla` (stock `SimDLL.dll`, BenchMod only) · `ice-final3x` (+ native `SimDLL.dll` + `BrutalOni.Perf`
  + OPT-0024 tweaks) · `ice-final6x` / `ice-final10x` (+ `BrutalOni.TurboSpeed` 6 / 10). 3 interleaved rounds.

## Results — megabase matrix (n = 3 each, mean ± SD)

| Config | Eff. speed | FPS | p95 ms | p99 ms | SimEveryTick ms/frame | StepTheSim ms/step | UnsafeSim200ms ms/step | BrainScheduler ms/frame |
|---|---|---|---|---|---|---|---|---|
| Vanilla 3× | 2.98 ± 0.01 | 86.5 ± 7.9 | 15.75 ± 1.76 | 18.95 | 1.87 ± 0.30 | 2.81 ± 0.16 | 3.23 | 1.20 ± 0.05 |
| brutal-oni 3× | 2.98 ± 0.00 | **103.0 ± 1.9** | **13.75 ± 0.56** | 17.43 | **1.45 ± 0.06** | 2.67 ± 0.09 | 3.10 | **0.89 ± 0.01** |
| brutal-oni 6× | **5.99 ± 0.01** | 79.5 ± 3.7 | 17.52 ± 1.67 | 27.83 | 3.46 ± 0.40 | 2.82 ± 0.24 | 3.27 | 1.16 ± 0.03 |
| brutal-oni 10× | 9.92 ± 0.06 | 45.0 ± 3.9 | 36.12 ± 4.68 | 43.32 | 10.50 ± 1.57 | 3.94 ± 0.39 | 4.39 | 2.10 ± 0.07 |
| 6× + `SHADOW_VERIFY=1` (n=1) | 5.99 | 82.9 | 16.56 | 20.17 | 3.12 | 2.58 | 3.05 | 1.11 |

**Does it hit locked 10.00×?** No — close. Across the 6 plain-build 10× runs (matrix + A/B) the mean is **9.93×**; 10 of
24 five-second windows are ≥ 9.99×, the rest are 9.79–9.99× (one 9.55×). No frames hit the TurboSpeed cap
(`capped_frames = 0` in all 24 windows), so the shortfall comes from slow frames (p99 ~43 ms) rather than a hard limit. 6× is fully locked.

### Notes

- **The stock Windows `SimDLL.dll` is far faster than the stock Linux one:** 2.81 ms/step here vs **25.02 ms/step** for
  stock `libSimDLL.so` on the i5-13500H Linux machine (`docs/optimization-ledger.md`, OPT-0001). On Windows the native
  Rust SimDLL's 3× advantage is therefore small (−5% `StepTheSim`); the 3× gains come mostly from `BrutalOni.Perf` +
  OPT-0024 on the managed side (`SimEveryTick` −22%, `BrainScheduler` −26%).
- `StepTheSim` stays ~2.7–2.8 ms/step from 3× to 6× and rises to ~3.9 ms/step at 10× (more sim steps per frame competing
  with the main thread).
- vs the Linux ledger for the same save (OPT-0033..0035, Iris Xe): 6× 45.5 → **79.5 FPS**, 10× 9.946× @ 20.0 FPS →
  **9.92× @ 45.0 FPS** here. Different CPU, GPU and OS, so only indicative.

## Heavy-colony Windows PGO A/B (n = 3 each, interleaved plain/PGO)

- **Training:** instrumented `SimDLL.dll` (`-C target-cpu=native -C profile-generate`, `--features d3-rayon,pgo-flush`) run
  through `bench-windows.ps1` on `ice-city.sav` 30 s @ 6× and `Lumas Shadow` 20 s @ 6× with `LLVM_PROFILE_FILE` set
  (`pgo-ice-train-*`; instrumented, **not** performance data — ice-city fell to 3.2× under instrumentation).
- **Merge:** `llvm-profdata merge` (LLVM 23.1.5) of 2 `.profraw` → 3,851 functions ([`pgo/merged-profdata-summary.txt`](pgo/merged-profdata-summary.txt)).
- **Rebuild:** `-C target-cpu=native -C profile-use=… -C llvm-args=-pgo-warn-missing-function=false`, `--features d3-rayon`.
  **0 hot-function hash mismatches**; the only mismatch is `SIM_Shutdown` (6 counts discarded), expected because
  `pgo-flush` adds a flush call there in the training build only ([`pgo/build-profile-use.txt`](pgo/build-profile-use.txt)).

| ice-city | Eff. speed | FPS | p95 ms | SimEveryTick | StepTheSim | BrainScheduler |
|---|---|---|---|---|---|---|
| plain 6× | 5.99 ± 0.00 | **78.3 ± 1.6** | **17.45 ± 0.02** | **3.41 ± 0.13** | **2.72 ± 0.06** | 1.18 ± 0.04 |
| PGO 6× | 5.98 ± 0.01 | 77.5 ± 1.3 | 17.75 ± 0.58 | 3.51 ± 0.07 | 2.78 ± 0.10 | 1.19 ± 0.01 |
| plain 10× | 9.94 ± 0.02 | **46.2 ± 2.9** | **32.26 ± 0.71** | **9.90 ± 0.89** | **3.80 ± 0.21** | 2.09 ± 0.04 |
| PGO 10× | 9.93 ± 0.02 | 45.6 ± 5.0 | 33.81 ± 5.16 | 10.20 ± 1.75 | 3.89 ± 0.50 | 2.13 ± 0.06 |

**Conclusion:** PGO is within noise of plain at both speeds and marginally behind on every mean, with higher variance at
10×. It does **not** clearly beat plain → **plain build kept** (`target-pgo-use\release\SimDLL.dll`, used by
`play-moono.ps1`). Combined with the light-colony A/B, Windows PGO on this CPU gives no measurable benefit.

## Files

| Path | Contents |
|---|---|
| `runs.csv` / `groups.csv` | Per-run means / per-config means and SDs of every BenchMod metric |
| `checks.csv` | Exception lines + OPT-0018 counters per run (all 0 exceptions, 0 divergences) |
| `environment.json` | Machine, toolchain, commits, SHA-256 of save, plain + PGO `SimDLL.dll`, merged profile, stub, patch |
| `jsonl/` | Raw BenchMod output (5 s windows incl. dupes, critters, mass, temperature) |
| `logs/`, `launch/` | Full Moono logs; exact command line + env per run |
| `pgo/` | PGO profile summary and the `profile-use` build log |

Paths rewritten from the user's profile folder to `%USERPROFILE%`. The save and per-run homes stay in git-ignored
`benchmarks/raw/`. Unit tests were not re-run (SimDLL source unchanged since the
[light-colony set](../2026-12-13-windows-r5-5600-rtx3090/tests/), 369/369).

Re-summarize: `python scripts/summarize-bench.py benchmarks/results/2026-12-13-windows-r5-5600-rtx3090-ice-city/jsonl`
