# ONI Turbo Architecture & Reverse-Engineering Strategy (ChatGPT Archive)

- **Source:** archived ChatGPT conversation
- **Archived:** 2026-11-25

---

## Turn 1 (assistant)

**Deep Research has started working on ONI Turbo — Phase 0.**

I've passed it our full project context, technical objectives, previous research, agent handoff and instruction to defer licensing discussions.

Deep Research will present its research plan and deliver the completed technical report here.

---

## Turn 2 (assistant)

**Yes. As of November 2026, there are several alternatives to Reverse Engineer Anything (REA) and Reverse Engineer Everything (REE) worth considering.**

For ONI Turbo specifically, I would favour a combination of specialized reverse-engineering tools over relying exclusively on a general-purpose AI reverse-engineering framework.

REA is primarily an orchestration layer connecting agents to analysis engines. REE adds a persistent investigation workbench on top of REA. Neither necessarily provides a better decompiler than the underlying tools it uses. GitHub+1

Our requirements are somewhat unusual: we want to systematically understand an entire game, maintain that knowledge across updates, and allow multiple AI agents to collaborate on performance engineering.

## **1. Best alternatives to REA and REE**

These are ranked by their potential usefulness to ONI Turbo, rather than general reverse-engineering popularity.

| Project | Specialization | ONI relevance |
| --- | --- | --- |
| [ILSpy MCP](https://github.com/cervonwong/ILSpy-MCP) | Managed .NET decompilation | Very high |
| mcp-dotNET | IL analysis, cross-references and patching | Very high |
| ILens | Token-efficient .NET investigation | Very high |
| [ReVa](https://github.com/cyberkaida/reverse-engineering-assistant) | Automated Ghidra analysis | Very high |
| [Extended Ghidra MCP](https://github.com/bethington/ghidra-mcp) | Large-scale binary analysis | Very high |
| [Official IDA MCP](https://github.com/HexRaysSA/ida-mcp) | Advanced native decompilation | High |
| [Binary Ninja MCP](https://docs.binary.ninja/guide/mcp.html) | Native analysis and intermediate representations | High |
| [Reverify](https://github.com/2akouwu/reverify) | Deterministic verification of AI findings | Very high |
| [ReversePort](https://github.com/laaielichter/reverseport) | Game-specific analysis and porting | High |
| [GameFrame](https://github.com/tanepiper/game-frame) | Agent-driven game reconstruction | High |
| [Rikugan](https://github.com/buzzer-re/Rikugan) | Autonomous IDA and Binary Ninja agent | Medium–high |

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

GitHubThis covers many of the capabilities we previously proposed implementing ourselves in Turbo Atlas.

### **ILens**

ILens focuses on reducing the amount of context consumed by AI agents when investigating large .NET assemblies.

Rather than returning an entire decompiled assembly, an agent can request one method, a type summary, specific cross-references or a namespace inventory. GitHub

For a project involving many agents investigating thousands of ONI classes, this could substantially reduce context consumption and repeated work.

### **AiNetCodeNavigator**

Another interesting newer project is [AiNetCodeNavigator](https://github.com/RalfHuesing/AiNetCodeNavigator).

It combines Roslyn-based C# source navigation with ILSpy assembly inspection, including static call graphs, references and type hierarchies. GitHub

This could help agents navigate both vanilla decompiled ONI and actual source repositories such as Fast Track and Moono. It is a less established project, however, and should be evaluated before becoming a core dependency.

## **3. Better native reverse-engineering tools**

For SimDLL and other compiled native libraries, I would investigate three primary options.

### **ReVa — best free automation candidate**

ReVa is a Ghidra-based MCP server supporting fully headless operation, Python scripting and automated analysis pipelines. GitHub+1

It is particularly suitable for:

- Automated binary analysis.
- Repeatable investigations.
- Batch decompilation.
- Function and type recovery.
- Docker-based analysis environments.
- Integration with multiple coding agents.

### **Extended Ghidra MCP — best feature-rich free candidate**

The Bethington implementation extends the original GhidraMCP with over 200 tools, batch operations, headless execution, Ghidra Server integration and Docker deployment. GitHub

This could be particularly useful for multiple agents collaborating on the same native binary.

### **IDA Pro with official MCP — premium candidate**

Hex-Rays now provides its own official MCP server with headless analysis through idalib. GitHub+1

If we're willing to pay for professional tools, I would evaluate IDA alongside Binary Ninja.

| Capability | Ghidra + ReVa | IDA Pro MCP | Binary Ninja MCP |
| --- | --- | --- | --- |
| Native decompilation | Yes | Yes | Yes |
| Automated analysis | Yes | Yes | Yes |
| Headless operation | Yes | Yes | Yes* |
| Agent integration | Yes | Yes | Yes |
| Advanced scripting | Yes | Yes | Yes |
| Free full workflow | Yes | No | No |

*Binary Ninja's standalone headless MCP requires an appropriate paid edition. Binary Ninja User Documentation

Using two independent decompilers would also help us investigate ambiguous native code rather than trusting a single reconstructed implementation.

## **4. Reverify — potentially essential**

[**Reverify**](https://github.com/2akouwu/reverify) addresses one of the biggest problems with AI-assisted reverse engineering: hallucinated technical conclusions.

Instead of trusting the AI's interpretation, it uses deterministic tools to check claims against actual binary evidence. It also maintains persistent findings across agent sessions. GitHub

**AI agent proposes a finding**

Algorithm, function behaviour or data layout**Deterministic verification**

Binary evidence · IL · disassembly · executable tests**Verified**

**Inconclusive**

**Refuted**

**Turbo Atlas knowledge base**

Persistent findings with evidence and verification statusI would investigate integrating Reverify's approach with ONI's existing `diffsim` infrastructure.

That would give us several levels of verification:

- Static managed-code verification.
- Native binary verification.
- Executable function-level tests.
- Simulation tick-by-tick comparison.
- Whole-colony behavioural testing.

## **5. Game-specific AI reverse engineering**

There are also newer frameworks designed specifically around understanding and reconstructing games.

| Project | Interesting capabilities |
| --- | --- |
| [ReversePort](https://github.com/laaielichter/reverseport) | Game formats, engine detection, build comparisons, parity testing |
| [GameFrame](https://github.com/tanepiper/game-frame) | Agent workflows, exact behavioural reconstruction, documentation |
| [Auto-Decomp](https://github.com/timfox/auto-decomp) | Automated native function reconstruction and validation |
| [Game Decomp Compendium](https://github.com/madpai/game-decomp-compendium) | Knowledge base of approximately 790 game RE projects and agent skills |
| [DecompDecomp](https://github.com/RetroReversing/decompdecomp) | AI-assisted matching decompilation |
| [Reverse Engineering Atlas](https://github.com/jammyfu/reverse-engineering-atlas) | Discover existing reverse-engineering work |
| [LeanREA](https://github.com/dmore/leanrea-rev-eng-skill) | Lightweight CLI-based alternative to REA |

ReversePort actually uses REA underneath, so it is an extension rather than an independent replacement. GameFrame and Auto-Decomp are particularly interesting because of their emphasis on reconstructing and validating behaviour. GitHub+4

## **6. Tools for gaps that REA and REE alone cannot solve**

| Tool | Purpose |
| --- | --- |
| Mono.Cecil | Automated managed IL analysis |
| dnlib | Managed metadata and assembly manipulation |
| Roslyn | Semantic C# analysis |
| CodeQL | Automated code and data-flow queries |
| PyGhidra | Programmatic native analysis |
| angr | Symbolic execution |
| Z3 | Constraint solving and selected equivalence checks |
| [BinDiff](https://github.com/google/bindiff) | Native binary version comparisons |
| Ghidriff | Ghidra-based binary differences |
| Diaphora | Function matching across builds |
| LIEF | Native executable format analysis |
| Frida | Runtime instrumentation |
| AssetRipper | Unity asset analysis |
| UnityExplorer | Live Unity object inspection |
| RenderDoc | Graphics pipeline analysis |
| Tracy | Runtime performance profiling |

BinDiff is especially relevant to maintaining ONI Turbo across game updates. It can match functions between binary versions and transfer existing analysis annotations. GitHub

We can also use Harmony's existing `GetAllPatchedMethods()` and `GetPatchInfo()` APIs to automatically inventory active mod patches, rather than inferring every patch from source code. GitHub

## **7. My revised Turbo Atlas architecture**

## **Turbo Atlas 2.0**

**AI agents**

Codex · Claude Code · Gemini CLI**Turbo Atlas MCP Gateway**

Unified ONI-specific analysis interface**Managed analysis**

ILSpy · mcp-dotNET · ILens**Native analysis**

ReVa · Ghidra · IDA**Source analysis**

Roslyn · CodeQL**Game analysis**

ReversePort · GameFrame**Runtime analysis**

Frida · Tracy · Harmony**Asset analysis**

AssetRipper · RenderDoc**Version analysis**

BinDiff · semantic IL diff**Behavioural verification**

Reverify · diffsim · tests**Persistent evidence store**

SQLite · full-text search · dependency graph · version history**ONI Turbo development**

Optimization discovery · correctness · regression testingThe gateway would hide the differences between individual analysis tools. Agents would request ONI-specific information instead of needing to know which decompiler or analysis engine provides it.

## **8. Don't make every agent reverse engineer everything**

I would split the process into two layers.

**Deterministic bulk analysis:** Automatically inventory every assembly, type, method, field, native import, known call relationship, allocation site and patch target.

**AI-assisted deep analysis:** Investigate ambiguous algorithms, architectural dependencies, performance bottlenecks, thread safety and optimization opportunities.

This should be more efficient than having expensive AI agents manually inspect every function in the game.

## **9. Final recommended stack**

| Role | First choice |
| --- | --- |
| Managed decompilation | ILSpy |
| Managed AI interface | mcp-dotNET |
| Context-efficient queries | ILens |
| Native automation | ReVa + Ghidra |
| Secondary native decompiler | IDA or Binary Ninja |
| Game-specific investigation | ReversePort + GameFrame |
| Verification | Reverify + diffsim |
| Version tracking | BinDiff + custom IL comparisons |
| Source-code intelligence | Roslyn + CodeQL |
| Asset analysis | AssetRipper |
| Runtime investigation | Frida + Tracy |
| Persistent knowledge | Custom Turbo Atlas |
| General-purpose fallback | REA / REE |

These recommendations are based on the projects' current documented capabilities, not hands-on comparative testing against ONI. Several newer projects still need evaluation for reliability, maintenance and large-scale analysis.

**I would no longer make REA or REE the foundation of Turbo Atlas.** I would retain them as optional general-purpose tools while building our primary workflow around specialized .NET analysis, native analysis, persistent evidence and automated verification.

For ONI, that is likely to be a more comprehensive and maintainable approach than using any single existing reverse-engineering framework.

---

## Turn 3 (user)

Maintains after update is out of scope I would rather perfect one version and only then try newer ones

---

## Turn 4 (assistant)

That changes the architecture significantly, and in a useful way. **ONI Turbo should target one frozen game version and optimize it as deeply as possible**, rather than behave like a continuously maintained Workshop mod.

We should treat that version as a fixed engineering platform.

## **1. Revised project scope**

| Previous approach | New approach |
| --- | --- |
| Support future ONI updates | Freeze one exact build |
| Automatically detect broken patches | Permanent, build-specific modifications |
| Maintain cross-version compatibility | Optimize for one known implementation |
| Preserve general Unity compatibility | Specialize for ONI's actual requirements |
| Generic hardware support | Tune for your specific hardware |
| Continuous dependency updates | Pin all dependencies |
| Version migration infrastructure | Out of scope |
| Conventional mod architecture | Direct runtime and assembly modifications where beneficial |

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

Permanent knowledge base for one exact ONI buildComplete managed code analysis

Complete native binary analysis

Asset and dependency inventory

Call graphs and data-flow analysis

Threading and scheduling analysis

Runtime profiling and tracing

Behavioural verification

AI agent knowledge base

Automatic game update support

Cross-version patch migration

Backward compatibility across game builds

We should still retain Git history and compare our own optimized builds against the frozen vanilla reference.

## **4. Select the best foundational version**

We shouldn't necessarily choose the newest ONI release. We should select the version offering the strongest technical foundation.

| Selection criterion | Importance |
| --- | --- |
| Moono compatibility | Critical |
| Sim Vanilla compatibility | Critical |
| Sim Replacement compatibility | Critical |
| Fast Track compatibility | High |
| DLC completeness | High |
| Game stability | High |
| Existing official optimizations | High |
| Compatibility with your preferred mods | High |
| Availability of existing reverse-engineering work | High |
| Release recency | Low |

The exact build remains to be determined. I would make that the first major architecture decision after our research.

## **5. Expanded performance philosophy**

We could take inspiration from projects that optimize a fixed software or hardware target, including:

| Project or technique | Application |
| --- | --- |
| LLVM Polly | Loop and memory access optimization |
| LLVM BOLT | Profile-guided native binary optimization |
| Meta HHVM | Specialized runtime execution |
| GraalVM | Whole-program analysis concepts |
| Unity Burst | SIMD and compiled numerical workloads |
| Halide | Separating computational algorithms from scheduling |
| ISPC | Vectorized native computations |
| MLIR | Specialized computational transformations |
| Static recompilation projects | Converting known binary implementations into optimized code |
| Game decompilation projects | Reconstructing and understanding fixed game builds |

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

Writing**ONI TURBO — IMPORTANT SCOPE REVISION**

ONI Turbo is a frozen-version optimization project, not a continuously maintained general-purpose mod.

Select one exact Oxygen Not Included build based on technical suitability, compatibility, DLC support and available community research. Freeze all relevant dependencies.

Future game update compatibility, automated version migration and cross-version patch maintenance are explicitly out of scope.

Prioritize deep, build-specific optimization over generality, including whole-program analysis, direct assembly rewriting, specialized data structures, generated code, native recompilation, profile-guided optimization, static dependency analysis and coordinated subsystem redesign.

Maintain an untouched vanilla reference for correctness testing and preserve the ability to roll back our own changes.

Do not reject an otherwise beneficial optimization solely because it would be difficult to maintain across future official game updates.

Preserve gameplay accuracy, visual fidelity, stability, save compatibility and desired mod functionality within the selected game version.

Only investigate migration to a newer ONI release once the selected version has reached a satisfactory level of optimization.

**The project is now closer to creating a definitive performance edition of ONI than developing a performance mod.** We can optimize progressively until further improvements encounter genuine algorithmic or hardware limitations, without having Klei's next update invalidate our work.

---

## Turn 5 (user)

Then when we feel like it near perfect we can somehow find all diff and focus on them instead of guessing each update what we should do

---

## Turn 6 (assistant)

Exactly. Instead of continuously maintaining ONI Turbo against every update, we could adopt a **delta-driven migration strategy**.

Perfect one version, establish a comprehensive understanding of it, and only migrate when a newer version offers enough worthwhile improvements or content.

## **1. Three-way semantic comparison**

When we eventually migrate, we compare three versions:

Separate Klei's changes from our optimizations using the original vanilla build as a common ancestor.This allows us to distinguish precisely what Klei changed from what we changed, rather than reverse engineering the entire game again.

## **2. What we would compare**

| Component | Comparison technique |
| --- | --- |
| Managed C# | Semantic IL comparison |
| Native binaries | BinDiff, Ghidriff, Diaphora |
| Classes and methods | Structural comparison |
| Data structures | Field and memory layout comparison |
| Native interfaces | ABI comparison |
| Assets | Content hashing and dependency analysis |
| Shaders | Source or compiled shader comparison |
| Simulation behaviour | Differential replay testing |
| Gameplay mechanics | Automated behavioural tests |
| Performance | Existing benchmark suite |
| Threading | Runtime trace comparison |

We could skip intermediate game releases entirely and compare our chosen old version directly against the new target.

## **3. Automated change classification**

Turbo Atlas could classify every detected change.

### **Migration analysis**

Illustrative results, not actual ONI measurementsUnchanged — retain optimization

**82****%**

Independent changes — merge candidate

**9****%**

Overlapping changes — review

**5****%**

New functionality — investigate

**3****%**

Removed or obsolete systems

**1****%**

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

| Subsystem | Duplicant errands |
| --- | --- |
| Original implementation | Recorded vanilla method and IL hash |
| Replacement | Indexed resource lookup |
| Dependencies | Storage, debris, navigation |
| Correctness | Resource selection equivalence tests |
| Migration | Revalidate if dependencies change |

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

Select the strongest foundation.**2**

**Understand version A**

Comprehensive reverse engineering.**3**

**Optimize version A**

Integrate and develop improvements.**4**

**Perfect version A**

Approach practical performance limits.**5**

**Freeze completed edition A**

Preserve the optimized game permanently.**6**

**Analyze version B**

Generate semantic and behavioural differences.**7**

**Migrate selectively**

Focus on changes and affected dependencies.**8**

**Perfect version B**

Repeat only when worthwhile.
## **7. Updated instruction for our AI agents**

WritingONI TURBO — DEFERRED DELTA-DRIVEN MIGRATION STRATEGY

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
