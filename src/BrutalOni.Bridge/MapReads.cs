using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private const int MaxAreaSide = 64;
        private const string Symbols = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

        /// <summary>Lines the player lays through a cell, and the tile layers buildings can sit in.</summary>
        private static readonly (ObjectLayer layer, string name)[] LineLayers =
        {
            (ObjectLayer.Wire, "wire"), (ObjectLayer.LiquidConduit, "liquid_pipe"), (ObjectLayer.GasConduit, "gas_pipe"),
            (ObjectLayer.SolidConduit, "rail"), (ObjectLayer.LogicWire, "automation_wire"), (ObjectLayer.TravelTube, "transit_tube"),
        };

        private static readonly ObjectLayer[] SolidLayers =
        {
            ObjectLayer.Building, ObjectLayer.FoundationTile, ObjectLayer.PlasticTile, ObjectLayer.Backwall, ObjectLayer.LadderTile,
            ObjectLayer.Gantry, ObjectLayer.AttachableBuilding, ObjectLayer.LogicGate, ObjectLayer.WireConnectors,
            ObjectLayer.LiquidConduitConnection, ObjectLayer.GasConduitConnection, ObjectLayer.SolidConduitConnection,
            ObjectLayer.TravelTubeConnection, ObjectLayer.Plants,
        };

        private static JToken Area(JObject args)
        {
            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            int left = Int(args, "x", 0, 0, world.Width - 1);
            int bottom = Int(args, "y", 0, 0, world.Height - 1);
            int width = Math.Min(Int(args, "width", 32, 1, MaxAreaSide), world.Width - left);
            int height = Math.Min(Int(args, "height", 32, 1, MaxAreaSide), world.Height - bottom);
            bool wantNumbers = Flag(args, "numbers");

            var symbolOf = new Dictionary<Element, char>();
            var cellsOf = new Dictionary<Element, int>();
            var rows = new JArray();
            var temperatures = new JArray();
            var masses = new JArray();
            var objects = new Dictionary<GameObject, (int x, int y)>();
            var lines = LineLayers.ToDictionary(l => l.name, l => new Dictionary<string, List<string>>());
            int unexplored = 0;

            for (int y = bottom + height - 1; y >= bottom; y--)
            {
                var row = new StringBuilder(width);
                var rowTemperatures = new List<string>(width);
                var rowMasses = new List<string>(width);
                for (int x = left; x < left + width; x++)
                {
                    int cell = Grid.XYToCell(world.WorldOffset.x + x, world.WorldOffset.y + y);
                    if (!Grid.IsVisible(cell))
                    {
                        row.Append('?');
                        rowTemperatures.Add("?");
                        rowMasses.Add("?");
                        unexplored++;
                        continue;
                    }
                    Element element = Grid.Element[cell];
                    if (!symbolOf.TryGetValue(element, out char symbol))
                    {
                        symbol = element.IsVacuum ? '.' : symbolOf.Count < Symbols.Length ? Symbols[symbolOf.Count] : '#';
                        symbolOf[element] = symbol;
                    }
                    cellsOf[element] = cellsOf.TryGetValue(element, out int count) ? count + 1 : 1;
                    row.Append(symbol);
                    if (wantNumbers)
                    {
                        rowTemperatures.Add(element.IsVacuum ? "-" : (Grid.Temperature[cell] - 273.15f).ToString("0", CultureInfo.InvariantCulture));
                        rowMasses.Add(element.IsVacuum ? "-" : Grid.Mass[cell].ToString(Grid.Mass[cell] < 10f ? "0.##" : "0", CultureInfo.InvariantCulture));
                    }
                    foreach (ObjectLayer layer in SolidLayers)
                    {
                        GameObject go = Grid.Objects[cell, (int)layer];
                        if (go != null && !objects.ContainsKey(go)) objects[go] = (x, y);
                    }
                    foreach ((ObjectLayer layer, string name) in LineLayers)
                    {
                        GameObject go = Grid.Objects[cell, (int)layer];
                        if (go == null) continue;
                        string id = go.PrefabID().Name;
                        if (!lines[name].TryGetValue(id, out List<string> at)) lines[name][id] = at = new List<string>();
                        at.Add($"{x},{y}");
                    }
                }
                rows.Add(row.ToString());
                if (!wantNumbers) continue;
                temperatures.Add(string.Join(" ", rowTemperatures));
                masses.Add(string.Join(" ", rowMasses));
            }

            var result = new JObject
            {
                ["world"] = world.id, ["world_name"] = WorldName(world),
                ["x"] = left, ["y"] = bottom, ["width"] = width, ["height"] = height,
                ["layout"] = "Rows run from the top (highest y) to the bottom; each starts at x. '?' is unexplored, '.' is vacuum.",
                ["unexplored_cells"] = unexplored,
                ["legend"] = new JArray(symbolOf.Select(s => new JObject
                {
                    ["symbol"] = s.Value.ToString(), ["id"] = s.Key.id.ToString(), ["name"] = Clean(s.Key.name),
                    ["state"] = s.Key.IsSolid ? "solid" : s.Key.IsLiquid ? "liquid" : s.Key.IsGas ? "gas" : "vacuum", ["cells"] = cellsOf[s.Key],
                })),
                ["elements"] = rows,
            };
            if (wantNumbers)
            {
                result["temperature_c"] = temperatures;
                result["mass_kg"] = masses;
            }
            // Structure repeats a lot, so it is grouped as "prefab: positions" unless it has a problem.
            var single = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            var detailed = new JArray();
            foreach (KeyValuePair<GameObject, (int x, int y)> pair in objects)
            {
                GameObject go = pair.Key;
                if (go.TryGetComponent(out BuildingComplete building) && IsStructure(building.Def) && !HasProblem(go))
                {
                    string id = go.PrefabID().Name;
                    if (!single.TryGetValue(id, out List<string> at)) single[id] = at = new List<string>();
                    at.Add($"{pair.Value.x},{pair.Value.y}");
                }
                else detailed.Add(DescribeObject(go, world));
            }
            result["objects"] = detailed;
            result["structure"] = new JObject(single.Select(s => new JProperty(s.Key, string.Join(" ", s.Value))));
            result["lines"] = new JObject(lines.Where(l => l.Value.Count > 0).Select(l =>
                new JProperty(l.Key, new JObject(l.Value.Select(v => new JProperty(v.Key, string.Join(" ", v.Value)))))));
            return result;
        }

        /// <summary>Tiles, back walls, ladders and poles: what matters is only where they are.</summary>
        private static bool IsStructure(BuildingDef def) => def.IsTilePiece || def.ObjectLayer == ObjectLayer.Backwall
            || def.BuildingComplete.TryGetComponent(out Ladder _);

        private static JObject DescribeObject(GameObject go, WorldContainer world)
        {
            var item = new JObject { ["id"] = go.GetComponent<KPrefabID>().InstanceID, ["prefab"] = go.PrefabID().Name, ["name"] = Clean(go.GetProperName()) };
            PutPosition(item, world, Grid.PosToCell(go));
            if (go.TryGetComponent(out Building building))
            {
                if (building.Def.WidthInCells > 1 || building.Def.HeightInCells > 1) item["size"] = $"{building.Def.WidthInCells}x{building.Def.HeightInCells}";
                if (building.Orientation != Orientation.Neutral) item["orientation"] = building.Orientation.ToString();
                if (building is BuildingUnderConstruction) item["under_construction"] = true;
            }
            if (go.TryGetComponent(out PrimaryElement material))
            {
                item["material"] = material.ElementID.ToString();
                item["temperature_c"] = Celsius(material.Temperature);
            }
            if (go.TryGetComponent(out Operational operational))
            {
                item["operational"] = operational.IsOperational;
                item["active"] = operational.IsActive;
            }
            if (go.TryGetComponent(out BuildingEnabledButton button) && !button.IsEnabled) item["disabled_by_player"] = true;
            if (go.TryGetComponent(out Prioritizable prioritizable) && prioritizable.IsPrioritizable()) item["priority"] = prioritizable.GetMasterPriority().priority_value;
            JArray status = StatusItems(go);
            if (status.Count > 0) item["status"] = status;
            return item;
        }

        private static JToken Buildings(JObject args)
        {
            string query = Text(args, "query");
            bool problemsOnly = Flag(args, "problems_only");
            int limit = Int(args, "limit", 60, 1, 500);
            List<WorldContainer> worlds = WantedWorlds(args);
            var found = worlds.SelectMany(world => Components.BuildingCompletes.GetWorldItems(world.id).Select(b => (world, building: b)))
                .Where(f => Grid.IsVisible(Grid.PosToCell(f.building)))
                .Where(f => query == null || Has(f.building.PrefabID().Name, query) || Has(Clean(f.building.GetProperName()), query))
                .Where(f => !problemsOnly || HasProblem(f.building.gameObject)).ToList();
            if (query == null && !problemsOnly)
                return new JArray(worlds.Select(world => new JObject
                {
                    ["world"] = world.id,
                    ["name"] = WorldName(world),
                    ["counts"] = new JObject(found.Where(f => f.world == world).GroupBy(f => f.building.PrefabID().Name)
                        .OrderByDescending(g => g.Count()).Select(g => new JProperty(g.Key, g.Count()))),
                }));
            return new JObject
            {
                ["matching"] = found.Count,
                ["shown"] = Math.Min(limit, found.Count),
                ["buildings"] = new JArray(found.Take(limit).Select(f =>
                {
                    JObject item = DescribeObject(f.building.gameObject, f.world);
                    item["world"] = f.world.id;
                    return item;
                })),
            };
        }

        /// <summary>A transformer also has a Battery component for its input side; that is not storage.</summary>
        private static bool IsStorage(Battery battery) => battery != null && battery.GetComponent<PowerTransformer>() == null;

        private static JToken Power(JObject args)
        {
            CircuitManager circuits = Game.Instance.circuitManager;
            var result = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                List<Battery> batteries = Components.Batteries.GetWorldItems(world.id);
                List<Generator> generators = Components.Generators.GetWorldItems(world.id);
                List<EnergyConsumer> consumers = Components.EnergyConsumers.GetWorldItems(world.id);
                IEnumerable<ushort> ids = batteries.Select(b => b.CircuitID).Concat(generators.Select(g => g.CircuitID)).Concat(consumers.Select(c => c.CircuitID))
                    .Where(id => id != CircuitManager.INVALID_ID).Distinct().OrderBy(id => id);
                var list = new JArray();
                foreach (ushort id in ids)
                {
                    List<Battery> storage = batteries.Where(b => b.CircuitID == id && IsStorage(b)).ToList();
                    var item = new JObject
                    {
                        ["circuit"] = id,
                        ["using_w"] = Num(circuits.GetWattsUsedByCircuit(id), 0),
                        ["needs_if_all_active_w"] = Num(circuits.GetWattsNeededWhenActive(id), 0),
                        ["generating_w"] = Num(circuits.GetWattsGeneratedByCircuit(id), 0),
                        ["could_generate_w"] = Num(circuits.GetPotentialWattsGeneratedByCircuit(id), 0),
                        ["wire_limit_w"] = Num(circuits.GetMaxSafeWattageForCircuit(id), 0),
                        ["generators"] = CountNames(generators.Where(g => g.CircuitID == id)),
                        ["consumers"] = CountNames(consumers.Where(c => c.CircuitID == id)),
                    };
                    if (storage.Count > 0)
                    {
                        item["battery_kj"] = Num(storage.Sum(b => b.JoulesAvailable) / 1000f);
                        item["battery_capacity_kj"] = Num(storage.Sum(b => b.Capacity) / 1000f);
                    }
                    list.Add(item);
                }
                result.Add(new JObject { ["world"] = world.id, ["name"] = WorldName(world), ["circuits"] = list });
            }
            return result;
        }

        private static JObject CountNames<T>(IEnumerable<T> parts) where T : KMonoBehaviour =>
            new JObject(parts.GroupBy(p => p.PrefabID().Name).OrderByDescending(g => g.Count()).Select(g => new JProperty(g.Key, g.Count())));

        private static JToken Geysers(JObject args)
        {
            var result = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                foreach (Geyser geyser in Components.Geysers.GetItems(world.id))
                {
                    int cell = Grid.PosToCell(geyser);
                    if (!Grid.IsVisible(cell)) continue;
                    GeyserConfigurator.GeyserInstanceConfiguration output = geyser.configuration;
                    bool analyzed = geyser.GetComponent<Studyable>().Studied;
                    var item = new JObject { ["id"] = geyser.GetComponent<KPrefabID>().InstanceID, ["name"] = Clean(geyser.GetProperName()), ["world"] = world.id };
                    PutPosition(item, world, cell);
                    item["buried"] = geyser.TryGetComponent(out Uncoverable cover) && !cover.IsUncovered;
                    item["analyzed"] = analyzed;
                    item["element"] = output.GetElement().ToString();
                    item["temperature_c"] = Celsius(output.GetTemperature());
                    item["erupting_kg_per_s"] = Num(output.GetEmitRate(), 2);
                    item["erupts_s"] = Num(output.GetOnDuration(), 0);
                    item["every_s"] = Num(output.GetIterationLength(), 0);
                    // The game hides the long cycle until a Duplicant has analyzed the geyser.
                    if (analyzed)
                    {
                        item["average_kg_per_s"] = Num(output.GetAverageEmission(), 3);
                        item["active_cycles"] = Cycles(output.GetYearOnDuration());
                        item["of_every_cycles"] = Cycles(output.GetYearLength());
                        float activeLeft = geyser.RemainingActiveTime();
                        item[activeLeft > 0f ? "dormant_in_cycles" : "active_in_cycles"] = Cycles(activeLeft > 0f ? activeLeft : geyser.RemainingDormantTime());
                    }
                    item["status"] = StatusItems(geyser.gameObject);
                    result.Add(item);
                }
            }
            return result;
        }

        private static JToken Production(JObject args)
        {
            string query = Text(args, "query");
            var result = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                foreach (ComplexFabricator fabricator in Components.ComplexFabricators.GetWorldItems(world.id))
                {
                    if (query != null && !Has(fabricator.PrefabID().Name, query) && !Has(Clean(fabricator.GetProperName()), query)) continue;
                    JObject item = DescribeObject(fabricator.gameObject, world);
                    item["world"] = world.id;
                    item["making"] = fabricator.CurrentWorkingOrder == null ? null : Clean(fabricator.CurrentWorkingOrder.GetUIName(false));
                    item["queue"] = new JArray(fabricator.GetRecipes().Select(r => (recipe: r, count: fabricator.GetRecipeQueueCount(r))).Where(q => q.count != 0)
                        .Select(q => new JObject
                        {
                            ["recipe"] = q.recipe.id, ["name"] = Clean(q.recipe.GetUIName(false)),
                            ["count"] = q.count == ComplexFabricator.QUEUE_INFINITE ? (JToken)"forever" : q.count,
                        }));
                    result.Add(item);
                }
            }
            return result;
        }

        private static JToken Life(JObject args)
        {
            string query = Text(args, "query");
            var result = new JArray();
            foreach (WorldContainer world in WantedWorlds(args))
            {
                bool Wanted(KMonoBehaviour thing) => thing != null && Grid.IsVisible(Grid.PosToCell(thing))
                    && (query == null || Has(thing.PrefabID().Name, query) || Has(Clean(thing.GetProperName()), query));
                var critters = Components.Brains.GetWorldItems(world.id).OfType<CreatureBrain>().Where(Wanted).GroupBy(c => c.PrefabID().Name)
                    .Select(g =>
                    {
                        var item = new JObject
                        {
                            ["prefab"] = g.Key, ["name"] = Clean(g.First().GetProperName()), ["count"] = g.Count(),
                            ["wild"] = g.Count(c => c.HasTag(GameTags.Creatures.Wild)),
                        };
                        // Naming a species asks for its members one by one.
                        if (query != null) item["each"] = new JArray(g.Take(50).Select(c => DescribeObject(c.gameObject, world)));
                        return item;
                    });
                var plants = Components.Crops.GetWorldItems(world.id).Where(Wanted).GroupBy(c => c.PrefabID().Name)
                    .Select(g =>
                    {
                        List<Growing> growing = g.Select(c => c.GetComponent<Growing>()).Where(p => p != null).ToList();
                        List<WiltCondition> wilting = g.Select(c => c.GetComponent<WiltCondition>()).Where(w => w != null && w.IsWilting()).ToList();
                        var item = new JObject
                        {
                            ["prefab"] = g.Key, ["name"] = Clean(g.First().GetProperName()), ["count"] = g.Count(),
                            ["wild"] = growing.Count(p => p.IsWildPlanted()),
                            ["grown"] = growing.Count(p => p.IsGrown()),
                            ["wilting"] = wilting.Count,
                            ["wilting_because"] = new JArray(wilting.Select(w => Clean(w.WiltCausesString())).Distinct().Take(5)),
                        };
                        if (query != null) item["each"] = new JArray(g.Take(50).Select(c => DescribeObject(c.gameObject, world)));
                        return item;
                    });
                result.Add(new JObject { ["world"] = world.id, ["name"] = WorldName(world), ["critters"] = new JArray(critters), ["plants"] = new JArray(plants) });
            }
            return result;
        }
    }
}
