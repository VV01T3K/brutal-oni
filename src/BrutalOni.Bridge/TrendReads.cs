using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Klei.AI;
using Newtonsoft.Json.Linq;
using TUNING;
using UnityEngine;

namespace BrutalOni.Bridge
{
    /// <summary>
    /// Read-only colony history and resource runway ("how long does it last?") reads.
    /// Reads Tracker.dataPoints and ReportManager.reports directly without calling mutating getters
    /// such as Tracker.ChartableData or DailyReport.GetEntry.
    /// </summary>
    internal static partial class Reads
    {
        private const float SecondsPerCycle = 600f;

        private static readonly AccessTools.FieldRef<Tracker, FixedSizeLog<DataPoint>> TrackerPoints =
            AccessTools.FieldRefAccess<Tracker, FixedSizeLog<DataPoint>>("dataPoints");
        private static readonly AccessTools.FieldRef<Tracker, int> TrackerMaxPoints =
            AccessTools.FieldRefAccess<Tracker, int>("maxPoints");
        private static readonly AccessTools.FieldRef<TrackerTool, List<WorldTracker>> AllWorldTrackers =
            AccessTools.FieldRefAccess<TrackerTool, List<WorldTracker>>("worldTrackers");
        private static readonly AccessTools.FieldRef<ColonyDiagnostic, float> DiagnosticSampleSeconds =
            AccessTools.FieldRefAccess<ColonyDiagnostic, float>("trackerSampleCountSeconds");

        // =====================================================================
        // Task 1: history
        // =====================================================================

        /// <summary>
        /// Returns the history the game already keeps:
        /// 1) Colony-wide ReportManager daily reports (1 point/cycle since cycle 1, persisted in saves).
        /// 2) Per-world TrackerTool ring buffers (up to 750 samples, in-memory only, not persisted).
        /// 3) Diagnostic-to-tracker mapping for each world's ColonyDiagnostics.
        /// Args: world, cycles (1..500, default 20), points (5..200, default 40),
        ///       materials (comma-separated names/ids), include_diagnostics (bool, default true via omit_diagnostics).
        /// </summary>
        private static JToken History(JObject args)
        {
            int maxCycles = Int(args, "cycles", 20, 1, 500);
            int maxPoints = Int(args, "points", 40, 5, 200);
            string materialsArg = Text(args, "materials");
            bool omitDiagnostics = Flag(args, "omit_diagnostics");
            List<WorldContainer> worlds = WantedWorlds(args);

            int currentCycle = GameClock.Instance.GetCycle() + 1;
            float cyclePct = GameClock.Instance.GetCurrentCycleAsPercentage() * 100f;

            // --- 1. Colony-wide daily reports (ReportManager) ---
            JObject dailySection = BuildDailyReportHistory(maxCycles, out int totalCompleted, out int firstDay, out int lastDay);

            // --- 2. Per-world trackers (TrackerTool) and diagnostics ---
            List<string> requestedMaterials = ParseCommaList(materialsArg);
            var worldEntries = new JArray();
            int worldsWithTrackers = 0;
            float maxTrackerSpan = 0f;
            int trackerMaxCap = 750;

            for (int w = 0; w < worlds.Count; w++)
            {
                WorldContainer world = worlds[w];
                JObject wEntry = BuildWorldTrackerHistory(world, maxPoints, requestedMaterials, omitDiagnostics, out float worldSpan, out int cap);
                if (cap > 0) trackerMaxCap = cap;
                if (worldSpan > maxTrackerSpan) maxTrackerSpan = worldSpan;
                if (wEntry["trackers"] is JArray tr && tr.Count > 0) worldsWithTrackers++;
                worldEntries.Add(wEntry);
            }

            string dailySpanText = totalCompleted > 0
                ? $"{totalCompleted} completed daily reports (cycles {firstDay}-{lastDay}, 1/cycle, colony-wide, saved)"
                : "0 completed daily reports yet (only current cycle in progress)";
            string trackerSpanText = worldsWithTrackers > 0
                ? $"{worldsWithTrackers} world(s) with in-memory trackers (span up to {Math.Round(maxTrackerSpan, 2)} cycles, cap {trackerMaxCap} samples, reset on load)"
                : "no in-memory world tracker samples yet";

            var result = new JObject
            {
                ["summary"] = $"Cycle {currentCycle} ({Math.Round(cyclePct)}%): {dailySpanText}; {trackerSpanText}.",
                ["cycle"] = currentCycle,
                ["cycle_percent"] = Num(cyclePct, 0),
                ["daily"] = dailySection,
                ["worlds"] = worldEntries,
            };

            return result;
        }

        private static JObject BuildDailyReportHistory(int maxCycles, out int totalCompleted, out int firstDay, out int lastDay)
        {
            totalCompleted = 0;
            firstDay = 0;
            lastDay = 0;

            var cols = new JArray
            {
                "cycle", "dupes",
                "food_made_kcal", "food_used_kcal", "food_net_kcal",
                "o2_made_kg", "o2_used_kg", "o2_net_kg",
                "power_made_kj", "power_used_kj", "power_wasted_kj",
                "stress_up_pct", "stress_down_pct",
                "work_pct", "travel_pct", "personal_pct", "idle_pct",
                "tame_critters", "wild_critters", "rockets"
            };

            var rows = new JArray();
            JArray todayRow = null;

            ReportManager rm = ReportManager.Instance;
            if (rm != null && rm.reports != null)
            {
                List<ReportManager.DailyReport> reports = rm.reports;
                totalCompleted = reports.Count;
                if (totalCompleted > 0)
                {
                    firstDay = reports[0].day;
                    lastDay = reports[totalCompleted - 1].day;
                    int start = Math.Max(0, totalCompleted - maxCycles);
                    for (int i = start; i < totalCompleted; i++)
                        rows.Add(BuildDailyReportRow(reports[i]));
                }
                if (rm.TodaysReport != null)
                    todayRow = BuildDailyReportRow(rm.TodaysReport);
            }

            var section = new JObject
            {
                ["total_completed"] = totalCompleted,
                ["shown"] = rows.Count,
                ["cols"] = cols,
                ["rows"] = rows,
            };
            if (todayRow != null) section["in_progress_today"] = todayRow;
            if (totalCompleted > rows.Count)
                section["truncated_note"] = $"Showing latest {rows.Count} of {totalCompleted} completed cycles; pass cycles:{totalCompleted} for all.";
            return section;
        }

        private static JArray BuildDailyReportRow(ReportManager.DailyReport report)
        {
            TryGetReportEntry(report, ReportManager.ReportType.CaloriesCreated, out var cal);
            TryGetReportEntry(report, ReportManager.ReportType.OxygenCreated, out var o2);
            TryGetReportEntry(report, ReportManager.ReportType.EnergyCreated, out var pwr);
            TryGetReportEntry(report, ReportManager.ReportType.EnergyWasted, out var wasted);
            TryGetReportEntry(report, ReportManager.ReportType.StressDelta, out var stress);
            TryGetReportEntry(report, ReportManager.ReportType.WorkTime, out var work);
            TryGetReportEntry(report, ReportManager.ReportType.TravelTime, out var travel);
            TryGetReportEntry(report, ReportManager.ReportType.PersonalTime, out var personal);
            TryGetReportEntry(report, ReportManager.ReportType.IdleTime, out var idle);
            TryGetReportEntry(report, ReportManager.ReportType.DomesticatedCritters, out var tame);
            TryGetReportEntry(report, ReportManager.ReportType.WildCritters, out var wild);
            TryGetReportEntry(report, ReportManager.ReportType.RocketsInFlight, out var rockets);

            int dupes = work != null ? work.contextEntries.Count : 0;

            return new JArray
            {
                report.day,
                dupes,
                cal != null ? Num(cal.Positive / 1000f, 0) : (JToken)0L,
                cal != null ? Num(-cal.Negative / 1000f, 0) : (JToken)0L,
                cal != null ? Num(cal.Net / 1000f, 0) : (JToken)0L,
                o2 != null ? Num(o2.Positive, 1) : (JToken)0L,
                o2 != null ? Num(-o2.Negative, 1) : (JToken)0L,
                o2 != null ? Num(o2.Net, 1) : (JToken)0L,
                pwr != null ? Num(pwr.Positive / 1000f, 0) : (JToken)0L,
                pwr != null ? Num(-pwr.Negative / 1000f, 0) : (JToken)0L,
                wasted != null ? Num(-wasted.Negative / 1000f, 0) : (JToken)0L,
                Num(AverageContextPositive(stress), 1),
                Num(AverageContextNegativeAbs(stress), 1),
                Num(AverageTimePercent(work), 1),
                Num(AverageTimePercent(travel), 1),
                Num(AverageTimePercent(personal), 1),
                Num(AverageTimePercent(idle), 1),
                tame != null ? Num(tame.Positive, 0) : (JToken)0L,
                wild != null ? Num(wild.Positive, 0) : (JToken)0L,
                rockets != null ? Num(rockets.Positive, 0) : (JToken)0L,
            };
        }

        private static float AverageContextPositive(ReportManager.ReportEntry entry)
        {
            if (entry == null || entry.contextEntries.Count == 0) return 0f;
            float sum = 0f;
            int n = entry.contextEntries.Count;
            for (int i = 0; i < n; i++) sum += entry.contextEntries[i].accPositive;
            return sum / n;
        }

        private static float AverageContextNegativeAbs(ReportManager.ReportEntry entry)
        {
            if (entry == null || entry.contextEntries.Count == 0) return 0f;
            float sum = 0f;
            int n = entry.contextEntries.Count;
            for (int i = 0; i < n; i++) sum += -entry.contextEntries[i].accNegative;
            return sum / n;
        }

        private static float AverageTimePercent(ReportManager.ReportEntry entry)
        {
            if (entry == null || entry.contextEntries.Count == 0) return 0f;
            float sum = 0f;
            int n = entry.contextEntries.Count;
            for (int i = 0; i < n; i++) sum += entry.contextEntries[i].accPositive;
            return (sum / n) / SecondsPerCycle * 100f;
        }

        private static JObject BuildWorldTrackerHistory(
            WorldContainer world,
            int maxPoints,
            List<string> requestedMaterials,
            bool omitDiagnostics,
            out float maxSpanCycles,
            out int maxCap)
        {
            float localMaxSpan = 0f;
            int localMaxCap = 750;
            var trackersArr = new JArray();
            var materialsArr = new JArray();

            TrackerTool tt = TrackerTool.Instance;
            if (tt != null)
            {
                void AddTracker(string metric, string unit, WorldTracker tracker, float scale = 1f, int digits = 1)
                {
                    if (tracker == null) return;
                    JObject series = ExtractTrackerSeries(metric, unit, tracker, scale, digits, maxPoints, out float span, out int cap);
                    if (series == null) return;
                    if (span > localMaxSpan) localMaxSpan = span;
                    if (cap > 0) localMaxCap = cap;
                    trackersArr.Add(series);
                }

                AddTracker("food_kcal", "kcal", tt.GetWorldTracker<KCalTracker>(world.id), 0.001f, 0);
                AddTracker("breathability_pct", "%", tt.GetWorldTracker<BreathabilityTracker>(world.id), 1f, 0);
                AddTracker("power_used_w", "W", tt.GetWorldTracker<PowerUseTracker>(world.id), 1f, 0);
                AddTracker("battery_kj", "kJ", tt.GetWorldTracker<BatteryTracker>(world.id), 0.001f, 1);
                AddTracker("stress_max_pct", "%", tt.GetWorldTracker<StressTracker>(world.id), 1f, 0);
                AddTracker("idle_dupes", "dupes", tt.GetWorldTracker<IdleTracker>(world.id), 1f, 0);
                AddTracker("crops_growing", "crops", tt.GetWorldTracker<CropTracker>(world.id), 1f, 0);
                AddTracker("working_toilets", "toilets", tt.GetWorldTracker<WorkingToiletTracker>(world.id), 1f, 0);
                AddTracker("radiation_rads", "rads", tt.GetWorldTracker<RadiationTracker>(world.id), 1f, 1);
                AddTracker("all_work_pct", "%", tt.GetWorldTracker<AllWorkTimeTracker>(world.id), 1f, 1);
                AddTracker("all_chores", "chores", tt.GetWorldTracker<AllChoresCountTracker>(world.id), 1f, 0);

                if (Game.IsDlcActiveForCurrentSave("DLC3_ID"))
                    AddTracker("electrobank_kj", "kJ", tt.GetWorldTracker<ElectrobankJoulesTracker>(world.id), 0.001f, 1);

                if (world.IsModuleInterior)
                {
                    AddTracker("rocket_fuel_kg", "kg", tt.GetWorldTracker<RocketFuelTracker>(world.id), 1f, 1);
                    AddTracker("rocket_oxidizer_kg", "kg", tt.GetWorldTracker<RocketOxidizerTracker>(world.id), 1f, 1);
                }

                // Stored materials via ResourceTracker.
                var materialTrackers = SelectMaterialTrackers(tt, world.id, requestedMaterials);
                for (int i = 0; i < materialTrackers.Count; i++)
                {
                    ResourceTracker rt = materialTrackers[i];
                    Element elem = ElementLoader.GetElement(rt.tag);
                    string unit = elem != null ? "kg" : "units";
                    string label = TagName(rt.tag);
                    JObject series = ExtractTrackerSeries(rt.tag.Name, unit, rt, 1f, 1, maxPoints, out float span, out int cap);
                    if (series == null) continue;
                    if (!string.Equals(label, rt.tag.Name, StringComparison.Ordinal)) series["name"] = label;
                    if (span > localMaxSpan) localMaxSpan = span;
                    if (cap > 0) localMaxCap = cap;
                    materialsArr.Add(series);
                }
            }

            maxSpanCycles = localMaxSpan;
            maxCap = localMaxCap;

            var wObj = new JObject
            {
                ["world"] = world.id,
                ["name"] = WorldName(world),
                ["trackers"] = trackersArr,
            };
            if (materialsArr.Count > 0) wObj["materials"] = materialsArr;

            if (!omitDiagnostics && ColonyDiagnosticUtility.Instance != null
                && DiagnosticsByWorld(ColonyDiagnosticUtility.Instance).TryGetValue(world.id, out List<ColonyDiagnostic> diags))
            {
                var diagRows = new JArray();
                for (int i = 0; i < diags.Count; i++)
                {
                    ColonyDiagnostic d = diags[i];
                    if (d == null) continue;
                    string trackerName = d.tracker != null ? d.tracker.GetType().Name : null;
                    float winSec = d.tracker != null ? DiagnosticSampleSeconds(d) : 0f;
                    diagRows.Add(new JArray
                    {
                        Clean(d.name),
                        d.LatestResult.opinion.ToString(),
                        Clean(d.LatestResult.Message),
                        trackerName ?? "none",
                        d.tracker != null ? Num(winSec, 0) : JValue.CreateNull(),
                    });
                }
                if (diagRows.Count > 0)
                {
                    wObj["diagnostics"] = new JObject
                    {
                        ["cols"] = new JArray { "name", "opinion", "message", "tracker", "window_s" },
                        ["rows"] = diagRows,
                    };
                }
            }

            return wObj;
        }

        private static List<ResourceTracker> SelectMaterialTrackers(TrackerTool tt, int worldId, List<string> requested)
        {
            var selected = new List<ResourceTracker>();
            if (requested.Count > 0)
            {
                var seen = new HashSet<Tag>();
                for (int i = 0; i < requested.Count; i++)
                {
                    if (TryResolveMaterialTag(requested[i], out Tag tag, out _) && seen.Add(tag))
                    {
                        ResourceTracker rt = tt.GetResourceStatistic(worldId, tag);
                        if (rt != null) selected.Add(rt);
                    }
                }
                return selected;
            }

            // Default: top 5 real elements/items with non-zero current tracked stock (skip broad category totals).
            List<WorldTracker> all = AllWorldTrackers(tt);
            var candidates = new List<(ResourceTracker rt, float current)>();
            for (int i = 0; i < all.Count; i++)
            {
                if (!(all[i] is ResourceTracker rt) || rt.WorldID != worldId) continue;
                if (ElementLoader.GetElement(rt.tag) == null) continue;
                FixedSizeLog<DataPoint> log = TrackerPoints(rt);
                if (log == null || log.Count == 0) continue;
                float now = log[0].periodValue;
                if (now <= 0f) continue;
                candidates.Add((rt, now));
            }
            candidates.Sort((a, b) => b.current.CompareTo(a.current));
            int take = Math.Min(5, candidates.Count);
            for (int i = 0; i < take; i++) selected.Add(candidates[i].rt);
            return selected;
        }

        /// <summary>
        /// Reads Tracker.dataPoints directly (read-only) and returns a compact series object.
        /// FixedSizeLog stores newest at index 0 and oldest at index Count-1.
        /// </summary>
        private static JObject ExtractTrackerSeries(
            string metric,
            string unit,
            Tracker tracker,
            float scale,
            int digits,
            int maxPoints,
            out float spanCycles,
            out int maxCap)
        {
            spanCycles = 0f;
            maxCap = TrackerMaxPoints(tracker);
            FixedSizeLog<DataPoint> log = TrackerPoints(tracker);
            if (log == null || log.Count == 0) return null;

            int count = log.Count;
            // Read oldest -> newest.
            float firstTime = log[count - 1].periodStart;
            float lastTime = log[0].periodEnd;
            float spanSec = Math.Max(0f, lastTime - firstTime);
            spanCycles = spanSec / SecondsPerCycle;
            float avgStepSec = count > 1 ? spanSec / (count - 1) : 0f;

            float minVal = float.MaxValue;
            float maxVal = float.MinValue;
            float firstVal = log[count - 1].periodValue * scale;
            float lastVal = log[0].periodValue * scale;

            for (int i = 0; i < count; i++)
            {
                float v = log[i].periodValue * scale;
                if (v < minVal) minVal = v;
                if (v > maxVal) maxVal = v;
            }

            // Downsample into at most maxPoints buckets (preserving oldest and newest endpoints).
            var pts = new JArray();
            if (count <= maxPoints)
            {
                for (int i = count - 1; i >= 0; i--)
                {
                    DataPoint dp = log[i];
                    float cyc = (dp.periodEnd / SecondsPerCycle) + 1f;
                    pts.Add(new JArray { Num(cyc, 2), Num(dp.periodValue * scale, digits) });
                }
            }
            else
            {
                float bucketSize = (float)count / maxPoints;
                for (int b = 0; b < maxPoints; b++)
                {
                    int fromIdx = (int)Math.Floor(b * bucketSize);
                    int toIdx = Math.Min(count, (int)Math.Floor((b + 1) * bucketSize));
                    if (toIdx <= fromIdx) toIdx = Math.Min(count, fromIdx + 1);
                    float sumV = 0f;
                    float sumT = 0f;
                    int n = 0;
                    for (int j = fromIdx; j < toIdx; j++)
                    {
                        // j=0 is oldest -> log[count - 1 - j]
                        DataPoint dp = log[count - 1 - j];
                        sumV += dp.periodValue * scale;
                        sumT += (dp.periodEnd / SecondsPerCycle) + 1f;
                        n++;
                    }
                    if (n > 0)
                        pts.Add(new JArray { Num(sumT / n, 2), Num(sumV / n, digits) });
                }
            }

            return new JObject
            {
                ["metric"] = metric,
                ["unit"] = unit,
                ["samples"] = count,
                ["span_cycles"] = Num(spanCycles, 2),
                ["step_s"] = Num(avgStepSec, 1),
                ["now"] = Num(lastVal, digits),
                ["min"] = Num(minVal, digits),
                ["max"] = Num(maxVal, digits),
                ["delta"] = Num(lastVal - firstVal, digits),
                ["points"] = pts,
            };
        }

        // =====================================================================
        // Task 2: runway ("how long does it last?")
        // =====================================================================

        /// <summary>
        /// Answers "how long does it last?" for food, breathable oxygen, water, power storage,
        /// and any material by name.
        /// Args: world, material (optional name/id), cycles (lookback window for daily reports, default 5, 2..50).
        /// </summary>
        private static JToken Runway(JObject args)
        {
            int windowCycles = Int(args, "cycles", 5, 2, 50);
            string materialQuery = Text(args, "material");
            List<WorldContainer> worlds = WantedWorlds(args);
            int totalWorldsWithDupes = CountWorldsWithDupes();

            // Pre-extract daily report series for the lookback window.
            List<ReportManager.DailyReport> recentReports = GetRecentCompletedReports(windowCycles);

            var empty = new List<string>();
            var worldResults = new JArray();
            var headlineParts = new List<(float sortKey, string text)>();

            for (int w = 0; w < worlds.Count; w++)
            {
                WorldContainer world = worlds[w];
                string wName = WorldName(world);
                int worldDupes = Components.LiveMinionIdentities.GetWorldItems(world.id).Count;

                // Where nobody lives nothing can run out on anyone; such a world is only computed when asked for.
                if (Text(args, "world") == null && worldDupes == 0)
                {
                    if (!world.IsModuleInterior) empty.Add(wName);
                    continue;
                }
                // The daily report covers the whole colony; it only describes this world if everyone lives here.
                int reportScope = worldDupes == 0 ? int.MaxValue : totalWorldsWithDupes;

                JObject foodObj = ComputeFoodRunway(world, recentReports, reportScope, out float foodSort, out string foodBrief);
                JObject o2Obj = ComputeOxygenRunway(world, recentReports, reportScope, out float o2Sort, out string o2Brief);
                JObject waterObj = ComputeWaterRunway(world, out float waterSort, out string waterBrief);
                JObject powerObj = ComputePowerRunway(world, recentReports, reportScope, out float powerSort, out string powerBrief);

                var wObj = new JObject
                {
                    ["world"] = world.id,
                    ["name"] = wName,
                    ["dupes"] = worldDupes,
                    ["food"] = foodObj,
                    ["oxygen"] = o2Obj,
                    ["water"] = waterObj,
                    ["power"] = powerObj,
                };

                string prefix = worlds.Count > 1 ? $"[{wName}] " : "";
                headlineParts.Add((foodSort, prefix + foodBrief));
                headlineParts.Add((o2Sort, prefix + o2Brief));
                headlineParts.Add((waterSort, prefix + waterBrief));
                headlineParts.Add((powerSort, prefix + powerBrief));

                if (materialQuery != null)
                {
                    JObject matObj = ComputeMaterialRunway(world, materialQuery, out float matSort, out string matBrief);
                    wObj["material"] = matObj;
                    headlineParts.Add((matSort, prefix + matBrief));
                }

                worldResults.Add(wObj);
            }

            // Order headline by shortest runway first so urgent depletion appears at the very front.
            headlineParts.Sort((a, b) => a.sortKey.CompareTo(b.sortKey));
            string summary = headlineParts.Count > 0
                ? string.Join("; ", headlineParts.Select(p => p.text))
                : "No worlds matched.";

            var result = new JObject
            {
                ["summary"] = summary,
                ["cycle"] = GameClock.Instance.GetCycle() + 1,
                ["lookback_cycles"] = recentReports.Count,
                ["worlds"] = worldResults,
            };
            if (empty.Count > 0) result["skipped_no_dupes"] = new JArray(empty);
            return result;
        }

        // --- Food Runway ---
        private static JObject ComputeFoodRunway(
            WorldContainer world,
            List<ReportManager.DailyReport> reports,
            int totalWorldsWithDupes,
            out float sortKey,
            out string brief)
        {
            Db db = Db.Get();
            List<MinionIdentity> dupes = Components.LiveMinionIdentities.GetWorldItems(world.id);

            // Live calorie burn per cycle from each eating dupe's Calories.deltaAttribute (includes traits, difficulty, mods).
            var eatingDupes = new List<MinionIdentity>();
            float liveBurnKcalPerCycle = 0f;
            for (int i = 0; i < dupes.Count; i++)
            {
                MinionIdentity d = dupes[i];
                if (d == null) continue;
                AmountInstance cal = db.Amounts.Calories.Lookup(d);
                if (cal == null) continue; // Bionic or non-eating
                eatingDupes.Add(d);
                float deltaPerSec = cal.deltaAttribute.GetTotalValue();
                if (deltaPerSec < 0f && !float.IsInfinity(deltaPerSec))
                    liveBurnKcalPerCycle += (-deltaPerSec * SecondsPerCycle) / 1000f;
            }

            // Inspect every edible pickupable in worldInventory: exclude forbidden & food that will spoil before being eaten.
            float totalRawKcal = 0f;
            float forbiddenKcal = 0f;
            var permittedStacks = new List<(float kcal, float spoilCycles)>();

            ICollection<Pickupable> edibles = world.worldInventory != null ? world.worldInventory.GetPickupables(GameTags.Edible) : null;
            if (edibles != null)
            {
                foreach (Pickupable item in edibles)
                {
                    if (item == null || item.KPrefabID == null || item.KPrefabID.HasTag(GameTags.StoredPrivate)) continue;
                    Edible edible = item.GetComponent<Edible>();
                    if (edible == null || edible.Calories <= 0f) continue;

                    float kcal = edible.Calories / 1000f;
                    totalRawKcal += kcal;

                    // Permission check via ConsumableConsumer.IsPermitted (for dupes on this world) or DefaultForbiddenTagsList.
                    bool allowed = IsFoodPermitted(edible.FoodID, eatingDupes);
                    if (!allowed)
                    {
                        forbiddenKcal += kcal;
                        continue;
                    }

                    // Spoilage check via Rottable.Instance + Rot.deltaAttribute.
                    float spoilCycles = GetCyclesUntilSpoil(item.gameObject);
                    permittedStacks.Add((kcal, spoilCycles));
                }
            }

            // FIFO spoilage simulation: eat soonest-to-spoil permitted food first.
            permittedStacks.Sort((a, b) => a.spoilCycles.CompareTo(b.spoilCycles));
            float usableKcal = 0f;
            float willSpoilKcal = 0f;
            float preservedKcal = 0f;

            if (liveBurnKcalPerCycle > 0f)
            {
                float t = 0f;
                for (int i = 0; i < permittedStacks.Count; i++)
                {
                    (float kcal, float d) = permittedStacks[i];
                    if (float.IsPositiveInfinity(d))
                    {
                        usableKcal += kcal;
                        preservedKcal += kcal;
                    }
                    else if (d <= t)
                    {
                        willSpoilKcal += kcal;
                    }
                    else
                    {
                        float maxEatable = (d - t) * liveBurnKcalPerCycle;
                        float eaten = Math.Min(kcal, maxEatable);
                        usableKcal += eaten;
                        willSpoilKcal += (kcal - eaten);
                        t += eaten / liveBurnKcalPerCycle;
                    }
                }
            }
            else
            {
                // No calorie burn (0 eating dupes or hunger disabled): only non-spoiling food lasts indefinitely.
                for (int i = 0; i < permittedStacks.Count; i++)
                {
                    (float kcal, float d) = permittedStacks[i];
                    if (float.IsPositiveInfinity(d))
                    {
                        usableKcal += kcal;
                        preservedKcal += kcal;
                    }
                    else
                    {
                        willSpoilKcal += kcal;
                    }
                }
            }

            // Historical made/used/net from ReportManager (colony-wide) + per-world KCalTracker.
            RateStats dailyStats = AnalyzeDailyReport(reports, ReportManager.ReportType.CaloriesCreated, 0.001f);
            RateStats trackerStats = AnalyzeTrackerRate(TrackerTool.Instance?.GetWorldTracker<KCalTracker>(world.id), 0.001f);

            // Pick best rate: if single world with dupes, daily reports give made & used cleanly; otherwise prefer per-world KCalTracker if long enough.
            bool singleWorld = totalWorldsWithDupes <= 1;
            RateStats chosen = (singleWorld && dailyStats.HasEnoughHistory)
                ? dailyStats
                : (trackerStats.HasEnoughHistory ? trackerStats : RateStats.NoHistory("the daily report covers the whole colony, not this world"));

            var obj = new JObject
            {
                ["unit"] = "kcal",
                ["stock_now"] = Num(usableKcal, 0),
                ["raw_stock"] = Num(totalRawKcal, 0),
                ["excluded_will_spoil"] = Num(willSpoilKcal, 0),
                ["excluded_forbidden"] = Num(forbiddenKcal, 0),
                ["preserved_stock"] = Num(preservedKcal, 0),
                ["live_dupe_burn_per_cycle"] = Num(liveBurnKcalPerCycle, 0),
            };

            if (dailyStats.HasEnoughHistory)
            {
                obj["made_per_cycle"] = Num(dailyStats.MadePerCycle, 0);
                obj["used_per_cycle"] = Num(dailyStats.UsedPerCycle, 0);
                if (!singleWorld) obj["daily_report_scope"] = "colony_wide";
            }

            ApplyRateVerdict(obj, usableKcal, chosen, liveBurnKcalPerCycle > 0f ? -liveBurnKcalPerCycle : 0f, "kcal", "food", out sortKey, out brief);

            var notes = new JArray();
            if (!singleWorld && dailyStats.HasEnoughHistory)
                notes.Add("Daily made/used kcal from ReportManager is colony-wide across all worlds.");
            if (willSpoilKcal > 0f)
                notes.Add($"{Math.Round(willSpoilKcal)} kcal will spoil before dupes can eat it (excluded from stock_now).");
            if (forbiddenKcal > 0f)
                notes.Add($"{Math.Round(forbiddenKcal)} kcal is forbidden for all eating dupes on this world (excluded from stock_now).");
            if (eatingDupes.Count == 0)
                notes.Add("No eating Duplicants on this world; perishable food is excluded because it will spoil uneaten.");
            if (notes.Count > 0) obj["notes"] = notes;

            return obj;
        }

        private static bool IsFoodPermitted(string foodId, List<MinionIdentity> eatingDupes)
        {
            if (eatingDupes.Count > 0)
            {
                for (int i = 0; i < eatingDupes.Count; i++)
                {
                    ConsumableConsumer cc = eatingDupes[i].GetComponent<ConsumableConsumer>();
                    if (cc == null || cc.IsPermitted(foodId)) return true;
                }
                return false;
            }
            if (ConsumerManager.instance != null)
                return !ConsumerManager.instance.DefaultForbiddenTagsList.Contains(new Tag(foodId));
            return true;
        }

        private static float GetCyclesUntilSpoil(GameObject go)
        {
            KPrefabID kpid = go.GetComponent<KPrefabID>();
            if (kpid != null && (kpid.HasTag(GameTags.Preserved) || kpid.HasTag(GameTags.Dehydrated) || kpid.HasTag(GameTags.Entombed)))
                return float.PositiveInfinity;

            Rottable.Instance smi = go.GetSMI<Rottable.Instance>();
            if (smi == null) return float.PositiveInfinity;

            AmountInstance rot = Db.Get().Amounts.Rot.Lookup(go);
            if (rot == null) return float.PositiveInfinity;

            float ratePerSec = rot.deltaAttribute.GetTotalValue();
            if (ratePerSec >= 0f) return float.PositiveInfinity;

            float secondsLeft = smi.RotValue / (-ratePerSec);
            return secondsLeft / SecondsPerCycle;
        }

        // --- Breathable Oxygen Runway ---
        private static JObject ComputeOxygenRunway(
            WorldContainer world,
            List<ReportManager.DailyReport> reports,
            int totalWorldsWithDupes,
            out float sortKey,
            out string brief)
        {
            // Scan revealed world cells for breathable gases (Element.HasTag(GameTags.Breathable), GasBreatherFromWorldProvider.cs:76).
            float o2Atm = 0f, po2Atm = 0f, otherBreathableAtm = 0f;
            float pipeKg = 0f;
            int visibleCells = 0, totalCells = 0;

            ConduitFlow gasFlow = Game.Instance.gasConduitFlow;
            int minX = world.WorldOffset.x;
            int maxX = minX + world.Width;
            int minY = world.WorldOffset.y;
            int maxY = minY + world.Height - world.HiddenYOffset;

            for (int y = minY; y < maxY; y++)
            {
                for (int x = minX; x < maxX; x++)
                {
                    int cell = Grid.XYToCell(x, y);
                    if (!Grid.IsValidCell(cell) || Grid.WorldIdx[cell] != world.id) continue;
                    totalCells++;
                    if (!Grid.IsVisible(cell)) continue;
                    visibleCells++;

                    Element elem = Grid.Element[cell];
                    if (elem != null && elem.HasTag(GameTags.Breathable))
                    {
                        float m = Grid.Mass[cell];
                        if (elem.id == SimHashes.Oxygen) o2Atm += m;
                        else if (elem.id == SimHashes.ContaminatedOxygen) po2Atm += m;
                        else otherBreathableAtm += m;
                    }

                    if (gasFlow != null)
                    {
                        ConduitFlow.ConduitContents contents = gasFlow.GetContents(cell);
                        if (contents.mass > 0f)
                        {
                            Element pe = ElementLoader.FindElementByHash(contents.element);
                            if (pe != null && pe.HasTag(GameTags.Breathable)) pipeKg += contents.mass;
                        }
                    }
                }
            }

            // Stored breathable gas in reservoirs & canisters (Storage on buildings + WorldInventory pickupables).
            float storedKg = SumWorldInventoryBreathableGas(world) + SumReservoirMass(world, e => e != null && e.IsGas && e.HasTag(GameTags.Breathable));
            float atmKg = o2Atm + po2Atm + otherBreathableAtm;
            float totalStockKg = atmKg + storedKg + pipeKg;

            // Live breathing demand from OxygenBreather.ConsumptionRate (OxygenBreather.cs:88).
            float liveDupeUsePerCycle = 0f;
            List<MinionIdentity> dupes = Components.LiveMinionIdentities.GetWorldItems(world.id);
            for (int i = 0; i < dupes.Count; i++)
            {
                MinionIdentity d = dupes[i];
                if (d == null) continue;
                OxygenBreather ob = d.GetComponent<OxygenBreather>();
                if (ob != null) liveDupeUsePerCycle += ob.ConsumptionRate * SecondsPerCycle;
            }

            RateStats dailyStats = AnalyzeDailyReport(reports, ReportManager.ReportType.OxygenCreated, 1f);
            bool singleWorld = totalWorldsWithDupes <= 1;

            var obj = new JObject
            {
                ["unit"] = "kg",
                ["stock_now"] = Num(totalStockKg, 1),
                ["atmosphere_kg"] = Num(atmKg, 1),
                ["oxygen_kg"] = Num(o2Atm, 1),
                ["polluted_oxygen_kg"] = Num(po2Atm, 1),
                ["stored_kg"] = Num(storedKg, 1),
                ["pipes_kg"] = Num(pipeKg, 1),
                ["live_dupe_use_per_cycle"] = Num(liveDupeUsePerCycle, 1),
            };

            if (dailyStats.HasEnoughHistory)
            {
                obj["made_per_cycle"] = Num(dailyStats.MadePerCycle, 1);
                obj["used_per_cycle"] = Num(dailyStats.UsedPerCycle, 1);
                if (!singleWorld) obj["daily_report_scope"] = "colony_wide";
            }

            RateStats effective = singleWorld ? dailyStats : RateStats.NoHistory("ReportManager oxygen is colony-wide; no per-world oxygen history");
            ApplyRateVerdict(obj, totalStockKg, effective, liveDupeUsePerCycle > 0f ? -liveDupeUsePerCycle : 0f, "kg", "oxygen", out sortKey, out brief);

            var notes = new JArray();
            if (!singleWorld)
                notes.Add("ReportManager oxygen made/used is colony-wide; per-world production history is not tracked by the game.");
            if (visibleCells < totalCells)
                notes.Add($"Only revealed tiles counted ({visibleCells}/{totalCells} cells visible).");
            if (notes.Count > 0) obj["notes"] = notes;

            return obj;
        }

        // --- Water Runway ---
        private static JObject ComputeWaterRunway(WorldContainer world, out float sortKey, out string brief)
        {
            float poolKg = 0f, pipeKg = 0f;
            float pollutedPoolKg = 0f, saltPoolKg = 0f, brinePoolKg = 0f;
            int visibleCells = 0, totalCells = 0;

            ConduitFlow liqFlow = Game.Instance.liquidConduitFlow;
            int minX = world.WorldOffset.x;
            int maxX = minX + world.Width;
            int minY = world.WorldOffset.y;
            int maxY = minY + world.Height - world.HiddenYOffset;

            for (int y = minY; y < maxY; y++)
            {
                for (int x = minX; x < maxX; x++)
                {
                    int cell = Grid.XYToCell(x, y);
                    if (!Grid.IsValidCell(cell) || Grid.WorldIdx[cell] != world.id) continue;
                    totalCells++;
                    if (!Grid.IsVisible(cell)) continue;
                    visibleCells++;

                    Element elem = Grid.Element[cell];
                    if (elem != null && elem.IsLiquid)
                    {
                        float m = Grid.Mass[cell];
                        if (elem.id == SimHashes.Water) poolKg += m;
                        else if (elem.id == SimHashes.DirtyWater) pollutedPoolKg += m;
                        else if (elem.id == SimHashes.SaltWater) saltPoolKg += m;
                        else if (elem.id == SimHashes.Brine) brinePoolKg += m;
                    }

                    if (liqFlow != null)
                    {
                        ConduitFlow.ConduitContents contents = liqFlow.GetContents(cell);
                        if (contents.mass > 0f && contents.element == SimHashes.Water)
                            pipeKg += contents.mass;
                    }
                }
            }

            Tag waterTag = SimHashes.Water.CreateTag();
            float bottledKg = world.worldInventory != null ? world.worldInventory.GetAmount(waterTag, includeRelatedWorlds: false) : 0f;
            float reservoirKg = SumReservoirMass(world, e => e != null && e.id == SimHashes.Water);
            float totalWaterKg = poolKg + reservoirKg + bottledKg + pipeKg;

            // Live estimated water rate from operational ElementConverters + analyzed revealed water geysers.
            EstimateOperationalElementRate(world, SimHashes.Water, out float estMadePerCycle, out float estUsedPerCycle, out int analyzedGeysers, out int unanalyzedGeysers);

            // The game has NO tracker for world-cell pools/reservoirs (ResourceTracker only counts bottled/debris water).
            RateStats stats = RateStats.NoHistory("game has no built-in tracker for world-cell or reservoir water");
            float liveNet = estMadePerCycle - estUsedPerCycle;

            var obj = new JObject
            {
                ["unit"] = "kg",
                ["stock_now"] = Num(totalWaterKg, 1),
                ["pools_kg"] = Num(poolKg, 1),
                ["reservoirs_kg"] = Num(reservoirKg, 1),
                ["bottled_kg"] = Num(bottledKg, 1),
                ["pipes_kg"] = Num(pipeKg, 1),
                ["other_liquids_kg"] = new JObject
                {
                    ["polluted_water"] = Num(pollutedPoolKg, 1),
                    ["salt_water"] = Num(saltPoolKg, 1),
                    ["brine"] = Num(brinePoolKg, 1),
                },
                ["estimated_made_per_cycle"] = Num(estMadePerCycle, 1),
                ["estimated_used_per_cycle"] = Num(estUsedPerCycle, 1),
            };

            ApplyRateVerdict(obj, totalWaterKg, stats, liveNet, "kg", "water", out sortKey, out brief);

            var notes = new JArray
            {
                "Estimates count machines running now and analyzed geysers, not toilets, sinks, plants or errands."
            };
            if (unanalyzedGeysers > 0)
                notes.Add($"{unanalyzedGeysers} revealed water geyser(s) are not yet analyzed and excluded from estimated_made_per_cycle.");
            if (visibleCells < totalCells)
                notes.Add($"Only revealed tiles counted ({visibleCells}/{totalCells} cells visible).");
            obj["notes"] = notes;

            return obj;
        }

        // --- Power Storage Runway ---
        private static JObject ComputePowerRunway(
            WorldContainer world,
            List<ReportManager.DailyReport> reports,
            int totalWorldsWithDupes,
            out float sortKey,
            out string brief)
        {
            float storedKj = 0f, capacityKj = 0f, selfDischargeKjPerCycle = 0f;
            List<Battery> batteries = Components.Batteries.GetWorldItems(world.id);
            for (int i = 0; i < batteries.Count; i++)
            {
                Battery b = batteries[i];
                if (!IsStorage(b)) continue;
                storedKj += b.JoulesAvailable / 1000f;
                capacityKj += b.Capacity / 1000f;
                selfDischargeKjPerCycle += b.joulesLostPerSecond * SecondsPerCycle / 1000f;
            }

            // Live circuit snapshot.
            CircuitManager cm = Game.Instance.circuitManager;
            var circuits = new HashSet<ushort>();
            for (int i = 0; i < batteries.Count; i++)
                if (batteries[i] != null && batteries[i].CircuitID != CircuitManager.INVALID_ID) circuits.Add(batteries[i].CircuitID);
            foreach (Generator g in Components.Generators.GetWorldItems(world.id))
                if (g != null && g.CircuitID != CircuitManager.INVALID_ID) circuits.Add(g.CircuitID);
            foreach (EnergyConsumer c in Components.EnergyConsumers.GetWorldItems(world.id))
                if (c != null && c.CircuitID != CircuitManager.INVALID_ID) circuits.Add(c.CircuitID);

            float liveGenW = 0f, liveUseW = 0f;
            foreach (ushort cid in circuits)
            {
                liveGenW += cm.GetWattsGeneratedByCircuit(cid);
                liveUseW += cm.GetWattsUsedByCircuit(cid);
            }
            float liveNetKjPerCycle = (liveGenW - liveUseW) * SecondsPerCycle / 1000f - selfDischargeKjPerCycle;

            RateStats dailyMadeUsed = AnalyzeDailyReport(reports, ReportManager.ReportType.EnergyCreated, 0.001f);
            RateStats dailyWasted = AnalyzeDailyReport(reports, ReportManager.ReportType.EnergyWasted, 0.001f);
            RateStats batteryTracker = AnalyzeTrackerRate(TrackerTool.Instance?.GetWorldTracker<BatteryTracker>(world.id), 0.001f);

            // For power storage, BatteryTracker directly measures stored kJ change on THIS world!
            bool singleWorld = totalWorldsWithDupes <= 1;
            RateStats chosen = batteryTracker.HasEnoughHistory
                ? batteryTracker
                : (singleWorld ? dailyMadeUsed : batteryTracker);

            var obj = new JObject
            {
                ["unit"] = "kJ",
                ["stock_now"] = Num(storedKj, 1),
                ["capacity_kj"] = Num(capacityKj, 1),
                ["self_discharge_kj_per_cycle"] = Num(selfDischargeKjPerCycle, 1),
                ["live_gen_w"] = Num(liveGenW, 0),
                ["live_use_w"] = Num(liveUseW, 0),
            };

            if (Game.IsDlcActiveForCurrentSave("DLC3_ID") && world.worldInventory != null)
            {
                var eb = WorldResourceAmountTracker<ElectrobankTracker>.Get();
                if (eb != null) obj["electrobank_kj"] = Num(eb.CountAmount(null, world.worldInventory) / 1000f, 1);
            }

            if (dailyMadeUsed.HasEnoughHistory)
            {
                obj["made_per_cycle"] = Num(dailyMadeUsed.MadePerCycle, 0);
                obj["used_per_cycle"] = Num(dailyMadeUsed.UsedPerCycle, 0);
                if (dailyWasted.HasEnoughHistory)
                    obj["wasted_per_cycle"] = Num(dailyWasted.UsedPerCycle, 0);
                if (!singleWorld) obj["daily_report_scope"] = "colony_wide";
            }

            if (capacityKj > 0f)
                ApplyRateVerdict(obj, storedKj, chosen, liveNetKjPerCycle, "kJ", "power", out sortKey, out brief);
            else
            {
                obj["status"] = "no_batteries";
                sortKey = 99999f;
                brief = "power: no batteries";
            }

            var notes = new JArray();
            if (capacityKj <= 0f) notes.Add("No storage batteries on this world (PowerTransformers excluded).");
            if (!singleWorld && dailyMadeUsed.HasEnoughHistory)
                notes.Add("Daily made/used/wasted kJ from ReportManager is colony-wide.");
            if (notes.Count > 0) obj["notes"] = notes;

            return obj;
        }

        // --- Any Material by Name Runway ---
        private static JObject ComputeMaterialRunway(WorldContainer world, string query, out float sortKey, out string brief)
        {
            if (!TryResolveMaterialTag(query, out Tag tag, out Element elem))
            {
                sortKey = 999999f;
                brief = $"{query}: unknown material";
                return new JObject
                {
                    ["query"] = query,
                    ["status"] = "unknown_material",
                    ["notes"] = new JArray { $"No element or prefab matches '{query}'." },
                };
            }

            string name = TagName(tag);
            string unit = elem != null ? "kg" : "units";
            float invStock = world.worldInventory != null ? world.worldInventory.GetAmount(tag, includeRelatedWorlds: false) : 0f;
            float extraStock = 0f;
            if (elem != null && (elem.IsLiquid || elem.IsGas))
            {
                extraStock = SumWorldElementCellsAndPipes(world, elem.id)
                    + SumReservoirMass(world, e => e != null && e.id == elem.id);
            }
            float totalStock = invStock + extraStock;

            ResourceTracker rt = TrackerTool.Instance?.GetResourceStatistic(world.id, tag);
            RateStats stats = AnalyzeTrackerRate(rt, 1f);

            var obj = new JObject
            {
                ["id"] = tag.Name,
                ["name"] = name,
                ["unit"] = unit,
                ["stock_now"] = Num(totalStock, 1),
            };
            if (extraStock > 0f)
            {
                obj["inventory_stock"] = Num(invStock, 1);
                obj["world_and_pipes_stock"] = Num(extraStock, 1);
            }

            ApplyRateVerdict(obj, totalStock, stats, 0f, unit, name, out sortKey, out brief);

            if (elem != null && (elem.IsLiquid || elem.IsGas))
            {
                obj["notes"] = new JArray
                {
                    "ResourceTracker only tracks WorldInventory pickupables (bottles/canisters), not open world cells, reservoirs, or pipes."
                };
            }
            return obj;
        }

        // =====================================================================
        // Rate Analysis, Steadiness & One-Time Event Detection
        // =====================================================================

        private struct RateStats
        {
            public bool HasEnoughHistory;
            public string Source;
            public string ShortReason;
            public int Samples;
            public float SpanCycles;
            public float MadePerCycle;
            public float UsedPerCycle;
            public float RawNetPerCycle;
            public float SteadyNetPerCycle;
            public string Steadiness; // steady, variable, erratic, one_time_event, too_short
            public bool OneTimeEvent;
            public string OneTimeDetail;

            public static RateStats NoHistory(string reason) => new RateStats
            {
                HasEnoughHistory = false,
                ShortReason = reason,
                Steadiness = "too_short",
            };
        }

        private static RateStats AnalyzeDailyReport(List<ReportManager.DailyReport> reports, ReportManager.ReportType type, float scale)
        {
            if (reports.Count < 2)
                return RateStats.NoHistory($"only {reports.Count} completed cycle(s) in ReportManager (need >= 2)");

            var nets = new List<(int day, float net)>(reports.Count);
            float sumMade = 0f, sumUsed = 0f;
            for (int i = 0; i < reports.Count; i++)
            {
                ReportManager.DailyReport r = reports[i];
                float made = 0f, used = 0f, net = 0f;
                if (TryGetReportEntry(r, type, out var entry))
                {
                    made = entry.Positive * scale;
                    used = -entry.Negative * scale;
                    net = entry.Net * scale;
                }
                sumMade += made;
                sumUsed += used;
                nets.Add((r.day, net));
            }

            return BuildRateStatsFromBuckets(
                source: "daily_reports",
                samples: reports.Count,
                spanCycles: reports.Count,
                madePerCycle: sumMade / reports.Count,
                usedPerCycle: sumUsed / reports.Count,
                bucketRates: nets.Select(x => (label: $"cycle {x.day}", rate: x.net)).ToList());
        }

        private static RateStats AnalyzeTrackerRate(Tracker tracker, float scale)
        {
            if (tracker == null)
                return RateStats.NoHistory("tracker not available");

            FixedSizeLog<DataPoint> log = TrackerPoints(tracker);
            if (log == null || log.Count < 5)
                return RateStats.NoHistory($"only {(log == null ? 0 : log.Count)} tracker sample(s) (need >= 5)");

            int count = log.Count;
            float firstTime = log[count - 1].periodStart;
            float lastTime = log[0].periodEnd;
            float spanSec = lastTime - firstTime;
            float spanCycles = spanSec / SecondsPerCycle;

            if (spanCycles < 0.25f)
                return RateStats.NoHistory($"tracker history spans only {Math.Round(spanCycles, 2)} cycles (need >= 0.25)");

            // Split into 4..8 equal-count time buckets to measure rate steadiness and detect one-time jumps.
            int numBuckets = Math.Min(8, Math.Max(4, count / 4));
            var buckets = new List<(string label, float rate)>(numBuckets);
            float totalMade = 0f, totalUsed = 0f;

            for (int b = 0; b < numBuckets; b++)
            {
                int i0 = (int)Math.Floor((double)b * (count - 1) / numBuckets);
                int i1 = (int)Math.Floor((double)(b + 1) * (count - 1) / numBuckets);
                if (i1 <= i0) continue;

                // FixedSizeLog: index count-1 is oldest, index 0 is newest.
                DataPoint p0 = log[count - 1 - i0];
                DataPoint p1 = log[count - 1 - i1];
                float dtCycles = (p1.periodEnd - p0.periodEnd) / SecondsPerCycle;
                if (dtCycles <= 0.001f) continue;

                float dv = (p1.periodValue - p0.periodValue) * scale;
                float rate = dv / dtCycles;
                if (dv > 0f) totalMade += dv;
                else totalUsed += -dv;

                float cycLabel = (p1.periodEnd / SecondsPerCycle) + 1f;
                buckets.Add(($"cycle {Math.Round(cycLabel, 1)}", rate));
            }

            if (buckets.Count < 2)
                return RateStats.NoHistory("insufficient time buckets in tracker");

            return BuildRateStatsFromBuckets(
                source: tracker.GetType().Name,
                samples: count,
                spanCycles: spanCycles,
                madePerCycle: totalMade / spanCycles,
                usedPerCycle: totalUsed / spanCycles,
                bucketRates: buckets);
        }

        private static RateStats BuildRateStatsFromBuckets(
            string source,
            int samples,
            float spanCycles,
            float madePerCycle,
            float usedPerCycle,
            List<(string label, float rate)> bucketRates)
        {
            int n = bucketRates.Count;
            float mean = 0f;
            float sumAbs = 0f;
            for (int i = 0; i < n; i++)
            {
                mean += bucketRates[i].rate;
                sumAbs += Math.Abs(bucketRates[i].rate);
            }
            mean /= n;

            float[] sorted = bucketRates.Select(b => b.rate).OrderBy(v => v).ToArray();
            float median = Median(sorted);

            float[] absDevs = sorted.Select(v => Math.Abs(v - median)).OrderBy(v => v).ToArray();
            float mad = Median(absDevs);

            // Check for a dominant one-time event (e.g. a large build or sweep):
            // A single bucket whose deviation from median is > 3 * max(MAD, 0.05*|median|)
            // AND contributes > 50% of total absolute rate change (when n >= 3).
            bool oneTime = false;
            int outlierIdx = -1;
            float maxDev = 0f;
            for (int i = 0; i < n; i++)
            {
                float dev = Math.Abs(bucketRates[i].rate - median);
                if (dev > maxDev)
                {
                    maxDev = dev;
                    outlierIdx = i;
                }
            }

            float steadyRate = mean;
            string oneTimeDetail = null;
            if (n >= 3 && outlierIdx >= 0 && sumAbs > 1e-4f)
            {
                float outlierRate = bucketRates[outlierIdx].rate;
                float share = Math.Abs(outlierRate) / sumAbs;
                float threshold = Math.Max(mad * 3.5f, Math.Abs(median) * 2.5f + 1e-3f);
                if (maxDev > threshold && share > 0.5f)
                {
                    oneTime = true;
                    float trimmedSum = 0f;
                    for (int i = 0; i < n; i++)
                        if (i != outlierIdx) trimmedSum += bucketRates[i].rate;
                    steadyRate = trimmedSum / (n - 1);
                    oneTimeDetail = $"{bucketRates[outlierIdx].label} had {Math.Round(outlierRate, 1)}/cycle vs median {Math.Round(median, 1)}/cycle";
                }
            }

            // Compute steadiness classification.
            string steadiness;
            if (oneTime)
            {
                steadiness = "one_time_event";
            }
            else if (n < 3)
            {
                steadiness = "variable";
            }
            else
            {
                float variance = 0f;
                int posCount = 0, negCount = 0;
                for (int i = 0; i < n; i++)
                {
                    float d = bucketRates[i].rate - mean;
                    variance += d * d;
                    if (bucketRates[i].rate > 1e-3f) posCount++;
                    else if (bucketRates[i].rate < -1e-3f) negCount++;
                }
                float std = (float)Math.Sqrt(variance / n);
                float denom = Math.Max(Math.Abs(mean), 1e-3f);
                float cv = std / denom;

                if (Math.Abs(mean) < 1e-3f && std < 1e-3f) steadiness = "steady";
                else if (posCount > 0 && negCount > 0 && cv > 0.6f) steadiness = "erratic";
                else if (cv <= 0.25f) steadiness = "steady";
                else if (cv <= 0.60f) steadiness = "variable";
                else steadiness = "erratic";
            }

            return new RateStats
            {
                HasEnoughHistory = true,
                Source = source,
                Samples = samples,
                SpanCycles = spanCycles,
                MadePerCycle = madePerCycle,
                UsedPerCycle = usedPerCycle,
                RawNetPerCycle = mean,
                SteadyNetPerCycle = steadyRate,
                Steadiness = steadiness,
                OneTimeEvent = oneTime,
                OneTimeDetail = oneTimeDetail,
            };
        }

        private static void ApplyRateVerdict(
            JObject into,
            float stockNow,
            RateStats stats,
            float fallbackLiveNet,
            string unit,
            string label,
            out float sortKey,
            out string brief)
        {
            if (stockNow <= 0f)
            {
                into["status"] = "depleted";
                into["cycles_left"] = 0L;
                into["steadiness"] = stats.Steadiness ?? "too_short";
                sortKey = 0f;
                brief = $"{label}: DEPLETED (0 {unit})";
                return;
            }

            if (!stats.HasEnoughHistory)
            {
                into["status"] = "too_short";
                into["steadiness"] = "too_short";
                into["history_note"] = stats.ShortReason;
                if (fallbackLiveNet < -1e-3f)
                {
                    float estCycles = stockNow / (-fallbackLiveNet);
                    into["estimated_cycles_left_from_live"] = Num(estCycles, 1);
                    sortKey = estCycles + 1000f; // After confirmed depletion risks
                    brief = $"{label}: history too short (est {Math.Round(estCycles, 1)} cycles from live rate)";
                }
                else if (fallbackLiveNet > 1e-3f)
                {
                    sortKey = 50000f;
                    brief = $"{label}: history too short (live est +{Math.Round(fallbackLiveNet, 1)} {unit}/cyc)";
                }
                else
                {
                    sortKey = 60000f;
                    brief = $"{label}: {Math.Round(stockNow, 1)} {unit}, use unknown";
                }
                return;
            }

            into["rate_source"] = stats.Source;
            into["history_span_cycles"] = Num(stats.SpanCycles, 2);
            into["net_per_cycle"] = Num(stats.RawNetPerCycle, 1);
            into["steadiness"] = stats.Steadiness;

            float effectiveNet = stats.OneTimeEvent ? stats.SteadyNetPerCycle : stats.RawNetPerCycle;
            if (stats.OneTimeEvent)
            {
                into["one_time_event"] = true;
                into["one_time_detail"] = stats.OneTimeDetail;
                into["steady_net_per_cycle"] = Num(stats.SteadyNetPerCycle, 1);
            }

            const float eps = 0.05f;
            if (stats.OneTimeEvent && effectiveNet >= -eps && stats.RawNetPerCycle < -eps)
            {
                float rawCyclesLeft = stockNow / (-stats.RawNetPerCycle);
                into["status"] = "unclear";
                into["raw_cycles_left"] = Num(rawCyclesLeft, 1);
                sortKey = rawCyclesLeft;
                brief = $"{label}: unclear, {Math.Round(rawCyclesLeft, 1)} cycles left at the measured {Math.Round(stats.RawNetPerCycle, 1)} {unit}/cyc, but {Math.Round(effectiveNet, 1)} without one unusual cycle";
            }
            else if (effectiveNet > eps)
            {
                into["status"] = "growing";
                sortKey = 100000f;
                brief = $"{label}: growing (+{Math.Round(effectiveNet, 1)} {unit}/cyc, {stats.Steadiness})";
            }
            else if (effectiveNet >= -eps)
            {
                into["status"] = "stable";
                sortKey = 90000f;
                brief = $"{label}: stable (~0 {unit}/cyc, {stats.Steadiness})";
            }
            else
            {
                float cyclesLeft = stockNow / (-effectiveNet);
                into["status"] = "falling";
                into["cycles_left"] = Num(cyclesLeft, 1);
                if (stats.OneTimeEvent && stats.RawNetPerCycle < -eps)
                    into["raw_cycles_left"] = Num(stockNow / (-stats.RawNetPerCycle), 1);
                sortKey = cyclesLeft;
                string tag = stats.OneTimeEvent ? "steady rate, one-time spike excluded" : stats.Steadiness;
                brief = $"{label}: {Math.Round(cyclesLeft, 1)} cycles left ({Math.Round(effectiveNet, 1)} {unit}/cyc, {tag})";
            }
        }

        // =====================================================================
        // Helpers
        // =====================================================================

        private static List<ReportManager.DailyReport> GetRecentCompletedReports(int maxCycles)
        {
            var list = new List<ReportManager.DailyReport>();
            ReportManager rm = ReportManager.Instance;
            if (rm == null || rm.reports == null || rm.reports.Count == 0) return list;
            int start = Math.Max(0, rm.reports.Count - maxCycles);
            for (int i = start; i < rm.reports.Count; i++) list.Add(rm.reports[i]);
            return list;
        }

        private static int CountWorldsWithDupes()
        {
            int count = 0;
            List<WorldContainer> known = KnownWorlds();
            for (int i = 0; i < known.Count; i++)
                if (Components.LiveMinionIdentities.GetWorldItems(known[i].id).Count > 0) count++;
            return count;
        }

        private static float Median(float[] sorted)
        {
            if (sorted.Length == 0) return 0f;
            int mid = sorted.Length / 2;
            return (sorted.Length % 2 == 1) ? sorted[mid] : 0.5f * (sorted[mid - 1] + sorted[mid]);
        }

        private static List<string> ParseCommaList(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(raw)) return list;
            string[] parts = raw.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string s = parts[i].Trim();
                if (s.Length > 0) list.Add(s);
            }
            return list;
        }

        private static bool TryResolveMaterialTag(string query, out Tag tag, out Element element)
        {
            tag = Tag.Invalid;
            element = null;
            if (string.IsNullOrEmpty(query)) return false;

            // 1. Exact element id or proper name match.
            List<Element> elems = ElementLoader.elements;
            if (elems != null)
            {
                Element partial = null;
                for (int i = 0; i < elems.Count; i++)
                {
                    Element e = elems[i];
                    if (e == null) continue;
                    string id = e.tag.Name;
                    string name = TagName(e.tag);
                    if (string.Equals(id, query, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, query, StringComparison.OrdinalIgnoreCase))
                    {
                        tag = e.tag;
                        element = e;
                        return true;
                    }
                    if (partial == null && (Has(id, query) || Has(name, query)))
                        partial = e;
                }
                if (partial != null)
                {
                    tag = partial.tag;
                    element = partial;
                    return true;
                }
            }

            // 2. Try prefab / food id.
            Tag direct = new Tag(query);
            if (Assets.TryGetPrefab(direct) != null)
            {
                tag = direct;
                return true;
            }
            return false;
        }

        private static float SumWorldInventoryBreathableGas(WorldContainer world)
        {
            if (world.worldInventory == null) return 0f;
            float sum = 0f;
            foreach (KeyValuePair<Tag, float> kv in world.worldInventory.GetAccessibleAmounts())
            {
                if (kv.Value <= 0f) continue;
                Element e = ElementLoader.GetElement(kv.Key);
                if (e != null && e.IsGas && e.HasTag(GameTags.Breathable)) sum += kv.Value;
            }
            return sum;
        }

        private static float SumReservoirMass(WorldContainer world, Func<Element, bool> match)
        {
            float sum = 0f;
            var buildings = Components.BuildingCompletes.Items;
            for (int i = 0; i < buildings.Count; i++)
            {
                BuildingComplete b = buildings[i];
                if (b == null || b.GetMyWorldId() != world.id) continue;
                if (!b.TryGetComponent(out Reservoir _)) continue;
                if (!b.TryGetComponent(out Storage storage) || storage.items == null) continue;
                for (int j = 0; j < storage.items.Count; j++)
                {
                    GameObject item = storage.items[j];
                    if (item == null || !item.TryGetComponent(out PrimaryElement pe)) continue;
                    if (match(pe.Element)) sum += pe.Mass;
                }
            }
            return sum;
        }

        private static float SumWorldElementCellsAndPipes(WorldContainer world, SimHashes elementId)
        {
            float sum = 0f;
            Element elem = ElementLoader.FindElementByHash(elementId);
            ConduitFlow flow = elem != null && elem.IsGas ? Game.Instance.gasConduitFlow
                : (elem != null && elem.IsLiquid ? Game.Instance.liquidConduitFlow : null);

            int minX = world.WorldOffset.x;
            int maxX = minX + world.Width;
            int minY = world.WorldOffset.y;
            int maxY = minY + world.Height - world.HiddenYOffset;

            for (int y = minY; y < maxY; y++)
            {
                for (int x = minX; x < maxX; x++)
                {
                    int cell = Grid.XYToCell(x, y);
                    if (!Grid.IsValidCell(cell) || Grid.WorldIdx[cell] != world.id || !Grid.IsVisible(cell)) continue;
                    if (Grid.Element[cell].id == elementId) sum += Grid.Mass[cell];
                    if (flow != null)
                    {
                        ConduitFlow.ConduitContents contents = flow.GetContents(cell);
                        if (contents.mass > 0f && contents.element == elementId) sum += contents.mass;
                    }
                }
            }
            return sum;
        }

        private static void EstimateOperationalElementRate(
            WorldContainer world,
            SimHashes elementId,
            out float madePerCycle,
            out float usedPerCycle,
            out int analyzedGeysers,
            out int unanalyzedGeysers)
        {
            madePerCycle = 0f;
            usedPerCycle = 0f;
            analyzedGeysers = 0;
            unanalyzedGeysers = 0;

            Tag targetTag = elementId.CreateTag();
            var buildings = Components.BuildingCompletes.Items;
            for (int i = 0; i < buildings.Count; i++)
            {
                BuildingComplete b = buildings[i];
                if (b == null || b.GetMyWorldId() != world.id) continue;
                if (!b.TryGetComponent(out Operational op) || !op.IsActive) continue;
                if (!b.TryGetComponent(out ElementConverter conv)) continue;

                if (conv.consumedElements != null)
                {
                    for (int c = 0; c < conv.consumedElements.Length; c++)
                    {
                        ElementConverter.ConsumedElement ce = conv.consumedElements[c];
                        if (ce.IsActive && ce.Tag == targetTag)
                            usedPerCycle += ce.MassConsumptionRate * SecondsPerCycle;
                    }
                }
                if (conv.outputElements != null)
                {
                    for (int o = 0; o < conv.outputElements.Length; o++)
                    {
                        ElementConverter.OutputElement oe = conv.outputElements[o];
                        if (oe.IsActive && oe.elementHash == elementId)
                            madePerCycle += oe.massGenerationRate * SecondsPerCycle;
                    }
                }
            }

            foreach (Geyser geyser in Components.Geysers.GetItems(world.id))
            {
                if (geyser == null || geyser.configuration == null) continue;
                int cell = Grid.PosToCell(geyser);
                if (!Grid.IsVisible(cell)) continue;
                if (geyser.configuration.GetElement() != elementId) continue;

                bool analyzed = geyser.TryGetComponent(out Studyable studyable) && studyable.Studied;
                if (analyzed)
                {
                    analyzedGeysers++;
                    madePerCycle += geyser.configuration.GetAverageEmission() * SecondsPerCycle;
                }
                else
                {
                    unanalyzedGeysers++;
                }
            }
        }
    }
}
