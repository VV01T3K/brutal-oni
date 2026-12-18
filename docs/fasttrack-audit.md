# Performance mod audit for U60-766861

## 2026-12-18 review

Compared [Fast Track 0.19.0.0](https://github.com/peterhaneve/ONIMods/compare/2db430c6...d46d8d48) with the November checkout and the 257 methods in the updated Moono runtime patch list. The [Linux test results](../benchmarks/results/2026-12-18-linux-moono/README.md) cover BrutalOni and Moono together. The external mods below were reviewed separately and were not loaded in those runs.

- **Safe cell search.** Fast Track now selects the three-integer overload of `SafeCellQuery.IsMatch`. Perf now does the same. The installed game still has the expected method body. The change removes ambiguity in patch selection.
- **Animation and critters.** The upstream changes to active batches and synchronizer timing are in the controller update replacement. Perf leaves that code to the game and Moono. The dirty check, static loop, achievement and idle movement ports need no corresponding change. The runtime list shows both deferred `MoveToNewCell` patches after Perf initializes. Moono's `fast-anim-events` also touches `StartQueuedAnim` to track events. Perf changes the play mode of static loops.
- **Other Fast Track changes.** Float formatting and UI allocation changes are candidates for a separate overlay benchmark. The new property texture callback type concerns the background worker. Perf only changes the update frequency. Avoid installing the full mod alongside these ports because Moono disables several optimizations in its presence.
- **[CycleTrim 0.4.28](https://github.com/LIghtJUNction/OniMods/blob/cycletrim-v0.4.28/mods/CycleTrim/Patches/FetchPickupCandidatePatch.cs).** Its sort shortcut requires strictly ordered output. Equal keys still sort to preserve tie behavior. Moono's [fetch-by-cell](https://github.com/tigin-backwards/oni-moono/blob/728998fd/src/OniMoono.GameTweaks/FetchByCell.cs) already replaces the same pickup method for supported groups and sorts a reduced set by tag and priority. A second replacement would compete with it. Measure the reduced list sizes and ordering before changing that sort.
- **[Colony Performance Fixes 1.20.1](https://steamcommunity.com/sharedfiles/filedetails/changelog/3823893994).** Its November change prioritizes fresh paths before choosing the next errand after terrain edits. Moono [repairs path costs](https://github.com/tigin-backwards/oni-moono/blob/728998fd/docs/tweaks/path-probe-repair.md) during scheduled probes. Forcing a probe before the next chore could change job selection. The steady saves do not measure that behavior, so leave scheduling alone.
- **Other projects.** [ONI Perf](https://github.com/Salacious-Oni-Mods/oni-perf-mod/releases/tag/v0.3.0) is unchanged. The Windows-only [replacement](https://github.com/Salacious-Oni-Dev/oni-sim-replacement/releases/tag/v0.1.0-beta.1) targets 764025 and [vanilla reference](https://github.com/Salacious-Oni-Dev/oni-sim-vanilla/releases/tag/v0.1.0-beta.1) targets 744825. Keep the patched Rust RC-4.4.

## Historical review through OPT-0020

Audited `peterhaneve/ONIMods` (`vendor/ONIMods/FastTrack`, MIT License) against our live 268-method Moono runtime Harmony patch graph (`benchmarks/raw/opt0018-icecity-6x-verify-patches.txt`) and `OPT-0001..0019`.

### Summary of Overlap vs New Wins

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

### Other Community Perf Mods Checked
- **Fast Save / Better Save:** Fully superseded by Moono's native zlib-ng + background-save stack.
- **Colony Performance Fix / ONI Perf Mod:** Older Unity-Mono mods whose patches overlap with Klei U60 + Moono + Fast Track.
- **`oni-sim-vanilla` / `oni-sim-replacement`:** Windows-only, pinned to U59 (`744825`); superseded on Linux U60 by our patched `ONI-SimDLL_Rust` (`d3-rayon` + `OPT-0006..0016` + PGO v2, **5.69× faster** than stock).
