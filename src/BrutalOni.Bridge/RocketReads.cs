using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private static readonly ProcessCondition.ProcessConditionType[] LaunchChecks =
        {
            ProcessCondition.ProcessConditionType.RocketFlight, ProcessCondition.ProcessConditionType.RocketPrep,
            ProcessCondition.ProcessConditionType.RocketStorage, ProcessCondition.ProcessConditionType.RocketBoard,
        };

        private static void NeedSpacedOut()
        {
            if (!DlcManager.IsExpansion1Active() || ClusterGrid.Instance == null) throw new BridgeException("This needs a Spaced Out colony.");
        }

        private static JToken Rockets(JObject args)
        {
            NeedSpacedOut();
            string query = Text(args, "query");
            var result = new JArray();
            foreach (Clustercraft craft in Components.Clustercrafts)
            {
                if (craft == null || query != null && !Has(craft.Name, query)) continue;
                CraftModuleInterface parts = craft.ModuleInterface;
                var item = new JObject { ["name"] = Clean(craft.Name), ["status"] = craft.Status.ToString(), ["at"] = Hex(craft.Location) };
                if (parts.CurrentPad != null)
                {
                    WorldContainer padWorld = parts.CurrentPad.GetMyWorld();
                    var pad = new JObject { ["name"] = Clean(parts.CurrentPad.GetProperName()), ["world"] = WorldName(padWorld) };
                    PutPosition(pad, padWorld, Grid.PosToCell(parts.CurrentPad));
                    item["pad"] = pad;
                }
                ClusterGridEntity orbiting = craft.GetOrbitAsteroid();
                if (parts.CurrentPad == null && orbiting != null && ClusterGrid.Instance.IsVisible(orbiting)) item["orbiting"] = Clean(orbiting.Name);

                item["destination"] = Hex(craft.Destination);
                ClusterTraveler traveler = craft.GetComponent<ClusterTraveler>();
                if (traveler.IsTraveling())
                {
                    item["hexes_left"] = traveler.RemainingTravelNodes();
                    item["eta_cycles"] = Cycles(traveler.TravelETA());
                }
                RoundTrip(item, parts);
                item["range_hexes_now"] = parts.RangeInTiles;
                RocketEngineCluster engine = parts.GetEngine();
                if (engine != null)
                {
                    item["engine"] = Clean(engine.GetProperName());
                    item["fuel"] = new JObject { ["id"] = engine.fuelTag.Name, ["kg"] = Num(parts.FuelRemaining, 0), ["capacity_kg"] = Num(parts.FuelCapacity, 0) };
                    if (engine.requireOxidizer) item["oxidizer_power_kg"] = Num(parts.OxidizerPowerRemaining, 0);
                    item["fuel_kg_per_hex"] = Num(parts.FuelPerHex);
                }
                item["height"] = parts.RocketHeight;
                item["modules"] = new JArray(parts.ClusterModules.Select(m => Clean(m.Get().GetProperName())));
                item["cargo"] = new JArray(craft.GetAllCargoBays().Select(bay => new JObject
                {
                    ["type"] = bay.storageType.ToString(),
                    ["kg"] = Num(bay.AmountStored, 0),
                    ["capacity_kg"] = Num(bay.UserMaxCapacity, 0),
                    ["contents"] = Contents(bay.storage),
                }));
                WorldContainer interior = parts.GetInteriorWorld();
                if (interior != null)
                {
                    item["interior_world"] = interior.id;
                    item["aboard"] = new JArray(Components.LiveMinionIdentities.GetWorldItems(interior.id).Select(d => Clean(d.GetProperName())));
                }
                PassengerRocketModule cabin = parts.GetPassengerModule();
                if (cabin != null)
                    item["crew_assigned"] = new JArray(cabin.GetComponent<AssignmentGroupController>().GetMembers().Select(c => Clean(c.GetProperName())));
                if (craft.Status == Clustercraft.CraftStatus.Grounded)
                {
                    item["launch_requested"] = craft.LaunchRequested;
                    item["ready_to_launch"] = craft.CheckReadyToLaunch();
                    item["not_ready"] = LaunchProblems(parts);
                }
                result.Add(item);
            }
            return result;
        }

        private static void RoundTrip(JObject item, CraftModuleInterface parts)
        {
            ClusterDestinationSelector selector = parts.GetClusterDestinationSelector();
            if (selector is RocketClusterDestinationSelector rocket) item["round_trip"] = rocket.Repeat;
        }

        private static JArray LaunchProblems(CraftModuleInterface parts)
        {
            var problems = new JArray();
            var conditions = new List<ProcessCondition>();
            foreach (ProcessCondition.ProcessConditionType type in LaunchChecks) parts.PopulateConditionSet(type, conditions);
            foreach (ProcessCondition condition in conditions)
            {
                ProcessCondition.Status status = condition.EvaluateCondition();
                if (status == ProcessCondition.Status.Ready || !condition.ShowInUI()) continue;
                problems.Add(new JObject { ["level"] = status.ToString(), ["what"] = Clean(condition.GetStatusMessage(status)) });
            }
            return problems;
        }

        private static JArray Contents(Storage storage) => new JArray(storage.items.Where(i => i != null)
            .GroupBy(i => i.PrefabID())
            .Select(g => new JObject { ["id"] = g.Key.Name, ["kg"] = Num(g.Sum(i => i.GetComponent<PrimaryElement>().Mass)) }));

        private static JObject Hex(AxialI location)
        {
            var hex = new JObject { ["q"] = location.Q, ["r"] = location.R };
            ClusterGridEntity place = ClusterGrid.Instance.IsValidCell(location)
                ? ClusterGrid.Instance.GetVisibleEntitiesAtCell(location).FirstOrDefault(e => e.Layer == EntityLayer.Asteroid || e.Layer == EntityLayer.POI)
                : null;
            if (place != null) hex["place"] = Clean(place.Name);
            return hex;
        }

        private static JToken Starmap(JObject args)
        {
            NeedSpacedOut();
            WorldContainer from = FindWorld(args) ?? ClusterManager.Instance.GetStartWorld();
            AxialI origin = from.GetMyWorldLocation();
            var places = new List<(int distance, JObject item)>();
            int revealed = 0;
            foreach (AxialI location in ClusterGrid.Instance.cellContents.Keys)
            {
                if (!ClusterGrid.Instance.IsCellVisible(location)) continue;
                revealed++;
                foreach (ClusterGridEntity entity in ClusterGrid.Instance.GetVisibleEntitiesAtCell(location))
                {
                    if (entity.Layer == EntityLayer.Craft || entity.Layer == EntityLayer.FX || entity.Layer == EntityLayer.Telescope) continue;
                    int distance = AxialUtil.GetDistance(origin, location);
                    var item = new JObject
                    {
                        ["name"] = Clean(entity.Name), ["kind"] = entity.Layer.ToString(),
                        ["q"] = location.Q, ["r"] = location.R, ["hexes_away"] = distance,
                    };
                    if (entity.TryGetComponent(out WorldContainer world)) item["world"] = world.IsDiscovered ? (JToken)world.id : "not discovered yet";
                    if (entity.TryGetComponent(out StarmapHexCellInventory loose))
                        item["contents_kg"] = new JObject(loose.Items.GroupBy(i => i.ID.Name).Select(g => new JProperty(g.Key, Num(g.Sum(i => i.Mass)))));
                    HarvestablePOIStates.Instance harvest = entity.GetSMI<HarvestablePOIStates.Instance>();
                    if (harvest != null)
                    {
                        Dictionary<SimHashes, float> weights = harvest.configuration.GetElementsWithWeights();
                        float total = weights.Values.Sum();
                        item["harvestable_kg_now"] = Num(harvest.poiCapacity, 0);
                        item["harvestable_kg_max"] = Num(harvest.configuration.GetMaxCapacity(), 0);
                        item["full_recharge_cycles"] = Cycles(harvest.configuration.GetRechargeTime());
                        item["elements_percent"] = new JObject(weights.Select(w => new JProperty(w.Key.ToString(), Num(w.Value / total * 100f))));
                    }
                    places.Add((distance, item));
                }
            }
            return new JObject
            {
                ["distances_from"] = WorldName(from),
                ["revealed_hexes"] = revealed,
                ["total_hexes"] = ClusterGrid.Instance.cellContents.Count,
                ["places"] = new JArray(places.OrderBy(p => p.distance).Select(p => p.item)),
            };
        }
    }
}
