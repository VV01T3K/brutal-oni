using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using Klei.AI;
using Newtonsoft.Json.Linq;
using TUNING;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private sealed class TripCheck
        {
            internal string Name;
            internal string Status; // pass, fail, warn, unknown, not_needed
            internal string Have;
            internal string Need;
            internal string Margin;
            internal float? RunsOutCycles;
            internal string Add;

            internal JObject ToJson()
            {
                var obj = new JObject
                {
                    ["name"] = Name,
                    ["status"] = Status,
                    ["have"] = Have ?? "",
                    ["need"] = Need ?? "",
                    ["margin"] = Margin ?? "",
                };
                if (RunsOutCycles.HasValue) obj["runs_out_cyc"] = Num(RunsOutCycles.Value, 2);
                if (!string.IsNullOrEmpty(Add)) obj["add"] = Add;
                return obj;
            }
        }

        private static float Float(JObject args, string key, float fallback, float min, float max)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return fallback;
            if (value.Type != JTokenType.Float && value.Type != JTokenType.Integer)
                throw new BridgeException($"'{key}' must be a number.");
            float number = value.Value<float>();
            if (float.IsNaN(number) || float.IsInfinity(number) || number < min || number > max)
                throw new BridgeException($"'{key}' must be from {min} to {max}.");
            return number;
        }

        private static Clustercraft FindRocket(JObject args)
        {
            string query = Text(args, "rocket") ?? Text(args, "query");
            var crafts = Components.Clustercrafts.Items;
            if (crafts.Count == 0) throw new BridgeException("There are no rockets.");
            if (query == null)
            {
                if (crafts.Count == 1 && crafts[0] != null) return crafts[0];
                string names = string.Join(", ", crafts.Where(c => c != null).Select(c => Clean(c.Name)));
                throw new BridgeException($"Specify 'rocket'. Rockets: {names}.");
            }
            Clustercraft exact = null;
            Clustercraft partial = null;
            int partialCount = 0;
            for (int i = 0; i < crafts.Count; i++)
            {
                Clustercraft c = crafts[i];
                if (c == null) continue;
                string name = Clean(c.Name);
                if (string.Equals(name, query, StringComparison.OrdinalIgnoreCase)) exact = c;
                if (Has(name, query)) { partial = c; partialCount++; }
            }
            if (exact != null) return exact;
            if (partialCount == 1) return partial;
            string all = string.Join(", ", crafts.Where(c => c != null).Select(c => Clean(c.Name)));
            throw new BridgeException($"{(partialCount == 0 ? "No" : "More than one")} rocket matches '{query}'. Rockets: {all}.");
        }

        private static bool TryResolveHex(JToken token, out AxialI hex, out string label, out string error)
        {
            hex = AxialI.INVALID;
            label = null;
            error = null;
            if (token == null || token.Type == JTokenType.Null) return false;
            ClusterGrid grid = ClusterGrid.Instance;

            if (token is JObject obj && obj["q"] != null && obj["r"] != null)
            {
                int q = obj["q"].Value<int>();
                int r = obj["r"].Value<int>();
                hex = new AxialI(q, r);
                if (!grid.IsValidCell(hex)) { error = $"Hex ({q},{r}) is outside the starmap."; return false; }
                label = HexLabel(hex);
                return true;
            }

            string text = token.ToString().Trim();
            if (text.Length == 0) return false;

            // "q,r" coordinate syntax.
            int comma = text.IndexOf(',');
            if (comma > 0 && int.TryParse(text.Substring(0, comma).Trim(), out int pq) &&
                int.TryParse(text.Substring(comma + 1).Trim(), out int pr))
            {
                hex = new AxialI(pq, pr);
                if (!grid.IsValidCell(hex)) { error = $"Hex ({pq},{pr}) is outside the starmap."; return false; }
                label = HexLabel(hex);
                return true;
            }

            // World id or exact/partial name among known worlds.
            List<WorldContainer> known = KnownWorlds();
            bool byId = int.TryParse(text, out int worldId);
            for (int i = 0; i < known.Count; i++)
            {
                WorldContainer w = known[i];
                if (w.IsModuleInterior) continue;
                if (byId ? w.id == worldId : string.Equals(WorldName(w), text, StringComparison.OrdinalIgnoreCase))
                {
                    hex = w.GetMyWorldLocation();
                    label = WorldName(w);
                    return true;
                }
            }

            // Revealed Asteroid or POI on the starmap.
            AxialI matchHex = AxialI.INVALID;
            string matchName = null;
            int matches = 0;
            foreach (KeyValuePair<AxialI, List<ClusterGridEntity>> cell in grid.cellContents)
            {
                if (!grid.IsCellVisible(cell.Key) || cell.Value == null) continue;
                for (int i = 0; i < cell.Value.Count; i++)
                {
                    ClusterGridEntity entity = cell.Value[i];
                    if (!entity.IsVisible || (entity.Layer != EntityLayer.Asteroid && entity.Layer != EntityLayer.POI)) continue;
                    string name = Clean(entity.Name);
                    if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase))
                    {
                        hex = cell.Key;
                        label = name;
                        return true;
                    }
                    if (Has(name, text))
                    {
                        matchHex = cell.Key;
                        matchName = name;
                        matches++;
                    }
                }
            }
            if (matches == 1) { hex = matchHex; label = matchName; return true; }
            error = matches == 0
                ? $"No revealed place or world matches '{text}' (use a revealed name, world id, or 'q,r')."
                : $"Multiple revealed places match '{text}'; specify coordinates 'q,r'.";
            return false;
        }

        private static string HexLabel(AxialI hex)
        {
            ClusterGrid grid = ClusterGrid.Instance;
            if (grid.IsCellVisible(hex))
            {
                ClusterGridEntity ast = grid.GetVisibleEntityOfLayerAtCell(hex, EntityLayer.Asteroid);
                if (ast != null) return $"{Clean(ast.Name)} ({hex.Q},{hex.R})";
                ClusterGridEntity poi = grid.GetVisibleEntityOfLayerAtCell(hex, EntityLayer.POI);
                if (poi != null) return $"{Clean(poi.Name)} ({hex.Q},{hex.R})";
            }
            return $"({hex.Q},{hex.R})";
        }

        private static List<MinionIdentity> ResolveCrew(JObject args, Clustercraft craft, WorldContainer interior, out bool customCrew, out bool extraPassengers)
        {
            customCrew = false;
            extraPassengers = false;
            var crew = new List<MinionIdentity>();
            JToken crewToken = args["crew"];
            if (crewToken != null && crewToken.Type != JTokenType.Null)
            {
                customCrew = true;
                var wanted = new List<string>();
                if (crewToken is JArray arr)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        string s = arr[i]?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(s)) wanted.Add(s);
                    }
                }
                else
                {
                    string s = crewToken.ToString().Trim();
                    if (!string.IsNullOrEmpty(s) && !string.Equals(s, "none", StringComparison.OrdinalIgnoreCase))
                        foreach (string part in s.Split(','))
                        {
                            string p = part.Trim();
                            if (p.Length > 0) wanted.Add(p);
                        }
                }

                var live = Components.LiveMinionIdentities.Items;
                for (int i = 0; i < wanted.Count; i++)
                {
                    string q = wanted[i];
                    MinionIdentity found = null;
                    int count = 0;
                    for (int j = 0; j < live.Count; j++)
                    {
                        MinionIdentity m = live[j];
                        if (m == null) continue;
                        string name = Clean(m.GetProperName());
                        if (string.Equals(name, q, StringComparison.OrdinalIgnoreCase)) { found = m; count = 1; break; }
                        if (Has(name, q)) { found = m; count++; }
                    }
                    if (count != 1)
                        throw new BridgeException($"{(count == 0 ? "No" : "More than one")} live Duplicant matches '{q}'.");
                    if (!crew.Contains(found)) crew.Add(found);
                }
                return crew;
            }

            // Default crew: aboard if in-flight; assigned if grounded (falling back to aboard).
            if (craft.Status != Clustercraft.CraftStatus.Grounded && interior != null)
            {
                List<MinionIdentity> aboard = Components.LiveMinionIdentities.GetWorldItems(interior.id);
                for (int i = 0; i < aboard.Count; i++)
                    if (aboard[i] != null) crew.Add(aboard[i]);
                return crew;
            }

            PassengerRocketModule cabin = craft.ModuleInterface.GetPassengerModule();
            if (cabin != null)
            {
                extraPassengers = cabin.CheckExtraPassengers();
                foreach (IAssignableIdentity member in cabin.GetComponent<AssignmentGroupController>().GetMembers())
                {
                    if (member is MinionAssignablesProxy proxy && proxy.GetTargetGameObject() != null &&
                        proxy.GetTargetGameObject().TryGetComponent(out MinionIdentity identity))
                        crew.Add(identity);
                }
            }
            if (crew.Count == 0 && interior != null)
            {
                List<MinionIdentity> aboard = Components.LiveMinionIdentities.GetWorldItems(interior.id);
                for (int i = 0; i < aboard.Count; i++)
                    if (aboard[i] != null) crew.Add(aboard[i]);
            }
            return crew;
        }

        private static AxialI ResolveHome(JObject args, Clustercraft craft, RocketClusterDestinationSelector selector, out string homeLabel)
        {
            if (args["home"] != null && args["home"].Type != JTokenType.Null)
            {
                if (!TryResolveHex(args["home"], out AxialI h, out homeLabel, out string err))
                    throw new BridgeException(err ?? "Invalid 'home'.");
                return h;
            }
            if (craft.Status == Clustercraft.CraftStatus.Grounded)
            {
                homeLabel = HexLabel(craft.Location);
                return craft.Location;
            }
            ClusterGrid grid = ClusterGrid.Instance;
            if (selector != null && grid.IsValidCell(selector.PreviousDestination) &&
                grid.GetVisibleEntityOfLayerAtCell(selector.PreviousDestination, EntityLayer.Asteroid) != null)
            {
                homeLabel = HexLabel(selector.PreviousDestination);
                return selector.PreviousDestination;
            }
            // Nearest visible asteroid with a usable pad, else start world.
            AxialI best = AxialI.INVALID;
            int bestDist = int.MaxValue;
            foreach (LaunchPad pad in Components.LaunchPads)
            {
                if (pad == null) continue;
                AxialI loc = pad.GetMyWorldLocation();
                if (!grid.IsCellVisible(loc)) continue;
                if (craft.CanLandAtPad(pad, out _) == Clustercraft.PadLandingStatus.CanNeverLand) continue;
                int d = AxialUtil.GetDistance(craft.Location, loc);
                if (d < bestDist) { bestDist = d; best = loc; }
            }
            if (best != AxialI.INVALID)
            {
                homeLabel = HexLabel(best);
                return best;
            }
            WorldContainer start = ClusterManager.Instance.GetStartWorld();
            AxialI startHex = start.GetMyWorldLocation();
            homeLabel = HexLabel(startHex);
            return startHex;
        }

        /// <summary>
        /// Evaluates whether a rocket can complete a round trip (out, stay, return) or safely return if already in flight.
        /// Strictly read-only; reads live game methods, attributes, storages, and tuning constants.
        /// </summary>
        private static JToken Trip(JObject args)
        {
            NeedSpacedOut();
            Clustercraft craft = FindRocket(args);
            CraftModuleInterface parts = craft.ModuleInterface;
            ClusterGrid grid = ClusterGrid.Instance;
            RocketClusterDestinationSelector selector = parts.GetClusterDestinationSelector();
            ClusterTraveler traveler = craft.GetComponent<ClusterTraveler>();
            WorldContainer interior = parts.GetInteriorWorld();
            PassengerRocketModule cabin = parts.GetPassengerModule();
            RoboPilotModule robo = parts.GetRobotPilotModule();
            RocketEngineCluster engine = parts.GetEngine();

            float stayCycles = Float(args, "stay_cycles", 0f, 0f, 1000f);
            float cargoWantedKg = Float(args, "cargo_kg", 0f, 0f, 1000000f);
            bool inFlight = craft.Status == Clustercraft.CraftStatus.InFlight || craft.Status == Clustercraft.CraftStatus.Launching;

            // Resolve home & destination.
            AxialI homeHex = ResolveHome(args, craft, selector, out string homeLabel);
            AxialI destHex = AxialI.INVALID;
            string destLabel = null;
            bool customDest = args["destination"] != null && args["destination"].Type != JTokenType.Null;
            if (customDest)
            {
                if (!TryResolveHex(args["destination"], out destHex, out destLabel, out string err))
                    throw new BridgeException(err ?? "Invalid 'destination'.");
            }
            else if (craft.Destination != craft.Location)
            {
                destHex = craft.Destination;
                destLabel = HexLabel(destHex);
            }
            else if (inFlight)
            {
                // Already at destination / orbiting: evaluate staying + returning home.
                destHex = craft.Location;
                destLabel = HexLabel(destHex);
            }

            List<MinionIdentity> crew = ResolveCrew(args, craft, interior, out bool customCrew, out bool extraPassengers);
            var standardCrew = new List<MinionIdentity>();
            var bionicCrew = new List<MinionIdentity>();
            for (int i = 0; i < crew.Count; i++)
            {
                if (crew[i].model == BionicMinionConfig.MODEL) bionicCrew.Add(crew[i]);
                else standardCrew.Add(crew[i]);
            }

            var checks = new List<TripCheck>();
            var additions = new List<string>();
            var unknowns = new List<string>();
            float minLifeSupportCycles = float.PositiveInfinity;
            string minLifeSupportWhat = null;

            // ---- 1. Pilot & Speed (Clustercraft.Speed, RocketControlStation.SetPilotSpeedMult) ----
            RocketControlStation controlStation = null;
            if (interior != null)
            {
                foreach (RocketControlStation rcs in Components.RocketControlStations)
                {
                    if (rcs != null && rcs.GetMyWorldId() == interior.id) { controlStation = rcs; break; }
                }
            }

            MinionIdentity bestPilot = null;
            float bestPilotMult = 1f;
            Database.SkillPerk pilotPerk = Db.Get().SkillPerks.CanUseRocketControlStation;
            AttributeConverter pilotConv = Db.Get().AttributeConverters.PilotingSpeed;
            for (int i = 0; i < crew.Count; i++)
            {
                MinionResume resume = crew[i].GetComponent<MinionResume>();
                if (resume != null && resume.HasPerk(pilotPerk))
                {
                    AttributeConverterInstance conv = crew[i].GetComponent<AttributeConverters>()?.GetConverter(pilotConv.Id);
                    float mult = conv != null ? Mathf.Max(1f + conv.Evaluate(), 0.1f) : 1f;
                    if (bestPilot == null || mult > bestPilotMult) { bestPilot = crew[i]; bestPilotMult = mult; }
                }
            }

            bool hasPassengerMod = cabin != null;
            bool hasRoboMod = robo != null;
            float roboDataBanksNow = hasRoboMod ? robo.GetDataBanksStored() : 0f;
            int roboPerHex = hasRoboMod ? robo.dataBankConsumption : 0;
            bool roboActiveNow = hasRoboMod && roboDataBanksNow > 1f; // Clustercraft.Speed L144

            float baseSpeed = (parts.ClusterModules.Count > 0 && craft.TotalBurden > 0f) ? craft.EnginePower / craft.TotalBurden : 0f;
            float cruiseSpeed; // distance units/sec (1 hex = ClusterGrid.NodeDistanceScale = 600 units; 1 cycle = 600s, so units/s == hex/cycle!)
            string pilotMode;
            if (hasPassengerMod && bestPilot != null && controlStation != null)
            {
                cruiseSpeed = baseSpeed * bestPilotMult; // A Robo-Pilot adds 1.5x only while its Data Banks last, so it is not counted.
                pilotMode = $"dupe ({Clean(bestPilot.GetProperName())})" + (roboActiveNow ? " + robo (its boost is not counted)" : "");
            }
            else if (hasPassengerMod && !inFlight)
            {
                // Cannot launch manned rocket without skilled pilot & control station (unless robo-pilot is also installed).
                if (hasRoboMod && roboActiveNow)
                {
                    cruiseSpeed = baseSpeed;
                    pilotMode = "robo only (no dupe pilot)";
                }
                else
                {
                    cruiseSpeed = baseSpeed * 0.5f;
                    pilotMode = "none (cannot launch without pilot)";
                }
            }
            else if (hasPassengerMod && inFlight)
            {
                // In flight without skilled pilot or control station -> 0.5x autopilot (Clustercraft.Speed L151).
                cruiseSpeed = baseSpeed * 0.5f;
                pilotMode = "autopilot (0.5x speed)";
            }
            else if (hasRoboMod)
            {
                cruiseSpeed = roboActiveNow ? baseSpeed : 0f;
                pilotMode = "robo-pilot";
            }
            else
            {
                cruiseSpeed = 0f;
                pilotMode = "none";
            }

            // The control station halves the speed whenever nobody has steered for two minutes (sleep, meals, a lost pilot).
            float slowSpeed = hasPassengerMod ? Mathf.Min(cruiseSpeed, baseSpeed * 0.5f) : cruiseSpeed;

            // Note: Clustercraft.Speed adds +0.2 * baseSpeed while controlStationBuffTimeRemaining > 0; we use unbuffed cruiseSpeed for safety.
            if (craft.controlStationBuffTimeRemaining > 0f)
                unknowns.Add($"Mission Control speed buff active ({Num(craft.controlStationBuffTimeRemaining / 600f, 2)} cyc left); trip time uses unbuffed cruise speed.");

            // ---- 2. Route, Distance & Time (ClusterGrid.GetPath, ClusterTraveler) ----
            bool destKnown = destHex != AxialI.INVALID;
            bool destVisible = destKnown && grid.IsCellVisible(destHex);
            ClusterGridEntity destAsteroid = destVisible ? grid.GetVisibleEntityOfLayerAtCell(destHex, EntityLayer.Asteroid) : null;
            ClusterGridEntity destPoi = destVisible ? grid.GetVisibleEntityOfLayerAtCell(destHex, EntityLayer.POI) : null;

            List<AxialI> outPath = null;
            List<AxialI> returnPath = null;
            string outPathFail = null;
            string returnPathFail = null;
            bool destOrbitOnly = false;
            AxialI returnStartHex = destHex;

            if (destKnown)
            {
                if (destHex == craft.Location)
                {
                    outPath = new List<AxialI>();
                }
                else
                {
                    outPath = grid.GetPath(craft.Location, destHex, selector, out outPathFail);
                    // If asteroid has no launch pad, try pathing to nearest adjacent orbit hex so we can still evaluate orbital/trailblazer missions.
                    if (outPath == null && destAsteroid != null)
                    {
                        List<AxialI> bestOrbitPath = null;
                        foreach (AxialI adj in AxialUtil.GetRing(destHex, 1))
                        {
                            if (!grid.IsValidCell(adj)) continue;
                            List<AxialI> p = grid.GetPath(craft.Location, adj, selector, out _);
                            if (p != null && (bestOrbitPath == null || p.Count < bestOrbitPath.Count))
                                bestOrbitPath = p;
                        }
                        if (bestOrbitPath != null)
                        {
                            outPath = bestOrbitPath;
                            destOrbitOnly = true;
                            returnStartHex = bestOrbitPath.Count > 0 ? bestOrbitPath[bestOrbitPath.Count - 1] : craft.Location;
                        }
                    }
                }

                if (returnStartHex == homeHex)
                    returnPath = new List<AxialI>();
                else
                    returnPath = grid.GetPath(returnStartHex, homeHex, selector, out returnPathFail);
            }

            bool routeKnown = destKnown && outPath != null && returnPath != null;
            // Without a speed the trip has no duration, so nothing that depends on time can be judged.
            bool timeKnown = routeKnown && cruiseSpeed > 0f;
            int outHexes = outPath != null ? outPath.Count : 0;
            int returnHexes = returnPath != null ? returnPath.Count : 0;
            // Without a pad the path ends in orbit; landing on a pad built there and launching again burn one hex each.
            int surfaceHexes = destOrbitOnly && crew.Count > 0 && LoadedPioneerLanders(parts) > 0 ? 2 : 0;
            int totalHexes = outHexes + returnHexes + surfaceHexes;

            // Travel time: ClusterTraveler.RemainingTravelDistance subtracts 1 hex when entering an asteroid from orbit (quickTravelToAsteroidIfInOrbit).
            // NodeDistanceScale = 600f, 1 cycle = 600s, so (distance / speed) / 600 = (distance / 600) / speed.
            float moveProgress = inFlight && traveler != null && traveler.IsTraveling() ? traveler.GetMoveProgress() : 0f;
            float outDistHexes = outHexes;
            if (outHexes > 0 && destAsteroid != null && !destOrbitOnly) outDistHexes = Mathf.Max(0f, outDistHexes - 1f);
            if (inFlight && !customDest && outDistHexes > 0f) outDistHexes = Mathf.Max(0f, outDistHexes - moveProgress);

            float returnDistHexes = returnHexes;
            ClusterGridEntity homeAsteroid = grid.IsCellVisible(homeHex) ? grid.GetVisibleEntityOfLayerAtCell(homeHex, EntityLayer.Asteroid) : null;
            if (returnHexes > 0 && homeAsteroid != null) returnDistHexes = Mathf.Max(0f, returnDistHexes - 1f);

            float outCycles = (routeKnown && cruiseSpeed > 0f) ? outDistHexes / cruiseSpeed : 0f;
            float returnCycles = (routeKnown && cruiseSpeed > 0f) ? returnDistHexes / cruiseSpeed : 0f;
            float totalCycles = outCycles + stayCycles + returnCycles;
            float totalSeconds = totalCycles * Constants.SECONDS_PER_CYCLE;
            // The same trip without anyone at the controls; supplies that only last at full speed are not certain.
            float slowCycles = timeKnown ? stayCycles + (outDistHexes + returnDistHexes) / slowSpeed : totalCycles;

            if (!destKnown)
                unknowns.Add("No destination set or given; pass 'destination' to check route, fuel, and duration.");
            else if (!destVisible)
                unknowns.Add($"Destination {destLabel} is in fog of war; hazards, pads, and POIs there are unknown.");
            else if (outPath == null)
                unknowns.Add($"No path to destination {destLabel}: {Clean(outPathFail) ?? "unreachable"}.");
            if (surfaceHexes > 0)
                unknowns.Add($"Fuel includes {surfaceHexes} hexes for landing on a new pad and launching again to bring the Trailblazer crew home.");
            if (routeKnown && cruiseSpeed <= 0f)
                unknowns.Add("The rocket has no cruise speed now, so trip time and supplies cannot be judged.");
            if (slowCycles > totalCycles + 0.01f && crew.Count > 0)
                unknowns.Add($"The trip takes {Num(totalCycles, 1)} cycles with the pilot always steering and up to {Num(slowCycles, 1)} when nobody steers; supplies are judged by both.");
            bool stillCounting = interior != null && StillCounting(interior);
            if (stillCounting)
                unknowns.Add("The game is still counting what is in the cabin; ask again in a few seconds.");
            if (destKnown && returnPath == null)
                unknowns.Add($"No return path to home {homeLabel}: {Clean(returnPathFail) ?? "unreachable"}.");

            // ---- 3. Pilot Check ----
            {
                string status;
                string add = null;
                if (hasPassengerMod)
                {
                    if (controlStation == null)
                    {
                        status = hasRoboMod && roboActiveNow ? "warn" : "fail";
                        add = "Build Rocket Control Station inside cabin";
                    }
                    else if (!controlStation.GetComponent<Operational>().IsOperational)
                    {
                        status = "fail";
                        add = "Make Rocket Control Station operational";
                    }
                    else if (bestPilot == null)
                    {
                        status = inFlight ? "warn" : (hasRoboMod && roboActiveNow ? "warn" : "fail");
                        add = "Assign a Duplicant with Rocket Piloting skill";
                    }
                    else
                    {
                        status = "pass";
                    }
                }
                else if (hasRoboMod)
                {
                    int needBanks = routeKnown ? totalHexes * roboPerHex : roboPerHex;
                    if (roboDataBanksNow >= needBanks) status = "pass";
                    else
                    {
                        status = "fail";
                        add = $"Load {Mathf.CeilToInt(needBanks - roboDataBanksNow)} Data Banks into Robo-Pilot Module";
                    }
                }
                else
                {
                    status = "fail";
                    add = "Add a Spacefarer Module or Robo-Pilot Module";
                }

                float? roboRunsOut = null;
                if (hasRoboMod && !hasPassengerMod && roboPerHex > 0 && cruiseSpeed > 0f)
                {
                    float roboHexRange = Mathf.Floor(roboDataBanksNow / roboPerHex);
                    if (routeKnown && roboHexRange < totalHexes) roboRunsOut = roboHexRange / cruiseSpeed;
                }
                checks.Add(new TripCheck
                {
                    Name = "pilot",
                    Status = status,
                    Have = pilotMode + (hasRoboMod ? $" ({Mathf.FloorToInt(roboDataBanksNow)} databanks)" : ""),
                    Need = hasPassengerMod ? "skilled pilot + control station" : (hasRoboMod ? $"{(routeKnown ? totalHexes * roboPerHex : roboPerHex)} databanks" : "pilot module"),
                    Margin = cruiseSpeed > 0f ? $"{Num(cruiseSpeed, 2)} hex/cyc" : "0 hex/cyc",
                    RunsOutCycles = roboRunsOut,
                    Add = add,
                });
                if (add != null && status == "fail") additions.Add(add);
            }

            // ---- 4. Fuel & Oxidizer Check (CraftModuleInterface) ----
            if (engine == null)
            {
                checks.Add(new TripCheck { Name = "fuel", Status = "fail", Have = "no engine", Need = "rocket engine", Margin = "0", Add = "Install a rocket engine" });
                additions.Add("Install a rocket engine");
            }
            else if (!routeKnown)
            {
                checks.Add(new TripCheck
                {
                    Name = "fuel",
                    Status = "unknown",
                    Have = $"{Num(parts.FuelRemaining, 0)}/{Num(parts.FuelCapacity, 0)} kg {engine.fuelTag.Name} ({parts.RangeInTiles} hex)",
                    Need = "unknown (no route)",
                    Margin = "unknown",
                });
            }
            else
            {
                float fuelPerHex = parts.FuelPerHex;
                float fuelNeeded = totalHexes * fuelPerHex;
                float fuelNow = parts.FuelRemaining;
                float fuelCap = parts.FuelCapacity;
                float fuelMargin = fuelNow - fuelNeeded;
                float fuelHexes = fuelPerHex > 0f ? Mathf.Floor((fuelNow + 0.001f) / fuelPerHex) : 0f;
                float? fuelRunsOut = (fuelMargin < -0.01f && cruiseSpeed > 0f) ? fuelHexes / cruiseSpeed : (float?)null;

                string fuelAdd = null;
                if (fuelMargin < -0.01f)
                {
                    float shortKg = Mathf.Ceil(-fuelMargin);
                    fuelAdd = fuelNeeded > fuelCap
                        ? $"Add {shortKg} kg {engine.fuelTag.Name} (exceeds tank cap {Num(fuelCap, 0)} kg: add fuel tank or shorter trip)"
                        : $"Load {shortKg} kg {engine.fuelTag.Name}";
                    additions.Add(fuelAdd);
                }
                checks.Add(new TripCheck
                {
                    Name = "fuel",
                    Status = fuelMargin >= -0.01f ? "pass" : "fail",
                    Have = $"{Num(fuelNow, 0)} kg {engine.fuelTag.Name} ({fuelHexes} hex)",
                    Need = $"{Num(fuelNeeded, 0)} kg ({totalHexes} hex)",
                    Margin = $"{(fuelMargin >= 0f ? "+" : "")}{Num(fuelMargin, 0)} kg ({(fuelHexes - totalHexes >= 0f ? "+" : "")}{fuelHexes - totalHexes} hex)",
                    RunsOutCycles = fuelRunsOut,
                    Add = fuelAdd,
                });

                if (engine.requireOxidizer)
                {
                    float oxNow = parts.OxidizerPowerRemaining;
                    float oxCap = parts.OxidizerCapacity;
                    float oxMargin = oxNow - fuelNeeded;
                    float oxHexes = fuelPerHex > 0f ? Mathf.Floor((oxNow + 0.001f) / fuelPerHex) : 0f;
                    float? oxRunsOut = (oxMargin < -0.01f && cruiseSpeed > 0f) ? oxHexes / cruiseSpeed : (float?)null;

                    string oxAdd = null;
                    if (oxMargin < -0.01f)
                    {
                        float shortOx = Mathf.Ceil(-oxMargin);
                        oxAdd = fuelNeeded > oxCap
                            ? $"Add {shortOx} kg oxidizer power (exceeds cap {Num(oxCap, 0)} kg: add oxidizer tank or denser oxidizer)"
                            : $"Load {shortOx} kg oxidizer power";
                        additions.Add(oxAdd);
                    }
                    checks.Add(new TripCheck
                    {
                        Name = "oxidizer",
                        Status = oxMargin >= -0.01f ? "pass" : "fail",
                        Have = $"{Num(oxNow, 0)} kg eq ({oxHexes} hex)",
                        Need = $"{Num(fuelNeeded, 0)} kg eq ({totalHexes} hex)",
                        Margin = $"{(oxMargin >= 0f ? "+" : "")}{Num(oxMargin, 0)} kg eq",
                        RunsOutCycles = oxRunsOut,
                        Add = oxAdd,
                    });
                }
            }

            // ---- 5. Oxygen & CO2 Check (OxygenBreather, BionicOxygenTankMonitor, Gas Cargo, ElementConverter) ----
            if (crew.Count == 0)
            {
                checks.Add(new TripCheck { Name = "oxygen", Status = "not_needed", Have = "unmanned", Need = "0", Margin = "n/a" });
            }
            else if (interior == null)
            {
                checks.Add(new TripCheck { Name = "oxygen", Status = "fail", Have = "no cabin", Need = "pressurized cabin", Margin = "0", Add = "Add a Spacefarer Module" });
                additions.Add("Add a Spacefarer Module");
            }
            else
            {
                float o2RatePerSec = 0f;
                var ownUse = new List<float>(); // kg/s of each Duplicant and what only they can use
                var ownTank = new List<float>();
                float bionicTankO2 = 0f;
                bool anyEmitsCo2 = false;
                for (int i = 0; i < crew.Count; i++)
                {
                    OxygenBreather ob = crew[i].GetComponent<OxygenBreather>();
                    if (ob != null) o2RatePerSec += ob.ConsumptionRate;
                    BionicOxygenTankMonitor.Instance bO2 = crew[i].GetSMI<BionicOxygenTankMonitor.Instance>();
                    ownUse.Add(ob != null ? ob.ConsumptionRate : 0f);
                    ownTank.Add(bO2 != null ? bO2.AvailableOxygen : 0f);
                    if (bO2 != null) bionicTankO2 += bO2.AvailableOxygen;
                    else anyEmitsCo2 = true; // Standard dupes emit CO2; bionics store/do not emit CO2 via BionicOxygenTankMonitor.
                }

                // Only gas the crew can get to is counted; the rest is behind walls or liquid.
                float cabinGasO2 = CabinOxygen(interior, crew, controlStation, out float sealedO2);
                if (sealedO2 > 1f)
                    unknowns.Add($"{Num(sealedO2, 0)} kg of oxygen in the cabin is behind a wall, a closed airtight door or liquid, so it is not counted as certain.");

                // Stored O2, pO2, Oxylite, suit tank O2, and O2-generator feedstocks in interior.
                float storedO2 = 0f;
                float oxyliteKg = 0f;
                float suitO2 = 0f;
                float algaeKg = 0f;
                float waterKg = 0f;
                float pdirtKg = 0f;
                float rustKg = 0f;

                if (interior.worldInventory != null)
                {
                    storedO2 += interior.worldInventory.GetAmount(SimHashes.Oxygen.CreateTag(), false);
                    storedO2 += interior.worldInventory.GetAmount(SimHashes.ContaminatedOxygen.CreateTag(), false);
                    oxyliteKg += interior.worldInventory.GetAmount(SimHashes.OxyRock.CreateTag(), false);
                    algaeKg += interior.worldInventory.GetAmount(SimHashes.Algae.CreateTag(), false);
                    waterKg += interior.worldInventory.GetAmount(SimHashes.Water.CreateTag(), false);
                    pdirtKg += interior.worldInventory.GetAmount(SimHashes.ToxicSand.CreateTag(), false);
                    rustKg += interior.worldInventory.GetAmount(SimHashes.Rust.CreateTag(), false);
                }

                // Check interior buildings: gas cargo output port, O2 converters, CO2 scrubbers/pumps, suit lockers.
                bool hasGasCargoOutPort = false;
                string portTrouble = "it has no Gas Output Port";
                bool hasCo2Removal = false;
                float converterO2Potential = 0f;
                var o2Generators = new List<string>();
                foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(interior.id))
                {
                    if (b == null) continue;
                    string pid = b.PrefabID().Name;
                    if (b.TryGetComponent(out RocketConduitStorageAccess access) && access.cargoType == CargoBay.CargoType.Gasses &&
                        access.targetLevel > 0f) // The input port has the same component, with level 0.
                    {
                        if (!LetsOxygenThrough(b)) portTrouble = "its Gas Output Port is set to another gas";
                        else if (!Works(b)) portTrouble = "its Gas Output Port is not working now (check power)";
                        else hasGasCargoOutPort = true;
                    }
                    if ((pid == "CO2Scrubber" || pid == "GasMiniPump" || pid == "GasPump" || pid == "AlgaeHabitat") && Works(b))
                        hasCo2Removal = true;

                    if (b.TryGetComponent(out SuitLocker locker))
                    {
                        KPrefabID outfit = locker.GetStoredOutfit();
                        if (outfit != null && outfit.TryGetComponent(out SuitTank tank) && tank.elementTag == GameTags.Breathable)
                            suitO2 += tank.GetTankAmount();
                    }

                    // Live ElementConverter ratios for O2-producing buildings inside the cabin.
                    if (b.TryGetComponent(out ElementConverter conv) && conv.outputElements != null && conv.consumedElements != null)
                    {
                        float o2OutRate = 0f;
                        for (int oi = 0; oi < conv.outputElements.Length; oi++)
                        {
                            if (conv.outputElements[oi].elementHash == SimHashes.Oxygen ||
                                conv.outputElements[oi].elementHash == SimHashes.ContaminatedOxygen)
                                o2OutRate += conv.outputElements[oi].massGenerationRate;
                        }
                        if (o2OutRate > 0f && conv.consumedElements.Length > 0)
                        {
                            float minSeconds = float.PositiveInfinity;
                            for (int ci = 0; ci < conv.consumedElements.Length; ci++)
                            {
                                Tag inTag = conv.consumedElements[ci].Tag;
                                float inRate = conv.consumedElements[ci].MassConsumptionRate;
                                if (inRate <= 0f) continue;
                                float avail = interior.worldInventory != null ? interior.worldInventory.GetAmount(inTag, false) : 0f;
                                // The cabin count may already hold what is in the building, so take the larger one, not the sum.
                                if (b.TryGetComponent(out Storage bStore)) avail = Mathf.Max(avail, bStore.GetAmountAvailable(inTag));
                                minSeconds = Mathf.Min(minSeconds, avail / inRate);
                            }
                            if (!float.IsInfinity(minSeconds) && minSeconds > 0f)
                            {
                                converterO2Potential = Mathf.Max(converterO2Potential, minSeconds * o2OutRate);
                                o2Generators.Add(Clean(b.GetProperName()));
                            }
                        }
                    }
                }

                // Gas Cargo Canister O2 (only usable through a working Gas Output Port and a vent, so never counted as certain).
                float cargoO2 = 0f;
                foreach (CargoBayCluster bay in craft.GetCargoBaysOfType(CargoBay.CargoType.Gasses))
                {
                    if (bay == null || bay.storage == null) continue;
                    cargoO2 += bay.storage.GetAmountAvailable(SimHashes.Oxygen.CreateTag());
                    cargoO2 += bay.storage.GetAmountAvailable(SimHashes.ContaminatedOxygen.CreateTag());
                }
                float accessibleCargoO2 = hasGasCargoOutPort ? cargoO2 : 0f;
                if (cargoO2 > 1f && !hasGasCargoOutPort)
                    unknowns.Add($"Gas Cargo Canister holds {Num(cargoO2, 0)} kg O2, but the cabin cannot get at it: {portTrouble}.");

                // Counted: what Duplicants can breathe as things are. Canisters and oxygen makers need a working vent, power and time.
                float sharedO2Kg = cabinGasO2 + oxyliteKg;
                float possibleO2Kg = sealedO2 + storedO2 + accessibleCargoO2 + converterO2Potential;
                float totalO2Kg = sharedO2Kg + bionicTankO2;
                float o2PerCycle = o2RatePerSec * Constants.SECONDS_PER_CYCLE;
                // A Bionic's tank only helps that Bionic.
                float O2Seconds(float shared) => SecondsUntilShort(ownUse, ownTank, shared);
                float o2DaysLeft = o2RatePerSec > 0f ? O2Seconds(sharedO2Kg) / Constants.SECONDS_PER_CYCLE : float.PositiveInfinity;
                float o2DaysPossible = o2RatePerSec > 0f ? O2Seconds(sharedO2Kg + possibleO2Kg) / Constants.SECONDS_PER_CYCLE : float.PositiveInfinity;
                if (o2DaysLeft < minLifeSupportCycles) { minLifeSupportCycles = o2DaysLeft; minLifeSupportWhat = "oxygen"; }

                if (!timeKnown)
                {
                    checks.Add(new TripCheck
                    {
                        Name = "oxygen",
                        Status = "unknown",
                        Have = $"{Num(totalO2Kg, 1)} kg (~{Num(o2DaysLeft, 1)} cyc)",
                        Need = $"{Num(o2PerCycle, 1)} kg/cyc (trip length unknown)",
                        Margin = "unknown",
                    });
                }
                else
                {
                    float o2NeededKg = o2RatePerSec * totalSeconds;
                    float o2Margin = float.IsInfinity(o2DaysLeft) ? totalO2Kg : (o2DaysLeft - totalCycles) * o2PerCycle;
                    string o2Add = null;
                    if (o2Margin < 0f)
                    {
                        o2Add = $"Add {Mathf.CeilToInt(-o2Margin)} kg O2 (Oxylite, Gas Cargo + Output Port, or Algae/Diffuser)";
                        additions.Add(o2Add);
                    }
                    string o2Status = o2Margin >= 0f ? (o2DaysLeft < slowCycles ? "unknown" : anyEmitsCo2 && !hasCo2Removal && totalCycles > 2f ? "warn" : "pass") : "fail";
                    if (o2Status == "fail" && (stillCounting || o2DaysPossible >= totalCycles))
                    {
                        o2Status = "unknown";
                        if (!stillCounting)
                            unknowns.Add($"There is enough oxygen only if the {Num(possibleO2Kg, 0)} kg closed off in the cabin, in canisters, in cargo or from {(o2Generators.Count > 0 ? string.Join(", ", o2Generators) : "oxygen makers")} really reaches the cabin; check vents, power and supplies.");
                    }
                    if (anyEmitsCo2 && !hasCo2Removal && totalCycles > 2f)
                        unknowns.Add("No working CO2 scrubber or gas pump in the cabin; CO2 may accumulate on a multi-cycle trip.");
                    checks.Add(new TripCheck
                    {
                        Name = "oxygen",
                        Status = o2Status,
                        Have = $"{Num(totalO2Kg, 1)} kg (cabin {Num(cabinGasO2, 1)}, oxylite {Num(oxyliteKg, 0)}, bionic tanks {Num(bionicTankO2, 0)}; not counted: cargo {Num(accessibleCargoO2, 0)}, canisters {Num(storedO2, 0)}, makers {Num(converterO2Potential, 0)})",
                        Need = $"{Num(o2NeededKg, 1)} kg ({Num(o2PerCycle, 1)} kg/cyc)",
                        Margin = $"{(o2Margin >= 0f ? "+" : "")}{Num(o2Margin, 1)} kg ({Num(o2DaysLeft - totalCycles, 1)} cyc)",
                        RunsOutCycles = o2Status == "fail" ? o2DaysLeft : (float?)null,
                        Add = o2Add,
                    });
                }
            }

            // ---- 6. Food Check (Standard Dupes) ----
            if (standardCrew.Count == 0)
            {
                checks.Add(new TripCheck { Name = "food", Status = "not_needed", Have = bionicCrew.Count > 0 ? "bionic crew (no food)" : "unmanned", Need = "0", Margin = "n/a" });
            }
            else if (interior == null)
            {
                checks.Add(new TripCheck { Name = "food", Status = "fail", Have = "no cabin", Need = "food in cabin", Margin = "0", Add = "Add a Spacefarer Module with food" });
            }
            else
            {
                Db db = Db.Get();
                float burnKcalPerSec = 0f;
                var burns = new List<float>();
                for (int i = 0; i < standardCrew.Count; i++)
                {
                    AmountInstance cal = db.Amounts.Calories.Lookup(standardCrew[i]);
                    float delta = cal != null ? -cal.deltaAttribute.GetTotalValue() : 0f;
                    if (delta <= 0f)
                        delta = -DUPLICANTSTATS.STANDARD.BaseStats.CALORIES_BURNED_PER_SECOND * MinionIdentity.GetCalorieBurnMultiplier();
                    burnKcalPerSec += delta / 1000f;
                    burns.Add(delta / 1000f);
                }
                float burnKcalPerCycle = burnKcalPerSec * Constants.SECONDS_PER_CYCLE;
                Dictionary<string, float> cabinFood = CabinFoodKcal(interior);
                float storedFoodKcal = 0f, forbiddenKcal = 0f;
                foreach (KeyValuePair<string, float> food in cabinFood)
                {
                    if (standardCrew.Any(m => MayEat(m, food.Key))) storedFoodKcal += food.Value;
                    else forbiddenKcal += food.Value;
                }
                if (forbiddenKcal > 0f)
                    unknowns.Add($"{Num(forbiddenKcal, 0)} kcal in the cabin is not counted: nobody in the crew may eat it (see Consumables).");

                // Check spoilage of edibles in interior.
                float spoilingEarlyKcal = 0f;
                if (timeKnown && totalSeconds > 0f)
                {
                    foreach (Edible ed in Components.Edibles.Items)
                    {
                        if (ed == null || ed.GetMyWorldId() != interior.id) continue;
                        Rottable.Instance rot = ed.GetSMI<Rottable.Instance>();
                        if (rot != null && rot.def != null && rot.def.spoilTime > 0f && rot.RotValue < slowCycles * Constants.SECONDS_PER_CYCLE)
                            spoilingEarlyKcal += ed.Calories / 1000f;
                    }
                    if (spoilingEarlyKcal > 0f)
                        unknowns.Add($"{Num(spoilingEarlyKcal, 0)} kcal of cabin food has less unrefrigerated spoil time than the trip (actual spoil depends on fridge/sterile atmosphere).");
                }

                float foodCyclesLeft = SupplySeconds(standardCrew, burns, burns.ConvertAll(_ => 0f), cabinFood, out string hungryFirst, out float foodCertain) / Constants.SECONDS_PER_CYCLE;
                foodCertain /= Constants.SECONDS_PER_CYCLE;
                if (hungryFirst != null)
                    unknowns.Add($"Food runs out first for {hungryFirst}, who may not eat everything aboard.");
                if (foodCertain < minLifeSupportCycles) { minLifeSupportCycles = foodCertain; minLifeSupportWhat = "food"; }
                if (!timeKnown)
                {
                    checks.Add(new TripCheck
                    {
                        Name = "food",
                        Status = "unknown",
                        Have = $"{Num(storedFoodKcal, 0)} kcal ({Num(foodCyclesLeft, 1)} cyc)",
                        Need = $"{Num(burnKcalPerCycle, 0)} kcal/cyc (trip length unknown)",
                        Margin = "unknown",
                    });
                }
                else
                {
                    float foodNeededKcal = burnKcalPerSec * totalSeconds;
                    float foodMargin = float.IsInfinity(foodCyclesLeft) ? storedFoodKcal : (foodCyclesLeft - totalCycles) * burnKcalPerCycle;
                    string foodAdd = null;
                    if (foodMargin < 0f)
                    {
                        foodAdd = $"Add {Mathf.CeilToInt(-foodMargin)} kcal of non-perishable food (e.g. Berry Sludge / Pemmican)";
                        additions.Add(foodAdd);
                    }
                    checks.Add(new TripCheck
                    {
                        Name = "food",
                        Status = foodMargin < 0f ? (stillCounting ? "unknown" : "fail") : foodMargin < spoilingEarlyKcal || foodCertain < slowCycles ? "unknown" : "pass",
                        Have = $"{Num(storedFoodKcal, 0)} kcal ({Num(foodCyclesLeft, 1)} cyc)",
                        Need = $"{Num(foodNeededKcal, 0)} kcal ({Num(burnKcalPerCycle, 0)} kcal/cyc)",
                        Margin = $"{(foodMargin >= 0f ? "+" : "")}{Num(foodMargin, 0)} kcal",
                        RunsOutCycles = foodMargin < 0f && !stillCounting ? foodCyclesLeft : (float?)null,
                        Add = foodAdd,
                    });
                }
            }

            // ---- 7. Bionic Needs (Electrobanks + Gear Oil) ----
            if (bionicCrew.Count > 0)
            {
                Db db = Db.Get();
                float totalWattage = 0f;
                float internalJoules = 0f;
                var ownWatts = new List<float>();
                var ownJoules = new List<float>();
                float oilRatePerSec = 0f;
                float internalOilKg = 0f;
                for (int i = 0; i < bionicCrew.Count; i++)
                {
                    BionicBatteryMonitor.Instance bat = bionicCrew[i].GetSMI<BionicBatteryMonitor.Instance>();
                    if (bat != null)
                    {
                        totalWattage += bat.Wattage;
                        internalJoules += bat.CurrentCharge;
                    }
                    ownWatts.Add(bat != null ? bat.Wattage : 0f);
                    ownJoules.Add(bat != null ? bat.CurrentCharge : 0f);
                    AmountInstance oil = db.Amounts.BionicOil.Lookup(bionicCrew[i]);
                    if (oil != null)
                    {
                        internalOilKg += oil.value;
                        float d = -oil.deltaAttribute.GetTotalValue();
                        oilRatePerSec += d > 0f ? d : (BionicOilMonitor.OIL_CAPACITY / BionicOilMonitor.OIL_TANK_DURATION);
                    }
                }

                float cabinElectrobankJoules = 0f;
                int cabinElectrobankCount = 0;
                var spareBanks = new List<(string kind, float joules)>();
                var bankJoules = new Dictionary<string, float>(StringComparer.Ordinal);
                ICollection<Pickupable> banks = interior != null && interior.worldInventory != null
                    ? interior.worldInventory.GetPickupables(GameTags.ChargedPortableBattery) : null;
                if (banks != null)
                {
                    foreach (Pickupable bank in banks)
                    {
                        // Installed banks are already in CurrentCharge.
                        if (bank == null || bank.KPrefabID == null || bank.KPrefabID.HasTag(GameTags.StoredPrivate)) continue;
                        if (GameTags.BionicIncompatibleBatteries.Contains(bank.KPrefabID.PrefabTag)) continue;
                        if (bank.storage != null && (!bank.storage.allowItemRemoval || bank.storage.GetComponent<MinionIdentity>() != null)) continue;
                        if (!bank.TryGetComponent(out Electrobank eb) || eb.Charge <= 0f) continue;
                        string kind = bank.KPrefabID.PrefabTag.Name;
                        if (!bionicCrew.Any(m => MayEat(m, kind))) continue;
                        bankJoules[kind] = (bankJoules.TryGetValue(kind, out float sameKind) ? sameKind : 0f) + eb.Charge;
                        cabinElectrobankJoules += eb.Charge;
                        spareBanks.Add((kind, eb.Charge));
                        cabinElectrobankCount++;
                    }
                }
                float totalBionicJoules = internalJoules + cabinElectrobankJoules;
                float bionicBatCycles = SupplySeconds(bionicCrew, ownWatts, ownJoules, bankJoules, out string darkFirst, out _) / Constants.SECONDS_PER_CYCLE;
                float wholeBankCycles = WholeBankSeconds(bionicCrew, ownWatts, ownJoules, spareBanks) / Constants.SECONDS_PER_CYCLE;
                bool mustShareBanks = bionicCrew.Count > 1 && ownWatts.Where((w, i) => w > 0f && ownJoules[i] / w < slowCycles * Constants.SECONDS_PER_CYCLE).Any();
                if (darkFirst != null)
                    unknowns.Add($"Power runs out first for {darkFirst}, who may not use every power bank aboard.");
                if (wholeBankCycles < minLifeSupportCycles) { minLifeSupportCycles = wholeBankCycles; minLifeSupportWhat = "bionic_power"; }

                if (!timeKnown)
                {
                    checks.Add(new TripCheck
                    {
                        Name = "bionic_power",
                        Status = "unknown",
                        Have = $"{Num(totalBionicJoules / 1000f, 0)} kJ ({cabinElectrobankCount} cabin banks, {Num(bionicBatCycles, 1)} cyc)",
                        Need = $"{Num(totalWattage, 0)} W (trip length unknown)",
                        Margin = "unknown",
                    });
                }
                else
                {
                    if (mustShareBanks)
                        unknowns.Add("The Bionics need the spare power banks; one of them may take more than its share, so watch that each gets enough.");
                    float needJoules = totalWattage * totalSeconds;
                    float marginJ = float.IsInfinity(bionicBatCycles) ? totalBionicJoules : (bionicBatCycles - totalCycles) * totalWattage * Constants.SECONDS_PER_CYCLE;
                    string add = null;
                    if (marginJ < 0f)
                    {
                        GameObject ebPrefab = Assets.GetPrefab(ElectrobankConfig.ID);
                        float bankCapJ = ebPrefab != null && ebPrefab.TryGetComponent(out Electrobank ebDef) && ebDef.Charge > 0f
                            ? ebDef.Charge : 120000f;
                        int banksNeeded = Mathf.CeilToInt((-marginJ) / bankCapJ);
                        add = $"Add {banksNeeded} charged Power Banks ({Num(-marginJ / 1000f, 0)} kJ) for Bionic crew";
                        additions.Add(add);
                    }
                    checks.Add(new TripCheck
                    {
                        Name = "bionic_power",
                        Status = marginJ < 0f ? (stillCounting ? "unknown" : "fail") : wholeBankCycles < slowCycles ? "unknown" : mustShareBanks ? "warn" : "pass",
                        Have = $"{Num(totalBionicJoules / 1000f, 0)} kJ ({cabinElectrobankCount} cabin banks)",
                        Need = $"{Num(needJoules / 1000f, 0)} kJ ({Num(totalWattage, 0)} W)",
                        Margin = $"{(marginJ >= 0f ? "+" : "")}{Num(marginJ / 1000f, 0)} kJ",
                        RunsOutCycles = marginJ < 0f ? bionicBatCycles : (float?)null,
                        Add = add,
                    });
                }

                // Gear oil check.
                float cabinOilKg = 0f;
                if (interior != null && interior.worldInventory != null)
                {
                    foreach (SimHashes lube in BionicOilMonitor.LUBRICANT_TYPE_EFFECT.Keys)
                        cabinOilKg += interior.worldInventory.GetAmount(lube.CreateTag(), false);
                }
                float totalOilKg = internalOilKg + cabinOilKg;
                float oilCycles = oilRatePerSec > 0f ? totalOilKg / (oilRatePerSec * Constants.SECONDS_PER_CYCLE) : float.PositiveInfinity;
                if (timeKnown)
                {
                    float needOilKg = oilRatePerSec * totalSeconds;
                    float oilMargin = totalOilKg - needOilKg;
                    string oilAdd = oilMargin < 0f ? $"Add {Mathf.CeilToInt(-oilMargin)} kg Gear Balm / lubricant for Bionic crew" : null;
                    if (oilAdd != null) additions.Add(oilAdd);
                    checks.Add(new TripCheck
                    {
                        Name = "bionic_oil",
                        Status = oilMargin >= 0f && oilCycles >= slowCycles ? "pass" : "warn",
                        Have = $"{Num(totalOilKg, 0)} kg ({Num(oilCycles, 1)} cyc)",
                        Need = $"{Num(needOilKg, 0)} kg",
                        Margin = $"{(oilMargin >= 0f ? "+" : "")}{Num(oilMargin, 0)} kg",
                        RunsOutCycles = oilMargin < 0f ? oilCycles : (float?)null,
                        Add = oilAdd,
                    });
                }
            }

            // ---- 8. Critters Aboard Check ----
            var critterSummary = new JArray();
            if (interior != null)
            {
                int tameCount = 0;
                int hungryTameCount = 0;
                int missingDietCount = 0;
                var speciesCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (Brain brain in Components.Brains.GetWorldItems(interior.id))
                {
                    if (!(brain is CreatureBrain creature)) continue;
                    string name = Clean(creature.GetProperName());
                    speciesCounts[name] = speciesCounts.TryGetValue(name, out int c) ? c + 1 : 1;
                    bool isWild = creature.HasTag(GameTags.Creatures.Wild);
                    if (!isWild)
                    {
                        tameCount++;
                        CreatureCalorieMonitor.Instance calMon = creature.GetSMI<CreatureCalorieMonitor.Instance>();
                        if (calMon != null)
                        {
                            if (calMon.GetCalories0to1() < 0.5f) hungryTameCount++;
                            if (calMon.def != null && calMon.def.diet != null && interior.worldInventory != null)
                            {
                                bool hasFood = false;
                                foreach (KeyValuePair<Tag, float> kv in calMon.def.diet.consumedTags)
                                {
                                    if (interior.worldInventory.GetAmount(kv.Key, false) > 0f) { hasFood = true; break; }
                                }
                                if (!hasFood) missingDietCount++;
                            }
                        }
                    }
                }
                foreach (KeyValuePair<string, int> kv in speciesCounts)
                    critterSummary.Add($"{kv.Key} x{kv.Value}");
                if (speciesCounts.Count > 0)
                {
                    string cStatus = missingDietCount > 0 && timeKnown && totalCycles > 5f ? "fail" : (missingDietCount > 0 || hungryTameCount > 0 ? "warn" : "pass");
                    string cAdd = missingDietCount > 0 ? $"Add diet food in cabin for {missingDietCount} tame critter(s)" : null;
                    if (cAdd != null && cStatus == "fail") additions.Add(cAdd);
                    checks.Add(new TripCheck
                    {
                        Name = "critters",
                        Status = cStatus,
                        Have = string.Join(", ", speciesCounts.Select(k => $"{k.Key} x{k.Value}")),
                        Need = tameCount > 0 ? $"food for {tameCount} tame critter(s)" : "wild only (no food needed)",
                        Margin = missingDietCount > 0 ? $"{missingDietCount} without diet food" : "ok",
                        Add = cAdd,
                    });
                }
            }

            // ---- 9. Power Check (ModuleBattery, ModuleSolarPanel, ModuleGenerator, Interior Circuits) ----
            {
                float rocketBatJ = 0f, rocketBatCapJ = 0f;
                float solarSpaceW = 0f;
                float engineGenFlightW = 0f;
                foreach (Ref<RocketModuleCluster> modRef in parts.ClusterModules)
                {
                    RocketModuleCluster mod = modRef.Get();
                    if (mod == null) continue;
                    if (mod.TryGetComponent(out ModuleBattery mb)) { rocketBatJ += mb.JoulesAvailable; rocketBatCapJ += mb.Capacity; }
                    if (mod.TryGetComponent(out ModuleSolarPanel sp))
                    {
                        float rating = sp.WattageRating;
                        solarSpaceW += rating > 0f ? rating : 60f;
                    }
                    if (mod.TryGetComponent(out ModuleGenerator mg)) engineGenFlightW += mg.WattageRating;
                }

                float interiorBatJ = 0f, interiorBatCapJ = 0f;
                float interiorDemandW = 0f, interiorNeededMaxW = 0f, interiorGenW = 0f;
                bool hasPowerPlug = false;
                if (interior != null)
                {
                    CircuitManager cm = Game.Instance.circuitManager;
                    var circuitIds = new HashSet<ushort>();
                    foreach (Battery b in Components.Batteries.GetWorldItems(interior.id))
                    {
                        if (!IsStorage(b)) continue;
                        interiorBatJ += b.JoulesAvailable;
                        interiorBatCapJ += b.Capacity;
                        if (b.CircuitID != CircuitManager.INVALID_ID) circuitIds.Add(b.CircuitID);
                    }
                    foreach (EnergyConsumer ec in Components.EnergyConsumers.GetWorldItems(interior.id))
                    {
                        if (ec.CircuitID != CircuitManager.INVALID_ID) circuitIds.Add(ec.CircuitID);
                    }
                    foreach (Generator g in Components.Generators.GetWorldItems(interior.id))
                    {
                        if (g.CircuitID != CircuitManager.INVALID_ID) circuitIds.Add(g.CircuitID);
                        interiorGenW += g.WattageRating;
                    }
                    foreach (ushort cid in circuitIds)
                    {
                        interiorDemandW += cm.GetWattsUsedByCircuit(cid);
                        interiorNeededMaxW += cm.GetWattsNeededWhenActive(cid);
                    }
                    foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(interior.id))
                    {
                        if (b != null && b.PrefabID().Name == RocketInteriorPowerPlugConfig.ID) { hasPowerPlug = true; break; }
                    }
                }

                float usableBatJ = interiorBatJ + (hasPowerPlug ? rocketBatJ : 0f);
                float flightGenW = interiorGenW + (hasPowerPlug ? (solarSpaceW + engineGenFlightW) : 0f);
                float stayGenW = interiorGenW + (hasPowerPlug ? solarSpaceW : 0f);
                float loadW = interiorDemandW > 0f ? interiorDemandW : interiorNeededMaxW;

                if (interiorNeededMaxW <= 0f)
                {
                    checks.Add(new TripCheck { Name = "power", Status = "not_needed", Have = $"{Num(usableBatJ / 1000f, 0)} kJ", Need = "0 W", Margin = "no interior consumers" });
                }
                else
                {
                    if ((rocketBatCapJ > 0f || solarSpaceW > 0f || engineGenFlightW > 0f) && !hasPowerPlug)
                        unknowns.Add("Rocket has power modules (battery/solar/engine gen), but cabin has no Power Outlet Fitting (RocketInteriorPowerPlug) to use them.");
                    unknowns.Add("Interior power load is estimated from current/peak circuit wattage; intermittent buildings use less.");

                    float flightNetW = flightGenW - loadW;
                    float stayNetW = stayGenW - loadW;
                    float flightCycles = outCycles + returnCycles;
                    float energyNetJ = usableBatJ + (flightNetW * flightCycles + stayNetW * stayCycles) * Constants.SECONDS_PER_CYCLE;
                    float? powerRunsOut = null;
                    if (timeKnown && energyNetJ < 0f && loadW > flightGenW)
                        powerRunsOut = usableBatJ / ((loadW - flightGenW) * Constants.SECONDS_PER_CYCLE);

                    float slowNetJ = energyNetJ + flightNetW * (slowCycles - totalCycles) * Constants.SECONDS_PER_CYCLE;
                    string pStatus = !timeKnown ? "unknown" : (energyNetJ >= 0f && slowNetJ >= 0f ? "pass" : "warn");
                    string pAdd = energyNetJ < 0f
                        ? (hasPowerPlug ? "Add Solar Panel Module or Battery Module" : "Build Power Outlet Fitting in cabin + Solar/Battery Module")
                        : null;
                    checks.Add(new TripCheck
                    {
                        Name = "power",
                        Status = pStatus,
                        Have = $"{Num(usableBatJ / 1000f, 0)} kJ, gen {Num(flightGenW, 0)}W flight/{Num(stayGenW, 0)}W stay",
                        Need = $"{Num(loadW, 0)} W (max {Num(interiorNeededMaxW, 0)} W)",
                        Margin = timeKnown ? $"{(energyNetJ >= 0f ? "+" : "")}{Num(energyNetJ / 1000f, 0)} kJ est" : "unknown",
                        RunsOutCycles = powerRunsOut,
                        Add = pAdd,
                    });
                }
            }

            // ---- 10. Toilets Check (FlushToilet, Toilet, GunkEmptier) ----
            if (crew.Count == 0)
            {
                checks.Add(new TripCheck { Name = "toilets", Status = "not_needed", Have = "unmanned", Need = "0", Margin = "n/a" });
            }
            else if (interior == null)
            {
                checks.Add(new TripCheck { Name = "toilets", Status = "fail", Have = "no cabin", Need = "toilet", Margin = "0" });
            }
            else
            {
                int workingFlush = 0, brokenFlush = 0, workingOuthouse = 0, outhouseFlushesLeft = 0;
                int workingGunk = 0;
                float gunkCapKg = 0f;
                foreach (IUsable usable in Components.Toilets.Items)
                {
                    if (!(usable is KMonoBehaviour mb) || mb == null || mb.GetMyWorldId() != interior.id) continue;
                    if (mb.TryGetComponent(out FlushToilet ft))
                    {
                        FlushToilet.SMInstance smi = ft.smi;
                        if (smi != null && smi.HasValidConnections() && !smi.IsClogged) workingFlush++;
                        else brokenFlush++;
                    }
                    else if (mb.TryGetComponent(out Toilet t))
                    {
                        Toilet.StatesInstance smi = t.smi;
                        if (smi != null && !smi.IsCloggedWithGunk)
                        {
                            workingOuthouse++;
                            outhouseFlushesLeft += smi.GetFlushesRemaining();
                        }
                    }
                }
                foreach (GunkEmptierWorkable gw in Components.GunkExtractors.Items)
                {
                    if (gw == null || gw.GetMyWorldId() != interior.id) continue;
                    GunkEmptier.Instance smi = gw.GetSMI<GunkEmptier.Instance>();
                    if (smi != null && smi.IsOperational)
                    {
                        workingGunk++;
                        gunkCapKg += smi.RemainingStorageCapacity;
                    }
                }

                // Estimate time until first standard dupe needs toilet (Bladder 100%) and bionic gunk full.
                Db db = Db.Get();
                float minBladderCycles = float.PositiveInfinity;
                var visits = new List<(float first, float every)>(); // cycles
                for (int i = 0; i < standardCrew.Count; i++)
                {
                    AmountInstance bl = db.Amounts.Bladder.Lookup(standardCrew[i]);
                    if (bl == null) continue;
                    float rate = bl.deltaAttribute.GetTotalValue();
                    if (rate <= 0f) rate = DUPLICANTSTATS.STANDARD.BaseStats.BLADDER_INCREASE_PER_SECOND;
                    float secLeft = Mathf.Max(0f, bl.GetMax() - bl.value) / rate;
                    minBladderCycles = Mathf.Min(minBladderCycles, secLeft / Constants.SECONDS_PER_CYCLE);
                    visits.Add((secLeft / Constants.SECONDS_PER_CYCLE, bl.GetMax() / rate / Constants.SECONDS_PER_CYCLE));
                }

                float minGunkCycles = float.PositiveInfinity;
                float gunkNowKg = 0f, gunkKgPerCycle = 0f;
                for (int i = 0; i < bionicCrew.Count; i++)
                {
                    AmountInstance gunk = db.Amounts.BionicGunk.Lookup(bionicCrew[i]);
                    AmountInstance oil = db.Amounts.BionicOil.Lookup(bionicCrew[i]);
                    if (gunk == null) continue;
                    float oilRate = oil != null ? -oil.deltaAttribute.GetTotalValue() : 0f;
                    if (oilRate <= 0f) oilRate = BionicOilMonitor.OIL_CAPACITY / BionicOilMonitor.OIL_TANK_DURATION;
                    float secLeft = Mathf.Max(0f, gunk.GetMax() - gunk.value) / oilRate;
                    minGunkCycles = Mathf.Min(minGunkCycles, secLeft / Constants.SECONDS_PER_CYCLE);
                    gunkNowKg += gunk.value;
                    gunkKgPerCycle += oilRate * Constants.SECONDS_PER_CYCLE;
                }

                // Enough without anyone cleaning, refilling or emptying them on the way.
                bool ToiletsDo(float cycles) =>
                    (standardCrew.Count == 0 || workingFlush > 0 ||
                     (timeKnown && visits.Sum(v => cycles < v.first ? 0f : 1f + Mathf.Floor((cycles - v.first) / v.every)) <= outhouseFlushesLeft)) &&
                    (bionicCrew.Count == 0 || (timeKnown && cycles < minGunkCycles) ||
                     (timeKnown && workingGunk > 0 && gunkNowKg + gunkKgPerCycle * cycles <= gunkCapKg));
                bool needStdToilet = standardCrew.Count > 0 && (!timeKnown || totalCycles >= minBladderCycles);
                bool needGunkToilet = bionicCrew.Count > 0 && (!timeKnown || totalCycles >= minGunkCycles);
                bool stdOk = !needStdToilet || workingFlush > 0 || outhouseFlushesLeft > 0;
                bool gunkOk = !needGunkToilet || workingGunk > 0;

                string tStatus = !(stdOk && gunkOk) ? "fail" : ToiletsDo(slowCycles) ? "pass" : "unknown";
                string tAdd = null;
                if (!stdOk)
                {
                    tAdd = brokenFlush > 0
                        ? "Fix Wall Toilet / Lavatory plumbing (water in / pipe out or unclog)"
                        : "Build a Wall Toilet or Outhouse in cabin";
                    additions.Add(tAdd);
                }
                if (!gunkOk)
                {
                    string gAdd = "Build a Gunk Extractor in cabin for Bionic crew (normal toilets clog)";
                    tAdd = tAdd == null ? gAdd : tAdd + "; " + gAdd;
                    additions.Add(gAdd);
                }
                float? toiletRunsOut = null;
                if (!stdOk && !float.IsInfinity(minBladderCycles)) toiletRunsOut = minBladderCycles;
                if (!gunkOk && !float.IsInfinity(minGunkCycles))
                    toiletRunsOut = toiletRunsOut.HasValue ? Mathf.Min(toiletRunsOut.Value, minGunkCycles) : minGunkCycles;

                checks.Add(new TripCheck
                {
                    Name = "toilets",
                    Status = tStatus,
                    Have = $"flush:{workingFlush} (broken:{brokenFlush}), outhouse:{workingOuthouse} ({outhouseFlushesLeft} left), gunk:{workingGunk} ({Num(gunkCapKg, 0)} kg)",
                    Need = $"{(standardCrew.Count > 0 ? "std toilet" : "")}{(standardCrew.Count > 0 && bionicCrew.Count > 0 ? " + " : "")}{(bionicCrew.Count > 0 ? "gunk extractor" : "")}",
                    Margin = tStatus == "pass" ? "ok" : tStatus == "unknown" ? "may not last the trip without cleaning or refilling" : "missing/broken",
                    RunsOutCycles = toiletRunsOut,
                    Add = tAdd,
                });
            }

            // ---- 11. Landing Pad / Way Down & Back Up ----
            bool goingOutside = false;
            WorldContainer destWorld = destAsteroid != null ? destAsteroid.GetComponent<WorldContainer>() : null;
            if (!destKnown)
            {
                checks.Add(new TripCheck { Name = "landing", Status = "unknown", Have = "no destination", Need = "destination", Margin = "unknown" });
            }
            else if (destAsteroid == null && destVisible)
            {
                // POI or deep space: no landing needed at destination, still check home pad!
                PadState homePad = PadAt(craft, homeHex, out string homePadNote);
                bool homeCanLand = homePad != PadState.None;
                checks.Add(new TripCheck
                {
                    Name = "landing",
                    Status = PadStatus(homePad),
                    Have = $"POI/space dest (no landing); home: {homePadNote}",
                    Need = "usable pad at home",
                    Margin = PadMargin(homePad, "ok"),
                    Add = homeCanLand ? null : $"Build or clear a Rocket Platform at {homeLabel}",
                });
                if (!homeCanLand) additions.Add($"Build or clear a Rocket Platform at {homeLabel}");
            }
            else if (!destVisible)
            {
                checks.Add(new TripCheck { Name = "landing", Status = "unknown", Have = "destination unrevealed", Need = "pad or lander", Margin = "unknown" });
            }
            else
            {
                // Destination is a visible asteroid.
                PadState destPad = PadAt(craft, destHex, out string destPadNote);
                PadState homePad = PadAt(craft, homeHex, out string homePadNote);
                bool destHasPad = destPad != PadState.None;
                bool homeHasPad = homePad != PadState.None;

                int trailblazersLoaded = 0;
                int roversLoaded = 0;
                int orbitalCargoLoaded = 0;
                float orbitalRefinedMetalKg = 0f;
                foreach (Ref<RocketModuleCluster> modRef in parts.ClusterModules)
                {
                    RocketModuleCluster mod = modRef.Get();
                    if (mod == null) continue;
                    JettisonableCargoModule.StatesInstance jet = mod.GetSMI<JettisonableCargoModule.StatesInstance>();
                    if (jet != null && !jet.ModuleDeployed)
                    {
                        if (jet.ChooseDuplicant) trailblazersLoaded++;
                        else roversLoaded++;
                    }
                    OrbitalDeployCargoModule.StatesInstance orb = mod.GetSMI<OrbitalDeployCargoModule.StatesInstance>();
                    if (orb != null && mod.TryGetComponent(out Storage orbStore))
                    {
                        if (orbStore.MassStored() > 0f) orbitalCargoLoaded++;
                        foreach (GameObject item in orbStore.items)
                        {
                            if (item != null && item.HasTag(GameTags.RefinedMetal) && item.TryGetComponent(out PrimaryElement pe))
                                orbitalRefinedMetalKg += pe.Mass;
                        }
                    }
                }

                // Rocket Platform requires 800 kg refined metal (from BuildingDef of LaunchPadConfig.ID).
                BuildingDef padDef = Assets.GetBuildingDef(LaunchPadConfig.ID);
                float padMetalNeeded = (padDef != null && padDef.Mass != null && padDef.Mass.Length > 0) ? padDef.Mass[0] : 800f;
                // Each Trailblazer lander deconstructs to its BuildingInternalConstructor.Def.constructionMass (400 kg refined metal in stock).
                GameObject pioneerPrefab = Assets.GetPrefab(PioneerModuleConfig.ID);
                BuildingInternalConstructor.Def pioneerDef = pioneerPrefab != null ? pioneerPrefab.GetDef<BuildingInternalConstructor.Def>() : null;
                float trailblazerMetalKg = trailblazersLoaded * (pioneerDef != null ? pioneerDef.constructionMass : 400f);

                if (destHasPad)
                {
                    goingOutside = stayCycles > 0f || crew.Count > 0;
                    PadState worse = homePad < destPad ? homePad : destPad;
                    string lStatus = PadStatus(worse);
                    string lAdd = homeHasPad ? null : $"Build or clear a Rocket Platform at {homeLabel}";
                    if (lAdd != null) additions.Add(lAdd);
                    checks.Add(new TripCheck
                    {
                        Name = "landing",
                        Status = lStatus,
                        Have = $"dest: {destPadNote}; home: {homePadNote}",
                        Need = "pad at dest & home",
                        Margin = PadMargin(worse, "ok"),
                        Add = lAdd,
                    });
                }
                else if (trailblazersLoaded > 0)
                {
                    goingOutside = true;
                    bool canBuildPadBack = (trailblazerMetalKg + orbitalRefinedMetalKg) >= padMetalNeeded;
                    string lStatus = !canBuildPadBack || !homeHasPad ? "fail" : homePad == PadState.Uncertain ? "unknown" : "warn";
                    string lAdd = !canBuildPadBack
                        ? $"No pad at {destLabel}: {trailblazersLoaded} Trailblazer(s) can land crew, but need {Num(padMetalNeeded, 0)} kg refined metal (e.g. 2 Trailblazers or Orbital Cargo) to build a pad to return"
                        : (!homeHasPad ? $"Clear or build a Rocket Platform at {homeLabel}" : null);
                    if (lAdd != null && lStatus == "fail") additions.Add(lAdd);
                    checks.Add(new TripCheck
                    {
                        Name = "landing",
                        Status = lStatus,
                        Have = $"no dest pad; {trailblazersLoaded} Trailblazer(s) + {Num(orbitalRefinedMetalKg, 0)} kg orbital refined metal; home: {homePadNote}",
                        Need = $"dest pad or lander + {Num(padMetalNeeded, 0)} kg refined metal for return pad",
                        Margin = canBuildPadBack ? "can deploy & build pad" : "stranded on surface",
                        Add = lAdd,
                    });
                }
                else if (roversLoaded > 0 && stayCycles <= 0f)
                {
                    checks.Add(new TripCheck
                    {
                        Name = "landing",
                        Status = PadStatus(homePad),
                        Have = $"no dest pad; {roversLoaded} Rover module(s) (orbital deploy); home: {homePadNote}",
                        Need = "orbital deploy + home pad",
                        Margin = PadMargin(homePad, "ok (rover only)"),
                        Add = homeHasPad ? null : $"Build or clear a Rocket Platform at {homeLabel}",
                    });
                    if (!homeHasPad) additions.Add($"Build or clear a Rocket Platform at {homeLabel}");
                }
                else
                {
                    string lAdd = $"No usable landing pad at {destLabel} ({destPadNote}); add Trailblazer/Rover module or build a Rocket Platform there";
                    additions.Add(lAdd);
                    checks.Add(new TripCheck
                    {
                        Name = "landing",
                        Status = "fail",
                        Have = $"dest: {destPadNote}; trailblazers:{trailblazersLoaded}, rovers:{roversLoaded}; home: {homePadNote}",
                        Need = "usable pad or lander module",
                        Margin = "cannot land",
                        Add = lAdd,
                    });
                }
            }

            // ---- 12. Suits Check (When Crew Goes Outside) ----
            if (crew.Count == 0 || !goingOutside)
            {
                checks.Add(new TripCheck { Name = "suits", Status = "not_needed", Have = "crew stays inside", Need = "0", Margin = "n/a" });
            }
            else
            {
                // Count suits worn by crew + stored in interior SuitLockers + loose airtight suits in interior.
                int suitsReady = 0;
                int suitsUncharged = 0;
                for (int i = 0; i < crew.Count; i++)
                {
                    SuitEquipper eq = crew[i].GetComponent<SuitEquipper>();
                    Equippable worn = eq != null ? eq.IsWearingAirtightSuit() : null;
                    if (worn != null)
                    {
                        SuitTank tank = worn.GetComponent<SuitTank>();
                        if (tank == null || !tank.NeedsRecharging()) suitsReady++;
                        else suitsUncharged++;
                    }
                }
                if (interior != null)
                {
                    foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(interior.id))
                    {
                        if (b != null && b.TryGetComponent(out SuitLocker locker))
                        {
                            KPrefabID outfit = locker.GetStoredOutfit();
                            if (outfit != null)
                            {
                                if (locker.IsSuitFullyCharged()) suitsReady++;
                                else suitsUncharged++;
                            }
                        }
                    }
                }

                // Check destination environment if discovered.
                bool destHostile = true;
                string envNote = "undiscovered asteroid (assume hostile)";
                if (destWorld != null && destWorld.IsDiscovered)
                {
                    destHostile = IsSurfaceHostile(destWorld, destHex, out envNote);
                }

                if (!destHostile)
                {
                    checks.Add(new TripCheck
                    {
                        Name = "suits",
                        Status = "pass",
                        Have = $"{suitsReady} ready ({suitsUncharged} low)",
                        Need = $"optional ({envNote})",
                        Margin = "breathable surface",
                    });
                }
                else
                {
                    // Staying in the cabin is always possible, so missing suits limit the work but do not kill.
                    string sStatus = suitsReady >= crew.Count ? "pass" : "warn";
                    string sAdd = suitsReady < crew.Count
                        ? $"Provide {crew.Count - suitsReady} charged Atmo/Lead/Jet Suit(s) for outside work ({envNote})"
                        : null;
                    checks.Add(new TripCheck
                    {
                        Name = "suits",
                        Status = sStatus,
                        Have = $"{suitsReady} charged ({suitsUncharged} low)",
                        Need = $"{crew.Count} ({envNote})",
                        Margin = $"{suitsReady - crew.Count} suits",
                        Add = sAdd,
                    });
                }
            }

            // ---- 13. Cargo Room Check ----
            {
                float solidFree = 0f, liquidFree = 0f, gasFree = 0f;
                float solidCap = 0f, liquidCap = 0f, gasCap = 0f;
                foreach (CargoBayCluster bay in craft.GetAllCargoBays())
                {
                    if (bay == null) continue;
                    switch (bay.storageType)
                    {
                        case CargoBay.CargoType.Solids: solidFree += bay.RemainingCapacity; solidCap += bay.UserMaxCapacity; break;
                        case CargoBay.CargoType.Liquids: liquidFree += bay.RemainingCapacity; liquidCap += bay.UserMaxCapacity; break;
                        case CargoBay.CargoType.Gasses: gasFree += bay.RemainingCapacity; gasCap += bay.UserMaxCapacity; break;
                    }
                }
                int artifactFree = 0, artifactCap = 0;
                foreach (Ref<RocketModuleCluster> modRef in parts.ClusterModules)
                {
                    RocketModuleCluster mod = modRef.Get();
                    if (mod != null && mod.TryGetComponent(out ArtifactModule am))
                    {
                        int cap = Mathf.RoundToInt(am.GetCapacity());
                        int used = Mathf.RoundToInt(am.GetMassStored());
                        artifactCap += cap;
                        artifactFree += Mathf.Max(0, cap - used);
                    }
                }
                float totalFreeKg = solidFree + liquidFree + gasFree;
                bool isHarvestPoi = destPoi != null && destPoi.GetSMI<HarvestablePOIStates.Instance>() != null;
                bool hasDrillcone = craft.GetAllResourceHarvestModules().Count > 0;

                string cargoStatus = "pass";
                string cargoAdd = null;
                if (cargoWantedKg > 0f && totalFreeKg < cargoWantedKg)
                {
                    cargoStatus = "fail";
                    cargoAdd = $"Free or add {Mathf.CeilToInt(cargoWantedKg - totalFreeKg)} kg of cargo bay capacity";
                    additions.Add(cargoAdd);
                }
                else if (isHarvestPoi && (!hasDrillcone || totalFreeKg <= 0f))
                {
                    cargoStatus = "warn";
                    cargoAdd = !hasDrillcone ? "Add a Drillcone to mine this POI" : "Empty or add cargo bays to haul mined resources";
                }
                checks.Add(new TripCheck
                {
                    Name = "cargo",
                    Status = cargoStatus,
                    Have = $"solid:{Num(solidFree, 0)}/{Num(solidCap, 0)}, liq:{Num(liquidFree, 0)}/{Num(liquidCap, 0)}, gas:{Num(gasFree, 0)}/{Num(gasCap, 0)} kg, artifacts:{artifactFree}/{artifactCap}",
                    Need = cargoWantedKg > 0f ? $"{Num(cargoWantedKg, 0)} kg" : (isHarvestPoi ? "drillcone + free bay" : "optional"),
                    Margin = cargoWantedKg > 0f ? $"{(totalFreeKg - cargoWantedKg >= 0f ? "+" : "")}{Num(totalFreeKg - cargoWantedKg, 0)} kg" : $"{Num(totalFreeKg, 0)} kg free",
                    Add = cargoAdd,
                });
            }

            // ---- 14. Game Launch Conditions (CraftModuleInterface.PopulateConditionSet) ----
            List<string> launchBlockers = null;
            if (!inFlight)
            {
                var blockers = new List<string>();
                var warnings = new List<string>();
                var conditions = new List<ProcessCondition>();
                for (int i = 0; i < LaunchChecks.Length; i++) parts.PopulateConditionSet(LaunchChecks[i], conditions);
                for (int i = 0; i < conditions.Count; i++)
                {
                    ProcessCondition cond = conditions[i];
                    ProcessCondition.Status st = cond.EvaluateCondition();
                    if (st == ProcessCondition.Status.Ready || !cond.ShowInUI()) continue;
                    string msg = Clean(cond.GetStatusMessage(st));
                    if (st == ProcessCondition.Status.Failure) blockers.Add(msg);
                    else if (st == ProcessCondition.Status.Warning) warnings.Add(msg);
                }

                // They stop the launch, they do not endanger a flight, so they are not part of the verdict.
                string lcStatus = blockers.Count > 0 ? "before_launch" : (warnings.Count > 0 ? "warn" : "pass");
                string lcAdd = blockers.Count > 0 ? $"Resolve launch blockers: {string.Join("; ", blockers)}" : null;
                launchBlockers = blockers;
                if ((customDest || customCrew) && blockers.Count > 0)
                    unknowns.Add("Game launch conditions reflect the rocket's live state (not hypothetical destination/crew args).");
                checks.Add(new TripCheck
                {
                    Name = "launch_conditions",
                    Status = lcStatus,
                    Have = blockers.Count == 0 ? (warnings.Count == 0 ? "all ready" : $"{warnings.Count} warning(s)") : $"{blockers.Count} blocker(s): {string.Join(", ", blockers)}",
                    Need = "all game launch checks ready",
                    Margin = blockers.Count == 0 ? "ready" : $"-{blockers.Count} blockers",
                    Add = lcAdd,
                });
            }

            // ---- 15. In-Flight Return & Turnaround Analysis ----
            JObject inFlightObj = null;
            if (inFlight && customCrew)
            {
                // Coming home now is about who is aboard, not about the crew being planned with.
                var asIs = (JObject)args.DeepClone();
                asIs.Remove("crew");
                inFlightObj = (JObject)((JObject)Trip(asIs))["in_flight"];
            }
            else if (inFlight)
            {
                string retNowErr = null;
                List<AxialI> returnNowPath = craft.Location == homeHex
                    ? new List<AxialI>()
                    : grid.GetPath(craft.Location, homeHex, selector, out retNowErr);
                int rangeNow = parts.RangeInTiles;
                if (hasRoboMod && !hasPassengerMod && roboPerHex > 0)
                    rangeNow = Mathf.Min(rangeNow, Mathf.FloorToInt(roboDataBanksNow / roboPerHex));
                if (returnNowPath == null)
                {
                    inFlightObj = new JObject
                    {
                        ["can_return_now"] = false,
                        ["reason"] = Clean(retNowErr) ?? "no path home",
                    };
                    unknowns.Add($"Cannot compute return path from {HexLabel(craft.Location)} to {homeLabel}: {Clean(retNowErr) ?? "no path"}.");
                }
                else
                {
                    int retNowHexes = returnNowPath.Count;
                    float retNowDist = retNowHexes > 0 && homeAsteroid != null ? Mathf.Max(0f, retNowHexes - 1f) : retNowHexes;
                    float retNowCycles = cruiseSpeed > 0f ? retNowDist / cruiseSpeed : 0f;
                    float retNowSlow = slowSpeed > 0f ? retNowDist / slowSpeed : 0f;
                    PadState homePadNow = PadAt(craft, homeHex, out string homePadNowNote);
                    bool fuelCanReturn = rangeNow >= retNowHexes;
                    bool lifeCanReturn = cruiseSpeed > 0f && retNowSlow <= minLifeSupportCycles;
                    bool canReturnNow = cruiseSpeed > 0f && fuelCanReturn && homePadNow == PadState.Ready && (crew.Count == 0 || lifeCanReturn);

                    inFlightObj = new JObject
                    {
                        ["can_return_now"] = canReturnNow,
                        ["home"] = homeLabel,
                        ["range_hexes_now"] = rangeNow,
                        ["return_hexes_now"] = retNowHexes,
                        ["return_cycles_now"] = Num(retNowCycles, 2),
                        ["return_cycles_if_nobody_steers"] = Num(retNowSlow, 2),
                    };
                    if (homePadNow != PadState.Ready) inFlightObj["home_pad"] = homePadNowNote;
                    if (stillCounting && !lifeCanReturn && crew.Count > 0)
                    {
                        inFlightObj["can_return_now"] = null;
                        inFlightObj["reason"] = "the game is still counting what is in the cabin; ask again in a few seconds";
                    }
                    if (!fuelCanReturn)
                        inFlightObj["shortfall_hexes"] = retNowHexes - rangeNow;
                    if (crew.Count > 0 && !lifeCanReturn && !float.IsInfinity(minLifeSupportCycles))
                        inFlightObj["life_support_limit"] = $"{minLifeSupportWhat} ({Num(minLifeSupportCycles, 2)} cyc left)";
                    if (canReturnNow && outPath != null && outPath.Count > 0)
                    {
                        // Walk forward along outPath to find the last hex from which the rocket can still turn around and reach home alive.
                        int maxSafeStep = 0;
                        AxialI turnaroundHex = craft.Location;
                        string turnaroundLimit = "destination";
                        for (int step = 1; step <= outPath.Count; step++)
                        {
                            AxialI pos = outPath[step - 1];
                            List<AxialI> back = pos == homeHex ? new List<AxialI>() : grid.GetPath(pos, homeHex, selector, out _);
                            if (back == null) { turnaroundLimit = "no return path"; break; }
                            if (rangeNow - step < back.Count) { turnaroundLimit = "fuel/range"; break; }
                            if (crew.Count > 0 && slowSpeed > 0f && !float.IsInfinity(minLifeSupportCycles))
                            {
                                float stepOutCycles = Mathf.Max(0f, step - moveProgress) / slowSpeed;
                                float stepBackDist = back.Count > 0 && homeAsteroid != null ? Mathf.Max(0f, back.Count - 1f) : back.Count;
                                float stepBackCycles = stepBackDist / slowSpeed;
                                if (stepOutCycles + stepBackCycles > minLifeSupportCycles)
                                {
                                    turnaroundLimit = minLifeSupportWhat;
                                    break;
                                }
                            }
                            maxSafeStep = step;
                            turnaroundHex = pos;
                        }
                        inFlightObj["turnaround_in_hexes"] = maxSafeStep;
                        if (cruiseSpeed > 0f)
                            inFlightObj["turnaround_in_cycles"] = Num(Mathf.Max(0f, maxSafeStep - moveProgress) / cruiseSpeed, 2);
                        inFlightObj["turnaround_hex"] = $"{turnaroundHex.Q},{turnaroundHex.R}";
                        inFlightObj["turnaround_limited_by"] = turnaroundLimit;
                    }
                }
            }

            // ---- 16. Verdict, First Thing to Run Out & One-Line Summary ----
            bool anyFail = false;
            bool anyUnknown = false;
            TripCheck firstOut = null;
            for (int i = 0; i < checks.Count; i++)
            {
                TripCheck c = checks[i];
                if (c.Status == "fail") anyFail = true;
                else if (c.Status == "unknown") anyUnknown = true;
                if (c.Status == "fail" && c.RunsOutCycles.HasValue && (firstOut == null || c.RunsOutCycles.Value < firstOut.RunsOutCycles.Value))
                    firstOut = c;
            }

            var warnNames = checks.Where(c => c.Status == "warn").Select(c => c.Name).ToList();
            string verdict = anyFail ? "not_safe" : (anyUnknown || !timeKnown ? "cannot_tell" : (warnNames.Count > 0 ? "safe_with_warnings" : "safe"));
            string verdictLabel = verdict == "safe" ? "SAFE" : verdict == "safe_with_warnings" ? "SAFE WITH WARNINGS" : (verdict == "not_safe" ? "NOT SAFE" : "CANNOT TELL");
            var failNames = checks.Where(c => c.Status == "fail").Select(c => c.Name).ToList();
            var unknownNames = checks.Where(c => c.Status == "unknown").Select(c => c.Name).ToList();

            string tripDesc = destKnown
                ? $"{Clean(craft.Name)} -> {destLabel}" + (stayCycles > 0f ? $" (+{Num(stayCycles, 1)} cyc stay)" : "")
                : Clean(craft.Name);
            string reasonPart;
            if (verdict == "safe")
                reasonPart = $"{totalHexes} hex, {Num(totalCycles, 1)} cyc round trip, all checks pass";
            else if (verdict == "safe_with_warnings")
                reasonPart = $"{totalHexes} hex, {Num(totalCycles, 1)} cyc round trip; look at: {string.Join(", ", warnNames)}";
            else if (verdict == "not_safe")
            {
                reasonPart = $"failed: {string.Join(", ", failNames)}";
                if (firstOut != null)
                    reasonPart += $"; first out: {firstOut.Name} in {Num(firstOut.RunsOutCycles.Value, 2)} cyc";
            }
            else
            {
                reasonPart = $"unverified: {(unknownNames.Count > 0 ? string.Join(", ", unknownNames) : "trip time")}";
            }

            string launchPart = launchBlockers != null && launchBlockers.Count > 0 ? $" Before launch: {string.Join(", ", launchBlockers)}." : "";
            var result = new JObject
            {
                ["verdict"] = verdict,
                ["summary"] = $"{verdictLabel}: {tripDesc} — {reasonPart}.{launchPart}",
            };
            if (firstOut != null)
            {
                result["first_to_run_out"] = new JObject
                {
                    ["what"] = firstOut.Name,
                    ["in_cycles"] = Num(firstOut.RunsOutCycles.Value, 2),
                    ["margin"] = firstOut.Margin,
                };
            }
            if (inFlightObj != null) result["in_flight"] = inFlightObj;

            var rocketInfo = new JObject
            {
                ["name"] = Clean(craft.Name),
                ["status"] = craft.Status.ToString(),
                ["at"] = $"{craft.Location.Q},{craft.Location.R}",
                ["home"] = homeLabel,
            };
            if (destKnown) rocketInfo["destination"] = destLabel;
            result["rocket"] = rocketInfo;

            if (routeKnown)
            {
                result["trip"] = new JObject
                {
                    ["out_hexes"] = outHexes,
                    ["return_hexes"] = returnHexes,
                    ["total_hexes"] = totalHexes,
                    ["speed_hex_per_cyc"] = Num(cruiseSpeed, 2),
                    ["out_cycles"] = Num(outCycles, 2),
                    ["stay_cycles"] = Num(stayCycles, 2),
                    ["return_cycles"] = Num(returnCycles, 2),
                    ["total_cycles"] = Num(totalCycles, 2),
                };
            }

            var crewObj = new JObject
            {
                ["standard"] = new JArray(standardCrew.Select(m => Clean(m.GetProperName()))),
                ["bionic"] = new JArray(bionicCrew.Select(m => Clean(m.GetProperName()))),
            };
            if (critterSummary.Count > 0) crewObj["critters"] = critterSummary;
            if (extraPassengers) crewObj["extra_passengers_aboard"] = true;
            result["crew"] = crewObj;

            var checksArr = new JArray();
            for (int i = 0; i < checks.Count; i++) checksArr.Add(checks[i].ToJson());
            result["checks"] = checksArr;

            if (additions.Count > 0) result["add_to_make_safe"] = new JArray(additions);
            if (unknowns.Count > 0) result["unknown_or_estimated"] = new JArray(unknowns);
            return result;
        }

        private enum PadState { None, Uncertain, Ready }

        private static readonly AccessTools.FieldRef<RocketClusterDestinationSelector, Ref<LaunchPad>> PadLeftFrom =
            AccessTools.FieldRefAccess<RocketClusterDestinationSelector, Ref<LaunchPad>>("m_prevLaunchPad");

        private static string PadStatus(PadState pad) => pad == PadState.Ready ? "pass" : pad == PadState.Uncertain ? "unknown" : "fail";

        private static string PadMargin(PadState pad, string ready) =>
            pad == PadState.Ready ? ready : pad == PadState.Uncertain ? "no pad is sure to be free; the rocket would wait in orbit" : "no usable pad";

        /// <summary>Whether the rocket could land there now, on the pad chosen for it if there is one (Clustercraft.CanLandAtAsteroid).</summary>
        private static PadState PadAt(Clustercraft craft, AxialI hex, out string note)
        {
            // The rocket lands only on the pad remembered for that place, even when another one is free
            // (Clustercraft.CanLandAtAsteroid). A repeated trip goes back to the pad it left from.
            RocketClusterDestinationSelector selector = craft.ModuleInterface.GetClusterDestinationSelector();
            LaunchPad chosen = selector.GetDestinationPad(hex);
            if (selector.Repeat)
            {
                if (craft.Status == Clustercraft.CraftStatus.Grounded && hex == craft.Location) chosen = craft.ModuleInterface.CurrentPad;
                else if (hex == selector.PreviousDestination && hex != craft.Destination) chosen = PadLeftFrom(selector).Get();
            }
            if (chosen != null && chosen.GetMyWorldLocation() != hex) chosen = null;
            string chosenName = chosen != null ? Clean(chosen.GetProperName()) : null;
            string freePad = null;
            int total = 0;
            int occupied = 0;
            string lastFail = null;
            foreach (LaunchPad pad in Components.LaunchPads)
            {
                if (pad == null || pad.GetMyWorldLocation() != hex) continue;
                total++;
                Clustercraft.PadLandingStatus st = craft.CanLandAtPad(pad, out string reason);
                if (st == Clustercraft.PadLandingStatus.CanLandImmediately)
                {
                    if (chosen == null || pad == chosen)
                    {
                        note = $"pad ready ({Clean(pad.GetProperName())})";
                        return PadState.Ready;
                    }
                    freePad = Clean(pad.GetProperName());
                    continue;
                }
                if (st == Clustercraft.PadLandingStatus.CanLandEventually) occupied++;
                else if (reason != null) lastFail = Clean(reason);
            }
            if (freePad != null)
            {
                note = $"the rocket is set to land on {chosenName}, which it cannot use now; choose {freePad} instead";
                return PadState.Uncertain;
            }
            if (occupied > 0)
            {
                note = $"{occupied} pad(s) occupied" + (lastFail != null ? $", another unusable ({lastFail})" : "");
                return PadState.Uncertain;
            }
            note = total == 0 ? "no landing pad" : $"pad unusable ({lastFail ?? "blocked"})";
            return PadState.None;
        }

        private static int LoadedPioneerLanders(CraftModuleInterface parts)
        {
            int count = 0;
            foreach (Ref<RocketModuleCluster> modRef in parts.ClusterModules)
            {
                RocketModuleCluster mod = modRef.Get();
                JettisonableCargoModule.StatesInstance jet = mod != null ? mod.GetSMI<JettisonableCargoModule.StatesInstance>() : null;
                if (jet != null && !jet.ModuleDeployed && jet.ChooseDuplicant) count++;
            }
            return count;
        }

        private static bool Works(BuildingComplete building) =>
            !building.TryGetComponent(out Operational operational) || operational.IsOperational;

        private static bool LetsOxygenThrough(BuildingComplete port) =>
            !port.TryGetComponent(out Filterable filter) || filter.SelectedTag == GameTags.Void ||
            filter.SelectedTag == SimHashes.Oxygen.CreateTag() || filter.SelectedTag == SimHashes.ContaminatedOxygen.CreateTag();

        /// <summary>
        /// Seconds until someone runs short, when each has a private store (a tank, installed banks) and all draw on a shared one
        /// after their own is empty.
        /// </summary>
        private static float SecondsUntilShort(List<float> use, List<float> own, float shared)
        {
            var order = new List<int>();
            for (int i = 0; i < use.Count; i++) if (use[i] > 0f) order.Add(i);
            order.Sort((a, b) => (own[a] / use[a]).CompareTo(own[b] / use[b]));
            float time = 0f, drain = 0f;
            for (int k = 0; k < order.Count; k++)
            {
                float empties = own[order[k]] / use[order[k]];
                float needed = drain * (empties - time);
                if (needed > shared) return time + shared / drain;
                shared -= needed;
                time = empties;
                drain += use[order[k]];
            }
            return drain > 0f ? time + shared / drain : float.PositiveInfinity;
        }

        /// <summary>
        /// Like SecondsUntilShort for power banks, which one Bionic uses whole. Whoever runs empty first takes the next one,
        /// of the kind most others could have used too, so this does not count on them leaving the right bank for each other.
        /// </summary>
        private static float WholeBankSeconds(List<MinionIdentity> crew, List<float> watts, List<float> own, List<(string kind, float joules)> banks)
        {
            var left = banks.OrderByDescending(b => crew.Count(m => MayEat(m, b.kind))).ThenByDescending(b => b.joules).ToList();
            var empty = new List<float>();
            for (int i = 0; i < crew.Count; i++) empty.Add(watts[i] > 0f ? own[i] / watts[i] : float.PositiveInfinity);
            while (true)
            {
                int next = -1;
                for (int i = 0; i < empty.Count; i++) if (next < 0 || empty[i] < empty[next]) next = i;
                if (next < 0 || float.IsInfinity(empty[next])) return float.PositiveInfinity;
                int bank = left.FindIndex(b => MayEat(crew[next], b.kind));
                if (bank < 0) return empty[next];
                empty[next] += left[bank].joules / watts[next];
                left.RemoveAt(bank);
            }
        }

        private static bool MayEat(MinionIdentity dupe, string id) =>
            !dupe.TryGetComponent(out ConsumableConsumer consumer) || consumer.IsPermitted(id);

        private static Dictionary<string, float> CabinFoodKcal(WorldContainer interior)
        {
            var units = new Dictionary<string, float>(StringComparer.Ordinal);
            var kcal = new Dictionary<string, float>(StringComparer.Ordinal);
            if (interior.worldInventory == null) return kcal;
            WorldResourceAmountTracker<RationTracker>.Get().CountAmount(units, interior.worldInventory);
            foreach (KeyValuePair<string, float> food in units)
                if (EdiblesManager.TryGetFoodInfo(food.Key, out EdiblesManager.FoodInfo info))
                    kcal[food.Key] = food.Value * info.CaloriesPerUnit / 1000f;
            return kcal;
        }

        /// <summary>
        /// Seconds until someone runs short of what they may use: each has a private store and shares the rest by permission.
        /// Any group can be the first to run out, so every combination of different permissions is looked at.
        /// </summary>
        private static float SupplySeconds(List<MinionIdentity> crew, List<float> use, List<float> own, Dictionary<string, float> shared, out string first, out float certain)
        {
            first = null;
            certain = float.PositiveInfinity;
            var kinds = shared.Keys.ToList();
            var groups = Enumerable.Range(0, crew.Count)
                .GroupBy(i => string.Join("|", kinds.Where(k => MayEat(crew[i], k))), StringComparer.Ordinal)
                .Select(g => (members: g.ToList(), may: new HashSet<string>(kinds.Where(k => MayEat(crew[g.First()], k)), StringComparer.Ordinal)))
                .ToList();
            if (groups.Count > MaxDiets) throw new BridgeException($"The crew has more than {MaxDiets} different sets of permissions; give a smaller 'crew'.");
            // The best case shares perfectly. In the worst one the others use up what a picky one could have had.
            foreach (var group in groups)
            {
                var rivals = groups.Where(g => ReferenceEquals(g.may, group.may) || g.may.Overlaps(group.may)).SelectMany(g => g.members).ToList();
                certain = Mathf.Min(certain, SecondsUntilShort(rivals.ConvertAll(m => use[m]), rivals.ConvertAll(m => own[m]), group.may.Sum(k => shared[k])));
            }
            float best = float.PositiveInfinity;
            int all = (1 << groups.Count) - 1;
            for (int mask = all; mask > 0; mask--)
            {
                var chosen = Enumerable.Range(0, groups.Count).Where(g => (mask & (1 << g)) != 0).ToList();
                var members = chosen.SelectMany(g => groups[g].members).ToList();
                float usable = kinds.Where(k => chosen.Any(g => groups[g].may.Contains(k))).Sum(k => shared[k]);
                float seconds = SecondsUntilShort(members.ConvertAll(m => use[m]), members.ConvertAll(m => own[m]), usable);
                if (seconds >= best - 0.5f) continue;
                best = seconds;
                first = mask == all ? null : string.Join(", ", members.Select(m => Clean(crew[m].GetProperName())));
            }
            return best;
        }

        private const int MaxDiets = 10;

        /// <summary>
        /// Breathable gas in the open space each of the crew is in. A closed airtight door, a wall or any liquid ends that space:
        /// what is behind may be reachable, but that is not certain. With the crew in several spaces, the poorest one counts.
        /// Gas thinner than a Duplicant can breathe is left out, since that rest stays in the tiles.
        /// </summary>
        private static float CabinOxygen(WorldContainer interior, List<MinionIdentity> crew, RocketControlStation station, out float otherKg)
        {
            float thinnest = DUPLICANTSTATS.STANDARD.BaseStats.NO_OXYGEN_THRESHOLD;
            bool Breathable(int cell) => Grid.Element[cell].HasTag(GameTags.Breathable);
            var starts = new List<int>();
            foreach (MinionIdentity dupe in crew)
                if (dupe.GetMyWorldId() == interior.id) starts.Add(Grid.PosToCell(dupe));
            if (starts.Count == 0) // Nobody aboard yet: they come in through the cabin door.
                foreach (ClustercraftInteriorDoor door in Components.ClusterCraftInteriorDoors)
                    if (door != null && door.GetMyWorldId() == interior.id) starts.Add(Grid.PosToCell(door));
            if (starts.Count == 0 && station != null) starts.Add(Grid.PosToCell(station));

            var seen = new HashSet<int>();
            var todo = new Queue<int>();
            float poorest = float.PositiveInfinity;
            foreach (int start in starts)
            {
                if (!Grid.IsValidCell(start) || !seen.Add(start)) continue;
                todo.Enqueue(start);
                float space = 0f;
                while (todo.Count > 0)
                {
                    int cell = todo.Dequeue();
                    if (Breathable(cell)) space += Mathf.Max(0f, Grid.Mass[cell] - thinnest);
                    foreach (int next in new[] { Grid.CellAbove(cell), Grid.CellBelow(cell), Grid.CellLeft(cell), Grid.CellRight(cell) })
                    {
                        if (!Grid.IsValidCell(next) || Grid.WorldIdx[next] != interior.id || Grid.Solid[next] || Grid.IsLiquid(next)) continue;
                        if (seen.Add(next)) todo.Enqueue(next);
                    }
                }
                poorest = Mathf.Min(poorest, space);
            }
            if (float.IsInfinity(poorest)) poorest = 0f;

            float all = 0f;
            Vector2I min = interior.WorldOffset;
            Vector2I size = interior.WorldSize;
            for (int y = min.y; y < min.y + size.y; y++)
            {
                for (int x = min.x; x < min.x + size.x; x++)
                {
                    int cell = Grid.XYToCell(x, y);
                    if (Grid.IsValidCell(cell) && Grid.WorldIdx[cell] == interior.id && Breathable(cell)) all += Mathf.Max(0f, Grid.Mass[cell] - thinnest);
                }
            }
            otherKg = Mathf.Max(0f, all - poorest);
            return poorest;
        }

        private static bool IsSurfaceHostile(WorldContainer world, AxialI hex, out string reason)
        {
            // Sample around a landing pad on this world if one exists, otherwise sample top revealed non-solid cells.
            int sampleCenter = Grid.InvalidCell;
            foreach (LaunchPad pad in Components.LaunchPads)
            {
                if (pad != null && pad.GetMyWorldLocation() == hex)
                {
                    sampleCenter = pad.RocketBottomPosition;
                    break;
                }
            }

            int sampled = 0, breathable = 0, vacuum = 0, badTemp = 0, highRad = 0;
            if (Grid.IsValidCell(sampleCenter))
            {
                Grid.CellToXY(sampleCenter, out int cx, out int cy);
                for (int dy = 0; dy <= 4; dy++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int cell = Grid.XYToCell(cx + dx, cy + dy);
                        if (!Grid.IsValidCell(cell) || !Grid.IsVisible(cell) || Grid.Solid[cell]) continue;
                        SampleAtmosphereCell(cell, ref sampled, ref breathable, ref vacuum, ref badTemp, ref highRad);
                    }
                }
            }
            else
            {
                int topY = world.WorldOffset.y + world.WorldSize.y - 1;
                int minY = Math.Max(world.WorldOffset.y, topY - 25);
                int stepX = Math.Max(1, world.WorldSize.x / 16);
                for (int x = world.WorldOffset.x; x < world.WorldOffset.x + world.WorldSize.x; x += stepX)
                {
                    for (int y = topY; y >= minY; y--)
                    {
                        int cell = Grid.XYToCell(x, y);
                        if (!Grid.IsValidCell(cell) || !Grid.IsVisible(cell)) continue;
                        if (Grid.Solid[cell]) break;
                        SampleAtmosphereCell(cell, ref sampled, ref breathable, ref vacuum, ref badTemp, ref highRad);
                        break;
                    }
                }
            }

            if (sampled == 0) { reason = "surface unrevealed"; return true; }
            if (vacuum * 2 >= sampled) { reason = "vacuum"; return true; }
            if (highRad > 0) { reason = "high radiation"; return true; }
            if (badTemp * 2 >= sampled) { reason = "extreme temperature"; return true; }
            if (breathable * 2 < sampled) { reason = "unbreathable atmosphere"; return true; }
            reason = "breathable atmosphere";
            return false;
        }

        private static void SampleAtmosphereCell(int cell, ref int sampled, ref int breathable, ref int vacuum, ref int badTemp, ref int highRad)
        {
            sampled++;
            Element el = Grid.Element[cell];
            if (el.IsVacuum || Grid.Mass[cell] < 0.05f) { vacuum++; return; }
            if ((el.id == SimHashes.Oxygen || el.id == SimHashes.ContaminatedOxygen) && Grid.Mass[cell] >= 0.2f) breathable++;
            float tempC = Grid.Temperature[cell] - 273.15f;
            if (tempC < 0f || tempC > 60f) badTemp++;
            if (Sim.IsRadiationEnabled() && Grid.Radiation[cell] > 100f) highRad++;
        }
    }
}
