using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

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
            var crafts = Components.Clustercrafts.Items;
            for (int i = 0; i < crafts.Count; i++)
            {
                Clustercraft craft = crafts[i];
                if (craft == null || query != null && !Has(craft.Name, query)) continue;
                CraftModuleInterface parts = craft.ModuleInterface;
                string atPlace = HexPlace(craft.Location);
                var item = new JObject { ["name"] = Clean(craft.Name), ["status"] = craft.Status.ToString(), ["at"] = HexText(craft.Location, atPlace) };
                if (parts.CurrentPad != null)
                {
                    WorldContainer padWorld = parts.CurrentPad.GetMyWorld();
                    string padWorldName = WorldName(padWorld);
                    Grid.CellToXY(Grid.PosToCell(parts.CurrentPad), out int gx, out int gy);
                    int px = gx - padWorld.WorldOffset.x, py = gy - padWorld.WorldOffset.y;
                    string padName = Clean(parts.CurrentPad.GetProperName());
                    item["pad"] = string.Equals(padWorldName, atPlace, StringComparison.Ordinal)
                        ? $"{padName} ({px},{py})"
                        : $"{padName} @ {padWorldName} ({px},{py})";
                }
                ClusterGridEntity orbiting = craft.GetOrbitAsteroid();
                if (parts.CurrentPad == null && orbiting != null && ClusterGrid.Instance.IsVisible(orbiting)) item["orbiting"] = Clean(orbiting.Name);

                if (craft.Destination != craft.Location) item["dest"] = HexText(craft.Destination, HexPlace(craft.Destination));
                ClusterTraveler traveler = craft.GetComponent<ClusterTraveler>();
                if (traveler.IsTraveling())
                {
                    item["hexes_left"] = traveler.RemainingTravelNodes();
                    item["eta_cycles"] = Cycles(traveler.TravelETA());
                }
                ClusterDestinationSelector selector = parts.GetClusterDestinationSelector();
                if (selector is RocketClusterDestinationSelector rocket && rocket.Repeat) item["round_trip"] = true;
                item["range"] = parts.RangeInTiles;
                RocketEngineCluster engine = parts.GetEngine();
                if (engine != null)
                {
                    item["fuel"] = $"{engine.fuelTag.Name} {Num(parts.FuelRemaining, 0)}/{Num(parts.FuelCapacity, 0)} kg ({Num(parts.FuelPerHex)}/hex)";
                    if (engine.requireOxidizer) item["ox_kg"] = Num(parts.OxidizerPowerRemaining, 0);
                }
                item["height"] = parts.RocketHeight;
                item["modules"] = CompactModules(parts.ClusterModules);

                var cargo = new JArray();
                foreach (CargoBayCluster bay in craft.GetAllCargoBays())
                {
                    string summary = $"{bay.storageType} {Num(bay.AmountStored, 0)}/{Num(bay.UserMaxCapacity, 0)} kg";
                    string contents = ContentsSummary(bay.storage);
                    cargo.Add(contents.Length > 0 ? $"{summary}: {contents}" : summary);
                }
                if (cargo.Count > 0) item["cargo"] = cargo;

                WorldContainer interior = parts.GetInteriorWorld();
                if (interior != null)
                {
                    item["interior"] = interior.id;
                    List<MinionIdentity> aboardList = Components.LiveMinionIdentities.GetWorldItems(interior.id);
                    if (aboardList.Count > 0)
                    {
                        var aboard = new JArray();
                        for (int j = 0; j < aboardList.Count; j++) aboard.Add(Clean(aboardList[j].GetProperName()));
                        item["aboard"] = aboard;
                    }
                }
                PassengerRocketModule cabin = parts.GetPassengerModule();
                if (cabin != null)
                {
                    var crew = new JArray();
                    foreach (IAssignableIdentity member in cabin.GetComponent<AssignmentGroupController>().GetMembers())
                        crew.Add(Clean(member.GetProperName()));
                    if (crew.Count > 0) item["crew"] = crew;
                }
                if (craft.Status == Clustercraft.CraftStatus.Grounded)
                {
                    if (craft.LaunchRequested) item["launch_requested"] = true;
                    if (craft.CheckReadyToLaunch()) item["ready_to_launch"] = true;
                    else
                    {
                        JArray notReady = LaunchProblems(parts);
                        if (notReady.Count > 0) item["not_ready"] = notReady;
                    }
                }
                result.Add(item);
            }
            return result;
        }

        /// <summary>Preserves stack order while collapsing consecutive identical modules (e.g. "Artifact Transport Module x3").</summary>
        private static JArray CompactModules(IList<Ref<RocketModuleCluster>> modules)
        {
            var result = new JArray();
            string prev = null;
            int run = 0;
            for (int i = 0; i < modules.Count; i++)
            {
                string name = Clean(modules[i].Get().GetProperName());
                if (name == prev) { run++; continue; }
                if (prev != null) result.Add(run > 1 ? $"{prev} x{run}" : prev);
                prev = name;
                run = 1;
            }
            if (prev != null) result.Add(run > 1 ? $"{prev} x{run}" : prev);
            return result;
        }

        private static JArray LaunchProblems(CraftModuleInterface parts)
        {
            var problems = new JArray();
            var conditions = new List<ProcessCondition>();
            for (int i = 0; i < LaunchChecks.Length; i++) parts.PopulateConditionSet(LaunchChecks[i], conditions);
            for (int i = 0; i < conditions.Count; i++)
            {
                ProcessCondition condition = conditions[i];
                ProcessCondition.Status status = condition.EvaluateCondition();
                if (status == ProcessCondition.Status.Ready || !condition.ShowInUI()) continue;
                string what = Clean(condition.GetStatusMessage(status));
                problems.Add(status == ProcessCondition.Status.Warning ? $"Warning: {what}" : what);
            }
            return problems;
        }

        private static (int total, int inFlight, JArray problems) RocketOverview()
        {
            var problems = new JArray();
            if (!DlcManager.IsExpansion1Active() || ClusterGrid.Instance == null) return (0, 0, problems);
            var crafts = Components.Clustercrafts.Items;
            int total = 0, inFlight = 0;
            for (int i = 0; i < crafts.Count; i++)
            {
                Clustercraft craft = crafts[i];
                if (craft == null) continue;
                total++;
                CraftModuleInterface parts = craft.ModuleInterface;
                var reasons = new JArray();
                if (craft.Status == Clustercraft.CraftStatus.InFlight)
                {
                    inFlight++;
                    if (parts.RangeInTiles <= 0) reasons.Add("out of fuel");
                    ClusterTraveler traveler = craft.GetComponent<ClusterTraveler>();
                    if (!traveler.IsTraveling() && craft.GetOrbitAsteroid() == null) reasons.Add("idle in deep space");
                }
                else if (craft.Status == Clustercraft.CraftStatus.Grounded)
                {
                    if (craft.LaunchRequested && !craft.CheckReadyToLaunch())
                    {
                        JArray blockers = LaunchProblems(parts);
                        reasons.Add(blockers.Count > 0 ? $"launch blocked ({string.Join(", ", blockers)})" : "launch blocked");
                    }
                    if (parts.CurrentPad != null && HasProblem(parts.CurrentPad.gameObject))
                    {
                        JArray padStatus = ProblemStatusItems(parts.CurrentPad.gameObject);
                        reasons.Add(padStatus.Count > 0 ? $"pad: {string.Join(", ", padStatus)}" : "pad problem");
                    }
                }
                WorldContainer interior = parts.GetInteriorWorld();
                if (interior != null)
                {
                    JArray interiorProblems = Problems(interior);
                    for (int p = 0; p < interiorProblems.Count; p++)
                    {
                        var prob = (JObject)interiorProblems[p];
                        reasons.Add($"interior {prob["what"]}: {prob["detail"]}");
                    }
                }
                if (reasons.Count > 0)
                    problems.Add(new JObject { ["name"] = Clean(craft.Name), ["status"] = craft.Status.ToString(), ["why"] = reasons });
            }
            return (total, inFlight, problems);
        }

        private static JArray Contents(Storage storage)
        {
            var masses = new Dictionary<string, float>(StringComparer.Ordinal);
            List<GameObject> items = storage.items;
            for (int i = 0; i < items.Count; i++)
            {
                GameObject item = items[i];
                if (item == null) continue;
                string id = item.PrefabID().Name;
                float mass = item.GetComponent<PrimaryElement>().Mass;
                masses[id] = masses.TryGetValue(id, out float existing) ? existing + mass : mass;
            }
            var result = new JArray();
            foreach (KeyValuePair<string, float> pair in masses)
                result.Add(new JObject { ["id"] = pair.Key, ["kg"] = Num(pair.Value) });
            return result;
        }

        private static string ContentsSummary(Storage storage)
        {
            var masses = new Dictionary<string, float>(StringComparer.Ordinal);
            List<GameObject> items = storage.items;
            for (int i = 0; i < items.Count; i++)
            {
                GameObject item = items[i];
                if (item == null) continue;
                string id = item.PrefabID().Name;
                float mass = item.GetComponent<PrimaryElement>().Mass;
                masses[id] = masses.TryGetValue(id, out float existing) ? existing + mass : mass;
            }
            if (masses.Count == 0) return "";
            var parts = new List<string>(masses.Count);
            foreach (KeyValuePair<string, float> pair in masses)
                parts.Add($"{pair.Key} {Num(pair.Value, pair.Value >= 100f ? 0 : 1)}");
            parts.Sort(StringComparer.Ordinal);
            return string.Join(", ", parts);
        }

        private static string HexPlace(AxialI location)
        {
            ClusterGrid grid = ClusterGrid.Instance;
            if (grid.cellContents.TryGetValue(location, out List<ClusterGridEntity> entities) && grid.IsCellVisible(location))
            {
                for (int i = 0; i < entities.Count; i++)
                {
                    ClusterGridEntity entity = entities[i];
                    if (entity.IsVisible && (entity.Layer == EntityLayer.Asteroid || entity.Layer == EntityLayer.POI))
                        return Clean(entity.Name);
                }
            }
            return null;
        }

        private static string HexText(AxialI location, string place) =>
            place != null ? $"{location.Q},{location.R} ({place})" : $"{location.Q},{location.R}";

        private static JToken Starmap(JObject args)
        {
            NeedSpacedOut();
            WorldContainer from = FindWorld(args) ?? ClusterManager.Instance.GetStartWorld();
            AxialI origin = from.GetMyWorldLocation();
            ClusterGrid grid = ClusterGrid.Instance;
            var places = new List<(int distance, JObject item)>();
            int revealed = 0;
            JArray revealedHexes = Flag(args, "hexes") ? new JArray() : null; // For the picture; too long to read.

            foreach (KeyValuePair<AxialI, List<ClusterGridEntity>> cell in grid.cellContents)
            {
                AxialI location = cell.Key;
                if (!grid.IsCellVisible(location)) continue;
                revealed++;
                revealedHexes?.Add(new JArray(location.Q, location.R));
                List<ClusterGridEntity> entities = cell.Value;
                if (entities == null || entities.Count == 0) continue;

                int distance = AxialUtil.GetDistance(origin, location);
                string hex = $"{location.Q},{location.R}";
                JObject primary = null;
                JObject looseContents = null;
                string looseName = null;

                for (int i = 0; i < entities.Count; i++)
                {
                    ClusterGridEntity entity = entities[i];
                    if (!entity.IsVisible || entity.Layer == EntityLayer.Craft || entity.Layer == EntityLayer.FX || entity.Layer == EntityLayer.Telescope) continue;

                    if (entity.TryGetComponent(out StarmapHexCellInventory loose))
                    {
                        if (loose.Items == null || loose.Items.Count == 0) continue;
                        looseContents = SumLooseItems(loose.Items);
                        looseName = Clean(entity.Name);
                        continue;
                    }

                    string kind = entity.Layer.ToString();
                    var item = new JObject
                    {
                        ["hex"] = hex, ["name"] = Clean(entity.Name), ["kind"] = kind, ["dist"] = distance,
                    };
                    if (entity.TryGetComponent(out WorldContainer world))
                    {
                        if (world.IsDiscovered) item["world"] = world.id;
                        else item["kind"] = kind + " (undiscovered)";
                    }
                    HarvestablePOIStates.Instance harvest = entity.GetSMI<HarvestablePOIStates.Instance>();
                    if (harvest != null)
                    {
                        Dictionary<SimHashes, float> weights = harvest.configuration.GetElementsWithWeights();
                        float total = 0f;
                        foreach (float w in weights.Values) total += w;
                        item["harvest_kg"] = $"{Num(harvest.poiCapacity, 0)}/{Num(harvest.configuration.GetMaxCapacity(), 0)}";
                        item["recharge_cyc"] = Cycles(harvest.configuration.GetRechargeTime(), 0);
                        var elements = new JObject();
                        foreach (KeyValuePair<SimHashes, float> w in weights)
                            elements[w.Key.ToString()] = Num(total > 0f ? w.Value / total * 100f : 0f);
                        item["elements_pct"] = elements;
                    }
                    places.Add((distance, item));
                    if (primary == null) primary = item;
                }

                if (looseContents != null)
                {
                    if (primary != null) primary["loose"] = looseContents;
                    else
                    {
                        places.Add((distance, new JObject
                        {
                            ["hex"] = hex, ["name"] = looseName, ["kind"] = "Debri", ["dist"] = distance,
                            ["loose"] = looseContents,
                        }));
                    }
                }
            }

            places.Sort((a, b) => a.distance.CompareTo(b.distance));
            var sorted = new JArray();
            for (int i = 0; i < places.Count; i++) sorted.Add(places[i].item);

            var result = new JObject
            {
                ["from"] = WorldName(from),
                ["revealed"] = $"{revealed}/{grid.cellContents.Count}",
                ["places"] = sorted,
            };
            if (revealedHexes != null) result["hexes"] = revealedHexes;
            return result;
        }

        private static JObject SumLooseItems(List<StarmapHexCellInventory.SerializedItem> items)
        {
            var totals = new Dictionary<string, float>(items.Count, StringComparer.Ordinal);
            for (int i = 0; i < items.Count; i++)
            {
                StarmapHexCellInventory.SerializedItem entry = items[i];
                string id = entry.ID.Name;
                totals[id] = totals.TryGetValue(id, out float existing) ? existing + entry.Mass : entry.Mass;
            }
            var result = new JObject();
            foreach (KeyValuePair<string, float> pair in totals)
                result[pair.Key] = Num(pair.Value, pair.Value >= 100f ? 0 : 1);
            return result;
        }
    }
}
