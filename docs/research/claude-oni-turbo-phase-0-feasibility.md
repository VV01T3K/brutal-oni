<!--
Source: archived Claude conversation (embedded document)
Archived: 2026-11-25
-->

# ONI Turbo — Phase 0 Feasibility Report: Verified Landscape, Bottlenecks and a Revised Plan (24 Nov 2026)

**Bottom line: do not build a new engine. ONI Moono already exists and already did the hardest part of "ONI Turbo" (a .NET 10 CoreCLR runtime on BRUTAL running Klei's unmodified DLLs, with 40+ verified tweaks). What it does not speed up is the native C++ simulation (SimDLL), and nobody has yet raised ONI's *game-time ceiling* above speed 3. The worthwhile project is therefore narrow: a measurement harness for game-seconds per real-second, an optional higher-speed mode, and, only if profiling proves the sim step is the critical path, exact-behaviour work on the native sim.**

## TL;DR

- **Moono is real, active and measured, but it raises frame rate, not the game's speed ceiling.** Its current README reports a late-game colony at speed 3 at "about 11 fps in the original, about 136 in Moono" (earlier versions said 88), and a mid-game colony going from about 28 to 126 fps. ONI's speed 3 is a fixed 3× game-time rate, so once frames keep up, the extra fps does not make cycles pass faster. Moono's licence is "All rights reserved", so contribute to it rather than fork it.
- **None of the projects support the same live build.** The live game is U60: U60‑763796 was released 19 Nov 2026, and U60‑764025 is most likely a hotfix released after it. Fast Track crashes on U60 (open issue #753). The Salacious SimDLL replacements support only build 744825. KeringFa's SimDLL_Rust claims U60 support and has been run together with Moono. The only stack that is current today is Moono plus, optionally, SimDLL_Rust.
- **The recommended path is a small project, not a nine-module overhaul.**
  1. Build a harness that measures game-seconds per real-second separately from fps.
  2. Profile your own saves under Moono to see whether the managed frame, the sim step or the brain/pathing quota is the binding limit.
  3. Add an optional speed 4–10× mode with brain-quota scaling.
  4. Only then consider native-sim work, based on oni-sim-vanilla (MPL‑2.0, exact, diffsim-tested) re-synced to U60.

  Fast Track adds little on top of Moono and is currently broken.

## Key Findings

### 1. Verification status of every named project

| Project | Status | Repo / source | Latest visible activity | Notes |
|---|---|---|---|---|
| ONI Moono | **VERIFIED** (README and docs read) | github.com/tigin-backwards/oni-moono | Release v2026.11.21.01; automated releases on 22 Nov; 1,105 commits; earlier tags v2026.11.04.01 (66b5f36), v2026.11.09.02 U60 beta (de4679e) | .NET 10 CoreCLR on BRUTAL; Windows and Linux; OpenGL 4.5 needed (Vulkan path also exists); "All rights reserved" |
| BRUTAL | **VERIFIED** | github.com/ahwootech/BRUTAL | Updated 12 Nov 2026; 6 commits; 50 stars | C# framework, MIT-based licence plus attribution; "no editor, no scene graph and no renderer" |
| RimWorld Waylith | **DOCUMENTED** | Ludeon Steam announcement, 12 Oct 2026 | 1.7 on the *unstable* branch; main branch still 1.6 | In-house Ludeon engine built on BRUTAL; claims 2–4×, and 2.2× on a stress-tested late colony |
| oni-sim-replacement | **DOCUMENTED** (release notes) | github.com/Salacious-Oni-Dev/oni-sim-replacement | v0.1.0-alpha.2, 12 Oct, 027fb67 | MPL‑2.0; Windows x64 only; **build 744825 only** |
| oni-sim-vanilla | **DOCUMENTED** | github.com/Salacious-Oni-Dev/oni-sim-vanilla | v0.1.0-alpha.2, 12 Oct, af528bf | "Frozen"; every diffsim scenario matches build 744825 |
| Fast Track (ONIMods) | **DOCUMENTED / partly VERIFIED** | github.com/peterhaneve/ONIMods/tree/main/FastTrack | Beta 0.18.6.0, 26 Oct (38dfc8c); repo README "Last tested on game version: U59-737790" | Crashes on U60 (issue #753, opened 20 Nov; on 21 Nov a second user confirmed it with "No mods active, no DLCs active"; still open) |
| Fast Save | **DOCUMENTED** | same repo | Issue #748: "U60 update incoming breaks FastSave" | Overlaps Moono's save tweaks |
| PLib | **DOCUMENTED** | same repo | PLib 4.26, 15 Nov: "Update PLib for U60" | Shared library; updated for U60 before Fast Track was |
| romen-h/ONI-ModLauncher | **VERIFIED exists** | github.com/romen-h/ONI-ModLauncher | Latest release 2025.3.8.12104-beta (8 Mar 2025); .NET 8 | Mod manager only, with no performance role; no release in about 20 months |
| 7BitDucky/ONI-Mod-Launcher | **NOT FOUND (UNVERIFIED)** | — | Searches returned nothing | Treat as nonexistent or private until you can show it exists |
| KeringFa/ONI-SimDLL_Rust (not on your list, but relevant) | **DOCUMENTED** | github.com/KeringFa/ONI-SimDLL_Rust | RC-4.1, 21 Nov (12c0a8a); targets build 764025 | README says "For testing only"; no licence visible |
| CycleTrim / OniSim (LIghtJUNction/OniMods) | **DOCUMENTED (experimental)** | github.com/LIghtJUNction/OniMods | cycletrim-v0.3.4 prerelease, 23 Sep | The Rust/GPU sim is opt-in and fails closed; its own issues say the GPU path is not in the production tick |

**Correction to your premise:** "RimWorld 1.7 Waylith" is not a BRUTAL demo, and Moono is not part of it.
- Waylith is Ludeon's in-house engine. Both the BRUTAL README ("Ludeon built their Waylith engine on it to move RimWorld off Unity") and Ludeon ("thanks to RocketWerkz, whose Brutal framework helped make Waylith possible") say it is built on BRUTAL.
- Moono is an unrelated, unofficial project that also uses BRUTAL. The only connection is the shared framework and the same "replace Unity under the game's own code" strategy (**DOCUMENTED**).
- I did not verify anything specific about RimWorld's 1.6 optimizations.

### 2. Architecture map and compatibility

```
            Steam launch options ──► OniMoono.exe (native host)
                                         │
             ┌───────────────────────────┴───────────────────────────┐
             │ .NET 10 CoreCLR (replaces Unity's Mono)                │
             │  Moono "UnityEngine" reimplementation (clean-room)     │
             │  └─ BRUTAL: interop, GLFW/SDL, OpenGL/Vulkan bindings, │
             │     memory, collections, job system                    │
             │  Klei Assembly-CSharp + Harmony (loaded as shipped,     │
             │  patched at load where Mono/.NET differ)                │
             │   ├─ Moono Tweaks (Harmony patches, per-tweak IDs)      │
             │   ├─ Workshop mods incl. Fast Track / PLib (Harmony)    │
             │   └─ P/Invoke ──► SimDLL (native C++, Klei)             │
             │                  or replacement: SimDLL_Rust (U60) /    │
             │                  oni-sim-replacement|vanilla (744825)   │
             └────────────────────────────────────────────────────────┘
```

- **Moono** replaces the *Unity layer*, not the game. In its own words: "Moono runs Klei's original DLLs, patched at load where Mono and .NET differ. Everything they need from Unity is reimplemented here."
  - It "can't ship as an ordinary Harmony mod" and installs through Steam launch options (**VERIFIED**, README).
  - Its licensing doc lists the SimDLL as "Not Unity's", so it is loaded as is (**DOCUMENTED**).
- **The native sim is outside Moono's reach.** In the README's words: "the game's C++ simulation itself, which Moono doesn't speed up (particularly on very large custom maps)" (**DOCUMENTED**).
- **SimDLL replacements** are drop-in native libraries behind the same P/Invoke ABI.
  - Salacious generates `abi/sim_abi.h` from the installed game on first build, and the vanilla build "fails if they [message layouts] changed" (**DOCUMENTED**).
  - SimDLL_Rust is loaded as a mod and takes over SimDLL at load time. RC‑3.1 specifically made this work when "a third-party player (like oni-moono)" launches the game (**DOCUMENTED**).
- **Fast Track** is a Harmony mod; it runs on either runtime when it runs at all.

**Can they work together today?**

| Combination | Status | Evidence |
|---|---|---|
| Moono + SimDLL_Rust (U60) | **DOCUMENTED working** | Oni-moono issue #105 reports measurements of "Moono only + sim replacement"; SimDLL_Rust RC-3.1 added a loader path for Moono |
| Moono + Fast Track | **DOCUMENTED compatible in principle; currently blocked** | Moono detects Fast Track patches and its overlapping tweaks step aside. Fast Track crashes on U60 (#753) |
| Moono + Salacious replacement | **INFERRED possible on Windows; blocked by build** | Salacious supports build 744825 only, and "The installer refuses any other build" |
| All three on one build | **Not possible today** | No shared supported build |

**Current ONI build:**
- U60‑763796 was released 19 Nov 2026 (community wiki, **DOCUMENTED**).
- SimDLL_Rust RC‑4.1 and Moono issue #105 both target U60 build 764025.
- An issue in modo-lv/oni-mods calls U60-764025-SCRPN "the newest released build at time of writing". So 764025 is most likely a hotfix released after 763796 (search snippet only).
- Check the build string in your own Player.log.

**Klei's official U60 performance changes (DOCUMENTED, U60 patch notes):**
- "Significant number of memory allocation optimizations to overlays, sidescreens, and other internal systems to reduce frequency of garbage collection".
- "Improved smoothness of frame rate by enabling Incremental Garbage Collection". Klei's JarrettM said on the Klei forums that incremental GC first "slowed down the average frame time by roughly 15%… it's currently 5% slower, and we offset that through general optimizations". In the same thread, Moono's author wrote "On U60, those GC pauses are all gone."
- "Fixed memory leaks related to pathfinding and loading another save".
- Much faster Consumables/Priorities scrolling.

A user in the Fast Save issue tracker claims U60 gives "20-50% performance improvement". That figure is anecdotal and unmeasured.

### 3. Inventory of existing optimizations: overlaps and conflicts

**Moono (VERIFIED from TWEAKS.md; gains are the author's measurements, not reproduced by me):**

- **Runtime.**
  - CoreCLR replaces Mono. The default GC is Server GC with DATAS.
  - The README says GC pauses are "about a quarter as long". Memory use is higher ("around 11GB resident compared to 7GB").
  - The engine answers "over a million small engine calls every frame … about 15× faster than Unity".
  - The README claims the same game code runs "3–4.5× faster before any tweaks, and up to 13× faster with them".
- **Saving.**
  - Tweaks: `fast-serialization`, `fast-save-type-checks`, `fast-save-compression` (.NET zlib; files about 14% larger), `background-save`, `no-save-gc` and `post-load-gc`.
  - Measured autosave freeze: about 26 s to about 2.3 s in the original README. The current README says "the original freezes for about 25 s, Moono for about 2.1 s".
- **Simulation-side managed code:**
  - `fast-jobs`: +11% fps from waking only the workers that are needed.
  - `fast-conduit-sorts`, `fast-conveyor-paths`, `fast-partitioner-*`, `fast-offset-tables`, `fast-smi-lookups`.
  - `compact-nav-links` and `paged-path-grids`: memory savings with the same reads.
  - `direct-rail-bridges`: bridge update 2.56 to 1.46 ms per game second.
  - `fetch-by-cell` (off by default): fetch updates 3.1–3.4 to 0.4 ms.
- **Gameplay-affecting but on by default:**
  - `path-probe-repair`: incremental path probes; may pick a different route of equal cost.
  - `instant-reachability`: the same answers, up to 1 s sooner.
  - `direct-rail-bridges`.
  - `lazy-table-refresh`.
- **Off by default:** `sim-step-pace` (112 to 220 fps at speed 1), `brain-rate` and `off-screen-conveyors`.
- **Rendering:** `fast-anim-batches`, `fast-symbol-overrides`, `fast-anim-events`, `fast-overlays` (temperature overlay about 40% cheaper) and `fast-overlay-textures`.
- **Correctness discipline:**
  - Every exact tweak has an `ONI_TWEAK_VERIFY=1` mode. In it, the game's own code runs as well and the two results are compared "bit for bit where the result is data".
  - The QA verify stage runs a late-game colony for at least 10 game minutes with every overlay.
  - Each tweak declares the game members it depends on, so a game update disables that tweak rather than crashing the game.

**Fast Track's significant optimizations.** These are **DOCUMENTED** from Peter Han's forum changelog, Moono's overlap notes and secondary code summaries. I could not read the source this session, so the Harmony targets are as reported by those sources.

1. **Async brain updates.** `AsyncBrainGroupUpdater` takes over the work of `BrainScheduler`. Duplicant and critter brain work moves to background threads.
2. **Background room probing.** `BackgroundRoomProber` replaces the cost of `RoomProber.Sim1000ms`, removing freezes when buildings change.
3. **Fast Reachability.** `FastGroupProber` replaces `MinionGroupProber` scans. Per Peter Han: "Reachability checking for chores and debris only occurs when necessary, and work is hoisted to background threads."
4. **Fetch/pickup.**
   - A prefix on `FetchManager.FetchablesByPrefabId.UpdatePickups`, applied only when `FastUpdatePickups` is on and Efficient Supply is absent.
   - There is also "Reduce Debris Checks" / "Optimize Debris Collection". Users reported it ignoring storage priorities ("After I unchecked 'Reduce Debris Check' it has started working properly"). That is a correctness risk.
5. **Auto-sweeper batching.** `SolidTransferArmUpdater`, moved to background threads.
6. **Path Cache.** Patches the `NavGrid` constructor. It replaces `NavGrid.UpdateGraph()` with a dirty-cell updater that removes duplicate cells using a pooled BitArray.
7. **Background pathing.** Patches `PathProber.Run` / `WorkOrder.Execute`. Moono says it "only wraps two PathGrid methods in locks" for thread safety.
8. **Animation.** Patches `KAnimBatch.UpdateDirty`. It freezes animations whose frames are all identical, skips some off-screen updates, and fixes "a large memory leak" by properly destroying batches.
9. **Allocation reduction.** Ryu number formatting, side screens, item updates, achievements, and DLCManager/ElementLoader caching.
10. **Assorted subsystems:** plant fertilization and irrigation monitors, critter eating, Radbolt travel, the Starmap, and No Splash (patches the gravity step).
11. **Instrumentation.** The "Debug Metrics" option logs profiling data and lowers performance.

**Overlap/conflict matrix (DOCUMENTED from Moono's TWEAKS.md unless stated):**

| Subsystem | Moono | Fast Track | Resolution |
|---|---|---|---|
| Path probing | `path-probe-repair` | Cache Paths | Moono stands down while Cache Paths is on |
| Reachability | `instant-reachability` | Fast Reachability | Moono stands down |
| Fetch | `fetch-by-cell` | Optimize Debris Collection / Reduce Debris Checks | Moono stands down |
| Partitioner, conduit sorts | `fast-partitioner-events`, `fast-conduit-sorts` | Scene-partitioner locks | Moono steps aside "while Fast Track … is active" |
| KAnim batches | `fast-anim-batches` | KAnimBatch.UpdateDirty | Flagged as a high-grade overlap |
| Gravity | `off-world-fallers` | No Splash | Moono stands down for anything other than a postfix |
| Save writing | `fast-serialization` | Fast Save "Use Delegates" | Moono keeps the game's writer for the report history |
| Brains | `brain-rate` | Async brains | Not documented. **HYPOTHESIS:** they interact, so test the pair |

**Net effect:**
- With both installed, Moono hands the contested subsystems to Fast Track's versions, which are older, tuned for Mono and sometimes not exact.
- Moono's author says "you should not expect to see any additional gains from enabling e.g. Fast Track/Fast Save".
- A forum user reported lower fps with Moono than with Fast Track alone (**anecdotal, unexplained**).
- Other users report running Moono + SimDLL_Rust + Fast Track together.

**Other ONI performance work found:**
- KeringFa SimDLL_Rust: region-level parallel sim, claimed bit-exact. Its PerfProbe diagnostic mod times engine methods per frame.
- CycleTrim: Harmony hot-path patches plus an experimental Rust/wgpu sim.
- abyss7/oni-mods: an architecture write-up and native function hooks.
- Efficient Supply (Peter Han).
- romen-h `kanim-explorer`, a KAnim viewer and editor.
- Salacious `oni-dev-environment`: makes a debuggable game copy and re-enables Klei's KProfiler inside SimDLL.

### 4. Known and likely bottlenecks, with evidence

**Architecture facts (DOCUMENTED, abyss7/oni-mods and Moono):**
- Almost all logic runs on the main thread: state machines, Sim/Render buckets, brains, KAnim and UI.
- Parallel jobs go through `GlobalJobManager.Run`, and the main thread waits for them. These include ConduitFlow, FetchManager, chore precondition checks, nav-grid updates, PropertyTextures and auto-sweepers.
- `BrainScheduler` updates **1 duplicant brain and 5 critter brains per frame** in rotation.
- The native sim runs on its own threads and exchanges data through FrameSync. Reachability runs in `AsyncPathProber`.
- The game "steps its simulation five times a second, each step 0.2 s of game time (`Game.SimEveryTick`)", with 12 sub-ticks between steps.

| Bottleneck | Evidence | Strength |
|---|---|---|
| Mono runtime and Unity engine-call overhead | Moono: about 11 fps to 88–136 fps on the same save; "3–4.5× faster before any tweaks" | Strong (single author, same machine, back to back) |
| Native sim step wait | `sim-step-pace`: frame waits "a median 25 ms" for the running step on a large modded colony; "the sim's CPU about 160 → 38 ms a step" once redundant zero-time calls were removed | Strong for that save; shows the sim is a major cost |
| Native sim internals | SimDLL_Rust: the post-process main loop is "80%" of that stage and germ growth only 10%. Beyond about 4 threads on 8 cores, returns turn negative ("7 threads is 7% slower than 4") because of memory bandwidth | Moderate (author's numbers) |
| Fetch/pickup scans | Moono: a colony with 33,600 fetchable items in 3,600 cells; fetch updates take 3.1–3.4 ms each | Strong |
| Brains and pathfinding | Fast Track and Moono both target them heavily; Moono's repair verify checked about 10,700 repairs | Moderate (no isolated share of frame time) |
| Debris and falling objects | 17,539 stuck fallers made the gravity step "4.4 ms of a 35 ms frame" | Strong but save-specific |
| Saves and GC | Autosave freeze of 26 s; GC hitches; Klei turned on incremental GC in U60 | Strong |
| Rendering: KAnim chunk crossing | Oni-moono #105 (KeringFa; U60 764025; 12 worlds, 143,456 simulated cells): "~100-130 ms hitch each time the visible area crosses a 32-cell chunk boundary" | Moderate (one report) |
| UI tables | Consumables refresh 22.0 to 1.7 ms with 200 Duplicants | Strong, but only matters with the screen open |

**Key interpretation:**
- At speed 3, game time is capped at 3× real time. Moono's vent analysis implies the speed multipliers are 1×, 2× and 3×.
- Moono's "Accurate timing at low FPS" tweak exists because "at low frame rates or high game speeds, animations, timers and automation" fall behind in the original.
- So below the frame rate needed to sustain speed 3, fps limits sim throughput. Above it, more fps buys nothing.
- On Moono's late-game save (88–136 fps at speed 3) the binding limit is the **speed setting itself** (**INFERRED**).
- "More game time per real second" therefore needs higher speed multipliers. That is where the sim step (about 5 steps per game second) and the fixed per-frame brain quotas become binding.

### 5. Ranked transferable techniques (applicability to ONI)

The external-project claims below come from general engineering knowledge and were **not re-verified this session**, except Noita (**DOCUMENTED**, 80.lv summary of the GDC talk) and Waylith (**DOCUMENTED**). They are labelled INFERRED.

| Rank | Technique (source) | ONI target | Complexity | Correctness risk | Notes |
|---|---|---|---|---|---|
| 1 | Runtime swap to a modern JIT/GC (Waylith; Moono already did it) | Whole managed side | Done | Low (Moono verify modes) | Already captured; don't redo |
| 2 | Incremental/event-driven recomputation instead of polling (RimWorld RocketMan/Performance Fish-style caching; Moono `instant-reachability`, `path-probe-repair`) | Reachability, fetch, path probes, offset tables | Medium | Medium: tie-breaking and ordering change | Highest remaining managed-side lever; verify by running both paths in a shadow mode |
| 3 | Active-cell sets and dirty rectangles (Noita's "64×64 chunks", each with "a dirty rect"; Factorio-style sleeping entities) | Native sim: skip settled cells; gravity components; conduits | High (native) | High: ONI's sim updates every cell each tick, and skipping must be provably a no-op | Only with diffsim-grade differential testing |
| 4 | Checkerboard, conflict-free parallel passes (Noita: chunks in alternating passes, a pixel may reach 32 px outside its chunk) | Native gas/liquid/thermal stencils | High | High: update order is part of ONI's semantics; SimDLL_Rust chose world-level parallelism instead | Expect memory-bandwidth limits (SimDLL_Rust measured them) |
| 5 | Fixed quotas scaled by game speed (RimWorld adaptive ticking) | `BrainScheduler` 1+5 brains per frame | Low | Medium: changes decision latency per game-second | Required for any speed above 3× |
| 6 | Hierarchical pathfinding (HPA*) / connectivity components | Reachability ("can any dupe reach X") | High | Medium-high: ONI paths depend on nav types, doors, suits, critter abilities | Cheaper win: component labels for reachability-only queries |
| 7 | Incremental network rebuilds (Factorio electric/fluid networks) | Conduit, solid-conveyor, power and automation graphs | Medium | Medium | Moono's `fast-conveyor-paths` is an instance |
| 8 | Allocation-free collections, stat caching, assembly preprocessing (Performance Fish, Prepatcher) | Hot managed paths | Medium | Low-medium | Fewer gains on CoreCLR; Moono's Server GC already absorbs much of the GC cost |
| 9 | Timing wheels for Sim200ms/Sim1000ms buckets | Update dispatcher | Medium | Medium: ordering within a bucket matters | Wait until a profile shows dispatch overhead |
| 10 | SIMD stencils (Lithium/C2ME-style data-oriented rewrites) | Thermal conduction in the native sim | High | High: floating-point reassociation breaks bit-exactness | Only with a strict "no reordering of FP ops" rule |
| 11 | ECS (Flecs/EnTT/DOTS), oneTBB, mimalloc | — | Very high | Very high | Doesn't fit: KMonoBehaviour objects and mod Harmony targets would be lost. Reject for a compatibility-first goal |
| 12 | Zstandard for saves | Save size and time | Low | Save compatibility breaks unless the original format is kept | Moono already moved compression to the background; low value |
| — | D* Lite, flow fields | Per-dupe pathing | High | High | **REJECTED** for now: ONI's per-dupe probes with suit and door state are poorly suited; incremental repair already exists |

Minecraft projects (Sodium, Lithium, FerriteCore, ModernFix, C2ME, Starlight, Alternate Current), Create: Sable, Dwarf Fortress, OpenTTD and OpenRCT2 were **not verified in this session**. Treat their mention as a design analogy only.

### 6. Technical blockers and legal/licence considerations

- **Build churn is the main technical blocker.** Every ONI update can break:
  - the SimDLL ABI and message layouts (Salacious's build "fails if they changed"; its installer refuses other builds);
  - Harmony targets (Fast Track #753; Better Info Cards' transpiler broke on U60‑763796).
- **The native sim is closed.** Exact work depends on clean-room reimplementations (Salacious, KeringFa) that lag behind game updates.
- **Determinism is not whole-game.**
  - Salacious states that the parts of the game above the sim ("collection order, work spread across threads, and random number generators called at different times") are not solved.
  - Moono found sim results that depend on frame rate (the geothermal vent bug).
  - Whole-game replay diffs will not be exact. Test at the sim level (diffsim) and at tweak level (verify mode).
- **Licences:**
  - Moono: "All rights reserved". You may *use* the releases; forking or modifying it requires the author's permission, although the README invites contributions ("Feel free to slop").
  - BRUTAL: MIT-based plus attribution (credits notice, logo before gameplay, ship NOTICE.txt), with the logo waived for non-profit projects.
  - Salacious SDK: MPL‑2.0 (file-level copyleft), a safe base for private modification.
  - SimDLL_Rust: no licence seen; treat as all rights reserved (**INFERRED**).
  - Klei's code and assets: no redistribution. Salacious publishes a COMPLIANCE.md against Klei's modding guidelines, which is a useful template.
  - Moono, Salacious and CycleTrim all state that development is AI-assisted; Moono is "artisanally crafted by Claude". Review its code as untrusted third-party code. Releases are unsigned, although attested by GitHub Actions.
- **Resources:** Moono uses more RAM (about 11 GB against 7 GB on a mid-game colony), needs OpenGL 4.5, and has no macOS support.

## Details

### 7. Prioritized optimization backlog

**B1 — Sim-throughput harness (do first)**
- *Subsystem:* measurement. *Current:* only fps counters exist (Moono `--frame-stats`, Fast Track Debug Metrics).
- *Proposed:* a Harmony mod that logs:
  - game time per real second;
  - sim steps per real second;
  - real seconds per cycle;
  - time blocked waiting for the sim;
  - the brain-update cadence per game-second.

  Use the game clock and `Game.SimEveryTick` / `StepTheSim`, and confirm the exact APIs with ILSpy.
- *Dependencies:* none; it runs on vanilla and on Moono.
- *Benefit:* it makes every other decision measurable (basis: there is no public game-seconds-per-real-second data at all).
- *Compatibility:* postfix-only and read-only. *Difficulty:* low.
- *Testing:* compare against a stopwatch over 10 cycles. *Confidence:* high.

**B2 — Optional higher game speeds (4×–10×)**
- *Subsystem:* time control. *Current:* the max is speed 3. Debug mode has a faster speed that players use (anecdotal "x10 speed from debug").
- *Proposed:* extra speed steps, with the frame rate permitted to drop while the sim steps run back to back.
- *Dependencies:* B1 and B3.
- *Benefit:* the only lever that raises game-time per real second once the game holds speed 3. On Moono's 88–136 fps late-game save, the managed side has roughly 30–45 fps of headroom above what speed 3 needs (**INFERRED**, unmeasured).
- *Compatibility:* changes no save data; it is a mechanic-adjacent option, so make it off by default. *Difficulty:* low–medium.
- *Testing:* B1 metrics plus diffsim-style colony-state comparisons at 3× and 6× over N cycles (expect divergence; check its magnitude). *Confidence:* medium.

**B3 — Scale brain and pathing quotas by game speed**
- *Subsystem:* BrainScheduler. *Current:* 1 duplicant and 5 critter brains per frame.
- *Proposed:* quota per *game* second rather than per frame. Pair it with Moono's `brain-rate` idea, which does the reverse (caps above 30 fps).
- *Evidence:* the quota is documented per frame, so at higher speeds brains get fewer updates per game-second (**INFERRED**).
- *Compatibility:* behavioural, so keep it optional. *Difficulty:* low.
- *Testing:* measure chore latency distributions at speed 3 and speed 6. *Confidence:* medium.

**B4 — Pipeline the sim step (sim-step-pace generalised)**
- *Subsystem:* managed↔native sync. *Current:* `UnsafeSim200ms` / `StepTheSim` makes the frame wait for the running step.
- *Existing:* Moono `sim-step-pace` (off by default; 112 to 220 fps; dug-tile feedback about 0.3 s later).
- *Proposed:* at speeds above 3, overlap sim step N+1 with managed processing of step N's results.
- *Compatibility:* timing changes (one-step latency), which is why it is optional. *Difficulty:* medium-high.
- *Testing:* the geothermal-vent class of bugs (state read at a different sub-tick) is the known failure mode, so audit every reader of per-step sim reports. *Confidence:* medium-low.

**B5 — Native sim profiling (prerequisite for any SimDLL work)**
- *Current:* Klei's KProfiler is in SimDLL but off. Salacious's dev environment re-enables it, and its library writes per-kernel timings to `sim_profile.log`.
- *Proposed:* capture kernel shares on *your* saves: on vanilla SimDLL at U60 if possible, otherwise at 744825 in the dev copy.
- *Difficulty:* low. *Confidence:* high that it is informative.

**B6 — Exact native-sim optimisation on an oni-sim-vanilla base (conditional)**
- *Proposed:* re-sync oni-sim-vanilla to the U60 ABI, then apply provably neutral changes:
  - memory layout;
  - removing no-op passes (SimDLL_Rust found a per-frame pass scanning 223k cells "for nothing");
  - world-level parallelism like SimDLL_Rust.
- *Approach:* every change must pass diffsim (exact output match on recorded scenarios).
- *Dependencies:* B5 showing the sim step is the critical path at the target speed.
- *Benefit:* the KeringFa/ONI-SimDLL_Rust repo description says "Region-level parallelism, bit-exact physics. Benefits multi-world colonies; single-world saves see almost none". Its RC-4.1 notes say memory bandwidth caps the gain at about 4 threads.
- *Compatibility:* preserves saves if exact; breaks on each game update. *Difficulty:* very high. *Confidence:* low-medium.

**B7 — Upstream exact tweaks to Moono instead of a separate patcher**
- *Candidates:* reachability via connected components, timing-wheel buckets, and the KAnim chunk-cross hitch (#105).
- *Rationale:* Moono already has verify mode, member fingerprints, overlap detection and per-tweak toggles. A parallel "Patcher" module would duplicate them.
- *Difficulty:* medium per tweak. *Confidence:* medium.

**B8 — Asset/texture work (deprioritised)**
- Texture compression and caches affect VRAM and load time, not sim throughput. Moono now honours the game's Low Res Textures option (about 1.4 GB less texture memory on a loaded colony).
- Never lossy-compress any texture written from sim data. PropertyTextures are computed at runtime by jobs (**DOCUMENTED** that they exist as jobs), so they are not shipped art to compress.
- *Confidence that this matters for sim speed:* low.

### 8. First feasibility experiments (small and decisive)

1. **E1 — Speed ceiling test.** On U60 with Moono defaults, run your largest save at speed 3 for 5 cycles with B1 logging.
   - If game-seconds per real second is about 3.0, the game is speed-capped and B2/B3 are the priority.
   - If it is below 3.0, find out what blocks it (E2).
2. **E2 — Frame decomposition.** Run Moono `--frame-stats` on the same save and record the sim-wait share against managed update and render.
3. **E3 — Sim pace A/B.** Toggle `sim-step-pace` at speed 1 and at speed 3 and record both fps and game-seconds per real second.
4. **E4 — Unlocked speed probe.** Use the debug fast-speed mode under Moono for 2 cycles and measure achieved game-seconds per real second and frame times. This gives the real headroom.
5. **E5 — SimDLL_Rust A/B.** On a multi-asteroid save and a single-asteroid save, compare Moono against Moono + SimDLL_Rust using the B1 metrics. Also verify the RC-4.1 build number matches your install.
6. **E6 — Tweak verify run.** Run `ONI_TWEAK_VERIFY=1` for 10 game minutes on your save to confirm the exact tweaks are exact with your mods.
7. **E7 — Brain cadence.** Log brain updates per game-second at speeds 1, 3 and the debug speed to confirm the quota hypothesis behind B3.
8. **E8 — Toolchain viability.** Build oni-sim-vanilla against a 744825 dev copy (oni-dev-environment) and run one diffsim scenario. This tells you whether exact native work is practical for you at all.

### Benchmarking and correctness methodology

- **Metrics:**
  - game-seconds per real-second (the primary metric);
  - real seconds per cycle (600 game s);
  - sim steps per real second;
  - frame-time p50/p99;
  - GC pause max;
  - peak RSS.

  Report fps only as a secondary metric.
- **Protocol:**
  - Use the same save and camera position.
  - Pause-load-unpause, then discard the first 60 s (Moono's `post-load-gc` shows a collection about a minute into play).
  - Average over 10 s blocks, alternating configurations as Moono's author does.
- **Tools:**
  - On Moono (CoreCLR): dotnet-trace, PerfView and Tracy apply.
  - On vanilla Unity Mono, the .NET diagnostics stack does not apply (**INFERRED**). Use Harmony timing probes (KeringFa's PerfProbe pattern, Fast Track's Debug Metrics) and native profilers (VTune/uProf) for SimDLL.
  - RenderDoc for rendering (BRUTAL ships RenderDoc bindings).
  - ILSpy/dnSpyEx for reading Assembly-CSharp, which is acceptable for personal analysis; don't redistribute decompiled code.
  - Mono.Cecil/Harmony for patches.
- **Correctness:** use three layers, and don't expect whole-game bit-exact replay.
  1. diffsim for the native sim (exact match).
  2. Shadow/verify mode for managed tweaks (Moono pattern).
  3. Colony-level statistical comparison over cycles for anything nondeterministic.

**Initial 8-configuration matrix** (V = vanilla runtime, M = Moono, FT = Fast Track, SR = sim replacement):

| # | Runtime | FT | SR | Feasible on U60 today? |
|---|---|---|---|---|
| 1 | V | – | – | Yes (baseline) |
| 2 | V | ✓ | – | **No**, FT crashes (#753) |
| 3 | V | – | SimDLL_Rust | Yes (claimed) |
| 4 | V | ✓ | SimDLL_Rust | No (FT) |
| 5 | M | – | – | Yes |
| 6 | M | ✓ | – | No (FT); retest when FT updates |
| 7 | M | – | SimDLL_Rust | Yes (documented in #105) |
| 8 | M | ✓ | SimDLL_Rust | No (FT) |

To include the Salacious libraries you need a 744825 install; whether Klei keeps that build available as a Steam beta is **UNRESOLVED**.

### Which SimDLL base for exact-behaviour optimisation?

**oni-sim-vanilla** is the better base.
- It is "frozen" to match the game and "receives fixes for differences from the game's own SimDLL.dll and nothing else".
- It is diffsim-checked, MPL‑2.0 and documented.

**oni-sim-replacement** deliberately diverges.
- Alpha 2 names one change: "A liquid cell handed to the game as a falling drop now keeps what a neighbour poured into it earlier in the same sweep; the game's library deleted that liquid". It is reversible with `FlowKeepInflow`=0.
- It also adds opt-in physics and new save-format versions.

**SimDLL_Rust** is the only U60-current option, but it is closed-licensed and "For testing only". It has also had exactness bugs: RC‑4.1 fixed tile strength being zeroed on "151,153" cells.

## 9. Independent architecture critique (skeptical reviewer)

- **Is Moono the right foundation?**
  - For *using*, yes. It is the only project with measured gains on current builds, daily releases, verify modes and overlap detection.
  - For *building on*, no: "All rights reserved", a single maintainer, a 3-star repo, AI-generated code, and a reimplementation of Unity that must track every game update.
  - Use it as an upstream dependency, contribute tweaks to it, and keep your own code as Harmony mods that also run on vanilla.
- **Is replacing SimDLL worth it?** Not yet. The evidence is mixed.
  - The sim step is expensive on large modded colonies (160 ms of CPU a step before `sim-step-pace`).
  - But the only parallel rewrite reports gains only on multi-world saves and a memory-bandwidth ceiling.
  - The clean-room libraries are one build behind, and each update can break them.
  - Do B5 first.
- **Does Fast Track add value on top of Moono?** Currently no.
  - It is broken on U60.
  - Where it overlaps, Moono hands its own exact versions over to Fast Track's.
  - Moono's author expects no additional gain.
  - Fast Track's value is as a design reference (async brains, background room probing).
- **Is the nine-module architecture (Runtime/Sim/Core/Scheduler/Assets/Memory/Patcher/Profiler/Manager) unnecessary complexity?** Yes.
  - Runtime, Memory and Assets are already Moono's job.
  - Patcher duplicates Harmony plus Moono's tweak framework.
  - Manager duplicates Steam launch options and the mod list.
  - What remains is one **Harmony mod** (Profiler + Scheduler/speed options) and, optionally later, one **native sim fork**. That is two artefacts, not nine.
- **Simpler alternatives:**
  - Moono defaults and nothing else.
  - Moono + SimDLL_Rust for multi-world saves.
  - Player-side hygiene: consolidate debris, avoid needless excavation, and remove stuck fallers.
  - Wait for Unity's CoreCLR move. Moono's author notes "most of the wins come from CoreCLR itself", which "should bring to the original game too, eventually".

**Risk register**

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| ONI update breaks Moono / SimDLL replacements | High (several U60 builds in 3 weeks) | High | Pin the game build per experiment; keep a vanilla fallback |
| Moono abandoned or relicensed | Medium | High | Keep your mods runtime-agnostic (Harmony on vanilla too) |
| Speed >3× causes gameplay divergence | High | Medium | Off by default; document it as mechanic-adjacent |
| Non-exact tweaks corrupt the colony silently | Medium | High | Verify/shadow modes; save backups |
| Determinism assumptions wrong | High | Medium | Sim-level diffsim + statistical colony comparison |
| Memory pressure (11 GB vs 7 GB) | Medium | Medium | Moono "Low memory" GC option |
| Licence violation by forking Moono or SimDLL_Rust | Medium | High | Contribute upstream; base forks only on MPL/MIT code |

**Revised priorities:** B1 → E1–E4 → B2+B3 → B5 → (conditional) B4, B6 → B7 → B8.

## Recommendations

1. Install Moono on U60 and treat it as your runtime; don't rebuild it.
2. Write the B1 throughput harness and run E1–E4 on your own saves before writing any optimisation.
3. If E1 shows you are capped at 3×, the project is about **optional higher speeds plus quota scaling** (B2/B3). That is weeks of work, not months.
4. Pursue native-sim work only if E2/E4/B5 show the sim step is the critical path. Base it on oni-sim-vanilla with diffsim as the gate.
5. Drop Fast Track from the default stack until it supports U60. Re-test configuration 6 when it does.
6. Abandon the nine-module plan in favour of one Harmony mod plus an optional sim fork.

**Overall verdict:** worthwhile as a focused, measurement-first project on top of Moono. Not worthwhile as a from-scratch engine or a general overhaul: most of the achievable managed-side gain has already been taken and measured by others.

## Caveats

- Most performance numbers here are project authors' own measurements on their machines. None were reproduced in this research. All are DOCUMENTED, not VERIFIED.
- I could not read Fast Track's source this session. Its Harmony targets come from Moono's overlap documentation, Peter Han's changelog and secondary summaries.
- GitHub rate limits blocked full reads of several pages, so these details rely on search snippets:
  - the SimDLL_Rust RC-4.1 performance section;
  - the oni-sim-vanilla release notes;
  - KPROFILER.md;
  - diffsim internals.
- U60 build numbers: 763796 is the release listed on the community wiki. 764025 is targeted by SimDLL_Rust RC‑4.1 and Moono issue #105, and called "the newest released build at time of writing" in a modo-lv/oni-mods issue. So 764025 is most likely a later hotfix.
- 7BitDucky/ONI-Mod-Launcher could not be found.
- The transferable-technique ranking (RimWorld/Factorio/Minecraft) is engineering judgement, not verified claims about those projects.

## 10. Open questions for you

1. Which exact ONI build does your Player.log show (763796, 764025 or later), and which DLCs are active?
2. What hardware and OS do you run?
   - OS: Windows or Linux (the Salacious libraries are Windows-only).
   - CPU: core count and cache.
   - RAM: Moono wants headroom above 11 GB on big colonies.
   - GPU and driver: OpenGL 4.5 or Vulkan.
3. Do your target saves have one asteroid or many? This decides whether region-parallel sims help. Roughly what cycle count, duplicant count and debris count?
4. Will you accept speed above 3× as an optional, non-vanilla mode? If not, the remaining headroom on Moono is small.
5. Do you need to support a heavy mod list (which mods), or just vanilla plus DLC?
6. Are you willing to keep a pinned older game build (for example 744825) for native-sim work, and to contribute upstream to Moono under its terms?
