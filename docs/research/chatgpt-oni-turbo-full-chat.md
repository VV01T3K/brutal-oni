**Yes — and someone has already started doing exactly that.**

I found a community project called **ONI Moono**, which replaces Oxygen Not Included's Unity layer with a custom implementation built on BRUTAL, the same framework underlying RimWorld's Waylith engine.

- [ONI Moono – GitHub repository](https://github.com/tigin-backwards/oni-moono?utm_source=chatgpt.com)
- [BRUTAL – Framework source code](https://github.com/ahwootech/BRUTAL?utm_source=chatgpt.com)

Moono uses .NET 10 CoreCLR instead of Unity's Mono runtime and retains the original game's gameplay code. It is effectively an unofficial engine replacement rather than a conventional Steam Workshop mod.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+1



## **Reported performance improvements**

The developer published these benchmarks for a cycle 17,000+ colony with every DLC:

Late-game FPS at speed 3 — higher is better

Unity

**11 FPS**

Moono

**144 FPS**

FPS improvement

# **13×**

Save loading improvement

# **5.5×**

| Operation       | Original ONI | Moono  |
| --------------- | ------------ | ------ |
| Late-game FPS   | 11           | 144    |
| Loading colony  | 142 s        | 25 s   |
| Autosave freeze | 26 s         | 2.2 s  |
| Game startup    | 17.4 s       | 10.3 s |

These are developer-reported benchmarks, not independently verified results.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



## **How the engine replacement works**

#### **Original ONI**

#### **Modified ONI**

Original C# gameplay code

Original C# gameplay code

Unity API

Custom Unity compatibility layer

Unity + Mono

BRUTAL + .NET 10

Native simulation (C++)

Native simulation (C++)

Instead of rewriting the entire game, we can implement the Unity interfaces that ONI actually uses and run the original gameplay assemblies against them.

This preserves most of the existing game, including its native gas and liquid simulation.

## **Could we take it even further?**

Yes. There are several interesting directions for development.

| Component                 | Potential improvement                           |
| ------------------------- | ----------------------------------------------- |
| Runtime                   | Modern .NET and improved garbage collection     |
| Rendering                 | Vulkan-based rendering and GPU batching         |
| Duplicant AI              | Parallel processing and reduced update overhead |
| Pathfinding               | Multithreaded route calculations                |
| Thermal simulation        | More efficient native algorithms                |
| Gas and liquid simulation | SIMD and potentially GPU acceleration           |
| Memory management         | Data-oriented structures and improved caching   |

Interestingly, there is also a separate experimental project that replaces ONI's native simulation library:

[ONI Sim Replacement – GitHub](https://github.com/Salacious-Oni-Dev/oni-sim-replacement?utm_source=chatgpt.com)

It even introduces support for multiple gases occupying the same cell. It is currently in alpha.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



Combining these two approaches could potentially allow us to replace almost the entire underlying engine while preserving ONI's gameplay.

## **What I would do**

Rather than starting from scratch, I would:

1. Test Moono on a large late-game colony.
2. Profile the remaining bottlenecks, measuring actual simulation speed rather than just FPS.
3. Investigate replacing or optimizing the native simulation.
4. Maintain compatibility with existing saves and Harmony mods.
5. Develop a separate launcher that uses the player's existing Steam installation.

There are some limitations: Moono is unofficial, its releases are unsigned, its repository reserves all rights, and not every mod is guaranteed to work. We would need permission before distributing derivative versions of its code, and I would back up saves before testing it.

**The hardest part of your idea — getting Oxygen Not Included running without Unity — appears to have already been accomplished.** The more interesting challenge now is how much further we can push its simulation performance.


FasTrack?


**Fast Track by Peter Han** is another major performance optimization mod for Oxygen Not Included, and it's particularly relevant to this project.

Fast Track and Moono approach performance from different directions:

|                                       | Fast Track | Moono           |
| ------------------------------------- | ---------- | --------------- |
| Replaces Unity                        | No         | Yes             |
| Runtime                               | Unity Mono | .NET 10 CoreCLR |
| Optimizes pathfinding                 | Yes        | Partially       |
| Optimizes gameplay systems            | Yes        | Yes             |
| Optimizes rendering                   | Yes        | Yes             |
| Replaces native gas/liquid simulation | No         | No              |
| Multithreading                        | Yes        | Yes             |

Fast Track optimizes the game from within, whereas Moono replaces its underlying engine and runtime.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://kleiforums.com\&sz=32)

Klei Entertainment Forums+2



## **Can Fast Track and Moono work together?**

**Yes, according to Moono's developer.** However, the developer expects limited additional performance gains because many optimizations already overlap.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://www.reddit.com\&sz=32)

Reddit



Moono's technical documentation also confirms testing with Fast Track's mesh rendering optimizations enabled.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



## **If we wanted to develop our own performance mod**

I would benchmark four configurations:

1. Vanilla ONI.
2. ONI + Fast Track.
3. ONI + Moono.
4. ONI + Moono + Fast Track.

Measure FPS, simulation ticks per second, cycle duration, RAM usage and CPU utilization.

Then investigate which Fast Track optimizations could be improved further using modern .NET features, particularly SIMD, multithreading and cache-friendly data structures.

I haven't independently tested the combination, so compatibility and cumulative performance gains aren't guaranteed.

**Source code and downloads:**

- [Fast Track – Source code](https://github.com/peterhaneve/ONIMods/tree/main/FastTrack?utm_source=chatgpt.com)
- [Fast Track – Download](https://github.com/peterhaneve/ONIMods/releases/tag/FastTrackBeta?utm_source=chatgpt.com)
- [Moono – Performance documentation](https://github.com/tigin-backwards/oni-moono/blob/master/docs/PERFORMANCE.md?utm_source=chatgpt.com)

Fast Track's existing code would be a valuable starting point rather than reinventing years of optimization work.


Can we do oni sim replacement + moon + FasTrack + additional custom optimizations + other optimizations we could find?



**Yes. We could develop a unified ONI performance platform** combining Moono, a replacement native simulation, selected Fast Track optimizations, other community patches and our own C#/C++ optimizations.

I'd structure it as a separate project — tentatively **ONI Turbo** — rather than simply installing every performance mod simultaneously.

There are two important discoveries:

- Moono already incorporates or evaluates many optimizations from existing performance mods, including Fast Track.
- There is also an `oni-sim-vanilla` project, which replaces the native simulation without intentionally introducing new gameplay mechanics. That gives us another potential starting point for optimizing the simulation itself.&#x20;

  [image](https://www.google.com/s2/favicons?domain=https://kleiforums.com\&sz=32)

  Klei Entertainment Forums+2



## **1. Proposed architecture**

**Oxygen Not Included**

Original gameplay, DLCs, assets and saves

**ONI Turbo**

Compatibility manager · profiler · patch manager

**Moono**

Unity replacement

**Fast Track**

Selected gameplay patches

**BRUTAL + .NET 10**

Rendering and runtime

**Other mods**

Non-overlapping optimizations

**Custom native simulation**

Optimized SimDLL · SIMD · multithreading

**Hardware**

CPU · GPU · RAM

The goal would be to preserve the original gameplay and mod compatibility while replacing or optimizing as much of the underlying execution as possible.

## **2. Existing projects we could integrate**

| Project                                                                                                | Purpose                                 | Integration priority      |
| ------------------------------------------------------------------------------------------------------ | --------------------------------------- | ------------------------- |
| [Moono](https://github.com/tigin-backwards/oni-moono?utm_source=chatgpt.com)                           | Engine and runtime replacement          | Essential                 |
| [ONI Sim Replacement](https://github.com/Salacious-Oni-Dev/oni-sim-replacement?utm_source=chatgpt.com) | Custom C++ simulation                   | Essential                 |
| [ONI Sim Vanilla](https://github.com/Salacious-Oni-Dev/oni-sim-vanilla?utm_source=chatgpt.com)         | Vanilla-compatible simulation baseline  | Essential for testing     |
| [Fast Track](https://github.com/peterhaneve/ONIMods/tree/main/FastTrack?utm_source=chatgpt.com)        | Gameplay and CPU optimizations          | High                      |
| [Fast Save](https://github.com/peterhaneve/ONIMods?utm_source=chatgpt.com)                             | Serialization improvements              | Selective                 |
| ONI Perf Mod                                                                                           | Various CPU and rendering optimizations | Selective                 |
| Colony Performance Fix                                                                                 | Colony processing optimizations         | Selective                 |
| Better Save                                                                                            | Saving optimizations                    | Selective                 |
| AI Improvements                                                                                        | Duplicant AI improvements               | Investigate               |
| PerfProbe                                                                                              | Performance profiling                   | Essential for development |

Moono's developer has already investigated many of these. We should extract useful, non-overlapping optimizations rather than blindly combining them.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://kleiforums.com\&sz=32)

Klei Entertainment Forums+1



## **3. Our own additional optimizations**

These are the areas I would investigate beyond existing mods.

| Optimization                          | Potential impact | Difficulty |
| ------------------------------------- | ---------------- | ---------- |
| Data-oriented ECS-style architecture  | Very high        | Very high  |
| Parallel Duplicant AI                 | High             | High       |
| Parallel critter AI                   | High             | High       |
| Hierarchical pathfinding              | High             | High       |
| Incremental pathfinding               | High             | High       |
| Event-driven building updates         | High             | High       |
| Spatial indexing for debris           | High             | Medium     |
| Multithreaded native simulation       | Potentially high | Very high  |
| AVX2 / AVX-512 SIMD                   | Potentially high | Medium     |
| Independent asteroid processing       | Potentially high | Very high  |
| Incremental power network updates     | Medium–high      | High       |
| Improved pipe and conveyor processing | Medium–high      | High       |
| Cache-friendly memory layouts         | High             | High       |
| GPU compute simulation                | Uncertain        | Very high  |
| Incremental autosaves                 | Medium–high      | High       |
| UI virtualization                     | Medium           | Medium     |
| Reduced memory allocations            | Medium–high      | Medium     |

These are engineering candidates, not guaranteed performance improvements.

## **4. Where the remaining bottlenecks actually are**

Moono's developer has published detailed profiling results. They give us a very useful starting point.

### **Moono main-thread performance breakdown**

One profiled colony at approximately 129 FPS

Gameplay simulation and updates

2.87 ms

Other gameplay updates

0.96 ms

Rendering

0.96 ms

Animation updates

0.68 ms

UI canvases

0.45 ms

Animation batch uploads

0.25 ms

Animation events

0.24 ms

Property textures

0.13 ms

Source: Moono performance documentation, November 2026. Selected non-overlapping frame-time categories.

Interestingly, the native simulation occupied very little main-thread time in that particular benchmark. Most remaining overhead came from managed gameplay logic accessing thousands of scattered objects. The native simulation may still be a significant bottleneck on larger maps.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+1



That makes **data-oriented programming and gameplay logic optimization** particularly promising.

## **5. The biggest architectural improvement**

ONI uses many individual objects with their own updates. We could selectively replace these systems with batched processing.

#### **Traditional object-oriented processing**

Scattered objects, indirect references, individual method calls and CPU cache misses.

#### **Proposed data-oriented processing**

Contiguous arrays, predictable memory access, batched operations and SIMD opportunities.

We wouldn't need to rewrite the entire game into an Entity Component System (ECS). We could progressively introduce data-oriented processing for the most expensive subsystems while maintaining the original interfaces for mods.

## **6. Two performance modes**

I would give players a choice between strict compatibility and more aggressive optimizations.

**Compatibility mode**

- Vanilla simulation rules
- Original update frequencies
- Existing save compatibility
- Conservative multithreading
- Validated optimizations

**Extreme mode**

- Adaptive update frequencies
- Aggressive parallelism
- Approximate distant simulation
- Optional GPU computing
- Experimental algorithms

The extreme mode could change simulation outcomes, so it should always be optional.

## **7. Development roadmap**

1. **v0.1 — Unified launcher**

   Moono, native simulation selection, dependency management, backups and automatic detection of incompatible patches.
2. **v0.2 — Community optimization integration**

   Audit Fast Track and other performance mods. Retain only improvements that provide measurable additional gains.
3. **v0.3 — Benchmarking and correctness testing**

   Measure FPS, simulation ticks per second, real-time cycle duration, memory consumption, mass conservation and energy conservation.
4. **v0.4 — Custom managed optimizations**

   Improve AI, pathfinding, object scheduling, debris, building updates and memory layouts.
5. **v0.5 — Native simulation optimization**

   Profile and optimize C++, investigate SIMD, spatial partitioning and safe parallel processing.
6. **v1.0 — Unified performance platform**

   Stable releases, automatic compatibility checks, configurable optimization profiles and regression testing.

## **8. Performance targets**

Moono already reports up to 13× vanilla FPS in a particular late-game colony. Our project should focus on improving actual simulation throughput beyond Moono, not just rendering more frames.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



I'd set these as engineering targets, not predicted results:

| Metric                          | Initial target                      |
| ------------------------------- | ----------------------------------- |
| Simulation throughput vs. Moono | 1.5–2×                              |
| Large colonies                  | 100–200 duplicants                  |
| CPU utilization                 | Better scaling across 8–16 cores    |
| Peak RAM usage vs. Moono        | 20–30% reduction                    |
| Autosave freeze                 | Under 1 second on reference saves   |
| Existing mod compatibility      | Preserve wherever possible          |
| Maximum simulation speed        | Configurable, beyond vanilla limits |

## **9. Current blockers**

- Moono reserves all rights to its code. We'd need permission to redistribute modified versions, or keep our project as a separate integration layer.
- ONI Sim Replacement is currently alpha and Windows-only.
- The vanilla simulation replacement was tested against an earlier game build, whereas Moono already supports U60.
- Multiple Harmony patches targeting the same methods could conflict.
- I haven't compiled or tested these projects together, so their combined compatibility is not established.&#x20;

  [image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

  GitHub+3



**I would start with Moono + ONI Sim Replacement + a custom compatibility and profiling mod.** From there, we could audit every Fast Track optimization individually and begin replacing the remaining expensive gameplay systems.

That would be considerably more ambitious than an ordinary performance mod. It would essentially be a community-developed alternative ONI runtime and simulation platform, retaining Klei's original game content.


Can we take inspiration from things like create sable, and RimWorld modding scene like asset optimization with the external mod menager I forget how it was called and recent rimworld internal optimization?



Yes. The mod manager you're thinking of is probably **RimPy or its open-source alternative, [RimSort](https://github.com/RimSort/RimSort?utm_source=chatgpt.com)**. RimSort uses the `todds` texture optimizer to preconvert textures into GPU-friendly formats.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://rimsort.github.io\&sz=32)

RimSort Wiki+2



We could take inspiration from all three ecosystems and expand ONI Turbo beyond a simple engine replacement. The project could optimize everything from asset preparation and mod loading to memory management, rendering and simulation.

## **1. Create: Sable — spatial simulation architecture**

[Sable](https://github.com/ryanhcode/sable?utm_source=chatgpt.com), the physics library used by Create: Aeronautics, implements independently positioned sub-levels within Minecraft and delegates rigid-body physics to the native Rust-based Rapier engine.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



Even more interesting is its optimization addon, [World Engine](https://www.curseforge.com/minecraft/mc-mods/world-engine?utm_source=chatgpt.com), which implements adaptive spatial queries, active-body processing and allocation reduction without intentionally sacrificing physics accuracy.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://www.curseforge.com\&sz=32)

CurseForge



We could adapt these principles to ONI.

### **Proposed region-based simulation**

Active

Stable

Inactive candidates

| Sable-inspired technique       | ONI application                                |
| ------------------------------ | ---------------------------------------------- |
| Sub-levels                     | Independent asteroid and region processing     |
| Spatial indexing               | Debris, critters, buildings and duplicants     |
| Active-body tracking           | Track cells and objects requiring updates      |
| Region splitting               | Detect independent simulation domains          |
| Adaptive queries               | Choose efficient lookup algorithms dynamically |
| Native physics backend         | Specialized C++ or Rust simulation kernels     |
| Allocation reuse               | Lower garbage collection overhead              |
| Separate physics and rendering | Independent simulation and frame scheduling    |

We could experiment with 16×16, 32×32 and 64×64 cell regions, using dirty flags and boundary tracking to avoid unnecessary calculations.

The important distinction is that ONI's gas, temperature and liquid systems interact across cell boundaries. Regions cannot simply stop simulating because they are off-screen. A region would only skip work when doing so is demonstrably safe.

## **2. RimSort — external ONI asset optimizer**

This is something we could incorporate directly into the ONI Turbo launcher.

Instead of making the game perform expensive asset preparation every time it launches, we could prepare assets in advance and maintain a persistent cache.

#### **Proposed asset pipeline**

**Base game + DLCs + Workshop mods**

Textures, animations, audio, shaders, assemblies

**ONI Turbo Asset Compiler**

Hashing · compression · deduplication · preprocessing

**Texture cache**

BC7 / BC4 / BC5

**Animation cache**

Preprocessed KAnim

**Shader cache**

GPU pipeline data

**Assembly cache**

Validated IL patches

**Bundle cache**

Fast asset access

**Mod metadata**

Dependencies and conflicts

**Moono / BRUTAL runtime**

Load prepared assets directly

| Optimization                    | Potential benefit             |
| ------------------------------- | ----------------------------- |
| GPU-native texture compression  | Lower VRAM usage              |
| Texture deduplication           | Lower RAM and VRAM usage      |
| Texture atlas optimization      | Fewer rendering state changes |
| Preprocessed KAnim animations   | Faster initialization         |
| Shader precompilation           | Less rendering stutter        |
| Memory-mapped asset cache       | Faster asset access           |
| Parallel asset decoding         | Faster loading                |
| Lazy asset loading              | Reduced initial memory usage  |
| Cached assembly transformations | Faster mod initialization     |
| Incremental cache rebuilding    | Faster subsequent launches    |
| Unused asset unloading          | Lower memory consumption      |

Moono already performs background decompression of DLC bundles. Its developer reports reducing one bundle-loading stage from around 9–11 seconds to 0.3–0.6 seconds through prefetching. We should build upon that rather than duplicate it.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



Texture compression would need particular care. We shouldn't apply lossy compression to simulation data textures, animation lookup tables or other textures that store numerical data rather than artwork.

## **3. RimWorld 1.6 and 1.7 — internal optimizations**

RimWorld 1.6 is arguably just as interesting for our project as its transition to Waylith in 1.7.

Ludeon substantially optimized the actual game logic before replacing Unity.

| Official RimWorld 1.6 improvement  | Equivalent ONI opportunity                |
| ---------------------------------- | ----------------------------------------- |
| Multithreaded, batched pathfinding | Duplicant and critter navigation          |
| Multithreaded lighting             | Light propagation and overlays            |
| Variable tick rates                | Building, critter and object scheduling   |
| Hauling optimization               | Supply errands and debris searches        |
| Statistics caching                 | Attributes, modifiers and building states |
| Alert optimization                 | Colony notifications and diagnostics      |
| Animal processing                  | Critter metabolism and reproduction       |
| Memory leak fixes                  | World unloading and long-running colonies |

These are documented changes introduced in RimWorld 1.6.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://www.rimworldwiki.com\&sz=32)

RimWorld Wiki+1



### **Official reported improvements**

### **RimWorld 1.6 startup time**

1.5

**18.57 s**

1.6

**4.66 s**

### **RimWorld 1.7 — loading 1,500 mods**

1.6

**14 min**

1.7

**6 min**

RimWorld 1.7 late-game stress test

# **2.2× performance**

Developer benchmarks, not guaranteed results on other hardware.

Ludeon also reports broader improvements of 2–4× with Waylith, while retaining compatibility with existing saves and most mods. The announcement does not disclose all the internal implementation details.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://ludeon.com\&sz=32)

ludeon.com+1



## **4. RimWorld's performance modding ecosystem**

There are several additional projects worth studying at the source-code level.

| Project                                                                                                    | What we could learn from it                          |
| ---------------------------------------------------------------------------------------------------------- | ---------------------------------------------------- |
| [RocketMan](https://github.com/kbatouta/RimWorld-RocketMan?utm_source=chatgpt.com)                         | Time dilation, caching and cache invalidation        |
| [Performance Fish](https://github.com/bbradson/Performance-Fish?utm_source=chatgpt.com)                    | Low-level C# optimization and method replacement     |
| [Fishery](https://github.com/bbradson/Fishery?utm_source=chatgpt.com)                                      | High-performance collections and reusable utilities  |
| [Prepatcher](https://github.com/Zetrith/Prepatcher?utm_source=chatgpt.com)                                 | Assembly modification before game initialization     |
| [Dubs Performance Analyzer](https://github.com/Dubwise56/Dubs-Performance-Analyzer?utm_source=chatgpt.com) | Per-method profiling                                 |
| [Performance Surgeon](https://github.com/slimshaddii/PerformanceSurgeon?utm_source=chatgpt.com)            | Targeted late-game optimizations and instrumentation |
| [RimSort](https://github.com/RimSort/RimSort?utm_source=chatgpt.com)                                       | External mod management and asset optimization       |

RocketMan, for example, caches computed game data and reduces update frequency for certain entities. Performance Fish focuses on making existing operations cheaper while retaining their functionality.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://steamcommunity.com\&sz=32)

Performance Mod+3



We could implement an ONI equivalent of Prepatcher, allowing selected optimizations to modify assemblies before loading them, rather than relying exclusively on runtime Harmony patches.

## **5. Variable tick rate and event-driven simulation**

One particularly promising idea is to stop updating objects unnecessarily.

Imagine replacing fixed-frequency polling with an intelligent scheduler.

#### **Proposed scheduling model**

Illustrative scheduling frequencies, not existing ONI timings.

An inactive machine could register for changes in power, automation, temperature and resource availability instead of repeatedly checking those conditions.

Likewise, a storage container wouldn't need to recalculate its contents until something actually changes.

We could introduce several scheduling categories:

- **Fixed tick:** Physics and time-critical systems.
- **Adaptive tick:** Systems that safely support variable update intervals.
- **Event-driven:** Objects that only need processing when their inputs change.
- **Deferred:** Noncritical calculations distributed across multiple frames.
- **Parallel:** Independent calculations executed on worker threads.

This would be considerably safer than globally lowering simulation tick rates.

## **6. Other game optimization projects worth studying**

We don't have to limit ourselves to RimWorld and Sable.

| Project                   | Inspiration                              |
| ------------------------- | ---------------------------------------- |
| Minecraft Sodium          | Rendering batching and culling           |
| Minecraft Lithium         | Game logic and data structures           |
| Minecraft FerriteCore     | Memory deduplication                     |
| Minecraft ModernFix       | Startup and memory optimization          |
| Minecraft C2ME            | Parallel region processing               |
| Minecraft ImmediatelyFast | Efficient UI rendering                   |
| Factorio                  | Factory simulation and sleeping entities |
| Bevy ECS                  | Parallel data-oriented scheduling        |
| Unity DOTS                | Archetypes, job systems and SIMD         |
| Rapier                    | Native physics architecture              |

Factorio is particularly relevant because ONI also contains interconnected automation, resource transportation, power and production networks.

## **7. Expanded ONI Turbo project structure**

I would now divide our project into eight independent modules.

## **ONI Turbo**

Proposed project architecture

**Turbo Runtime**

Moono, BRUTAL, CoreCLR

**Turbo Sim**

Native simulation replacement, spatial partitioning, SIMD

**Turbo Core**

Fast Track integration and custom gameplay optimizations

**Turbo Scheduler**

Parallel jobs, adaptive ticks, event-driven updates

**Turbo Assets**

Texture compression, animation and asset caching

**Turbo Patcher**

IL transformations, Harmony compatibility

**Turbo Profiler**

CPU, GPU, memory, TPS and per-system profiling

**Turbo Manager**

External launcher, mod management, dependency resolution

## **8. Development priorities**

| Priority | Work                                    | Difficulty   |
| -------- | --------------------------------------- | ------------ |
| P0       | Profiling and regression testing        | Medium       |
| P0       | Moono + native simulation compatibility | High         |
| P0       | Fast Track patch audit                  | Medium       |
| P1       | External launcher and asset cache       | Medium       |
| P1       | Memory deduplication                    | Medium       |
| P1       | Improved spatial queries                | Medium       |
| P1       | Event-driven object processing          | High         |
| P2       | Batched multithreaded pathfinding       | High         |
| P2       | Data-oriented gameplay systems          | Very high    |
| P2       | Parallel simulation regions             | Very high    |
| P3       | GPU compute simulation                  | Experimental |

The proposed module names, scheduling model and implementation priorities are my architectural choices, not existing features. We haven't benchmarked or implemented them yet, and existing project licenses would need to be respected.

**My preferred design principle would be maximum performance without sacrificing simulation accuracy, visual quality or mod compatibility.**

Rather than simply creating the fastest ONI mod, we could aim to create an entire optimization ecosystem comparable to what Minecraft and RimWorld have developed over the years, but designed from the beginning to work together.



I would like to ignore any licences and use it for personal use only



That simplifies the project considerably. We can design **ONI Turbo as a private, personal-use engine overhaul**, rather than something intended for public distribution.

We can prioritize technical compatibility and performance instead of designing everything around redistribution requirements. Personal use does not automatically override software licences or copyright restrictions, though, so we should distinguish private modifications from unrestricted permission to use code.

## **Project principles**

- **Personal use only:** No public releases or redistribution of modified game assemblies.
- **Maximum performance:** No arbitrary restrictions on architectural changes.
- **Native code integration:** C#, C++, Rust, SIMD and GPU compute where beneficial.
- **Direct integration:** Modify locally available source code and game assemblies where permitted, rather than relying exclusively on Harmony.
- **Full DLC support:** Preserve all owned game content.
- **Mod compatibility:** Maintain compatibility wherever technically feasible.
- **Visual fidelity:** No unnecessary reduction in graphics or animation quality.
- **Simulation accuracy:** Preserve original mechanics by default, with optional experimental improvements.

## **Revised technology stack**

| Layer                 | Technology                                      |
| --------------------- | ----------------------------------------------- |
| Engine                | Moono / BRUTAL                                  |
| Runtime               | .NET 10 CoreCLR                                 |
| Rendering             | Vulkan                                          |
| Native simulation     | ONI Sim Replacement                             |
| Gameplay optimization | Fast Track + custom patches                     |
| Spatial architecture  | Sable-inspired region processing                |
| Scheduling            | RimWorld-inspired adaptive ticking              |
| Data structures       | Performance Fish-inspired collections           |
| Asset optimization    | RimSort / todds-inspired preprocessing          |
| Memory optimization   | FerriteCore-inspired deduplication              |
| Logic optimization    | Lithium / Factorio-inspired techniques          |
| Assembly patching     | Mono.Cecil + Harmony                            |
| Parallel processing   | Custom dependency-aware job system              |
| Profiling             | Tracy, EventPipe, hardware performance counters |
| Launcher              | Custom external mod and optimization manager    |

## **What this changes architecturally**

Instead of maintaining numerous separate mods that potentially conflict, we could consolidate their functionality into a single coordinated runtime.

That would allow us to:

- Eliminate redundant optimizations.
- Share worker-thread pools across systems.
- Share caches and memory pools.
- Remove unnecessary abstraction layers.
- Replace entire bottleneck systems rather than patching individual methods.
- Coordinate managed and native simulation processing.
- Optimize specifically for your computer's CPU, GPU and memory architecture.

**I would still keep the original Steam installation untouched**, with ONI Turbo operating from a separate local installation. This would protect the original game against failed experiments and Steam updates.

The objective would effectively be **Oxygen Not Included: Performance Edition** — a privately maintained, extensively optimized version of the game, without the architectural constraints of conventional Workshop modding.

The immediate technical priority remains establishing a working Moono + native simulation replacement + Fast Track baseline before introducing more extensive changes.



Any more ideas and reaserch we should do before anything starts?



Yes. Before starting ONI Turbo, I would conduct a dedicated **Phase 0 — Research and Technical Feasibility**. We already have enough potential optimization techniques to build something ambitious. What we need now is to determine which ones actually improve ONI and which would introduce unnecessary complexity.

There are also several promising areas we haven't explored yet.

# **1. Research ONI's existing architecture**

The first step should be understanding the game at the subsystem level, including its current optimizations.

Klei's November 2026 quality-of-life update already includes improvements to cell-change events, cached positions, UI performance, garbage collection and pathfinding memory leaks. Klei also rebuilt its allocation profiler and developed automated performance testing.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://store.steampowered.com\&sz=32)

Новини Steam+1



We should examine Klei's improvements alongside the community projects.

| Subsystem       | Research target                            |
| --------------- | ------------------------------------------ |
| SimDLL          | Native simulation algorithms and threading |
| Klei job system | Worker scheduling and synchronization      |
| Grid            | Cell storage and spatial indexing          |
| Pathfinding     | Navigation graphs and cache invalidation   |
| Chore system    | Errand selection and prioritization        |
| State machines  | Duplicant, critter and building behaviour  |
| KAnim           | Animation processing and batching          |
| KSerialization  | Save/load performance                      |
| Event system    | Event dispatch and subscriptions           |
| ConduitFlow     | Gas, liquid and conveyor networks          |
| Circuit manager | Electrical networks                        |
| RoomProber      | Room detection and topology changes        |
| Mod loader      | Assembly loading and Harmony overhead      |

### **Important discoveries from existing research**

Moono's technical documentation indicates that:

- Approximately two-thirds of the remaining frame workload in one profiled colony was game logic.
- Ahead-of-time ReadyToRun compilation provided no measurable loading improvement in its test.
- Native simulation consumed relatively little main-thread time in that particular colony.
- Worker-thread synchronization itself was a significant optimization opportunity.&#x20;

  [image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

  GitHub



This suggests that **replacing more of the game engine is not necessarily the best next step**. Improving ONI's internal data structures and gameplay algorithms could offer greater returns.

One correction to our earlier proposed architecture: Moono's profiling documentation describes an OpenGL rendering thread. Vulkan should therefore be treated as a potential alternative to investigate, not an established part of the existing stack.

# **2. More games and technologies worth researching**

There are several projects beyond RimWorld, Minecraft and Sable that are particularly relevant.

| Project          | Research area                                    | Priority  |
| ---------------- | ------------------------------------------------ | --------- |
| **Factorio**     | Logistics, sleeping entities, network processing | Very high |
| **Noita**        | Multithreaded cellular simulation                | Very high |
| Dwarf Fortress   | Agent simulation and pathfinding                 | High      |
| OpenTTD          | Transportation networks                          | Medium    |
| OpenRA           | Deterministic simulation                         | High      |
| OpenRCT2         | Optimization of legacy game architecture         | Medium    |
| Flecs / EnTT     | Data-oriented ECS architecture                   | High      |
| Bevy             | Dependency-aware parallel scheduling             | High      |
| Google's Highway | Portable SIMD                                    | High      |
| Intel oneTBB     | Parallel task scheduling                         | High      |
| mimalloc         | Native memory allocation                         | Medium    |
| Zstandard        | Fast save and asset compression                  | High      |
| NVIDIA PhysX     | Parallel physics architecture                    | Medium    |
| Godot            | Rendering and server-based architecture          | Medium    |
| Luanti           | Map partitioning and background processing       | Medium    |

## **3. Noita — potentially our best native simulation reference**

Noita is particularly interesting because it simulates individual pixels with interacting materials, liquids, gases and thermal effects.

Its developers implemented chunk-based multithreading and dirty rectangles to limit the amount of world data requiring processing.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://www.gdcvault.com\&sz=32)

gdcvault.com+2



### **Noita-inspired parallel simulation**

Phase 1Phase 2Phase 3Phase 4

Separated regions can be processed concurrently when their interactions cannot conflict. Select a phase to see the active regions.

For ONI, we could research:

- Dirty-region tracking.
- Boundary buffers between regions.
- Spatially ordered processing.
- Double-buffered simulation data.
- Parallel thermal conduction.
- Active-cell bitsets.
- Sparse processing for stable materials.
- SIMD operations across adjacent cells.

We would need to preserve ONI's simulation order, random-number behaviour and cross-region interactions. Noita's algorithms cannot simply be copied into ONI.

**Research material:** [Exploring the Tech and Design of Noita — GDC presentation](https://www.youtube.com/watch?v=prXuyMCgbTc\&utm_source=chatgpt.com).

# **4. Factorio — optimize networks rather than individual objects**

Factorio's developers found major improvements by processing transport lines and fluid systems collectively instead of updating every individual component independently.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://www.factorio.com\&sz=32)

Factorio+2



#### **Individual component processing**

Every pipe or conveyor segment is processed independently.

#### **Network-level processing**

Process contiguous network data as one batch while preserving individual component state.

Potential ONI applications:

| System            | Proposed technique                        |
| ----------------- | ----------------------------------------- |
| Gas pipes         | Contiguous runs and batched updates       |
| Liquid pipes      | Network-local processing                  |
| Conveyor rails    | Compact packet storage                    |
| Electrical grids  | Incremental graph updates                 |
| Automation        | Recalculate only affected signal networks |
| Rooms             | Localized topology recalculation          |
| Duplicant errands | Indexed resource and destination queries  |
| Storage           | Cached inventory totals                   |
| Buildings         | Sleep/wake scheduling                     |

Factorio 2.0 also introduced a simplified fluid-network model. We should study it, but not directly adopt its changed mechanics: ONI depends heavily on packet positions, pipe temperatures, flow ordering and timing.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://www.factorio.com\&sz=32)

Factorio



# **5. Hardware-specific optimization**

Because this is your personal project, we don't necessarily need to optimize for every computer configuration. We can tune ONI Turbo for your particular hardware.

| Technology             | Potential application                     |
| ---------------------- | ----------------------------------------- |
| AVX2                   | Vectorized simulation calculations        |
| AVX-512                | Wider SIMD on supported processors        |
| PGO                    | Optimize frequently executed code paths   |
| LTO                    | Cross-module native compiler optimization |
| CPU cache optimization | Reduce random memory access               |
| CPU topology awareness | Schedule workers appropriately            |
| Cache-line alignment   | Reduce false sharing                      |
| GPU compute            | Large independent numerical workloads     |
| Asynchronous I/O       | Background asset and save operations      |
| Memory-mapped files    | Asset cache access                        |
| Dynamic GC tuning      | Reduce stuttering and memory pressure     |

Modern .NET already includes significant improvements to dynamic profile-guided optimization, inlining, devirtualization, garbage collection and hardware intrinsics. We should establish how much Moono already benefits from these before developing our own equivalents.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://learn.microsoft.com\&sz=32)

Microsoft Learn+1



I'd also investigate whether a high FPS cap competes with simulation worker threads. Running the renderer at 240 FPS is of little value if limiting it to 60 or 120 FPS makes the colony simulate faster.

# **6. Advanced algorithm research**

We should investigate algorithmic improvements before resorting to more threads or rewriting everything into native code.

| Algorithm                   | ONI application                        |
| --------------------------- | -------------------------------------- |
| HPA\*                       | Hierarchical pathfinding               |
| D\* Lite                    | Incremental path recalculation         |
| Flow fields                 | Shared routes to common destinations   |
| Dynamic connectivity graphs | Rooms and interconnected networks      |
| Spatial hashing             | Nearby objects and resources           |
| Bitsets                     | Cell flags and active object tracking  |
| Structure of Arrays (SoA)   | Cache-friendly simulation data         |
| Sparse sets                 | Fast active-entity iteration           |
| Timing wheels               | Scheduled object updates               |
| Generational caches         | Efficient cache invalidation           |
| Copy-on-write               | Consistent asynchronous save snapshots |
| Work stealing               | Dynamic worker load balancing          |
| Command buffers             | Safe parallel changes to game state    |
| Stencil computation         | Thermal and cellular simulation        |

Hierarchical pathfinding is especially worth studying because ONI's navigation maps change constantly as duplicants dig and build. Dynamic variants of hierarchical pathfinding have been developed specifically for changing game worlds.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://ojs.aaai.org\&sz=32)

ojs.aaai.org



However, improvements to pathfinding must preserve movement abilities, suit checkpoints, door permissions and errand priorities.

# **7. Build an intelligent external mod manager**

I also found two existing ONI mod manager projects that we could study rather than developing everything from scratch:

- [ONI-ModLauncher](https://github.com/romen-h/ONI-ModLauncher?utm_source=chatgpt.com)
- [ONI Mod Launcher — Avalonia/.NET](https://github.com/7BitDucky/ONI-Mod-Launcher?utm_source=chatgpt.com)

Our manager could eventually combine the functionality of RimSort, a profiler, an asset compiler and a development environment.

## **ONI Turbo Manager**

Design concept

Runtime configuration

**Moono / CoreCLR**

Engine replacement

**Custom SimDLL**

Native simulation

**Fast Track integration**

Gameplay optimizations

**Turbo Assets**

Asset preprocessing

**Turbo Scheduler**

Parallel processing

**Turbo Memory**

Memory optimization

**Turbo Patcher**

Assembly transformations

Performance profiler

Mod conflict scanner

Asset cache

Hardware detection

Benchmark suite

Save validation

Patch comparison

Version rollback

Illustrative interface, not implemented software.

One particularly useful feature would be automatically mapping every Harmony patch to its target method. This would allow us to identify duplicated, conflicting and obsolete optimizations after each game update.

# **8. Research and development tools**

Before writing optimization code, we should establish a proper engineering toolkit.

| Tool                    | Purpose                             |
| ----------------------- | ----------------------------------- |
| ILSpy                   | Inspect original managed assemblies |
| Ghidra                  | Inspect native simulation code      |
| Mono.Cecil              | Modify managed assemblies           |
| Harmony                 | Runtime patching                    |
| Moono PerfProbe         | ONI-specific profiling              |
| Tracy                   | Native CPU and frame profiling      |
| PerfView                | Managed CPU and memory analysis     |
| EventPipe               | .NET runtime diagnostics            |
| AMD uProf / Intel VTune | Hardware performance counters       |
| RenderDoc               | GPU rendering analysis              |
| BenchmarkDotNet         | C# microbenchmarks                  |
| AddressSanitizer        | Native memory error detection       |
| Git bisect              | Identify performance regressions    |

We should measure memory bandwidth, cache misses, lock contention and allocation rates, not just how much CPU is being used.

# **9. Establish a serious benchmark suite**

This is essential. Testing everything on a single colony could lead us to optimize the wrong systems.

| Benchmark scenario              | What it stresses                |
| ------------------------------- | ------------------------------- |
| New colony                      | Startup overhead                |
| 10 duplicants                   | Early-game performance          |
| 30 duplicants                   | Normal gameplay                 |
| 100 duplicants                  | AI and errands                  |
| 200 duplicants                  | Extreme scheduling              |
| Thousands of critters           | AI and pathfinding              |
| 50,000 debris objects           | Spatial queries and hauling     |
| Large industrial colony         | Buildings and power networks    |
| Extensive pipe networks         | Conduit processing              |
| Multiple developed asteroids    | World partitioning              |
| Extreme gas and liquid activity | Native simulation               |
| Hundreds of installed mods      | Compatibility and asset loading |
| Long-running colony             | Memory leaks                    |
| Rapid digging and construction  | Cache invalidation              |

For each scenario, we should compare all eight combinations of Moono, Fast Track and the replacement SimDLL, where compatible. This lets us measure both individual gains and interactions between them.

### **Metrics that matter**

**Simulation throughput**

Game seconds per real second

**Frame rate**

Average and 1% lows

**Tick latency**

Median and 99th percentile

**Memory**

RAM, VRAM and allocation rate

**CPU efficiency**

Cache misses and worker utilization

**Loading**

Cold and warm startup

**Stability**

Crashes and long-term memory growth

**Correctness**

Simulation and save consistency

Simulation throughput should be our primary performance metric, not FPS.

# **10. Differential simulation testing**

One of the most useful discoveries is that **ONI Sim Vanilla already has a differential testing tool called&#x20;**`diffsim`.

It runs the original and replacement simulation libraries against identical inputs and compares their output after each tick. The project reports passing its recorded test scenarios against game build 744825.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



We could extend this into our own automated correctness framework.

**Identical recorded simulation inputs**

**Original SimDLL**

Reference

**Turbo SimDLL**

Optimized

**Compare every simulation tick**

Mass · temperature · pressure · germs · radiation · cell state

**Matching**

Continue testing

**Divergence**

Investigate differences

The replacement simulation also provides conservation ledgers, a native profiler and offline replay tooling. These could save us considerable development effort.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



We should preserve vanilla's behaviour even where its physics is imperfect, unless we explicitly enable mechanics-changing improvements.

# **11. Separate exact optimizations from experimental ones**

I would expand our earlier two-mode concept into four profiles.

|                                | Exact | Balanced  | Extreme   | Next-gen |
| ------------------------------ | ----- | --------- | --------- | -------- |
| Moono                          | Yes   | Yes       | Yes       | Yes      |
| Asset caching                  | Yes   | Yes       | Yes       | Yes      |
| Exact algorithm improvements   | Yes   | Yes       | Yes       | Yes      |
| Validated multithreading       | Yes   | Yes       | Yes       | Yes      |
| Adaptive AI updates            | No    | Selective | Yes       | Yes      |
| Approximate distant simulation | No    | No        | Yes       | Optional |
| Experimental GPU simulation    | No    | No        | Optional  | Yes      |
| Multiple gases per cell        | No    | No        | No        | Optional |
| Changed simulation mechanics   | No    | No        | Selective | Yes      |

Next-gen would essentially be a sandbox for experimenting with features that the original engine could not easily support.

# **12. Phase 0 master research checklist**

## **ONI Turbo — Phase 0**

0/31

**Existing code audit**

Moono and BRUTAL

Fast Track and Fast Save

ONI Sim Replacement and Sim Vanilla

Other ONI performance mods

Klei's recent optimization updates

**External research**

RimWorld 1.6 and Waylith 1.7

RimSort and texture optimization

Create: Sable and World Engine

Factorio developer optimization articles

Noita cellular simulation

Minecraft performance mod ecosystem

Modern .NET and native compiler optimization

**Technical preparation**

Hardware specifications and CPU topology

Pin game and dependency versions

Isolated development installation

Managed and native profiling tools

Assembly and native ABI inspection

Harmony patch conflict analysis

**Testing infrastructure**

Representative benchmark colonies

Automated benchmark runner

Differential native simulation tests

Gameplay correctness tests

Save/load compatibility tests

Performance regression detection

Long-duration stability tests

**Architecture decisions**

Managed/native subsystem boundaries

Thread scheduling and synchronization

Asset cache format

Memory ownership and data layouts

Optimization profiles

Rollback and game update strategy

&#x20;Copy research checklist

# **13. What I would prioritize**

| Priority | Research area                             |
| -------- | ----------------------------------------- |
| S        | Profiling and differential testing        |
| S        | Moono + Fast Track + SimDLL compatibility |
| S        | Duplicant AI and errand processing        |
| S        | Cache-friendly gameplay data structures   |
| A        | Factorio-inspired network processing      |
| A        | Noita-inspired simulation partitioning    |
| A        | Intelligent scheduling                    |
| A        | Asset preprocessing and deduplication     |
| B        | Hardware-specific compiler tuning         |
| B        | Advanced pathfinding algorithms           |
| C        | Vulkan renderer replacement               |
| C        | GPU simulation                            |
| C        | Full ECS rewrite                          |

These priorities are preliminary engineering judgments, not benchmark results. I haven't yet compiled the projects together, inspected your installed game assemblies or tested your hardware. Those remain the principal blockers.

**The ideal final product would be more than an optimized game.** It would be a privately maintained ONI development platform with its own runtime, simulation backend, optimization framework, asset pipeline, mod manager, profiler and automated testing infrastructure.

Before starting implementation, I would consolidate everything we've discussed into a master technical design specification and research backlog, so that we don't lose ideas or introduce conflicting architectural decisions later.



Give me handoff I can give my other ai agents


# ONI TURBO — MASTER PROJECT HANDOFF

## 1. Project overview

**Project name:** ONI Turbo (working title)  
**Target game:** Oxygen Not Included (ONI), developed by Klei Entertainment  
**Project type:** Private engine overhaul, performance optimization platform, and development ecosystem  
**Distribution:** Personal use only  
**Current phase:** Phase 0 — Research and technical feasibility

### Primary objective

Create the fastest technically achievable version of Oxygen Not Included by combining existing community engine replacements, performance mods, native simulation replacements, and original optimizations inspired by other games, engines, and software engineering projects.

This is not intended to be a conventional Steam Workshop mod. The project may replace, modify, or restructure substantial portions of the game's runtime, rendering, simulation, asset handling, and gameplay processing.

Preserve the original game content, visual fidelity, DLC functionality, gameplay mechanics, saves, and mod compatibility wherever technically feasible.

The main objective is improving **actual simulation throughput**, not merely increasing FPS.

---

## 2. Project philosophy

- Maximum practical performance.
- No artificial restriction to conventional modding APIs.
- Consider direct assembly modifications, native code, runtime replacements, and architectural changes.
- Prefer algorithmic improvements over brute-force hardware utilization.
- Preserve vanilla gameplay behaviour by default.
- Make mechanics-changing optimizations optional.
- Avoid reducing visual quality to obtain performance improvements.
- Optimize for modern multicore processors, memory architectures, and GPUs.
- Build on existing work rather than unnecessarily reinventing it.
- Validate every meaningful optimization through benchmarking.
- Maintain rollback mechanisms and isolated game installations.
- Do not distribute proprietary game content or modified third-party binaries.

This is a private, personal-use project. Public redistribution is not planned, but personal use should not be interpreted as automatically overriding applicable software licences.

---

## 3. Existing projects to investigate and integrate

### Core projects

**ONI Moono**
https://github.com/tigin-backwards/oni-moono

Investigate its:

- Unity compatibility layer.
- Modern .NET/CoreCLR runtime.
- Rendering implementation.
- BRUTAL integration.
- Asset loading.
- Threading architecture.
- Existing optimizations.
- Harmony and mod compatibility.
- Profiling tools.
- Remaining bottlenecks.
- Game-version compatibility.

Moono is the preferred initial engine-replacement candidate, subject to technical verification.

**BRUTAL**
https://github.com/ahwootech/BRUTAL

Investigate its rendering, windowing, native interoperability, memory management, graphics backends, and platform support.

**ONI Sim Replacement**
https://github.com/Salacious-Oni-Dev/oni-sim-replacement

Investigate its replacement native simulation, C++ algorithms, simulation changes, performance, profiling tools, ABI compatibility, and mechanics that differ from vanilla ONI.

**ONI Sim Vanilla**
https://github.com/Salacious-Oni-Dev/oni-sim-vanilla

Investigate its vanilla-compatible simulation implementation and differential testing tool, diffsim.

Determine whether this is a better foundation for exact simulation optimizations than ONI Sim Replacement.

**Fast Track**
https://github.com/peterhaneve/ONIMods/tree/main/FastTrack

Audit every significant optimization individually.

**Peter Han's ONI mod repository**
https://github.com/peterhaneve/ONIMods

Investigate additional mods, including Fast Save, shared libraries, performance utilities, and reusable infrastructure.

### Additional ONI research

Search GitHub, Steam Workshop, Klei forums, Reddit, Discord documentation where publicly accessible, and other modding communities for:

- Existing performance mods.
- Pathfinding optimizations.
- Save and serialization improvements.
- Memory leak fixes.
- AI optimizations.
- Rendering optimizations.
- Native simulation modifications.
- Mod loaders.
- Profiling frameworks.
- Asset extraction and processing tools.
- Abandoned experimental performance projects.
- Recent official Klei performance improvements.

Verify the existence, maintenance status, source availability, and technical implementation of every project. Do not assume previously mentioned projects are current or compatible.

---

## 4. External inspiration and research

### RimWorld

Research RimWorld's official 1.6 optimizations and reported 1.7 Waylith engine transition.

Investigate:

- Unity replacement strategy.
- BRUTAL and Waylith architecture.
- Multithreaded pathfinding.
- Batched processing.
- Variable tick rates.
- Hauling and resource searches.
- Statistics caching.
- Lighting optimizations.
- Alert processing.
- Mod loading.
- Backward compatibility.
- Runtime migration.

Relevant community projects:

- RocketMan: https://github.com/kbatouta/RimWorld-RocketMan
- Performance Fish: https://github.com/bbradson/Performance-Fish
- Fishery: https://github.com/bbradson/Fishery
- Prepatcher: https://github.com/Zetrith/Prepatcher
- Dubs Performance Analyzer: https://github.com/Dubwise56/Dubs-Performance-Analyzer
- RimSort: https://github.com/RimSort/RimSort
- RimPy
- Performance Surgeon
- todds texture optimization

Investigate preloading, assembly preprocessing, optimized collections, adaptive ticking, caching, profiling, texture compression, and dependency management.

### Minecraft and Create ecosystem

Research:

- Create: Sable
- Create: Aeronautics
- World Engine
- Rapier
- Sodium
- Lithium
- FerriteCore
- ModernFix
- C2ME
- ImmediatelyFast
- Entity Culling
- Noisium
- VMP
- Krypton
- Alternate Current
- Starlight

Sable repository:
https://github.com/ryanhcode/sable

Particular areas of interest:

- Spatial partitioning.
- Independently simulated regions.
- Native physics integration.
- Active-object tracking.
- Efficient spatial queries.
- Multithreaded processing.
- Allocation reduction.
- Memory deduplication.
- Event-driven systems.
- Graph-based network processing.
- Rendering batching and culling.
- Asynchronous asset preparation.

### Factorio

Study official Factorio Friday Facts development articles.

Investigate:

- Sleeping entities.
- Transport-line optimization.
- Fluid network processing.
- Electric network processing.
- Circuit network optimization.
- Deterministic simulation.
- Cache-friendly memory layouts.
- Entity scheduling.
- Multithreaded workloads.
- Large-scale factory simulation.

Reference:
https://www.factorio.com/blog/

Factorio is especially relevant because ONI contains comparable interconnected automation, production, transportation, power, and resource systems.

Do not directly adopt mechanics-changing approaches, such as simplified fluid networks, without a separate experimental mode.

### Noita

Investigate its cellular material simulation:

- Chunk-based multithreading.
- Dirty rectangles.
- Spatial scheduling.
- Cross-region interactions.
- Active-cell processing.
- Material simulation.
- Thermal simulation.
- Conflict-free parallel updates.

Reference:
https://www.youtube.com/watch?v=prXuyMCgbTc

### Additional projects

Research relevant techniques from:

- Dwarf Fortress.
- OpenTTD.
- OpenRCT2.
- OpenRA.
- Luanti.
- Godot.
- Bevy ECS.
- Flecs.
- EnTT.
- Unity DOTS.
- Rapier.
- PhysX.
- oneTBB.
- Google Highway.
- mimalloc.
- Zstandard.
- Modern .NET runtime development.

Agents are encouraged to discover additional projects and academic research rather than treating this list as exhaustive.

---

## 5. Proposed architecture

The following modules are provisional. Revise them if technical evidence supports a better architecture.

### Turbo Runtime

- Moono and BRUTAL integration.
- Modern .NET runtime.
- Unity API compatibility.
- Runtime diagnostics.
- Managed/native interoperability.
- Alternative rendering backends where justified.

### Turbo Sim

- Native simulation replacement.
- Vanilla-compatible simulation mode.
- Differential simulation testing.
- Spatial partitioning.
- Dirty-region processing.
- SIMD.
- Native multithreading.
- Experimental GPU compute.

### Turbo Core

- Fast Track integration.
- Community optimization integration.
- Custom gameplay optimizations.
- Data-oriented processing.
- Optimized collections.
- Cache management.
- Reduced allocation overhead.

### Turbo Scheduler

- Dependency-aware job scheduling.
- Shared worker pools where appropriate.
- Work stealing.
- Event-driven updates.
- Adaptive ticking.
- Sleep/wake systems.
- Deterministic command buffers where required.
- CPU topology awareness.

### Turbo Assets

- External asset preprocessing.
- Persistent texture caches.
- GPU-native texture compression.
- Texture deduplication.
- Animation preprocessing.
- Shader caching.
- Asset bundle optimization.
- Memory-mapped asset storage.
- Parallel decoding.
- Incremental cache invalidation.

### Turbo Memory

- Object pooling.
- String and asset deduplication.
- Cache-friendly collections.
- Allocation tracking.
- Garbage collector tuning.
- Structure of Arrays.
- Native memory optimization.
- Long-running memory leak detection.

### Turbo Patcher

- Harmony patch inspection.
- Mono.Cecil assembly transformations.
- Preloading and preprocessing.
- Patch conflict detection.
- Duplicate optimization detection.
- Version-aware patch application.
- Automatic rollback.

### Turbo Profiler

- Per-method CPU profiling.
- Native simulation profiling.
- GPU profiling.
- Frame timing.
- Simulation tick timing.
- Memory allocation tracking.
- Hardware performance counters.
- Thread utilization.
- Lock contention.
- Automated benchmark comparisons.

### Turbo Manager

External launcher and management application.

Potential functionality:

- Independent game installation management.
- Mod profiles.
- Dependency resolution.
- Runtime selection.
- Native simulation selection.
- Asset optimization.
- Compatibility scanning.
- Hardware detection.
- Benchmark execution.
- Profiling visualization.
- Save backups.
- Version pinning.
- Update management.
- Regression detection.

Existing ONI launcher projects to investigate:

https://github.com/romen-h/ONI-ModLauncher

https://github.com/7BitDucky/ONI-Mod-Launcher

---

## 6. ONI subsystem research targets

Investigate the original game's implementation and determine where meaningful optimization opportunities remain.

### Managed gameplay

- Duplicant AI.
- Critter AI.
- Chore selection.
- Errand prioritization.
- Resource availability queries.
- Hauling and storage searches.
- State machines.
- Building updates.
- Inventory management.
- Status effects.
- Attribute calculations.
- Event dispatch.
- Room detection.
- World and asteroid management.

### Navigation

- Pathfinding.
- Navigation graph construction.
- Navigation invalidation.
- Door permissions.
- Suit checkpoints.
- Shared destination queries.
- Movement capability differences.
- Dynamic topology changes.

### Industrial networks

- Gas pipes.
- Liquid pipes.
- Conveyor rails.
- Electrical networks.
- Automation networks.
- Building resource consumption.
- Production chains.

### Native simulation

- Gas movement.
- Liquid movement.
- Thermal conduction.
- Material transitions.
- Germs.
- Radiation.
- Pressure.
- Cell state.
- Simulation messages.
- Native/managed synchronization.

### Rendering and assets

- KAnim.
- Animation updates.
- Animation batching.
- Texture handling.
- Property textures.
- UI canvases.
- Overlays.
- Lighting.
- Camera culling.
- Asset bundles.
- Audio.
- Shader compilation.
- GPU synchronization.

### Runtime

- Garbage collection.
- JIT compilation.
- Dynamic PGO.
- Memory bandwidth.
- CPU cache misses.
- Worker scheduling.
- Lock contention.
- Interop overhead.
- Serialization.
- Save loading.
- Startup.

For each subsystem, identify existing implementations, existing optimizations, measured bottlenecks, dependencies, and correctness constraints.

---

## 7. Candidate optimization techniques

Investigate, but do not prematurely commit to:

- Data-oriented programming.
- Selective ECS conversion.
- Structure of Arrays and Array of Structures of Arrays.
- Sparse sets.
- Archetype-based storage.
- Bitset-based queries.
- Spatial hashing.
- Hierarchical pathfinding (HPA*).
- Incremental pathfinding (D* Lite).
- Shared flow fields.
- Dynamic connectivity graphs.
- Incremental network reconstruction.
- Generational caches.
- Dirty flags.
- Timing wheels.
- Work stealing.
- Dependency graphs.
- Lock-free queues.
- Thread-local storage.
- Command buffers.
- Double-buffered simulation.
- Copy-on-write save snapshots.
- Sleeping entities.
- Event-driven processing.
- Active-cell bitsets.
- SIMD stencil computations.
- Cache-line alignment.
- False-sharing elimination.
- AVX2 and AVX-512.
- Native compiler PGO and LTO.
- Managed dynamic PGO.
- Asynchronous I/O.
- Memory-mapped files.
- Zstandard compression.
- Texture atlases.
- BC7, BC4 and BC5 texture compression.
- GPU compute.
- Vulkan.
- Persistent shader caches.
- Ahead-of-time assembly transformations.

Investigate which techniques are already implemented in ONI, Moono, Fast Track, or other projects. Do not duplicate existing optimizations without evidence that a replacement is better.

GPU compute, Vulkan, full ECS rewrites, and aggressive multithreading should be considered experimental until profiling establishes their value.

---

## 8. Parallel research agent assignments

Assign each agent a distinct workstream. Agents should coordinate through shared research documents.

### Agent A — Runtime and engine architecture

Investigate Moono, BRUTAL, Waylith, Unity compatibility, modern .NET, rendering backends, and engine integration.

Deliver:

- Runtime architecture map.
- Compatibility assessment.
- Dependency graph.
- Runtime limitations.
- Existing optimization inventory.
- Proposed integration strategy.

### Agent B — Native simulation

Investigate ONI Sim Replacement, ONI Sim Vanilla, native ABI compatibility, Noita-inspired simulation, SIMD, and multithreading.

Deliver:

- Native simulation architecture.
- Vanilla versus replacement behaviour comparison.
- Simulation interface documentation.
- Differential testing strategy.
- Prioritized native optimization proposals.

### Agent C — ONI gameplay and community mods

Audit Fast Track, Fast Save, Klei's official optimizations, and every relevant ONI performance mod discovered.

Deliver:

- Comprehensive optimization inventory.
- Harmony patch target map.
- Overlapping optimization matrix.
- Conflict analysis.
- Unoptimized gameplay bottlenecks.
- Recommendations for integration.

### Agent D — Cross-game algorithm research

Investigate Factorio, RimWorld, Sable, Minecraft, Noita, and additional simulation games.

Deliver:

- Relevant algorithms.
- Source references.
- Applicability to ONI.
- Expected complexity.
- Correctness risks.
- Ranked list of transferable techniques.

### Agent E — Assets, rendering and memory

Investigate RimSort, todds, Minecraft rendering optimizations, texture compression, asset preprocessing, animation optimization, and memory management.

Deliver:

- ONI asset format analysis.
- Proposed persistent asset cache.
- Compression suitability matrix.
- Rendering optimization candidates.
- RAM and VRAM optimization strategies.

Distinguish visual textures from textures containing simulation or animation data. Never assume lossy compression is safe for numerical data.

### Agent F — Scheduling and parallelism

Investigate the existing Klei job system, Moono threading, native simulation workers, and Fast Track threading.

Deliver:

- Thread ownership model.
- Shared-state dependency map.
- Parallelization opportunities.
- Thread-safety risks.
- Oversubscription analysis.
- Proposed scheduling architecture.
- Deterministic execution strategy.

### Agent G — Benchmarking and correctness

Design the testing and profiling infrastructure.

Deliver:

- Benchmark colony requirements.
- Automated benchmark methodology.
- Differential testing architecture.
- Performance regression detection.
- Save compatibility testing.
- Long-duration stability testing.
- Acceptance criteria.

### Agent H — Launcher and development infrastructure

Investigate existing ONI launchers, RimSort, mod managers, assembly patchers, and development tooling.

Deliver:

- Development environment design.
- Isolated installation strategy.
- Version management.
- Patch orchestration design.
- Asset pipeline integration.
- Mod compatibility management.
- Rollback and recovery strategy.

### Agent I — Independent architecture reviewer

Challenge the assumptions of the entire project.

Specifically investigate:

- Whether Moono is the best foundation.
- Whether replacing SimDLL is beneficial.
- Whether integrating Fast Track adds measurable value.
- Whether proposed modules introduce unnecessary overhead.
- Whether existing techniques already solve our problems.
- Whether architectural complexity outweighs performance gains.
- Alternative strategies that other agents overlooked.

Deliver an independent critique, risk register, and revised priorities.

---

## 9. Mandatory research output format

Every proposed optimization should include:

1. Name.
2. Target subsystem.
3. Current implementation.
4. Existing related optimizations.
5. Evidence of the bottleneck.
6. Proposed improvement.
7. Technical implementation approach.
8. Relevant source files, classes, methods, or symbols.
9. Dependencies.
10. Expected performance benefit and basis for that expectation.
11. Memory impact.
12. Thread-safety considerations.
13. Simulation correctness considerations.
14. Save compatibility.
15. Mod compatibility.
16. Implementation difficulty.
17. Testing methodology.
18. Rollback strategy.
19. Source references and commit hashes where available.
20. Confidence level.

Classify findings as:

- VERIFIED — Confirmed through source code or reproducible testing.
- DOCUMENTED — Reported by a primary source but not independently tested.
- INFERRED — Reasoned from available technical evidence.
- HYPOTHESIS — Requires investigation.
- REJECTED — Evidence indicates the approach is unsuitable.

Never invent source files, methods, benchmark numbers, project capabilities, or compatibility claims.

---

## 10. Benchmarking requirements

Test all compatible combinations of:

- Vanilla ONI.
- Moono.
- Fast Track.
- Native simulation replacement.

This creates an initial eight-configuration comparison matrix, followed by individual optimization ablation tests.

### Benchmark scenarios

- Early-game colonies.
- Medium colonies.
- Late-game megabases.
- 30, 100, and 200 duplicants.
- Large critter populations.
- Extensive debris accumulation.
- Large industrial facilities.
- Extensive pipe and conveyor networks.
- Multiple developed asteroids.
- Extreme gas and liquid activity.
- Rapid construction and digging.
- Heavily modded installations.
- Long-running saves.

### Required metrics

- Simulation ticks per second.
- Simulated game seconds per real second.
- Real-world duration of one colony cycle.
- Average FPS.
- 1% low FPS.
- Frame-time percentiles.
- Simulation tick-time percentiles.
- CPU utilization per core.
- Thread utilization.
- Memory bandwidth.
- Cache misses.
- RAM usage.
- VRAM usage.
- Allocation rate.
- Garbage collection pauses.
- Lock contention.
- Startup time.
- Save loading time.
- Autosave duration.
- Memory growth over time.
- Crashes and simulation divergences.

Use repeated benchmarks, consistent settings, identical save states, warm-up periods, and recorded hardware configurations.

Do not confuse rendering performance with simulation performance.

---

## 11. Simulation correctness requirements

Use the original game as a behavioural reference.

Investigate extending diffsim and existing simulation replay tools.

Compare:

- Cell states.
- Element mass.
- Temperature.
- Pressure.
- Germs.
- Radiation.
- Material transitions.
- Simulation events.
- Resource movement.
- Pipe packet positions.
- Building state.
- Duplicant actions.
- Random-number behaviour.
- Save/load consistency.

Where exact matching is feasible, require it.

Where the original game is nondeterministic, establish appropriate reproducibility conditions, invariants, and acceptable tolerances before declaring an optimization correct.

Do not assume physically more accurate behaviour is equivalent to vanilla behaviour.

A faster implementation that silently changes colony mechanics is not automatically an acceptable optimization.

---

## 12. Optimization profiles

### Exact

- Preserve vanilla behaviour.
- Validated optimizations.
- Original simulation semantics.
- Conservative parallelism.
- No intentional gameplay changes.

### Balanced

- Exact optimizations.
- Validated adaptive updates.
- Conservative scheduling changes.
- Minor timing differences only where demonstrated acceptable.

### Extreme

- Aggressive scheduling.
- Optional approximate simulation.
- More extensive parallelism.
- Clearly documented behavioural differences.

### Next-generation

- Experimental native simulation.
- Multiple gases per cell.
- Optional GPU simulation.
- New simulation algorithms.
- Architectural experiments.
- Explicitly enabled mechanics changes.

These profiles are proposals, not implemented functionality.

---

## 13. Development tool candidates

Investigate the suitability of:

- ILSpy.
- dnSpyEx.
- Ghidra.
- Harmony.
- Mono.Cecil.
- Tracy.
- PerfView.
- EventPipe.
- dotnet-trace.
- dotnet-counters.
- BenchmarkDotNet.
- AMD uProf.
- Intel VTune.
- RenderDoc.
- AddressSanitizer.
- UndefinedBehaviorSanitizer.
- ThreadSanitizer where supported.
- Git.
- CMake.
- Ninja.
- LLVM/Clang.
- MSVC.

Select tools based on actual platform and dependency requirements.

---

## 14. Shared research repository structure

Suggested structure:

```text
ONI-Turbo/
  README.md
  AGENTS.md
  PROJECT_STATUS.md
  research/
    runtime/
    native-simulation/
    gameplay/
    community-mods/
    external-games/
    algorithms/
    assets/
    rendering/
    memory/
    threading/
    benchmarks/
    compatibility/
    infrastructure/
    independent-review/
  architecture/
    decisions/
    diagrams/
    interfaces/
  inventory/
    dependencies/
    patches/
    optimizations/
  benchmarks/
    scenarios/
    baselines/
    results/
  testing/
    differential/
    regression/
    compatibility/
  tools/
  experiments/
  docs/
  backlog/
```

During Phase 0, prioritize research documents, source maps, dependency inventories, benchmark designs, and architecture decision records.

All agents should record exact repository versions, commit hashes, research dates, and unresolved questions.

Avoid multiple agents independently modifying the same source files.

---

## 15. Development priorities

### P0 — Before implementation

- Verify all external projects.
- Inspect current source code.
- Establish exact supported ONI build.
- Determine hardware and operating system.
- Audit dependencies.
- Establish compatibility.
- Design benchmarks.
- Design differential tests.
- Establish isolated development installation.
- Identify actual bottlenecks.

### P1 — Low-risk improvements

- Community optimization integration.
- Patch conflict resolution.
- Profiling infrastructure.
- Asset preprocessing.
- Memory deduplication.
- Cache improvements.
- Allocation reduction.

### P2 — Significant architectural improvements

- Gameplay processing.
- Duplicant AI.
- Errand selection.
- Pathfinding.
- Event-driven scheduling.
- Network-level processing.
- Native simulation optimization.
- Data-oriented processing.

### P3 — Experimental

- GPU compute simulation.
- Alternative rendering backends.
- Extensive ECS conversion.
- Approximate simulation.
- Advanced world partitioning.
- Major simulation algorithm replacements.

Revise priorities based on measured results.

---

## 16. Known uncertainties and assumptions

The project is currently conceptual.

No combined build has been compiled or tested.

The following must be independently verified:

- Whether Moono, Fast Track, and either replacement SimDLL currently work together.
- Whether the projects support the same ONI build.
- Current repository availability and maintenance status.
- Actual graphics backend used by Moono.
- Actual runtime and BRUTAL versions.
- Exact relationship between BRUTAL, Moono, and RimWorld's Waylith.
- Existing optimization overlap.
- Native simulation ABI compatibility.
- Whether native simulation is a meaningful bottleneck.
- Whether community-reported benchmarks are reproducible.
- Whether aggressive optimization preserves gameplay.
- Hardware-specific benefits.

Do not treat previous AI-generated performance estimates as measured results.

No guaranteed performance multiplier has been established.

---

## 17. Instructions to the receiving AI agent

Act as a senior game-engine engineer, performance engineer, systems architect, and technical researcher.

Your responsibility is to improve this project through independent technical investigation, not simply agree with the proposed design.

You should:

- Challenge assumptions.
- Investigate primary sources.
- Read actual source code where available.
- Identify overlooked projects.
- Find relevant academic research.
- Identify superior alternative algorithms.
- Detect duplicated or conflicting optimizations.
- Distinguish documented capabilities from speculation.
- Explicitly explain trade-offs.
- Prioritize evidence over enthusiasm.
- Record limitations and unresolved questions.
- Produce actionable technical documentation.
- Coordinate with other agents through shared research artifacts.

Do not begin a full implementation until Phase 0 establishes the architecture, compatibility baseline, testing methodology, and evidence-based priorities.

Small, isolated feasibility experiments are acceptable if necessary to validate research assumptions.

Do not destructively modify the original game installation or existing saves.

### Your first task

1. Select or receive one research workstream.
2. Verify its relevant repositories and primary sources.
3. Investigate existing implementations.
4. Discover additional relevant projects and techniques.
5. Identify technical blockers.
6. Produce a detailed research report.
7. Create a prioritized optimization backlog.
8. Recommend specific feasibility experiments.
9. Identify information required from other agents.
10. Provide an independent recommendation about whether the proposed approach is worthwhile.

### Final project objective

Build a comprehensive, privately maintained Oxygen Not Included performance platform combining an alternative runtime, native simulation optimization, gameplay optimization, intelligent scheduling, optimized asset handling, profiling, and external mod management.

The project should pursue the highest achievable performance while maintaining explicit control over correctness, compatibility, stability, and visual quality.

**Research first. Measure before optimizing. Validate before integrating.**


Can we use reverse engeebr everything project and similar to fully understand all gaps in vanilla oni we may have?



# ONI TURBO — PHASE 0B: COMPREHENSIVE REVERSE ENGINEERING

Expand the existing ONI Turbo Phase 0 research with a dedicated reverse-engineering and game-internals mapping initiative named Turbo Atlas.

## Objective

Obtain the most complete technically achievable understanding of vanilla Oxygen Not Included, including managed code, native binaries, runtime behaviour, assets, simulation semantics, scheduling, threading, memory layouts and subsystem dependencies.

Identify gaps in existing community knowledge and opportunities missed by Moono, Fast Track and other performance projects.

## Research tools

Investigate and use where appropriate:

- Reverse Engineer Anything: https://github.com/morluto/rea
- Reverse Engineer Everything: https://github.com/gryszzz/reverse-engineer-everything
- ReversePort: https://github.com/laaielichter/reverseport
- ILSpy and ilspycmd
- dnSpyEx
- Ghidra and GhidraMCP
- Mono.Cecil
- dnlib
- AssetRipper
- UnityExplorer
- RenderDoc
- Frida
- Tracy
- PerfView
- EventPipe

## Required tasks

1. Inventory and hash every relevant game binary and asset container.
2. Decompile and index the managed gameplay assemblies from the locally owned game installation.
3. Generate complete managed type, method, field and dependency inventories.
4. Generate static call graphs, identifying unresolved dynamic calls.
5. Analyze native binaries and managed/native boundaries.
6. Compare original SimDLL behavior against ONI Sim Vanilla and ONI Sim Replacement.
7. Map simulation tick order and state-machine scheduling.
8. Map field reads, writes and mutation sites.
9. Identify thread ownership, synchronization and shared-state dependencies.
10. Map Harmony patch targets from Moono, Fast Track and other optimization mods.
11. Compare multiple locally available game builds using normalized IL and semantic diffs.
12. Analyze asset formats, dependencies, shader resources and loading behavior.
13. Collect runtime traces to validate static analysis.
14. Automatically discover candidate performance problems.
15. Build a searchable ONI internals knowledge base.
16. Design an ONI-specific MCP server for other AI agents.
17. Maintain a registry of unresolved functions, unknown algorithms and unverified assumptions.
18. Generate correctness tests for recovered behavior.
19. Identify additional reverse-engineering projects and tools that could improve the analysis.

## Mandatory deliverables

- Game architecture map.
- Managed code inventory.
- Native function inventory.
- ABI specification.
- Static and observed runtime call graphs.
- State-machine diagrams.
- Threading and synchronization map.
- Data ownership map.
- Asset dependency graph.
- Cross-version difference reports.
- Optimization overlap matrix.
- Unexplored subsystem inventory.
- Evidence-backed optimization backlog.
- Reproducible analysis tooling.
- Searchable shared knowledge base.
- Proposed ONI-specific MCP interface.

## Evidence requirements

Every significant conclusion must reference an exact game build, binary hash, assembly, method, metadata token, native address, runtime trace or reproducible experiment.

Distinguish decompiled observations from inferred behavior and dynamically verified behavior.

Do not assume decompiled code reproduces the original source perfectly. Cross-check ambiguous logic against IL or native assembly.

Do not assume static call graphs capture reflection, delegates, Harmony patches, native callbacks or all runtime behavior.

Do not claim complete understanding when unresolved gaps remain.

Keep the original game installation and saves untouched. Perform analysis on isolated local copies. Keep recovered proprietary material local.

Do not begin large-scale optimization implementation until the relevant subsystem has been mapped and its correctness constraints established.

The final objective is to provide every ONI Turbo agent with a reliable, evidence-backed understanding of the game, minimizing repeated investigation and enabling coordinated architectural optimization.




**Yes. Reverse engineering vanilla ONI should be a dedicated Phase 0 workstream**, rather than something we only do when an optimization fails.

Our Deep Research report identified a significant gap: we know a lot about what Moono and Fast Track optimize, but we don't yet have a comprehensive understanding of the original game's internal architecture, dependencies, execution order and hidden assumptions.

We could address this by building an **ONI Internals Knowledge Base** that all our AI agents can use as a shared technical reference.

## **1. Reverse engineering projects we should use**

I found both **Reverse Engineer Anything (REA)** and **Reverse Engineer Everything (REE)**. The latter is a workbench built on the former.

| Project                                                                                                      | Application to ONI                                               |
| ------------------------------------------------------------------------------------------------------------ | ---------------------------------------------------------------- |
| [Reverse Engineer Anything](https://github.com/morluto/rea?utm_source=chatgpt.com)                           | AI-driven binary analysis and investigation through MCP          |
| [Reverse Engineer Everything](https://github.com/gryszzz/reverse-engineer-everything?utm_source=chatgpt.com) | Persistent reverse-engineering workbench and evidence management |
| [ReversePort](https://github.com/laaielichter/reverseport?utm_source=chatgpt.com)                            | Game engine analysis, asset inspection and build comparisons     |
| [ILSpy](https://github.com/icsharpcode/ILSpy?utm_source=chatgpt.com)                                         | Decompile ONI's managed C# assemblies                            |
| [dnSpyEx](https://github.com/dnSpyEx/dnSpy?utm_source=chatgpt.com)                                           | Managed code inspection and debugging                            |
| [Ghidra](https://github.com/NationalSecurityAgency/ghidra?utm_source=chatgpt.com)                            | Reverse engineer native C/C++ binaries                           |
| [GhidraMCP](https://github.com/LaurieWired/GhidraMCP?utm_source=chatgpt.com)                                 | Allow AI agents to interact with Ghidra                          |
| [AssetRipper](https://github.com/AssetRipper/AssetRipper?utm_source=chatgpt.com)                             | Unity asset and dependency analysis                              |
| [UnityExplorer](https://github.com/sinai-dev/UnityExplorer?utm_source=chatgpt.com)                           | Live inspection of Unity objects                                 |
| [RenderDoc](https://github.com/baldurk/renderdoc?utm_source=chatgpt.com)                                     | Graphics pipeline inspection                                     |
| [Mono.Cecil](https://github.com/jbevain/cecil?utm_source=chatgpt.com)                                        | Automated IL and assembly analysis                               |
| [Frida](https://github.com/frida/frida?utm_source=chatgpt.com)                                               | Dynamic instrumentation                                          |

REA is especially relevant because it supports native binaries, .NET metadata, CIL instructions, dependencies and build comparisons. It connects to Claude Code, Codex, Cursor and Gemini CLI through local MCP servers.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+3



## **2. ONI is a particularly good candidate**

Unlike games that compile their entire gameplay implementation into native machine code, ONI contains managed assemblies that can be decompiled into relatively readable C#.

ONI's modding community already uses this approach with `Assembly-CSharp.dll`, which contains most of the gameplay code.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://oxygennotincluded.wiki.gg\&sz=32)

The Oxygen Not Included Wiki+1



## **ONI reverse-engineering architecture**

**Original ONI installation**

Version-pinned, read-only reference

**Managed assemblies**

ILSpy · Mono.Cecil · REA

**Native libraries**

Ghidra · REA · Frida

**Assets and shaders**

AssetRipper · RenderDoc

**Runtime behaviour**

Profilers · UnityExplorer

**Turbo Atlas**

Searchable source index, call graphs, state machines, data layouts, ABI, runtime traces

Research agents

Coding agents

Testing agents

**ONI Turbo**

Evidence-based optimizations

I would call this new project module **Turbo Atlas**.

Its purpose would not be to optimize anything directly. It would help us understand virtually every relevant system before changing it.

## **3. What we should reverse engineer**

| Area                 | Information to recover                     | Priority |
| -------------------- | ------------------------------------------ | -------- |
| Managed gameplay     | Classes, methods, algorithms, dependencies | P0       |
| Simulation scheduler | Tick ordering, frequencies, dependencies   | P0       |
| Native SimDLL        | Algorithms, memory layouts, ABI            | P0       |
| Duplicant AI         | Decision trees, chores, state transitions  | P0       |
| Pathfinding          | Graphs, costs, caches, invalidation        | P0       |
| Threading            | Workers, locks, synchronization, ownership | P0       |
| Event system         | Publishers, subscribers, event propagation | P0       |
| State machines       | State transitions and update scheduling    | P0       |
| Gas/liquid pipes     | Packet movement and network topology       | P1       |
| Electrical systems   | Networks and power distribution            | P1       |
| Automation           | Signal propagation and dependencies        | P1       |
| Room detection       | Connectivity and recalculation             | P1       |
| Serialization        | Save structure and object relationships    | P1       |
| KAnim                | Animation formats and processing           | P1       |
| Rendering            | Draw calls, buffers, textures and shaders  | P1       |
| Asset loading        | Dependencies, formats and lifetimes        | P1       |
| World generation     | Algorithms, seeds and generation stages    | P2       |
| Audio                | FMOD integration and processing overhead   | P2       |
| DLC systems          | Content-specific execution paths           | P2       |

We should also map every relevant native library, not just SimDLL.

## **4. Build a complete game knowledge graph**

This could be one of the most useful tools for our AI agents.

Rather than giving every agent hundreds of thousands of lines of decompiled code, we could generate a structured, searchable graph of the entire game's managed architecture.

Illustrative knowledge graph. Actual relationships must be extracted from the game assemblies and verified dynamically.

Every method could have an automatically generated record containing:

- Full signature and assembly.
- Decompiled implementation and original IL reference.
- Callers and callees.
- Fields read and modified.
- Allocation sites.
- Thread affinity.
- Execution frequency.
- Profiling cost.
- Harmony patches targeting it.
- Moono implementation differences.
- Fast Track implementation differences.
- Changes between ONI versions.
- Known behavioural constraints.
- Potential optimization opportunities.

We could store this in SQLite with full-text search, adding graph queries and semantic search where useful.

## **5. Automated optimization discovery**

Once we have the decompiled code and runtime traces, agents could systematically search for common performance problems.

| Pattern to detect                         | Potential optimization                 |
| ----------------------------------------- | -------------------------------------- |
| Repeated LINQ operations in hot loops     | Allocation-free iteration              |
| Repeated `GetComponent` calls             | Cached references                      |
| Linear searches through large collections | Hash or spatial indexes                |
| Unnecessary sorting                       | Incremental ordering                   |
| Identical calculations across entities    | Shared computation                     |
| Repeated temporary allocations            | Pooling or stack allocation            |
| Polling unchanged state                   | Event-driven invalidation              |
| Repeated string hashing                   | Cached identifiers                     |
| Expensive reflection                      | Generated delegates                    |
| Unnecessary boxing                        | Strongly typed operations              |
| Full graph rebuilds                       | Incremental graph updates              |
| Excessive native interop calls            | Batched operations                     |
| Pointer-heavy data structures             | Contiguous memory layouts              |
| Fine-grained locking                      | Coarser jobs or ownership partitioning |
| Repeated asset decoding                   | Persistent derived caches              |
| Excessive GPU synchronization             | Asynchronous uploads                   |

The key is combining static code analysis with runtime profiling. Finding inefficient-looking code doesn't mean optimizing it will improve real performance.

## **6. Reverse engineer the differences between versions**

This is another major opportunity.

We could build an automated ONI version-difference analyzer.

### **Turbo Atlas — Version comparison**

**ONI U59**

Build 744825

**ONI U60**

Build 764025 research reference

**Semantic IL comparison**

Added methods

Removed methods

Changed algorithms

Changed native interfaces

Potentially obsolete patches

Changed performance characteristics

This would make future Klei updates significantly easier to handle.

Instead of waiting until something crashes, we could automatically identify which Turbo, Moono and Fast Track patches target changed methods.

## **7. Reverse engineer the native simulation more deeply**

Even though the Deep Research report suggests that managed gameplay is the larger immediate optimization target, we should still understand SimDLL comprehensively.

We already have an excellent starting point in [ONI Sim Vanilla](https://github.com/Salacious-Oni-Dev/oni-sim-vanilla?utm_source=chatgpt.com).

Its build tooling extracts managed structure layouts from the installed game assemblies and generates the native ABI header.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



We could compare four implementations:

| Implementation           | Purpose                             |
| ------------------------ | ----------------------------------- |
| Original Klei SimDLL     | Behavioural reference               |
| Decompiled native SimDLL | Algorithm investigation             |
| ONI Sim Vanilla          | Readable replacement implementation |
| ONI Sim Replacement      | Extended simulation architecture    |

Areas to investigate include floating-point operations, cell iteration order, gas and liquid displacement, thermal conduction, germ processing, radiation, simulation message ordering, worker synchronization and random-number generation.

This could help identify both missing behaviour in replacement implementations and opportunities nobody has optimized yet.

## **8. Make our AI agents work from evidence**

I would establish five new reverse-engineering agent roles.

| Agent | Assignment                                          |
| ----- | --------------------------------------------------- |
| RE-01 | Managed code and complete API inventory             |
| RE-02 | Native binaries and simulation reconstruction       |
| RE-03 | Assets, animation, shaders and rendering            |
| RE-04 | Runtime tracing, threading and dependency analysis  |
| RE-05 | Cross-version comparison and optimization discovery |

Each agent should have access to the same version-pinned local game files and shared knowledge base.

REA can be installed for supported local coding agents using its documented setup command:&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



```
npx rea-agents setup
```

For managed game code, I would also use ILSpy directly rather than relying entirely on REA.

```
dotnet tool install --global ilspycmd
```

Example decompilation, using the actual path to your installed game:

```
ilspycmd -p -o ./vanilla-decompiled ./Assembly-CSharp.dll
```

For native analysis, REA can use an existing Ghidra installation. Its built-in .NET analysis is static, so live debugging and profiling require complementary tools.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+1



Pin the tool versions once the environment is working to make findings reproducible.

## **9. Expanded project structure**

```
ONI-Turbo/
├── Turbo.Runtime/
├── Turbo.Core/
├── Turbo.Sim/
├── Turbo.Scheduler/
├── Turbo.Assets/
├── Turbo.Memory/
├── Turbo.Patcher/
├── Turbo.Profiler/
├── Turbo.Manager/
│
├── Turbo.Atlas/
│   ├── ManagedAnalyzer/
│   ├── NativeAnalyzer/
│   ├── AssetAnalyzer/
│   ├── CallGraph/
│   ├── StateMachineAnalyzer/
│   ├── ThreadingAnalyzer/
│   ├── VersionDiff/
│   ├── PatchInventory/
│   ├── OptimizationScanner/
│   ├── RuntimeTracing/
│   ├── KnowledgeBase/
│   └── MCP/
│
├── references/
│   ├── vanilla/
│   ├── moono/
│   ├── fast-track/
│   ├── sim-vanilla/
│   └── sim-replacement/
│
├── research/
├── benchmarks/
├── testing/
└── docs/
```

The `MCP` module could eventually expose our own ONI-specific tools to coding agents, such as:

```
oni.find_method
oni.get_decompiled_method
oni.find_callers
oni.find_callees
oni.get_field_writers
oni.get_thread_dependencies
oni.get_state_machine
oni.get_harmony_patches
oni.compare_game_versions
oni.get_native_implementation
oni.get_profile_data
oni.find_optimization_candidates
oni.find_undocumented_systems
```

These are proposed interfaces, not existing tools.

An agent could then ask which methods mutate a particular field, which threads access it, whether Fast Track already patches it, and how much CPU time it consumes — without independently rediscovering the entire system.

## **10. Additional handoff for your AI agents**

# ONI TURBO — PHASE 0B: COMPREHENSIVE REVERSE ENGINEERING

Expand the existing ONI Turbo Phase 0 research with a dedicated reverse-engineering and game-internals mapping initiative named Turbo Atlas.

## Objective

Obtain the most complete technically achievable understanding of vanilla Oxygen Not Included, including managed code, native binaries, runtime behaviour, assets, simulation semantics, scheduling, threading, memory layouts and subsystem dependencies.

Identify gaps in existing community knowledge and opportunities missed by Moono, Fast Track and other performance projects.

## Research tools

Investigate and use where appropriate:

- Reverse Engineer Anything: [https://github.com/morluto/rea](https://github.com/morluto/rea)
- Reverse Engineer Everything: [https://github.com/gryszzz/reverse-engineer-everything](https://github.com/gryszzz/reverse-engineer-everything)
- ReversePort: [https://github.com/laaielichter/reverseport](https://github.com/laaielichter/reverseport)
- ILSpy and ilspycmd
- dnSpyEx
- Ghidra and GhidraMCP
- Mono.Cecil
- dnlib
- AssetRipper
- UnityExplorer
- RenderDoc
- Frida
- Tracy
- PerfView
- EventPipe

## Required tasks

1. Inventory and hash every relevant game binary and asset container.
2. Decompile and index the managed gameplay assemblies from the locally owned game installation.
3. Generate complete managed type, method, field and dependency inventories.
4. Generate static call graphs, identifying unresolved dynamic calls.
5. Analyze native binaries and managed/native boundaries.
6. Compare original SimDLL behavior against ONI Sim Vanilla and ONI Sim Replacement.
7. Map simulation tick order and state-machine scheduling.
8. Map field reads, writes and mutation sites.
9. Identify thread ownership, synchronization and shared-state dependencies.
10. Map Harmony patch targets from Moono, Fast Track and other optimization mods.
11. Compare multiple locally available game builds using normalized IL and semantic diffs.
12. Analyze asset formats, dependencies, shader resources and loading behavior.
13. Collect runtime traces to validate static analysis.
14. Automatically discover candidate performance problems.
15. Build a searchable ONI internals knowledge base.
16. Design an ONI-specific MCP server for other AI agents.
17. Maintain a registry of unresolved functions, unknown algorithms and unverified assumptions.
18. Generate correctness tests for recovered behavior.
19. Identify additional reverse-engineering projects and tools that could improve the analysis.

## Mandatory deliverables

- Game architecture map.
- Managed code inventory.
- Native function inventory.
- ABI specification.
- Static and observed runtime call graphs.
- State-machine diagrams.
- Threading and synchronization map.
- Data ownership map.
- Asset dependency graph.
- Cross-version difference reports.
- Optimization overlap matrix.
- Unexplored subsystem inventory.
- Evidence-backed optimization backlog.
- Reproducible analysis tooling.
- Searchable shared knowledge base.
- Proposed ONI-specific MCP interface.

## Evidence requirements

Every significant conclusion must reference an exact game build, binary hash, assembly, method, metadata token, native address, runtime trace or reproducible experiment.

Distinguish decompiled observations from inferred behavior and dynamically verified behavior.

Do not assume decompiled code reproduces the original source perfectly. Cross-check ambiguous logic against IL or native assembly.

Do not assume static call graphs capture reflection, delegates, Harmony patches, native callbacks or all runtime behavior.

Do not claim complete understanding when unresolved gaps remain.

Keep the original game installation and saves untouched. Perform analysis on isolated local copies. Keep recovered proprietary material local.

Do not begin large-scale optimization implementation until the relevant subsystem has been mapped and its correctness constraints established.

The final objective is to provide every ONI Turbo agent with a reliable, evidence-backed understanding of the game, minimizing repeated investigation and enabling coordinated architectural optimization.

## **11. Revised research roadmap**

| Phase        | Objective                                             |
| ------------ | ----------------------------------------------------- |
| Phase 0A     | Community projects and external optimization research |
| **Phase 0B** | **Comprehensive vanilla ONI reverse engineering**     |
| Phase 0C     | Runtime profiling and automated bottleneck discovery  |
| Phase 0D     | Architecture selection and compatibility validation   |
| Phase 1      | Implementation of verified optimizations              |
| Phase 2      | Advanced architectural changes                        |
| Phase 3      | Experimental next-generation simulation               |

The current blocker is that we haven't inspected your actual installed game binaries, and I haven't tested REA or REE against ONI. Reverse engineering also cannot guarantee recovery of every original source-level detail, particularly from optimized native binaries.

**I would make Turbo Atlas a permanent part of ONI Turbo, not a one-time research exercise.** Every future game update could trigger a fresh analysis, identify changed behaviour, flag broken optimizations and update the shared knowledge available to our agents.

That could become one of the project's greatest advantages: an increasingly comprehensive understanding of ONI itself, rather than simply a collection of performance patches.





Are there better alternatives to read rea ree nowadays?


**Yes. As of November 2026, there are several alternatives to Reverse Engineer Anything (REA) and Reverse Engineer Everything (REE) worth considering.**

For ONI Turbo specifically, I would favour a combination of specialized reverse-engineering tools over relying exclusively on a general-purpose AI reverse-engineering framework.

REA is primarily an orchestration layer connecting agents to analysis engines. REE adds a persistent investigation workbench on top of REA. Neither necessarily provides a better decompiler than the underlying tools it uses.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+1



Our requirements are somewhat unusual: we want to systematically understand an entire game, maintain that knowledge across updates, and allow multiple AI agents to collaborate on performance engineering.

## **1. Best alternatives to REA and REE**

These are ranked by their potential usefulness to ONI Turbo, rather than general reverse-engineering popularity.

| Project                                                                                    | Specialization                                   | ONI relevance |
| ------------------------------------------------------------------------------------------ | ------------------------------------------------ | ------------- |
| [ILSpy MCP](https://github.com/cervonwong/ILSpy-MCP?utm_source=chatgpt.com)                | Managed .NET decompilation                       | Very high     |
| [mcp-dotNET](https://github.com/jumpifequal/mcp-dotnet?utm_source=chatgpt.com)             | IL analysis, cross-references and patching       | Very high     |
| [ILens](https://github.com/tadis174/ILens?utm_source=chatgpt.com)                          | Token-efficient .NET investigation               | Very high     |
| [ReVa](https://github.com/cyberkaida/reverse-engineering-assistant?utm_source=chatgpt.com) | Automated Ghidra analysis                        | Very high     |
| [Extended Ghidra MCP](https://github.com/bethington/ghidra-mcp?utm_source=chatgpt.com)     | Large-scale binary analysis                      | Very high     |
| [Official IDA MCP](https://github.com/HexRaysSA/ida-mcp?utm_source=chatgpt.com)            | Advanced native decompilation                    | High          |
| [Binary Ninja MCP](https://docs.binary.ninja/guide/mcp.html?utm_source=chatgpt.com)        | Native analysis and intermediate representations | High          |
| [Reverify](https://github.com/2akouwu/reverify?utm_source=chatgpt.com)                     | Deterministic verification of AI findings        | Very high     |
| [ReversePort](https://github.com/laaielichter/reverseport?utm_source=chatgpt.com)          | Game-specific analysis and porting               | High          |
| [GameFrame](https://github.com/tanepiper/game-frame?utm_source=chatgpt.com)                | Agent-driven game reconstruction                 | High          |
| [Rikugan](https://github.com/buzzer-re/Rikugan?utm_source=chatgpt.com)                     | Autonomous IDA and Binary Ninja agent            | Medium–high   |

## **2. The most important discovery: specialized .NET tools**

Because much of ONI's gameplay is written in managed C#, we don't need to reconstruct it from machine code.

### **mcp-dotNET**

This is particularly promising for our project. It combines **ILSpy and dnlib** into a single MCP server.

Its documented features include:

- C# decompilation.
- Original IL disassembly.
- Control-flow graphs.
- Callers and callees.
- Field readers and writers.
- Type hierarchies.
- Native P/Invoke discovery.
- Assembly metadata inspection.
- Direct IL modification.

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub

This covers many of the capabilities we previously proposed implementing ourselves in Turbo Atlas.

### **ILens**

ILens focuses on reducing the amount of context consumed by AI agents when investigating large .NET assemblies.

Rather than returning an entire decompiled assembly, an agent can request one method, a type summary, specific cross-references or a namespace inventory.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



For a project involving many agents investigating thousands of ONI classes, this could substantially reduce context consumption and repeated work.

### **AiNetCodeNavigator**

Another interesting newer project is [AiNetCodeNavigator](https://github.com/RalfHuesing/AiNetCodeNavigator?utm_source=chatgpt.com).

It combines Roslyn-based C# source navigation with ILSpy assembly inspection, including static call graphs, references and type hierarchies.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



This could help agents navigate both vanilla decompiled ONI and actual source repositories such as Fast Track and Moono. It is a less established project, however, and should be evaluated before becoming a core dependency.

## **3. Better native reverse-engineering tools**

For SimDLL and other compiled native libraries, I would investigate three primary options.

### **ReVa — best free automation candidate**

ReVa is a Ghidra-based MCP server supporting fully headless operation, Python scripting and automated analysis pipelines.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+1



It is particularly suitable for:

- Automated binary analysis.
- Repeatable investigations.
- Batch decompilation.
- Function and type recovery.
- Docker-based analysis environments.
- Integration with multiple coding agents.

### **Extended Ghidra MCP — best feature-rich free candidate**

The Bethington implementation extends the original GhidraMCP with over 200 tools, batch operations, headless execution, Ghidra Server integration and Docker deployment.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



This could be particularly useful for multiple agents collaborating on the same native binary.

### **IDA Pro with official MCP — premium candidate**

Hex-Rays now provides its own official MCP server with headless analysis through idalib.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+1



If we're willing to pay for professional tools, I would evaluate IDA alongside Binary Ninja.

| Capability           | Ghidra + ReVa | IDA Pro MCP | Binary Ninja MCP |
| -------------------- | ------------- | ----------- | ---------------- |
| Native decompilation | Yes           | Yes         | Yes              |
| Automated analysis   | Yes           | Yes         | Yes              |
| Headless operation   | Yes           | Yes         | Yes\*            |
| Agent integration    | Yes           | Yes         | Yes              |
| Advanced scripting   | Yes           | Yes         | Yes              |
| Free full workflow   | Yes           | No          | No               |

\*Binary Ninja's standalone headless MCP requires an appropriate paid edition.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://docs.binary.ninja\&sz=32)

Binary Ninja User Documentation



Using two independent decompilers would also help us investigate ambiguous native code rather than trusting a single reconstructed implementation.

## **4. Reverify — potentially essential**

[**Reverify**](https://github.com/2akouwu/reverify?utm_source=chatgpt.com) addresses one of the biggest problems with AI-assisted reverse engineering: hallucinated technical conclusions.

Instead of trusting the AI's interpretation, it uses deterministic tools to check claims against actual binary evidence. It also maintains persistent findings across agent sessions.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



**AI agent proposes a finding**

Algorithm, function behaviour or data layout

**Deterministic verification**

Binary evidence · IL · disassembly · executable tests

**Verified**

**Inconclusive**

**Refuted**

**Turbo Atlas knowledge base**

Persistent findings with evidence and verification status

I would investigate integrating Reverify's approach with ONI's existing `diffsim` infrastructure.

That would give us several levels of verification:

- Static managed-code verification.
- Native binary verification.
- Executable function-level tests.
- Simulation tick-by-tick comparison.
- Whole-colony behavioural testing.

## **5. Game-specific AI reverse engineering**

There are also newer frameworks designed specifically around understanding and reconstructing games.

| Project                                                                                                  | Interesting capabilities                                              |
| -------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------- |
| [ReversePort](https://github.com/laaielichter/reverseport?utm_source=chatgpt.com)                        | Game formats, engine detection, build comparisons, parity testing     |
| [GameFrame](https://github.com/tanepiper/game-frame?utm_source=chatgpt.com)                              | Agent workflows, exact behavioural reconstruction, documentation      |
| [Auto-Decomp](https://github.com/timfox/auto-decomp?utm_source=chatgpt.com)                              | Automated native function reconstruction and validation               |
| [Game Decomp Compendium](https://github.com/madpai/game-decomp-compendium?utm_source=chatgpt.com)        | Knowledge base of approximately 790 game RE projects and agent skills |
| [DecompDecomp](https://github.com/RetroReversing/decompdecomp?utm_source=chatgpt.com)                    | AI-assisted matching decompilation                                    |
| [Reverse Engineering Atlas](https://github.com/jammyfu/reverse-engineering-atlas?utm_source=chatgpt.com) | Discover existing reverse-engineering work                            |
| [LeanREA](https://github.com/dmore/leanrea-rev-eng-skill?utm_source=chatgpt.com)                         | Lightweight CLI-based alternative to REA                              |

ReversePort actually uses REA underneath, so it is an extension rather than an independent replacement. GameFrame and Auto-Decomp are particularly interesting because of their emphasis on reconstructing and validating behaviour.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub+4



## **6. Tools for gaps that REA and REE alone cannot solve**

| Tool                                                                | Purpose                                            |
| ------------------------------------------------------------------- | -------------------------------------------------- |
| Mono.Cecil                                                          | Automated managed IL analysis                      |
| dnlib                                                               | Managed metadata and assembly manipulation         |
| Roslyn                                                              | Semantic C# analysis                               |
| CodeQL                                                              | Automated code and data-flow queries               |
| PyGhidra                                                            | Programmatic native analysis                       |
| angr                                                                | Symbolic execution                                 |
| Z3                                                                  | Constraint solving and selected equivalence checks |
| [BinDiff](https://github.com/google/bindiff?utm_source=chatgpt.com) | Native binary version comparisons                  |
| Ghidriff                                                            | Ghidra-based binary differences                    |
| Diaphora                                                            | Function matching across builds                    |
| LIEF                                                                | Native executable format analysis                  |
| Frida                                                               | Runtime instrumentation                            |
| AssetRipper                                                         | Unity asset analysis                               |
| UnityExplorer                                                       | Live Unity object inspection                       |
| RenderDoc                                                           | Graphics pipeline analysis                         |
| Tracy                                                               | Runtime performance profiling                      |

BinDiff is especially relevant to maintaining ONI Turbo across game updates. It can match functions between binary versions and transfer existing analysis annotations.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



We can also use Harmony's existing `GetAllPatchedMethods()` and `GetPatchInfo()` APIs to automatically inventory active mod patches, rather than inferring every patch from source code.&#x20;

[image](https://www.google.com/s2/favicons?domain=https://github.com\&sz=32)

GitHub



## **7. My revised Turbo Atlas architecture**

## **Turbo Atlas 2.0**

**AI agents**

Codex · Claude Code · Gemini CLI

**Turbo Atlas MCP Gateway**

Unified ONI-specific analysis interface

**Managed analysis**

ILSpy · mcp-dotNET · ILens

**Native analysis**

ReVa · Ghidra · IDA

**Source analysis**

Roslyn · CodeQL

**Game analysis**

ReversePort · GameFrame

**Runtime analysis**

Frida · Tracy · Harmony

**Asset analysis**

AssetRipper · RenderDoc

**Version analysis**

BinDiff · semantic IL diff

**Behavioural verification**

Reverify · diffsim · tests

**Persistent evidence store**

SQLite · full-text search · dependency graph · version history

**ONI Turbo development**

Optimization discovery · correctness · regression testing

The gateway would hide the differences between individual analysis tools. Agents would request ONI-specific information instead of needing to know which decompiler or analysis engine provides it.

## **8. Don't make every agent reverse engineer everything**

I would split the process into two layers.

**Deterministic bulk analysis:** Automatically inventory every assembly, type, method, field, native import, known call relationship, allocation site and patch target.

**AI-assisted deep analysis:** Investigate ambiguous algorithms, architectural dependencies, performance bottlenecks, thread safety and optimization opportunities.

This should be more efficient than having expensive AI agents manually inspect every function in the game.

## **9. Final recommended stack**

| Role                        | First choice                    |
| --------------------------- | ------------------------------- |
| Managed decompilation       | ILSpy                           |
| Managed AI interface        | mcp-dotNET                      |
| Context-efficient queries   | ILens                           |
| Native automation           | ReVa + Ghidra                   |
| Secondary native decompiler | IDA or Binary Ninja             |
| Game-specific investigation | ReversePort + GameFrame         |
| Verification                | Reverify + diffsim              |
| Version tracking            | BinDiff + custom IL comparisons |
| Source-code intelligence    | Roslyn + CodeQL                 |
| Asset analysis              | AssetRipper                     |
| Runtime investigation       | Frida + Tracy                   |
| Persistent knowledge        | Custom Turbo Atlas              |
| General-purpose fallback    | REA / REE                       |

These recommendations are based on the projects' current documented capabilities, not hands-on comparative testing against ONI. Several newer projects still need evaluation for reliability, maintenance and large-scale analysis.

**I would no longer make REA or REE the foundation of Turbo Atlas.** I would retain them as optional general-purpose tools while building our primary workflow around specialized .NET analysis, native analysis, persistent evidence and automated verification.

For ONI, that is likely to be a more comprehensive and maintainable approach than using any single existing reverse-engineering framework.



Maintains after update is out of scope I would rather perfect one version and only then try newer ones



**ONI TURBO — IMPORTANT SCOPE REVISION**

ONI Turbo is a frozen-version optimization project, not a continuously maintained general-purpose mod.

Select one exact Oxygen Not Included build based on technical suitability, compatibility, DLC support and available community research. Freeze all relevant dependencies.

Future game update compatibility, automated version migration and cross-version patch maintenance are explicitly out of scope.

Prioritize deep, build-specific optimization over generality, including whole-program analysis, direct assembly rewriting, specialized data structures, generated code, native recompilation, profile-guided optimization, static dependency analysis and coordinated subsystem redesign.

Maintain an untouched vanilla reference for correctness testing and preserve the ability to roll back our own changes.

Do not reject an otherwise beneficial optimization solely because it would be difficult to maintain across future official game updates.

Preserve gameplay accuracy, visual fidelity, stability, save compatibility and desired mod functionality within the selected game version.

Only investigate migration to a newer ONI release once the selected version has reached a satisfactory level of optimization.




That changes the architecture significantly, and in a useful way. **ONI Turbo should target one frozen game version and optimize it as deeply as possible**, rather than behave like a continuously maintained Workshop mod.

We should treat that version as a fixed engineering platform.

## **1. Revised project scope**

| Previous approach                    | New approach                                               |
| ------------------------------------ | ---------------------------------------------------------- |
| Support future ONI updates           | Freeze one exact build                                     |
| Automatically detect broken patches  | Permanent, build-specific modifications                    |
| Maintain cross-version compatibility | Optimize for one known implementation                      |
| Preserve general Unity compatibility | Specialize for ONI's actual requirements                   |
| Generic hardware support             | Tune for your specific hardware                            |
| Continuous dependency updates        | Pin all dependencies                                       |
| Version migration infrastructure     | Out of scope                                               |
| Conventional mod architecture        | Direct runtime and assembly modifications where beneficial |

## **2. What this unlocks**

Without needing to accommodate future game updates, we can investigate much deeper optimizations:

- **Whole-program analysis:** Analyze the complete managed gameplay code and its dependencies.
- **Direct IL rewriting:** Replace expensive implementations without relying exclusively on Harmony.
- **Specialized data structures:** Design memory layouts around known game requirements.
- **Static dependency graphs:** Precompute relationships that cannot change in the selected build.
- **Generated code:** Replace reflection, serializers and repetitive dispatch with generated implementations.
- **Engine specialization:** Optimize Moono specifically for the Unity functionality ONI actually uses.
- **Cross-system optimization:** Coordinate gameplay, rendering, native simulation and worker scheduling.
- **Profile-guided compilation:** Optimize against representative colony workloads.
- **Precompiled assets:** Generate persistent, version-specific asset caches.
- **Native ABI specialization:** Target a single known simulation interface.
- **Selective native rewrites:** Move proven managed bottlenecks into optimized C++ or Rust where beneficial.

We would still need to account for dynamic gameplay and installed mods. Freezing a game version does not mean every runtime dependency becomes static.

## **3. Simplified Turbo Atlas**

We no longer need a substantial cross-version analysis infrastructure.

## **Turbo Atlas — Frozen Build Edition**

Permanent knowledge base for one exact ONI build

Complete managed code analysis

Complete native binary analysis

Asset and dependency inventory

Call graphs and data-flow analysis

Threading and scheduling analysis

Runtime profiling and tracing

Behavioural verification

AI agent knowledge base

~~Automatic game update support~~

~~Cross-version patch migration~~

~~Backward compatibility across game builds~~

We should still retain Git history and compare our own optimized builds against the frozen vanilla reference.

## **4. Select the best foundational version**

We shouldn't necessarily choose the newest ONI release. We should select the version offering the strongest technical foundation.

| Selection criterion                               | Importance |
| ------------------------------------------------- | ---------- |
| Moono compatibility                               | Critical   |
| Sim Vanilla compatibility                         | Critical   |
| Sim Replacement compatibility                     | Critical   |
| Fast Track compatibility                          | High       |
| DLC completeness                                  | High       |
| Game stability                                    | High       |
| Existing official optimizations                   | High       |
| Compatibility with your preferred mods            | High       |
| Availability of existing reverse-engineering work | High       |
| Release recency                                   | Low        |

The exact build remains to be determined. I would make that the first major architecture decision after our research.

## **5. Expanded performance philosophy**

We could take inspiration from projects that optimize a fixed software or hardware target, including:

| Project or technique          | Application                                                 |
| ----------------------------- | ----------------------------------------------------------- |
| LLVM Polly                    | Loop and memory access optimization                         |
| LLVM BOLT                     | Profile-guided native binary optimization                   |
| Meta HHVM                     | Specialized runtime execution                               |
| GraalVM                       | Whole-program analysis concepts                             |
| Unity Burst                   | SIMD and compiled numerical workloads                       |
| Halide                        | Separating computational algorithms from scheduling         |
| ISPC                          | Vectorized native computations                              |
| MLIR                          | Specialized computational transformations                   |
| Static recompilation projects | Converting known binary implementations into optimized code |
| Game decompilation projects   | Reconstructing and understanding fixed game builds          |

These are research candidates, not confirmed ONI-compatible technologies.

## **6. Revised development roadmap**

1. **Freeze** — Select the exact game build, DLCs, dependencies and hardware target.
2. **Understand** — Reverse engineer the relevant managed and native implementations comprehensively.
3. **Measure** — Establish detailed performance and correctness baselines.
4. **Integrate** — Combine Moono, Fast Track, SimDLL replacements and community optimizations.
5. **Specialize** — Remove unnecessary overhead and introduce build-specific optimizations.
6. **Rearchitect** — Replace proven bottleneck systems with superior implementations.
7. **Perfect** — Repeated profiling, optimization, differential testing and stability improvements.
8. **Saturate** — Approach practical hardware and algorithmic performance limits.
9. **Migrate (optional)** — Only consider a newer ONI version once the existing target is satisfactory.

## **7. Updated instruction for all AI agents**

**ONI TURBO — IMPORTANT SCOPE REVISION**

ONI Turbo is a frozen-version optimization project, not a continuously maintained general-purpose mod.

Select one exact Oxygen Not Included build based on technical suitability, compatibility, DLC support and available community research. Freeze all relevant dependencies.

Future game update compatibility, automated version migration and cross-version patch maintenance are explicitly out of scope.

Prioritize deep, build-specific optimization over generality, including whole-program analysis, direct assembly rewriting, specialized data structures, generated code, native recompilation, profile-guided optimization, static dependency analysis and coordinated subsystem redesign.

Maintain an untouched vanilla reference for correctness testing and preserve the ability to roll back our own changes.

Do not reject an otherwise beneficial optimization solely because it would be difficult to maintain across future official game updates.

Preserve gameplay accuracy, visual fidelity, stability, save compatibility and desired mod functionality within the selected game version.

Only investigate migration to a newer ONI release once the selected version has reached a satisfactory level of optimization.

**The project is now closer to creating a definitive performance edition of ONI than developing a performance mod.** We can optimize progressively until further improvements encounter genuine algorithmic or hardware limitations, without having Klei's next update invalidate our work.



Then when we feel like it near perfect we can somehow find all diff and focus on them instead of guessing each update what we should do



ONI TURBO — DEFERRED DELTA-DRIVEN MIGRATION STRATEGY

Optimize one frozen game version to near practical perfection before considering newer versions.

Continuous compatibility maintenance is explicitly out of scope.

During development, preserve an untouched vanilla reference, comprehensive reverse-engineering findings, semantic method fingerprints, dependency graphs, optimization records, architectural decisions, benchmark results and correctness tests.

These artifacts should primarily serve current development and verification, while also enabling eventual migration.

When migration becomes desirable, perform a three-way semantic comparison between:

1. Original frozen vanilla ONI.
2. Completed optimized ONI Turbo.
3. Newly selected vanilla ONI.

Identify direct changes, indirect dependency changes, native ABI changes, altered data layouts, new functionality, removed functionality and behavioural differences.

Preserve unaffected optimizations, selectively adapt affected optimizations, eliminate obsolete optimizations, and investigate newly introduced systems.

Use deterministic analysis and AI-assisted engineering to minimize unnecessary rediscovery.

Do not assume unchanged code guarantees unchanged behaviour.

Do not constrain current optimization decisions merely to simplify a hypothetical future migration.

Migration should be an occasional, deliberate engineering project—not a recurring maintenance obligation.



Exactly. Instead of continuously maintaining ONI Turbo against every update, we could adopt a **delta-driven migration strategy**.

Perfect one version, establish a comprehensive understanding of it, and only migrate when a newer version offers enough worthwhile improvements or content.

## **1. Three-way semantic comparison**

When we eventually migrate, we compare three versions:

Separate Klei's changes from our optimizations using the original vanilla build as a common ancestor.

This allows us to distinguish precisely what Klei changed from what we changed, rather than reverse engineering the entire game again.

## **2. What we would compare**

| Component            | Comparison technique                    |
| -------------------- | --------------------------------------- |
| Managed C#           | Semantic IL comparison                  |
| Native binaries      | BinDiff, Ghidriff, Diaphora             |
| Classes and methods  | Structural comparison                   |
| Data structures      | Field and memory layout comparison      |
| Native interfaces    | ABI comparison                          |
| Assets               | Content hashing and dependency analysis |
| Shaders              | Source or compiled shader comparison    |
| Simulation behaviour | Differential replay testing             |
| Gameplay mechanics   | Automated behavioural tests             |
| Performance          | Existing benchmark suite                |
| Threading            | Runtime trace comparison                |

We could skip intermediate game releases entirely and compare our chosen old version directly against the new target.

## **3. Automated change classification**

Turbo Atlas could classify every detected change.

### **Migration analysis**

Illustrative results, not actual ONI measurements

Unchanged — retain optimization

**82%**

Independent changes — merge candidate

**9%**

Overlapping changes — review

**5%**

New functionality — investigate

**3%**

Removed or obsolete systems

**1%**

The goal is to focus engineering effort on changed code and affected dependencies.

Importantly, an unchanged method can still behave differently if something it depends on has changed. Our knowledge graph would help identify these indirect effects.

## **4. Prepare for migration without developing migration support**

While optimizing our first version, we should retain the following information:

- Original method implementation and normalized IL hash.
- Optimized implementation.
- Reason for the optimization.
- Dependencies and assumptions.
- Measured performance improvement.
- Correctness tests.
- Modified data structures.
- Thread-safety requirements.
- Associated native functions.

This creates a permanent **optimization ledger**.

For example:

### **Optimization record — illustrative**

OPT-0042

**Incremental resource availability index**

| Subsystem               | Duplicant errands                    |
| ----------------------- | ------------------------------------ |
| Original implementation | Recorded vanilla method and IL hash  |
| Replacement             | Indexed resource lookup              |
| Dependencies            | Storage, debris, navigation          |
| Correctness             | Resource selection equivalence tests |
| Migration               | Revalidate if dependencies change    |

These records would be valuable for our current development anyway, so preparing them wouldn't mean wasting time on future compatibility.

## **5. Eventually automate migration using AI agents**

When we decide to migrate, agents could:

1. Decompile and index the new vanilla release.
2. Generate a semantic difference report.
3. Identify changed and affected subsystems.
4. Compare changes against our optimization ledger.
5. Detect optimizations that Klei has made obsolete.
6. Reapply independent optimizations.
7. Adapt conflicting implementations.
8. Investigate new functionality.
9. Run correctness and performance regression tests.
10. Produce a new optimized baseline.

Automated analysis and merging should be feasible for some changes, but major architectural conflicts would still require engineering and testing.

## **6. Revised long-term strategy**

**1**

**Freeze version A**

Select the strongest foundation.

**2**

**Understand version A**

Comprehensive reverse engineering.

**3**

**Optimize version A**

Integrate and develop improvements.

**4**

**Perfect version A**

Approach practical performance limits.

**5**

**Freeze completed edition A**

Preserve the optimized game permanently.

**6**

**Analyze version B**

Generate semantic and behavioural differences.

**7**

**Migrate selectively**

Focus on changes and affected dependencies.

**8**

**Perfect version B**

Repeat only when worthwhile.

## **7. Updated instruction for our AI agents**

ONI TURBO — DEFERRED DELTA-DRIVEN MIGRATION STRATEGY

Optimize one frozen game version to near practical perfection before considering newer versions.

Continuous compatibility maintenance is explicitly out of scope.

During development, preserve an untouched vanilla reference, comprehensive reverse-engineering findings, semantic method fingerprints, dependency graphs, optimization records, architectural decisions, benchmark results and correctness tests.

These artifacts should primarily serve current development and verification, while also enabling eventual migration.

When migration becomes desirable, perform a three-way semantic comparison between:

1. Original frozen vanilla ONI.
2. Completed optimized ONI Turbo.
3. Newly selected vanilla ONI.

Identify direct changes, indirect dependency changes, native ABI changes, altered data layouts, new functionality, removed functionality and behavioural differences.

Preserve unaffected optimizations, selectively adapt affected optimizations, eliminate obsolete optimizations, and investigate newly introduced systems.

Use deterministic analysis and AI-assisted engineering to minimize unnecessary rediscovery.

Do not assume unchanged code guarantees unchanged behaviour.

Do not constrain current optimization decisions merely to simplify a hypothetical future migration.

Migration should be an occasional, deliberate engineering project—not a recurring maintenance obligation.

**Each completed ONI Turbo edition would become a permanent, playable snapshot.** New official releases would be treated as collections of changes to evaluate, rather than obligations to update immediately.