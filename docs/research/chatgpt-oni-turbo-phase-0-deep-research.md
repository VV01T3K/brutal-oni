# ONI Turbo Phase 0 Deep Technical Research

## Executive assessment

The core idea is technically credible, but the architecture should be narrower and more evidence-driven than our earlier discussion implied. The strongest currently verified foundation is **Moono as the alternate runtime/Unity compatibility layer plus targeted managed-code optimization**, not “Moono + every optimization mod + a radically rewritten SimDLL.” Moono currently runs ONI’s original managed assemblies on **.NET 10 CoreCLR**, reimplements the Unity surface ONI actually uses, supports Steam installations on Windows and Linux, and as of its current documentation targets the **U60 generation** of ONI. Its current renderer can use **Vulkan 1.3, with OpenGL 4.5 as a fallback**; older Moono measurements that describe a “GL thread” therefore describe particular test configurations rather than the only graphics backend. citeturn798766view0turn100723search0

The strongest evidence against prioritizing a new native simulation comes from Moono’s own profiling. In a heavily developed cycle-17,000 colony with roughly 62,000 buildings, 90,000 animated objects and 1,186 critters, a Moono frame profiled at about 7.7 ms spent roughly **2.34 ms in `Game.SimEveryTick`, but only ~0.04 ms of `Game.StepTheSim` inside SimDLL**. The remaining cost was dominated by managed state machines, object traversal, brains, animation, UI and similar systems. Moono’s author explicitly concludes that about two thirds of the remaining frame cost is game logic spread across many object-oriented systems. citeturn477345view1turn781482search0

That does **not** mean SimDLL optimization is useless. Moono also warns that the native simulation can become the limiting factor on exceptionally large custom worlds, and the open simulation projects give us unusually good instrumentation and differential-testing infrastructure. It means that **Turbo Sim should begin as a correctness and profiling project, not as the main performance project**. citeturn798766view0turn807297search1

The second major correction is that **`oni-sim-replacement` is not the appropriate default “performance SimDLL.”** Its current Alpha 2 intentionally adds new mechanics including liquid depth pressure, multiple diseases per cell, odour, smoke, gas-mixture behavior and other simulation extensions. For a vanilla-equivalent performance platform, the frozen **`oni-sim-vanilla`** tree is the better starting point because its stated purpose is to reproduce Klei SimDLL behavior, and its `diffsim` corpus currently matches Klei build **744825** tick-by-tick except for one documented Neutronium/NaN quirk. citeturn529102search0turn807297search1

The third correction is version compatibility. ONI’s November 19, 2026 Quality of Life update is now public and includes major official performance work: incremental-GC compensations, faster asset and POI loading, faster world generation, reduced closed-screen overhead, chore optimization around swept items, overlay improvements, pathfinding/load memory-leak fixes, timelapse improvements, lazy vista loading and atlas-memory work. The official changelog includes changes for build **764025**. Moono’s published controlled U60 benchmark, however, is pinned to **763023**, while both open SimDLL projects’ released binaries target **744825 / U59**. Therefore there is currently **no verified common released binary baseline combining current U60 + Moono + open SimDLL replacement**. citeturn312825search1turn807297search2turn807297search0

The architectural recommendation is therefore:

**U60 vanilla ONI → Moono → Moono exact tweaks → independently audited Fast Track patches → custom managed optimizations → external preprocessing/cache manager → only then native-sim optimization.**

The extended `oni-sim-replacement` belongs in a separate experimental profile, not the correctness-preserving main branch. This ordering follows measured bottlenecks rather than architectural ambition. citeturn477345view1turn653058search1


## Verified baseline and compatibility map

### Current versions and pinned research points

The following are the strongest reproducible version anchors available from primary repositories and official announcements as of **November 24, 2026**.

| Component | Pinned research point | Verified state |
|---|---|---|
| ONI public game | November 19, 2026 QoL update; changelog contains build **764025** | Current public U60-era build; exact locally installed build still must be read from the user’s installation. citeturn312825search1 |
| Moono U59 benchmark | release `v2026.11.13.02`, commit **`01c5dc35`**, ONI **744825** | Controlled performance data published by Moono. citeturn382594search0 |
| Moono U60 benchmark | release `v2026.11.13.03`, branch commit **`77a54e7b`**, ONI **763023** | Controlled performance data published by Moono; not the later 764025 official hotfix. citeturn382594search0 |
| Earlier Moono stable reference | `v2026.11.06.01`, commit **`4f383caa`** | Used for several detailed subsystem measurements. citeturn781482search0 |
| BRUTAL initial public release | tag `v2026.10.0`, commit **`c891422`** | Initial public source release. citeturn382594search1 |
| BRUTAL later release | `v2026.10.1`, commit **`4ac91e1`** | Fixes several initial package issues. citeturn382594search1 |
| Fast Track public beta | `FastTrackBeta`, commit **`25391f5`**, August 31, 2026 | Most recent indexed public beta release. citeturn382594search2 |
| PLib U59 update | PLib 4.25, commit **`b6f52b3`** | Explicitly updated for U59. citeturn382594search2 |
| oni-sim-vanilla | `0.1.0-alpha.2` | Windows only; released DLL targets build 744825. citeturn529102search1 |
| oni-sim-replacement | `0.1.0-alpha.2`, library API version 0.2 | Windows only; released stack targets build 744825 and intentionally changes simulation behavior. citeturn529102search0turn807297search0 |

I could verify exact commit identifiers for Moono’s published benchmark points, BRUTAL’s releases and Fast Track’s latest indexed beta. GitHub’s searchable pages did not expose an exact current HEAD SHA for both Salacious-Oni-Dev repositories in the available web interface, so **their Alpha 2 release tag is the reliable pin here; the first local Phase 0 command should record `git rev-parse HEAD` after cloning them**. Claiming a specific current SHA without that local clone would be fabricated. citeturn529102search0turn529102search1

### Platform and runtime architecture

Moono currently supports **Steam Windows x64 and native Linux**, not macOS, Epic or WeGame. It intercepts Steam’s normal launch path and loads Klei’s original game DLLs under its own player. Moono patches differences between Unity/Mono expectations and CoreCLR at load time while reimplementing Unity APIs required by ONI. The game’s normal DLCs, saves, settings and mods are intended to continue working. citeturn798766view0

Its documented graphics requirement is now **Vulkan 1.3, with OpenGL 4.5 fallback**. This corrects an earlier simplification in our discussion that described Moono as merely OpenGL. Moono’s performance documentation still refers to an independent GL rendering thread in several measurements, particularly WSL/Mesa experiments; those results must therefore be annotated by backend when we build our own benchmark corpus. citeturn798766view0turn798766view1

BRUTAL itself exposes low-level packages rather than functioning as a monolithic engine: `Brutal.Core`, `Interop`, `Memory`, `Collections`, `Concurrency`, Vulkan/OpenGL bindings, texture libraries, shader tooling, GLFW/SDL, RenderDoc integration, Jolt/Box2D and other components. Ludeon explicitly credits BRUTAL as the framework underneath RimWorld’s Waylith engine, while RimWorld 1.7 remains Ludeon’s own engine rather than “RimWorld running directly on BRUTAL.” citeturn265435search1turn313957search0

.NET 10’s runtime matters independently of Moono’s engine work. Microsoft documents new runtime/code-generation improvements, and dynamic PGO works with tiered compilation to optimize hot types and paths after instrumentation. Moono’s own load profiling found ReadyToRun/AOT compilation did not materially improve ONI load time, which argues against spending Phase 1 on broad ahead-of-time compilation; dynamic runtime optimization is currently the better-established path. citeturn100723search0turn100723search1turn798766view1

### SimDLL ABI

The open SimDLL projects reveal an important part of ONI’s native boundary. They replace:

`OxygenNotIncluded_Data/Plugins/x86_64/SimDLL.dll`

and expose the functions expected by ONI’s managed assemblies. Their build process generates `abi/sim_abi.h` from the installed game’s `Assembly-CSharp.dll` using `tools/gen_sim_abi.py`. The generator reads metadata describing message structure names, field layouts, packing and enum constants, and generated structs carry size checks so an incompatible game update fails the build instead of silently corrupting native messages. citeturn101731search0turn529102search1

That suggests a good Turbo architecture: **never hard-code one ABI indefinitely**. Turbo Manager should regenerate and fingerprint the managed/native ABI for each installed ONI build, then refuse to load a native backend whose recorded ABI fingerprint differs. That is an inference from the projects’ existing build safeguards, not a feature they currently provide as a general manager service. citeturn529102search1

The relevant current source locations are:

`tools/gen_sim_abi.py` — managed metadata → native ABI header.  
`abi/sim_abi.h` — generated, deliberately not committed.  
`sim/build.sh` and `sim/build.ps1` — SimDLL build paths.  
`driver/diffsim` — lockstep differential simulator.  
`shim/` — message-recording passthrough library used to build test corpora.  
`tools/` — KProfiler capture tooling and ABI generation. citeturn101731search0turn529102search1

### Harmony and mod compatibility

Moono’s compatibility strategy is unusually favorable for ONI Turbo because it runs Klei’s original gameplay DLLs and **the game’s Harmony environment as shipped**, rather than porting gameplay source into a new engine. Moono states that most mods therefore work, although individual incompatibilities still exist and must be tested. citeturn798766view0

Fast Track is still actively relevant in 2026: its public beta was updated August 31, its repository CI has continued to run against reference ONI assemblies, and recent workflow history includes fixes both for Fast Track memory behavior and Fast Save compatibility with new ONI branches. citeturn382594search2turn101731search7turn653058search10

There is already empirical overlap between Moono and Fast Track. Moono specifically profiled a modded colony with Fast Track’s **Use Mesh Renderers** option and optimized renderer culling around that workload, reducing its measured culling work from 3.1 ms to 0.3 ms in that test. Moono’s author has also reviewed Fast Track option-by-option and reports that the remaining Fast Track-like optimizations that would materially help Moono generally alter game behavior. That makes “install all Fast Track patches” the wrong integration strategy. citeturn653058search1

The correct Phase 0 deliverable is therefore a **method-level patch ledger** generated from actual assemblies and Harmony metadata:

```text
Target assembly
  → target type
    → target method
      → Moono patch/tweak
      → Fast Track prefix/postfix/transpiler
      → Klei U60 implementation change
      → other mod patches
      → conflict/order
      → exact/behavior-changing
      → benchmark result
```

The web-accessible source index does not expose a complete current Fast Track patch listing reliably enough to claim a method-complete overlap map today. That specific artifact requires a local checkout of `peterhaneve/ONIMods`, compilation or static parsing, and preferably runtime enumeration through Harmony’s patch APIs.


## What ONI is actually spending time on

### Evidence from Moono’s profiler

The best current profiling evidence is Moono’s own reproducible harness rather than anecdotes about ONI being “single-threaded.” Its test tooling includes `tools/PerfProbe`, `.github/workflows/perf-spread.yml`, per-frame statistics, allocation/site captures and scripts such as `scripts/flamegraph.py`. The methodology uses repeated fixed-frame windows, speed 3, disabled vsync, controlled focus behavior and separate original/Moono game copies. Moono’s author also explicitly reports that two otherwise identical launches differed by as much as **43%** on one test day, which is an important warning against interpreting one-run differences as optimization wins. citeturn781482search0turn477345view0

The most useful profile for our project is the U57 late-game colony under Moono with aggressive tweaks. The measured main-thread breakdown was approximately:

| Entry point | Mean main-thread cost/frame |
|---|---:|
| `Game.Update` | 2.87 ms |
| `Game.SimEveryTick` | 2.34 ms |
| state-machine sim sub-ticks | 1.50 ms |
| `Game.UnsafeSim200ms` | 0.84 ms |
| `Game.StepTheSim` | 0.69 ms |
| **inside native SimDLL during `StepTheSim`** | **0.04 ms** |
| `Game.LateUpdate` | 0.96 ms |
| Duplicant + critter brains | 0.43 ms |
| engine rendering | 0.96 ms |
| `Global.LateUpdate` animation | 0.68 ms |
| engine UI canvases | 0.45 ms |
| `World.LateUpdate` animation-batch upload | 0.25 ms |
| `Global.Update` animation events | 0.24 ms |
| `PropertyTextures.LateUpdate` | 0.13 ms |

These are developer measurements from the November 6 profiling configuration, not independent ONI Turbo measurements. citeturn477345view1

The pre-tweak subsystem inventory is more revealing because it identifies scalability patterns. Moono measured animation events across about 6,450 active animations, reachability across roughly 27,000 workables, sublimation over 2,457 items, a UI tree of about 11,000 objects, 1,186 critter temperature checks, almost a thousand items travelling on rails, thousands of building input checks and repeated state-machine transitions. It describes these as large numbers of individually visited objects rather than one dominant expensive algorithm. citeturn477345view1

That changes our optimization strategy. The largest remaining opportunity is likely **reducing visits, indirections, lookups and cache misses**, rather than merely moving arithmetic into native code. Moono explicitly notes that early-outs in per-item systems often save little because “getting to” the object dominates the later work. citeturn798766view1turn653058search1

### Managed systems worth targeting

The first managed subsystem family should be **state machines and object lookup**. Moono’s `fast-smi-lookups` caches state-machine answers until an object’s state-machine list changes, demonstrating that repeated type/state discovery has measurable overhead. More generally, Moono’s engine-level cached `GetComponent` layout reportedly saves around 1.7 ms/frame in one profile by turning a repeated scan of roughly 30 components into a direct lookup. citeturn653058search1

The second family is **reachability, path-probe reuse and errands**. Moono’s `instant-reachability` changes repeated once-per-game-second polling into invalidation-driven recomputation, dropping its measured `UpdateReachability` bucket from approximately 1.03–1.16 ms to below its profiling threshold. `path-probe-repair` reuses a Duplicant’s last probe where possible and measured a substantial state-machine reduction, though it can choose a different equal-cost route and is therefore not bit-for-bit exact. citeturn477345view2

The third family is **fetch/resource search**. Moono’s opt-in `fetch-by-cell` groups identical fetchable items by pile/cell rather than testing every object separately. In a colony with 33,600 fetchable items grouped into 3,600 piles, the developer reported one Duplicant fetch update falling from roughly 3.1–3.4 ms to ~0.4 ms on the main thread and worker cost dropping substantially. This changes tie selection among identical items but not the higher-level result, making it an excellent candidate for a “behavior-compatible” rather than byte-exact profile. citeturn477345view2

The fourth family is **networks and incremental topology**. Moono reports that normal `ConduitFlow.BuildNetworkTask` flow work is already cheap—under roughly 0.1 ms per network in its measured colonies—but rebuilding connections can take milliseconds on the main thread. Its `fast-conveyor-paths` replaces repeated linear scans of stored rail paths with an index; on one U57 edit/load case the author reports rebuilds dropping from tens/hundreds of milliseconds to single-digit/low-double-digit milliseconds, and load reconstruction from ~840 ms to ~14 ms. citeturn798766view1turn477345view2

That implies we should study **incremental graph maintenance** before rewriting steady-state pipe flow. The relevant ONI concepts to extract from `Assembly-CSharp.dll` are `ConduitFlow`, network connection construction, electrical network graph creation, automation signal graphs, `RoomProber`, navigation topology and rail-path indexing. The exact source filenames are not publicly available because these are Klei’s managed assemblies; method/type symbols must be enumerated locally with ILSpy/dnlib/Mono.Cecil.

The fifth family is **animation/KAnim and renderer data**. Moono currently parallelizes texture snapshot copies and draw-queue recording, caches transform properties and renderer bounds, reuses per-frame buffers and skips UI work for screens hidden by groups. Its startup profile identified roughly 2,550 global animation textures totaling about 2.1 GB of uploads in one configuration; Moono moved these uploads into the background, illustrating why persistent asset preparation and asynchronous GPU upload are more promising than generic “compress all textures” logic. citeturn781482search0turn798766view1

### Official Klei optimization overlap

Klei’s November 2026 update materially changes the baseline. Its official changelog describes optimization of chore computations around sweep-marked items, closed-resource/diagnostic screens, overlays, asset loading, world generation, timelapse capture, UI scrolling, texture-atlas memory usage and several leaks, including pathfinding/load leaks. It also explicitly mentions work intended to offset overhead from Unity’s incremental GC. citeturn312825search0turn312825search1

Several of those areas overlap conceptually with Moono/Fast Track: closed-screen updates, resource/fetch logic, overlays, save/load memory, UI and texture handling. Therefore every existing optimization must be re-profiled against **U60**, not carried forward because it was valuable on U57/U59. citeturn312825search1turn653058search1


## Patch overlap and architecture decisions

### Initial overlap matrix

This is the Phase 0 working matrix based on verified public evidence; it deliberately marks unknowns rather than pretending we have performed the local static audit.

| Area | Klei U60 | Moono | Fast Track/Fast Save | Open SimDLL | ONI Turbo decision |
|---|---|---|---|---|---|
| Runtime/JIT/GC | Unity runtime + incremental-GC work. citeturn312825search1 | CoreCLR/.NET 10, tiered JIT/PGO. citeturn798766view0turn100723search1 | Managed mod; cannot replace runtime. | Native only. | **Moono owns runtime.** |
| Unity API overhead | Unity implementation. | Reimplemented engine APIs; component lookup and UI traversal optimized. citeturn781482search0 | Some game/render patches. | None. | **Moono owns engine layer.** |
| Save/serialization | U60 initial-save stutter improved. citeturn312825search1 | `fast-serialization`, `fast-save-type-checks`, compression, background save, root lookup. citeturn477345view2 | Fast Save targets same broad domain. citeturn101731search6turn653058search10 | None. | Benchmark Moono save stack vs Fast Save; avoid stacking blindly. |
| Pathfinding/reachability | Leak fixes in U60. citeturn312825search1 | path-probe repair, instant reachability. citeturn477345view2 | Fast Track historically patches related systems; current exact targets require local audit. | None. | High-priority patch-map audit. |
| Fetch/chores | Sweep-item chore optimization in U60. citeturn312825search1 | `fetch-by-cell`. citeturn477345view2 | Fast Track includes chore/search optimizations; exact current overlap unknown until checkout. | None. | Re-profile on U60; likely high value at large object counts. |
| Renderer/KAnim | Some atlas/UI improvements. citeturn312825search1 | Major custom rendering/cache work. citeturn653058search1 | Fast Track mesh-renderer mode interacts with Moono. citeturn653058search1 | None. | Moono-first; selectively retain Fast Track renderer code only when additive. |
| Pipes/rails | Game implementation. | path indexing, sort replay, partitioner shortcuts. citeturn653058search1 | Possible overlap requires static patch audit. | Sim DLL handles other native simulation data, not the complete managed network layer. | Optimize topology changes first. |
| Cell physics | Original `SimDLL.dll`. | Original SimDLL retained. citeturn798766view0 | Mostly outside Fast Track’s remit. | Complete replacement available. citeturn529102search0turn529102search1 | Low initial priority unless sim-time KPI shows it. |
| Asset preprocessing | U60 lazy vistas/atlas changes. citeturn312825search1 | background texture upload and engine caches. citeturn798766view1 | Limited. | None. | Build external persistent cache only after format inventory. |

### Native simulation choice

For **Exact mode**, use the original Klei SimDLL as the control and `oni-sim-vanilla` as the experimental open implementation. Its stated goal is behavioral equivalence, and `driver/diffsim` loads both libraries into the same process, sends identical recorded simulation inputs and compares every array the game reads after each tick. Its Alpha 2 corpus matches Klei build 744825, with the documented Neutronium-temperature exception. citeturn807297search1

For **Next-gen mode**, use `oni-sim-replacement`. It is not simply a faster implementation of vanilla: Alpha 2 adds additional physical/simulation features and is part of a larger SDK with a managed framework API. That makes it useful for experimentation but unsuitable as the default correctness reference. citeturn529102search0turn382594search3

Before either can participate in U60 tests, regenerate the ABI against the installed U60 `Assembly-CSharp.dll`, compile, and extend the message corpus. The project intentionally makes layout incompatibility a build-time failure, but that does not prove semantic compatibility with a new game update; only new differential traces can do that. citeturn529102search1

### Fast Track choice

Do **not** treat Fast Track as one binary feature called “performance.” Treat it as an optimization catalog. Moono has already independently implemented or evaluated many equivalent concepts, and its author reports that several remaining profitable Fast Track-like options alter behavior. citeturn653058search1

The project should parse every Fast Track Harmony patch into a database and classify it:

`exact`, `practically-equivalent`, `timing-changing`, `mechanics-changing`, `obsolete-U60`, `Moono-overlap`, `additive`, or `unknown`.

The current indexed Fast Track release is still a beta, and historical bug reports show that behavior-changing performance patches can create simulation errors such as radiation and auto-sweeper problems. Those examples are older releases, so they are evidence for the need for regression testing, not evidence that current Fast Track has those particular bugs. citeturn382594search2turn653058search5turn653058search7

### External asset manager

The RimWorld analogue here is real. RimSort integrates the `todds` texture encoder, and todds was designed to batch-process an entire mod texture tree through a multithreaded pipeline. Its author describes DDS conversion as reducing RimWorld load/VRAM costs and notes that encoded textures require runtime support to consume them. citeturn313957search4turn313957search5

The ONI version should **not initially rewrite source assets in place**. Build a content-addressed derived cache:

```text
source asset
→ SHA-256 + format/type classification
→ decode once
→ derive one or more runtime forms
→ store by [source hash + converter version + GPU format]
→ Moono loads cached form
```

The cache must distinguish visual art from data-bearing textures. Moono demonstrates that animation batches and property textures carry structured per-instance information; blindly BC7-compressing such resources would be unsafe. Only verified color artwork should enter lossy GPU-native formats. This is an engineering inference grounded in Moono’s animation/property-texture architecture and RimSort/todds’ intended artwork workflow. citeturn653058search1turn313957search4


## Transferable ideas from other engines and modding ecosystems

### RimWorld and Waylith

RimWorld 1.7 is no longer merely rumored: Ludeon publicly announced it on **October 12, 2026**, with an unstable branch available at announcement time. Waylith replaces Unity while preserving existing saves and, according to Ludeon, the vast majority of mods. Ludeon reports a late-game stress case running 2.2× faster than 1.6 and a 1,500-mod load falling from 14 minutes to six; its broader claim is 2–4× depending on workload. Those are developer measurements, not independently reproduced benchmarks. citeturn313957search0turn313957search2

The more important lesson is actually RimWorld **1.6**, which optimized gameplay before replacing Unity. Ludeon reports that 1.6 reworked systems to spread work over time, fully multithreaded and batched pathfinding, and multithreaded lighting. That supports our priority on ONI’s gameplay scheduling rather than focusing solely on engine replacement. citeturn313957search1

Performance Fish is valuable as an architectural reference because it is composed of individually toggleable patches intended to preserve functionality and coexist with other optimization mods. Fishery adds optimized collections, notably `FishTable`, while Prepatcher performs assembly rewriting before normal game execution rather than relying exclusively on runtime Harmony patch stacks. citeturn313957search6turn313957search7turn313957search8

For ONI Turbo, the transferable pattern is:

**pre-start assembly analysis → deterministic transformation → generated patch manifest → Harmony only where runtime indirection is genuinely necessary.**

That can reduce patch-order fragility and lets the manager hash the transformed assembly so every benchmark corresponds to a reproducible patch set. This is a proposed architecture, not a feature ONI currently has.

### Factorio

Factorio provides perhaps the strongest algorithmic analogies for ONI’s networks. Wube has repeatedly described the principle as **“do less”**: put inactive entities to sleep, group identical network producers, and replace many per-entity updates with contiguous system-level processing. citeturn834801search0turn834801search2

Their belt work is especially relevant. Rather than moving every belt item independently, Factorio reorganized transport lines into longer sequences and represented relative gaps so steady motion often changes only terminal offsets. Its fluid work similarly extracted fluid boxes from individual entities into a centralized Fluid Manager to improve locality and permit machines to sleep independently of fluid calculations. citeturn834801search3turn834801search4

The ONI translation should not be “copy Factorio pipes,” because ONI’s pipe packet semantics are gameplay-visible. The transferable idea is **separate data that must update frequently from heavyweight object state**, then process the frequent data in compact arrays while preserving original object-facing APIs. citeturn834801search4

Factorio’s more recent 2.0 optimization work is also instructive for safe multithreading: read-heavy circuit-network computations such as belt readers and combinators were parallelized where tasks do not interfere, producing measurable gains while avoiding shared writes. This is closer to what ONI Turbo should do initially than attempting fully concurrent mutation of all game objects. citeturn834801search5

### Noita and region processing

Noita’s physics engine uses spatial partitioning with dirty regions because processing the whole material field every frame would be wasteful. Its publicly discussed design divides the world into 64×64 chunks with dirty rectangles and uses phased spatial scheduling so adjacent threads do not modify overlapping regions simultaneously. citeturn834801search9turn834801search10

This is relevant to ONI’s thermal/material simulation but should be treated as a **research hypothesis**, not an immediate implementation plan. ONI already has a specialized native simulation and its precise update order affects gameplay. Before region-parallelizing anything, `diffsim` must tell us whether alternative ordering is observable. citeturn807297search1

A safer first Noita-inspired experiment is not parallel physics; it is **dirty-cell discovery**. Record which cell ranges actually change mass, element, temperature, disease or radiation over successive ticks and measure what percentage of the grid remains stable. If the active set is sparse, use bitsets/dirty-region indexes for downstream consumers even if the native simulation itself remains unchanged.

### Minecraft

Minecraft’s optimization ecosystem reinforces a modular rather than monolithic strategy. Sodium replaces/render-optimizes the client renderer; Lithium targets game logic without intentionally changing mechanics; C2ME parallelizes chunk generation, loading and I/O while explicitly aiming to preserve vanilla behavior. citeturn100723search2turn100723search3turn100723search4

Lithium’s configuration approach is particularly suitable for Turbo: optimizations are largely independent and can be disabled individually when compatibility issues occur. ONI Turbo should mimic that at the patch-manifest level so a regression bisect is one configuration change rather than a source rebuild. citeturn100723search8

C2ME’s recent work on fully threaded scheduling and reducing ping-pong between scheduler, worker and main threads is directly relevant to Moono because the goal is not merely “more threads”; cross-thread synchronization and ownership transfers can dominate small tasks. citeturn100723search6

### Sable and Create

Sable is useful mainly as an example of a deep compatibility layer around dynamically positioned sub-levels and native Rust physics through Rapier. Its own README warns that it is extremely intrusive and heavily dependent on mixins, with corresponding compatibility risk. citeturn834801search6

The useful lesson for ONI is not its rigid-body physics. It is that **architectural intrusion has a compatibility cost**. ONI Turbo should avoid converting the whole game to a new ECS or region abstraction unless profiling proves that smaller changes cannot reach the target. Sable’s real-world compatibility issues with other Minecraft mods demonstrate that deep interception surfaces multiply conflict points. citeturn834801search6turn834801search7


## Ranked optimization backlog

The ranking below reflects current evidence. “Benefit” is qualitative because we have not executed ONI locally and should not manufacture speedup estimates.

| Priority | Optimization | Evidence | Confidence | Main risk / test |
|---|---|---|---|---|
| **S** | Establish U60 benchmark + profiler baseline | Moono already has a strong harness, but its controlled U60 data is 763023 and Klei has since published 764025 changes. citeturn382594search0turn312825search1 | Very high | Reproducibility. Run paired randomized trials and report variance. |
| **S** | Generate complete Harmony/patch overlap ledger | Moono and Fast Track overlap, Klei has optimized many same subsystems. citeturn653058search1turn312825search1 | Very high | Patch ordering and silent semantic changes. |
| **S** | Managed state-machine/data lookup optimization | State-machine work is among largest remaining buckets; cached `GetComponent`/SMI demonstrate value. citeturn477345view1turn653058search1 | High | Cache invalidation. Differential state checks. |
| **S** | Chore/fetch spatial index | Klei U60 optimized sweep chores; Moono `fetch-by-cell` shows large pathological wins. citeturn312825search1turn477345view2 | High | Tie-order behavior, mod hooks. Record chore decisions. |
| **A** | Safe event-driven reachability | Moono’s invalidation approach nearly removes polling cost. citeturn477345view2 | High | Missing invalidation source. Shadow-run old and new answer sets. |
| **A** | Incremental topology graphs | Rail rebuilds show large spikes while steady network work is cheap. citeturn477345view2turn798766view1 | High | Dynamic edits, bridges, world unload. Rebuild-vs-incremental comparison. |
| **A** | Structure-of-arrays mirrors for hot read paths | Moono says scattered object reads dominate remaining logic; Factorio demonstrates locality benefits. citeturn477345view1turn834801search4 | Medium-high | Synchronization overhead can erase gains. Start read-only. |
| **A** | External persistent asset cache | RimSort/todds validates preprocessing; Moono already identifies startup/upload bottlenecks. citeturn313957search4turn798766view1 | High for load/VRAM, low for simulation TPS | Incorrect format conversion. Type whitelist and pixel/hash tests. |
| **A** | Managed allocation and collection audit | Moono already reduced per-frame buffers and .NET 10 provides stronger GC/JIT. citeturn653058search1turn100723search0 | High | Pooling can retain too much memory. Measure working set and pause percentiles. |
| **B** | Read-only parallel jobs | Factorio demonstrates safe scaling for independent read computations; C2ME emphasizes scheduling overhead. citeturn834801search5turn100723search6 | Medium-high | Thread oversubscription with Moono/Klei workers. |
| **B** | Brain scheduling improvements | Moono’s `brain-rate` can help high-FPS colonies but intentionally changes update timing. citeturn477345view2 | High that it saves CPU; lower for exact mode | Gameplay timing. Keep outside Exact profile. |
| **B** | Vanilla SimDLL optimization | Open baseline and diffsim exist, but Moono profiles show native sim tiny in one major workload. citeturn807297search1turn477345view1 | Medium | Engineering effort disproportionate to typical gain. Gate on sim-time data. |
| **C** | SIMD native cell kernels | Technically plausible once a real native bottleneck is identified. | Hypothesis | Floating-point/order differences. Differential replay after every tick. |
| **C** | Region-parallel SimDLL | Noita shows a workable pattern, but ONI ordering differs and current native cost is not proven dominant. citeturn834801search10turn477345view1 | Low-medium | Simulation divergence and boundary synchronization. |
| **C** | New Vulkan renderer | Moono already supports Vulkan 1.3; replacing it again is not justified by current evidence. citeturn798766view0 | Low | Duplicate engineering. Only revisit from GPU profiling. |
| **D** | Full ECS conversion | No evidence current bottlenecks require it; likely destroys mod compatibility surface. | Low | Huge rewrite and semantic risk. |
| **D** | GPU gas/liquid simulation | Native sim is not shown as dominant in current representative Moono profile, and GPU synchronization could exceed compute savings. citeturn477345view1 | Low | Ordering, PCIe/synchronization, determinism. |

A significant additional idea not emphasized earlier is **shadow execution**. For several managed optimizations we can run the optimized answer alongside the original answer without using it, sampling perhaps 1/N calls. For reachability, resource selection, room topology, network membership and state-machine lookup, Turbo can compare outputs and accumulate divergences before the optimization is allowed to influence gameplay. This extends the philosophy of `diffsim` into managed gameplay and could substantially reduce the risk of “fast but subtly wrong” patches.

Another valuable new idea is **cause-indexed invalidation telemetry**. Every cache should record *why* it invalidated: grid topology, element change, item moved, building spawned, permission changed, skill changed, mod event, etc. A cache with a 95% hit rate but thousands of expensive invalidation fan-outs may be worse than recomputation. This telemetry would let agents optimize based on real invalidation graphs rather than intuition.

A third is **dual representation rather than full ECS conversion**. Keep Klei’s objects as authoritative mod-facing state, but maintain compact read-only mirrors for exceptionally hot queries: cell position, prefab/tag mask, operational flags, fetch attributes, critter thermal data. Synchronize mirrors only on known mutations. This preserves Harmony/mod interfaces while gaining locality in selected algorithms; Factorio’s separation of fluid data from heavyweight entities provides a useful conceptual precedent. citeturn834801search4


## Benchmark, correctness and feasibility program

### Benchmark matrix

The requested eight-way baseline should use **`oni-sim-vanilla`**, not the mechanics-changing replacement:

| ID | Moono | Fast Track | Open vanilla SimDLL |
|---|---|---|---|
| A | off | off | off |
| B | on | off | off |
| C | off | on | off |
| D | on | on | off |
| E | off | off | on |
| F | on | off | on |
| G | off | on | on |
| H | on | on | on |

This matrix can only be executed once `oni-sim-vanilla` is rebuilt and differentially validated for the installed U60 build. Its released DLL currently targets 744825, whereas the current official U60 changelog includes 764025. citeturn529102search1turn312825search1

`oni-sim-replacement` should then be benchmarked as a separate **experimental factor**, because mixing its mechanics changes into the main eight-way matrix would prevent us from attributing performance differences to implementation alone. citeturn529102search0

Every performance patch after that gets an **ablation pair**: full tested configuration versus the same configuration with exactly that optimization disabled. Moono already uses leave-one-out measurements for its tweak analysis, which is the correct basic methodology. citeturn477345view2

### Primary KPI

The project’s headline metric must be:

**simulated game seconds / real second**

plus cycle duration at a fixed requested game speed. Moono’s FPS numbers are valuable for renderer/runtime analysis but can become misleading because some optimizations, such as `brain-rate`, scale their work with rendered frames or intentionally spread updates differently. citeturn477345view2

Secondary metrics should include frame-time p50/p95/p99/p99.9, native sim milliseconds per 200-ms game step, managed sim milliseconds, requested versus achieved simulation steps, worker wait time, per-thread utilization, allocation rate, GC pause duration/frequency, working set/private bytes, save/load duration, asset-cache cold/warm load times and GPU upload bandwidth. Moono’s current profiler already exposes many of the necessary categories. citeturn781482search0

### Scenario corpus

At minimum the corpus should contain an early colony; normal 10–20 dupe colony; 50-dupe mid-game colony; a late industrial base; the existing U57/Gluttony-style pathology with thousands of critters/objects; a 100–200 Duplicant stress save; large debris/fetchable piles; large rail/pipe/electrical networks; many active rocket interiors/worlds; overlay/UI stress; save/load stress; and a mod-heavy configuration. Moono’s published U57, 2minnow, Gluttony, c100 and DeCrew samples prove the value of using multiple qualitatively different colonies because optimizations vary substantially by workload. citeturn477345view0

Each run should have a warm-up period, randomized A/B ordering, identical resolution/camera state, fixed requested speed, autosave either consistently disabled or deliberately benchmarked, and full configuration hashes. Because Moono observed up to 43% launch-to-launch variation in one campaign, a single run is not sufficient evidence. citeturn477345view0

### Correctness layers

**Native simulation correctness:** extend `driver/diffsim`. Record U60 corpora through the shim, run Klei SimDLL and candidate SimDLL in lockstep, compare every published array each tick, plus mass/energy/domain-specific invariants. The existing project already performs array-by-array tick comparisons and exposes a 16-field mass ledger in Alpha 2. citeturn807297search1

**Managed deterministic checks:** instrument reference and optimized methods for reachability, network membership, room membership, selected chores, state-machine state and resource query results. Compare answers in shadow mode.

**Behavioral replay:** record high-level event streams: Duplicant chore starts/completions, path destination/cost, inventory transfers, building operational transitions, critter actions, births/deaths, disease exposure, network packet delivery and automation edges. Exact event ordering can be required in Exact mode; Balanced mode can specify explicit equivalence rules.

**Save round trips:** snapshot at deterministic checkpoints, load in original ONI, Moono and Turbo configurations, then compare selected world-state hashes. Moono currently states that its saves remain compatible with the original, including its alternate fast compression path, which gives us a useful baseline contract. citeturn798766view0

**Visual validation:** capture fixed camera/overlay screenshots and compare pixel or perceptual hashes, with exclusions only for intentionally nondeterministic animation. This is especially important once asset preprocessing or renderer changes begin.

### Concrete isolated experiments

The first experiment should be **current-build compatibility**, not optimization: identify the installed ONI build from local files; clone Moono/Fast Track/sim projects; record every HEAD SHA; launch vanilla U60; launch Moono; then build `oni-sim-vanilla` against U60 and run only `diffsim`, not a valuable save, until its corpus passes.

The second should be **native relevance**: instrument `Game.StepTheSim`, all main-thread SimDLL P/Invokes, worker simulation duration and achieved simulation seconds on several colonies. If native work remains below roughly a small single-digit share of total simulation time, Turbo Sim optimization is deferred. No arbitrary cutoff should be accepted without observing the actual hardware/workloads.

The third should be **Harmony overlap extraction**. Parse Harmony attributes and patch registration code from Fast Track, Moono and all loaded mods; at runtime call Harmony’s patch introspection API; dump target → owner → prefix/postfix/transpiler/finalizer order. This becomes a machine-generated compatibility artifact checked into `inventory/patches/`.

The fourth should be **fetch index shadowing**. Build a compact per-cell/tag inventory index, execute Klei’s normal fetch candidate selection and Turbo’s indexed query in parallel without changing the game, then compare candidate sets, chosen result and timing over millions of queries.

The fifth should be **network incrementalization**. Instrument connection-rebuild causes and measure the ratio between full-graph rebuilds and actual changed edges. Prototype incremental rail topology first because Moono has already identified expensive rebuild cases. citeturn477345view2

The sixth should be **read-only SoA mirror feasibility**. Mirror only `cell`, object/tag ID and a handful of operational flags for pickupables. Measure synchronization writes, memory footprint, query locality and fetch-search time before expanding the technique.

The seventh should be **asset cache inventory**. Walk every base-game/DLC/mod asset, classify KAnim textures, ordinary artwork, UI sprites, property/data textures, audio, shaders and bundles; hash duplicates; compute potential deduplication without modifying anything. Only after classification should DDS/KTX-style preprocessing be attempted.

The eighth should be **scheduler oversubscription profiling**. Count Moono render threads, Klei job workers, SimDLL worker, path-prober, .NET GC threads and any Fast Track workers during load and steady simulation. Compare CPU run queues and worker wait time before proposing another global job system. Moono already indicates that drawing and path probing have their own threads, while CoreCLR GC also uses multiple cores. citeturn477345view1turn798766view0


## Recommended architecture and Phase 0 exit

The architecture I would approve after this research is smaller than the original “replace everything” concept:

```text
Steam ONI installation
        │
        ▼
Turbo Manager
  ├─ build/version fingerprint
  ├─ mod + Harmony patch graph
  ├─ asset-derived cache
  ├─ benchmark/profile orchestration
  └─ rollback / isolated run-home
        │
        ▼
Moono / CoreCLR
  ├─ BRUTAL low-level facilities
  ├─ Vulkan or OpenGL backend
  ├─ Klei original assemblies
  └─ Moono exact engine/game tweaks
        │
        ▼
Turbo Core patches
  ├─ state lookup/cache
  ├─ chores/fetch indexes
  ├─ incremental graph maintenance
  ├─ event-driven invalidation
  ├─ compact read mirrors
  └─ carefully selected Fast Track patches
        │
        ├───────────────┐
        ▼               ▼
Klei SimDLL        Turbo Sim experimental
(default)          oni-sim-vanilla-derived
                   │
                   └─ extended sim only in Next-gen profile
```

This architecture preserves Moono’s strongest property: **Klei’s managed gameplay remains the compatibility surface**. It also avoids writing a second renderer when Moono already supports Vulkan/OpenGL, and avoids replacing native simulation before profiling shows that native simulation matters. citeturn798766view0turn477345view1

I would explicitly reject, for now, a global ECS rewrite, blanket GPU simulation, wholesale Fast Track integration, mandatory replacement SimDLL, or a new renderer. None is supported by current bottleneck evidence, and all increase correctness or compatibility risk.

Phase 0 should be considered complete only when all of the following are true:

- The exact local ONI build, DLC set, OS, CPU, GPU, RAM and driver versions have been recorded.
- Every external repository has a local pinned SHA and reproducible build instructions.
- Moono launches that exact game build and at least one unmodified representative save.
- The current Harmony patch graph for Moono + Fast Track + the user’s intended mods has been generated.
- `oni-sim-vanilla` has either passed a new U60 differential corpus or has been formally removed from Phase 1 due to incompatibility.
- Baseline simulated-seconds-per-real-second measurements exist for vanilla, Moono and Moono + exact tweaks over several colonies with repeatability statistics.
- Native versus managed simulation cost has been measured on the target hardware.
- All proposed Phase 1 patches have a correctness oracle, rollback switch and benchmark case.
- Asset formats have been classified before any conversion pipeline is enabled.
- The project has a reproducible configuration manifest tying each benchmark to game build, repository commits, enabled mods, patch options and hardware.

The Phase 1 implementation order should then be: **instrumentation and patch manager → exact managed optimizations → fetch/chore and topology work → memory/data-layout improvements → asset cache → read-only parallel work → only then SimDLL optimization if profiling justifies it**. That ordering is supported by Moono’s current profile, Factorio’s experience with locality/sleeping/network centralization, RimWorld 1.6’s batched/multithreaded game-logic improvements and the modular approach used by mature Minecraft/RimWorld optimization ecosystems. citeturn477345view1turn834801search0turn834801search4turn313957search1turn100723search8

The central Phase 0 conclusion is therefore quite strong: **ONI Turbo should initially be a managed-gameplay optimization and measurement platform built around Moono, not a SimDLL rewrite project.** `oni-sim-vanilla` is extremely valuable because it gives us an open, testable native baseline and `diffsim`; `oni-sim-replacement` is valuable for future mechanics experiments. But the best current evidence says the largest remaining exact-performance opportunity is reducing the amount of managed object-oriented work ONI performs per simulated second while preserving its existing public behavior and mod-facing objects. citeturn477345view1turn807297search1