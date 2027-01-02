# brutal-oni

Measurement-first performance harness, 4×–10× multi-substep speed mod, and native Linux `SimDLL_Rust` benchmark setup for **Oxygen Not Included** (build `U60-766861`) running on **ONI Moono** (.NET 10 CoreCLR).

Every benchmark runs **100% detached from Steam and your personal profile**:
- Overrides `libsteam_api.so` with Moono's offline `--dlc` test stub (`vendor/oni-moono/out/steamstub-dlc/libsteam_api.so`) — zero Steam IPC, zero achievement unlocks, zero Cloud/Workshop sync.
- Uses an isolated `--run-home` under `benchmarks/raw/` — never writes to `~/.config/unity3d/Klei/Oxygen Not Included`.
- Launches silently on an empty Hyprland workspace (default: workspace `9`) with `--vsync-count 0`.

## Layout

- `mise.toml` — Pins `.NET 10` and `rust@stable` locally via `mise`.
- `src/Directory.Build.props`, `src/Directory.Build.targets` — Build settings and game references shared by all the mods.
- `src/BrutalOni.BenchMod/` — Runtime-agnostic Harmony mod (works on both Moono and vanilla ONI) logging JSONL windows with `effective_speed_x` (from `GameClock`), rendered FPS, frame-time percentiles (`p50`/`p95`/`p99`), `SimEveryTick`, `UnsafeSim200ms`, `StepTheSim`, and `BrainScheduler` times. Includes optional `--live-stress` camera panning/zooming + overlay cycling.
- `src/BrutalOni.TurboSpeed/` — Optional 4×–10× speed mod with multi-substep `SimEveryTick` (keeps each step `≤ 0.20s` so `SimDLL`, `GameClock`, and `Time.deltaTime` stay in lockstep) and proportional Duplicant/Critter `BrainScheduler` quota scaling. In-game hotkeys: `Alt+3/4/5/6/8/0` (3×, 4×, 5×, 6×, 8×, 10×).
- `src/BrutalOni.Perf/` — Frozen-build `U60-766861` C# runtime optimizations (RoomProber debounce, RequireInputs shadow-verified cache, anim/sensor throttles, starmap pan reset).
- `src/BrutalOni.Sweepy/` — Allows Sweepy to sweep critter eggs and all portable power banks (charged, empty, disposable, atomic, and shattered).
- `src/BrutalOni.Bionics/` — New Flydos start at priority 9 with Eco Power Banks enabled; On-Demand Production (Workshop `3797420331`) can maintain a number of Flydos and a spare pool of full and empty Eco Power Banks (including ones charging, discharging, or in transit, excluding ones installed in Bionic Duplicants or Flydos). Also fixes a game crash when a Flydo moves an item to a "Move To" marker that also holds a critter.
- `src/BrutalOni.MiniFridge/` — Mini-Fridges can be built on a back wall (e.g. drywall) or against a side wall, not just on the floor.
- `src/BrutalOni.QuietPens/` — A button on the Critter Pick-Up hides starvation alerts for critters in the same room (off by default). They still starve, age and die as usual.
- `src/BrutalOni.Bridge/` — Lets an AI assistant on this PC read the colony (planetoids, rockets, Duplicants, resources, tiles, the in-game database). Read only, answers on `127.0.0.1` with a new key each launch, respects fog of war. Not installed by `-InstallMods`.
- `tools/bridge/oni_mcp.py` — MCP server and command line for the Bridge mod (Python 3.10+, no packages).
- `scripts/bench-moono.sh` — Automated offline benchmark runner.
- `scripts/bench-vanilla.sh` — The same benchmark on the original Unity game, for comparison.
- `scripts/bench-windows.ps1` — Windows benchmark runner (isolated `--run-home`, offline `steam_api64.dll` stub, keeps the game window behind your other windows; `-Headless` for sim-only runs).
- `scripts/summarize-bench.py` — Summarizes a folder of BenchMod JSONL runs into per-run / per-config tables and CSVs.
- `benchmarks/results/` — Committed benchmark result sets (raw JSONL, sanitized logs, launch configs, CSV summaries, test output). Saves are never committed.
- `scripts/build-simdll.sh` — Builds `libSimDLL.so` for `setup-linux.sh` and `build-all.sh`, using the newest local PGO profile if there is one.
- `scripts/build-moono-linux.sh` — Builds the Linux player `play-moono.sh` prefers, with the smooth-camera patches, for the Moono version `setup-linux.sh` pins.
- `scripts/play-moono.sh` — Live play launcher (auto-uses local `oni-moono` + PGO v6 `libSimDLL.so` + `MOONO_SMOOTH_CAMERA=native|presenter|off|full`, defaulting to `native` with `ONI_SMOOTH_CAMERA_NO_SKY=1` for zero-lag hover cards without double-world sky renders).
- `patches/simdll-rust-rc44-opt0006-0035.patch`, `patches/moono-smooth-camera-no-sky.patch` & `patches/moono-smooth-camera-starmap-keys.patch` — Cumulative `SimDLL_Rust RC-4.4` optimization patch and optional Moono smooth-camera patches (no second sky render; no runaway pan after opening the starmap with a pan key held).
- `docs/research/` — Archived Phase 0 feasibility research and engine-replacement notes.
- `docs/my-mods.md` / `docs/my-mods.json` / `docs/my-mods-u60-audit.md` — Exported list of subscribed Workshop mods and U60 + Moono compatibility audit.
- `vendor/`, `saves/`, `backups/`, `benchmarks/raw/` — Gitignored local dependencies, read-only benchmark saves, profile backups, and raw logs.

## Moving to a New Machine (Linux & Windows)

Prerequisites: **Git**, **.NET 10 SDK** (`dotnet`), and **Rust stable** (`cargo`; on Windows also Visual Studio C++ Build Tools), plus a Steam install of **Oxygen Not Included** (build `766861`). On Linux, `scripts/build-all.sh` and the benchmark scripts also need [mise](https://mise.jdx.dev).

### Linux
```bash
git clone https://github.com/voitechy/brutal-oni.git
cd brutal-oni
./scripts/setup-linux.sh --install-mods
./scripts/play-moono.sh
```
*(Pass `--oni-dir /path/to/OxygenNotIncluded` if Steam is in a custom library. The script clones `ONI-SimDLL_Rust` at `RC-4.4`, applies `patches/simdll-rust-rc44-opt0006-0035.patch`, builds native `libSimDLL.so`, downloads & SHA-256 verifies Moono `v2027.01.01.01`, clones Moono's source for the offline Steam stub, builds all 8 C# mods, and prints the Steam Launch Options.)*

### Windows (PowerShell)
```powershell
git clone https://github.com/voitechy/brutal-oni.git
cd brutal-oni
.\scripts\setup-windows.ps1 -InstallMods
.\scripts\play-moono.ps1
```
*(Pass `-OniGameDir "D:\SteamLibrary\steamapps\common\OxygenNotIncluded"` if ONI isn't on `C:`. The script clones `ONI-SimDLL_Rust` at `RC-4.4`, applies `patches\simdll-rust-rc44-opt0006-0035.patch`, builds native `SimDLL.dll`, downloads & SHA-256 verifies Moono `v2027.01.01.01`, builds all 8 C# mods, installs `BrutalOni.TurboSpeed` + `BrutalOni.Perf` + `BrutalOni.Sweepy` + `BrutalOni.Bionics` + `BrutalOni.MiniFridge` + `BrutalOni.QuietPens` into `Documents\Klei\OxygenNotIncluded\mods\Local\`, and prints the Windows Steam Launch Options. With Python 3 installed it also generates Moono's offline `steam_api64.dll` stub for benchmarks.)*

Smooth camera fixes on Windows (no double sky render, no runaway pan after the starmap): run `scripts/build-moono-windows-patch.sh` in Git Bash (or on Linux and copy `vendor/moono-release/windows-no-sky-<version>/` to the same path on the Windows PC); `play-moono.ps1` installs the patched DLLs and defaults to `-SmoothCamera native` (`presenter`, `full`, `off` also available). When Steam starts Moono directly, copy the folder's DLLs into `vendor\moono-release\oni-moono\player\` and set the user variable `ONI_SMOOTH_CAMERA_NO_SKY=1`. Rebuild after each Moono version bump.

Isolated Windows benchmark (never touches `Documents\Klei\OxygenNotIncluded` or Steam):
```powershell
$dll = "vendor\ONI-SimDLL_Rust\simDLL_RS_Kit\simDLL_RS\target-pgo-use\release\SimDLL.dll"
.\scripts\bench-windows.ps1 -Save "C:\path\to\colony.sav" -Name vanilla-1
.\scripts\bench-windows.ps1 -Save "C:\path\to\colony.sav" -Name final6x-1 -SimDll $dll -Perf -TurboSpeed 6
python scripts\summarize-bench.py benchmarks\raw\win-bench
```

### AI assistant bridge

1. Build the mods and copy `BrutalOni.Bridge.dll`, `mod.yaml` and `mod_info.yaml` from `src/BrutalOni.Bridge/bin/Release/netstandard2.1/` to `mods/Local/BrutalOni.Bridge/` in the game's data folder, then enable the mod.
2. Add the MCP server to the assistant: `claude mcp add oni -- python <repo>/tools/bridge/oni_mcp.py`.
3. Without an assistant: `python tools/bridge/oni_mcp.py call rockets`.

The assistant gets two tools: `oni_read` (one read) and `oni_batch` (up to 20 in one call). `overview` answers how the colony is doing, `wait` returns when a new alert or game error appears, and most answers carry a `rev`: the same read with `since` set to it returns only what changed. Update the mod and the files in `tools/bridge/` together.

What it can answer beyond plain lists:

- Pictures: `layer` (temperature, materials, oxygen, germs, light, radiation, decor), `plan` (buildings with their real wires or pipes), `change` (what heated up or cooled down since the last look), `history` (charts), `dupe_walking`, `dupe_reach`, and `starmap` with `picture`. To save one: `python tools/bridge/oni_mcp.py picture layer '{"layer": "temperature"}' heat.png`.
- Causes: `diagnose` follows power, pipes, automation and supplies back to why a building stands still.
- Forecasts: `trip` checks whether a rocket can get there and back alive and says "cannot tell" when a check could not be made; `runway` says how long food, oxygen, water, power or a material lasts.
- Rules: `watch` raises an event in `wait` when a value you name crosses a limit. Rules are kept next to the session file, not in the save.
- Memory: `notes`, `places` (then any read takes `place`) and `blueprints` are plain JSON files in `%LOCALAPPDATA%/BrutalOni/memory`, or `$XDG_DATA_HOME/brutal-oni/memory` on Linux.
- `area` also searches a whole planetoid, for example everything above 75 °C or every gas pipe.

For an isolated copy of the game, run `bench-windows.ps1` with `-Bridge` and set `BRUTAL_ONI_BRIDGE_FILE` to the `bridge.json` in its run folder. Tests: `python -m unittest discover tools/bridge`.

---

## Quick Start

### 1. Build the Harmony mods
```bash
mise exec -- dotnet build src/BrutalOni.slnx -c Release
```

### 2. Build the offline `--dlc` Steam stub (`setup-linux.sh` already does) & native Linux `SimDLL_Rust` (`d3-rayon`)
```bash
vendor/oni-moono/tools/SteamStub/build.sh --dlc
scripts/build-simdll.sh
```

### 3. Run an isolated benchmark
```bash
# Baseline Moono (Speed 3)
scripts/bench-moono.sh saves/benchmark/ice-city.sav --name moono-icecity --speed 2

# Moono + multithreaded SimDLL_Rust + TurboSpeed 6x + floating window + live camera/overlay stress
scripts/bench-moono.sh saves/benchmark/ice-city.sav \
  --name icecity-720p-6x-stress \
  --speed 2 --turbo-speed 6 \
  --simdll vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS/target-pgo-use/release/libSimDLL.so \
  --float --width 1280 --height 720 --live-stress \
  --warmup 5 --duration 20 --workspace 9
```

*(Note: on a 2× HiDPI Hyprland monitor, `--width 1280 --height 720` creates a `2560×1440` physical swapchain; pass `--width 960 --height 540` for `1920×1080` physical pixels or `--width 640 --height 360` for `1280×720` physical pixels.)*

## Verified Benchmark Results

**Linux, December 18, ONI U60-766861.** [Moono upgrade and throttle comparisons](benchmarks/results/2026-12-18-linux-moono/README.md) include both colonies at 6×, the [performance mod review](docs/fasttrack-audit.md) and [Workshop compatibility check](docs/my-mods-u60-audit.md). Both setup scripts keep the previous packaged player when upgrading. A local Linux build in `vendor/oni-moono/out/player` still takes precedence over the packaged player. Run `scripts/build-moono-linux.sh` after each Moono version bump to rebuild it with the smooth-camera patches.

**Windows (Ryzen 5 5600 + RTX 3090, ONI `U60-766861`, Moono `v2026.12.10.01`, 2026-12-13):** `Lumas Shadow` cycle 338 — vanilla 3× `2.96× / 144 FPS`; brutal-oni 3× `2.97× / 162 FPS` (`StepTheSim -18%`); 6× `5.97× / 135 FPS`; 10× `9.87× / 106 FPS`; OPT-0018 shadow `0` divergences; 369/369 unit tests. Windows PGO gave no gain. Full data: [benchmarks/results/2026-12-13-windows-r5-5600-rtx3090](benchmarks/results/2026-12-13-windows-r5-5600-rtx3090/README.md).
Megabase `ice-city.sav` (cycle 1126, 21 dupes) — vanilla 3× `2.98× / 86 FPS`; brutal-oni 3× `2.98× / 103 FPS`; 6× `5.99× / 79 FPS` (locked); 10× `9.93× / ~45 FPS` (close, not locked); OPT-0018 shadow `66,740` checks / `0` divergences; heavy-colony PGO also no gain. Full data: [benchmarks/results/2026-12-13-windows-r5-5600-rtx3090-ice-city](benchmarks/results/2026-12-13-windows-r5-5600-rtx3090-ice-city/README.md).

Hardware: **Linux (Omarchy 7.2.15), Intel i5-13500H (12C/16T), 23 GB RAM, Intel Iris Xe (Mesa 26.2.5 / Vulkan 1.4.354)**, ONI `U60-764025`, Moono `v2026.11.22.01`.

### `lumas-shadow-cycle-341.sav` (Cycle 340 colony)
| Configuration | Effective Speed | Peak | FPS (p95) | `SimEveryTick` | `StepTheSim` (native) |
| --- | --- | --- | --- | --- | --- |
| Moono baseline (Speed 3, tiled 2880×1568) | 2.967× | 2.983× | 18.7 FPS (62.1 ms) | 12.51 ms | 3.19 ms |
| **Moono + `SimDLL_Rust (d3-rayon)` (Speed 3, 1280×720 phys)** | **3.000×** | **3.004×** | **82.47 FPS (16.2 ms)** | **1.62 ms** | **1.69 ms** |
| Moono + `SimDLL_Rust (d3-rayon)` + `TurboSpeed` 10× (tiled 2880×1568) | 8.546×–9.558× | 9.672× | 14.3–16.1 FPS (69.6 ms) | 48.2–54.9 ms | 9.86–11.31 ms |
| **Moono + `SimDLL_Rust (d3-rayon)` + `TurboSpeed` 10× (1280×720 phys, 1-cycle soak)** | **9.931×** | **10.029×** | **39.05 FPS (34.1 ms)** | **10.45 ms** | **4.25 ms** |
| **Full stack `OPT-0001..0016` @ 10× (1280×720 phys)** | **10.000×** | **10.025×** | **45.28 FPS (29.9 ms)** | **7.84 ms** | **3.29 ms** |
| **Full stack `OPT-0001..0031` @ 6× (1280×720 phys, PGO v5, Moono `751dc92d`)** | **6.002×** | **6.008×** | **69.55 FPS (19.5 ms)** | **3.09 ms** | **1.51 ms** |
| **Full stack `OPT-0001..0031` @ 10× (1280×720 phys, PGO v5, Moono `751dc92d`)** | **10.007×** | **10.027×** | **51.37 FPS (25.7 ms)** | **6.41 ms** | **2.40 ms** |
| **Full stack `OPT-0001..0035` @ 6× (1280×720 phys, PGO v6, Moono `751dc92d`)** | **6.000×** | **6.004×** | **75.03 FPS (17.9 ms)** | **2.63 ms** | **1.46 ms** |
| **Full stack `OPT-0001..0035` @ 10× (1280×720 phys, PGO v6, Moono `751dc92d`)** | **10.000×** | **10.024×** | **55.59 FPS (23.1 ms)** | **5.13 ms** | **1.84 ms** |

*(1-cycle soak Cycle 340→341 at 10×: 9/9 dupes alive, 0.0% stress, 0–5 idle, ~282k kcal stable, 205→209 critters.)*

### `animus-cycle-730.sav` (Cycle 729, 7 MB mid-late colony)
| Configuration | Effective Speed | Peak | FPS (p95) | `SimEveryTick` | `StepTheSim` (native) |
| --- | --- | --- | --- | --- | --- |
| **Full stack `OPT-0001..0016` @ 6× (1280×720 phys)** | **6.001×** | **6.009×** | **64.24 FPS (20.5 ms)** | **4.19 ms** | **2.62 ms** |
| **Full stack `OPT-0001..0031` @ 6× (1280×720 phys, PGO v5, Moono `751dc92d`)** | **6.004×** | **6.010×** | **72.62 FPS (18.1 ms)** | **4.09 ms** | **2.91 ms** |
| **Full stack `OPT-0001..0035` @ 6× (1280×720 phys, PGO v6, Moono `751dc92d`)** | **5.999×** | **6.003×** | **77.02 FPS (16.9 ms)** | **3.47 ms** | **2.54 ms** |

### `ice-city.sav` (Cycle 1126, 14 MB, 9-planetoid megabase)
| Configuration | Effective Speed | Peak | FPS (p95) | `SimEveryTick` | `StepTheSim` (native) |
| --- | --- | --- | --- | --- | --- |
| Moono + stock `libSimDLL.so` (Speed 3, tiled 2880×1568) | 2.438× | 2.557× | 12.2 FPS (108.5 ms) | 46.47 ms | 25.02 ms |
| Moono + `SimDLL_Rust (d3-rayon)` (Speed 3, tiled 2880×1568) | 2.917× | 2.943× | 16.8 FPS (68.3 ms) | 22.09 ms | **8.31 ms** *(3.0× faster)* |
| Moono + `SimDLL_Rust (d3-rayon)` + `TurboSpeed` 6× (tiled 2880×1568) | 5.791× | 5.963× | 10.25 FPS (115.5 ms) | 74.28 ms | 14.17 ms |
| Moono + `SimDLL_Rust (d3-rayon)` + `TurboSpeed` 6× (2560×1440 + `--live-stress`) | 5.882× | 5.991× | 12.57 FPS (101.7 ms) | 54.84 ms | 12.44 ms |
| **Moono + `SimDLL_Rust (d3-rayon)` + `TurboSpeed` 6× (1280×720 phys)** | **6.006×** | **6.026×** | **29.27 FPS (46.3 ms)** | **14.23 ms** | **5.90 ms** |
| **Full stack `OPT-0001..0012` @ 6× (1280×720 phys)** | **6.002×** | **6.017×** | **30.31 FPS (45.0 ms)** | **14.41 ms** | **6.11 ms** *(4.1× faster)* |
| **Full stack `OPT-0001..0012` @ 6× `--live-stress` (1280×720 phys)** | **6.010×** | **6.031×** | **26.20 FPS (63.9 ms)** | **18.86 ms** | **6.92 ms** |
| **Full stack `OPT-0001..0012` @ 10× ceiling (1280×720 phys)** | **7.903×** | **8.118×** | **13.20 FPS (84.9 ms)** | **54.79 ms** | **11.13 ms** |
| **Full stack `OPT-0001..0015` @ 6× steady (1280×720 phys)** | **6.000×** | **6.009×** | **37.08 FPS (34.6 ms)** | **9.69 ms** | **4.40 ms** *(5.7× faster)* |
| **Full stack `OPT-0001..0015` @ 10× ceiling (1280×720 phys)** | **8.784×** | **8.902×** | **14.65 FPS (76.8 ms)** | **49.30 ms** | **9.88 ms** |
| **Full stack `OPT-0001..0023` @ 6× steady (1280×720 phys)** | **5.999×** | **6.006×** | **40.08 FPS (31.9 ms)** | **8.37 ms** | **4.07 ms** *(6.15× faster)* |
| **Full stack `OPT-0001..0028` @ 6× warm / `--hotspots` (1280×720 phys)** | **6.001×** | **6.007×** | **38.82 FPS (33.8 ms)** | **9.32 ms** | **4.16–4.41 ms** |
| **Full stack `OPT-0001..0028` @ 10× ceiling (1280×720 phys, PGO v4)** | **9.565×** | **9.614×** | **16.39 FPS (70.1 ms)** | **43.51 ms** | **8.49 ms** |
| **Full stack `OPT-0001..0031` @ 6× steady (1280×720 phys, PGO v5, Moono `751dc92d`)** | **6.002×** | **6.014×** | **41.47 FPS (32.0 ms)** | **9.05 ms** | **4.36 ms** |
| **Full stack `OPT-0001..0031` @ 10× ceiling (1280×720 phys, PGO v5, Moono `751dc92d`)** | **9.578×** | **9.738×** | **16.32 FPS (69.2 ms)** | **44.38 ms** | **8.70 ms** |
| **Full stack `OPT-0001..0035` @ 6× steady (1280×720 phys, PGO v6, Moono `751dc92d`)** | **6.001×** | **6.012×** | **45.53 FPS (28.7 ms)** | **7.44 ms** | **3.72 ms** *(6.73× faster)* |
| **Full stack `OPT-0001..0035` @ 10× ceiling (1280×720 phys, PGO v6, Moono `751dc92d`)** | **9.946×** | **9.998×** | **20.00 FPS (61.4 ms)** | **34.16 ms** | **7.45 ms** |

*(With `OPT-0024`–`OPT-0028`, `Sensor:PickupableSensor` drops **-58.1%** (`3.27 → 1.37 ms/frame`), `BrainScheduler` drops **-47.6%** (`4.50 → 2.31 ms/frame` — faster at 6× than stock Moono at 3× `2.81 ms`), `radiation` drops **-21.4%** (`2.38 → 1.87 ms`), and `OPT-0026` Red-Black 4-stripe `rayon::join` + PGO v4 cuts native `update_data` wall-clock to **`13.35 ms/step`** (`max 18.26 ms`) and pushes the 10× ceiling to **`9.565×` avg / `9.614×` peak**. Back-to-back matched-game-time soak on `ice-city.sav`: **6.003× @ 38.59 FPS (`p95 34.27 ms`)** vs stock Moono **3.000× @ 36.83 FPS (`p95 37.09 ms`)** with 0.00%–0.017% delta across dupes, stress, kcal, gas/liquid/solid mass, and temperature.)*

## License & Third-Party Notices

Original code, mods, tools, scripts, and benchmark harnesses in this repository are licensed under the [MIT License](LICENSE).

This repository does **not** redistribute any game files, binaries, or upstream source trees; setup scripts fetch upstream dependencies directly:
- **Oxygen Not Included** is © Klei Entertainment. This project is unofficial and not affiliated with or endorsed by Klei Entertainment.
- **[ONI Moono](https://github.com/tigin-backwards/oni-moono)** is **All rights reserved**.
- **[ONI-SimDLL_Rust](https://github.com/KeringFa/ONI-SimDLL_Rust)** carries no upstream open-source license (all rights reserved by default).
- **[Fast Track](https://github.com/peterhaneve/ONIMods)** is MIT, Copyright (c) 2024 Peter Han. `src/BrutalOni.Perf/PerfMod.cs` contains code ported from it; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- Patch files under `patches/` are not covered by the MIT License. They modify the projects above and quote lines of their source, which remain the property of their respective authors.
