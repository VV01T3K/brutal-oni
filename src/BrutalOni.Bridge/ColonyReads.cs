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
                if (chore != null && string.Equals(Clean(GameUtil.GetChoreName(chore, null)), "Idle", StringComparison.OrdinalIgnoreCase))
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
                if (burnPerCycle > 0f) food["cycles_left"] = Num(totalFoodKcal / burnPerCycle, 1);
            }
            var oxygen = new JObject();
            if (breathDupeCount > 0) oxygen["breathability_percent"] = Num(breathWeightedSum / breathDupeCount, 0);

            if (ReportManager.Instance != null)
            {
                ReportManager.DailyReport today = ReportManager.Instance.TodaysReport;
                ReportManager.DailyReport yesterday = ReportManager.Instance.YesterdaysReport;
                if (TryGetReportEntry(today, ReportManager.ReportType.CaloriesCreated, out ReportManager.ReportEntry calToday))
                    food["today_net_kcal"] = Num(calToday.Net / 1000f, 0);
                if (TryGetReportEntry(yesterday, ReportManager.ReportType.CaloriesCreated, out ReportManager.ReportEntry calYesterday))
                    food["yesterday_net_kcal"] = Num(calYesterday.Net / 1000f, 0);
                if (TryGetReportEntry(today, ReportManager.ReportType.OxygenCreated, out ReportManager.ReportEntry o2Today))
                    oxygen["today_net_kg"] = Num(o2Today.Net, 1);
                if (TryGetReportEntry(yesterday, ReportManager.ReportType.OxygenCreated, out ReportManager.ReportEntry o2Yesterday))
                    oxygen["yesterday_net_kg"] = Num(o2Yesterday.Net, 1);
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

            // Prioritized attention list.
            var attention = new JArray();
            if (dupesInDanger.Count > 0)
                attention.Add(new JObject { ["kind"] = "dupes_in_danger", ["detail_read"] = "dupes", ["items"] = dupesInDanger });
            if (worldAlerts.Count > 0)
                attention.Add(new JObject { ["kind"] = "world_alerts", ["detail_read"] = "worlds", ["items"] = worldAlerts });
            if (diagnostics.Count > 0 || alertSummaries.Count > 0)
            {
                var alertSection = new JObject { ["kind"] = "alerts", ["detail_read"] = "alerts" };
                if (diagnostics.Count > 0) alertSection["diagnostics"] = diagnostics;
                if (alertSummaries.Count > 0) alertSection["notifications"] = alertSummaries;
                if (allAlerts.Count > shownAlerts) alertSection["more_notifications"] = allAlerts.Count - shownAlerts;
                attention.Add(alertSection);
            }
            if (rocketProblems.Count > 0)
                attention.Add(new JObject { ["kind"] = "rockets", ["detail_read"] = "rockets", ["items"] = rocketProblems });

            // Research one-liner.
            string researchLine = ResearchOneLiner();

            var result = new JObject
            {
                ["colony"] = SaveGame.Instance.BaseName,
                ["cycle"] = GameClock.Instance.GetCycle() + 1,
                ["cycle_percent"] = Num(GameClock.Instance.GetCurrentCycleAsPercentage() * 100f, 0),
                ["paused"] = SpeedControlScreen.Instance.IsPaused,
                ["dupes"] = totalDupes,
            };
            if (idleDupes > 0) result["idle_dupes"] = idleDupes;
            result["research"] = researchLine;
            result["food"] = food;
            if (oxygen.Count > 0) result["oxygen"] = oxygen;
            if (rocketTotal > 0) result["rockets"] = new JObject { ["total"] = rocketTotal, ["in_flight"] = rocketInFlight };
            result["worlds"] = worldSummaries;
            result["attention"] = attention;
            result["for_detail"] = "Use dupes, alerts, worlds, resources, rockets, research, power, buildings, or area. Pass since:<rev> for changes only.";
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
                    ["kind"] = world.IsModuleInterior ? "rocket interior" : "planetoid",
                    ["width"] = world.Width,
                    ["height"] = world.Height - world.HiddenYOffset,
                    ["visited_by_dupes"] = world.IsDupeVisited,
                    ["dupes"] = Components.LiveMinionIdentities.GetWorldItems(world.id).Count,
                    ["food_kcal"] = Num(rationTracker.CountAmount(null, world.worldInventory) / 1000f, 0),
                    ["battery_kj"] = Num(batteryJoules / 1000f),
                };
                if (world.IsStartWorld) item["start_world"] = true;
                if (world.IsRedAlert()) item["red_alert"] = true;
                if (world.IsYellowAlert()) item["yellow_alert"] = true;
                JArray problems = Problems(world);
                if (problems.Count > 0) item["problems"] = problems;

                if (world.IsModuleInterior) item["inside_world"] = world.ParentWorldId;
                else
                {
                    item["sunlight_lux_now"] = Num(world.currentSunlightIntensity, 0);
                    item["cosmic_radiation"] = world.cosmicRadiation;
                    if (world.IsSurfaceRevealed && world.WorldTraitIds != null && world.WorldTraitIds.Count > 0)
                        item["traits"] = new JArray(world.WorldTraitIds);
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
                problems.Add(new JObject { ["what"] = Clean(diagnostic.name), ["level"] = opinion.ToString(), ["detail"] = Clean(diagnostic.LatestResult.Message) });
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
                    if (!string.Equals(name, id, StringComparison.Ordinal)) row["name"] = name;
                    if (element != null)
                    {
                        row["category"] = category;
                        row["kg"] = Num(pair.Value);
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
                    entry["truncated_note"] = "Pass query or higher limit for more.";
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

            for (int i = 0; i < live.Count; i++)
            {
                MinionIdentity dupe = live[i];
                if (dupe == null) continue;
                WorldContainer world = dupe.GetMyWorld();
                string name = Clean(dupe.GetProperName());
                if (only != null && world != only || query != null && !Has(name, query)) continue;

                var item = new JObject { ["name"] = name };
                if (dupe.model.Name != "Minion") item["model"] = dupe.model.Name;
                if (world != null)
                {
                    item["world"] = WorldName(world);
                    PutPosition(item, world, Grid.PosToCell(dupe));
                }
                Chore chore = dupe.GetComponent<ChoreDriver>().GetCurrentChore();
                item["doing"] = chore == null ? null : Clean(GameUtil.GetChoreName(chore, null));
                PutAmount(item, "health_percent", db.Amounts.HitPoints, dupe, percent: true);
                PutAmount(item, "stress_percent", db.Amounts.Stress, dupe, percent: true);
                PutAmount(item, "breath_percent", db.Amounts.Breath, dupe, percent: true);
                PutAmount(item, "stamina_percent", db.Amounts.Stamina, dupe, percent: true);
                PutAmount(item, "kcal", db.Amounts.Calories, dupe, percent: false, scale: 0.001f);
                PutAmount(item, "radiation", db.Amounts.RadiationBalance, dupe, percent: false, omitZero: true);
                PutAmount(item, "bionic_oxygen_percent", db.Amounts.BionicOxygenTank, dupe, percent: true);
                PutAmount(item, "bionic_battery_percent", db.Amounts.BionicInternalBattery, dupe, percent: true);
                item["morale"] = Num(db.Attributes.QualityOfLife.Lookup(dupe)?.GetTotalValue() ?? float.NaN, 0);
                item["morale_needed"] = Num(db.Attributes.QualityOfLifeExpectation.Lookup(dupe)?.GetTotalValue() ?? float.NaN, 0);

                MinionResume resume = dupe.GetComponent<MinionResume>();
                if (full)
                {
                    item["schedule"] = dupe.GetComponent<Schedulable>().GetSchedule()?.name;
                    var skills = new JArray();
                    foreach (KeyValuePair<string, bool> s in resume.MasteryBySkillID)
                        if (s.Value) skills.Add(Clean(db.Skills.TryGet(s.Key)?.Name ?? s.Key));
                    item["skills"] = skills;
                    if (resume.AvailableSkillpoints > 0) item["skill_points_to_spend"] = resume.AvailableSkillpoints;
                    item["status"] = StatusItems(dupe.gameObject);
                }
                else
                {
                    int skillCount = 0;
                    foreach (KeyValuePair<string, bool> s in resume.MasteryBySkillID)
                        if (s.Value) skillCount++;
                    item["skills_count"] = skillCount;
                    if (resume.AvailableSkillpoints > 0) item["skill_points_to_spend"] = resume.AvailableSkillpoints;
                    JArray problemStatus = ProblemStatusItems(dupe.gameObject);
                    if (problemStatus.Count > 0) item["status"] = problemStatus;
                }
                dupes.Add(item);
            }

            var result = new JObject { ["dupes"] = dupes };
            if (!full) result["omitted"] = "skills, schedule, and routine status; pass query or detail:true for all.";
            return result;
        }

        private static JArray ProblemStatusItems(GameObject go)
        {
            var names = new JArray();
            StatusItemGroup group = go.TryGetComponent(out KSelectable selectable) ? selectable.GetStatusItemGroup() : null;
            if (group == null) return names;
            foreach (StatusItemGroup.Entry entry in group)
                if (IsProblemStatus(entry.item.notificationType)) names.Add(Clean(entry.GetName()));
            return names;
        }

        /// <summary>Duplicants and Bionics have different amounts; one that does not apply is left out.</summary>
        private static void PutAmount(JObject into, string key, Klei.AI.Amount amount, MinionIdentity dupe, bool percent, float scale = 1f, bool omitZero = false)
        {
            Klei.AI.AmountInstance instance = amount.Lookup(dupe);
            if (instance == null) return;
            float val = percent ? instance.value / instance.GetMax() * 100f : instance.value * scale;
            if (omitZero && Math.Round(val) == 0.0) return;
            into[key] = Num(val, 0);
        }

        private sealed class AlertGroup
        {
            internal string Title;
            internal NotificationType Type;
            internal int Count;
            internal readonly List<string> About = new List<string>();
            internal readonly HashSet<string> SeenAbout = new HashSet<string>(StringComparer.Ordinal);
            internal Notification Located;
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
                if (group.Located == null && (n.clickFocus != null || n.Notifier != null && n.Notifier.TryGetComponent(out KPrefabID _)))
                    group.Located = n;
            }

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
                    int cell = Grid.PosToCell((g.Located.clickFocus != null ? g.Located.clickFocus : g.Located.Notifier.transform).position);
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
                if (found.Count > 0) problems.Add(new JObject { ["world"] = world.id, ["name"] = WorldName(world), ["problems"] = found });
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
                var item = new JObject { ["id"] = tech.Id, ["name"] = Clean(tech.Name), ["tier"] = tech.tier };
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
            var result = new JObject
            {
                ["active"] = active == null ? null : Describe(active.tech),
                ["completed"] = completed,
                ["total"] = all.Count,
                ["available"] = available,
            };
            var queue = new JArray();
            foreach (TechInstance q in research.GetResearchQueue()) queue.Add(q.tech.Id);
            if (queue.Count > 0) result["queue"] = queue;
            return result;
        }
    }
}
