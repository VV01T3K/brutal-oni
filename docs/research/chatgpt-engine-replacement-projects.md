# Engine Replacement Projects (ChatGPT Archive)

- **Source:** archived AI conversation
- **Archived:** 2026-11-25

---

## Turn 1 (assistant)

There is a particularly interesting niche here: **replacing a commercial game's underlying engine or runtime while retaining its original game logic, assets and potentially its mod ecosystem.** It's different from making a conventional performance mod or recreating a game from scratch.

The two projects you mentioned represent slightly different approaches:

| Project | Approach | Reported benefit |
| --- | --- | --- |
| RimWorld – Waylith | Official migration from Unity to a custom engine based on BRUTAL | 2–4× performance in developer tests |
| Oxygen Not Included – Moono | Unofficial replacement of the Unity layer, retaining original game DLLs and using .NET 10 CoreCLR | Up to 13× FPS in a late-game colony |
| Kitten Space Agency | Native game development using BRUTAL | Low-level control over rendering and simulation |

Moono is particularly interesting because it demonstrates that a third-party developer can replace the engine without rewriting the entire game. Players still need to own the original game. GitHub+2

- [Moono GitHub](https://github.com/tigin-backwards/oni-moono)
- [BRUTAL GitHub](https://github.com/ahwootech/BRUTAL)

## **1. Other projects doing something similar**

### **Direct engine or runtime replacements**

| Project | Original technology | What it replaces |
| --- | --- | --- |
| [FNA](https://github.com/FNA-XNA/FNA) | Microsoft XNA | Compatible game runtime |
| [MonoGame](https://github.com/MonoGame/MonoGame) | Microsoft XNA | Cross-platform game framework |
| [CNA.NET](https://libcna.com/docs/cna-net.html) | Microsoft XNA | C# API backed by a native C++ runtime |
| [OpenMW](https://github.com/OpenMW/openmw) | Morrowind engine | Entire engine |
| [OpenRCT2](https://github.com/OpenRCT2/OpenRCT2) | RollerCoaster Tycoon 2 | Engine and game implementation |
| [OpenTS2](https://github.com/LazyDuchess/OpenTS2) | The Sims 2 | Engine reimplementation |
| [Daggerfall Unity](https://github.com/Interkarma/daggerfall-unity) | Daggerfall engine | Entire engine |
| [Julius](https://github.com/bvschaik/julius) | Caesar III | Compatible game reimplementation |

Of these, **FNA is conceptually closest to Moono** because it implements an existing framework's API rather than requiring a complete rewrite of the game logic. GitHub+4

I haven't found another publicly documented Unity-to-BRUTAL compatibility project comparable to Moono.

### **Stationeers is already benefiting from BRUTAL**

An interesting discovery is that RocketWerkz released the **Stationeers Terrain Performance Update on November 9, 2026**, explicitly mentioning techniques developed through their work on BRUTAL.

It's not a complete engine replacement, but the original developers are already moving technology developed for BRUTAL into Stationeers. That makes it a less attractive target for an independent effort. SteamDB+1

## **2. Games that could benefit from a Moono-style project**

I've ranked these based on potential performance gains, technical feasibility, player demand and apparent competition from existing projects. The ratings are my engineering estimates, not measured benchmarks.

**Amazing Cultivation Simulator**

9/10

Implementation difficulty: Medium–high

**Timberborn**

9/10

Implementation difficulty: High

**Cities: Skylines 1**

8/10

Implementation difficulty: Very high

**Dyson Sphere Program**

8/10

Implementation difficulty: Very high

**Going Medieval**

7/10

Implementation difficulty: High

**Captain of Industry**

7/10

Implementation difficulty: High

**Kerbal Space Program 1**

6/10

Implementation difficulty: Very high

**Clanfolk**

5/10

Implementation difficulty: Very high

**1.** Amazing Cultivation Simulator**

Probably the closest technical candidate to RimWorld and ONI.

Opportunity: Very high

- Unity with confirmed Mono-based game assemblies.
- Simulation-heavy gameplay with relatively simple graphics.
- Existing Harmony modding infrastructure.
- Potential to reuse parts of Moono's compatibility layer.
- A sequel is in development, making long-term community maintenance of the original potentially valuable.

It has a substantial Chinese modding community, but I couldn't identify a major public engine replacement project. Searches of Chinese repositories would be necessary to establish this more confidently. Fandom+3

**2.** Timberborn**

Strong evidence of optimization potential and player demand.

Opportunity: Very high, but competition is growing

Several community projects already address performance:

- [TimberPerf](https://github.com/FezVrasta/timberperf)
- [LateGamePerformance](https://github.com/timbermods/LateGamePerformance)
- [Performance Plus](https://steamcommunity.com/sharedfiles/filedetails/?id=3830961792)

One existing mod specifically identifies overhead from Unity's collider synchronization. Others optimize pathfinding, hauling and repeated computations.

An engine replacement could complement those optimizations rather than duplicate them. The main obstacle would be the significantly more complicated 3D renderer, terrain and water presentation. GitHub+2

**3.** Cities: Skylines**

Potentially one of the most impactful projects, but also one of the hardest.

Opportunity: High

The original Cities: Skylines has aging Unity technology, complex simulation and a massive mod ecosystem.

The existing FPS Booster mod identifies more than 10,000 UI components being updated per frame, illustrating how much unnecessary work the original implementation can perform.

There are multiple performance mods, but I did not find a substantial drop-in replacement engine. Preserving compatibility with Workshop assets and existing mods would be the biggest challenge. Steam Community+1

**4.** Dyson Sphere Program**

Excellent potential for large-scale simulation optimization.

Opportunity: High, technically ambitious

Huge numbers of entities, factories, logistics vessels and planetary simulations make it a natural candidate for specialized technology.

BRUTAL's use in Kitten Space Agency also makes it an interesting framework for a planetary-scale renderer.

However, the DSP developers are already working on multithreaded simulation optimization. Some bottlenecks are inherent to the game's own algorithms, not just Unity. AMD GPUOpen+1

**5.** Going Medieval**

A smaller ecosystem worth investigating.

Opportunity: High

Its combination of colony simulation, voxel-like construction, pathfinding and terrain makes it a plausible candidate.

There is already a Harmony-based mod launcher, but I couldn't identify a serious community engine replacement. The official 1.0 release in March 2026 included mid- and late-game performance improvements.

[Existing mod launcher](https://github.com/benjaminfoo/GoingMedievalModLauncher) · [Official modding repository](https://github.com/FoxyVoxel/going-medieval-modding). GitHub+2

**6.** Captain of Industry**

Especially interesting for simulation and headless execution.

Opportunity: Medium–high

It has officially documented C# modding support and an established simulation architecture.

However, the developers already use a relatively modern Unity version. Before committing to a replacement, I would investigate whether the bottlenecks are actually in Unity, terrain rendering or the simulation itself.

[Official modding repository](https://github.com/MaFi-Games/Captain-of-industry-modding). GitHub+1

**7.** Kerbal Space Program**

Technically attractive but extremely ambitious.

Opportunity: Medium

Replacing Unity could help with large vessels, garbage collection and rendering. However, recreating physics behavior, vessel joints, terrain and mod compatibility would be a substantial undertaking.

There is also an existing community continuation called [KSP Retooled](https://github.com/KSP1Retooled/), as well as Kitten Space Agency in the same genre. GitHub

**8.** Clanfolk**

Looks ideal at first, but has an important technical obstacle.

Opportunity: Medium–low

Its 2D rendering and colony simulation would make it an obvious candidate. However, SteamDB detects both Unity IL2CPP and Burst.

IL2CPP makes Moono's approach considerably harder because game logic is compiled into native code rather than being readily reusable managed DLLs.

This would need to be investigated before starting anything. SteamDB+1

## **3. The potentially bigger project: reusable Unity compatibility layer**

Rather than making a separate engine replacement for every game, I think there is a more interesting opportunity: extracting a general-purpose compatibility layer from the Moono approach.

Proposed architecture — not an existing universal implementation.Essentially, an equivalent of FNA for a selected subset of Unity.

It wouldn't need to support every Unity feature. Initially, it could target older Mono-based management games with relatively simple rendering.

Potential shared components:

| Component | Reusability |
| --- | --- |
| Unity mathematical types | Very high |
| CoreCLR assembly loader | Very high |
| Input and timing | High |
| Asset loading | High |
| GameObject and component lifecycle | High |
| 2D sprite rendering | High |
| UI implementation | Medium |
| Physics | Medium–low |
| Complex custom shaders | Low |
| Game-specific behavior patches | Low |

Each additional game could contribute missing implementations to the common compatibility layer, reducing the cost of future ports.

## **4. How I would find additional candidates automatically**

Instead of manually searching for games, build a tool that analyzes Unity game installations and estimates how difficult they would be to port.

Useful existing tools include [Mono.Cecil](https://github.com/jbevain/cecil), [AssetRipper](https://github.com/AssetRipper/AssetRipper) and [Harmony](https://github.com/pardeike/Harmony).

The scanner could examine:

- Whether the game uses Mono or IL2CPP.
- All references to UnityEngine APIs.
- How many APIs Moono already implements.
- Dependencies on native plugins, physics, animation and terrain.
- Unity asset formats and versions.
- Separation between simulation and rendering code.
- Size and complexity of managed game assemblies.

It could then generate a compatibility report like this:

### **Unity Portability Analyzer**

IllustrativeExample report using hypothetical scan dataRuntime
# **Mono**

Portability score
# **78/100**

**Existing API coverage**

UnityEngine.CoreModule

88%

UnityEngine.Input

95%

UnityEngine.UI

62%

UnityEngine.Physics

24%

UnityEngine.Audio

74%

Missing API members**127**

Native dependencies**2**

IL2CPP detectedNo

Such a tool would also work particularly well with AI-assisted development: automatically identify missing API implementations, generate compatibility tests and compare their behavior against the original Unity runtime.

You would still need to check the relevant software licenses, game EULAs and redistribution restrictions. Ideally, the replacement would never distribute proprietary game code or assets.

## **5. Which project would I start?**

| Goal | Choice |
| --- | --- |
| Closest to Moono technically | Amazing Cultivation Simulator |
| Best documented demand for optimization | Timberborn |
| Largest potential community impact | Cities: Skylines 1 |
| Most ambitious simulation project | Dyson Sphere Program |
| Less crowded modding ecosystem | Going Medieval |
| Most reusable long-term project | Unity compatibility layer |
| Best initial development tool | Unity Portability Analyzer |

**My first choice would be Amazing Cultivation Simulator**, followed by Timberborn. I would analyze their DLLs against Moono's existing API implementations before writing any engine code.

The main limitation of this research is that I haven't inspected the actual game binaries or measured their performance bottlenecks. I also cannot establish the absence of private or obscure community projects, particularly in non-English communities.

Nevertheless, there appears to be a genuine gap between conventional Unity performance mods and complete game reimplementations. Moono occupies that gap, and a reusable version of its approach could potentially open up an entirely new category of game modding.

---

## Turn 2 (user)

arent there other games made in unity? wont all games on unity benefit from this?

---

## Turn 3 (assistant)

Yes. I focused too narrowly on colony simulators. There are thousands of Unity games, and a Moono-style compatibility layer could potentially benefit a much wider range of them.

However, **almost all Unity games could potentially benefit from some aspects of engine replacement, but not all would become significantly faster.** It depends on where the performance bottleneck is and how heavily the game relies on Unity-specific functionality.

| Bottleneck | Potential benefit |
| --- | --- |
| GameObject and component overhead | Very high |
| Excessive draw calls | Very high |
| Garbage collection and stuttering | High |
| Old Mono runtime | High |
| Main-thread engine overhead | High |
| Memory consumption | Potentially high |
| Poor game logic algorithms | Limited without additional patches |
| GPU-intensive graphics | Depends on renderer |
| Complex physics | Depends on replacement implementation |
| Network latency | Almost none |

A replacement engine could also offer native Linux support, headless execution, improved loading times, better debugging, and longer-term preservation of abandoned games.

## **More Unity games worth considering**

Beyond colony simulators, these are candidates I would investigate. Potential benefit and difficulty are preliminary estimates, not benchmark results.

| Game | Potential benefit | Porting difficulty |
| --- | --- | --- |
| Escape from Tarkov | Very high | Extreme |
| Rust | Very high | Extreme |
| 7 Days to Die | Very high | Very high |
| Valheim | Very high | High |
| Subnautica | High | High |
| Subnautica: Below Zero | High | High |
| Pathfinder: Kingmaker | High | Medium–high |
| Pathfinder: Wrath of the Righteous | High | High |
| Warhammer 40,000: Rogue Trader | High | High |
| Pillars of Eternity | High | Medium |
| Pillars of Eternity II | High | Medium–high |
| Battletech | Very high | High |
| MechWarrior Online | Excluded — CryEngine | — |
| Project Hospital | High | Medium |
| Parkitect | High | Medium–high |
| Two Point Hospital | High | High |
| Raft | High | High |
| The Forest | High | High |
| The Long Dark | Medium–high | High |
| Unturned | High | High |
| Ravenfield | High | High |
| Risk of Rain 2 | Medium–high | High |
| Lethal Company | Medium | High |
| Outer Wilds | Medium | Very high |
| Hearthstone | Medium | Very high |
| Slay the Spire | Excluded — libGDX | — |
| Hollow Knight | Low–medium | Medium |
| Cuphead | Low–medium | Medium |
| Ori and the Blind Forest | Medium | High |
| Ori and the Will of the Wisps | Medium | High |
| Firewatch | Medium | Medium–high |
| Disco Elysium | Medium–high | Medium–high |
| Solasta: Crown of the Magister | High | High |
| My Summer Car | High | High |

You can find a much larger catalog here:

- PCGamingWiki — Games using Unity
- Unity games released in 2025
- Unity games released in 2024

## **Games I would particularly investigate**

**BattleTech (2018)**

Turn-based combat, loading times, memory consumption and large modpacks. Being a mature game also reduces the risk of constant upstream updates breaking compatibility.

**Pathfinder: Kingmaker**

Older Unity technology, extensive managed game logic and an established modding ecosystem. Owlcat even has an open-source Mono profiler, which could be useful for investigating performance. OwlcatGames/OwlcatMonoProfiler · GitHub

**Project Hospital**

Relatively simple presentation, complex simulation and a smaller technical modding community. Potentially an excellent second target after ONI. Performance issues have been discussed by the developers and players. Steam Community

**My Summer Car**

Aging engine technology, extensive simulation and physics. A replacement could potentially improve performance, although reproducing physics and PlayMaker behavior would be challenging.

**Valheim**

Large player-built settlements, many persistent objects and garbage collection overhead. Existing performance monitoring and optimization mods provide useful starting points. Mods and community+1

**Subnautica**

World streaming, object management and large underwater bases. Its existing managed-code modding infrastructure is useful, and the original game is relatively mature. GitHub

## **Why can't Moono automatically support every Unity game?**

Unity is not just a renderer. It is an entire execution environment.

ONI primarily needs a particular subset of these features. A game like Valheim requires substantially more, including accurate 3D physics, terrain, lighting, animation and multiplayer behavior.

There are also two major categories of Unity games:

| Feature | Mono | IL2CPP |
| --- | --- | --- |
| Game code | Managed C# assemblies | Compiled native code |
| Reusing original DLLs | Relatively straightforward | Very difficult |
| Runtime replacement | More feasible | Much harder |
| Moono-style candidate | Good | Poor |

This distinction is arguably more important than the game's genre.

## **Another approach: optimize Unity without replacing it**

I also found a particularly relevant project published on March 31, 2026:

Better codegen for Unity games on Mono — Sebastian Schöner

It investigates improving Mono's generated machine code while retaining Unity itself. Sebastian Schöner

That suggests three possible levels of intervention:

| Approach | Compatibility | Effort | Potential gains |
| --- | --- | --- | --- |
| Improved Mono runtime | Broad | Lower | Moderate |
| Partial Unity subsystem replacement | Game-dependent | Medium | Moderate–high |
| Full Moono-style replacement | Game-specific | Very high | Potentially very high |

The first approach could potentially benefit hundreds of games without requiring their graphics, physics or UI systems to be rewritten.

## **Which games represent the biggest untapped opportunity?**

If your goal is to start an open-source project that nobody else is seriously developing, my preliminary shortlist would be:

1. **BattleTech**
2. **Project Hospital**
3. **Amazing Cultivation Simulator**
4. **Pathfinder: Kingmaker**
5. **My Summer Car**
6. **Parkitect**
7. **Pillars of Eternity II**
8. **Going Medieval**

I would prioritize older, predominantly single-player Mono-based games with performance problems, stable game versions and relatively simple rendering.

I haven't verified every game's current scripting backend or exhaustively searched for competing engine replacements. This is a candidate list for further technical investigation rather than a confirmed list of unoccupied projects.

Ultimately, the most ambitious opportunity is not porting one particular game. It's building **a Wine-like compatibility layer for Unity games**, allowing original game assemblies and assets to run on an independent, optimized engine. Even supporting a small percentage of the Unity catalog would make it a substantial project.

---

## Turn 4 (user)

any of the newer games like propably stolen??

---

## Turn 5 (assistant)

Do you mean **Probably Stolen**, a specific game, or newer Unity games such as **Schedule I**, **R.E.P.O.**, and **Lethal Company**?

Newer indie games could actually be excellent targets for a Moono-style project, particularly if they use Mono, have performance problems, and don't yet have an established engine optimization community.
