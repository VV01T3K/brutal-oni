# Moono upgrade on Linux, December 18

ONI reported U60-766861-SCRPAN. All 13 [method fingerprints](../../../docs/u60-patch-manifest.json) matched. The local Moono builds used the same no-sky patch and the same patched SimDLL Rust RC-4.4 binary (OPT-0035, PGO v6, SHA-256 `c8b82b0da8073c0d14f5b741a2feb2e43fa2014147d3f318e02bf7baf548b249`). The GPU was an Intel Iris Xe and the CPU was an i5-13500H.

## Patch compatibility

The archived 764025 atlas and the rebuilt 766861 atlas have 303 different normalized method bodies among matching signatures. The [29 game methods patched by the three loaded BrutalOni mods](targets.csv) have identical signatures and normalized IL hashes in both indexes. The original verifier already contained the current assembly SHA-256, but its label still said 764025. The updated label matches the runtime build log. Binary checks cover direct patch targets, not the behavior of every method they call.

## Matched runs at 6×

| Colony | Resolution | Dec 12 FPS | Dec 17 FPS | Change | Effective speed, Dec 17 |
|---|---|---:|---:|---:|---:|
| Ice City | 720p | 37.49 | 31.21 | -16.8% | 5.805× |
| Lumas Shadow | 720p | 71.40 | 69.74 | -2.3% | 5.999× |
| Ice City | 1440p | 15.04 | 16.74 | +11.3% | 6.006× |
| Lumas Shadow | 1440p | 23.43 | 24.83 | +6.0% | 6.004× |

The second 720p Ice City run fell from 40.90 to 17.49 FPS over its last two windows. A [45-second follow-up](dec18-soak-ice.jsonl) averaged **41.04 FPS at 6.001×** and never fell below 37.74 FPS in a five-second window. The [CPU temperature and throttle counters](temperature.csv) were recorded only in this follow-up. The cause of the earlier slowdown is unresolved.

The previous December 13 best runs were 45.53 FPS on Ice City and 75.03 on Lumas at 720p. Compare the paired runs above to assess this update under the same conditions.

Keep both throttles enabled. In the first Ice City 720p run the updated player delivered 41.12 FPS. Without room debounce it delivered 34.60 FPS, and without animation throttling it delivered 32.25 FPS. Native simulation time also varied between runs, so the entire difference cannot be attributed to either switch.

## Method

The [summary](summary.csv) averages the first four approximately five-second windows in each JSONL file except the 45-second follow-up, which uses all nine windows. The p95 column averages window percentiles. One old Lumas run logged a fifth window, retained in the raw data. One launch per comparison is sensitive to background load, thermals and initial frame hitches. These measurements do not establish a repeatable FPS gain.

- At 1440p, `old` and `new` compare 751dc92d and 728998fd (v2026.12.17.02) with the original mods. Both used six seconds of warmup.
- At 720p, `prev` and `repeat` compare the same builds with the updated mods. Both used five seconds of warmup. The `full` runs tested the updated build first. Only `full-lumas` enabled RequireInputs shadow verification, with 15,506 checks and no differences.
- The 720p `room` and `anim` runs each turn off one Perf patch. The Harmony graph dropped from 257 to 256 patched methods in each run. Moono's crowding optimization changes the cost of checking a room. Perf limits how often it refreshes. Moono culls draws while Perf reduces animation update frequency. Neither pair patches the same method.

## Reproduction

Use an isolated run home and the offline DLC stub provided by the benchmark runner. Use separate names for each run. On this 2× display, 640×360 logical produced a 1280×720 Vulkan swapchain. Check the last swapchain entry in the log on other displays.

```bash
scripts/bench-moono.sh saves/benchmark/ice-city.sav \
  --name sample-ice --perf --turbo-speed 6 --float --width 640 --height 360 \
  --warmup 5 --duration 20 --no-frame-stats \
  --simdll vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS/target-pgo-use/release/libSimDLL.so \
  --env BRUTAL_ONI_PATCH_DUMP="$PWD/benchmarks/raw/sample-ice-patches.txt"
```

For Lumas use `saves/benchmark/lumas-shadow-cycle-341.sav`. Add `--env BRUTAL_ONI_ROOM_DEBOUNCE=0` or `--env BRUTAL_ONI_ANIM_THROTTLE=0` for the separate throttle tests. Both default to enabled. Use the same game tweaks when selecting a different executable via `--moono`. These runs passed `all`, `fetch-by-cell`, `off-screen-conveyors`, `off-world-fallers`, `critter-needs-first`, `-brain-rate` and `-low-fps-timing`.

Only BenchMod, Perf and TurboSpeed were loaded. BenchMod instrumentation causes Moono to turn off sim-step-pace and sim-data-check. Results cover the offline harness, with no live camera stress or Workshop mods.
