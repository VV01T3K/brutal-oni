# ONI Turbo — Optimization Ledger (Frozen Build `U60-764025`)

Following the **Frozen Build Edition** strategy ([chatgpt-oni-turbo-architecture.md](./research/chatgpt-oni-turbo-architecture.md)), every optimization is pinned to one exact ONI build with its SHA-256 binary hashes, Turbo Atlas IL hashes, measured impact, dependencies, and correctness checks.

---

## Frozen Baseline (`U60-764025-SCRPAN`, Linux x64)

| Artifact | Pinned Version / SHA-256 |
| --- | --- |
| `Assembly-CSharp.dll` | `39dc204f0ec52e9e6af2f2c65fec27b6b928fa6d362e041c6592501f4925ae07` |
| `Assembly-CSharp-firstpass.dll` | `33028961e62386c9deb59acd85f334e7d36f38c55f59f5e36df3fd5c8688d7ab` |
| Stock `libSimDLL.so` | `85111cd0b1fc14c79c785581d6c055280b9d48ba705776f3d14eb0a7b239c12d` |
| ONI Moono release | `v2026.11.22.01` (`f005cd6c8e06c083b7ef96a7df60ef5fe9ce4c14`, SLSA v1 verified) |
| ONI Moono source (`vendor/oni-moono`) | `e4939c4` |
| `ONI-SimDLL_Rust` (`vendor/ONI-SimDLL_Rust`) | `b683be7` (RC-4.1, U60-764025) |
| Hardware | Intel Core i5-13500H (12C/16T), 23 GB RAM, Intel Iris Xe (Mesa 26.2.5 / Vulkan 1.4.354) |
| Turbo Atlas index | `atlas/oni-u60-764025.db` (22,381 types, 97,283 methods, 287,152 call edges, 5,650 P/Invokes) |

---

## Optimization Records

### `OPT-0001` — Native Linux `SimDLL_Rust` (`--features d3-rayon`)
- **Subsystem:** Native fluid/gas/thermal/disease simulation (`libSimDLL.so`)
- **Target ABI:** `Sim::*` & `ConduitTemperatureManager::*` P/Invokes (loaded via Moono `--native-override SimDLL=...`), caller `Game::StepTheSim(System.Single)` (IL hash `d7f3a1ac1531749a`, 2945 B)
- **Implementation:** Native Linux release build (`cargo build --release --features d3-rayon`) of `vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS` (region-level Rayon multithreading across Spaced Out planetoids).
- **Measured gain (`ice-city.sav`, Cycle 1126, 9 planetoids, Speed 3):**
  - `StepTheSim`: **25.02 ms → 8.31 ms/step** (**3.01× faster**; down to **5.90 ms/step** at 720p)
  - `SimEveryTick`: **46.47 ms → 22.09 ms/frame** (**2.10× faster**)
  - Effective game speed: **2.438× → 2.917×** (restores full Speed 3 cap)
- **Dependencies / limits:** Biggest gain on multi-planetoid Spaced Out saves; single-planetoid saves run 1 region. Default Cargo build without `d3-rayon` is single-threaded and slower than stock (33.1 ms vs 25.0 ms).
- **Correctness:** Verified on `ice-city.sav` (21/21 dupes, 0% stress, stable kcal & critters) and 1-cycle soak on `Lumas Shadow`.

---

### `OPT-0002` — Multi-Substep `BrutalOni.TurboSpeed` (4×–10×) + Proportional Brain Scaling
- **Subsystem:** Game speed ceiling (`Game.SimEveryTick`) & AI scheduling (`BrainScheduler`)
- **Patched methods & U60-764025 IL hashes:**
  - `System.Void Game::SimEveryTick(System.Single)` — `03cff73a2854c311` (157 B)
  - `System.Void SpeedControlScreen::OnChanged()` — `cf68443434899f26` (81 B)
  - `System.Int32 BrainScheduler/DupeBrainGroup::InitialProbeCount()` — `4147ac8ee14022c3` (11 B)
  - `System.Int32 BrainScheduler/CreatureBrainGroup::InitialProbeCount()` — `107b82b6e2d6b6ca` (11 B)
- **Implementation:** [src/BrutalOni.TurboSpeed/TurboSpeedMod.cs](../src/BrutalOni.TurboSpeed/TurboSpeedMod.cs). Replaces the `SimEveryTick` call in `Game.Update` (Moono's `paused-sim` turns off when a mod patches `SimEveryTick` itself) and runs remaining time in `≤ 0.20s` chunks (up to 3 substeps/frame) so `SimDLL`, `StateMachineUpdater`, and `GameClock` stay locked 1:1 with `Time.deltaTime`. Scales dupe/critter probe counts proportionally when `Time.timeScale > 3x`.
- **Measured gain:**
  - `Lumas Shadow` (Cycle 340): **2.97× → 9.93×** effective speed (peak **10.03×**, 1 cycle in ~60s)
  - `ice-city.sav` (Cycle 1126, 9 planetoids): **2.92× → 6.01×** effective speed
- **Correctness:** Full-cycle soak (Cycle 340 → 341 at 10×): 9/9 dupes alive, 0.0% stress, 0–5 idle, ~282k kcal stable, 205→209 critters. Save-file safe (never serializes custom speed enums).

---

### `OPT-0003` — Physical Resolution Scaling on 2× HiDPI Display (`--float --width 640 --height 360`)
- **Subsystem:** Vulkan swapchain & integrated GPU fill-rate (Intel Iris Xe)
- **Implementation:** Launch floating window at `640×360` logical (= true `1280×720` physical pixels on 2× HiDPI) instead of tiled `2880×1568` (4.5M pixels).
- **Measured gain:**
  - `Lumas Shadow` @ 3×: **18.7 → 82.47 FPS** (GPU `48 ms → 7.8 ms`)
  - `Lumas Shadow` @ 10×: **14.3–16.1 → 39.05 FPS** (GPU `48 ms → 12.8 ms`)
  - `ice-city.sav` @ 6×: **10.25 → 29.27 FPS** (GPU `51 ms → 15–16 ms`)
- **Correctness:** Exact visual/gameplay parity; resolution-only change.

---

### `OPT-0004` — Hardware-Specialized `SimDLL_Rust` (`RUSTFLAGS="-C target-cpu=native"`)
- **Subsystem:** Native simulation codegen (AVX2 / FMA / BMI2 for Raptor Lake i5-13500H)
- **Implementation:** `RUSTFLAGS="-C target-cpu=native" cargo build --release --features d3-rayon --target-dir target-native`
- **Measured result (`ice-city.sav` @ 6×):** `6.009×` effective speed, `23.05 FPS`, `StepTheSim` `8.19 ms/step` *(note: run overlapped with TurboAtlas SQLite build & warm laptop thermals; within thermal variance of generic `d3-rayon` — keep as hardware-tuned build, pair with PGO if pursuing further native gains)*.

---

### `OPT-0005` — Moono Off-by-Default Tweaks (`fetch-by-cell`, `off-screen-conveyors`, `off-world-fallers`, `critter-needs-first`)
- **Subsystem:** Fetch scans, off-screen conveyor rendering, stuck off-world debris, critter priority
- **Implementation:** `--game-tweak all --game-tweak -brain-rate --game-tweak -low-fps-timing` (keeps our `TurboSpeed` brain scaling & multi-substep active while enabling Moono's extra managed tweaks).
- **Measured gain (`ice-city.sav` @ 6× vs `OPT-0004` back-to-back):**
  - `SimEveryTick`: **23.24 ms → 19.91 ms/frame** (**-14.3%**)
  - `BrainScheduler`: **4.29 ms → 3.31 ms/frame** (**-22.8%**)
  - FPS: **23.05 → 24.82 FPS** (**+7.7%**) while holding **6.002×** effective speed.
- **Correctness:** Non-exact gameplay-adjacent tweaks (as documented in Moono's `TWEAKS.md`); verify with `ONI_TWEAK_VERIFY=1` before adopting permanently.

---

## `OPT-0006` + `OPT-0009` — Exact Vacuum Fast-Skip in `SimDLL_Rust` (`temperature.rs` + `liquid_flow.rs`)
- **Subsystem:** Native thermal loop (`temperature.rs::run_temperature_band`), liquid loop (`liquid_flow.rs::update_liquid_loop`), and Stage C post-process (`liquid_flow.rs::post_process_loop`)
- **Patch:** [patches/simdll-rust-opt0006-0009-vacuum-skip.patch](../patches/simdll-rust-opt0006-0009-vacuum-skip.patch)
- **Implementation:**
  - `OPT-0006`: Early-continue on `mass <= 0.0` in `run_temperature_band` and cache `get_element_temperature_data(self_elem)` once per non-vacuum cell.
  - `OPT-0009`: Check `mass <= 0.0` before element-table lookup in `update_liquid_loop`, and exact fast-skip vacuum-over-vacuum cells (`mass <= 0` and `below.mass <= 0` and `state == 0`) in `post_process_loop`.
- **Verification:** `cargo test --lib c2_physics::temperature` (**31/31 passed**) and `cargo test --lib c2_physics::liquid_flow` (**118/118 passed**, 0.11s) — 100% bit-exact parity.
- **Measured gain (`ice-city.sav` @ 6×, 1280×720 physical, full stack `OPT-0001..0009`):**
  - Effective speed: **`6.009×`** (min `5.976×`, max `6.035×`)
  - FPS: **`29.14 FPS`** (`frame avg 34.38 ms`, **`p95 46.60 ms`**)
  - `SimEveryTick`: **`14.96 ms/frame`** (**3.11× faster** than Moono baseline `46.47 ms`)
  - `StepTheSim` (native): **`6.21 ms/step`** (**4.03× faster** than stock `libSimDLL.so` `25.02 ms`)
  - `BrainScheduler`: **`3.16 ms/frame`**

---

## Vanilla Unity ONI (`unity-mono`) Per-Frame Reference (`scripts/bench-vanilla.sh`, Offline)
*(Note: Wayland hidden-workspace vsync throttled Vanilla Unity to 1.0 FPS, so compare per-frame CPU timings rather than FPS.)*

| Save | Vanilla Unity `SimEveryTick` | ONI Turbo `SimEveryTick` | Vanilla `BrainScheduler` | ONI Turbo `BrainScheduler` |
| --- | --- | --- | --- | --- |
| `Lumas Shadow` (Cycle 340, 1280×720) | 14.74 ms/frame | **1.62 ms/frame** *(9.1× faster @ 3×)* | 3.14 ms/frame | **1.14 ms/frame** *(2.75× faster)* |
| `ice-city.sav` (Cycle 1126, 1280×720) | 33.36 ms/frame *(1 step)* | **14.96 ms/frame** *(at 6× speed!)* | 7.34 ms/frame | **3.16 ms/frame** *(2.32× faster @ 6×)* |

---

## `OPT-0007` — `BrutalOni.Perf` (`RoomProber` Real-Time Debounce + Adaptive Critter Brain Pacing)
- **Subsystem:** Room cavity refresh & high-speed critter brain scheduling
- **Patched methods & U60-764025 IL hashes:**
  - `System.Void RoomProber::Sim1000ms(System.Single)` — `5b50d3b1f9c576c2` (15 B)
  - `System.Int32 BrainScheduler/CreatureBrainGroup::InitialProbeCount()` — `107b82b6e2d6b6ca` (11 B)
- **Implementation:** [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs). Debounces dirty `RoomProber.Sim1000ms` refreshes to at most once per 0.5 real seconds when `timeScale > 3x`, and trims non-priority critter probe bursts on heavy frames (>24ms/32ms) while keeping Duplicant & priority brains at full throughput.

---

## `OPT-0008` — Profile-Guided Optimization (PGO) on `SimDLL_Rust` (`llvm-profdata`)
- **Subsystem:** Native simulation binary (`libSimDLL.so`)
- **Implementation:** Built instrumented `libSimDLL.so` (`-C target-cpu=native -C profile-generate`), trained on 20s of `ice-city.sav` @ 6×, merged `.profraw` via `/usr/bin/llvm-profdata`, and rebuilt with `-C profile-use`.
- **Measured gain (`ice-city.sav` @ 6×, 1280×720 physical):**
  - PGO alone vs `OPT-0004`: **23.05 → 25.23 FPS** (+9.5%), `p95` **63.4 → 54.5 ms** (-14.2%), `SimEveryTick` **23.2 → 19.2 ms** (-17.6%).
  - **Full combined stack (`OPT-0001..0008`) @ 6×:** **`5.984×`** effective speed, **`28.10 FPS`** (`p95 49.68 ms`), **`SimEveryTick 15.98 ms`** (2.91× faster than baseline `46.47 ms`), **`StepTheSim 6.69 ms/step`** (3.74× faster than stock `25.02 ms`), **`BrainScheduler 3.10 ms`** (-36%).
  - **Full combined stack (`OPT-0001..0008`) @ 10× ceiling test (`ice-city.sav`):** **`7.622×`** effective speed (peak **`7.712×`**) on a 14 MB, 9-planetoid Cycle 1126 megabase!

---

## `OPT-0010` — Native `SimDLL_Rust` 1-Byte Raw-State Fast-Paths & Zero-Copy Melt/Heat Fast-Reject
- **Subsystem:** Native Stage C `post_process_loop`, Stage A `gas_flow` (`run_gas_pressure_task` + `run_gas_displacement_task`), and `temperature.rs` (`do_partial_melt` + `do_partial_heat_transition`)
- **Patch:** [patches/simdll-rust-opt0006-0009-0010.patch](../patches/simdll-rust-opt0006-0009-0010.patch)
- **Implementation:**
  - Added 1-byte `get_element_raw_state` and lightweight by-reference `get_element_partial_melt_info` / `get_element_partial_heat_info` in `elements_table.rs`.
  - `post_process_loop`: 1-byte `raw_state` fast-skip for stable solids (`(raw_state & 0xb) != 0xb`, ~60% of map) and vacuum cells with no solid neighbors (cannot sublimate, zero RNG consumption).
  - `do_partial_melt` / `do_partial_heat_transition`: fast-reject on cheap cell fields + 8–12B element info before copying 2×–3× 164-byte `Element` structs.
  - `gas_flow.rs`: 1-byte `get_element_state_by_idx` fast-reject for solids/liquids and check `gas_pair_ok` before diagonal `corner_blocked` lookups.
- **Verification:** `cargo test --features d3-rayon --lib c2_physics::` (**209/209 passed**, 0 failed).
- **Isolated A/B (`ice-city.sav` @ 6×, with `--hotspots` enabled):**
  - `pp_loop`: **12.27 ms → 10.28 ms/step** (**-16.2%**)
  - `StepTheSim` wait: **7.60 → 7.03 ms/step** (-7.5%)
  - `SimEveryTick`: **21.61 → 19.16 ms/frame** (-11.3%)
  - FPS: **24.41 → 25.76 FPS** (+5.5%, `p95` **58.49 → 54.62 ms**)

---

## `OPT-0011` + `OPT-0012` — `BrutalOni.Perf` `PropertyTextures` Half-Rate Throttling, `ColonyDiagnostic` Debounce & `SustainedLowLatency` GC
- **Subsystem:** Visual property-texture uploads (`PropertyTextures.UpdateProperty`), UI diagnostics (`ColonyDiagnosticUtility.Sim1000ms`), and .NET 10 CoreCLR GC latency (`GCSettings.LatencyMode`)
- **Patched methods & U60-764025 IL hashes:**
  - `System.Void PropertyTextures::UpdateProperty(PropertyTextures/TextureProperties&,System.Int32,System.Int32,System.Int32,System.Int32)` — `f3818952536e32f1` (650 B)
  - `System.Void ColonyDiagnosticUtility::Sim1000ms(System.Single)` — public `Sim1000ms`
  - `System.Void Game::OnSpawn()` / `Game::OnDestroy()` — `GCLatencyMode.SustainedLowLatency` during active gameplay, restored to `Interactive` on destroy
- **Implementation:** [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs). At `>3x` speed, skips odd-frame `PropertyTextures.UpdateProperty` CPU/GPU uploads when camera rect and overlay mode are unchanged (immediate refresh on any pan/zoom/overlay switch; zero flicker because `Texture2D` retains previous frame on GPU), debounces UI-only `ColonyDiagnosticUtility.Sim1000ms` to 1.0 real second, and enables `SustainedLowLatency` GC.
- **Measured full combined stack (`OPT-0001..0012`, `ice-city.sav`, 1280×720 physical):**
  - **@ 6× steady:** **`30.31 FPS`** (`frame avg 33.03 ms`, **`p95 44.97 ms`**), **`6.002×`** effective speed, `SimEveryTick` **`14.41 ms`**, `StepTheSim` **`6.11 ms/step`** (**4.09× faster** than stock `25.02 ms`).
  - **@ 6× `--live-stress` (camera pan/zoom + overlay cycling):** **`26.20 FPS`**, **`6.010×`** effective speed, `StepTheSim` **`6.92 ms/step`**, `BrainScheduler` **`3.06 ms`**.
  - **@ 10× ceiling:** **`7.903×`** effective speed (**peak `8.118×`** — broke 8× peak on a 14 MB, 9-planetoid Cycle 1126 megabase!).

---

## `OPT-0013` + `OPT-0014` + `OPT-0015` — Parallel `copy_sim_data_to_game` Textures, Single-Pass Multi-Region Emitters & PGO v2 (`SimDLL_Rust`)
- **Subsystem:** Native Stage B serial emitters (`building_temperature.rs`, `element_chunk.rs`, `c2_physics/mod.rs`, `d3_rayon/pipeline.rs`), Stage `sim_to_game` (`sim_data_ops.rs`, `property_texture.rs`), and fresh PGO v2 (`llvm-profdata`)
- **Patch:** [patches/simdll-rust-opt0006-0014.patch](../patches/simdll-rust-opt0006-0014.patch)
- **Implementation:**
  - `OPT-0013`: Hoisted `opaque_elem` absorption lookup and added `sun[col] <= 0.0` early-skip (~85% of underground cells) in `update_exposed_to_sun_property_texture`; added 1-byte `get_element_state_by_idx` fast-reject for ~95% non-liquid cells in `update_liquid_property_texture`; parallelized `update_flow_texture` concurrently with `update_exposed_to_sun_property_texture -> update_liquid_property_texture` on `d3_rayon::pool()`.
  - `OPT-0014`: Added single-pass `update_building_heat_exchange_regions` and `update_element_chunks_regions` via `run_all_regions_emitters` (1 mutex acquisition + 1 full-registry scan per step instead of 11× across 11 regions).
  - `OPT-0015`: Fresh PGO v2 training (`-C profile-generate` on `ice-city.sav` @ 6× → `llvm-profdata merge` → `-C target-cpu=native -C profile-use`).
- **Verification:** All `c2_physics::` (209/209), `c_simulation::`, and `d3_rayon::` (24/24) Rust unit tests passed.
- **Measured full combined stack (`OPT-0001..0015`, `ice-city.sav`, Cycle 1126, 9 planetoids, 1280×720 physical):**
  - **@ 6× steady:** **`37.08 FPS`** (+22.3% vs `OPT-0012` `30.31 FPS`; `frame avg 26.97 ms`, **`p95 34.62 ms`**), **`6.000×`** locked (`5.992×–6.009×`), `SimEveryTick` **`9.69 ms/frame`** (**4.80× faster** than Moono Speed-3 baseline `46.47 ms`), `StepTheSim` **`4.40 ms/step`** (**5.69× faster** than stock `libSimDLL.so` `25.02 ms`).
  - **@ 10× ceiling:** **`8.784×`** effective speed (**peak `8.902×`** — up from `7.903×` avg / `8.118×` peak!).
  - **Native stages (`simdll_perf.log`):** `emitters` **5.52 → 4.37 ms/step (-20.8%)**, `sim_to_game` **7.25 → 6.54 ms/step (-9.8%)**, `update_data` avg **17.69 → 16.08 ms/step** (max **28.70 → 22.34 ms**).

---

## `OPT-0016` — Single-Pass `process_element_consumers_regions` + 3-Save Verification Sweep (and Nested-Rayon Rejection)
- **Kept:** `process_element_consumers_regions` in `frame_processor.rs` + `run_all_regions_emitters` (clones `element_consumer.registry` once per step instead of 11× across 11 regions).
- **Rejected by A/B measurement:** Nested `d3_rayon::pool().scope(...)` inside `CellSOA::copy_from`, `copy_rows_from_stripped`, and `run_region_physics_a` temperature 2-band split regressed `ice-city.sav` @ 6× from **37.08 → 35.55 FPS** (`10×` ceiling `8.784× → 8.571×`) due to memory-bandwidth saturation and nested Rayon thread-pool contention; cleanly reverted.
- **3-Save Verified Sweep (`OPT-0001..0016`, 1280×720 physical):**
  - **`lumas-shadow-cycle-341.sav` (Cycle 340) @ 10×:** **`10.000×`** locked (`9.970×–10.025×`), **`45.28 FPS`** (`p95 29.91 ms`), `SimEveryTick` **`7.84 ms`**, `StepTheSim` **`3.29 ms/step`**.
  - **`animus-cycle-730.sav` (Cycle 729, 7 MB) @ 6×:** **`6.001×`** locked (`5.997×–6.009×`), **`64.24 FPS`** (`p95 20.50 ms`), `SimEveryTick` **`4.19 ms`**, `StepTheSim` **`2.62 ms/step`**.
  - **`ice-city.sav` (Cycle 1126, 14 MB, 9 planetoids) @ 6× / 10×:** **`37.08 FPS @ 6.000×`** (`p95 34.62 ms`, `StepTheSim 4.40 ms/step`) and **`8.784×` (peak `8.902×`)** ceiling.
- **Reproducible build:** [scripts/build-all.sh](../scripts/build-all.sh) builds all 3 C# mods, Steam stub, runs Rust tests, and compiles PGO `libSimDLL.so`.

---

## `OPT-0017` — Runtime Harmony Patch-Graph Dumper (`BrutalOni.BenchMod`)
- **Subsystem:** Mod/tweak compatibility observability (`Harmony.GetAllPatchedMethods` + `Harmony.GetPatchInfo`)
- **Implementation:** [src/BrutalOni.BenchMod/BenchMod.cs](../src/BrutalOni.BenchMod/BenchMod.cs) + [scripts/bench-moono.sh](../scripts/bench-moono.sh). When `--hotspots` (or `BRUTAL_ONI_PATCH_DUMP=<path>`) is set, dumps all patched methods sorted alphabetically with owners, priorities, and `[OVERLAP]` flags (`268` patched methods captured on `ice-city.sav`).

---

## `OPT-0018` — `RequireInputs.Sim200ms` 9-Bit Read-Only SoA Mirror + Shadow-Execution Verification Oracle (`BrutalOni.Perf`)
- **Subsystem:** Managed building input/power/conduit polling (`RequireInputs.Sim200ms`, IL hash `08fe4166b3ea247c`, #3 heaviest managed bucket at `0.65 ms/frame`, 741 buildings)
- **Implementation:** [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs). Packs all 9 boolean inputs of `CheckRequirements()` (`enabled`, `requirePower`, `requireConduit`, `requireConduitHasMass`, `button.IsEnabled`, `energy.IsConnected/IsPowered`, `conduitConsumer.IsConnected/IsSatisfied`) into a 9-bit `int` mask in a flat dense-slot SoA array (`int[] _lastMask`), skipping redundant `ToggleStatusItem` / `Operational.SetFlag` / `RoomProber` calls when unchanged.
- **Shadow-Execution Verification (`BRUTAL_ONI_SHADOW_VERIFY=1` on `ice-city.sav` @ 6×):**
  - `calls = 368,277`, `skipped = 320,749` (`87.1%` with 1/8 sampling), **`shadowChecked = 45,819`**, **`divergences = 0` (0.000% divergence!)**.
  - `SIM_200ms:RequireInputs` bucket: **0.65 → 0.43 ms/frame (-33.8%)** even with 1/8 shadow verification active.
- **Clean Run (`ice-city.sav` @ 6×):** `calls = 533,520`, **`skipped = 531,759 (99.7% hit rate)`**, `divergences = 0`.

---

## Asset Optimization Audit (RimPy / RimSort / `todds`)
- Audited ONI's on-disk assets (`4.0 GiB`) and live Moono Vulkan VRAM telemetry (`3,789` textures, `3,471 MiB`) in [docs/asset-optimization-audit.md](./asset-optimization-audit.md): **93.8% of ONI textures (`3,554 / 3,789`) are already GPU block-compressed (`DXT5`/`DXT1`)**, and Moono already caches assembly conversions, type probes, and background-decompresses DLC bundles. `todds`-style preprocessing offers **zero simulation TPS gain** and is formally classified `VERIFIED / REJECTED` for vanilla + DLC ONI Turbo.

---

## `OPT-0019` — `KBatchedAnimUpdater.UpdateRegisteredAnims` Half-Rate `dt`-Accumulating Throttle (`BrutalOni.Perf`)
- **Subsystem:** Animation update + Vulkan batch texture upload pipeline (`KBatchedAnimUpdater::UpdateRegisteredAnims`, IL hash `93ac3ae92f161a8e`)
- **Implementation:** [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs). At `>3x` speed, accumulates `dt` per controller list on odd frames and advances the exact accumulated `dt` on even frames (100% vanilla at `<=3x`, preserving exact animation speed).
- **Back-to-back A/B (`ice-city.sav` @ 6×, 1280×720 phys, vs `opt0018-icecity-6x-clean`):**
  - **Vulkan texture uploads:** **138.4 → 75.9 uploads/frame (-45.2%)**
  - **`Global.LateUpdate`:** **1.20 → 0.93 ms/frame (-22.5%)**
  - **`World.LateUpdate`:** **1.46 → 1.18 ms/frame (-19.2%)**
  - **FPS:** **31.62 → 34.62 FPS (+9.5%)**, `p95` **42.81 → 39.68 ms**

---

## Tooling Milestones (`Turbo.Atlas` v2 + `Turbo.Patcher`)
- **`Turbo.Atlas` v2** ([tools/TurboAtlas/Program.cs](../tools/TurboAtlas/Program.cs), [build_atlas.py](../tools/TurboAtlas/build_atlas.py)): Upgraded SQLite index (`220.8 MB`) with **208,399 field read/write edges** (`field-writers` / `field-readers`) and **28,316 allocation sites** (`allocs`).
- **`Turbo.Patcher`** ([tools/TurboPatcher/Program.cs](../tools/TurboPatcher/Program.cs)): Standalone Mono.Cecil pre-patcher/verifier that validates `Assembly-CSharp.dll` SHA-256 (`39dc204f...`) and 6/6 pinned U60-764025 IL hashes, emitting [docs/u60-patch-manifest.json](./u60-patch-manifest.json).

---

## `OPT-0020` — Non-Overlapping `FastTrack` Ports (`SafeCellQuery`, O(1) `ColonyAchievementTracker`, Off-Screen Critter Idle Throttle)
- **Audit:** [docs/fasttrack-audit.md](./fasttrack-audit.md) — cross-referenced `peterhaneve/ONIMods/FastTrack` (MIT) against our 268-method Moono runtime patch graph and `OPT-0001..0019`.
- **Implementation:** [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs)
  - `OPT-0020a`: `SafeCellQuery.IsMatch` early-exit once all `SafeFlags` are met at `<= cost` (100% exact).
  - `OPT-0020b`: `ColonyAchievementTracker.RenderEveryTick` O(1) `Db.ColonyAchievements.resources` indexed lookup (replaces O(N) dictionary scan).
  - `OPT-0020c`: Off-screen critter idle wander throttle (`IdleStates.MoveToNewCell` / `BuzzStates.MoveToNewCell` 90% skip outside visible camera area at `>3x`; patched lazily in `Game.OnSpawn`).
- **Measured (`ice-city.sav` @ 6×, 1280×720 phys, back-to-back vs `opt0019` `34.62 FPS`):**
  - **FPS:** **34.62 → 36.67 FPS (+5.9%)**, **`p95 34.52 ms`** (new best `p95`), **`SimEveryTick 9.79 ms/frame`**, locked **`6.002×`** (`5.996×–6.005×`), 10× peak **`8.854×`**.
  - *(Bugfix applied in `OPT-0024`: `ColonyAchievementTracker.TriggerNewAchievementCompleted` takes `(string, GameObject)` in U60-764025; fixed delegate signature so `OPT-0020b` runs with 0 exceptions.)*

---

## `OPT-0021` + `OPT-0022` + `OPT-0023` — Native `SimDLL_Rust` Table Inlining / Dead `flow` Copy Elimination, `KAnim` Static Loop Optimizer & PGO v3
- **Patch:** [patches/simdll-rust-opt0006-0021.patch](../patches/simdll-rust-opt0006-0021.patch) + [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs)
- **Implementation:**
  - `OPT-0021` (`SimDLL_Rust`):
    - `#[inline(always)]` on `elements_table::with_table` and `#[inline]` on hot `get_element_*` getters so LLVM hoists element-table access out of hot physics loops.
    - 1-byte `get_element_state_by_idx` entry & neighbor fast-path in `liquid_flow::do_sublimation`.
    - Gated dead `game_data.flow` 3.2 MB/step serial copy behind `#[cfg(test)]` in `sim_data_ops.rs` after verifying **0 C# readers** of `GameDataUpdate.flow` via `Turbo.Atlas field-readers`.
  - `OPT-0022` (`BrutalOni.Perf`):
    - `OPT-0022a`: Ported FastTrack's `KAnimSynchronizedController.Dirty` change-guard (avoids redundant dirty/re-registration when `Offset`/`Pivot`/`Rotation`/`Flip` are unchanged).
    - `OPT-0022b`: Ported FastTrack's `KAnimStaticLoopOptimizer` — indexed **8,051** static idle animations at startup and switches `PlayMode.Loop → PlayMode.Once` in `KAnimControllerBase.StartQueuedAnim`, cutting idle animation updates & Vulkan batch uploads at all speeds.
  - `OPT-0023` (PGO v3): Fresh `-C profile-generate` training on `ice-city.sav` @ 6× → `llvm-profdata merge` → `-C target-cpu=native -C profile-use` (`scripts/build-all.sh` updated to `simdll-pgo-v3/merged.profdata`).
- **Verification:** All `c2_physics::` (209/209), `c_simulation::`, and `d3_rayon::` (24/24) Rust unit tests passed.
- **Measured (`ice-city.sav`, Cycle 1126, 14 MB, 9 planetoids, 1280×720 phys):**
  - **@ 6× steady (`opt0023-icecity-6x`):** **`40.08 FPS`** (broke 40 FPS! `frame avg 24.95 ms`, **`p95 31.91 ms`**), **`5.999×`** locked (`5.994×–6.006×`), **`SimEveryTick 8.37 ms/frame`** (**5.55× faster** than Moono Speed-3 baseline `46.47 ms`), **`StepTheSim 4.07 ms/step`** (**6.15× faster** than stock `libSimDLL.so` `25.02 ms`).
  - **@ 10× ceiling (`opt0023-icecity-10x`):** **`9.502×`** effective speed (**peak `9.574×`** — up from `8.784×` avg / `8.902×` peak!), `16.07 FPS` (`p95 71.36 ms`), `StepTheSim 8.95 ms/step`.
  - **Native stages (`simdll_perf.log`):** `sim_to_game` **6.54 → 4.88 ms/step (-25.4%)**, `update_data` avg **16.08 → 15.29 ms/step** (max **22.34 → 20.76 ms**).

---

## `OPT-0024` — `BrainScheduler` Sensor Sub-Profiler + Enabling Moono Opt-In `fetch-by-cell` & Off-Screen Tweaks
- **Sub-profiler discovery ([src/BrutalOni.BenchMod/BenchMod.cs](../src/BrutalOni.BenchMod/BenchMod.cs)):** Added per-sensor timing (`Sensors.UpdateSensors`) and `ChoreConsumer.FindNextChore` (Dupe vs Critter) to `--hotspots`. On `ice-city.sav` @ 6×, **`Sensor:PickupableSensor` alone was `3.27 ms/frame` (75% of `BrainScheduler`'s `4.38 ms/frame`, `1,640.6 µs/call` × 2 calls/frame)**.
- **Root cause:** Moono's `--game-tweak all` omits 4 safe opt-in performance tweaks (`fetch-by-cell`, `off-screen-conveyors`, `off-world-fallers`, `critter-needs-first`), leaving `FetchManager.UpdatePickups` running the unbatched vanilla scan on every Duplicant brain tick.
- **Fix:** Pass `--game-tweak all --game-tweak fetch-by-cell --game-tweak off-screen-conveyors --game-tweak off-world-fallers --game-tweak critter-needs-first --game-tweak -brain-rate --game-tweak -low-fps-timing` (preserving our `TurboSpeed` brain/timing controls).
- **Back-to-back A/B on warm laptop (`ice-city.sav` @ 6×, 1280×720 phys, `opt0023-fixed-6x` vs `opt0024-all-plus-optin-6x`):**
  - **`Sensor:PickupableSensor`:** **3.27 → 2.27 ms/frame (-30.6%)** (`1,640.6 → 1,138.1 µs/call`)
  - **`BrainScheduler` total:** **4.50 → 3.41 ms/frame (-24.2%, -1.09 ms/frame)**
  - **`SimEveryTick`:** **10.15 → 9.34 ms/frame (-8.0%)**
  - **FPS:** **35.54 → 37.85 FPS (+6.5%)**, `p95` **36.06 → 34.09 ms** (and 0 `ColonyAchievementTracker` exceptions).

---

## `OPT-0025` — Native `gas_pressure` / `pp_loop` Fast-Paths, Busy-Dupe `PickupableSensor` Throttle & Matched-Time Integrity Soak
- **Patch:** [patches/simdll-rust-opt0006-0025.patch](../patches/simdll-rust-opt0006-0025.patch) + [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs) + [src/BrutalOni.BenchMod/BenchMod.cs](../src/BrutalOni.BenchMod/BenchMod.cs)
- **Implementation:**
  - `OPT-0025a` (`gas_flow.rs`): `#[inline(always)]` `gas_pair_ok`, 1-instruction vacuum-vacuum fast-reject (`dst_elem == src_elem && src_state == 0` with zero table/properties/updated reads), reuse `src_pd` on same-gas pairs, and check `state`/`properties`/`updated` before copying `ElementPressureData`.
  - `OPT-0025b` (`liquid_flow.rs`, `temperature.rs`): 1-byte `get_element_raw_state` equality + 99% RNG gate in `do_density_displacement` BEFORE copying two 44-byte `ElementPostProcessData` structs; 1-byte state checks in `post_process_cell`; `#[inline]` on `do_partial_melt`.
  - `OPT-0025c` (`PerfMod.cs`): `PickupableSensorBusyThrottlePatch` — at `>3×`, throttles `PickupableSensor.Update()` to every 2nd brain tick **only** when the Duplicant is already executing a non-idle chore (idle Duplicants and `≤3×` remain 100% vanilla).
- **Stage Wins (`ice-city.sav` @ 6×):**
  - `pp_loop` (native): **8.76 → 7.77 ms/step (-11.3%)**
  - `gas_pressure` (native): **7.14 → 6.55 ms/step (-8.3%)**
  - `update_data` avg (native): **15.29 → 15.00 ms/step** (new all-time low)
  - `Sensor:PickupableSensor`: **2.27 → 1.37 ms/frame (-39.6%, -58.1% total vs pre-OPT-0024 `3.27 ms`)**
  - `BrainScheduler`: **3.41 → 2.36 ms/frame (-30.8%, -47.6% total vs `4.50 ms`; faster at 6× than stock Moono at 3× `2.81 ms`!)**
- **Matched-Game-Time Integrity Soak (`ice-city.sav`, ~165s game time, back-to-back on warm laptop):**
  - **Vanilla Moono + stock `libSimDLL.so` @ 3×:** `3.000×` @ `36.83 FPS` (`p95 37.09 ms`) — `21` dupes, `0–2` idle, `0.00%` stress, `11,344,098` kcal, `158` critters, `1,220.7 t` gas, `16,487.3 t` liquid, `233,619 t` solid, `360.36 K` avg temp.
  - **Full `OPT-0001..0025` stack @ 6×:** **`6.003×` @ `38.59 FPS` (`p95 34.27 ms`)** — `21` dupes, `0–2` idle, `0.00%` stress, `11,342,153` kcal (`0.017%` diff), `159` critters (`-2` same net delta), `1,220.8 t` gas (`0.008%` diff), `16,489.7 t` liquid (`0.015%` diff), `233,619 t` solid (`0.000%` diff), `360.31 K` avg temp (`0.05 K` diff), `69,610` `OPT-0018` shadow checks with `0` divergences.

---

## `OPT-0026` — 2-Phase Red-Black 4-Stripe `rayon::join` Sub-Region Parallelism for Large Planetoids (`SimDLL_Rust`)
- **Problem:** `[simdll-packs]` on `ice-city.sav` showed `15` Rayon threads serving `11` regions (`4` threads idle) with a `2.92×` imbalance (`43,840`-cell home planetoid vs `128,096` total cells).
- **Patch:** [patches/simdll-rust-opt0006-0026.patch](../patches/simdll-rust-opt0006-0026.patch) (`c2_physics/mod.rs`, `c2_physics/region_events.rs`).
- **Implementation:** For large regions (`area >= 24,000` and `height >= 64` — home planetoid only, leaving smaller planetoids and memory-bandwidth-bound `CellSOA::copy_from` untouched):
  - `temperature` and `pp_disease` (write stencil radius `0`): 2-half `rayon::join` with local `RegionEvents` merged via `merge_into_region` into the parent region's buffer.
  - `gas_pressure` (`run_gas_pressure_task` + `run_gas_displacement_task`) and `pp_loop` (`post_process_loop`, stencil radius `≤ 2`): 2-phase Red-Black 4-stripe `rayon::join` (`S0 || S2`, then `S1 || S3`, separated by `≥ 16` rows → 100% race-free), with deterministic forked `RegionRng` and local `RegionEvents` for `pp_loop`.
- **Verification & Results (`ice-city.sav`, warm laptop back-to-back vs `OPT-0025`):**
  - All `c2_physics::` (`209/209`), `c_simulation::`, and `d3_rayon::` (`24/24`) Rust unit tests pass; integrity digest conserved (`21/21` dupes, `0.00%` stress, `233,619 t` solid, `360.35 K`).
  - **Native `update_data` wall-clock (`simdll_perf.log`):** **`15.00 → 13.67 ms/step`** avg (**`-8.9%`**, broke `<14 ms`!), max **`21.90 → 18.84 ms`** (broke `<19 ms`!).
  - **@ 10× ceiling (`opt0026-icecity-10x`):** **`9.431×` avg / `9.601×` peak** (new all-time peak! Up from `9.290×` avg / `9.401×` peak on same warm laptop), `StepTheSim` **9.07 → 8.54 ms/step (-5.8%)**, `p95` **73.11 → 71.36 ms**.
  - **@ 6× with `--hotspots` (`opt0026-icecity-stages`):** **36.00 → 37.48 FPS (+4.1%)**, `SimEveryTick` **11.38 → 10.55 ms (-7.3%)**, `StepTheSim` **4.70 → 4.51 ms (-4.0%)**.

---

## `OPT-0027` + `OPT-0028` — `radiation.rs` Underground Fast-Path / Scratch Reuse & Fresh PGO v4 (`SimDLL_Rust`)
- **Patch:** [patches/simdll-rust-opt0006-0027.patch](../patches/simdll-rust-opt0006-0027.patch) + [scripts/build-all.sh](../scripts/build-all.sh) (`simdll-pgo-v4/merged.profdata`).
- **Implementation:**
  - `OPT-0027` (`radiation.rs`): Thread-local `occlusion` scratch buffer (eliminates 11×/step heap alloc+free), `above_occ == 0.0` fast-skip for ~85% of underground cells (zero element/property/mass lookups), skip zero-radiation decay/clamp writebacks, hoist `cosmic_intensity / linger`, and defer `u.mass.get(cell)` to the ~0.5% radioactive elements.
  - `OPT-0028` (PGO v4): Fresh `-C profile-generate` training on `ice-city.sav` @ 6× covering `OPT-0025 + OPT-0026 + OPT-0027` → `llvm-profdata merge` (`4.5 MB`) → full reproducible [scripts/build-all.sh](../scripts/build-all.sh) build + test pass.
- **Verification & Final Records (`ice-city.sav`, Cycle 1126, 14 MB, 9 planetoids, 1280×720 phys):**
  - All `c2_physics::` (`209/209`), `c_simulation::`, and `d3_rayon::` (`24/24`) Rust unit tests pass.
  - **Native stages (`simdll_perf.log`):** `radiation` **2.38 → 1.87 ms (-21.4%)**; `update_data` avg **`13.35 ms/step`** (max **`18.26 ms`** — all-time low!).
  - **@ 10× ceiling (`opt0028-icecity-10x`):** **`9.565×` avg / `9.614×` peak** (all-time record!), **`16.39 FPS`** (`p95 70.08 ms`, `SimEveryTick 43.51 ms`, `StepTheSim 8.49 ms/step`, `BrainScheduler 3.13 ms`).
  - **@ 6× steady warm (`opt0028-icecity-6x`):** **`38.82 FPS @ 6.001×`** (+4.5% warm vs `opt0026` `37.15 FPS`; `StepTheSim` **4.98 → 4.41 ms/step (-11.4%)**, `SimEveryTick 9.32 ms`, `BrainScheduler 2.42 ms`).
  - **@ 6× `--hotspots` (`opt0028-icecity-stages`):** **`38.78 FPS @ 6.000×`** (`p95 33.83 ms`, `StepTheSim 4.16 ms/step`, `BrainScheduler 2.31 ms/frame`).

---

## Stack Maintenance Updates (2026-12-02 & 2026-12-12)
- **`SimDLL_Rust` rebased onto `RC-4.4` (`1f22299`):** Exported to [patches/simdll-rust-rc44-opt0006-0027.patch](../patches/simdll-rust-rc44-opt0006-0027.patch). Preserves upstream `RC-4.2`/`RC-4.3` 0 K debris & out-of-region chunk temperature fixes alongside `OPT-0014`'s single-pass scan, `RC-4.4`'s callback fix, and `RC-4.4`'s `physical_cores / 2` (`8`-thread) Rayon pool default (verified faster back-to-back than `15` threads on `RC-4.4`).
- **ONI Moono updated to `v2026.12.10.01`:** Security-audited and `sha256sum -c` verified. Adds Steam ONI build `766861` support, per-frame draw-prep caching, quicker animation loops, faster conveyor drawing, Vulkan VRAM eviction, Linux Steam overlay fix, cached font indexing, and optional Mod Sandbox. Temporarily dropped `--game-tweak off-screen-conveyors` in [scripts/play-moono.sh](../scripts/play-moono.sh) and [scripts/bench-moono.sh](../scripts/bench-moono.sh) until Moono commit `2341d3c2` (off-screen rail heat exchange fix) ships in a release.
- **Steam ONI build `766861` (`d407104b...`):** Re-pinned [tools/TurboPatcher/Program.cs](../tools/TurboPatcher/Program.cs) and [docs/u60-patch-manifest.json](./u60-patch-manifest.json) — **6/6 pinned IL hashes verified bit-for-bit**, all 3 C# mods rebuilt with 0 warnings / 0 errors.
- **Pending (when machine is idle):** Retrain PGO v5 on `SimDLL_Rust RC-4.4` (requires launching `ice-city.sav`, ~8 GB RAM) and run a clean A/B benchmark on Moono `v2026.12.10.01` (or the upcoming `smooth-camera` release).

---

## `OPT-0029` — Single-Pass, Zero-Clone, Single-Lock Stage-B Emitters (`SimDLL_Rust`)
- **Patch:** [patches/simdll-rust-rc44-opt0006-0029.patch](../patches/simdll-rust-rc44-opt0006-0029.patch) (`building_temperature.rs`, `building_to_building.rs`, `disease_component.rs`, `c2_physics/mod.rs`).
- **Implementation:**
  - Added `building_temperature::with_manager_mut` and single-pass `update_building_to_building_regions`: holds `BUILDING_TEMPERATURE_MANAGER` once per step (eliminating ~60,000 mutex lock/unlocks per step), scans `mgr.items` 1× instead of 11×, borrows `&mgr.records[ri]` (eliminating ~44,000 `Vec<Contact>` heap clones/step), and reuses one scratch `contacts` `Vec`.
  - Added single-pass `update_disease_emitters_regions` (1 lock + 1 scan instead of 11× across 11 regions).
- **Verification & Back-to-Back Result (`ice-city.sav` @ 6×, Moono `v2026.12.10.01` + ONI `766861`):**
  - All `c2_physics::` (`209/209`), `c_simulation::`, and `d3_rayon::` (`24/24`) Rust unit tests pass; integrity digest conserved (`21/21` dupes, `0.00%` stress, `233,619 t` solid, `360.37 K`).
  - **6× steady (`moono1210-rc44-6x` → `opt0029-moono1210-6x`):** **`33.51 → 35.37 FPS` (+5.6%)**, **`5.978× → 6.000×`** locked, **`SimEveryTick 13.67 → 12.57 ms/frame` (-8.0%)**, **`BrainScheduler 2.28 ms/frame`**.

---

## `OPT-0030` — 100% Single-Pass Stage-B Emitters (`element_emitter` + `radiation_emitter`) & `AmountInstance` Rejection
- **Kept (`OPT-0030a`, [patches/simdll-rust-rc44-opt0006-0030.patch](../patches/simdll-rust-rc44-opt0006-0030.patch)):** Converted the final 2 Stage-B emitters (`element_emitter.rs` and `radiation_emitter.rs`) to single-pass multi-region (`update_element_emitters_regions` & `update_radiation_emitters_regions`), eliminating the 11× `Vec<i32>` heap alloc in `radiation_emitter.rs` and removing the last per-region loop in `run_all_regions_emitters`. All `209` `c2_physics` + `c_simulation` + `24` `d3_rayon` tests pass; 0 gameplay exceptions; `OPT-0018` shadow oracle `64,612` checks / `0` divergences; integrity digest conserved (`21/21` dupes, `0.00%` stress, `233,619 t` solid, `360.34 K`).
- **Rejected by measurement (`OPT-0030b`):** Replacing `AmountInstance.BatchUpdate` with `Parallel.For` regressed `SIM_200ms:AmountInstance` from `0.66 → 0.83 ms/frame` (+0.17 ms) because Moono's `fast-jobs` already dispatches vanilla `AmmountInstanceBatchUpdateDispatcher` on its persistent thread pool; cleanly reverted.

---

## `OPT-0031` — PGO v5 (`pgo-flush` on `SimDLL_Rust RC-4.4 + OPT-0006..0030`) & Clean Idle Multi-Save Benchmarks (2026-12-13)
- **PGO v5 Fix (`pgo-flush` Cargo feature):** Moono `v2026.12.10.01+` exits without invoking LLVM `atexit` `.profraw` flushes for `dlopen`ed `libSimDLL.so`. Added an opt-in `pgo-flush` Cargo feature (`Cargo.toml`, `sim_api.rs`, `sim_thread.rs`) that calls `__llvm_profile_write_file()` every 200 sim steps and in `SIM_Shutdown()` during instrumented training builds (compiled out completely in release builds).
- **Training & Build:** Trained on both `ice-city.sav` (25s @ 6×) and `lumas-shadow-cycle-341.sav` (15s @ 6×) → `8.9 MB` `.profraw` → `1.2 MB` `simdll-pgo-v5/merged.profdata` → rebuilt `libSimDLL.so` (`--features d3-rayon`, `-C target-cpu=native`, zero hot-function hash mismatches). Updated [scripts/build-all.sh](../scripts/build-all.sh) to default to `simdll-pgo-v5/merged.profdata`.
- **Clean Idle-Machine Benchmark Results (1280×720 phys, workspace 9, ONI `766861`, `SimDLL_Rust RC-4.4 + OPT-0006..0030 + PGO v5`):**
  - **`ice-city.sav` @ 6× (Moono `origin/master 751dc92d`, `--no-frame-stats`):** **`41.47 FPS`** (`p95 31.99 ms`, locked `6.002×`, `SimEveryTick 9.05 ms/frame`, `StepTheSim 4.36 ms/step`, `BrainScheduler 2.33 ms/frame`) — **new all-time record** (`40.94 FPS` with `--frame-stats`, `40.66 FPS` on Moono `v2026.12.10.01` release; `origin/master` + `off-screen-conveyors` adds `+0.81 FPS` / `+2.0%`).
  - **`ice-city.sav` @ 10× ceiling (Moono `origin/master 751dc92d`, `--no-frame-stats`):** **`9.578× avg / 9.738× peak`** (`16.32 FPS`, `p95 69.15 ms`, `StepTheSim 8.70 ms/step`) — **new all-time speed ceiling record** (beating prior `9.565× / 9.614×`).
  - **`ice-city.sav` @ 6× `--hotspots` + `OPT-0018` oracle:** **`39.13 FPS @ 5.998×`**; native `update_data` **`13.13–13.67 ms/step`** (`emitters 3.19–3.48 ms/step`, ~35% faster than pre-`OPT-0029/0030`); `OPT-0018` shadow oracle **`67,112` checks / `0` divergences** (`87.2%` skipped).
  - **`lumas-shadow-cycle-341.sav` (Moono `origin/master 751dc92d`, `--no-frame-stats`):** **`69.55 FPS @ 6.002×`** (`p95 19.53 ms`, `StepTheSim 1.51 ms/step`) and **`51.37 FPS @ 10.007×`** (locked full 10× speed!).
  - **`animus-cycle-730.sav` (Moono `origin/master 751dc92d`, `--no-frame-stats`):** **`72.62 FPS @ 6.004×`** (`p95 18.13 ms`, `StepTheSim 2.91 ms/step`).
  - **Measured `--smooth-camera on` trade-off on Intel Iris Xe:** With `--vsync-count 0`, Moono's default smooth-camera mode drops `ice-city.sav` @ 6× from `41.47 → 22.53 FPS` (and `lumas-shadow-cycle-341.sav` @ 6× from `69.55 → 34.75 FPS`). Root cause and fix documented in `OPT-0032` below.

---

## `OPT-0032` — Smooth-Camera Double-World Render Elimination (`ONI_SMOOTH_CAMERA_NO_SKY=1`)
- **Patch:** [patches/moono-smooth-camera-no-sky.patch](../patches/moono-smooth-camera-no-sky.patch) (`vendor/oni-moono/src/OniMoono.UnityEngine/Engine/Rendering/AsyncCamera.cs`) + [scripts/play-moono.sh](../scripts/play-moono.sh).
- **Root Cause (`--frame-stats` on `ice-city.sav` @ 6×):** Whenever `SkyVisible(scene)` is true (zoomed out or near space), `AsyncCamera.PrepareSky()` re-renders the entire colony a second time against a white backdrop (`WhiteLayer` + `SkyLayer`) every frame just to parallax space stars behind moving terrain. On Intel Iris Xe this doubled draws (`1,400 → 2,591`), render passes (`41 → 91`), CPU `render` (`3.97 → 7.74 ms`), and GPU time (`10.43 → 24.57 ms`), cutting game-loop FPS nearly in half (`41.47 → 22.53 FPS` on `ice-city`, `69.55 → 34.75 FPS` on `lumas`).
- **Fix:** Added `ONI_SMOOTH_CAMERA_NO_SKY=1` in `AsyncCamera.PrepareSky()` to take Moono's existing underground (`hasSky == 0`) handover path — rendering the world only once while keeping the native C display thread, zero-lag hover-card 3rd layer, zero-GC-stutter panning, and world cache intact. Also documented Moono's built-in `ONI_ASYNC_CAMERA_THREAD=0` (presenter-thread smooth camera) mode in `scripts/play-moono.sh`.
- **Verified Idle Results (1280×720 phys, workspace 9, 6× locked):**
  - **`lumas-shadow-cycle-341.sav` @ 6×:** Stock smooth-camera **`34.75 FPS`** → `native` (`NO_SKY=1`, `--smooth-camera-margin off`) **`55.72 FPS` (+60.3%)** → `presenter` (`ONI_ASYNC_CAMERA_THREAD=0`) **`67.32 FPS`** (only `-3.2%` vs `69.55 FPS` off).
  - **`ice-city.sav` @ 6×:** Stock smooth-camera **`20.92–22.53 FPS`** (GPU `24.57 ms`, `2,591` draws) → `native` (`NO_SKY=1`, `--smooth-camera-margin off`) **`33.88 FPS` (+50–62%, GPU `11.60 ms`, `1,690` draws)** → `presenter` (`ONI_ASYNC_CAMERA_THREAD=0`) **`37.08 FPS`** (vs `41.47 FPS` off).

---

## `OPT-0033` + `OPT-0034` + `OPT-0035` + PGO v6 — Parallel `sim_to_game`, `TextureLerper` Half-Rate Pairing, Minimal `STAGE_COPY` (2026-12-13)
- **Patches:** [patches/simdll-rust-rc44-opt0006-0035.patch](../patches/simdll-rust-rc44-opt0006-0035.patch), [src/BrutalOni.Perf/PerfMod.cs](../src/BrutalOni.Perf/PerfMod.cs), [src/BrutalOni.BenchMod/BenchMod.cs](../src/BrutalOni.BenchMod/BenchMod.cs) (dynamic `LateUpdate` sub-profiler under `--hotspots`), [scripts/build-all.sh](../scripts/build-all.sh) (`simdll-pgo-v6/merged.profdata`).
- **Implementation:**
  - **`OPT-0033` (`sim_data_ops.rs`, `sim_data.rs`, `property_texture.rs`):** Parallelized all 5 disjoint `copy_sim_data_to_game` passes (`cells`, `backwalls`+`accumulated_flow`, `update_flow_texture`, `exposed_to_sun → liquid_property_texture`) in one `d3_rayon::pool().scope(...)`; switched `copy_rows_from_stripped` from 22 interleaved row streams to field-major 2-stream copies and skipped dead `disease_infestation_tick_count` / `disease_growth_accumulated_error` (never exposed in `GameDataUpdate`; kept under `cfg(test)`); added zero/balanced-flow fast-path (`f.x == f.y && f.w == f.z`) in `update_flow_texture`, thread-local `SUN_SCRATCH` buffer in `update_exposed_to_sun_property_texture`, and clean read-check before zeroing non-liquid cells in `update_liquid_property_texture` (cuts ~4.5 MB/step DRAM writebacks).
  - **`OPT-0034` (`PerfMod.cs`, `TextureLerperThrottlePatch`):** Paired `TextureLerper.Update()` with `OPT-0011` (`PropertyTexturesThrottlePatch`) so odd steady frames at `>3x` (camera rect & overlay unchanged, non-timelapse) return the existing GPU `RenderTexture` directly instead of running ~12 redundant fullscreen GPU blit passes.
  - **`OPT-0035` (`sim_data.rs`, `sim_data_ops.rs`):** Added `CellSOA::copy_from_physics` (skips `strength_info`, `disease_growth_accumulated_error`, `radiation` — verified 0 production readers in `sim_data.cells`, `-33.3%` bytes) and trimmed `copy_updated_cells_to_cells_region` mid-step copies to skip `insulation`, `strength_info`, `disease_growth_accumulated_error`, `radiation` (`-37.0%` bytes; kept complete under `cfg(test)`).
  - **PGO v6:** Retrained on `ice-city.sav` + `lumas-shadow-cycle-341.sav` (`1.2 MB` `simdll-pgo-v6/merged.profdata`, 0 hot-function hash mismatches).
- **Verification & New All-Time Records (1280×720 phys, workspace 9, ONI `766861`, Moono `751dc92d`):**
  - All `209` `c2_physics` + `c_simulation` + `24` `d3_rayon` unit tests pass; `OPT-0018` shadow oracle `66,190` checks / `0` divergences; 0 gameplay exceptions.
  - **Native stages (`simdll_perf.log`):** `STAGE_COPY` **`4.37 → 2.22–2.30 ms/step` (-48.5%!!)**, `sim_to_game` **`5.41 → 3.93–4.07 ms/step` (-28.5%)**.
  - **`ice-city.sav` @ 6× steady:** **`45.53 FPS`** (`p95 28.71 ms`, locked `6.001×`, `SimEveryTick 7.44 ms/frame`, `StepTheSim 3.72 ms/step` — **6.73× faster than stock `25.02 ms`**, **`+4.06 FPS` / `+9.8%`** vs `OPT-0031`!).
  - **`ice-city.sav` @ 10× ceiling:** **`9.946× avg / 9.998× peak`** at **`20.00 FPS`** (`p95 61.40 ms`, `SimEveryTick 34.16 ms`, `StepTheSim 7.45 ms/step` — **`+22.5%` FPS** and **`+0.368×` speed** vs `OPT-0031`!).
  - **`lumas-shadow-cycle-341.sav`:** **`75.03 FPS @ 6.000×`** (`+5.48 FPS` / `+7.9%`) and **`55.59 FPS @ 10.000×`** (`+4.22 FPS` / `+8.2%`, `StepTheSim 1.84 ms/step` `-23.3%`!).
  - **`animus-cycle-730.sav`:** **`77.02 FPS @ 5.999×`** (`+4.40 FPS` / `+6.1%`, `StepTheSim 2.54 ms/step` `-12.7%`!).
- **Rejected by measurement (`OPT-0036`):** Overlapping Stage-B `building_to_building || (radiation_emitter → disease_emitter)` and splitting `cells` stripped copy across 2 threads in `copy_sim_data_to_game` was neutral at 10× (`9.923× / 20.04 FPS` vs `9.946× / 20.00 FPS`) and regressed 6× steady (`43.05 vs 45.53 FPS`) due to extra memory-bus contention and thread wakeups; cleanly reverted to `OPT-0035`. Superseded intermediate patch files removed from `patches/`.

---

## Windows Validation & Benchmark — Ryzen 5 5600 + RTX 3090 (2026-12-13)
- **Data:** [benchmarks/results/2026-12-13-windows-r5-5600-rtx3090](../benchmarks/results/2026-12-13-windows-r5-5600-rtx3090/README.md) (raw JSONL, logs, launch configs, CSVs, test output, `environment.json`).
- **Setup:** Fresh-machine `scripts/setup-windows.ps1` on Windows 11 (ONI `U60-766861`, Moono `v2026.12.10.01`, `SimDLL_Rust RC-4.4` + `opt0006-0035` patch, MSVC 14.44, rustc 1.100.1). New [scripts/bench-windows.ps1](../scripts/bench-windows.ps1): isolated `--run-home`, offline `steam_api64.dll` stub from Moono's `tools/SteamStub/gen.py --dlc` (setup step [2/5]); real profile verified unchanged (2,550 files, 0 diffs).
- **Verification:** `369/369` unit tests (`c2_physics` 209, `c_simulation` 136, `d3_rayon` 24); 3 C# mods 0 warnings / 0 errors; `OPT-0018` shadow oracle `15,301` checks / `0` divergences; 0 exception lines in 30 runs.
- **`Lumas Shadow` cycle 338 (9 dupes), 1280×720, interleaved n=3:** vanilla 3× `2.96× / 144 FPS / StepTheSim 1.01 ms`; brutal-oni 3× `2.97× / 162 FPS / 0.83 ms` (**`+12%` FPS, `-18%` StepTheSim, `-15%` BrainScheduler**); 6× `5.97× / 135 FPS`; **10× `9.87× / 106 FPS`** (`StepTheSim` flat at `~0.84 ms` from 3× to 10×).
- **Rejected by measurement — Windows PGO:** trained on this save at 6×/10× (`pgo-flush`), A/B n=3 interleaved: 6× within noise (`0.85 vs 0.83 ms` StepTheSim, `131 vs 146 FPS`), 10× slightly worse (`0.94 vs 0.78 ms`). Plain `-C target-cpu=native` build kept; retry with a heavier colony.
- **Megabase follow-up (`ice-city.sav`, cycle 1126, 21 dupes):** [benchmarks/results/2026-12-13-windows-r5-5600-rtx3090-ice-city](../benchmarks/results/2026-12-13-windows-r5-5600-rtx3090-ice-city/README.md). Interleaved n=3: vanilla 3× `2.98× / 86.5 FPS / StepTheSim 2.81 ms`; brutal-oni 3× `2.98× / 103.0 FPS / 2.67 ms` (**`+19%` FPS, `-22%` SimEveryTick, `-26%` BrainScheduler**); 6× **locked `5.99× / 79.5 FPS`**; 10× **`9.93×` mean over 6 runs (not locked; windows 9.55–10.07×) at `~45 FPS`**. OPT-0018 shadow `66,740` checks / `0` divergences; 0 exceptions in 27 logs. Note: stock Windows `SimDLL.dll` runs ice-city at `2.81 ms/step` vs `25.02 ms/step` for stock Linux `libSimDLL.so` (OPT-0001), so the native Rust gain at 3× is small on Windows (`-5%`).
- **Rejected by measurement — heavy-colony Windows PGO:** trained on `ice-city.sav` 30 s @ 6× + `Lumas Shadow` 20 s @ 6× (0 hot-function hash mismatches; only `SIM_Shutdown`, expected from `pgo-flush`). A/B n=3 on `ice-city.sav`: 6× `77.5 vs 78.3 FPS`, `StepTheSim 2.78 vs 2.72 ms`; 10× `45.6 vs 46.2 FPS`, `3.89 vs 3.80 ms` (PGO vs plain) — within noise, marginally worse. Plain build kept.
