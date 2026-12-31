using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private const int MaxDesignSide = 64;

        private static readonly AccessTools.FieldRef<EnergyGenerator, float> EnergyGenRefillPct =
            AccessTools.FieldRefAccess<EnergyGenerator, float>("batteryRefillPercent");
        private static readonly AccessTools.FieldRef<ManualGenerator, float> ManualGenRefillPct =
            AccessTools.FieldRefAccess<ManualGenerator, float>("batteryRefillPercent");
        private static readonly AccessTools.FieldRef<OilWellCap, float> OilWellDepressurizePct =
            AccessTools.FieldRefAccess<OilWellCap, float>("depressurizePercent");

        private static readonly ObjectLayer[] DesignBuildingLayers =
        {
            ObjectLayer.Building, ObjectLayer.LadderTile, ObjectLayer.Gantry, ObjectLayer.AttachableBuilding,
            ObjectLayer.LogicGate, ObjectLayer.WireConnectors, ObjectLayer.LiquidConduitConnection,
            ObjectLayer.GasConduitConnection, ObjectLayer.SolidConduitConnection, ObjectLayer.TravelTubeConnection,
        };

        private static readonly ObjectLayer[] DesignTileLayers =
        {
            ObjectLayer.FoundationTile, ObjectLayer.PlasticTile,
        };

        /// <summary>
        /// Stable colony identifier from the save header (SaveGame.GameInfo.colonyGuid, created once at
        /// colony generation in SaveLoader.cs). Survives renaming saves and loading older saves of the
        /// same colony without modifying the save file.
        /// </summary>
        internal static string ColonyId()
        {
            if (SaveLoader.Instance == null) return null;
            SaveGame.GameInfo info = SaveLoader.Instance.GameInfo;
            if (info.colonyGuid != Guid.Empty) return info.colonyGuid.ToString();
            return SaveGame.GetSaveUniqueID(info);
        }

        /// <summary>
        /// Captures a reusable design (blueprint) from a box in a world: buildings with relative position,
        /// rotation, construction materials and copyable settings; tiles and backwalls; wires, pipes, rails,
        /// automation and transit tubes with their per-cell UtilityConnections; interior gases/liquids/vacuum;
        /// and summary totals (size, materials needed, research needed, power in/out) from live BuildingDefs.
        /// Strictly read-only and respects fog of war.
        /// </summary>
        private static JToken Design(JObject args)
        {
            if (Text(args, "x") == null || Text(args, "y") == null)
                throw new BridgeException("Give 'x' and 'y' (and optional 'width', 'height', 'world').");

            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            int left = Int(args, "x", 0, 0, world.Width - 1);
            int bottom = Int(args, "y", 0, 0, world.Height - 1);
            int width = Math.Min(Int(args, "width", 16, 1, MaxDesignSide), world.Width - left);
            int height = Math.Min(Int(args, "height", 16, 1, MaxDesignSide), world.Height - bottom);

            var utilitySpecs = new (ObjectLayer layer, string name, IUtilityNetworkMgr mgr)[]
            {
                (ObjectLayer.Wire, "wire", Game.Instance.electricalConduitSystem),
                (ObjectLayer.LiquidConduit, "liquid_pipe", Game.Instance.liquidConduitSystem),
                (ObjectLayer.GasConduit, "gas_pipe", Game.Instance.gasConduitSystem),
                (ObjectLayer.SolidConduit, "rail", Game.Instance.solidConduitSystem),
                (ObjectLayer.LogicWire, "automation", Game.Instance.logicCircuitSystem),
                (ObjectLayer.TravelTube, "transit_tube", Game.Instance.travelTubeSystem),
            };

            var seenBuildings = new HashSet<GameObject>();
            var buildingGroups = new Dictionary<string, (JObject entry, List<(int x, int y)> at)>(StringComparer.Ordinal);
            var partialBuildings = new List<string>();
            var tileGroups = new SortedDictionary<(string prefab, string mat), List<(int x, int y)>>();
            var backwallGroups = new SortedDictionary<(string prefab, string mat), List<(int x, int y)>>();
            var utilityGroups = new Dictionary<string, Dictionary<(string prefab, string mat, string conn), List<(int x, int y)>>>(StringComparer.Ordinal);

            var materialsKg = new Dictionary<string, float>(StringComparer.Ordinal);
            var researchIds = new SortedSet<string>(StringComparer.Ordinal);
            float powerInW = 0f;
            float powerOutW = 0f;
            int totalPieces = 0;

            var fluidSymbol = new Dictionary<Element, char>();
            var fluidStats = new Dictionary<Element, (int cells, float totalMass, float tempWeightedMass)>();
            int vacuumCells = 0;
            int unexplored = 0;
            var atmosphereRows = new JArray();
            var rowSb = new StringBuilder(width * 2);

            void TallyDef(BuildingComplete b, string[] mats)
            {
                BuildingDef def = b.Def;
                totalPieces++;
                if (def.Mass != null)
                {
                    for (int m = 0; m < def.Mass.Length; m++)
                    {
                        string elem = m < mats.Length ? mats[m] : (mats.Length > 0 ? mats[0] : "Unknown");
                        materialsKg[elem] = materialsKg.TryGetValue(elem, out float cur) ? cur + def.Mass[m] : def.Mass[m];
                    }
                }
                Tech tech = Db.Get().TechItems.TryGet(def.PrefabID)?.ParentTech;
                if (tech != null) researchIds.Add(tech.Id);
                if (def.RequiresPowerInput && def.EnergyConsumptionWhenActive > 0f)
                    powerInW += def.EnergyConsumptionWhenActive;
                if (def.GeneratorWattageRating > 0f)
                    powerOutW += def.GeneratorWattageRating;
            }

            void RecordBuilding(BuildingComplete b, bool isTileOrWall)
            {
                if (!seenBuildings.Add(b.gameObject)) return;
                int originCell = Grid.PosToCell(b);
                Grid.CellToXY(originCell, out int gx, out int gy);
                int rx = gx - world.WorldOffset.x - left;
                int ry = gy - world.WorldOffset.y - bottom;

                string prefab = b.Def.PrefabID;
                string[] mats = ConstructionMaterials(b);
                JObject settings = ExtractCopyableSettings(b.gameObject);

                bool originInside = rx >= 0 && rx < width && ry >= 0 && ry < height;
                if (!originInside)
                {
                    partialBuildings.Add($"{prefab}@{rx},{ry}");
                    return;
                }

                TallyDef(b, mats);

                if (isTileOrWall && settings == null && b.Orientation == Orientation.Neutral && mats.Length == 1)
                {
                    var target = b.Def.ObjectLayer == ObjectLayer.Backwall ? backwallGroups : tileGroups;
                    var key = (prefab, mats[0]);
                    if (!target.TryGetValue(key, out var pts)) target[key] = pts = new List<(int x, int y)>();
                    pts.Add((rx, ry));
                    return;
                }

                var entry = new JObject
                {
                    ["prefab"] = prefab,
                    ["mat"] = mats.Length == 1 ? (JToken)mats[0] : new JArray(mats),
                };
                if (b.Orientation != Orientation.Neutral) entry["rot"] = b.Orientation.ToString();
                if (settings != null && settings.Count > 0) entry["settings"] = settings;
                string same = entry.ToString(Newtonsoft.Json.Formatting.None);
                if (!buildingGroups.TryGetValue(same, out var group))
                    buildingGroups[same] = group = (entry, new List<(int x, int y)>());
                group.at.Add((rx, ry));
            }

            for (int ry = height - 1; ry >= 0; ry--)
            {
                rowSb.Clear();
                char runChar = '\0';
                int runCount = 0;
                int worldY = world.WorldOffset.y + bottom + ry;

                for (int rx = 0; rx < width; rx++)
                {
                    int cell = Grid.XYToCell(world.WorldOffset.x + left + rx, worldY);
                    char sym;
                    if (!Grid.IsVisible(cell))
                    {
                        sym = '?';
                        unexplored++;
                    }
                    else
                    {
                        Element elem = Grid.Element[cell];
                        if (elem.IsSolid)
                        {
                            sym = '#';
                        }
                        else if (elem.IsVacuum)
                        {
                            sym = '.';
                            vacuumCells++;
                        }
                        else
                        {
                            if (!fluidSymbol.TryGetValue(elem, out sym))
                            {
                                sym = fluidSymbol.Count < Symbols.Length ? Symbols[fluidSymbol.Count] : '~';
                                fluidSymbol[elem] = sym;
                            }
                            float mass = Grid.Mass[cell];
                            float temp = Grid.Temperature[cell];
                            fluidStats.TryGetValue(elem, out var st);
                            fluidStats[elem] = (st.cells + 1, st.totalMass + mass, st.tempWeightedMass + temp * mass);
                        }

                        // Buildings on functional layers.
                        for (int i = 0; i < DesignBuildingLayers.Length; i++)
                        {
                            GameObject go = Grid.Objects[cell, (int)DesignBuildingLayers[i]];
                            if (go != null && go.TryGetComponent(out BuildingComplete bc))
                                RecordBuilding(bc, isTileOrWall: false);
                        }

                        // Foundation / plastic tiles.
                        for (int i = 0; i < DesignTileLayers.Length; i++)
                        {
                            GameObject go = Grid.Objects[cell, (int)DesignTileLayers[i]];
                            if (go != null && go.TryGetComponent(out BuildingComplete bc))
                                RecordBuilding(bc, isTileOrWall: true);
                        }

                        // Backwalls.
                        GameObject bw = Grid.Objects[cell, (int)ObjectLayer.Backwall];
                        if (bw != null && bw.TryGetComponent(out BuildingComplete bwComp))
                            RecordBuilding(bwComp, isTileOrWall: true);

                        // Utility networks (wires, pipes, rails, automation, transit tubes) with connections.
                        for (int i = 0; i < utilitySpecs.Length; i++)
                        {
                            (ObjectLayer layer, string name, IUtilityNetworkMgr mgr) = utilitySpecs[i];
                            GameObject ugo = Grid.Objects[cell, (int)layer];
                            if (ugo == null || !ugo.TryGetComponent(out BuildingComplete ubc)) continue;
                            string[] mats = ConstructionMaterials(ubc);
                            TallyDef(ubc, mats);
                            UtilityConnections conn = mgr != null ? mgr.GetConnections(cell, is_physical_building: true) : 0;
                            if (!utilityGroups.TryGetValue(name, out var groups))
                                utilityGroups[name] = groups = new Dictionary<(string prefab, string mat, string conn), List<(int x, int y)>>();
                            var same = (ubc.Def.PrefabID, mats.Length > 0 ? mats[0] : "", FormatConnections(conn));
                            if (!groups.TryGetValue(same, out var at)) groups[same] = at = new List<(int x, int y)>();
                            at.Add((rx, ry));
                        }
                    }

                    if (runCount == 0) { runChar = sym; runCount = 1; }
                    else if (sym == runChar) runCount++;
                    else { AppendRunChar(rowSb, runChar, runCount); runChar = sym; runCount = 1; }
                }

                if (runCount > 0) AppendRunChar(rowSb, runChar, runCount);
                atmosphereRows.Add(rowSb.ToString());
            }

            var materialsObj = new JObject();
            foreach (var pair in materialsKg.OrderByDescending(p => p.Value))
                materialsObj[pair.Key] = Num(pair.Value, 1);

            var fluidsLegend = new JObject();
            var needsFluids = new JArray();
            foreach (var pair in fluidSymbol)
            {
                Element e = pair.Key;
                var st = fluidStats[e];
                float avgMass = st.cells > 0 ? st.totalMass / st.cells : 0f;
                float avgKelvin = st.totalMass > 0f ? st.tempWeightedMass / st.totalMass : 273.15f;
                string state = e.IsLiquid ? "l" : "g";
                fluidsLegend[pair.Value.ToString()] = new JArray(e.id.ToString(), state, st.cells, Num(avgMass, 2), Celsius(avgKelvin, 1));
                needsFluids.Add(new JObject
                {
                    ["element"] = e.id.ToString(),
                    ["state"] = e.IsLiquid ? "liquid" : "gas",
                    ["cells"] = st.cells,
                    ["total_kg"] = Num(st.totalMass, 2),
                    ["avg_kg"] = Num(avgMass, 2),
                    ["avg_c"] = Celsius(avgKelvin, 1),
                });
            }

            var result = new JObject
            {
                ["format"] = "oni-design-v1",
                ["summary"] = $"{width}x{height} design: {totalPieces} pieces, power in {Math.Round(powerInW)}W / out {Math.Round(powerOutW)}W, {researchIds.Count} techs.",
                ["size"] = new JObject { ["w"] = width, ["h"] = height },
                ["source"] = new JObject
                {
                    ["colony_id"] = ColonyId(),
                    ["colony"] = SaveGame.Instance.BaseName,
                    ["world"] = world.id,
                    ["world_name"] = WorldName(world),
                    ["x"] = left,
                    ["y"] = bottom,
                    ["cycle"] = GameClock.Instance.GetCycle() + 1,
                },
                ["materials"] = materialsObj,
                ["research"] = new JArray(researchIds),
                ["power"] = new JObject { ["in_w"] = Num(powerInW, 0), ["out_w"] = Num(powerOutW, 0) },
                ["piece_count"] = totalPieces,
                ["conventions"] = "Coords (x,y) relative to bottom-left (0,0); 'at' lists x,y positions and ranges (1-3,5 is x 1 to 3 at y 5) of each building's origin; rot defaults Neutral; conn flags L/R/U/D; atmosphere rows top-to-bottom (#=solid, .=vacuum, ?=unexplored, legend=[id,state,cells,avg_kg,avg_c]).",
            };

            if (unexplored > 0) result["unexplored"] = unexplored;
            if (partialBuildings.Count > 0) result["partial_buildings_excluded"] = new JArray(partialBuildings);
            if (buildingGroups.Count > 0)
            {
                var list = new JArray();
                foreach (var group in buildingGroups.OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    group.Value.entry["at"] = CompressCoords(group.Value.at);
                    list.Add(group.Value.entry);
                }
                result["buildings"] = list;
            }

            if (tileGroups.Count > 0)
            {
                var rows = new JArray();
                foreach (var g in tileGroups)
                    rows.Add(new JArray(g.Key.prefab, g.Key.mat, CompressCoords(g.Value)));
                result["tiles"] = MakeTable(new[] { "prefab", "mat", "at" }, rows);
            }
            if (backwallGroups.Count > 0)
            {
                var rows = new JArray();
                foreach (var g in backwallGroups)
                    rows.Add(new JArray(g.Key.prefab, g.Key.mat, CompressCoords(g.Value)));
                result["backwalls"] = MakeTable(new[] { "prefab", "mat", "at" }, rows);
            }
            if (utilityGroups.Count > 0)
            {
                var networks = new JObject();
                foreach (var pair in utilityGroups)
                {
                    var rows = new JArray();
                    foreach (var g in pair.Value) rows.Add(new JArray(g.Key.prefab, g.Key.mat, g.Key.conn, CompressCoords(g.Value)));
                    networks[pair.Key] = MakeTable(new[] { "prefab", "mat", "conn", "at" }, rows);
                }
                result["networks"] = networks;
            }

            var atmosphere = new JObject();
            if (vacuumCells > 0) atmosphere["vacuum_cells"] = vacuumCells;
            if (needsFluids.Count > 0) atmosphere["fluids"] = needsFluids;
            if (fluidsLegend.Count > 0) atmosphere["legend"] = fluidsLegend;
            atmosphere["rows"] = atmosphereRows;
            result["atmosphere"] = atmosphere;

            return result;
        }

        private static string FormatConnections(UtilityConnections conn)
        {
            if (conn == 0) return "";
            var sb = new StringBuilder(4);
            if ((conn & UtilityConnections.Left) != 0) sb.Append('L');
            if ((conn & UtilityConnections.Right) != 0) sb.Append('R');
            if ((conn & UtilityConnections.Up) != 0) sb.Append('U');
            if ((conn & UtilityConnections.Down) != 0) sb.Append('D');
            return sb.ToString();
        }

        private static string[] ConstructionMaterials(BuildingComplete building)
        {
            if (building.TryGetComponent(out Deconstructable decon) && decon.constructionElements != null && decon.constructionElements.Length > 0)
            {
                var mats = new string[decon.constructionElements.Length];
                for (int i = 0; i < decon.constructionElements.Length; i++)
                    mats[i] = decon.constructionElements[i].Name;
                return mats;
            }
            if (building.TryGetComponent(out PrimaryElement pe))
                return new[] { pe.ElementID.ToString() };
            return Array.Empty<string>();
        }

        /// <summary>
        /// Reads settings that ONI's CopyBuildingSettings (-905833192) copies, without mutating any game state.
        /// Returns null when the building has no non-default copyable settings.
        /// </summary>
        private static JObject ExtractCopyableSettings(GameObject go)
        {
            var s = new JObject();

            // Threshold sensors (temperature, pressure, conduit, mass, light, wattage, radiation, HEP, disease, modded).
            if (go.TryGetComponent(out IThresholdSwitch threshold))
            {
                s["threshold"] = Num(threshold.Threshold, 3);
                s["above"] = threshold.ActivateAboveThreshold;
                if (go.TryGetComponent(out LogicTemperatureSensor _) || go.TryGetComponent(out ConduitTemperatureSensor _))
                    s["threshold_c"] = Celsius(threshold.Threshold, 1);
            }

            // Activation range targets (Smart Battery, Smart Reservoir, Massage Table, etc.).
            if (go.TryGetComponent(out IActivationRangeTarget range))
            {
                s["activate"] = Num(range.ActivateValue, 1);
                s["deactivate"] = Num(range.DeactivateValue, 1);
            }

            // User-controlled capacity (Storage Bin, Refrigerator, Ration Box, Object Dispenser, Bottler, etc.).
            if (go.TryGetComponent(out IUserControlledCapacity cap) && cap.UserMaxCapacity < cap.MaxCapacity - 0.001f)
                s["max_kg"] = Num(cap.UserMaxCapacity, 1);

            if (go.TryGetComponent(out LogicTimerSensor timer))
            {
                s["on_s"] = Num(timer.onDuration, 2);
                s["off_s"] = Num(timer.offDuration, 2);
                if (timer.displayCyclesMode) s["cycles_mode"] = true;
            }

            if (go.TryGetComponent(out LogicTimeOfDaySensor tod))
            {
                s["start"] = Num(tod.startTime, 3);
                s["duration"] = Num(tod.duration, 3);
            }

            if (go.TryGetComponent(out LogicGateBuffer buf))
                s["delay_s"] = Num(buf.DelayAmount, 2);
            if (go.TryGetComponent(out LogicGateFilter flt))
                s["delay_s"] = Num(flt.DelayAmount, 2);

            if (go.TryGetComponent(out LogicCounter counter))
            {
                s["max_count"] = counter.maxCount;
                if (counter.resetCountAtMax) s["reset_at_max"] = true;
                if (counter.advancedMode) s["advanced"] = true;
            }

            if (go.TryGetComponent(out LogicRibbonReader reader))
                s["bit"] = reader.selectedBit;
            if (go.TryGetComponent(out LogicRibbonWriter writer))
                s["bit"] = writer.selectedBit;

            if (go.TryGetComponent(out LogicCritterCountSensor critter))
            {
                s["count"] = critter.countThreshold;
                s["above"] = critter.activateOnGreaterThan;
                s["critters"] = critter.countCritters;
                s["eggs"] = critter.countEggs;
            }

            if (go.TryGetComponent(out LogicSwitch lsw))
                s["on"] = lsw.IsSwitchedOn;
            else if (go.TryGetComponent(out CircuitSwitch csw))
                s["on"] = csw.IsSwitchedOn;

            if (go.TryGetComponent(out LogicAlarm alarm))
            {
                if (!string.IsNullOrEmpty(alarm.notificationName)) s["alarm_name"] = Clean(alarm.notificationName);
                s["alarm_type"] = alarm.notificationType.ToString();
                if (alarm.pauseOnNotify) s["pause"] = true;
                if (alarm.zoomOnNotify) s["zoom"] = true;
                s["cooldown"] = Num(alarm.cooldown, 1);
            }

            if (go.TryGetComponent(out Filterable filterable) && filterable.SelectedTag.IsValid)
                s["filter"] = filterable.SelectedTag.Name;

            if (go.TryGetComponent(out TreeFilterable treeFilter))
            {
                HashSet<Tag> tags = treeFilter.GetTags();
                if (tags != null && tags.Count > 0)
                    s["filters"] = new JArray(tags.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
            }
            else if (go.TryGetComponent(out FlatTagFilterable flatFilter) && flatFilter.selectedTags != null && flatFilter.selectedTags.Count > 0)
            {
                s["filters"] = new JArray(flatFilter.selectedTags.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
            }

            if (go.TryGetComponent(out Storage storage) && storage.GetOnlyFetchMarkedItems())
                s["sweep_only"] = true;

            if (go.TryGetComponent(out Door door) && door.RequestedState != Door.ControlState.Auto && door.RequestedState != Door.ControlState.NumStates)
                s["door_state"] = door.RequestedState.ToString();

            if (go.TryGetComponent(out Valve valve))
                s["flow_kg_s"] = Num(valve.DesiredFlow, 3);

            if (go.TryGetComponent(out LimitValve limitValve))
                s["limit_kg"] = Num(limitValve.Limit, 2);

            if (go.TryGetComponent(out Automatable automatable) && automatable.GetAutomationOnly())
                s["auto_only"] = true;

            if (go.TryGetComponent(out BottleEmptier emptier) && emptier.allowManualPumpingStationFetching)
                s["auto_bottle"] = true;

            if (go.TryGetComponent(out DirectionControl dir) && dir.allowedDirection != WorkableReactable.AllowedDirection.Any)
                s["direction"] = dir.allowedDirection.ToString();

            if (go.TryGetComponent(out EnergyGenerator egen) && !egen.ignoreBatteryRefillPercent)
                s["refill_pct"] = Num(EnergyGenRefillPct(egen) * 100f, 0);
            else if (go.TryGetComponent(out ManualGenerator mgen))
                s["refill_pct"] = Num(ManualGenRefillPct(mgen) * 100f, 0);

            if (go.TryGetComponent(out PlantablePlot plot))
            {
                Tag seed = plot.requestedEntityTag;
                if (!seed.IsValid && plot.Occupant != null && plot.Occupant.TryGetComponent(out SeedProducer sp))
                    seed = TagManager.Create(sp.seedInfo.seedId);
                if (seed.IsValid) s["seed"] = seed.Name;
            }

            if (go.TryGetComponent(out HighEnergyParticleRedirector hepRedir))
                s["hep_dir"] = hepRedir.Direction.ToString();

            if (go.TryGetComponent(out HighEnergyParticleSpawner hepSpawn))
            {
                s["hep_dir"] = hepSpawn.Direction.ToString();
                s["hep_threshold"] = Num(hepSpawn.particleThreshold, 0);
            }

            if (go.TryGetComponent(out BaggableCritterCapacityTracker capTracker))
                s["critter_limit"] = capTracker.creatureLimit;

            if (go.TryGetComponent(out OilWellCap oilWell))
                s["depressurize_pct"] = Num(OilWellDepressurizePct(oilWell) * 100f, 0);

            StorageTile.Instance storageTile = go.GetSMI<StorageTile.Instance>();
            if (storageTile != null)
            {
                if (storageTile.TargetTag.IsValid && storageTile.TargetTag != StorageTile.INVALID_TAG)
                    s["target_item"] = storageTile.TargetTag.Name;
                if (storageTile.UserMaxCapacity < storageTile.MaxCapacity - 0.001f)
                    s["max_kg"] = Num(storageTile.UserMaxCapacity, 1);
            }

            if (go.TryGetComponent(out ComplexFabricator fab))
            {
                if (fab.ForbidMutantSeeds) s["forbid_mutant"] = true;
                var recipes = new JObject();
                foreach (ComplexRecipe recipe in fab.GetRecipes())
                {
                    int q = fab.GetRecipeQueueCount(recipe);
                    if (q != 0)
                        recipes[recipe.id] = q == ComplexFabricator.QUEUE_INFINITE ? (JToken)"forever" : q;
                }
                if (recipes.Count > 0) s["recipes"] = recipes;
            }

            if (go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled)
                s["disabled"] = true;

            if (go.TryGetComponent(out Prioritizable prio) && prio.IsPrioritizable())
            {
                int pv = prio.GetMasterPriority().priority_value;
                if (pv != 5) s["priority"] = pv;
            }

            return s.Count > 0 ? s : null;
        }
    }
}
