using System;
using System.Collections.Generic;
using System.Linq;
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

        private static JToken Worlds(JObject args)
        {
            var result = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                var item = new JObject
                {
                    ["id"] = world.id,
                    ["name"] = WorldName(world),
                    ["kind"] = world.IsModuleInterior ? "rocket interior" : "planetoid",
                    ["width"] = world.Width,
                    ["height"] = world.Height - world.HiddenYOffset,
                    ["start_world"] = world.IsStartWorld,
                    ["visited_by_dupes"] = world.IsDupeVisited,
                    ["dupes"] = Components.LiveMinionIdentities.GetWorldItems(world.id).Count,
                    ["food_kcal"] = Num(WorldResourceAmountTracker<RationTracker>.Get().CountAmount(null, world.worldInventory) / 1000f, 0),
                    ["battery_kj"] = Num(Components.Batteries.GetWorldItems(world.id).Where(IsStorage).Sum(b => b.JoulesAvailable) / 1000f),
                    ["red_alert"] = world.IsRedAlert(),
                    ["yellow_alert"] = world.IsYellowAlert(),
                    ["problems"] = Problems(world),
                };
                if (world.IsModuleInterior) item["inside_world"] = world.ParentWorldId;
                else
                {
                    item["sunlight_lux_now"] = Num(world.currentSunlightIntensity, 0);
                    item["cosmic_radiation"] = world.cosmicRadiation;
                    if (world.IsSurfaceRevealed && world.WorldTraitIds != null) item["traits"] = new JArray(world.WorldTraitIds);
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
            foreach (ColonyDiagnostic diagnostic in diagnostics)
            {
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
            var result = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                var rows = new List<(string name, JObject row, float amount)>();
                // The same dictionary also totals whole categories; keep only real materials and items.
                foreach (KeyValuePair<Tag, float> pair in world.worldInventory.GetAccessibleAmounts())
                {
                    if (pair.Value <= 0f) continue;
                    Element element = ElementLoader.GetElement(pair.Key);
                    if (element == null && Assets.TryGetPrefab(pair.Key) == null) continue;
                    string name = TagName(pair.Key);
                    string category = element != null ? TagName(element.GetMaterialCategoryTag()) : "Item";
                    if (query != null && !Has(name, query) && !Has(pair.Key.Name, query) && !Has(category, query)) continue;
                    rows.Add((name, new JObject
                    {
                        ["id"] = pair.Key.Name, ["name"] = name, ["category"] = category,
                        ["amount"] = Num(pair.Value), ["unit"] = element != null ? "kg" : "units",
                    }, pair.Value));
                }
                result.Add(new JObject
                {
                    ["world"] = world.id,
                    ["name"] = WorldName(world),
                    // The game never marks an empty stock as counted.
                    ["still_counting"] = !world.worldInventory.HasValidCount && StockByTag(world.worldInventory).Count > 0,
                    ["resources"] = new JArray(rows.OrderByDescending(r => r.amount).Select(r => r.row)),
                });
            }
            return result;
        }

        private static JToken Dupes(JObject args)
        {
            WorldContainer only = FindWorld(args);
            string query = Text(args, "query");
            Db db = Db.Get();
            var result = new JArray();
            foreach (MinionIdentity dupe in Components.LiveMinionIdentities)
            {
                if (dupe == null) continue;
                WorldContainer world = dupe.GetMyWorld();
                string name = Clean(dupe.GetProperName());
                if (only != null && world != only || query != null && !Has(name, query)) continue;
                var item = new JObject { ["name"] = name, ["model"] = dupe.model.Name };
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
                PutAmount(item, "radiation", db.Amounts.RadiationBalance, dupe, percent: false);
                PutAmount(item, "bionic_oxygen_percent", db.Amounts.BionicOxygenTank, dupe, percent: true);
                PutAmount(item, "bionic_battery_percent", db.Amounts.BionicInternalBattery, dupe, percent: true);
                item["morale"] = Num(db.Attributes.QualityOfLife.Lookup(dupe)?.GetTotalValue() ?? float.NaN, 0);
                item["morale_needed"] = Num(db.Attributes.QualityOfLifeExpectation.Lookup(dupe)?.GetTotalValue() ?? float.NaN, 0);
                item["schedule"] = dupe.GetComponent<Schedulable>().GetSchedule()?.name;
                MinionResume resume = dupe.GetComponent<MinionResume>();
                item["skills"] = new JArray(resume.MasteryBySkillID.Where(s => s.Value).Select(s => Clean(db.Skills.TryGet(s.Key)?.Name ?? s.Key)));
                item["skill_points_to_spend"] = resume.AvailableSkillpoints;
                item["status"] = StatusItems(dupe.gameObject);
                result.Add(item);
            }
            return result;
        }

        /// <summary>Duplicants and Bionics have different amounts; one that does not apply is left out.</summary>
        private static void PutAmount(JObject into, string key, Klei.AI.Amount amount, MinionIdentity dupe, bool percent, float scale = 1f)
        {
            Klei.AI.AmountInstance instance = amount.Lookup(dupe);
            if (instance == null) return;
            into[key] = percent ? Num(instance.value / instance.GetMax() * 100f, 0) : Num(instance.value * scale, 0);
        }

        private static JToken Alerts(JObject args)
        {
            var notifications = new JArray();
            if (NotificationManager.Instance != null)
            {
                foreach (IGrouping<(string title, NotificationType type), Notification> same in ShownNotifications(NotificationManager.Instance)
                             .Where(n => n.Type != NotificationType.Tutorial).GroupBy(n => (Clean(n.titleText), n.Type)))
                {
                    var item = new JObject { ["title"] = same.Key.title, ["type"] = same.Key.type.ToString(), ["count"] = same.Count() };
                    item["about"] = new JArray(same.Select(n => Clean(n.NotifierName)?.TrimStart('•', ' ')).Where(n => !string.IsNullOrEmpty(n)).Distinct().Take(10));
                    // Colony-wide messages come from the Game object, which has no place in the world.
                    Notification located = same.FirstOrDefault(n => n.clickFocus != null || n.Notifier != null && n.Notifier.TryGetComponent(out KPrefabID _));
                    if (located != null)
                    {
                        int cell = Grid.PosToCell((located.clickFocus != null ? located.clickFocus : located.Notifier.transform).position);
                        WorldContainer world = Grid.IsValidCell(cell) ? ClusterManager.Instance.GetWorld(Grid.WorldIdx[cell]) : null;
                        if (world != null)
                        {
                            item["world"] = WorldName(world);
                            PutPosition(item, world, cell);
                        }
                    }
                    notifications.Add(item);
                }
            }
            var problems = new JArray();
            foreach (WorldContainer world in KnownWorlds())
            {
                JArray found = Problems(world);
                if (found.Count > 0) problems.Add(new JObject { ["world"] = world.id, ["name"] = WorldName(world), ["problems"] = found });
            }
            return new JObject { ["notifications"] = notifications, ["colony_problems"] = problems };
        }

        private static JToken ResearchState(JObject args)
        {
            Research research = Research.Instance;
            JObject Describe(Tech tech)
            {
                var item = new JObject { ["id"] = tech.Id, ["name"] = Clean(tech.Name), ["tier"] = tech.tier };
                item["cost"] = new JObject(tech.costsByResearchTypeID.Select(c => new JProperty(c.Key, c.Value)));
                TechInstance progress = research.Get(tech);
                item["percent"] = progress == null ? 0 : Num(progress.GetTotalPercentageComplete() * 100f, 0);
                item["unlocks"] = new JArray(tech.unlockedItems.Select(i => Clean(i.Name)));
                return item;
            }
            List<Tech> all = Db.Get().Techs.resources;
            return new JObject
            {
                ["active"] = research.GetActiveResearch() == null ? null : Describe(research.GetActiveResearch().tech),
                ["queue"] = new JArray(research.GetResearchQueue().Select(t => t.tech.Id)),
                ["completed"] = all.Count(t => t.IsComplete()),
                ["total"] = all.Count,
                ["available"] = new JArray(all.Where(t => !t.IsComplete() && t.ArePrerequisitesComplete()).Select(Describe)),
            };
        }
    }
}
