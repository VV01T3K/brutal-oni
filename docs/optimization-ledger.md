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
- **Implementation:** [src/BrutalOni.TurboSpeed/TurboSpeedMod.cs](../src/BrutalOni.TurboSpeed/TurboSpeedMod.cs). Captures pre-clamp `dt` in `SimEveryTick` prefix and runs remaining time in `≤ 0.20s` chunks (up to 3 substeps/frame) so `SimDLL`, `StateMachineUpdater`, and `GameClock` stay locked 1:1 with `Time.deltaTime`. Scales dupe/critter probe counts proportionally when `Time.timeScale > 3x`.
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

## Queued Candidates (Next Targets)
- `OPT-0006` — **Noita-style active-cell / dirty-chunk skipping in `SimDLL_Rust`** (skip settled gas/liquid/solid cells so single-planetoid colonies also get 2–3× native sim speedups).
- `OPT-0007` — **Background `RoomProber.Sim1000ms`** (IL hash `5b50d3b1f9c576c2`) & **Async `BrainScheduler`** (Fast Track's biggest wins not yet in Moono).
- `OPT-0008` — **Profile-Guided Optimization (PGO)** on `SimDLL_Rust` trained on `ice-city.sav`.
