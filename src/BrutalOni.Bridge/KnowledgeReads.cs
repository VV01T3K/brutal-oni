using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        /// <summary>Exact matches first, then names that start with the query, then the rest.</summary>
        private static IEnumerable<T> Matching<T>(IEnumerable<T> all, string query, int limit, Func<T, string> id, Func<T, string> name)
        {
            int Rank(T item)
            {
                string itemId = id(item), itemName = Clean(name(item)) ?? "";
                if (itemId.Equals(query, StringComparison.OrdinalIgnoreCase) || itemName.Equals(query, StringComparison.OrdinalIgnoreCase)) return 0;
                if (itemId.StartsWith(query, StringComparison.OrdinalIgnoreCase) || itemName.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 1;
                return Has(itemId, query) || Has(itemName, query) ? 2 : 3;
            }
            return all.Select(item => (item, rank: Rank(item))).Where(r => r.rank < 3).OrderBy(r => r.rank).Take(limit).Select(r => r.item);
        }

        private static string NeedQuery(JObject args) => Text(args, "query") ?? throw new BridgeException("Give a 'query'.");

        /// <summary>The numbers the running game uses, so changes made by its version or by mods are included.</summary>
        private static JToken Lookup(JObject args)
        {
            string query = NeedQuery(args);
            int limit = Int(args, "limit", 5, 1, 30);
            IEnumerable<ComplexRecipe> recipes = ComplexRecipeManager.Get().recipes;
            return new JObject
            {
                ["elements"] = new JArray(Matching(ElementLoader.elements.Where(e => !e.disabled), query, limit, e => e.id.ToString(), e => e.name).Select(DescribeElement)),
                ["buildings"] = new JArray(Matching(Assets.BuildingDefs.Where(d => !d.Deprecated), query, limit, d => d.PrefabID, d => d.Name).Select(DescribeDef)),
                ["foods"] = new JArray(Matching(EdiblesManager.GetAllFoodTypes(), query, limit, f => f.Id, f => f.Name).Select(f => new JObject
                {
                    ["id"] = f.Id, ["name"] = Clean(f.Name), ["kcal_per_unit"] = Num(f.CaloriesPerUnit / 1000f, 0), ["quality"] = f.Quality,
                    ["spoils"] = f.CanRot, ["spoils_after_cycles"] = f.CanRot ? Cycles(f.SpoilTime) : null, ["keeps_below_c"] = f.CanRot ? Celsius(f.PreserveTemperature) : null,
                })),
                // A recipe matches by what it makes, what it uses or where it is made.
                ["recipes"] = new JArray(recipes.Where(r => r.fabricators.Concat(r.results.Select(e => e.material)).Concat(r.ingredients.Select(e => e.material))
                        .Any(t => Has(t.Name, query) || Has(TagName(t), query)))
                    .OrderByDescending(r => r.results.Any(e => Has(e.material.Name, query) || Has(TagName(e.material), query))).Take(limit * 2).Select(r => new JObject
                    {
                        ["id"] = r.id, ["made_in"] = new JArray(r.fabricators.Select(f => f.Name)), ["seconds"] = Num(r.time, 0),
                        ["uses"] = new JArray(r.ingredients.Select(RecipePart)), ["makes"] = new JArray(r.results.Select(RecipePart)),
                        ["unlocked"] = r.IsRequiredTechOrPOIUnlocked(),
                    })),
                ["research"] = new JArray(Matching(Db.Get().Techs.resources, query, limit, t => t.Id, t => t.Name).Select(t => new JObject
                {
                    ["id"] = t.Id, ["name"] = Clean(t.Name), ["complete"] = t.IsComplete(), ["needs"] = new JArray(t.requiredTech.Select(r => r.Id)),
                    ["unlocks"] = new JArray(t.unlockedItems.Select(i => i.Id)),
                })),
            };
        }

        private static JObject RecipePart(ComplexRecipe.RecipeElement part) => new JObject { ["id"] = part.material.Name, ["amount"] = Num(part.amount, 2) };

        private static JObject DescribeElement(Element element)
        {
            var item = new JObject
            {
                ["id"] = element.id.ToString(), ["name"] = Clean(element.name), ["state"] = Element.GetStateString(element.state),
                ["specific_heat"] = Num(element.specificHeatCapacity, 3), ["thermal_conductivity"] = Num(element.thermalConductivity, 4),
                ["molar_mass"] = Num(element.molarMass, 2), ["max_mass_kg"] = Num(element.maxMass),
                ["tags"] = new JArray(element.oreTags.Select(t => t.Name)),
            };
            if (element.IsSolid) item["hardness"] = element.hardness;
            if (element.lowTempTransition != null) item["colder"] = Transition(element.lowTemp, element.lowTempTransition, element.lowTempTransitionOreID, element.lowTempTransitionOreMassConversion);
            if (element.highTempTransition != null) item["hotter"] = Transition(element.highTemp, element.highTempTransition, element.highTempTransitionOreID, element.highTempTransitionOreMassConversion);
            if (element.radiationAbsorptionFactor > 0f) item["radiation_absorption"] = Num(element.radiationAbsorptionFactor, 2);
            if (element.attributeModifiers.Count > 0) item["building_effects"] = new JObject(element.attributeModifiers.GroupBy(m => m.AttributeId).Select(g => new JProperty(g.Key, Num(g.Sum(m => m.Value), 2))));
            return item;
        }

        private static JObject Transition(float kelvin, Element into, SimHashes byproduct, float share)
        {
            var item = new JObject { ["at_c"] = Celsius(kelvin), ["becomes"] = into.id.ToString() };
            if (share > 0f && byproduct != SimHashes.Vacuum) { item["byproduct"] = byproduct.ToString(); item["byproduct_share"] = Num(share, 3); }
            return item;
        }

        private static JObject DescribeDef(BuildingDef def)
        {
            var item = new JObject
            {
                ["id"] = def.PrefabID, ["name"] = Clean(def.Name), ["effect"] = Clean(def.Effect), ["size"] = $"{def.WidthInCells}x{def.HeightInCells}",
                ["placement"] = def.BuildLocationRule.ToString(), ["rotation"] = def.PermittedRotations.ToString(), ["in_build_menu"] = def.ShowInBuildMenu,
                ["materials"] = new JArray(def.MaterialCategory.Select((m, i) => new JObject { ["any_of"] = m, ["kg"] = i < def.Mass.Length ? Num(def.Mass[i]) : null })),
                ["heat_kw"] = Num(def.ExhaustKilowattsWhenActive + def.SelfHeatKilowattsWhenActive, 3),
            };
            // Offsets are from the bottom cell the building is placed on, before any rotation.
            if (def.RequiresPowerInput) { item["uses_w"] = Num(def.EnergyConsumptionWhenActive, 0); item["power_input_at"] = Offset(def.PowerInputOffset); }
            if (def.RequiresPowerOutput) item["power_output_at"] = Offset(def.PowerOutputOffset);
            if (def.GeneratorWattageRating > 0f) item["generates_w"] = Num(def.GeneratorWattageRating, 0);
            if (def.InputConduitType != ConduitType.None) { item["pipe_input"] = def.InputConduitType.ToString(); item["pipe_input_at"] = Offset(def.UtilityInputOffset); }
            if (def.OutputConduitType != ConduitType.None) { item["pipe_output"] = def.OutputConduitType.ToString(); item["pipe_output_at"] = Offset(def.UtilityOutputOffset); }
            if (def.LogicInputPorts?.Count > 0) item["automation_inputs_at"] = new JArray(def.LogicInputPorts.Select(p => Offset(p.cellOffset)));
            if (def.LogicOutputPorts?.Count > 0) item["automation_outputs_at"] = new JArray(def.LogicOutputPorts.Select(p => Offset(p.cellOffset)));
            if (def.Overheatable) item["overheats_c"] = Celsius(def.OverheatTemperature);
            if (def.Floodable) item["floods"] = true;
            Tech tech = Db.Get().TechItems.TryGet(def.PrefabID)?.ParentTech;
            if (tech != null) item["research"] = new JObject { ["id"] = tech.Id, ["complete"] = tech.IsComplete() };
            return item;
        }

        private static JArray Offset(CellOffset offset) => new JArray(offset.x, offset.y);

        /// <summary>The in-game database, including entries from DLC and mods. Lore the player has not found stays hidden.</summary>
        private static JToken Codex(JObject args)
        {
            if (CodexCache.entries == null) throw new BridgeException("The game has not loaded its database yet.");
            string id = Text(args, "id");
            if (id != null)
            {
                string key = CodexCache.FormatLinkID(id);
                if (CodexCache.entries.TryGetValue(key, out CodexEntry entry) && !entry.disabled) return Article(key, entry.name, entry.contentContainers, entry.subEntries);
                if (CodexCache.subEntries.TryGetValue(key, out SubEntry part) && !part.disabled && Unlocked(part.lockID)) return Article(key, part.name, part.contentContainers, null);
                throw new BridgeException($"The database has no entry '{id}'. Search with 'query' first.");
            }

            string query = NeedQuery(args);
            int limit = Int(args, "limit", 20, 1, 100);
            var all = CodexCache.entries.Where(e => !e.Value.disabled).Select(e => (id: e.Key, name: e.Value.name, text: (Func<string>)(() => PlainText(e.Value.contentContainers))))
                .Concat(CodexCache.subEntries.Where(e => !e.Value.disabled && Unlocked(e.Value.lockID)).Select(e => (id: e.Key, name: e.Value.name, text: (Func<string>)(() => PlainText(e.Value.contentContainers)))))
                .ToList();
            var byName = Matching(all, query, limit, e => e.id, e => e.name).ToList();
            var ids = new HashSet<string>(byName.Select(e => e.id));
            var byText = all.Where(e => !ids.Contains(e.id) && Has(e.text(), query)).Take(limit - byName.Count);
            return new JObject
            {
                ["by_name"] = new JArray(byName.Select(e => new JObject { ["id"] = e.id, ["name"] = Clean(e.name) })),
                ["mentioned_in"] = new JArray(byText.Select(e => new JObject { ["id"] = e.id, ["name"] = Clean(e.name) })),
            };
        }

        private static JObject Article(string id, string name, List<ContentContainer> content, List<SubEntry> parts) => new JObject
        {
            ["id"] = id,
            ["name"] = Clean(name),
            ["text"] = PlainText(content),
            ["parts"] = new JArray((parts ?? new List<SubEntry>()).Where(p => !p.disabled && Unlocked(p.lockID))
                .Select(p => new JObject { ["id"] = p.id, ["name"] = Clean(p.name), ["text"] = PlainText(p.contentContainers) })),
        };

        private static bool Unlocked(string lockId) => string.IsNullOrEmpty(lockId) || Game.Instance.unlocks.IsUnlocked(lockId);

        private static string PlainText(List<ContentContainer> containers)
        {
            if (containers == null) return "";
            IEnumerable<string> lines = containers.Where(c => c.content != null && Unlocked(c.lockID)).SelectMany(c => c.content).Select(widget => widget switch
            {
                CodexText text => text.text,
                CodexTextWithTooltip text => text.text,
                CodexLabelWithIcon label => label.label?.text,
                CodexIndentedLabelWithIcon label => label.label?.text,
                _ => null,
            });
            return string.Join("\n", lines.Select(Clean).Where(l => !string.IsNullOrEmpty(l)));
        }
    }
}
