# Fast Track & Community Performance Mod Audit (vs Moono + ONI Turbo `OPT-0001..0020`)

Audited `peterhaneve/ONIMods` (`vendor/ONIMods/FastTrack`, MIT License) against our live 268-method Moono runtime Harmony patch graph (`benchmarks/raw/opt0018-icecity-6x-verify-patches.txt`) and `OPT-0001..0019`.

## Summary of Overlap vs New Wins

| Fast Track Subsystem | Status vs Moono + ONI Turbo | Action |
|---|---|---|
| **Save / Serialization (`FastSave`)** | Covered by Moono `fast-serialization`, `fast-save-compression`, `background-save`, `no-save-gc`, `fast-save-roots`. | Skip (duplicate) |
| **Reachability (`FastReachabilityMonitor`, `FastGroupProber`)** | Covered by Moono `instant-reachability` + `path-probe-repair` + `paged-path-grids`. | Skip (conflict/duplicate) |
| **Fetch / Pickups (`PickupableSensor`, `FetchManager`)** | Covered by Moono `fetch-by-cell` + `fast-offset-tables`. | Skip (duplicate) |
| **Conduits / Rails (`ConduitPatches`)** | Covered by Moono `fast-conduit-sorts`, `fast-conveyor-paths`, `fast-pipe-rebuilds`, `off-screen-conveyors`, `direct-rail-bridges`. | Skip (duplicate) |
| **KAnim / PropertyTextures (`VisualPatches`)** | Covered by Moono Vulkan batching + our `OPT-0011` (`PropertyTextures` half-rate) + `OPT-0019` (`KBatchedAnimUpdater` half-rate, -45% Vulkan uploads). | Skip (duplicate) |
| **UI Screens (`UIPatches`, 129 patches)** | Mostly closed-screen/hover-card/table-row optimizations; largely covered by Klei U60 + Moono `lazy-table-refresh`, `fast-table-rows`, `fix-table-scroll`. | Low priority (UI-only) |
| **`SafeCellQuery.IsMatch` early-exit (`SensorPatches`)** | **NOT in Moono.** Cancels `SafeCellQuery` BFS once a cell meets all `SafeFlags` criteria. 100% exact. | **Ported → `OPT-0020a`** |
| **`ColonyAchievementTracker.RenderEveryTick` O(1) (`GamePatches`)** | **NOT in Moono.** Replaces O(N) dictionary-by-index linear scan every frame with O(1) `Db` lookup. | **Ported → `OPT-0020b`** |
| **Off-screen critter idle wander throttle (`IdleMove.cs`)** | **NOT in Moono.** Cuts random off-screen critter idle pathing (`UpdateNavigator`, #2 bucket) at `>3x` while keeping on-screen & chore movement 100% normal. | **Ported → `OPT-0020c`** |

## Other Community Perf Mods Checked
- **Fast Save / Better Save:** Fully superseded by Moono's native zlib-ng + background-save stack.
- **Colony Performance Fix / ONI Perf Mod:** Older Unity-Mono mods whose patches overlap with Klei U60 + Moono + Fast Track.
- **`oni-sim-vanilla` / `oni-sim-replacement`:** Windows-only, pinned to U59 (`744825`); superseded on Linux U60 by our patched `ONI-SimDLL_Rust` (`d3-rayon` + `OPT-0006..0016` + PGO v2, **5.69× faster** than stock).
