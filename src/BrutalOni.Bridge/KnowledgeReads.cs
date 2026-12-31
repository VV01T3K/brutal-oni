using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        /// <summary>Exact matches first, then names that start with the query, then the rest.</summary>
        private static List<T> Matching<T>(IEnumerable<T> all, string query, int limit, Func<T, string> id, Func<T, string> name, ref bool cut)
        {
            var r0 = new List<T>();
            var r1 = new List<T>();
            var r2 = new List<T>();
            foreach (T item in all)
            {
                string itemId = id(item) ?? "";
                if (itemId.Equals(query, StringComparison.OrdinalIgnoreCase)) { r0.Add(item); continue; }
                bool idStarts = itemId.StartsWith(query, StringComparison.OrdinalIgnoreCase);
                string itemName = Clean(name(item)) ?? "";
                if (itemName.Equals(query, StringComparison.OrdinalIgnoreCase)) { r0.Add(item); continue; }
                if (idStarts || itemName.StartsWith(query, StringComparison.OrdinalIgnoreCase)) { r1.Add(item); continue; }
                if (Has(itemId, query) || Has(itemName, query)) r2.Add(item);
            }
            cut |= r0.Count + r1.Count + r2.Count > limit;
            var result = new List<T>(Math.Min(limit, r0.Count + r1.Count + r2.Count));
            foreach (T item in r0) { if (result.Count == limit) return result; result.Add(item); }
            foreach (T item in r1) { if (result.Count == limit) return result; result.Add(item); }
            foreach (T item in r2) { if (result.Count == limit) return result; result.Add(item); }
            return result;
        }

        private const string MoreMatches = "There are more matches. Raise 'limit' or narrow 'query'.";

        private static string NeedQuery(JObject args) => Text(args, "query") ?? throw new BridgeException("Give a 'query'.");

        /// <summary>The numbers the running game uses, so changes made by its version or by mods are included.</summary>
        private static JToken Lookup(JObject args)
        {
            string query = NeedQuery(args);
            int limit = Int(args, "limit", 5, 1, 30);
            string kind = Text(args, "kind");
            if (kind != null)
            {
                kind = kind.ToLowerInvariant();
                if (kind != "elements" && kind != "buildings" && kind != "foods" && kind != "recipes" && kind != "research")
                    throw new BridgeException($"Unknown kind '{kind}'. Use elements, buildings, foods, recipes, or research.");
            }
            bool cut = false;

            var result = new JObject();
            if (kind == null || kind == "elements")
            {
                var elements = new JArray(Matching(ElementLoader.elements.Where(e => !e.disabled), query, limit, e => e.id.ToString(), e => e.name, ref cut).Select(DescribeElement));
                if (elements.Count > 0) result["elements"] = elements;
            }
            if (kind == null || kind == "buildings")
            {
                var buildings = new JArray(Matching(Assets.BuildingDefs.Where(d => !d.Deprecated), query, limit, d => d.PrefabID, d => d.Name, ref cut).Select(DescribeDef));
                if (buildings.Count > 0) result["buildings"] = buildings;
            }
            if (kind == null || kind == "foods")
            {
                var foods = new JArray(Matching(EdiblesManager.GetAllFoodTypes(), query, limit, f => f.Id, f => f.Name, ref cut).Select(DescribeFood));
                if (foods.Count > 0) result["foods"] = foods;
            }
            if (kind == null || kind == "recipes")
            {
                // A recipe matches by what it makes, what it uses or where it is made; cache TagName to avoid repeated regex work.
                var tagNames = new Dictionary<Tag, string>();
                bool TagMatches(Tag tag)
                {
                    if (Has(tag.Name, query)) return true;
                    if (!tagNames.TryGetValue(tag, out string proper))
                        tagNames[tag] = proper = Clean(tag.ProperName());
                    return Has(proper, query);
                }
                var resultMatches = new List<ComplexRecipe>();
                var otherMatches = new List<ComplexRecipe>();
                int recipeLimit = limit * 2;
                foreach (ComplexRecipe r in ComplexRecipeManager.Get().recipes)
                {
                    bool inResult = false;
                    for (int i = 0; i < r.results.Length; i++)
                        if (TagMatches(r.results[i].material)) { inResult = true; break; }
                    if (inResult) { resultMatches.Add(r); continue; }
                    if (otherMatches.Count > recipeLimit) continue;
                    bool matched = false;
                    for (int i = 0; i < r.ingredients.Length; i++)
                        if (TagMatches(r.ingredients[i].material)) { matched = true; break; }
                    if (!matched)
                    {
                        for (int i = 0; i < r.fabricators.Count; i++)
                            if (TagMatches(r.fabricators[i])) { matched = true; break; }
                    }
                    if (matched) otherMatches.Add(r);
                }
                cut |= resultMatches.Count + otherMatches.Count > recipeLimit;
                var recipes = new JArray();
                foreach (ComplexRecipe r in resultMatches)
                {
                    if (recipes.Count == recipeLimit) break;
                    recipes.Add(DescribeRecipe(r));
                }
                foreach (ComplexRecipe r in otherMatches)
                {
                    if (recipes.Count == recipeLimit) break;
                    recipes.Add(DescribeRecipe(r));
                }
                if (recipes.Count > 0) result["recipes"] = recipes;
            }
            if (kind == null || kind == "research")
            {
                var research = new JArray(Matching(Db.Get().Techs.resources, query, limit, t => t.Id, t => t.Name, ref cut).Select(t =>
                {
                    var item = new JObject { ["id"] = t.Id, ["name"] = Clean(t.Name), ["complete"] = t.IsComplete() };
                    if (t.requiredTech.Count > 0) item["needs"] = new JArray(t.requiredTech.Select(r => r.Id));
                    if (t.unlockedItems.Count > 0) item["unlocks"] = new JArray(t.unlockedItems.Select(i => i.Id));
                    return item;
                }));
                if (research.Count > 0) result["research"] = research;
            }
            if (cut) result["hint"] = MoreMatches;
            return result;
        }

        private static JObject DescribeFood(EdiblesManager.FoodInfo f)
        {
            var item = new JObject
            {
                ["id"] = f.Id,
                ["name"] = Clean(f.Name),
                ["kcal_per_unit"] = Num(f.CaloriesPerUnit / 1000f, 0),
                ["quality"] = f.Quality,
            };
            if (f.CanRot)
            {
                item["spoils_after_cycles"] = Cycles(f.SpoilTime, 2);
                item["keeps_below_c"] = Celsius(f.PreserveTemperature);
            }
            return item;
        }

        private static JObject DescribeRecipe(ComplexRecipe r)
        {
            var item = new JObject
            {
                ["made_in"] = r.fabricators.Count == 1 ? (JToken)r.fabricators[0].Name : new JArray(r.fabricators.Select(f => f.Name)),
                ["seconds"] = Num(r.time, 0),
                ["uses"] = RecipeParts(r.ingredients),
                ["makes"] = RecipeParts(r.results),
            };
            if (!r.IsRequiredTechOrPOIUnlocked()) item["unlocked"] = false;
            return item;
        }

        private static JObject RecipeParts(ComplexRecipe.RecipeElement[] parts)
        {
            var amounts = new Dictionary<string, float>(parts.Length, StringComparer.Ordinal);
            for (int i = 0; i < parts.Length; i++)
            {
                string key = parts[i].material.Name;
                amounts[key] = amounts.TryGetValue(key, out float cur) ? cur + parts[i].amount : parts[i].amount;
            }
            var obj = new JObject();
            foreach (var pair in amounts) obj[pair.Key] = Num(pair.Value, 2);
            return obj;
        }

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

        private static string Transition(float kelvin, Element into, SimHashes byproduct, float share)
        {
            string baseText = $"{Celsius(kelvin).ToString(Newtonsoft.Json.Formatting.None)}C->{into.id}";
            if (share > 0f && byproduct != SimHashes.Vacuum)
                return $"{baseText}+{byproduct}({Num(share * 100f, 1).ToString(Newtonsoft.Json.Formatting.None)}%)";
            return baseText;
        }

        private static JObject DescribeDef(BuildingDef def)
        {
            // A building can need the same category twice, so this is a list rather than a map.
            var materials = new JArray();
            for (int i = 0; i < def.MaterialCategory.Length; i++)
            {
                string cat = def.MaterialCategory[i];
                string mass = i < def.Mass.Length ? Num(def.Mass[i]).ToString(Newtonsoft.Json.Formatting.None) : "?";
                materials.Add($"{cat}:{mass}");
            }
            var item = new JObject
            {
                ["id"] = def.PrefabID, ["name"] = Clean(def.Name), ["effect"] = CollapseSpace(def.Effect), ["size"] = $"{def.WidthInCells}x{def.HeightInCells}",
                ["placement"] = def.BuildLocationRule.ToString(),
                ["materials"] = materials,
            };
            if (def.PermittedRotations != PermittedRotations.Unrotatable) item["rotation"] = def.PermittedRotations.ToString();
            if (!def.ShowInBuildMenu) item["in_build_menu"] = false;
            float heat = def.ExhaustKilowattsWhenActive + def.SelfHeatKilowattsWhenActive;
            if (heat != 0f) item["heat_kw"] = Num(heat, 3);
            // Offsets are from the bottom cell the building is placed on, before any rotation.
            if (def.RequiresPowerInput) { item["uses_w"] = Num(def.EnergyConsumptionWhenActive, 0); item["power_input_at"] = Offset(def.PowerInputOffset); }
            if (def.RequiresPowerOutput) item["power_output_at"] = Offset(def.PowerOutputOffset);
            if (def.GeneratorWattageRating > 0f) item["generates_w"] = Num(def.GeneratorWattageRating, 0);
            if (def.InputConduitType != ConduitType.None) { item["pipe_input"] = def.InputConduitType.ToString(); item["pipe_input_at"] = Offset(def.UtilityInputOffset); }
            if (def.OutputConduitType != ConduitType.None) { item["pipe_output"] = def.OutputConduitType.ToString(); item["pipe_output_at"] = Offset(def.UtilityOutputOffset); }
            if (def.LogicInputPorts?.Count > 0) item["automation_inputs_at"] = new JArray(def.LogicInputPorts.Select(p => $"{p.cellOffset.x},{p.cellOffset.y}"));
            if (def.LogicOutputPorts?.Count > 0) item["automation_outputs_at"] = new JArray(def.LogicOutputPorts.Select(p => $"{p.cellOffset.x},{p.cellOffset.y}"));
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

            var candidates = new List<(string id, string name, List<ContentContainer> containers)>(CodexCache.entries.Count + CodexCache.subEntries.Count);
            foreach (var e in CodexCache.entries)
                if (!e.Value.disabled) candidates.Add((e.Key, e.Value.name, e.Value.contentContainers));
            foreach (var e in CodexCache.subEntries)
                if (!e.Value.disabled && Unlocked(e.Value.lockID)) candidates.Add((e.Key, e.Value.name, e.Value.contentContainers));

            bool cut = false;
            var byNameList = Matching(candidates, query, limit, e => e.id, e => e.name, ref cut);
            var byName = new JObject();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in byNameList)
            {
                seen.Add(e.id);
                byName[e.id] = Clean(e.name);
            }

            var mentioned = new JObject();
            int remaining = limit - byNameList.Count;
            foreach (var e in candidates)
            {
                if (cut) break;
                if (seen.Contains(e.id) || !ContainersHaveText(e.containers, query)) continue;
                if (mentioned.Count == remaining) cut = true;
                else mentioned[e.id] = Clean(e.name);
            }

            var result = new JObject();
            if (byName.Count > 0) result["by_name"] = byName;
            if (mentioned.Count > 0) result["mentioned_in"] = mentioned;
            if (cut) result["hint"] = MoreMatches;
            return result;
        }

        private static JObject Article(string id, string name, List<ContentContainer> content, List<SubEntry> parts)
        {
            var result = new JObject
            {
                ["id"] = id,
                ["name"] = Clean(name),
                ["text"] = PlainText(content),
            };
            if (parts != null && parts.Count > 0)
            {
                var partArr = new JArray();
                foreach (SubEntry p in parts)
                {
                    if (p.disabled || !Unlocked(p.lockID)) continue;
                    partArr.Add(new JObject { ["id"] = p.id, ["name"] = Clean(p.name), ["text"] = PlainText(p.contentContainers) });
                }
                if (partArr.Count > 0) result["parts"] = partArr;
            }
            return result;
        }

        private static bool Unlocked(string lockId) => string.IsNullOrEmpty(lockId) || Game.Instance.unlocks.IsUnlocked(lockId);

        private static string WidgetText(ICodexWidget widget) => widget switch
        {
            CodexText text => text.text,
            CodexTextWithTooltip text => text.text,
            CodexLabelWithIcon label => label.label?.text,
            CodexIndentedLabelWithIcon label => label.label?.text,
            _ => null,
        };

        private static bool ContainersHaveText(List<ContentContainer> containers, string query)
        {
            if (containers == null) return false;
            for (int i = 0; i < containers.Count; i++)
            {
                ContentContainer c = containers[i];
                if (c.content == null || !Unlocked(c.lockID)) continue;
                for (int j = 0; j < c.content.Count; j++)
                {
                    string raw = WidgetText(c.content[j]);
                    if (string.IsNullOrEmpty(raw)) continue;
                    if (Has(Clean(raw), query)) return true;
                }
            }
            return false;
        }

        private static string PlainText(List<ContentContainer> containers)
        {
            if (containers == null) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < containers.Count; i++)
            {
                ContentContainer c = containers[i];
                if (c.content == null || !Unlocked(c.lockID)) continue;
                for (int j = 0; j < c.content.Count; j++)
                {
                    string line = Clean(WidgetText(c.content[j]));
                    if (string.IsNullOrEmpty(line)) continue;
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(line);
                }
            }
            return sb.ToString();
        }
    }
}
