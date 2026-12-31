using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    /// <summary>
    /// Low-rate, low-memory in-game sampler for Duplicant activity timelines and walking heat maps.
    /// Hooked to GameClock.Sim33ms so it only advances when the simulation ticks (never while paused)
    /// and resets automatically when a different colony is loaded.
    /// </summary>
    internal static class DupeSampler
    {
        internal const float WalkIntervalSeconds = 1.0f;
        internal const float TimelineIntervalSeconds = 2.5f;
        internal const float CycleSeconds = 600f;
        internal const int SlotsPerCycle = 240; // 600s / 2.5s = 10 slots per 25s schedule block
        internal const int RingSlots = SlotsPerCycle * 2; // Keep up to 2 full cycles (480 bytes/dupe)
        private const int MaxWalkCellsPerWorld = 8192;

        // Compact 1-byte timeline codes.
        internal const byte CodeNone = 0;
        internal const byte CodeWork = 1;
        internal const byte CodeWalk = 2;
        internal const byte CodeSleep = 3;
        internal const byte CodeEat = 4;
        internal const byte CodeToilet = 5;
        internal const byte CodeBreak = 6;
        internal const byte CodeOther = 7;
        // Idle codes encode the classified reason directly in the same byte.
        internal const byte CodeIdleNoErrands = 10;
        internal const byte CodeIdleNotPermitted = 11;
        internal const byte CodeIdleUnreachable = 12;
        internal const byte CodeIdleSchedule = 13;
        internal const byte CodeIdleUnknown = 14;

        internal sealed class DupeTimeline
        {
            internal readonly byte[] Ring = new byte[RingSlots];
            internal int LastSlotIndex = -1;
            internal int SamplesRecorded;
            internal int IdleNoErrands;
            internal int IdleNotPermitted;
            internal int IdleUnreachable;
            internal int IdleSchedule;
            internal int IdleUnknown;
        }

        internal sealed class WorldWalkData
        {
            internal readonly Dictionary<int, int> CellCounts = new Dictionary<int, int>(512);
            internal int TotalSamples;
        }

        private static Game _trackedGame;
        private static float _walkAccum;
        private static float _timelineAccum;
        /// <summary>Why recording ended early in this colony, or null.</summary>
        internal static string StoppedBecause { get; private set; }
        internal static float WalkSimSeconds { get; private set; }
        internal static float TimelineSimSeconds { get; private set; }

        private static readonly Dictionary<int, DupeTimeline> Timelines = new Dictionary<int, DupeTimeline>();
        private static readonly Dictionary<int, WorldWalkData> WalkByWorld = new Dictionary<int, WorldWalkData>();

        internal static void ResetIfColonyChanged()
        {
            if (ReferenceEquals(_trackedGame, Game.Instance)) return;
            _trackedGame = Game.Instance;
            StoppedBecause = null;
            _walkAccum = 0f;
            _timelineAccum = 0f;
            WalkSimSeconds = 0f;
            TimelineSimSeconds = 0f;
            Timelines.Clear();
            WalkByWorld.Clear();
        }

        internal static DupeTimeline GetTimeline(int instanceId) =>
            Timelines.TryGetValue(instanceId, out DupeTimeline t) ? t : null;

        internal static WorldWalkData GetWalkData(int worldId) =>
            WalkByWorld.TryGetValue(worldId, out WorldWalkData w) ? w : null;

        [HarmonyPatch(typeof(GameClock), "Sim33ms")]
        private static class ClockTick
        {
            private static void Postfix(float dt)
            {
                if (dt <= 0f || Game.Instance == null || GameClock.Instance == null || ClusterManager.Instance == null)
                    return;
                if (App.isLoading || KMonoBehaviour.isLoadingScene || Game.Instance.IsLoading())
                    return;

                ResetIfColonyChanged();
                if (StoppedBecause != null) return;
                try { Sample(dt); }
                catch (Exception ex)
                {
                    // An exception escaping here would break the game clock. The reads report that recording stopped.
                    StoppedBecause = ex.Message;
                    UnityEngine.Debug.LogWarning($"[BrutalOni.Bridge] Duplicant recording stopped: {ex}");
                }
            }

            private static void Sample(float dt)
            {
                _walkAccum += dt;
                if (_walkAccum >= WalkIntervalSeconds)
                {
                    WalkSimSeconds += _walkAccum;
                    _walkAccum = 0f;
                    SampleWalking();
                }

                _timelineAccum += dt;
                if (_timelineAccum >= TimelineIntervalSeconds)
                {
                    TimelineSimSeconds += _timelineAccum;
                    _timelineAccum = 0f;
                    SampleTimelines();
                }
            }
        }

        private static void SampleWalking()
        {
            var dupes = Components.LiveMinionIdentities.Items;
            for (int i = 0; i < dupes.Count; i++)
            {
                MinionIdentity dupe = dupes[i];
                if (dupe == null) continue;
                if (!dupe.TryGetComponent(out Navigator nav) || !nav.IsMoving()) continue;
                int cell = Grid.PosToCell(dupe);
                if (!Grid.IsValidCell(cell)) continue;
                int worldId = Grid.WorldIdx[cell];
                if (worldId == ClusterManager.INVALID_WORLD_IDX) continue;

                if (!WalkByWorld.TryGetValue(worldId, out WorldWalkData data))
                {
                    data = new WorldWalkData();
                    WalkByWorld[worldId] = data;
                }
                if (data.CellCounts.TryGetValue(cell, out int count))
                {
                    data.CellCounts[cell] = count + 1;
                    data.TotalSamples++;
                }
                else if (data.CellCounts.Count < MaxWalkCellsPerWorld)
                {
                    data.CellCounts[cell] = 1;
                    data.TotalSamples++;
                }
            }
        }

        private static void SampleTimelines()
        {
            int absSlot = (int)Math.Floor(GameClock.Instance.GetTimeAsDouble() / TimelineIntervalSeconds);
            var dupes = Components.LiveMinionIdentities.Items;
            Db db = Db.Get();
            for (int i = 0; i < dupes.Count; i++)
            {
                MinionIdentity dupe = dupes[i];
                if (dupe == null || !dupe.TryGetComponent(out KPrefabID prefab)) continue;
                int id = prefab.InstanceID;
                if (!Timelines.TryGetValue(id, out DupeTimeline tl))
                {
                    tl = new DupeTimeline();
                    Timelines[id] = tl;
                }

                byte code = ClassifyDupeNow(dupe, db);
                int ringIdx = ((absSlot % RingSlots) + RingSlots) % RingSlots;
                tl.Ring[ringIdx] = code;
                tl.LastSlotIndex = absSlot;
                tl.SamplesRecorded++;

                switch (code)
                {
                    case CodeIdleNoErrands: tl.IdleNoErrands++; break;
                    case CodeIdleNotPermitted: tl.IdleNotPermitted++; break;
                    case CodeIdleUnreachable: tl.IdleUnreachable++; break;
                    case CodeIdleSchedule: tl.IdleSchedule++; break;
                    case CodeIdleUnknown: tl.IdleUnknown++; break;
                }
            }
        }

        internal static bool IsIdleCode(byte code) => code >= CodeIdleNoErrands && code <= CodeIdleUnknown;

        internal static char CodeToChar(byte code)
        {
            switch (code)
            {
                case CodeWork: return 'W';
                case CodeWalk: return 'T';
                case CodeSleep: return 'S';
                case CodeEat: return 'E';
                case CodeToilet: return 'P';
                case CodeBreak: return 'B';
                case CodeOther: return 'O';
                case CodeIdleNoErrands:
                case CodeIdleNotPermitted:
                case CodeIdleUnreachable:
                case CodeIdleSchedule:
                case CodeIdleUnknown:
                    return 'I';
                default:
                    return '.';
            }
        }

        internal static byte ClassifyDupeNow(MinionIdentity dupe, Db db)
        {
            Chore chore = dupe.TryGetComponent(out ChoreDriver driver) ? driver.GetCurrentChore() : null;
            if (chore == null) return CodeOther;

            ChoreType ct = chore.choreType;
            if (ct == db.ChoreTypes.Idle)
                return ClassifyIdleCode(dupe);

            bool moving = dupe.TryGetComponent(out Navigator nav) && nav.IsMoving();
            if (moving) return CodeWalk;

            byte personal = ClassifyPersonalChoreType(ct, db);
            if (personal != CodeNone) return personal;

            ReportManager.ReportType rt = chore.GetReportType();
            if (dupe.TryGetComponent(out WorkerBase worker))
            {
                Workable w = worker.GetWorkable();
                if (w != null) rt = w.GetReportType();
            }
            if (rt == ReportManager.ReportType.IdleTime) return ClassifyIdleCode(dupe);
            if (rt == ReportManager.ReportType.TravelTime) return CodeWalk;
            if (rt == ReportManager.ReportType.PersonalTime) return CodeBreak;
            if (rt == ReportManager.ReportType.WorkTime) return CodeWork;
            return CodeOther;
        }

        internal static byte ClassifyPersonalChoreType(ChoreType ct, Db db)
        {
            if (ct == null) return CodeNone;
            if (ct == db.ChoreTypes.Sleep || ct == db.ChoreTypes.BionicBedtimeMode
                || ct == db.ChoreTypes.SleepDueToDisease || ct == db.ChoreTypes.BionicRestDueToDisease)
                return CodeSleep;
            if (ct == db.ChoreTypes.Eat)
                return CodeEat;
            if (ct == db.ChoreTypes.Pee || ct == db.ChoreTypes.ExpellGunk
                || ct == db.ChoreTypes.WashHands || ct == db.ChoreTypes.Shower)
                return CodeToilet;
            if (ct == db.ChoreTypes.Relax || ct == db.ChoreTypes.RelaxingArt
                || ct == db.ChoreTypes.Party || ct == db.ChoreTypes.JoyReaction)
                return CodeBreak;
            if (ct.urge == db.Urges.Sleep) return CodeSleep;
            if (ct.urge == db.Urges.Eat) return CodeEat;
            if (ct.urge == db.Urges.Pee || ct.urge == db.Urges.Shower) return CodeToilet;
            if (ct.urge == db.Urges.RestDueToDisease) return CodeSleep;
            return CodeNone;
        }

        internal static byte ClassifyIdleCode(MinionIdentity dupe)
        {
            IdleDiagnosis diag = DiagnoseIdle(dupe);
            switch (diag.PrimaryReason)
            {
                case "schedule": return CodeIdleSchedule;
                case "unreachable": return CodeIdleUnreachable;
                case "not_permitted": return CodeIdleNotPermitted;
                case "no_errands": return CodeIdleNoErrands;
                default: return CodeIdleUnknown;
            }
        }

        internal sealed class IdleDiagnosis
        {
            internal string PrimaryReason;
            internal int FailedUnreachable;
            internal int FailedNotPermitted;
            internal int FailedSchedule;
            internal int FailedAlreadyTaken;
            internal int FailedOther;
            internal int WorldChoresTotal;
            internal readonly HashSet<string> BlockedGroups = new HashSet<string>(StringComparer.Ordinal);
        }

        /// <summary>
        /// Pure read-only diagnosis of why a Duplicant is idle, using ChoreConsumer's last precondition
        /// snapshot, GlobalChoreProvider's world chore lists, and the current ScheduleBlock.
        /// </summary>
        internal static IdleDiagnosis DiagnoseIdle(MinionIdentity dupe)
        {
            var diag = new IdleDiagnosis { PrimaryReason = "unknown" };
            if (dupe == null) return diag;

            // Check whether current schedule block forbids Work.
            bool workAllowedBySchedule = true;
            if (dupe.TryGetComponent(out Schedulable schedulable))
            {
                Schedule schedule = schedulable.GetSchedule();
                if (schedule != null)
                {
                    List<ScheduleBlock> blocks = schedule.GetBlocks();
                    int idx = schedule.GetCurrentBlockIdx();
                    if (blocks != null && idx >= 0 && idx < blocks.Count)
                    {
                        ScheduleBlock block = blocks[idx];
                        workAllowedBySchedule = block.IsAllowed(Db.Get().ScheduleBlockTypes.Work);
                    }
                }
            }

            // Count world chores from GlobalChoreProvider (read-only).
            WorldContainer world = dupe.GetMyWorld();
            if (world != null && GlobalChoreProvider.Instance != null)
            {
                int parentId = world.ParentWorldId;
                if (GlobalChoreProvider.Instance.choreWorldMap.TryGetValue(parentId, out List<Chore> chores) && chores != null)
                    diag.WorldChoresTotal += chores.Count;
                if (GlobalChoreProvider.Instance.fetchMap.TryGetValue(parentId, out List<FetchChore> fetches) && fetches != null)
                    diag.WorldChoresTotal += fetches.Count;
            }

            // Inspect ChoreConsumer's last precondition snapshot (pure read-only).
            if (dupe.TryGetComponent(out ChoreConsumer consumer))
            {
                ChoreConsumer.PreconditionSnapshot snap = consumer.GetLastPreconditionSnapshot();
                if (snap != null && snap.failedContexts != null)
                {
                    for (int i = 0; i < snap.failedContexts.Count; i++)
                    {
                        Chore.Precondition.Context ctx = snap.failedContexts[i];
                        if (ctx.chore == null || ctx.chore.isNull) continue;
                        List<Chore.PreconditionInstance> pcs = ctx.chore.GetPreconditions();
                        if (pcs == null || ctx.failedPreconditionId < 0 || ctx.failedPreconditionId >= pcs.Count) continue;
                        string pcId = pcs[ctx.failedPreconditionId].condition.id;
                        if (string.IsNullOrEmpty(pcId)) continue;

                        if (pcId == "CanMoveTo" || pcId == "CanMoveToCell"
                            || pcId == "CanMoveToDynamicCell" || pcId == "CanMoveToDynamicCellUntilBegun"
                            || pcId == "CanPickup")
                        {
                            diag.FailedUnreachable++;
                        }
                        else if (pcId == "IsPermitted" || pcId == "HasSkillPerk"
                            || pcId == "IsAssignedToMe" || pcId == "IsPreferredAssignable"
                            || pcId == "IsInMyRoom" || pcId == "ConsumerHasTrait"
                            || pcId == "NoBionic" || pcId == "IsBionic")
                        {
                            diag.FailedNotPermitted++;
                            if (ctx.chore.choreType?.groups != null)
                            {
                                for (int g = 0; g < ctx.chore.choreType.groups.Length; g++)
                                {
                                    if (diag.BlockedGroups.Count < 4)
                                        diag.BlockedGroups.Add(Reads.Clean(ctx.chore.choreType.groups[g].Name));
                                }
                            }
                        }
                        else if (pcId == "IsScheduledTime")
                        {
                            diag.FailedSchedule++;
                        }
                        else if (pcId == "IsPreemptable" || pcId == "IsMoreSatisfyingEarly" || pcId == "IsMoreSatisfyingLate")
                        {
                            diag.FailedAlreadyTaken++;
                        }
                        else
                        {
                            diag.FailedOther++;
                        }
                    }
                }
            }

            // Decide primary reason without guessing.
            if (!workAllowedBySchedule || (diag.FailedSchedule > 0 && diag.FailedUnreachable == 0 && diag.FailedNotPermitted == 0))
                diag.PrimaryReason = "schedule";
            else if (diag.FailedUnreachable > 0 && diag.FailedUnreachable >= diag.FailedNotPermitted)
                diag.PrimaryReason = "unreachable";
            else if (diag.FailedNotPermitted > 0)
                diag.PrimaryReason = "not_permitted";
            else if (diag.WorldChoresTotal == 0 || (diag.FailedUnreachable == 0 && diag.FailedNotPermitted == 0 && diag.FailedSchedule == 0))
                diag.PrimaryReason = "no_errands";
            else
                diag.PrimaryReason = "unknown";

            return diag;
        }
    }

    internal static partial class Reads
    {
        // ====================================================================
        // Task 1: dupe_time — time breakdown, cycle timeline, idle diagnosis
        // ====================================================================

        private static JToken DupeTime(JObject args)
        {
            DupeSampler.ResetIfColonyChanged();
            WorldContainer only = FindWorld(args);
            string query = Text(args, "query");
            int cyclesWanted = Int(args, "cycles", 1, 1, 10);

            Db db = Db.Get();
            int currentCycle = GameClock.Instance.GetCycle() + 1;
            float cyclePct = GameClock.Instance.GetCurrentCycleAsPercentage();
            int nowAbsSlot = (int)Math.Floor(GameClock.Instance.GetTimeAsDouble() / DupeSampler.TimelineIntervalSeconds);
            int cycleStartSlot = (int)Math.Floor(GameClock.Instance.GetCycle() * (double)DupeSampler.SlotsPerCycle);

            // Gather DailyReports from ReportManager (today + up to cyclesWanted-1 completed reports, read-only).
            var reports = new List<ReportManager.DailyReport>();
            if (ReportManager.Instance != null)
            {
                if (ReportManager.Instance.TodaysReport != null)
                    reports.Add(ReportManager.Instance.TodaysReport);
                List<ReportManager.DailyReport> past = ReportManager.Instance.reports;
                if (past != null)
                {
                    for (int r = past.Count - 1; r >= 0 && reports.Count < cyclesWanted; r--)
                    {
                        if (past[r] != null && !ReferenceEquals(past[r], ReportManager.Instance.TodaysReport))
                            reports.Add(past[r]);
                    }
                }
            }

            var live = Components.LiveMinionIdentities.Items;
            var dupesOut = new JArray();
            var schedulesUsed = new Dictionary<Schedule, JObject>();
            var idleNowList = new List<string>();
            float sumWork = 0f, sumWalk = 0f, sumPersonal = 0f, sumIdle = 0f, sumTotal = 0f;
            int matchedCount = 0;

            for (int i = 0; i < live.Count; i++)
            {
                MinionIdentity dupe = live[i];
                if (dupe == null) continue;
                WorldContainer world = dupe.GetMyWorld();
                string name = Clean(dupe.GetProperName());
                if (only != null && world != only) continue;
                if (query != null && !Has(name, query)) continue;
                matchedCount++;

                KPrefabID prefab = dupe.GetComponent<KPrefabID>();
                int instanceId = prefab != null ? prefab.InstanceID : 0;

                // Schedule info (read-only).
                string scheduleName = null;
                if (dupe.TryGetComponent(out Schedulable schedulable))
                {
                    Schedule sched = schedulable.GetSchedule();
                    if (sched != null)
                    {
                        scheduleName = sched.name;
                        if (!schedulesUsed.ContainsKey(sched))
                            schedulesUsed[sched] = BuildScheduleJson(sched, db);
                    }
                }

                // Aggregate ReportManager time entries across requested cycles (pure read-only).
                float workS = 0f, walkS = 0f, personalS = 0f, idleS = 0f;
                var workByErrand = new Dictionary<string, float>(StringComparer.Ordinal);
                var walkByErrand = new Dictionary<string, float>(StringComparer.Ordinal);
                float sleepS = 0f, eatS = 0f, toiletS = 0f, breakS = 0f, otherPersonalS = 0f;

                var noteBuf = new List<ReportManager.ReportEntry.Note>(32);
                for (int r = 0; r < reports.Count; r++)
                {
                    ReportManager.DailyReport rep = reports[r];
                    workS += AccumulateDupeReport(rep, ReportManager.ReportType.WorkTime, instanceId, name, noteBuf, workByErrand);
                    walkS += AccumulateDupeReport(rep, ReportManager.ReportType.TravelTime, instanceId, name, noteBuf, walkByErrand);
                    idleS += AccumulateDupeReport(rep, ReportManager.ReportType.IdleTime, instanceId, name, noteBuf, null);

                    // PersonalTime: break down by note into sleep / eat / toilet / break / other.
                    var personalNotes = new Dictionary<string, float>(StringComparer.Ordinal);
                    personalS += AccumulateDupeReport(rep, ReportManager.ReportType.PersonalTime, instanceId, name, noteBuf, personalNotes);
                    foreach (KeyValuePair<string, float> kv in personalNotes)
                    {
                        ClassifyPersonalNote(kv.Key, kv.Value, db, ref sleepS, ref eatS, ref toiletS, ref breakS, ref otherPersonalS);
                    }
                }

                float totalS = workS + walkS + personalS + idleS;
                sumWork += workS;
                sumWalk += walkS;
                sumPersonal += personalS;
                sumIdle += idleS;
                sumTotal += totalS;

                // Current chore & idle diagnosis.
                Chore currentChore = dupe.TryGetComponent(out ChoreDriver driver) ? driver.GetCurrentChore() : null;
                bool idleNow = currentChore != null && currentChore.choreType == db.ChoreTypes.Idle;
                string doingNow = currentChore == null ? null : Clean(GameUtil.GetChoreName(currentChore, null));

                var idleAnalysis = new JObject { ["idle_now"] = idleNow };
                if (totalS > 0f) idleAnalysis["idle_pct"] = Num(idleS / totalS * 100f, 1);

                if (idleNow)
                {
                    DupeSampler.IdleDiagnosis diag = DupeSampler.DiagnoseIdle(dupe);
                    idleAnalysis["reason_now"] = diag.PrimaryReason;
                    var counts = new JObject();
                    if (diag.FailedUnreachable > 0) counts["unreachable"] = diag.FailedUnreachable;
                    if (diag.FailedNotPermitted > 0) counts["not_permitted"] = diag.FailedNotPermitted;
                    if (diag.FailedSchedule > 0) counts["schedule"] = diag.FailedSchedule;
                    if (diag.FailedAlreadyTaken > 0) counts["already_taken"] = diag.FailedAlreadyTaken;
                    if (diag.WorldChoresTotal >= 0) counts["world_errands"] = diag.WorldChoresTotal;
                    if (diag.BlockedGroups.Count > 0) counts["blocked_groups"] = new JArray(diag.BlockedGroups);
                    idleAnalysis["detail"] = counts;
                    idleNowList.Add($"{name}: {diag.PrimaryReason}");
                }

                // Build 240-slot timeline strip for the last 1 cycle (from cycle start, or rolling 240 slots ending now).
                DupeSampler.DupeTimeline tl = DupeSampler.GetTimeline(instanceId);
                string timelineRle = BuildTimelineRle(tl, nowAbsSlot, cycleStartSlot, out int knownSlots);
                if (tl != null && (tl.IdleNoErrands + tl.IdleNotPermitted + tl.IdleUnreachable + tl.IdleSchedule + tl.IdleUnknown) > 0)
                {
                    var recIdle = new JObject();
                    if (tl.IdleNoErrands > 0) recIdle["no_errands"] = tl.IdleNoErrands;
                    if (tl.IdleNotPermitted > 0) recIdle["not_permitted"] = tl.IdleNotPermitted;
                    if (tl.IdleUnreachable > 0) recIdle["unreachable"] = tl.IdleUnreachable;
                    if (tl.IdleSchedule > 0) recIdle["schedule"] = tl.IdleSchedule;
                    if (tl.IdleUnknown > 0) recIdle["unknown"] = tl.IdleUnknown;
                    idleAnalysis["recorded_idle_samples"] = recIdle;
                }

                var dObj = new JObject
                {
                    ["name"] = name,
                    ["world"] = world != null ? WorldName(world) : null,
                    ["schedule"] = scheduleName,
                    ["doing_now"] = doingNow,
                    ["totals"] = new JObject
                    {
                        ["work_s"] = Num(workS, 1),
                        ["walk_s"] = Num(walkS, 1),
                        ["personal_s"] = Num(personalS, 1),
                        ["idle_s"] = Num(idleS, 1),
                        ["work_pct"] = totalS > 0f ? Num(workS / totalS * 100f, 1) : new JValue(0),
                        ["walk_pct"] = totalS > 0f ? Num(walkS / totalS * 100f, 1) : new JValue(0),
                        ["personal_pct"] = totalS > 0f ? Num(personalS / totalS * 100f, 1) : new JValue(0),
                        ["idle_pct"] = totalS > 0f ? Num(idleS / totalS * 100f, 1) : new JValue(0),
                    },
                    ["personal_breakdown_s"] = new JObject
                    {
                        ["sleep"] = Num(sleepS, 1),
                        ["eat"] = Num(eatS, 1),
                        ["toilet"] = Num(toiletS, 1),
                        ["break"] = Num(breakS, 1),
                        ["other"] = Num(otherPersonalS, 1),
                    },
                    ["top_work_errands"] = TopErrands(workByErrand, 6),
                    ["top_walk_errands"] = TopErrands(walkByErrand, 4),
                    ["idle"] = idleAnalysis,
                    ["timeline_rle"] = timelineRle,
                    ["timeline_known_slots"] = knownSlots,
                };
                dupesOut.Add(dObj);
            }

            // One-line result first.
            string scope = only != null ? WorldName(only) : "colony";
            string headline;
            if (matchedCount == 0)
            {
                headline = $"No matching Duplicants on {scope} (cycle {currentCycle}, {Math.Round(cyclePct * 100f)}%).";
            }
            else
            {
                string avgPart = sumTotal > 0f
                    ? $"avg {Math.Round(sumWork / sumTotal * 100f)}% work, {Math.Round(sumWalk / sumTotal * 100f)}% walk, {Math.Round(sumPersonal / sumTotal * 100f)}% personal, {Math.Round(sumIdle / sumTotal * 100f)}% idle"
                    : "no report time recorded yet";
                string idlePart = idleNowList.Count > 0
                    ? $"; {idleNowList.Count} idling now ({string.Join(", ", idleNowList.Take(5))})"
                    : "; none idling now";
                headline = $"{matchedCount} dupes on {scope} (cycle {currentCycle}, {Math.Round(cyclePct * 100f)}%, {reports.Count} cycle(s)): {avgPart}{idlePart}.";
            }

            var unknowns = new JArray();
            if (DupeSampler.StoppedBecause != null) unknowns.Add($"Recording stopped after an error, so newer data is missing: {DupeSampler.StoppedBecause}");
            float recordedCycles = DupeSampler.TimelineSimSeconds / DupeSampler.CycleSeconds;
            if (recordedCycles < 1.0f)
                unknowns.Add($"Timeline strip only covers {Math.Round(recordedCycles, 2)} cycles since sampling started; earlier slots are '.' (unrecorded).");
            if (ReportManager.Instance == null)
                unknowns.Add("ReportManager.Instance was null; daily report totals could not be read.");
            unknowns.Add("Personal sub-categories (sleep/eat/toilet/break) are matched from ReportManager note strings; unmatched personal notes are counted under 'other'.");

            return new JObject
            {
                ["summary"] = headline,
                ["cycle"] = currentCycle,
                ["cycle_percent"] = Num(cyclePct * 100f, 1),
                ["cycle_seconds"] = DupeSampler.CycleSeconds,
                ["cycles_included"] = reports.Count,
                ["timeline_recording"] = new JObject
                {
                    ["interval_s"] = DupeSampler.TimelineIntervalSeconds,
                    ["slots_per_cycle"] = DupeSampler.SlotsPerCycle,
                    ["sim_seconds_recorded"] = Num(DupeSampler.TimelineSimSeconds, 1),
                    ["cycles_recorded"] = Num(recordedCycles, 2),
                    ["legend"] = new JObject
                    {
                        ["W"] = "working",
                        ["T"] = "walking/travel",
                        ["I"] = "idle",
                        ["S"] = "sleeping",
                        ["E"] = "eating",
                        ["P"] = "toilet/hygiene",
                        ["B"] = "break/recreation",
                        ["O"] = "other",
                        ["."] = "unrecorded",
                    },
                },
                ["schedules"] = new JArray(schedulesUsed.Values),
                ["dupes"] = dupesOut,
                ["unknowns"] = unknowns,
            };
        }

        private static JObject BuildScheduleJson(Schedule sched, Db db)
        {
            List<ScheduleBlock> blocks = sched.GetBlocks();
            int start = sched.ProgressTimetableIdx * 24;
            if (blocks == null || start + 24 > blocks.Count) start = 0;
            int count = blocks == null ? 0 : Math.Min(24, blocks.Count - start);
            var blockIds = new JArray();
            var colors = new JObject();
            for (int b = 0; b < count; b++)
            {
                string gid = blocks[start + b].GroupId;
                blockIds.Add(gid);
                if (colors[gid] == null)
                {
                    ScheduleGroup grp = db.ScheduleGroups.TryGet(gid);
                    if (grp != null)
                        colors[gid] = "#" + ColorUtility.ToHtmlStringRGB(grp.uiColor);
                }
            }
            return new JObject
            {
                ["name"] = sched.name,
                ["blocks"] = blockIds,
                ["colors"] = colors,
            };
        }

        private static float AccumulateDupeReport(
            ReportManager.DailyReport report,
            ReportManager.ReportType type,
            int prefabInstanceId,
            string properName,
            List<ReportManager.ReportEntry.Note> noteBuf,
            Dictionary<string, float> byNote)
        {
            if (!TryGetReportEntry(report, type, out ReportManager.ReportEntry top)) return 0f;
            ReportManager.ReportEntry child = FindDupeReportChildReadOnly(top, prefabInstanceId, properName);
            if (child == null) return 0f;

            if (byNote != null)
            {
                noteBuf.Clear();
                child.CollectNotes(noteBuf);
                for (int n = 0; n < noteBuf.Count; n++)
                {
                    ReportManager.ReportEntry.Note note = noteBuf[n];
                    if (note.value <= 0f) continue;
                    string label = CleanNoteLabel(note.note);
                    if (byNote.TryGetValue(label, out float prev)) byNote[label] = prev + note.value;
                    else byNote[label] = note.value;
                }
            }
            return child.accumulate;
        }

        /// <summary>Read-only lookup of a Duplicant's child ReportEntry without mutating contextId.</summary>
        private static ReportManager.ReportEntry FindDupeReportChildReadOnly(ReportManager.ReportEntry entry, int prefabInstanceId, string properName)
        {
            if (entry == null) return null;
            int count = entry.contextEntries.Count;
            for (int i = 0; i < count; i++)
            {
                ReportManager.ReportEntry c = entry.contextEntries[i];
                if (prefabInstanceId != 0 && c.contextId == prefabInstanceId) return c;
            }
            for (int i = 0; i < count; i++)
            {
                ReportManager.ReportEntry c = entry.contextEntries[i];
                if (c.contextId == 0 && string.Equals(Clean(c.context), properName, StringComparison.Ordinal)) return c;
            }
            return null;
        }

        private static string CleanNoteLabel(string raw)
        {
            string s = CollapseSpace(raw);
            if (string.IsNullOrEmpty(s)) return "Unknown";
            // ReportManager formats work notes as "<ChoreName> (Work)" or similar via UI.ENDOFDAYREPORT.NOTES.WORK_TIME.
            const string workSuffix = " (Work)";
            if (s.EndsWith(workSuffix, StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - workSuffix.Length).Trim();
            return s.Length == 0 ? "Unknown" : s;
        }

        private static void ClassifyPersonalNote(string label, float seconds, Db db,
            ref float sleepS, ref float eatS, ref float toiletS, ref float breakS, ref float otherS)
        {
            string sleepName = Clean(db.ChoreTypes.Sleep.Name);
            string eatName = Clean(db.ChoreTypes.Eat.Name);
            string peeName = Clean(db.ChoreTypes.Pee.Name);
            string showerName = Clean(db.ChoreTypes.Shower.Name);
            string washName = Clean(db.ChoreTypes.WashHands.Name);
            string gunkName = Clean(db.ChoreTypes.ExpellGunk.Name);
            string relaxName = Clean(db.ChoreTypes.Relax.Name);
            string partyName = Clean(db.ChoreTypes.Party.Name);
            string bionicSleep = Clean(db.ChoreTypes.BionicBedtimeMode.Name);

            if (Has(label, sleepName) || Has(label, bionicSleep) || Has(label, "Sleep") || Has(label, "Defragment"))
                sleepS += seconds;
            else if (Has(label, eatName) || Has(label, "Eat") || Has(label, "Mess"))
                eatS += seconds;
            else if (Has(label, peeName) || Has(label, showerName) || Has(label, washName) || Has(label, gunkName)
                || Has(label, "Toilet") || Has(label, "Lavatory") || Has(label, "Outhouse") || Has(label, "Sink") || Has(label, "Gunk"))
                toiletS += seconds;
            else if (Has(label, relaxName) || Has(label, partyName) || Has(label, "Relax") || Has(label, "Break") || Has(label, "Mingle")
                || Has(label, "Recreation") || Has(label, "Arcade") || Has(label, "Jukebot") || Has(label, "Water Cooler")
                || Has(label, "Beach Chair") || Has(label, "Sauna") || Has(label, "Soda") || Has(label, "Espresso"))
                breakS += seconds;
            else
                otherS += seconds;
        }

        private static JArray TopErrands(Dictionary<string, float> map, int limit)
        {
            var arr = new JArray();
            if (map == null || map.Count == 0) return arr;
            var ordered = map.OrderByDescending(kv => kv.Value).Take(limit);
            foreach (KeyValuePair<string, float> kv in ordered)
                arr.Add(new JObject { ["errand"] = kv.Key, ["s"] = Num(kv.Value, 1) });
            return arr;
        }

        /// <summary>
        /// Emits a 240-slot run-length encoded strip aligned to the 24 schedule blocks of a cycle (slot 0..239).
        /// Slots from the current cycle up to now come from the current cycle; slots after now come from the
        /// previous cycle if recorded, otherwise '.'.
        /// </summary>
        private static string BuildTimelineRle(DupeSampler.DupeTimeline tl, int nowAbsSlot, int cycleStartSlot, out int knownSlots)
        {
            knownSlots = 0;
            int nowInCycle = Math.Max(0, Math.Min(DupeSampler.SlotsPerCycle - 1, nowAbsSlot - cycleStartSlot));
            int earliestValid = tl == null ? int.MaxValue : Math.Max(0, tl.LastSlotIndex - DupeSampler.RingSlots + 1);
            int latestValid = tl == null ? -1 : tl.LastSlotIndex;

            var sb = new StringBuilder(64);
            char runCh = '\0';
            int runCount = 0;

            for (int s = 0; s < DupeSampler.SlotsPerCycle; s++)
            {
                int targetAbs = s <= nowInCycle ? (cycleStartSlot + s) : (cycleStartSlot - DupeSampler.SlotsPerCycle + s);
                char ch = '.';
                if (tl != null && targetAbs >= earliestValid && targetAbs <= latestValid && targetAbs >= 0)
                {
                    int ringIdx = ((targetAbs % DupeSampler.RingSlots) + DupeSampler.RingSlots) % DupeSampler.RingSlots;
                    byte code = tl.Ring[ringIdx];
                    ch = DupeSampler.CodeToChar(code);
                    if (ch != '.') knownSlots++;
                }

                if (ch == runCh) runCount++;
                else
                {
                    if (runCount > 0) AppendRunChar(sb, runCh, runCount);
                    runCh = ch;
                    runCount = 1;
                }
            }
            if (runCount > 0) AppendRunChar(sb, runCh, runCount);
            return sb.ToString();
        }

        // ====================================================================
        // Task 2: dupe_walking — planetoid walking heat map & busiest stretches
        // ====================================================================

        private static JToken DupeWalking(JObject args)
        {
            DupeSampler.ResetIfColonyChanged();
            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            int topN = Int(args, "top", 10, 1, 30);
            int maxCells = Int(args, "max_cells", 4000, 100, 8192);

            string worldName = WorldName(world);
            int visibleHeight = world.Height - world.HiddenYOffset;
            DupeSampler.WorldWalkData data = DupeSampler.GetWalkData(world.id);

            var visibleCells = new List<(int cell, int rx, int ry, int count)>();
            int visibleTotal = 0;
            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;

            if (data != null)
            {
                foreach (KeyValuePair<int, int> kv in data.CellCounts)
                {
                    int cell = kv.Key;
                    if (!Grid.IsValidCell(cell) || !Grid.IsVisible(cell)) continue;
                    Grid.CellToXY(cell, out int gx, out int gy);
                    int rx = gx - world.WorldOffset.x;
                    int ry = gy - world.WorldOffset.y;
                    if (rx < 0 || rx >= world.Width || ry < 0 || ry >= visibleHeight) continue;
                    visibleCells.Add((cell, rx, ry, kv.Value));
                    visibleTotal += kv.Value;
                    if (rx < minX) minX = rx;
                    if (rx > maxX) maxX = rx;
                    if (ry < minY) minY = ry;
                    if (ry > maxY) maxY = ry;
                }
            }

            visibleCells.Sort((a, b) => b.count.CompareTo(a.count));

            // Identify busiest contiguous stretches (vertical shafts & horizontal corridors) and name by place.
            JArray stretches = FindBusyStretches(world, visibleCells, visibleTotal, topN);

            int emitCount = Math.Min(maxCells, visibleCells.Count);
            var cellRows = new JArray();
            for (int i = 0; i < emitCount; i++)
            {
                var c = visibleCells[i];
                cellRows.Add(new JArray { c.rx, c.ry, c.count });
            }

            float recordedCycles = DupeSampler.WalkSimSeconds / DupeSampler.CycleSeconds;
            int memBytesEst = data == null ? 0 : data.CellCounts.Count * 24 + 64;

            string headline;
            if (visibleTotal == 0)
            {
                headline = $"{worldName} walking heat map: no moving Duplicant samples recorded yet ({Math.Round(DupeSampler.WalkSimSeconds, 1)}s elapsed).";
            }
            else if (stretches.Count > 0)
            {
                var top = (JObject)stretches[0];
                headline = $"{worldName} walking heat map ({Math.Round(recordedCycles, 2)} cycles, {visibleTotal} samples across {visibleCells.Count} tiles): busiest {top["orientation"]} {top["place"]} {top["span"]} ({top["pct_of_walking"]}% of walking; {top["suggestion"]}).";
            }
            else
            {
                headline = $"{worldName} walking heat map ({Math.Round(recordedCycles, 2)} cycles, {visibleTotal} samples across {visibleCells.Count} tiles).";
            }

            var unknowns = new JArray();
            if (DupeSampler.StoppedBecause != null) unknowns.Add($"Recording stopped after an error, so newer data is missing: {DupeSampler.StoppedBecause}");
            if (recordedCycles < 1.0f)
                unknowns.Add($"Only {Math.Round(recordedCycles, 2)} cycles of walking recorded since colony load; longer runs give steadier hotspots.");
            unknowns.Add("Unexplored fog-of-war tiles are omitted.");
            if (visibleCells.Count > emitCount)
                unknowns.Add($"Cell list truncated to top {emitCount} of {visibleCells.Count} tiles (pass max_cells up to 8192 for more).");

            var result = new JObject
            {
                ["summary"] = headline,
                ["world"] = worldName,
                ["world_id"] = world.id,
                ["width"] = world.Width,
                ["height"] = visibleHeight,
                ["recording"] = new JObject
                {
                    ["interval_s"] = DupeSampler.WalkIntervalSeconds,
                    ["sim_seconds_recorded"] = Num(DupeSampler.WalkSimSeconds, 1),
                    ["cycles_recorded"] = Num(recordedCycles, 2),
                    ["total_walking_samples"] = visibleTotal,
                    ["unique_tiles"] = visibleCells.Count,
                    ["memory_bytes_est"] = memBytesEst,
                },
                ["stretches"] = stretches,
                ["cells_cols"] = new JArray { "x", "y", "count" },
                ["cells"] = cellRows,
                ["unknowns"] = unknowns,
            };
            if (visibleCells.Count > 0)
            {
                result["bounds"] = new JObject
                {
                    ["min_x"] = minX,
                    ["max_x"] = maxX,
                    ["min_y"] = minY,
                    ["max_y"] = maxY,
                };
            }
            return result;
        }

        private static JArray FindBusyStretches(
            WorldContainer world,
            List<(int cell, int rx, int ry, int count)> visibleCells,
            int totalSamples,
            int topN)
        {
            var result = new JArray();
            if (visibleCells.Count == 0 || totalSamples <= 0) return result;

            // Index walked cells by (rx, ry) for fast neighbor traversal.
            var byPos = new Dictionary<(int x, int y), (int cell, int count)>(visibleCells.Count);
            for (int i = 0; i < visibleCells.Count; i++)
            {
                var c = visibleCells[i];
                byPos[(c.rx, c.ry)] = (c.cell, c.count);
            }

            // Greedily extract maximal straight vertical or horizontal stretches starting from the hottest unused cell.
            var used = new HashSet<(int x, int y)>();
            var candidates = new List<(string orientation, List<(int cell, int x, int y, int count)> pts, int sum)>();

            for (int i = 0; i < visibleCells.Count && candidates.Count < topN * 3; i++)
            {
                var seed = visibleCells[i];
                var key = (seed.rx, seed.ry);
                if (used.Contains(key)) continue;

                // Try vertical stretch along x = seed.rx (allow 1-tile gap so landings don't break a shaft).
                var vert = CollectLine(byPos, used, seed.rx, seed.ry, dx: 0, dy: 1, out int vertSum);
                // Try horizontal stretch along y = seed.ry.
                var horiz = CollectLine(byPos, used, seed.rx, seed.ry, dx: 1, dy: 0, out int horizSum);

                bool pickVert = vertSum >= horizSum && vert.Count >= 2;
                bool pickHoriz = !pickVert && horiz.Count >= 2;

                List<(int cell, int x, int y, int count)> chosen;
                int chosenSum;
                string orient;
                if (pickVert) { chosen = vert; chosenSum = vertSum; orient = "vertical"; }
                else if (pickHoriz) { chosen = horiz; chosenSum = horizSum; orient = "horizontal"; }
                else { chosen = new List<(int, int, int, int)> { (seed.cell, seed.rx, seed.ry, seed.count) }; chosenSum = seed.count; orient = "spot"; }

                for (int p = 0; p < chosen.Count; p++) used.Add((chosen[p].x, chosen[p].y));
                candidates.Add((orient, chosen, chosenSum));
            }

            candidates.Sort((a, b) => b.sum.CompareTo(a.sum));
            int emit = Math.Min(topN, candidates.Count);

            for (int i = 0; i < emit; i++)
            {
                var cand = candidates[i];
                var pts = cand.pts;
                pts.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
                var first = pts[0];
                var last = pts[pts.Count - 1];

                int ladderTiles = 0, poleTiles = 0, tubeTiles = 0, fastFloorTiles = 0;
                var placeCounts = new Dictionary<string, int>(StringComparer.Ordinal);

                for (int p = 0; p < pts.Count; p++)
                {
                    int cell = pts[p].cell;
                    if (Grid.HasLadder[cell]) ladderTiles++;
                    if (Grid.HasPole[cell]) poleTiles++;
                    if (Grid.HasTube[cell]) tubeTiles++;

                    int below = Grid.CellBelow(cell);
                    if (Grid.IsValidCell(below))
                    {
                        GameObject floorObj = Grid.Objects[below, (int)ObjectLayer.FoundationTile];
                        if (floorObj != null && floorObj.TryGetComponent(out KPrefabID fp))
                        {
                            string pid = fp.PrefabTag.Name;
                            if (pid == "MetalTile" || pid == "PlasticTile") fastFloorTiles++;
                        }
                    }

                    string place = DescribePlace(cell);
                    if (placeCounts.TryGetValue(place, out int pc)) placeCounts[place] = pc + pts[p].count;
                    else placeCounts[place] = pts[p].count;
                }

                string placeName = placeCounts.OrderByDescending(kv => kv.Value).First().Key;
                bool hasLadder = ladderTiles * 2 >= pts.Count;
                bool hasPole = poleTiles * 2 >= pts.Count;
                bool hasTube = tubeTiles * 2 >= pts.Count;
                bool hasFastFloor = fastFloorTiles * 2 >= pts.Count;
                float pct = (float)cand.sum / totalSamples * 100f;

                string suggestion = SuggestTransit(cand.orientation, pts.Count, pct, hasLadder, hasPole, hasTube, hasFastFloor);
                string span = first.x == last.x && first.y == last.y
                    ? $"{first.x},{first.y}"
                    : $"{first.x},{first.y}..{last.x},{last.y}";

                result.Add(new JObject
                {
                    ["place"] = placeName,
                    ["orientation"] = cand.orientation,
                    ["span"] = span,
                    ["from"] = new JArray { first.x, first.y },
                    ["to"] = new JArray { last.x, last.y },
                    ["tiles"] = pts.Count,
                    ["samples"] = cand.sum,
                    ["pct_of_walking"] = Num(pct, 1),
                    ["has_ladder"] = hasLadder,
                    ["has_pole"] = hasPole,
                    ["has_tube"] = hasTube,
                    ["suggestion"] = suggestion,
                });
            }

            return result;
        }

        private static List<(int cell, int x, int y, int count)> CollectLine(
            Dictionary<(int x, int y), (int cell, int count)> byPos,
            HashSet<(int x, int y)> used,
            int sx, int sy, int dx, int dy,
            out int sum)
        {
            var pts = new List<(int cell, int x, int y, int count)>();
            var seed = byPos[(sx, sy)];
            pts.Add((seed.cell, sx, sy, seed.count));
            sum = seed.count;

            for (int dir = -1; dir <= 1; dir += 2)
            {
                int x = sx, y = sy;
                int gap = 0;
                while (true)
                {
                    x += dx * dir;
                    y += dy * dir;
                    var k = (x, y);
                    if (!used.Contains(k) && byPos.TryGetValue(k, out var hit))
                    {
                        pts.Add((hit.cell, x, y, hit.count));
                        sum += hit.count;
                        gap = 0;
                    }
                    else
                    {
                        gap++;
                        if (gap > 1) break;
                    }
                }
            }
            return pts;
        }

        private static string SuggestTransit(string orientation, int tiles, float pct, bool hasLadder, bool hasPole, bool hasTube, bool hasFastFloor)
        {
            if (hasTube) return "already has transit tube";
            if (orientation == "vertical")
            {
                if (!hasLadder) return "add ladder (and fire pole)";
                if (!hasPole && tiles >= 4) return "add fire pole alongside ladder";
                if (tiles >= 18 && pct >= 5f) return "consider transit tube for long vertical shaft";
                return "ladder + fire pole present";
            }
            if (orientation == "horizontal")
            {
                if (tiles >= 20 && pct >= 5f) return "consider transit tube or plastic/metal tile runway";
                if (!hasFastFloor && tiles >= 5) return "upgrade floor to metal or plastic tiles";
                return "fast floor already in place";
            }
            return "busy junction";
        }

        /// <summary>Human-readable place name for a cell: Room name if inside a named Room, otherwise biome name.</summary>
        private static string DescribePlace(int cell)
        {
            if (!Grid.IsValidCell(cell)) return "Unknown";
            if (Game.Instance != null && Game.Instance.roomProber != null)
            {
                CavityInfo cavity = Game.Instance.roomProber.GetCavityForCell(cell);
                if (cavity != null && cavity.room != null && cavity.room.roomType != null)
                {
                    string roomName = Clean(cavity.room.GetProperName());
                    if (!string.IsNullOrEmpty(roomName) && !string.Equals(roomName, "Miscellaneous Room", StringComparison.OrdinalIgnoreCase))
                        return roomName;
                }
            }
            if (World.Instance != null && World.Instance.zoneRenderData != null)
            {
                ProcGen.SubWorld.ZoneType zone = World.Instance.zoneRenderData.GetSubWorldZoneType(cell);
                return zone.ToString() + " biome";
            }
            return "Open area";
        }

        // ====================================================================
        // Task 3: dupe_reach — reachable tiles & vital-needs safety check
        // ====================================================================

        private static readonly AccessTools.FieldRef<Components.CmpsByWorld<Sleepable>, Dictionary<int, Components.Cmps<Sleepable>>> BedsByWorldMap =
            AccessTools.FieldRefAccess<Components.CmpsByWorld<Sleepable>, Dictionary<int, Components.Cmps<Sleepable>>>("m_CmpsByWorld");

        private static List<Sleepable> GetWorldBedsReadOnly(int worldId)
        {
            Dictionary<int, Components.Cmps<Sleepable>> map = BedsByWorldMap(Components.NormalBeds);
            if (map != null && map.TryGetValue(worldId, out Components.Cmps<Sleepable> cmps) && cmps != null)
                return cmps.Items;
            return null;
        }

        private static JToken DupeReach(JObject args)
        {
            string query = Text(args, "query");
            bool includeMap = args["include_map"] == null || args["include_map"].Type == JTokenType.Null
                ? true
                : Flag(args, "include_map");

            WorldContainer world = FindWorld(args);
            var live = Components.LiveMinionIdentities.Items;

            // If a specific Duplicant is queried without specifying world, pick their world.
            if (world == null && query != null)
            {
                for (int i = 0; i < live.Count; i++)
                {
                    MinionIdentity d = live[i];
                    if (d != null && Has(Clean(d.GetProperName()), query) && d.GetMyWorld() != null)
                    {
                        world = d.GetMyWorld();
                        break;
                    }
                }
            }
            if (world == null) world = ClusterManager.Instance.activeWorld;

            string worldName = WorldName(world);
            int visibleHeight = world.Height - world.HiddenYOffset;

            var matchedDupes = new List<MinionIdentity>();
            for (int i = 0; i < live.Count; i++)
            {
                MinionIdentity d = live[i];
                if (d == null) continue;
                if (d.GetMyWorld() != world) continue;
                if (query != null && !Has(Clean(d.GetProperName()), query)) continue;
                matchedDupes.Add(d);
            }

            // Pre-collect world facilities once (pure read-only).
            List<Sleepable> worldBeds = GetWorldBedsReadOnly(world.id);
            var worldToilets = new List<IUsable>();
            for (int t = 0; t < Components.Toilets.Count; t++)
            {
                IUsable toilet = Components.Toilets[t];
                if (toilet == null || toilet.transform == null) continue;
                int tc = Grid.PosToCell(toilet.transform.GetPosition());
                if (Grid.IsValidCell(tc) && Grid.WorldIdx[tc] == world.id) worldToilets.Add(toilet);
            }
            var worldGunkExtractors = new List<GunkEmptierWorkable>();
            for (int g = 0; g < Components.GunkExtractors.Count; g++)
            {
                GunkEmptierWorkable ge = Components.GunkExtractors[g];
                if (ge == null) continue;
                int gc = Grid.PosToCell(ge);
                if (Grid.IsValidCell(gc) && Grid.WorldIdx[gc] == world.id) worldGunkExtractors.Add(ge);
            }
            var worldEdibles = new List<Edible>();
            for (int e = 0; e < Components.Edibles.Count; e++)
            {
                Edible ed = Components.Edibles[e];
                if (ed == null || ed.Calories <= 0f) continue;
                int ec = Grid.PosToCell(ed);
                if (Grid.IsValidCell(ec) && Grid.WorldIdx[ec] == world.id) worldEdibles.Add(ed);
            }
            var worldRehydrators = new List<GameObject>();
            for (int r = 0; r < Components.FoodRehydrators.Count; r++)
            {
                GameObject fh = Components.FoodRehydrators[r];
                if (fh == null) continue;
                int fc = Grid.PosToCell(fh);
                if (Grid.IsValidCell(fc) && Grid.WorldIdx[fc] == world.id) worldRehydrators.Add(fh);
            }

            var dupesOut = new JArray();
            var atRisk = new JArray();
            var unknowns = new JArray();
            var readyNavs = new List<Navigator>();
            int unknownDupes = 0;

            for (int i = 0; i < matchedDupes.Count; i++)
            {
                MinionIdentity dupe = matchedDupes[i];
                string name = Clean(dupe.GetProperName());
                bool isBionic = dupe.model == GameTags.Minions.Models.Bionic;
                int cell = Grid.PosToCell(dupe);
                Navigator nav = dupe.GetComponent<Navigator>();
                bool navReady = nav != null && nav.PathGrid != null && nav.PathGrid.SerialNo != 0;
                bool probeBounded = navReady && nav.PathGrid.applyOffset;

                var dObj = new JObject { ["name"] = name };
                if (isBionic) dObj["model"] = "Bionic";
                if (Grid.IsValidCell(cell))
                {
                    PutPosition(dObj, world, cell);
                    dObj["place"] = DescribePlace(cell);
                }
                dObj["nav_ready"] = navReady;
                if (probeBounded)
                {
                    dObj["probe_bounded"] = true;
                    unknowns.Add($"{name} has a bounded PathGrid probe radius ({nav.maxProbeRadiusX}x{nav.maxProbeRadiusY}); distant tiles may appear unreachable.");
                }

                string suit = DescribeSuitFlags(nav != null ? nav.flags : PathFinder.PotentialPath.Flags.None);
                if (suit != null) dObj["wearing_suit"] = suit;

                if (!navReady)
                {
                    unknownDupes++;
                    dObj["reachable_tiles"] = JValue.CreateNull();
                    dObj["bed"] = "unknown";
                    dObj["toilet"] = "unknown";
                    dObj["food"] = "unknown";
                    dObj["breathable_air"] = "unknown";
                    dupesOut.Add(dObj);
                    atRisk.Add(new JObject { ["name"] = name, ["issues"] = new JArray { "navigation data not ready (unknown)" } });
                    unknowns.Add($"{name}: Navigator.PathGrid has SerialNo == 0 (not yet probed); reachability cannot be confirmed.");
                    continue;
                }

                readyNavs.Add(nav);

                // Count reachable visible tiles and breathable reachable tiles in one world pass.
                OxygenBreather breather = dupe.GetComponent<OxygenBreather>();
                int reachableCount = 0;
                int breathableCount = 0;
                bool airChecked = breather != null;

                for (int ry = 0; ry < visibleHeight; ry++)
                {
                    int gy = world.WorldOffset.y + ry;
                    int rowBase = gy * Grid.WidthInCells + world.WorldOffset.x;
                    for (int rx = 0; rx < world.Width; rx++)
                    {
                        int c = rowBase + rx;
                        if (!Grid.IsVisible(c)) continue;
                        if (nav.PathGrid.GetCost(c) == -1) continue;
                        reachableCount++;
                        if (airChecked)
                        {
                            var bData = GasBreatherFromWorldProvider.GetBestBreathableCellAroundSpecificCell(
                                c, GasBreatherFromWorldProvider.DEFAULT_BREATHABLE_OFFSETS, breather);
                            if (bData.IsBreathable) breathableCount++;
                        }
                    }
                }

                string airStatus;
                if (!airChecked)
                {
                    airStatus = "unknown";
                    unknowns.Add($"{name}: no OxygenBreather component; breathable air check is unknown.");
                }
                else
                {
                    bool hasAirNow = Grid.IsValidCell(cell) && breather.HasOxygen;
                    airStatus = (breathableCount > 0 || hasAirNow) ? "ok" : "unreachable";
                }

                string bedStatus = CheckBedReach(dupe, nav, worldBeds, isBionic);
                string toiletStatus = CheckToiletReach(dupe, nav, worldToilets, worldGunkExtractors, isBionic);
                string foodStatus = CheckFoodReach(dupe, nav, world, worldEdibles, worldRehydrators, isBionic);

                dObj["reachable_tiles"] = reachableCount;
                dObj["bed"] = bedStatus;
                dObj["toilet"] = toiletStatus;
                dObj["food"] = foodStatus;
                dObj["breathable_air"] = airStatus;
                if (airChecked) dObj["breathable_tiles"] = breathableCount;
                dupesOut.Add(dObj);

                var issues = new JArray();
                if (bedStatus != "ok" && bedStatus != "optional_bionic") issues.Add($"bed: {bedStatus}");
                if (toiletStatus != "ok") issues.Add($"toilet: {toiletStatus}");
                if (foodStatus != "ok") issues.Add($"food: {foodStatus}");
                if (airStatus != "ok") issues.Add($"breathable_air: {airStatus}");
                if (issues.Count > 0)
                    atRisk.Add(new JObject { ["name"] = name, ["reachable_tiles"] = reachableCount, ["issues"] = issues });
            }

            // Safety verdict: NEVER call an unknown safe!
            bool safe = matchedDupes.Count > 0 && atRisk.Count == 0 && unknownDupes == 0;
            string headline;
            if (matchedDupes.Count == 0)
            {
                headline = $"No matching Duplicants on {worldName}; reachability not checked.";
            }
            else if (unknownDupes > 0)
            {
                headline = $"UNKNOWN: Navigation data not ready for {unknownDupes}/{matchedDupes.Count} dupes on {worldName} ({atRisk.Count} flagged); cannot confirm safe.";
            }
            else if (atRisk.Count > 0)
            {
                var names = atRisk.Take(4).Select(x => $"{x["name"]} ({string.Join(", ", ((JArray)x["issues"]).Select(s => s.ToString()))})");
                headline = $"ALERT: {atRisk.Count}/{matchedDupes.Count} dupes on {worldName} cannot reach vital needs — {string.Join("; ", names)}.";
            }
            else
            {
                headline = $"OK: All {matchedDupes.Count} dupes on {worldName} can reach bed, toilet, food, and breathable air.";
            }

            var result = new JObject
            {
                ["summary"] = headline,
                ["safe"] = safe,
                ["world"] = worldName,
                ["world_id"] = world.id,
                ["width"] = world.Width,
                ["height"] = visibleHeight,
                ["checked_dupes"] = matchedDupes.Count,
                ["at_risk"] = atRisk,
                ["dupes"] = dupesOut,
            };

            if (includeMap && readyNavs.Count > 0)
                result["map"] = BuildReachMap(world, visibleHeight, readyNavs, matchedDupes, worldBeds, worldToilets, worldEdibles);

            if (unknowns.Count > 0)
                result["unknowns"] = unknowns;

            return result;
        }

        private static string DescribeSuitFlags(PathFinder.PotentialPath.Flags flags)
        {
            if ((flags & PathFinder.PotentialPath.Flags.HasAtmoSuit) != 0) return "AtmoSuit";
            if ((flags & PathFinder.PotentialPath.Flags.HasJetPack) != 0) return "JetSuit";
            if ((flags & PathFinder.PotentialPath.Flags.HasLeadSuit) != 0) return "LeadSuit";
            if ((flags & PathFinder.PotentialPath.Flags.HasOxygenMask) != 0) return "OxygenMask";
            return null;
        }

        private static string CheckBedReach(MinionIdentity dupe, Navigator nav, List<Sleepable> worldBeds, bool isBionic)
        {
            MinionAssignablesProxy proxy = dupe.assignableProxy != null ? dupe.assignableProxy.Get() : null;
            IAssignableIdentity identity = proxy != null ? (IAssignableIdentity)proxy : dupe;

            // Check if dupe has an assigned bed first.
            if (proxy != null)
            {
                Ownables ownables = proxy.GetComponent<Ownables>();
                if (ownables != null)
                {
                    AssignableSlotInstance slot = ownables.GetSlot(Db.Get().AssignableSlots.Bed);
                    if (slot != null && slot.IsAssigned() && slot.assignable != null)
                    {
                        bool opOk = !slot.assignable.TryGetComponent(out Operational op) || op.IsOperational;
                        bool reach = slot.assignable.GetNavigationCost(nav) != -1;
                        return (opOk && reach) ? "ok" : "assigned_unreachable";
                    }
                }
            }

            if (worldBeds == null || worldBeds.Count == 0)
                return isBionic ? "optional_bionic" : "none_on_world";

            bool anyCandidate = false;
            for (int i = 0; i < worldBeds.Count; i++)
            {
                Sleepable bed = worldBeds[i];
                if (bed == null || !bed.isNormalBed) continue;
                if (bed.TryGetComponent(out Operational op) && !op.IsOperational) continue;
                if (bed.assignable != null && bed.assignable.IsAssigned() && !bed.assignable.IsAssignedTo(identity)) continue;
                anyCandidate = true;
                if (nav.CanReach(bed)) return "ok";
            }
            if (!anyCandidate) return isBionic ? "optional_bionic" : "none_on_world";
            return isBionic ? "optional_bionic" : "unreachable";
        }

        private static string CheckToiletReach(
            MinionIdentity dupe,
            Navigator nav,
            List<IUsable> worldToilets,
            List<GunkEmptierWorkable> worldGunkExtractors,
            bool isBionic)
        {
            MinionAssignablesProxy proxy = dupe.assignableProxy != null ? dupe.assignableProxy.Get() : null;
            IAssignableIdentity identity = proxy != null ? (IAssignableIdentity)proxy : dupe;

            if (isBionic)
            {
                bool anyUsable = false;
                for (int i = 0; i < worldGunkExtractors.Count; i++)
                {
                    GunkEmptierWorkable ge = worldGunkExtractors[i];
                    if (ge == null) continue;
                    if (ge.TryGetComponent(out Operational op) && !op.IsOperational) continue;
                    anyUsable = true;
                    if (nav.CanReach(ge)) return "ok";
                }
                // Bionics can also fall back to regular toilets if no gunk extractor is present.
                for (int i = 0; i < worldToilets.Count; i++)
                {
                    IUsable t = worldToilets[i];
                    if (t == null || !t.IsUsable()) continue;
                    if (t is Component comp && comp.TryGetComponent(out Assignable asgn) && asgn.IsAssigned() && !asgn.IsAssignedTo(identity)) continue;
                    anyUsable = true;
                    if (CanReachUsable(nav, t)) return "ok";
                }
                return anyUsable ? "unreachable" : "none_usable_on_world";
            }

            bool anyToilet = false;
            for (int i = 0; i < worldToilets.Count; i++)
            {
                IUsable t = worldToilets[i];
                if (t == null || !t.IsUsable()) continue;
                if (t is Component comp && comp.TryGetComponent(out Assignable asgn) && asgn.IsAssigned() && !asgn.IsAssignedTo(identity)) continue;
                anyToilet = true;
                if (CanReachUsable(nav, t)) return "ok";
            }
            return anyToilet ? "unreachable" : "none_usable_on_world";
        }

        private static bool CanReachUsable(Navigator nav, IUsable usable)
        {
            if (usable is Component comp)
            {
                if (comp.TryGetComponent(out Workable w)) return nav.CanReach(w);
                if (comp.TryGetComponent(out IApproachable app)) return nav.CanReach(app);
            }
            int cell = Grid.PosToCell(usable.transform.GetPosition());
            return nav.CanReach(cell);
        }

        private static string CheckFoodReach(
            MinionIdentity dupe,
            Navigator nav,
            WorldContainer world,
            List<Edible> worldEdibles,
            List<GameObject> worldRehydrators,
            bool isBionic)
        {
            if (isBionic)
            {
                // Bionic Duplicants consume charged compatible Electrobanks instead of calories.
                ICollection<Pickupable> batteries = world.worldInventory != null
                    ? world.worldInventory.GetPickupables(GameTags.ChargedPortableBattery)
                    : null;
                if (batteries == null || batteries.Count == 0) return "none_on_world";
                bool anyCompatible = false;
                foreach (Pickupable p in batteries)
                {
                    if (p == null || p.KPrefabID == null) continue;
                    if (GameTags.BionicIncompatibleBatteries.Contains(p.KPrefabID.PrefabTag)) continue;
                    if (p.storage != null && !p.storage.allowItemRemoval && p.storage.gameObject != dupe.gameObject) continue;
                    anyCompatible = true;
                    if (nav.CanReach(p)) return "ok";
                }
                return anyCompatible ? "unreachable" : "none_on_world";
            }

            ConsumableConsumer consumer = dupe.GetComponent<ConsumableConsumer>();
            bool anyFood = false;
            bool anyReachableForbidden = false;

            for (int i = 0; i < worldEdibles.Count; i++)
            {
                Edible ed = worldEdibles[i];
                if (ed == null || ed.Calories <= 0f) continue;
                if (!ed.TryGetComponent(out Pickupable p)) continue;
                if (p.storage != null && !p.storage.allowItemRemoval && p.storage.gameObject != dupe.gameObject) continue;
                anyFood = true;
                if (!nav.CanReach(p)) continue;

                bool permitted = consumer == null || consumer.IsPermitted(ed.FoodID);
                if (permitted) return "ok";
                anyReachableForbidden = true;
            }

            // Also check Food Rehydrators (matching FetchManager.FindEdibleFetchTarget).
            for (int r = 0; r < worldRehydrators.Count; r++)
            {
                GameObject fh = worldRehydrators[r];
                if (fh == null) continue;
                int cell = Grid.PosToCell(fh);
                if (!nav.CanReach(cell)) continue;
                FoodRehydrator.AccessabilityManager access = fh.GetComponent<FoodRehydrator.AccessabilityManager>();
                if (access == null || !access.CanAccess(dupe.gameObject)) continue;
                if (!fh.TryGetComponent(out Storage storage) || storage.items == null) continue;
                foreach (GameObject package in storage.items)
                {
                    Storage inside = package != null ? package.GetComponent<Storage>() : null;
                    if (inside == null || inside.IsEmpty() || inside.items[0] == null) continue;
                    if (!inside.items[0].TryGetComponent(out Edible meal) || !meal.TryGetComponent(out Pickupable portion)) continue;
                    anyFood = true;
                    if (portion.UnreservedFetchAmount <= 0f) continue;
                    if (consumer == null || consumer.IsPermitted(meal.FoodID)) return "ok";
                    anyReachableForbidden = true;
                }
            }

            if (anyReachableForbidden) return "forbidden";
            return anyFood ? "unreachable" : "none_on_world";
        }

        private static JObject BuildReachMap(
            WorldContainer world,
            int visibleHeight,
            List<Navigator> readyNavs,
            List<MinionIdentity> dupes,
            List<Sleepable> worldBeds,
            List<IUsable> worldToilets,
            List<Edible> worldEdibles)
        {
            bool singleMode = readyNavs.Count == 1;

            // Find tight bounding box of explored tiles so the map is compact and readable.
            int minX = world.Width, maxX = -1, minY = visibleHeight, maxY = -1;
            for (int ry = 0; ry < visibleHeight; ry++)
            {
                int gy = world.WorldOffset.y + ry;
                int rowBase = gy * Grid.WidthInCells + world.WorldOffset.x;
                for (int rx = 0; rx < world.Width; rx++)
                {
                    if (!Grid.IsVisible(rowBase + rx)) continue;
                    if (rx < minX) minX = rx;
                    if (rx > maxX) maxX = rx;
                    if (ry < minY) minY = ry;
                    if (ry > maxY) maxY = ry;
                }
            }
            if (maxX < minX || maxY < minY)
            {
                minX = 0; maxX = 0; minY = 0; maxY = 0;
            }

            var rows = new JArray();
            var markers = new JArray();
            var rowSb = new StringBuilder((maxX - minX + 1) * 2);
            int navCount = readyNavs.Count;

            for (int ry = maxY; ry >= minY; ry--)
            {
                rowSb.Clear();
                char runCh = '\0';
                int runCount = 0;
                int gy = world.WorldOffset.y + ry;
                int rowBase = gy * Grid.WidthInCells + world.WorldOffset.x;

                for (int rx = minX; rx <= maxX; rx++)
                {
                    int c = rowBase + rx;
                    char ch;
                    if (!Grid.IsVisible(c))
                    {
                        ch = '?';
                    }
                    else if (Grid.Solid[c])
                    {
                        ch = 'S';
                    }
                    else
                    {
                        int hits = 0;
                        for (int n = 0; n < navCount; n++)
                        {
                            if (readyNavs[n].PathGrid.GetCost(c) != -1) hits++;
                        }
                        if (singleMode)
                            ch = hits > 0 ? 'R' : '.';
                        else if (hits == navCount)
                            ch = 'A';
                        else if (hits > 0)
                            ch = 'P';
                        else
                            ch = '.';

                        // Mark suit checkpoints on visible tiles.
                        if (Grid.TryGetSuitMarkerFlags(c, out Grid.SuitMarker.Flags _, out PathFinder.PotentialPath.Flags _))
                            markers.Add(new JObject { ["kind"] = "suit_checkpoint", ["x"] = rx, ["y"] = ry });
                    }

                    if (ch == runCh) runCount++;
                    else
                    {
                        if (runCount > 0) AppendRunChar(rowSb, runCh, runCount);
                        runCh = ch;
                        runCount = 1;
                    }
                }
                if (runCount > 0) AppendRunChar(rowSb, runCh, runCount);
                rows.Add(rowSb.ToString());
            }

            // Add Duplicant, bed, toilet, and sample food markers (capped to keep output small).
            for (int i = 0; i < dupes.Count; i++)
            {
                int c = Grid.PosToCell(dupes[i]);
                if (!Grid.IsValidCell(c)) continue;
                Grid.CellToXY(c, out int gx, out int gy);
                markers.Add(new JObject { ["kind"] = "dupe", ["x"] = gx - world.WorldOffset.x, ["y"] = gy - world.WorldOffset.y, ["label"] = Clean(dupes[i].GetProperName()) });
            }
            if (worldBeds != null)
            {
                for (int i = 0; i < Math.Min(worldBeds.Count, 30); i++)
                {
                    int c = Grid.PosToCell(worldBeds[i]);
                    if (!Grid.IsValidCell(c) || !Grid.IsVisible(c)) continue;
                    Grid.CellToXY(c, out int gx, out int gy);
                    markers.Add(new JObject { ["kind"] = "bed", ["x"] = gx - world.WorldOffset.x, ["y"] = gy - world.WorldOffset.y });
                }
            }
            for (int i = 0; i < Math.Min(worldToilets.Count, 20); i++)
            {
                int c = Grid.PosToCell(worldToilets[i].transform.GetPosition());
                if (!Grid.IsValidCell(c) || !Grid.IsVisible(c)) continue;
                Grid.CellToXY(c, out int gx, out int gy);
                markers.Add(new JObject { ["kind"] = "toilet", ["x"] = gx - world.WorldOffset.x, ["y"] = gy - world.WorldOffset.y });
            }
            var seenFoodCells = new HashSet<int>();
            for (int i = 0; i < worldEdibles.Count && seenFoodCells.Count < 15; i++)
            {
                int c = Grid.PosToCell(worldEdibles[i]);
                if (!Grid.IsValidCell(c) || !Grid.IsVisible(c) || !seenFoodCells.Add(c)) continue;
                Grid.CellToXY(c, out int gx, out int gy);
                markers.Add(new JObject { ["kind"] = "food", ["x"] = gx - world.WorldOffset.x, ["y"] = gy - world.WorldOffset.y });
            }

            JObject legend = singleMode
                ? new JObject { ["R"] = "reachable", ["S"] = "solid", ["."] = "empty unreachable", ["?"] = "unexplored" }
                : new JObject { ["A"] = "reachable by all", ["P"] = "reachable by some (door/suit/split)", ["S"] = "solid", ["."] = "empty unreachable", ["?"] = "unexplored" };

            return new JObject
            {
                ["mode"] = singleMode ? "single" : "all",
                ["bounds"] = new JObject { ["min_x"] = minX, ["max_x"] = maxX, ["min_y"] = minY, ["max_y"] = maxY },
                ["legend"] = legend,
                ["rows"] = rows,
                ["markers"] = markers,
            };
        }
    }
}
