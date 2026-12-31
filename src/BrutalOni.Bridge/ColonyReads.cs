using System;
using System.Collections.Generic;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private static readonly AccessTools.FieldRef<ColonyDiagnosticUtility, Dictionary<int, List<ColonyDiagnostic>>> DiagnosticsByWorld =
            AccessTools.FieldRefAccess<ColonyDiagnosticUtility, Dictionary<int, List<ColonyDiagnostic>>>("worldDiagnostics");
        private static readonly AccessTools.FieldRef<NotificationManager, List<Notification>> ShownNotifications =
            AccessTools.FieldRefAccess<NotificationManager, List<Notification>>("notifications");
        private static readonly AccessTools.FieldRef<WorldInventory, Dictionary<Tag, HashSet<Pickupable>>> StockByTag =
            AccessTools.FieldRefAccess<WorldInventory, Dictionary<Tag, HashSet<Pickupable>>>("Inventory");

        private static JToken Overview(JObject args)
        {
            Db db = Db.Get();
            List<WorldContainer> known = KnownWorlds();
            var rationTracker = WorldResourceAmountTracker<RationTracker>.Get();

            float totalFoodKcal = 0f;
            float breathWeightedSum = 0f;
            int breathDupeCount = 0;
            var worldSummaries = new JArray();
            var worldAlerts = new JArray();
            var diagnostics = new JArray();

            for (int i = 0; i < known.Count; i++)
            {
                WorldContainer world = known[i];
                int worldDupes = Components.LiveMinionIdentities.GetWorldItems(world.id).Count;
                float foodKcal = rationTracker.CountAmount(null, world.worldInventory) / 1000f;
                totalFoodKcal += foodKcal;

                bool red = world.IsRedAlert();
                bool yellow = world.IsYellowAlert();
                JArray worldProblems = Problems(world);
                string name = WorldName(world);

                if (red || yellow)
                    worldAlerts.Add(new JObject { ["world"] = world.id, ["name"] = name, ["alert"] = red ? "red" : "yellow" });
                for (int p = 0; p < worldProblems.Count; p++)
                {
                    var prob = (JObject)worldProblems[p];
                    diagnostics.Add(new JObject { ["world"] = name, ["what"] = prob["what"], ["level"] = prob["level"], ["detail"] = prob["detail"] });
                }

                if (worldDupes > 0 && TrackerTool.Instance != null)
                {
                    WorldTracker breathTracker = TrackerTool.Instance.GetWorldTracker<BreathabilityTracker>(world.id);
                    if (breathTracker != null && breathTracker.GetDataTimeLength() > 0f)
                    {
                        breathWeightedSum += breathTracker.GetAverageValue(150f) * worldDupes;
                        breathDupeCount += worldDupes;
                    }
                }

                // Skip empty parked rocket interiors unless they have dupes or alerts/problems.
                if (world.IsModuleInterior && worldDupes == 0 && !red && !yellow && worldProblems.Count == 0) continue;

                var wObj = new JObject { ["id"] = world.id, ["name"] = name, ["dupes"] = worldDupes, ["food_kcal"] = Num(foodKcal, 0) };
                if (red) wObj["red_alert"] = true;
                if (yellow) wObj["yellow_alert"] = true;
                if (worldProblems.Count > 0) wObj["problems"] = worldProblems.Count;
                worldSummaries.Add(wObj);
            }

            // Single pass over all live Duplicants: find danger + idle count + eating dupe count.
            var dupesInDanger = new JArray();
            int totalDupes = 0, idleDupes = 0, eatingDupes = 0;
            var liveDupes = Components.LiveMinionIdentities.Items;
            for (int i = 0; i < liveDupes.Count; i++)
            {
                MinionIdentity dupe = liveDupes[i];
                if (dupe == null) continue;
                totalDupes++;
                var why = new JArray();

                Klei.AI.AmountInstance hp = db.Amounts.HitPoints.Lookup(dupe);
                if (hp != null && hp.GetMax() > 0f && hp.value / hp.GetMax() < 0.6f)
                    why.Add($"hp {Math.Round(hp.value / hp.GetMax() * 100f)}%");

                Klei.AI.AmountInstance stress = db.Amounts.Stress.Lookup(dupe);
                if (stress != null && stress.GetMax() > 0f && stress.value / stress.GetMax() >= 0.6f)
                    why.Add($"stress {Math.Round(stress.value / stress.GetMax() * 100f)}%");

                Klei.AI.AmountInstance breath = db.Amounts.Breath.Lookup(dupe);
                if (breath != null && breath.GetMax() > 0f && breath.value / breath.GetMax() < 0.5f)
                    why.Add($"breath {Math.Round(breath.value / breath.GetMax() * 100f)}%");

                Klei.AI.AmountInstance cal = db.Amounts.Calories.Lookup(dupe);
                if (cal != null)
                {
                    eatingDupes++;
                    if (cal.value < 1000000f) why.Add($"hungry ({Math.Round(cal.value / 1000f)} kcal left)");
                }

                Klei.AI.AmountInstance rad = db.Amounts.RadiationBalance.Lookup(dupe);
                if (rad != null && rad.value >= 100f)
                    why.Add($"radiation {Math.Round(rad.value)}");

                Klei.AI.AmountInstance bionicO2 = db.Amounts.BionicOxygenTank.Lookup(dupe);
                if (bionicO2 != null && bionicO2.GetMax() > 0f && bionicO2.value / bionicO2.GetMax() < 0.25f)
                    why.Add($"bionic O2 {Math.Round(bionicO2.value / bionicO2.GetMax() * 100f)}%");

                Klei.AI.AmountInstance bionicBat = db.Amounts.BionicInternalBattery.Lookup(dupe);
                if (bionicBat != null && bionicBat.GetMax() > 0f && bionicBat.value / bionicBat.GetMax() < 0.2f)
                    why.Add($"bionic battery {Math.Round(bionicBat.value / bionicBat.GetMax() * 100f)}%");

                StatusItemGroup group = dupe.TryGetComponent(out KSelectable selectable) ? selectable.GetStatusItemGroup() : null;
                if (group != null)
                {
                    foreach (StatusItemGroup.Entry entry in group)
                        if (entry.item.notificationType == NotificationType.DuplicantThreatening)
                            why.Add(Clean(entry.GetName()));
                }

                Chore chore = dupe.GetComponent<ChoreDriver>().GetCurrentChore();
                if (chore != null && chore.choreType == db.ChoreTypes.Idle)
                    idleDupes++;

                if (why.Count > 0)
                {
                    var dObj = new JObject { ["name"] = Clean(dupe.GetProperName()), ["why"] = why };
                    WorldContainer w = dupe.GetMyWorld();
                    if (w != null)
                    {
                        dObj["world"] = WorldName(w);
                        PutPosition(dObj, w, Grid.PosToCell(dupe));
                    }
                    dupesInDanger.Add(dObj);
                }
            }

            // Food & oxygen trends from ReportManager (read-only over reportEntries, never mutating).
            var food = new JObject { ["kcal"] = Num(totalFoodKcal, 0) };
            if (eatingDupes > 0)
            {
                float burnPerCycle = eatingDupes * 1000f * MinionIdentity.GetCalorieBurnMultiplier();
                if (burnPerCycle > 0f)
                {
                    float left = totalFoodKcal / burnPerCycle;
                    food["cycles_left"] = Num(left, left >= 10f ? 0 : 1);
                }
            }
            var oxygen = new JObject();
            if (breathDupeCount > 0) oxygen["breathability_pct"] = Num(breathWeightedSum / breathDupeCount, 0);

            if (ReportManager.Instance != null)
            {
                ReportManager.DailyReport today = ReportManager.Instance.TodaysReport;
                ReportManager.DailyReport yesterday = ReportManager.Instance.YesterdaysReport;
                if (TryGetReportEntry(today, ReportManager.ReportType.CaloriesCreated, out ReportManager.ReportEntry calToday))
                    food["today_net"] = Num(calToday.Net / 1000f, 0);
                if (TryGetReportEntry(yesterday, ReportManager.ReportType.CaloriesCreated, out ReportManager.ReportEntry calYesterday))
                    food["yesterday_net"] = Num(calYesterday.Net / 1000f, 0);
                if (TryGetReportEntry(today, ReportManager.ReportType.OxygenCreated, out ReportManager.ReportEntry o2Today))
                    oxygen["today_net_kg"] = Num(o2Today.Net, Math.Abs(o2Today.Net) >= 10f ? 0 : 1);
                if (TryGetReportEntry(yesterday, ReportManager.ReportType.OxygenCreated, out ReportManager.ReportEntry o2Yesterday))
                    oxygen["yesterday_net_kg"] = Num(o2Yesterday.Net, Math.Abs(o2Yesterday.Net) >= 10f ? 0 : 1);
            }

            // Active problem notifications (excluding Tutorial & informational Messages).
            List<AlertGroup> allAlerts = CollectNotifications(problemsOnly: true);
            var alertSummaries = new JArray();
            int shownAlerts = Math.Min(allAlerts.Count, 10);
            for (int i = 0; i < shownAlerts; i++)
            {
                AlertGroup a = allAlerts[i];
                var aObj = new JObject { ["title"] = a.Title, ["type"] = a.Type.ToString() };
                if (a.Count > 1) aObj["count"] = a.Count;
                alertSummaries.Add(aObj);
            }

            // Rockets overview.
            (int rocketTotal, int rocketInFlight, JArray rocketProblems) = RocketOverview();

            // Prioritized attention sections (keyed object so each section renders and diffs independently).
            var attention = new JObject();
            if (dupesInDanger.Count > 0) attention["dupes_in_danger"] = dupesInDanger;
            if (worldAlerts.Count > 0) attention["world_alerts"] = worldAlerts;
            if (diagnostics.Count > 0) attention["diagnostics"] = diagnostics;
            if (alertSummaries.Count > 0) attention["notifications"] = alertSummaries;
            if (allAlerts.Count > shownAlerts) attention["more_notifications"] = allAlerts.Count - shownAlerts;
            if (rocketProblems.Count > 0) attention["rockets"] = rocketProblems;

            // Research one-liner.
            string researchLine = ResearchOneLiner();

            var result = new JObject
            {
                ["colony"] = SaveGame.Instance.BaseName,
                ["cycle"] = GameClock.Instance.GetCycle() + 1,
                ["cycle_pct"] = Num(GameClock.Instance.GetCurrentCycleAsPercentage() * 100f, 0),
                ["paused"] = SpeedControlScreen.Instance.IsPaused,
                ["dupes"] = totalDupes,
            };
            if (idleDupes > 0) result["idle_dupes"] = idleDupes;
            result["research"] = researchLine;
            result["food"] = food;
            if (oxygen.Count > 0) result["oxygen"] = oxygen;
            if (rocketTotal > 0) result["rockets"] = new JObject { ["total"] = rocketTotal, ["in_flight"] = rocketInFlight };
            result["worlds"] = worldSummaries;
            if (attention.Count > 0) result["attention"] = attention;
            return result;
        }

        private static bool TryGetReportEntry(ReportManager.DailyReport report, ReportManager.ReportType type, out ReportManager.ReportEntry found)
        {
            found = null;
            if (report == null || report.reportEntries == null) return false;
            for (int i = 0; i < report.reportEntries.Count; i++)
            {
                ReportManager.ReportEntry entry = report.reportEntries[i];
                if (entry.reportType == type) { found = entry; return true; }
            }
            return false;
        }

        private static string ResearchOneLiner()
        {
            Research research = Research.Instance;
            if (research == null) return "none";
            TechInstance active = research.GetActiveResearch();
            if (active != null) return $"{Clean(active.tech.Name)} ({Math.Round(active.GetTotalPercentageComplete() * 100f)}%)";
            List<Tech> all = Db.Get().Techs.resources;
            int done = 0;
            for (int i = 0; i < all.Count; i++) if (all[i].IsComplete()) done++;
            return done >= all.Count ? "all_complete" : $"none ({done}/{all.Count})";
        }

        private static bool SameWordsAsId(string id, string name) =>
            name == null || string.Equals(id, name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);

        private static string ShortTrait(string traitId)
        {
            if (string.IsNullOrEmpty(traitId)) return traitId;
            int slash = traitId.LastIndexOf('/');
            return slash >= 0 ? traitId.Substring(slash + 1) : traitId;
        }

        private static JToken Worlds(JObject args)
        {
            var result = new JArray();
            var rationTracker = WorldResourceAmountTracker<RationTracker>.Get();
            List<WorldContainer> worlds = WantedWorlds(args);
            for (int i = 0; i < worlds.Count; i++)
            {
                WorldContainer world = worlds[i];
                float batteryJoules = 0f;
                List<Battery> batteries = Components.Batteries.GetWorldItems(world.id);
                for (int b = 0; b < batteries.Count; b++)
                    if (IsStorage(batteries[b])) batteryJoules += batteries[b].JoulesAvailable;

                var item = new JObject
                {
                    ["id"] = world.id,
                    ["name"] = WorldName(world),
                    ["kind"] = world.IsModuleInterior ? "rocket" : "planetoid",
                    ["size"] = $"{world.Width}x{world.Height - world.HiddenYOffset}",
                    ["visited"] = world.IsDupeVisited,
                    ["dupes"] = Components.LiveMinionIdentities.GetWorldItems(world.id).Count,
                    ["food_kcal"] = Num(rationTracker.CountAmount(null, world.worldInventory) / 1000f, 0),
                    ["battery_kj"] = Num(batteryJoules / 1000f, 0),
                };
                if (world.IsStartWorld) item["start"] = true;
                if (world.IsRedAlert()) item["red_alert"] = true;
                if (world.IsYellowAlert()) item["yellow_alert"] = true;
                JArray problems = Problems(world);
                if (problems.Count > 0) item["problems"] = problems;

                if (world.IsModuleInterior) item["inside_world"] = world.ParentWorldId;
                else
                {
                    item["sun_lux"] = Num(world.currentSunlightIntensity, 0);
                    item["rad"] = world.cosmicRadiation;
                    if (world.IsSurfaceRevealed && world.WorldTraitIds != null && world.WorldTraitIds.Count > 0)
                    {
                        var traits = new JArray();
                        for (int t = 0; t < world.WorldTraitIds.Count; t++) traits.Add(ShortTrait(world.WorldTraitIds[t]));
                        item["traits"] = traits;
                    }
                }
                result.Add(item);
            }
            return result;
        }

        /// <summary>The colony diagnostics the game shows in its side panel, when they are worse than normal.</summary>
        private static JArray Problems(WorldContainer world)
        {
            var problems = new JArray();
            ColonyDiagnosticUtility utility = ColonyDiagnosticUtility.Instance;
            if (utility == null || !DiagnosticsByWorld(utility).TryGetValue(world.id, out List<ColonyDiagnostic> diagnostics)) return problems;
            for (int i = 0; i < diagnostics.Count; i++)
            {
                ColonyDiagnostic diagnostic = diagnostics[i];
                ColonyDiagnostic.DiagnosticResult.Opinion opinion = diagnostic.LatestResult.opinion;
                if (opinion < ColonyDiagnostic.DiagnosticResult.Opinion.DuplicantThreatening
                    || opinion > ColonyDiagnostic.DiagnosticResult.Opinion.Concern
                    || utility.IsDiagnosticTutorialDisabled(diagnostic.id)) continue;
                string detail = Clean(diagnostic.LatestResult.Message)?.TrimStart('•', ' ');
                problems.Add(new JObject { ["what"] = Clean(diagnostic.name), ["level"] = opinion.ToString(), ["detail"] = detail });
            }
            return problems;
        }

        private static JToken Resources(JObject args)
        {
            string query = Text(args, "query");
            bool worldSpecified = Text(args, "world") != null;
            int limit = Int(args, "limit", query == null ? 30 : 500, 1, 500);
            var worldEntries = new JArray();
            var emptyWorlds = new JArray();
            List<WorldContainer> worlds = WantedWorlds(args);

            for (int w = 0; w < worlds.Count; w++)
            {
                WorldContainer world = worlds[w];
                var rows = new List<(JObject row, float amount)>();
                // The same dictionary also totals whole categories; keep only real materials and items.
                foreach (KeyValuePair<Tag, float> pair in world.worldInventory.GetAccessibleAmounts())
                {
                    if (pair.Value <= 0f) continue;
                    Element element = ElementLoader.GetElement(pair.Key);
                    if (element == null && Assets.TryGetPrefab(pair.Key) == null) continue;
                    string id = pair.Key.Name;
                    string name = TagName(pair.Key);
                    string category = element != null ? TagName(element.GetMaterialCategoryTag()) : "Item";
                    if (query != null && !Has(name, query) && !Has(id, query) && !Has(category, query)) continue;
                    var row = new JObject { ["id"] = id };
                    if (!SameWordsAsId(id, name)) row["name"] = name;
                    if (element != null)
                    {
                        row["category"] = category;
                        row["kg"] = Num(pair.Value, pair.Value >= 100f ? 0 : 1);
                    }
                    else
                    {
                        row["units"] = Num(pair.Value);
                    }
                    rows.Add((row, pair.Value));
                }

                bool stillCounting = !world.worldInventory.HasValidCount && StockByTag(world.worldInventory).Count > 0;
                if (!worldSpecified && rows.Count == 0 && !stillCounting)
                {
                    emptyWorlds.Add(WorldName(world));
                    continue;
                }

                rows.Sort((a, b) => b.amount.CompareTo(a.amount));
                int shown = Math.Min(limit, rows.Count);
                var items = new JArray();
                for (int i = 0; i < shown; i++) items.Add(rows[i].row);

                var entry = new JObject { ["world"] = world.id, ["name"] = WorldName(world) };
                if (stillCounting) entry["still_counting"] = true;
                if (rows.Count > shown)
                {
                    entry["total"] = rows.Count;
                    entry["shown"] = shown;
                    entry["truncated_note"] = "pass query or higher limit";
                }
                entry["resources"] = items;
                worldEntries.Add(entry);
            }

            var result = new JObject { ["worlds"] = worldEntries };
            if (emptyWorlds.Count > 0) result["empty_worlds"] = emptyWorlds;
            return result;
        }

        private static JToken Dupes(JObject args)
        {
            WorldContainer only = FindWorld(args);
            string query = Text(args, "query");
            bool full = query != null || Flag(args, "detail");
            Db db = Db.Get();
            var dupes = new JArray();
            var live = Components.LiveMinionIdentities.Items;
            string singleWorld = null;
            bool multipleWorlds = false;
            bool anyNormalOmitted = false;

            for (int i = 0; i < live.Count; i++)
            {
                MinionIdentity dupe = live[i];
                if (dupe == null) continue;
                WorldContainer world = dupe.GetMyWorld();
                string name = Clean(dupe.GetProperName());
                if (only != null && world != only || query != null && !Has(name, query)) continue;

                var item = new JObject { ["name"] = name };
                if (dupe.model.Name != "Minion")
                    item["model"] = dupe.model.Name == "BionicMinion" ? "Bionic" : dupe.model.Name;
                if (world != null)
                {
                    string wName = WorldName(world);
                    if (singleWorld == null) singleWorld = wName;
                    else if (!string.Equals(singleWorld, wName, StringComparison.Ordinal)) multipleWorlds = true;
                    item["world"] = wName;
                    PutPosition(item, world, Grid.PosToCell(dupe));
                }
                Chore chore = dupe.GetComponent<ChoreDriver>().GetCurrentChore();
                string doing = chore == null ? null : Clean(GameUtil.GetChoreName(chore, null));
                item["doing"] = doing;
                if (PutAmount(item, "hp_pct", db.Amounts.HitPoints, dupe, percent: true, omitIfValue: 100.0)) anyNormalOmitted = true;
                if (PutAmount(item, "stress_pct", db.Amounts.Stress, dupe, percent: true, omitIfValue: 0.0)) anyNormalOmitted = true;
                if (PutAmount(item, "breath_pct", db.Amounts.Breath, dupe, percent: true, omitIfValue: 100.0)) anyNormalOmitted = true;
                PutAmount(item, "stamina_pct", db.Amounts.Stamina, dupe, percent: true);
                PutAmount(item, "kcal", db.Amounts.Calories, dupe, percent: false, scale: 0.001f);
                PutAmount(item, "radiation", db.Amounts.RadiationBalance, dupe, percent: false, omitIfValue: 0.0);
                PutAmount(item, "bionic_o2_pct", db.Amounts.BionicOxygenTank, dupe, percent: true);
                PutAmount(item, "bionic_bat_pct", db.Amounts.BionicInternalBattery, dupe, percent: true);
                JToken morale = Num(db.Attributes.QualityOfLife.Lookup(dupe)?.GetTotalValue() ?? float.NaN, 0);
                JToken needed = Num(db.Attributes.QualityOfLifeExpectation.Lookup(dupe)?.GetTotalValue() ?? float.NaN, 0);
                if (morale.Type != JTokenType.Null && needed.Type != JTokenType.Null)
                    item["morale"] = $"{morale}/{needed}";
                else
                {
                    item["morale"] = morale;
                    item["morale_needed"] = needed;
                }

                MinionResume resume = dupe.GetComponent<MinionResume>();
                if (full)
                {
                    item["schedule"] = dupe.GetComponent<Schedulable>().GetSchedule()?.name;
                    var skills = new JArray();
                    foreach (KeyValuePair<string, bool> s in resume.MasteryBySkillID)
                        if (s.Value) skills.Add(Clean(db.Skills.TryGet(s.Key)?.Name ?? s.Key));
                    item["skills"] = skills;
                    if (resume.AvailableSkillpoints > 0) item["skill_pts"] = resume.AvailableSkillpoints;
                    item["status"] = StatusItems(dupe.gameObject);
                }
                else
                {
                    int skillCount = 0;
                    foreach (KeyValuePair<string, bool> s in resume.MasteryBySkillID)
                        if (s.Value) skillCount++;
                    item["skills"] = skillCount;
                    if (resume.AvailableSkillpoints > 0) item["skill_pts"] = resume.AvailableSkillpoints;
                    JArray problemStatus = ProblemStatusItems(dupe.gameObject, skipIdle: doing == "Idle");
                    if (problemStatus.Count > 0) item["status"] = problemStatus;
                }
                dupes.Add(item);
            }

            var result = new JObject();
            if (!multipleWorlds && singleWorld != null && dupes.Count > 1)
            {
                result["world"] = singleWorld;
                for (int i = 0; i < dupes.Count; i++) ((JObject)dupes[i]).Remove("world");
            }
            result["dupes"] = dupes;
            if (anyNormalOmitted) result["normal_omitted"] = "hp_pct=100, stress_pct=0, breath_pct=100";
            if (!full) result["omitted"] = "skills, schedule, routine status (use detail:true or query)";
            return result;
        }

        private static JArray ProblemStatusItems(GameObject go, bool skipIdle = false)
        {
            var names = new JArray();
            StatusItemGroup group = go.TryGetComponent(out KSelectable selectable) ? selectable.GetStatusItemGroup() : null;
            if (group == null) return names;
            foreach (StatusItemGroup.Entry entry in group)
            {
                if (!IsProblemStatus(entry.item.notificationType)) continue;
                string name = Clean(entry.GetName());
                if (skipIdle && name == "Idle") continue;
                names.Add(name);
            }
            return names;
        }

        /// <summary>Duplicants and Bionics have different amounts; one that does not apply is left out. Returns true if omitted as normal.</summary>
        private static bool PutAmount(JObject into, string key, Klei.AI.Amount amount, MinionIdentity dupe, bool percent, float scale = 1f, double? omitIfValue = null)
        {
            Klei.AI.AmountInstance instance = amount.Lookup(dupe);
            if (instance == null) return false;
            float val = percent ? instance.value / instance.GetMax() * 100f : instance.value * scale;
            if (omitIfValue.HasValue && Math.Round(val) == omitIfValue.Value) return true;
            into[key] = Num(val, 0);
            return false;
        }

        private sealed class AlertGroup
        {
            internal string Title;
            internal NotificationType Type;
            internal int Count;
            internal readonly List<string> About = new List<string>();
            internal readonly HashSet<string> SeenAbout = new HashSet<string>(StringComparer.Ordinal);
            internal Notification Located;
            internal int LocatedCell = int.MaxValue;
        }

        private static int AlertSeverityRank(NotificationType type) => type switch
        {
            NotificationType.DuplicantThreatening => 0,
            NotificationType.Bad => 1,
            NotificationType.BadMinor => 2,
            _ => 3,
        };

        private static List<AlertGroup> CollectNotifications(bool problemsOnly)
        {
            var groups = new List<AlertGroup>();
            if (NotificationManager.Instance == null) return groups;
            List<Notification> list = ShownNotifications(NotificationManager.Instance);
            var byKey = new Dictionary<(string title, NotificationType type), AlertGroup>();

            for (int i = 0; i < list.Count; i++)
            {
                Notification n = list[i];
                if (n.Type == NotificationType.Tutorial) continue;
                if (problemsOnly && !IsProblemStatus(n.Type)) continue;
                string title = Clean(n.titleText) ?? "";
                var key = (title, n.Type);
                if (!byKey.TryGetValue(key, out AlertGroup group))
                {
                    group = new AlertGroup { Title = title, Type = n.Type };
                    byKey[key] = group;
                    groups.Add(group);
                }
                group.Count++;
                if (group.About.Count < 10)
                {
                    string about = Clean(n.NotifierName)?.TrimStart('•', ' ');
                    if (!string.IsNullOrEmpty(about) && group.SeenAbout.Add(about)) group.About.Add(about);
                }
                // Colony-wide messages come from the Game object, which has no place in the world.
                // Pick deterministically by lowest valid cell so location does not jump between calls.
                Transform target = n.clickFocus != null
                    ? n.clickFocus
                    : (n.Notifier != null && n.Notifier.TryGetComponent(out KPrefabID _) ? n.Notifier.transform : null);
                if (target != null)
                {
                    int cell = Grid.PosToCell(target.position);
                    if (Grid.IsValidCell(cell) && cell < group.LocatedCell)
                    {
                        group.Located = n;
                        group.LocatedCell = cell;
                    }
                }
            }

            for (int i = 0; i < groups.Count; i++)
                groups[i].About.Sort(StringComparer.Ordinal);

            groups.Sort((a, b) =>
            {
                int cmp = AlertSeverityRank(a.Type).CompareTo(AlertSeverityRank(b.Type));
                return cmp != 0 ? cmp : b.Count.CompareTo(a.Count);
            });
            return groups;
        }

        private static JToken Alerts(JObject args)
        {
            List<AlertGroup> groups = CollectNotifications(problemsOnly: false);
            var notifications = new JArray();
            for (int i = 0; i < groups.Count; i++)
            {
                AlertGroup g = groups[i];
                var item = new JObject { ["title"] = g.Title, ["type"] = g.Type.ToString(), ["count"] = g.Count };
                if (g.About.Count > 0 && !(g.About.Count == 1 && g.About[0] == "Game"))
                    item["about"] = new JArray(g.About);
                if (g.Located != null)
                {
                    int cell = g.LocatedCell;
                    WorldContainer world = Grid.IsValidCell(cell) ? ClusterManager.Instance.GetWorld(Grid.WorldIdx[cell]) : null;
                    if (world != null)
                    {
                        item["world"] = WorldName(world);
                        PutPosition(item, world, cell);
                    }
                }
                notifications.Add(item);
            }

            var problems = new JArray();
            List<WorldContainer> known = KnownWorlds();
            for (int i = 0; i < known.Count; i++)
            {
                WorldContainer world = known[i];
                JArray found = Problems(world);
                string wName = WorldName(world);
                for (int p = 0; p < found.Count; p++)
                {
                    var prob = (JObject)found[p];
                    problems.Add(new JObject { ["world"] = wName, ["what"] = prob["what"], ["level"] = prob["level"], ["detail"] = prob["detail"] });
                }
            }

            var result = new JObject { ["notifications"] = notifications };
            if (problems.Count > 0) result["colony_problems"] = problems;
            return result;
        }

        private static JToken ResearchState(JObject args)
        {
            Research research = Research.Instance;
            JObject Describe(Tech tech)
            {
                string name = Clean(tech.Name);
                var item = new JObject { ["id"] = tech.Id };
                if (!SameWordsAsId(tech.Id, name)) item["name"] = name;
                item["tier"] = tech.tier;
                var cost = new JObject();
                foreach (KeyValuePair<string, float> c in tech.costsByResearchTypeID)
                    if (c.Value > 0f) cost[c.Key] = Num(c.Value, 0);
                item["cost"] = cost;
                TechInstance progress = research.Get(tech);
                float pct = progress == null ? 0f : progress.GetTotalPercentageComplete() * 100f;
                if (Math.Round(pct) > 0.0) item["percent"] = Num(pct, 0);
                var unlocks = new JArray();
                for (int u = 0; u < tech.unlockedItems.Count; u++) unlocks.Add(Clean(tech.unlockedItems[u].Name));
                item["unlocks"] = unlocks;
                return item;
            }

            List<Tech> all = Db.Get().Techs.resources;
            int completed = 0;
            var available = new JArray();
            for (int i = 0; i < all.Count; i++)
            {
                Tech t = all[i];
                if (t.IsComplete()) completed++;
                else if (t.ArePrerequisitesComplete()) available.Add(Describe(t));
            }

            TechInstance active = research.GetActiveResearch();
            var result = new JObject { ["done"] = $"{completed}/{all.Count}" };
            if (active != null) result["active"] = Describe(active.tech);
            result["available"] = available;
            var queue = new JArray();
            foreach (TechInstance q in research.GetResearchQueue()) queue.Add(q.tech.Id);
            if (queue.Count > 0) result["queue"] = queue;
            return result;
        }
    }
}
