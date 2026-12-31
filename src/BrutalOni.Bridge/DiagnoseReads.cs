using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private const int DiagMaxDepth = 8;
        private const int DiagMaxLogicDepth = 12;
        private const int DiagMaxLogicNodes = 32;
        private const int DiagMaxWireScan = 256;
        private const int DiagMaxPickupableScan = 64;
        private const int DiagMaxAggregateBuildings = 4000;
        private const int DiagMaxSourcesPerNet = 4;

        private static readonly AccessTools.FieldRef<ConduitConsumer, int> ConsumerUtilityCell =
            AccessTools.FieldRefAccess<ConduitConsumer, int>("utilityCell");
        private static readonly AccessTools.FieldRef<ConduitDispenser, int> DispenserUtilityCell =
            AccessTools.FieldRefAccess<ConduitDispenser, int>("utilityCell");
        private static readonly AccessTools.FieldRef<SolidConduitConsumer, int> SolidConsumerUtilityCell =
            AccessTools.FieldRefAccess<SolidConduitConsumer, int>("utilityCell");
        private static readonly AccessTools.FieldRef<SolidConduitDispenser, int> SolidDispenserUtilityCell =
            AccessTools.FieldRefAccess<SolidConduitDispenser, int>("utilityCell");
        private static readonly AccessTools.FieldRef<ConduitBridge, int> BridgeInputCell =
            AccessTools.FieldRefAccess<ConduitBridge, int>("inputCell");
        private static readonly AccessTools.FieldRef<ConduitBridge, int> BridgeOutputCell =
            AccessTools.FieldRefAccess<ConduitBridge, int>("outputCell");
        private static readonly AccessTools.FieldRef<SolidConduitBridge, int> SolidBridgeInputCell =
            AccessTools.FieldRefAccess<SolidConduitBridge, int>("inputCell");
        private static readonly AccessTools.FieldRef<SolidConduitBridge, int> SolidBridgeOutputCell =
            AccessTools.FieldRefAccess<SolidConduitBridge, int>("outputCell");
        private static readonly AccessTools.FieldRef<ValveBase, int> ValveInputCell =
            AccessTools.FieldRefAccess<ValveBase, int>("inputCell");
        private static readonly AccessTools.FieldRef<ValveBase, int> ValveOutputCell =
            AccessTools.FieldRefAccess<ValveBase, int>("outputCell");
        private static readonly AccessTools.FieldRef<ManualDeliveryKG, Storage> ManualDeliveryStorage =
            AccessTools.FieldRefAccess<ManualDeliveryKG, Storage>("storage");
        private static readonly AccessTools.FieldRef<EnergyGenerator, Storage> EnergyGeneratorStorage =
            AccessTools.FieldRefAccess<EnergyGenerator, Storage>("storage");

        private static readonly ObjectLayer[] TileBuildingLayers =
        {
            ObjectLayer.Building,
            ObjectLayer.FoundationTile,
            ObjectLayer.AttachableBuilding,
            ObjectLayer.LogicGate,
            ObjectLayer.Backwall,
            ObjectLayer.Wire,
            ObjectLayer.LiquidConduit,
            ObjectLayer.GasConduit,
            ObjectLayer.SolidConduit,
            ObjectLayer.LogicWire,
        };

        private sealed class DiagCause
        {
            internal int Rank;
            internal string Kind;
            internal string Key;
            internal string Cause;
            internal string Fix;
            internal readonly List<string> Chain = new List<string>();
        }

        private sealed class DiagResult
        {
            internal GameObject Target;
            internal WorldContainer World;
            internal readonly List<DiagCause> Causes = new List<DiagCause>();
            internal readonly List<string> Unknown = new List<string>();
            internal readonly HashSet<string> CoveredFlags = new HashSet<string>(StringComparer.Ordinal);
        }

        private sealed class DiagContext
        {
            internal readonly Dictionary<int, List<MinionIdentity>> DupesByWorld = new Dictionary<int, List<MinionIdentity>>();
            internal readonly Dictionary<int, List<Chore>> ChoresByWorld = new Dictionary<int, List<Chore>>();
            internal readonly Dictionary<ushort, List<Generator>> GensByCircuit = new Dictionary<ushort, List<Generator>>();
            internal readonly Dictionary<ushort, List<PowerTransformer>> TransformersByCircuit = new Dictionary<ushort, List<PowerTransformer>>();
            internal readonly Dictionary<ushort, List<Battery>> StorageBatteriesByCircuit = new Dictionary<ushort, List<Battery>>();
            internal readonly Dictionary<ushort, DiagCause> CircuitCache = new Dictionary<ushort, DiagCause>();
            internal readonly HashSet<int> CircuitCacheUnknown = new HashSet<int>();
            internal bool CircuitsIndexed;

            internal List<MinionIdentity> GetWorldDupes(int worldId)
            {
                if (!DupesByWorld.TryGetValue(worldId, out List<MinionIdentity> list))
                {
                    list = new List<MinionIdentity>();
                    foreach (MinionIdentity m in Components.LiveMinionIdentities.GetWorldItems(worldId))
                        if (m != null) list.Add(m);
                    DupesByWorld[worldId] = list;
                }
                return list;
            }

            internal List<Chore> GetWorldChores(int worldId)
            {
                if (!ChoresByWorld.TryGetValue(worldId, out List<Chore> list))
                {
                    list = null;
                    if (GlobalChoreProvider.Instance != null && GlobalChoreProvider.Instance.choreWorldMap != null)
                        GlobalChoreProvider.Instance.choreWorldMap.TryGetValue(worldId, out list);
                    ChoresByWorld[worldId] = list;
                }
                return list;
            }

            internal void EnsureCircuitsIndexed()
            {
                if (CircuitsIndexed) return;
                CircuitsIndexed = true;
                foreach (Generator g in Components.Generators.Items)
                {
                    if (g == null) continue;
                    ushort cid = g.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    if (g is PowerTransformer pt)
                    {
                        if (!TransformersByCircuit.TryGetValue(cid, out var list)) TransformersByCircuit[cid] = list = new List<PowerTransformer>();
                        list.Add(pt);
                    }
                    else
                    {
                        if (!GensByCircuit.TryGetValue(cid, out var list)) GensByCircuit[cid] = list = new List<Generator>();
                        list.Add(g);
                    }
                }
                foreach (Battery b in Components.Batteries.Items)
                {
                    if (b == null || !IsStorage(b)) continue;
                    ushort cid = b.CircuitID;
                    if (cid == CircuitManager.INVALID_ID) continue;
                    if (!StorageBatteriesByCircuit.TryGetValue(cid, out var list)) StorageBatteriesByCircuit[cid] = list = new List<Battery>();
                    list.Add(b);
                }
            }
        }

        /// <summary>
        /// "Why is this not working?" Diagnoses one building by id or tile (x, y), or summarizes shared root causes
        /// across broken buildings in a world or matching a building type query. Read-only and bounded for large networks.
        /// </summary>
        private static JToken Diagnose(JObject args)
        {
            var ctx = new DiagContext();
            if (Text(args, "id") != null)
            {
                int id = Int(args, "id", 0, int.MinValue, int.MaxValue);
                KPrefabID target = KPrefabIDTracker.Get().GetInstance(id);
                if (target == null)
                    throw new BridgeException("No object has that id now. It may have been removed; ids come from the other tools.");
                GameObject go = target.gameObject;
                WorldContainer world = go.GetMyWorld();
                if (world == null || !world.IsDiscovered || !Grid.IsVisible(Grid.PosToCell(go)))
                    throw new BridgeException("That object is not somewhere you can see.");
                return FormatSingleDiagnosis(DiagnoseBuilding(go, world, ctx, 0, new HashSet<int>()));
            }

            if (Text(args, "x") != null || Text(args, "y") != null)
            {
                if (Text(args, "x") == null || Text(args, "y") == null)
                    throw new BridgeException("Give both 'x' and 'y' to diagnose a tile.");
                WorldContainer at = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
                int x = Int(args, "x", 0, 0, at.Width - 1);
                int y = Int(args, "y", 0, 0, at.Height - 1);
                int cell = Grid.XYToCell(at.WorldOffset.x + x, at.WorldOffset.y + y);
                if (!Grid.IsVisible(cell))
                    throw new BridgeException("That position is unexplored.");
                var found = new List<GameObject>();
                var seen = new HashSet<GameObject>();
                for (int i = 0; i < TileBuildingLayers.Length; i++)
                {
                    GameObject candidate = Grid.Objects[cell, (int)TileBuildingLayers[i]];
                    if (candidate != null && seen.Add(candidate) && candidate.TryGetComponent(out KPrefabID _))
                        found.Add(candidate);
                }
                if (found.Count == 0)
                    throw new BridgeException($"No building, wire, pipe, or automation gate at ({x},{y}) on {WorldName(at)}.");
                JObject answer = FormatSingleDiagnosis(DiagnoseBuilding(found[0], at, ctx, 0, new HashSet<int>()));
                if (found.Count > 1)
                {
                    var others = new JArray();
                    for (int i = 1; i < found.Count; i++) others.Add(TagBuilding(found[i], at));
                    answer["also_at_tile"] = others;
                }
                return answer;
            }

            return DiagnoseAggregate(args, ctx);
        }

        // ---- Aggregate mode: shared root causes across many broken buildings ----

        private sealed class SharedCauseGroup
        {
            internal DiagCause Sample;
            internal int Count;
            internal readonly Dictionary<string, int> PrefabCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            internal readonly List<string> Examples = new List<string>();
        }

        private static JToken DiagnoseAggregate(JObject args, DiagContext ctx)
        {
            string query = Text(args, "query");
            int limit = Int(args, "limit", 12, 1, 100);
            List<WorldContainer> worlds = WantedWorlds(args);

            int checkedCount = 0;
            int brokenCount = 0;
            int diagnosed = 0;
            bool capped = false;
            var groups = new Dictionary<string, SharedCauseGroup>(StringComparer.Ordinal);
            var unknownSet = new HashSet<string>(StringComparer.Ordinal);

            foreach (WorldContainer world in worlds)
            {
                if (StillCounting(world))
                    unknownSet.Add($"Resource counts still updating on {WorldName(world)}");

                foreach (BuildingComplete b in Components.BuildingCompletes.GetWorldItems(world.id))
                {
                    if (b == null) continue;
                    int cell = Grid.PosToCell(b);
                    if (!Grid.IsVisible(cell)) continue;
                    if (query != null && !Has(b.PrefabID().Name, query) && !Has(Clean(b.GetProperName()), query))
                        continue;

                    // Plain tiles have nothing that could stop working and are most of what stands in a colony.
                    if (b.TryGetComponent(out SimCellOccupier _) && !b.TryGetComponent(out Operational _)) continue;
                    checkedCount++;
                    if (!NeedsDiagnosisInAggregate(b.gameObject)) continue;
                    if (++diagnosed > DiagMaxAggregateBuildings)
                    {
                        capped = true;
                        break;
                    }

                    DiagResult diag = DiagnoseBuilding(b.gameObject, world, ctx, 0, new HashSet<int>());
                    foreach (string u in diag.Unknown) unknownSet.Add(u.TrimEnd('.'));
                    if (diag.Causes.Count == 0) continue;

                    brokenCount++;
                    DiagCause primary = diag.Causes[0];
                    string groupKey = string.IsNullOrEmpty(primary.Key) ? $"{primary.Kind}:{primary.Cause}" : primary.Key;
                    if (!groups.TryGetValue(groupKey, out SharedCauseGroup g))
                    {
                        g = new SharedCauseGroup { Sample = primary };
                        groups[groupKey] = g;
                    }
                    g.Count++;
                    string prefab = b.PrefabID().Name;
                    g.PrefabCounts[prefab] = g.PrefabCounts.TryGetValue(prefab, out int c) ? c + 1 : 1;
                    if (g.Examples.Count < 2) g.Examples.Add(TagBuilding(b.gameObject, world));
                }
                if (capped) break;
            }

            if (capped)
                unknownSet.Add($"Stopped after tracing {DiagMaxAggregateBuildings} buildings with trouble; narrow 'world' or 'query' to inspect the rest.");

            List<SharedCauseGroup> ordered = groups.Values.OrderByDescending(g => g.Count).ThenBy(g => g.Sample.Rank).ToList();
            string summary;
            if (brokenCount == 0)
            {
                summary = unknownSet.Count == 0
                    ? $"All {checkedCount} checked buildings are working fine."
                    : $"No broken buildings found in {checkedCount} checked (some checks incomplete; see unknown).";
            }
            else
            {
                SharedCauseGroup top = ordered[0];
                summary = $"{brokenCount} broken of {checkedCount} checked across {ordered.Count} shared cause{(ordered.Count == 1 ? "" : "s")}; top ({top.Count}): {top.Sample.Cause}";
            }

            var result = new JObject
            {
                ["result"] = summary,
                ["checked"] = checkedCount,
                ["broken"] = brokenCount,
                ["shared_causes_total"] = ordered.Count,
            };

            if (ordered.Count > 0)
            {
                var causeArr = new JArray();
                int take = Math.Min(ordered.Count, limit);
                for (int i = 0; i < take; i++)
                {
                    SharedCauseGroup g = ordered[i];
                    var entry = new JObject
                    {
                        ["count"] = g.Count,
                        ["kind"] = g.Sample.Kind,
                        ["cause"] = g.Sample.Cause,
                        ["affected"] = CountsObject(g.PrefabCounts),
                        ["examples"] = new JArray(g.Examples),
                    };
                    causeArr.Add(entry);
                }
                result["shared_causes"] = causeArr;
                if (ordered.Count > take)
                    result["hint"] = $"Top {take} of {ordered.Count} causes; raise 'limit' or narrow with 'world' or 'query'. diagnose with the id after # shows the fix and the whole chain.";
            }

            if (unknownSet.Count > 0)
                result["unknown"] = new JArray(unknownSet.OrderBy(s => s, StringComparer.Ordinal));
            return result;
        }

        /// <summary>Fast pre-filter for aggregate mode so healthy buildings are skipped without full network tracing.</summary>
        private static bool NeedsDiagnosisInAggregate(GameObject go)
        {
            if (go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled) return true;
            if (go.TryGetComponent(out BuildingHP hp) && hp.IsBroken) return true;
            if (go.TryGetComponent(out Structure structure) && structure.IsEntombed()) return true;
            if (go.TryGetComponent(out Floodable floodable) && floodable.IsFlooded) return true;
            if (go.TryGetComponent(out Operational op) && !op.IsOperational) return true;
            if (go.TryGetComponent(out ConduitDispenser disp) && disp.blocked) return true;
            if (go.TryGetComponent(out ConduitConsumer cons) && (!cons.IsConnected || !cons.IsSatisfied)) return true;
            if (go.TryGetComponent(out RoomTracker rt) &&
                (rt.requirement == RoomTracker.Requirement.Required || rt.requirement == RoomTracker.Requirement.CustomRequired) &&
                !rt.IsInCorrectRoom())
                return true;
            if (HasProblem(go)) return true;
            return false;
        }

        // ---- Single-building formatting ----

        private static JObject FormatSingleDiagnosis(DiagResult diag)
        {
            GameObject go = diag.Target;
            WorldContainer world = diag.World;
            bool ok = diag.Causes.Count == 0;

            string resultLine;
            if (ok)
            {
                string state = BuildingStateLabel(go);
                resultLine = diag.Unknown.Count == 0
                    ? $"Working fine ({state}): no blockers found for {TagBuilding(go, world)}."
                    : $"No blockers found ({state}) for {TagBuilding(go, world)}, but some checks were incomplete (see unknown).";
            }
            else
            {
                DiagCause first = diag.Causes[0];
                resultLine = diag.Causes.Count == 1
                    ? $"{first.Cause} — Fix: {first.Fix}"
                    : $"{first.Cause} (+{diag.Causes.Count - 1} other) — Fix: {first.Fix}";
            }

            var bObj = new JObject
            {
                ["id"] = IdOf(go),
                ["prefab"] = PrefabOf(go),
                ["name"] = Clean(go.GetProperName()),
                ["world"] = world.id,
            };
            PutPosition(bObj, world, Grid.PosToCell(go));
            string st = BuildingStateLabel(go);
            if (st != null) bObj["state"] = st;

            var output = new JObject
            {
                ["result"] = resultLine,
                ["ok"] = ok,
                ["building"] = bObj,
            };

            if (diag.Causes.Count > 0)
            {
                var arr = new JArray();
                for (int i = 0; i < diag.Causes.Count; i++)
                {
                    DiagCause c = diag.Causes[i];
                    var cObj = new JObject
                    {
                        ["kind"] = c.Kind,
                        ["cause"] = c.Cause,
                        ["fix"] = c.Fix,
                    };
                    if (c.Chain.Count > 0) cObj["chain"] = new JArray(c.Chain);
                    arr.Add(cObj);
                }
                output["causes"] = arr;
            }

            JArray status = StatusItems(go);
            if (status.Count > 0) output["status"] = status;
            if (diag.Unknown.Count > 0) output["unknown"] = new JArray(diag.Unknown.Distinct(StringComparer.Ordinal));
            return output;
        }

        // ---- Core recursive building diagnosis ----

        private static DiagResult DiagnoseBuilding(GameObject go, WorldContainer world, DiagContext ctx, int depth, HashSet<int> visitedBuildings)
        {
            var diag = new DiagResult { Target = go, World = world };
            int instId = IdOf(go);
            if (!visitedBuildings.Add(instId))
            {
                diag.Unknown.Add($"Cycle stopped at {TagBuilding(go, world)}");
                return diag;
            }
            if (depth > DiagMaxDepth)
            {
                diag.Unknown.Add($"Trace depth limit ({DiagMaxDepth}) reached at {TagBuilding(go, world)}");
                return diag;
            }

            // 1. Under construction
            if (go.TryGetComponent(out BuildingUnderConstruction _))
            {
                AddCause(diag, 10, "construction", $"build:{instId}",
                    $"{TagBuilding(go, world)} is still under construction.",
                    "Finish building it (ensure materials and a Duplicant can reach it).",
                    TagBuilding(go, world) + " is a blueprint/under construction");
                CheckDuplicantAvailability(diag, go, world, ctx, null, "construction");
                SortCauses(diag);
                return diag;
            }

            // 2. Disabled by player
            if (go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled)
            {
                diag.CoveredFlags.Add(BuildingEnabledButton.EnabledFlag.Name);
                AddCause(diag, 20, "disabled", $"disabled:{instId}",
                    $"{TagBuilding(go, world)} is disabled by the player.",
                    "Enable the building.",
                    TagBuilding(go, world) + " has BuildingEnabledButton=off");
            }

            // 3. Broken / Damaged
            if (go.TryGetComponent(out BuildingHP hp))
            {
                if (hp.IsBroken)
                {
                    diag.CoveredFlags.Add("healthy");
                    string src = Clean(hp.GetDamageSourceInfo().source);
                    string why = string.IsNullOrEmpty(src) ? "broken (0 HP)" : $"broken by {src} (0/{hp.MaxHitPoints} HP)";
                    AddCause(diag, 30, "damaged", $"broken:{instId}",
                        $"{TagBuilding(go, world)} is {why}.",
                        "Repair the building and fix the damage source" + (string.IsNullOrEmpty(src) ? "." : $" ({src})."),
                        $"{TagBuilding(go, world)} HP=0/{hp.MaxHitPoints}" + (string.IsNullOrEmpty(src) ? "" : $" ({src})"));
                }
                else if (hp.NeedsRepairs)
                {
                    string src = Clean(hp.GetDamageSourceInfo().source);
                    AddCause(diag, 140, "damaged", $"damaged:{instId}",
                        $"{TagBuilding(go, world)} is damaged ({hp.HitPoints}/{hp.MaxHitPoints} HP{(string.IsNullOrEmpty(src) ? "" : ", " + src)}).",
                        "Repair it before it breaks.",
                        $"{TagBuilding(go, world)} HP={hp.HitPoints}/{hp.MaxHitPoints}");
                }
            }

            // 4. Entombed
            if (go.TryGetComponent(out Structure structure) && structure.IsEntombed())
            {
                diag.CoveredFlags.Add(Structure.notEntombedFlag.Name);
                string buriedBy = DescribeEntombing(go, world);
                AddCause(diag, 40, "entombed", $"entombed:{instId}",
                    $"{TagBuilding(go, world)} is entombed{buriedBy}.",
                    "Dig out the solid tiles covering the building.",
                    $"{TagBuilding(go, world)} entombed{buriedBy}");
            }

            // 5. Flooded
            if (go.TryGetComponent(out Floodable floodable) && floodable.IsFlooded)
            {
                diag.CoveredFlags.Add(Floodable.notFloodedFlag.Name);
                string liquidInfo = DescribeFlooding(go, world);
                AddCause(diag, 50, "flooded", $"flooded:{instId}",
                    $"{TagBuilding(go, world)} is flooded{liquidInfo}.",
                    "Mop, pump, or drain the liquid from the building's tiles.",
                    $"{TagBuilding(go, world)} flooded{liquidInfo}");
            }

            // 6. Overheated / Temperature
            CheckTemperature(diag, go, world);

            // 7. Automation signals holding it off
            CheckAutomation(diag, go, world, ctx);

            // 8. Power (circuit, generators, transformers, batteries, overload, switches, broken wires)
            CheckPower(diag, go, world, ctx, depth, visitedBuildings);

            // 9. Pipes, rails, and ambient element inputs/outputs
            CheckConduits(diag, go, world, ctx, depth, visitedBuildings);

            // 10. Room requirement
            CheckRoom(diag, go, world);

            // 11. Materials, fuel, recipes, filters
            bool needsDelivery = CheckMaterials(diag, go, world, ctx);

            // 12. Generator-specific checks (SolarPanel, SteamTurbine, ManualGenerator)
            CheckSpecialGenerators(diag, go, world, ctx);

            // 13. Duplicant availability (only if building needs a dupe or delivery/repair)
            CheckDuplicantNeeds(diag, go, world, ctx, needsDelivery);

            // 14. Any remaining false Operational.Flags or uncovered problem status items
            CheckRemainingFlagsAndStatus(diag, go, world);

            SortCauses(diag);
            return diag;
        }

        // ---- 4 & 5: Entombing & Flooding detail helpers ----

        private static string DescribeEntombing(GameObject go, WorldContainer world)
        {
            if (!go.TryGetComponent(out Building building) || building.PlacementCells == null) return "";
            var elems = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < building.PlacementCells.Length; i++)
            {
                int c = building.PlacementCells[i];
                if (Grid.IsValidCell(c) && Grid.Element[c].IsSolid && !Grid.Foundation[c])
                    elems.Add(Grid.Element[c].id.ToString());
            }
            return elems.Count > 0 ? $" in {string.Join(", ", elems)}" : "";
        }

        private static string DescribeFlooding(GameObject go, WorldContainer world)
        {
            if (!go.TryGetComponent(out Building building) || building.PlacementCells == null) return "";
            for (int i = 0; i < building.PlacementCells.Length; i++)
            {
                int c = building.PlacementCells[i];
                if (Grid.IsValidCell(c) && Grid.IsSubstantialLiquid(c))
                    return $" in {Grid.Element[c].id} ({Num(Grid.Mass[c], 0)} kg at {Coord(world, c)})";
            }
            return "";
        }

        // ---- 6: Temperature / Overheating ----

        private static void CheckTemperature(DiagResult diag, GameObject go, WorldContainer world)
        {
            if (!go.TryGetComponent(out PrimaryElement pe)) return;
            float tempK = pe.Temperature;

            if (go.TryGetComponent(out Overheatable overheatable))
            {
                bool isOverheated = overheatable.smi != null && overheatable.smi.IsInsideState(overheatable.smi.sm.overheated);
                float? overheatK = ReadOverheatTempSafe(go, overheatable);
                if (isOverheated || (overheatK.HasValue && tempK >= overheatK.Value))
                {
                    string limStr = overheatK.HasValue ? $" (limit {Celsius(overheatK.Value, 0)}°C)" : "";
                    AddCause(diag, 60, "temperature", $"overheat:{IdOf(go)}",
                        $"{TagBuilding(go, world)} is overheated at {Celsius(tempK, 1)}°C{limStr}.",
                        "Cool the building below its overheat temperature or rebuild it from a higher-overheat material.",
                        $"{TagBuilding(go, world)} at {Celsius(tempK, 1)}°C{limStr}");
                }
            }

            if (go.TryGetComponent(out SteamTurbine turbine) && tempK > turbine.maxBuildingTemperature)
            {
                AddCause(diag, 60, "temperature", $"turbine_hot:{IdOf(go)}",
                    $"{TagBuilding(go, world)} is too hot at {Celsius(tempK, 1)}°C (max {Celsius(turbine.maxBuildingTemperature, 0)}°C).",
                    $"Cool the Steam Turbine below {Celsius(turbine.maxBuildingTemperature, 0)}°C.",
                    $"{TagBuilding(go, world)} temp {Celsius(tempK, 1)}°C > max {Celsius(turbine.maxBuildingTemperature, 0)}°C");
            }
        }

        /// <summary>Reads overheat temp without calling Overheatable.OverheatTemperature (which can lazily mutate modifiers).</summary>
        private static float? ReadOverheatTempSafe(GameObject go, Overheatable overheatable)
        {
            if (go.TryGetComponent(out Klei.AI.Modifiers modifiers))
            {
                Klei.AI.AttributeInstance attr = modifiers.attributes.Get(Db.Get().BuildingAttributes.OverheatTemperature);
                if (attr != null) return attr.GetTotalValue();
            }
            return overheatable.baseOverheatTemp > 0f ? (float?)overheatable.baseOverheatTemp : null;
        }

        // ---- 7: Automation signals (back through gates with cycle protection) ----

        private static void CheckAutomation(DiagResult diag, GameObject go, WorldContainer world, DiagContext ctx)
        {
            if (!go.TryGetComponent(out LogicOperationalController loc)) return;
            if (go.TryGetComponent(out Operational op) && op.GetFlag(LogicOperationalController.LogicOperationalFlag)) return;

            diag.CoveredFlags.Add(LogicOperationalController.LogicOperationalFlag.Name);
            if (!go.TryGetComponent(out LogicPorts ports))
            {
                AddCause(diag, 70, "automation", $"logic:{IdOf(go)}",
                    $"{TagBuilding(go, world)} is held off by automation (red signal).",
                    "Check the automation wire connected to this building.",
                    $"{TagBuilding(go, world)} LogicOperational=false");
                return;
            }

            int portCell = ports.GetPortCell(LogicOperationalController.PORT_ID);
            LogicCircuitNetwork net = Game.Instance.logicCircuitManager.GetNetworkForCell(portCell);
            if (net == null)
            {
                AddCause(diag, 70, "automation", $"logic:unwired:{IdOf(go)}",
                    $"{TagBuilding(go, world)} is off because its automation input requires a signal (unwired).",
                    "Connect an automation wire sending a green signal.",
                    $"{TagBuilding(go, world)} automation input at {Coord(world, portCell)} has no network");
                return;
            }

            var chain = new List<string> { $"{TagBuilding(go, world)} disabled by red signal (0) on logic net #{net.id} at {Coord(world, portCell)}" };
            var visitedNets = new HashSet<int>();
            var visitedGates = new HashSet<int>();
            int nodesVisited = 0;
            bool truncated = false;
            string rootKey = $"logic:net:{net.id}";
            string rootSummary = null;
            string rootFix = "Send a green signal on its automation wire.";

            TraceLogicNetwork(net, world, chain, visitedNets, visitedGates, ref nodesVisited, ref truncated, 0, ref rootKey, ref rootSummary, ref rootFix);

            if (truncated)
                diag.Unknown.Add($"Automation trace capped at {DiagMaxLogicNodes} nodes / depth {DiagMaxLogicDepth}.");

            string causeText = rootSummary != null
                ? $"{TagBuilding(go, world)} is disabled by automation: {rootSummary}"
                : $"{TagBuilding(go, world)} is disabled by automation (red signal on logic net #{net.id}).";

            var cause = AddCause(diag, 70, "automation", rootKey, causeText, rootFix);
            cause.Chain.AddRange(chain);
        }

        private static void TraceLogicNetwork(
            LogicCircuitNetwork net,
            WorldContainer world,
            List<string> chain,
            HashSet<int> visitedNets,
            HashSet<int> visitedGates,
            ref int nodesVisited,
            ref bool truncated,
            int depth,
            ref string rootKey,
            ref string rootSummary,
            ref string rootFix)
        {
            if (net == null) return;
            if (!visitedNets.Add(net.id))
            {
                chain.Add($"logic loop detected at logic net #{net.id}");
                return;
            }
            if (depth >= DiagMaxLogicDepth || nodesVisited >= DiagMaxLogicNodes)
            {
                truncated = true;
                return;
            }

            List<ILogicEventSender> senders = net.Senders;
            if (senders == null || senders.Count == 0)
            {
                rootKey = $"logic:nosender:{net.id}";
                rootSummary = $"logic wire net #{net.id} has no automation sender connected (defaults to red/0).";
                rootFix = "Connect a sensor or switch, or disconnect the automation wire from the building.";
                chain.Add($"logic net #{net.id} has 0 senders (outputs 0/red)");
                return;
            }

            for (int i = 0; i < senders.Count && i < 4; i++)
            {
                if (nodesVisited >= DiagMaxLogicNodes) { truncated = true; return; }
                nodesVisited++;

                ILogicEventSender sender = senders[i];
                if (sender == null) continue;
                int cell = sender.GetLogicCell();
                if (!Grid.IsValidCell(cell) || !Grid.IsVisible(cell))
                {
                    chain.Add($"logic sender at unexplored tile (outputs {sender.GetLogicValue()})");
                    continue;
                }

                GameObject senderGo = ResolveLogicSenderObject(sender, cell);
                int val = sender.GetLogicValue();
                string bitStr = LogicCircuitNetwork.IsBitActive(0, val) ? "green/1" : "red/0";

                if (senderGo == null)
                {
                    chain.Add($"unknown logic sender at {Coord(world, cell)} outputting {bitStr}");
                    continue;
                }

                if (senderGo.TryGetComponent(out LogicGate gate))
                {
                    int gateId = IdOf(senderGo);
                    string gateDesc = $"{TagBuilding(senderGo, world)} ({gate.op}) outputs {bitStr}";
                    chain.Add(gateDesc);
                    if (!visitedGates.Add(gateId))
                    {
                        chain.Add($"logic loop detected at {TagBuilding(senderGo, world)}");
                        continue;
                    }
                    TraceLogicGateInputs(gate, world, chain, visitedNets, visitedGates, ref nodesVisited, ref truncated, depth + 1, ref rootKey, ref rootSummary, ref rootFix);
                }
                else
                {
                    string detail = DescribeLogicSensor(senderGo, world, val);
                    chain.Add(detail);
                    if (rootSummary == null)
                    {
                        rootKey = $"logic:sender:{IdOf(senderGo)}";
                        rootSummary = detail;
                        rootFix = SuggestLogicSenderFix(senderGo, world);
                    }
                }
            }
        }

        private static void TraceLogicGateInputs(
            LogicGate gate,
            WorldContainer world,
            List<string> chain,
            HashSet<int> visitedNets,
            HashSet<int> visitedGates,
            ref int nodesVisited,
            ref bool truncated,
            int depth,
            ref string rootKey,
            ref string rootSummary,
            ref string rootFix)
        {
            var inputCells = new List<(string label, int cell)>();
            if (gate.inputPortOffsets != null && gate.inputPortOffsets.Length > 0)
            {
                inputCells.Add(("in1", gate.InputCellOne));
                if ((gate.RequiresTwoInputs || gate.RequiresFourInputs) && gate.inputPortOffsets.Length > 1)
                    inputCells.Add(("in2", gate.InputCellTwo));
                if (gate.RequiresFourInputs && gate.inputPortOffsets.Length > 3)
                {
                    inputCells.Add(("in3", gate.InputCellThree));
                    inputCells.Add(("in4", gate.InputCellFour));
                }
            }
            if (gate.RequiresControlInputs && gate.controlPortOffsets != null && gate.controlPortOffsets.Length > 0)
            {
                inputCells.Add(("ctrl1", gate.ControlCellOne));
                if (gate.controlPortOffsets.Length > 1) inputCells.Add(("ctrl2", gate.ControlCellTwo));
            }

            // Order inputs so the one responsible for the gate's red/0 output is traced first:
            // AND -> trace red/0 inputs first; NOT -> trace green/1 input; others -> trace red/0 first.
            bool wantGreen = gate.op == LogicGateBase.Op.Not;
            inputCells.Sort((a, b) =>
            {
                LogicCircuitNetwork na = Game.Instance.logicCircuitManager.GetNetworkForCell(a.cell);
                LogicCircuitNetwork nb = Game.Instance.logicCircuitManager.GetNetworkForCell(b.cell);
                bool ga = na != null && LogicCircuitNetwork.IsBitActive(0, na.OutputValue);
                bool gb = nb != null && LogicCircuitNetwork.IsBitActive(0, nb.OutputValue);
                bool matchA = ga == wantGreen;
                bool matchB = gb == wantGreen;
                return matchB.CompareTo(matchA);
            });

            for (int i = 0; i < inputCells.Count; i++)
            {
                (string label, int inCell) = inputCells[i];
                LogicCircuitNetwork inNet = Game.Instance.logicCircuitManager.GetNetworkForCell(inCell);
                if (inNet == null)
                {
                    chain.Add($"  {gate.op} {label} at {Coord(world, inCell)}: unwired (0/red)");
                    continue;
                }
                string state = LogicCircuitNetwork.IsBitActive(0, inNet.OutputValue) ? "green/1" : "red/0";
                chain.Add($"  {gate.op} {label} <- logic net #{inNet.id} ({state})");
                TraceLogicNetwork(inNet, world, chain, visitedNets, visitedGates, ref nodesVisited, ref truncated, depth, ref rootKey, ref rootSummary, ref rootFix);
            }
        }

        private static GameObject ResolveLogicSenderObject(ILogicEventSender sender, int cell)
        {
            if (sender is Component cmp && cmp != null) return cmp.gameObject;
            // LogicEventSender is a plain class created by LogicPorts or LogicGate; check layers at cell.
            GameObject gateGo = Grid.Objects[cell, (int)ObjectLayer.LogicGate];
            if (gateGo != null && gateGo.TryGetComponent(out LogicGate _)) return gateGo;
            GameObject bGo = Grid.Objects[cell, (int)ObjectLayer.Building];
            if (bGo != null && bGo.TryGetComponent(out LogicPorts _)) return bGo;
            GameObject attGo = Grid.Objects[cell, (int)ObjectLayer.AttachableBuilding];
            if (attGo != null && attGo.TryGetComponent(out LogicPorts _)) return attGo;
            GameObject tileGo = Grid.Objects[cell, (int)ObjectLayer.FoundationTile];
            if (tileGo != null && tileGo.TryGetComponent(out LogicPorts _)) return tileGo;
            return bGo ?? gateGo ?? attGo ?? tileGo;
        }

        private static string DescribeLogicSensor(GameObject go, WorldContainer world, int val)
        {
            string tag = TagBuilding(go, world);
            string sig = LogicCircuitNetwork.IsBitActive(0, val) ? "green/1" : "red/0";

            if (go.TryGetComponent(out BatterySmart smartBat))
            {
                float pct = smartBat.PercentFull * 100f;
                return $"{tag} outputs {sig} (charge {Num(pct, 0)}%, standby {Num(smartBat.DeactivateValue, 0)}%, active {Num(smartBat.ActivateValue, 0)}%)";
            }
            IThresholdSwitch thresh = go.GetComponent<IThresholdSwitch>();
            if (thresh != null)
            {
                string cmp = thresh.ActivateAboveThreshold ? ">" : "<";
                string cur = Clean(thresh.Format(thresh.CurrentValue, true));
                string lim = Clean(thresh.Format(thresh.Threshold, true));
                return $"{tag} outputs {sig} (reads {cur}, green when {cmp} {lim})";
            }
            if (go.TryGetComponent(out LogicElementSensor elemSensor))
            {
                string wanted = go.TryGetComponent(out Filterable f) && f.SelectedTag.IsValid ? TagName(f.SelectedTag) : "none";
                int cell = Grid.PosToCell(go);
                string actual = Grid.IsValidCell(cell) ? Grid.Element[cell].id.ToString() : "unknown";
                return $"{tag} outputs {sig} (wants {wanted}, tile has {actual})";
            }
            if (go.TryGetComponent(out Switch sw))
                return $"{tag} is switched {(sw.IsSwitchedOn ? "on" : "off")} (outputs {sig})";

            return $"{tag} outputs {sig}";
        }

        private static string SuggestLogicSenderFix(GameObject go, WorldContainer world)
        {
            if (go.TryGetComponent(out BatterySmart _))
                return $"Normal smart-battery standby; wait for battery to drop or adjust thresholds on {TagBuilding(go, world)}.";
            if (go.GetComponent<IThresholdSwitch>() != null)
                return $"Change threshold/direction on {TagBuilding(go, world)} or wait for the sensed condition to be met.";
            if (go.TryGetComponent(out Switch sw) && !sw.IsSwitchedOn)
                return $"Flip {TagBuilding(go, world)} on.";
            return $"Check {TagBuilding(go, world)} or its automation wiring.";
        }

        // ---- 8: Power (circuit, generators, transformers, batteries, switches, broken wires, overload) ----

        private static void CheckPower(DiagResult diag, GameObject go, WorldContainer world, DiagContext ctx, int depth, HashSet<int> visitedBuildings)
        {
            if (!go.TryGetComponent(out EnergyConsumer consumer)) return;

            CircuitManager cm = Game.Instance.circuitManager;
            ushort cid = consumer.CircuitID;

            if (!consumer.IsConnected || cid == CircuitManager.INVALID_ID)
            {
                diag.CoveredFlags.Add(EnergyConsumer.PoweredFlag.Name);
                int pCell = consumer.PowerCell;
                GameObject wireGo = Grid.IsValidCell(pCell) ? Grid.Objects[pCell, (int)ObjectLayer.Wire] : null;
                if (wireGo != null && wireGo.TryGetComponent(out BuildingHP whp) && whp.IsBroken)
                {
                    AddCause(diag, 80, "power", $"wire_broken:{IdOf(wireGo)}",
                        $"No power: wire {TagBuilding(wireGo, world)} at power port is broken.",
                        $"Repair {TagBuilding(wireGo, world)}.",
                        $"{TagBuilding(go, world)} power port at {Coord(world, pCell)} has broken {TagBuilding(wireGo, world)}");
                    return;
                }
                GameObject swGo = Grid.IsValidCell(pCell) ? Grid.Objects[pCell, (int)ObjectLayer.Building] : null;
                if (swGo != null && swGo.TryGetComponent(out CircuitSwitch csw) && !csw.IsSwitchedOn)
                {
                    AddCause(diag, 80, "power", $"power:switch:{IdOf(swGo)}",
                        $"No power: {TagBuilding(swGo, world)} at power port is switched off.",
                        $"Turn on {TagBuilding(swGo, world)}.",
                        $"{TagBuilding(go, world)} power port at {Coord(world, pCell)} has {TagBuilding(swGo, world)} switched off");
                    return;
                }
                AddCause(diag, 80, "power", $"no_wire:{IdOf(go)}",
                    $"No power: no wire connected to {TagBuilding(go, world)} at {Coord(world, pCell)}.",
                    $"Connect a wire from a powered circuit to {Coord(world, pCell)}.",
                    $"{TagBuilding(go, world)} power input at {Coord(world, pCell)} has no wire");
                return;
            }

            // Check overload even if currently powered (since overload breaks wires).
            float usedW = cm.GetWattsUsedByCircuit(cid);
            float maxSafeW = cm.GetMaxSafeWattageForCircuit(cid);
            if (maxSafeW > 0f && !float.IsInfinity(maxSafeW) && usedW > maxSafeW + TUNING.POWER.FLOAT_FUDGE_FACTOR)
            {
                AddCause(diag, consumer.IsPowered ? 135 : 82, "power", $"overload:circuit:{cid}",
                    $"Circuit #{cid} is overloaded ({Num(usedW, 0)} W used > {Num(maxSafeW, 0)} W wire limit).",
                    $"Split load off circuit #{cid} with a transformer or upgrade its wires.",
                    $"{TagBuilding(go, world)} on circuit #{cid} ({Num(usedW, 0)}/{Num(maxSafeW, 0)} W)");
            }

            if (consumer.IsPowered) return;
            diag.CoveredFlags.Add(EnergyConsumer.PoweredFlag.Name);

            ctx.EnsureCircuitsIndexed();
            if (depth == 0 && ctx.CircuitCache.TryGetValue(cid, out DiagCause cached))
            {
                var copy = new DiagCause
                {
                    Rank = 80,
                    Kind = "power",
                    Key = cached.Key,
                    Cause = cached.Cause,
                    Fix = cached.Fix,
                };
                copy.Chain.Add($"{TagBuilding(go, world)} unpowered on circuit #{cid} (needs {Num(consumer.WattsNeededWhenActive, 0)} W)");
                copy.Chain.AddRange(cached.Chain);
                diag.Causes.Add(copy);
                if (ctx.CircuitCacheUnknown.Contains(cid))
                    diag.Unknown.Add($"Circuit #{cid} wire scan capped at {DiagMaxWireScan} wires.");
                return;
            }

            var visitedCircuits = new HashSet<ushort>();
            var powerChain = new List<string>();
            bool scanCapped = false;
            DiagCause root = DiagnoseCircuit(cid, world, ctx, powerChain, visitedCircuits, visitedBuildings, depth, ref scanCapped);

            if (scanCapped)
            {
                diag.Unknown.Add($"Circuit #{cid} wire scan capped at {DiagMaxWireScan} wires.");
                ctx.CircuitCacheUnknown.Add(cid);
            }

            if (depth == 0)
                ctx.CircuitCache[cid] = root;

            var entry = new DiagCause
            {
                Rank = 80,
                Kind = "power",
                Key = root.Key,
                Cause = root.Cause,
                Fix = root.Fix,
            };
            entry.Chain.Add($"{TagBuilding(go, world)} unpowered on circuit #{cid} (needs {Num(consumer.WattsNeededWhenActive, 0)} W)");
            entry.Chain.AddRange(root.Chain);
            diag.Causes.Add(entry);
        }

        private static DiagCause DiagnoseCircuit(
            ushort cid,
            WorldContainer world,
            DiagContext ctx,
            List<string> chain,
            HashSet<ushort> visitedCircuits,
            HashSet<int> visitedBuildings,
            int depth,
            ref bool scanCapped)
        {
            if (!visitedCircuits.Add(cid))
            {
                return new DiagCause
                {
                    Kind = "power",
                    Key = $"power:loop:{cid}",
                    Cause = $"Power transformer loop detected on circuit #{cid}.",
                    Fix = $"Break the circular transformer loop on circuit #{cid}.",
                };
            }

            CircuitManager cm = Game.Instance.circuitManager;
            float genW = cm.GetWattsGeneratedByCircuit(cid);
            float potW = cm.GetPotentialWattsGeneratedByCircuit(cid);
            float needW = cm.GetWattsNeededWhenActive(cid);

            float batAvailKJ = 0f, batCapKJ = 0f;
            int batCount = 0;
            if (ctx.StorageBatteriesByCircuit.TryGetValue(cid, out var bats))
            {
                batCount = bats.Count;
                for (int i = 0; i < bats.Count; i++)
                {
                    batAvailKJ += bats[i].JoulesAvailable / 1000f;
                    batCapKJ += bats[i].Capacity / 1000f;
                }
            }

            ctx.GensByCircuit.TryGetValue(cid, out var gens);
            ctx.TransformersByCircuit.TryGetValue(cid, out var transformers);
            int genCount = gens != null ? gens.Count : 0;
            int tfCount = transformers != null ? transformers.Count : 0;

            string batNote = batCount > 0 ? $", batteries {Num(batAvailKJ, 1)}/{Num(batCapKJ, 0)} kJ" : "";
            chain.Add($"circuit #{cid}: gen {Num(genW, 0)}/{Num(potW, 0)} W, demand {Num(needW, 0)} W{batNote}");

            // Check for open CircuitSwitch or broken Wire bordering this circuit.
            (GameObject openSwitch, GameObject brokenWire) = FindCircuitBreak(cid, ref scanCapped);

            // Case A: No generators and no transformers on this circuit.
            if (genCount == 0 && tfCount == 0)
            {
                if (openSwitch != null && Grid.IsVisible(Grid.PosToCell(openSwitch)))
                {
                    var c = new DiagCause
                    {
                        Kind = "power",
                        Key = $"power:switch:{IdOf(openSwitch)}",
                        Cause = $"Circuit #{cid} has no power because {TagBuilding(openSwitch, world)} is switched off.",
                        Fix = $"Turn on {TagBuilding(openSwitch, world)}.",
                    };
                    c.Chain.AddRange(chain);
                    c.Chain.Add($"{TagBuilding(openSwitch, world)} is off, isolating circuit #{cid}");
                    return c;
                }
                if (brokenWire != null && Grid.IsVisible(Grid.PosToCell(brokenWire)))
                {
                    var c = new DiagCause
                    {
                        Kind = "power",
                        Key = $"power:wire:{IdOf(brokenWire)}",
                        Cause = $"Circuit #{cid} is isolated by broken wire {TagBuilding(brokenWire, world)}.",
                        Fix = $"Repair {TagBuilding(brokenWire, world)} (and check for circuit overload).",
                    };
                    c.Chain.AddRange(chain);
                    c.Chain.Add($"{TagBuilding(brokenWire, world)} is broken next to circuit #{cid}");
                    return c;
                }
                var noGen = new DiagCause
                {
                    Kind = "power",
                    Key = $"power:nogen:{cid}",
                    Cause = $"Circuit #{cid} has no generator or transformer connected{(batCount > 0 && batAvailKJ <= 0.01f ? " (batteries empty)" : "")}.",
                    Fix = $"Connect circuit #{cid} to a generator or transformer.",
                };
                noGen.Chain.AddRange(chain);
                return noGen;
            }

            // Case B: Inspect idle/non-producing generators on this circuit first.
            if (gens != null && gens.Count > 0 && depth < DiagMaxDepth)
            {
                for (int i = 0; i < Math.Min(gens.Count, 4); i++)
                {
                    Generator g = gens[i];
                    if (g == null || g.IsProducingPower()) continue;
                    GameObject gGo = g.gameObject;
                    WorldContainer gWorld = gGo.GetMyWorld() ?? world;
                    if (!Grid.IsVisible(Grid.PosToCell(gGo))) continue;

                    DiagResult gDiag = DiagnoseBuilding(gGo, gWorld, ctx, depth + 1, new HashSet<int>(visitedBuildings));
                    if (gDiag.Causes.Count > 0)
                    {
                        DiagCause first = gDiag.Causes[0];
                        var c = new DiagCause
                        {
                            Kind = "power",
                            Key = first.Key,
                            Cause = $"Circuit #{cid} unpowered: {first.Cause}",
                            Fix = first.Fix,
                        };
                        c.Chain.AddRange(chain);
                        c.Chain.AddRange(first.Chain);
                        return c;
                    }
                }
            }

            // Case C: Fed by PowerTransformer(s) -> trace transformer and its input circuit!
            if (tfCount > 0 && depth < DiagMaxDepth)
            {
                for (int i = 0; i < Math.Min(tfCount, 3); i++)
                {
                    PowerTransformer tf = transformers[i];
                    GameObject tfGo = tf.gameObject;
                    WorldContainer tfWorld = tfGo.GetMyWorld() ?? world;
                    if (!Grid.IsVisible(Grid.PosToCell(tfGo))) continue;

                    // First check if the transformer itself is disabled / broken / automation-off.
                    if (tfGo.TryGetComponent(out Operational tfOp) && !tfOp.IsOperational)
                    {
                        DiagResult tfDiag = DiagnoseBuilding(tfGo, tfWorld, ctx, depth + 1, new HashSet<int>(visitedBuildings));
                        if (tfDiag.Causes.Count > 0)
                        {
                            DiagCause first = tfDiag.Causes[0];
                            var c = new DiagCause
                            {
                                Kind = "power",
                                Key = first.Key,
                                Cause = $"Circuit #{cid} unpowered: transformer {TagBuilding(tfGo, tfWorld)} is off — {first.Cause}",
                                Fix = first.Fix,
                            };
                            c.Chain.AddRange(chain);
                            c.Chain.AddRange(first.Chain);
                            return c;
                        }
                    }

                    // Otherwise trace its input battery's circuit!
                    if (tfGo.TryGetComponent(out Battery tfInBat))
                    {
                        ushort inCid = tfInBat.CircuitID;
                        if (inCid == CircuitManager.INVALID_ID)
                        {
                            var c = new DiagCause
                            {
                                Kind = "power",
                                Key = $"power:tf_in_unwired:{IdOf(tfGo)}",
                                Cause = $"Circuit #{cid} unpowered: transformer {TagBuilding(tfGo, tfWorld)} has no input wire connected.",
                                Fix = $"Connect a powered wire to the input of {TagBuilding(tfGo, tfWorld)}.",
                            };
                            c.Chain.AddRange(chain);
                            c.Chain.Add($"{TagBuilding(tfGo, tfWorld)} input has no wire");
                            return c;
                        }
                        if (tfInBat.JoulesAvailable <= 1f)
                        {
                            var subChain = new List<string>(chain) { $"fed by {TagBuilding(tfGo, tfWorld)} (input empty) <- circuit #{inCid}" };
                            return DiagnoseCircuit(inCid, tfWorld, ctx, subChain, visitedCircuits, visitedBuildings, depth + 1, ref scanCapped);
                        }
                    }
                }
            }

            // Case D: Generators/transformers are running (or unknown), but demand exceeds supply and batteries are empty.
            string whyExhausted = genW < needW
                ? $"Circuit #{cid} demand ({Num(needW, 0)} W) exceeds generation ({Num(genW, 0)} W){(batCount > 0 ? $" and batteries are at {Num(batAvailKJ, 1)} kJ" : "")}."
                : $"Circuit #{cid} has insufficient power ({Num(genW, 0)} W gen, {Num(needW, 0)} W needed{batNote}).";
            var fallback = new DiagCause
            {
                Kind = "power",
                Key = $"power:shortage:{cid}",
                Cause = whyExhausted,
                Fix = $"Add generation or reduce load on circuit #{cid}.",
            };
            fallback.Chain.AddRange(chain);
            return fallback;
        }

        private static (GameObject openSwitch, GameObject brokenWire) FindCircuitBreak(ushort cid, ref bool scanCapped)
        {
            UtilityNetwork net = Game.Instance.electricalConduitSystem.GetNetworkByID(cid);
            if (!(net is ElectricalUtilityNetwork elecNet) || elecNet.allWires == null) return (null, null);

            GameObject openSwitch = null;
            GameObject brokenWire = null;
            int count = elecNet.allWires.Count;
            int limit = Math.Min(count, DiagMaxWireScan);
            if (count > DiagMaxWireScan) scanCapped = true;

            for (int i = 0; i < limit; i++)
            {
                Wire w = elecNet.allWires[i];
                if (w == null) continue;
                int cell = Grid.PosToCell(w);
                if (!Grid.IsValidCell(cell)) continue;

                // Check wire cell and 4 orthogonal neighbors for a switched-off CircuitSwitch or broken Wire.
                if (CheckCellForPowerBreak(cell, ref openSwitch, ref brokenWire)) return (openSwitch, brokenWire);
                if (CheckCellForPowerBreak(Grid.CellLeft(cell), ref openSwitch, ref brokenWire)) return (openSwitch, brokenWire);
                if (CheckCellForPowerBreak(Grid.CellRight(cell), ref openSwitch, ref brokenWire)) return (openSwitch, brokenWire);
                if (CheckCellForPowerBreak(Grid.CellAbove(cell), ref openSwitch, ref brokenWire)) return (openSwitch, brokenWire);
                if (CheckCellForPowerBreak(Grid.CellBelow(cell), ref openSwitch, ref brokenWire)) return (openSwitch, brokenWire);
            }
            return (openSwitch, brokenWire);
        }

        private static bool CheckCellForPowerBreak(int cell, ref GameObject openSwitch, ref GameObject brokenWire)
        {
            if (!Grid.IsValidCell(cell)) return false;
            if (openSwitch == null)
            {
                GameObject bGo = Grid.Objects[cell, (int)ObjectLayer.Building];
                if (bGo != null && bGo.TryGetComponent(out CircuitSwitch sw) && !sw.IsSwitchedOn)
                    openSwitch = bGo;
            }
            if (brokenWire == null)
            {
                GameObject wGo = Grid.Objects[cell, (int)ObjectLayer.Wire];
                if (wGo != null && wGo.TryGetComponent(out BuildingHP hp) && hp.IsBroken)
                    brokenWire = wGo;
            }
            return openSwitch != null && brokenWire != null;
        }

        // ---- 9: Pipes, Rails, and Ambient Element Consumers ----

        private static void CheckConduits(DiagResult diag, GameObject go, WorldContainer world, DiagContext ctx, int depth, HashSet<int> visitedBuildings)
        {
            // Liquid / Gas inputs
            ConduitConsumer[] consumers = go.GetComponents<ConduitConsumer>();
            for (int i = 0; i < consumers.Length; i++)
                CheckConduitConsumer(diag, go, consumers[i], world, ctx, depth, visitedBuildings);

            // Liquid / Gas outputs
            ConduitDispenser[] dispensers = go.GetComponents<ConduitDispenser>();
            for (int i = 0; i < dispensers.Length; i++)
                CheckConduitDispenser(diag, go, dispensers[i], world, ctx, depth, visitedBuildings);

            // Solid rail inputs
            SolidConduitConsumer[] solidConsumers = go.GetComponents<SolidConduitConsumer>();
            for (int i = 0; i < solidConsumers.Length; i++)
                CheckSolidConsumer(diag, go, solidConsumers[i], world, ctx, depth, visitedBuildings);

            // Solid rail outputs
            SolidConduitDispenser[] solidDispensers = go.GetComponents<SolidConduitDispenser>();
            for (int i = 0; i < solidDispensers.Length; i++)
                CheckSolidDispenser(diag, go, solidDispensers[i], world, ctx, depth, visitedBuildings);

            // Ambient atmosphere/liquid intake (e.g. Pumps, Deodorizers, Carbon Skimmers)
            if (go.TryGetComponent(out ElementConsumer elemCons) && elemCons.isRequired && !elemCons.IsElementAvailable)
            {
                string wanted = elemCons.elementToConsume == SimHashes.Vacuum ? "gas/liquid" : elemCons.elementToConsume.ToString();
                int cell = Grid.PosToCell(go);
                string present = Grid.IsValidCell(cell) ? $"{Grid.Element[cell].id} ({Num(Grid.Mass[cell], 2)} kg)" : "none";
                AddCause(diag, 95, "environment", $"ambient:{IdOf(go)}:{wanted}",
                    $"{TagBuilding(go, world)} has no {wanted} available at its intake (tile has {present}).",
                    $"Ensure {wanted} reaches {TagBuilding(go, world)}.",
                    $"{TagBuilding(go, world)} needs {wanted}, found {present}");
            }
        }

        private static void CheckConduitConsumer(DiagResult diag, GameObject go, ConduitConsumer cons, WorldContainer world, DiagContext ctx, int depth, HashSet<int> visitedBuildings)
        {
            if (cons == null || !cons.isOn) return;
            int cell = ConsumerUtilityCell(cons);
            if (!Grid.IsValidCell(cell)) return;
            string kindLabel = cons.conduitType == ConduitType.Gas ? "gas" : "liquid";
            int pipeLayer = cons.conduitType == ConduitType.Gas ? (int)ObjectLayer.GasConduit : (int)ObjectLayer.LiquidConduit;

            if (!cons.IsConnected)
            {
                AddCause(diag, 90, "pipe_in", $"pipe_in_unwired:{IdOf(go)}:{kindLabel}",
                    $"No {kindLabel} pipe connected to {TagBuilding(go, world)} input at {Coord(world, cell)}.",
                    $"Connect a {kindLabel} pipe to {Coord(world, cell)}.",
                    $"{TagBuilding(go, world)} {kindLabel} input at {Coord(world, cell)} has no pipe");
                return;
            }

            GameObject pipeGo = Grid.Objects[cell, pipeLayer];
            if (pipeGo != null && pipeGo.TryGetComponent(out BuildingHP php) && php.IsBroken)
            {
                AddCause(diag, 90, "pipe_in", $"pipe_broken:{IdOf(pipeGo)}",
                    $"Input {kindLabel} pipe {TagBuilding(pipeGo, world)} at {Coord(world, cell)} is broken.",
                    $"Repair {TagBuilding(pipeGo, world)}.",
                    $"{TagBuilding(go, world)} input pipe {TagBuilding(pipeGo, world)} is broken");
                return;
            }

            ConduitFlow flow = cons.conduitType == ConduitType.Gas ? Game.Instance.gasConduitFlow : Game.Instance.liquidConduitFlow;
            ConduitFlow.ConduitContents contents = flow.GetContents(cell);

            // Wrong element check
            if (contents.mass > 0f && cons.capacityTag != GameTags.Any)
            {
                Element el = ElementLoader.FindElementByHash(contents.element);
                if (el != null && !el.HasTag(cons.capacityTag))
                {
                    AddCause(diag, 90, "pipe_in", $"pipe_wrong:{IdOf(go)}:{contents.element}",
                        $"Wrong {kindLabel} in input pipe for {TagBuilding(go, world)}: has {contents.element}, needs {TagName(cons.capacityTag)}.",
                        $"Filter or flush {contents.element} out of the input pipe and supply {TagName(cons.capacityTag)}.",
                        $"{TagBuilding(go, world)} input at {Coord(world, cell)} has {contents.element} ({Num(contents.mass, 2)} kg), expects {TagName(cons.capacityTag)}");
                    return;
                }
            }

            // Empty pipe check
            if (contents.mass <= 0f && (!cons.IsSatisfied || cons.IsEmpty))
            {
                IUtilityNetworkMgr mgr = Conduit.GetNetworkManager(cons.conduitType);
                FlowUtilityNetwork net = mgr.GetNetworkForCell(cell) as FlowUtilityNetwork;
                var chain = new List<string> { $"{TagBuilding(go, world)} {kindLabel} input at {Coord(world, cell)} is empty" };
                var visitedNets = new HashSet<int>();
                string key = $"pipe_in_empty:{kindLabel}:{(net != null ? net.id : cell)}";
                string cause = $"Input {kindLabel} pipe to {TagBuilding(go, world)} is empty.";
                string fix = $"Supply {kindLabel} to this pipe network.";
                TraceFlowSources(net, cons.conduitType, world, ctx, chain, visitedNets, visitedBuildings, depth, ref key, ref cause, ref fix);
                var entry = AddCause(diag, 90, "pipe_in", key, cause, fix);
                entry.Chain.AddRange(chain);
            }
        }

        private static void CheckConduitDispenser(DiagResult diag, GameObject go, ConduitDispenser disp, WorldContainer world, DiagContext ctx, int depth, HashSet<int> visitedBuildings)
        {
            if (disp == null || !disp.isOn) return;
            int cell = DispenserUtilityCell(disp);
            if (!Grid.IsValidCell(cell)) return;
            string kindLabel = disp.conduitType == ConduitType.Gas ? "gas" : "liquid";

            if (!disp.IsConnected)
            {
                diag.CoveredFlags.Add("output_conduit");
                AddCause(diag, 100, "pipe_out", $"pipe_out_unwired:{IdOf(go)}:{kindLabel}",
                    $"No {kindLabel} pipe connected to {TagBuilding(go, world)} output at {Coord(world, cell)}.",
                    $"Connect a {kindLabel} pipe to {Coord(world, cell)}.",
                    $"{TagBuilding(go, world)} {kindLabel} output at {Coord(world, cell)} has no pipe");
                return;
            }

            if (!disp.blocked) return;

            IUtilityNetworkMgr mgr = Conduit.GetNetworkManager(disp.conduitType);
            FlowUtilityNetwork net = mgr.GetNetworkForCell(cell) as FlowUtilityNetwork;
            var chain = new List<string> { $"{TagBuilding(go, world)} {kindLabel} output at {Coord(world, cell)} is blocked/full" };
            var visitedNets = new HashSet<int>();
            string key = $"pipe_out_blocked:{kindLabel}:{(net != null ? net.id : cell)}";
            string cause = $"Output {kindLabel} pipe from {TagBuilding(go, world)} is blocked.";
            string fix = $"Clear the blockage or add consumption/venting on the output {kindLabel} pipe.";
            TraceFlowSinks(net, disp.conduitType, world, ctx, chain, visitedNets, visitedBuildings, depth, ref key, ref cause, ref fix);
            var entry = AddCause(diag, 100, "pipe_out", key, cause, fix);
            entry.Chain.AddRange(chain);
        }

        private static void CheckSolidConsumer(DiagResult diag, GameObject go, SolidConduitConsumer cons, WorldContainer world, DiagContext ctx, int depth, HashSet<int> visitedBuildings)
        {
            if (cons == null) return;
            int cell = SolidConsumerUtilityCell(cons);
            if (!Grid.IsValidCell(cell)) return;

            if (!cons.IsConnected)
            {
                AddCause(diag, 90, "rail_in", $"rail_in_unwired:{IdOf(go)}",
                    $"No conveyor rail connected to {TagBuilding(go, world)} input at {Coord(world, cell)}.",
                    $"Connect a conveyor rail to {Coord(world, cell)}.",
                    $"{TagBuilding(go, world)} rail input at {Coord(world, cell)} has no rail");
                return;
            }

            SolidConduitFlow flow = Game.Instance.solidConduitFlow;
            SolidConduitFlow.ConduitContents contents = flow.GetContents(cell);
            if (!contents.pickupableHandle.IsValid() && !cons.IsConsuming && cons.storage != null && cons.storage.MassStored() <= 0f)
            {
                FlowUtilityNetwork net = Game.Instance.solidConduitSystem.GetNetworkForCell(cell) as FlowUtilityNetwork;
                var chain = new List<string> { $"{TagBuilding(go, world)} conveyor rail input at {Coord(world, cell)} is empty" };
                var visitedNets = new HashSet<int>();
                string key = $"rail_in_empty:{(net != null ? net.id : cell)}";
                string cause = $"Input conveyor rail to {TagBuilding(go, world)} is empty.";
                string fix = "Feed items into a Conveyor Loader on this rail network.";
                TraceFlowSources(net, ConduitType.Solid, world, ctx, chain, visitedNets, visitedBuildings, depth, ref key, ref cause, ref fix);
                var entry = AddCause(diag, 90, "rail_in", key, cause, fix);
                entry.Chain.AddRange(chain);
            }
        }

        private static void CheckSolidDispenser(DiagResult diag, GameObject go, SolidConduitDispenser disp, WorldContainer world, DiagContext ctx, int depth, HashSet<int> visitedBuildings)
        {
            if (disp == null) return;
            int cell = SolidDispenserUtilityCell(disp);
            if (!Grid.IsValidCell(cell)) return;

            if (!disp.IsConnected)
            {
                diag.CoveredFlags.Add("output_conduit");
                AddCause(diag, 100, "rail_out", $"rail_out_unwired:{IdOf(go)}",
                    $"No conveyor rail connected to {TagBuilding(go, world)} output at {Coord(world, cell)}.",
                    $"Connect a conveyor rail to {Coord(world, cell)}.",
                    $"{TagBuilding(go, world)} rail output at {Coord(world, cell)} has no rail");
                return;
            }

            SolidConduitFlow flow = Game.Instance.solidConduitFlow;
            if (disp.storage != null && disp.storage.items.Count > 0 && flow.HasConduit(cell) && !flow.IsConduitEmpty(cell))
            {
                FlowUtilityNetwork net = Game.Instance.solidConduitSystem.GetNetworkForCell(cell) as FlowUtilityNetwork;
                var chain = new List<string> { $"{TagBuilding(go, world)} conveyor rail output at {Coord(world, cell)} is backed up" };
                var visitedNets = new HashSet<int>();
                string key = $"rail_out_blocked:{(net != null ? net.id : cell)}";
                string cause = $"Output conveyor rail from {TagBuilding(go, world)} is full/backed up.";
                string fix = "Clear the Conveyor Chute/Receptacle at the other end of the rail.";
                TraceFlowSinks(net, ConduitType.Solid, world, ctx, chain, visitedNets, visitedBuildings, depth, ref key, ref cause, ref fix);
                var entry = AddCause(diag, 100, "rail_out", key, cause, fix);
                entry.Chain.AddRange(chain);
            }
        }

        private static void TraceFlowSources(
            FlowUtilityNetwork net,
            ConduitType type,
            WorldContainer world,
            DiagContext ctx,
            List<string> chain,
            HashSet<int> visitedNets,
            HashSet<int> visitedBuildings,
            int depth,
            ref string key,
            ref string cause,
            ref string fix)
        {
            if (net == null || !visitedNets.Add(net.id))
            {
                if (net != null) chain.Add($"pipe/rail loop detected on network #{net.id}");
                return;
            }
            if (depth >= DiagMaxDepth) return;

            if (net.sources == null || net.sources.Count == 0)
            {
                key = $"conduit_nosrc:{type}:{net.id}";
                cause = $"Input {type.ToString().ToLowerInvariant()} network #{net.id} has no source connected.";
                fix = $"Connect a pump, loader, or output port to {type.ToString().ToLowerInvariant()} network #{net.id}.";
                chain.Add($"{type} network #{net.id} has 0 sources");
                return;
            }

            IUtilityNetworkMgr mgr = Conduit.GetNetworkManager(type);
            int checkedSrc = 0;
            for (int i = 0; i < net.sources.Count && checkedSrc < DiagMaxSourcesPerNet; i++)
            {
                GameObject srcGo = net.sources[i]?.GameObject;
                if (srcGo == null) continue;
                int srcCell = Grid.PosToCell(srcGo);
                if (!Grid.IsVisible(srcCell)) { chain.Add($"source in unexplored area"); continue; }
                checkedSrc++;

                if (srcGo.TryGetComponent(out ConduitBridge bridge))
                {
                    int inCell = BridgeInputCell(bridge);
                    chain.Add($"via {TagBuilding(srcGo, world)}");
                    FlowUtilityNetwork upNet = mgr.GetNetworkForCell(inCell) as FlowUtilityNetwork;
                    TraceFlowSources(upNet, type, world, ctx, chain, visitedNets, visitedBuildings, depth + 1, ref key, ref cause, ref fix);
                    return;
                }
                if (srcGo.TryGetComponent(out SolidConduitBridge sBridge))
                {
                    int inCell = SolidBridgeInputCell(sBridge);
                    chain.Add($"via {TagBuilding(srcGo, world)}");
                    FlowUtilityNetwork upNet = mgr.GetNetworkForCell(inCell) as FlowUtilityNetwork;
                    TraceFlowSources(upNet, type, world, ctx, chain, visitedNets, visitedBuildings, depth + 1, ref key, ref cause, ref fix);
                    return;
                }
                if (srcGo.TryGetComponent(out ValveBase valve))
                {
                    if (valve.CurrentFlow <= 0f)
                    {
                        key = $"valve_closed:{IdOf(srcGo)}";
                        cause = $"Input {type.ToString().ToLowerInvariant()} is blocked by closed valve {TagBuilding(srcGo, world)}.";
                        fix = $"Open {TagBuilding(srcGo, world)} (check its flow setting or automation signal).";
                        chain.Add($"{TagBuilding(srcGo, world)} has flow=0");
                        if (srcGo.TryGetComponent(out Operational vOp) && !vOp.IsOperational)
                        {
                            DiagResult vDiag = DiagnoseBuilding(srcGo, srcGo.GetMyWorld() ?? world, ctx, depth + 1, new HashSet<int>(visitedBuildings));
                            if (vDiag.Causes.Count > 0)
                            {
                                key = vDiag.Causes[0].Key;
                                cause = $"Input blocked at {TagBuilding(srcGo, world)}: {vDiag.Causes[0].Cause}";
                                fix = vDiag.Causes[0].Fix;
                                chain.AddRange(vDiag.Causes[0].Chain);
                            }
                        }
                        return;
                    }
                    int inCell = ValveInputCell(valve);
                    chain.Add($"via {TagBuilding(srcGo, world)}");
                    FlowUtilityNetwork upNet = mgr.GetNetworkForCell(inCell) as FlowUtilityNetwork;
                    TraceFlowSources(upNet, type, world, ctx, chain, visitedNets, visitedBuildings, depth + 1, ref key, ref cause, ref fix);
                    return;
                }

                // Diagnose the source building itself!
                DiagResult srcDiag = DiagnoseBuilding(srcGo, srcGo.GetMyWorld() ?? world, ctx, depth + 1, new HashSet<int>(visitedBuildings));
                if (srcDiag.Causes.Count > 0)
                {
                    DiagCause first = srcDiag.Causes[0];
                    key = first.Key;
                    cause = $"Input empty because source {TagBuilding(srcGo, world)} is not running: {first.Cause}";
                    fix = first.Fix;
                    chain.Add($"fed by {TagBuilding(srcGo, world)}");
                    chain.AddRange(first.Chain);
                    return;
                }
                chain.Add($"source {TagBuilding(srcGo, world)} appears operational");
            }
        }

        private static void TraceFlowSinks(
            FlowUtilityNetwork net,
            ConduitType type,
            WorldContainer world,
            DiagContext ctx,
            List<string> chain,
            HashSet<int> visitedNets,
            HashSet<int> visitedBuildings,
            int depth,
            ref string key,
            ref string cause,
            ref string fix)
        {
            if (net == null || !visitedNets.Add(net.id))
            {
                if (net != null) chain.Add($"pipe/rail loop detected on network #{net.id}");
                return;
            }
            if (depth >= DiagMaxDepth) return;

            if (net.sinks == null || net.sinks.Count == 0)
            {
                key = $"conduit_nosink:{type}:{net.id}";
                cause = $"Output {type.ToString().ToLowerInvariant()} network #{net.id} has no sink (vent, consumer, or chute) connected.";
                fix = $"Connect a vent, consumer, or chute to {type.ToString().ToLowerInvariant()} network #{net.id}.";
                chain.Add($"{type} network #{net.id} has 0 sinks");
                return;
            }

            IUtilityNetworkMgr mgr = Conduit.GetNetworkManager(type);
            int checkedSink = 0;
            for (int i = 0; i < net.sinks.Count && checkedSink < DiagMaxSourcesPerNet; i++)
            {
                GameObject sinkGo = net.sinks[i]?.GameObject;
                if (sinkGo == null) continue;
                int sinkCell = Grid.PosToCell(sinkGo);
                if (!Grid.IsVisible(sinkCell)) { chain.Add("sink in unexplored area"); continue; }
                checkedSink++;

                if (sinkGo.TryGetComponent(out ConduitBridge bridge))
                {
                    int outCell = BridgeOutputCell(bridge);
                    chain.Add($"via {TagBuilding(sinkGo, world)}");
                    FlowUtilityNetwork downNet = mgr.GetNetworkForCell(outCell) as FlowUtilityNetwork;
                    TraceFlowSinks(downNet, type, world, ctx, chain, visitedNets, visitedBuildings, depth + 1, ref key, ref cause, ref fix);
                    return;
                }
                if (sinkGo.TryGetComponent(out SolidConduitBridge sBridge))
                {
                    int outCell = SolidBridgeOutputCell(sBridge);
                    chain.Add($"via {TagBuilding(sinkGo, world)}");
                    FlowUtilityNetwork downNet = mgr.GetNetworkForCell(outCell) as FlowUtilityNetwork;
                    TraceFlowSinks(downNet, type, world, ctx, chain, visitedNets, visitedBuildings, depth + 1, ref key, ref cause, ref fix);
                    return;
                }
                if (sinkGo.TryGetComponent(out ValveBase valve))
                {
                    if (valve.CurrentFlow <= 0f)
                    {
                        key = $"valve_closed:{IdOf(sinkGo)}";
                        cause = $"Output blocked by closed valve {TagBuilding(sinkGo, world)}.";
                        fix = $"Open {TagBuilding(sinkGo, world)}.";
                        chain.Add($"{TagBuilding(sinkGo, world)} closed (flow=0)");
                        return;
                    }
                    int outCell = ValveOutputCell(valve);
                    chain.Add($"via {TagBuilding(sinkGo, world)}");
                    FlowUtilityNetwork downNet = mgr.GetNetworkForCell(outCell) as FlowUtilityNetwork;
                    TraceFlowSinks(downNet, type, world, ctx, chain, visitedNets, visitedBuildings, depth + 1, ref key, ref cause, ref fix);
                    return;
                }
                if (sinkGo.TryGetComponent(out Vent vent))
                {
                    Vent.State state = vent.GetEndPointState();
                    if (state == Vent.State.OverPressure)
                    {
                        key = $"vent_overpressure:{IdOf(sinkGo)}";
                        cause = $"Output blocked: {TagBuilding(sinkGo, world)} is overpressurized (limit {Num(vent.overpressureMass, 1)} kg, tile has {Num(Grid.Mass[sinkCell], 2)} kg).";
                        fix = $"Lower pressure around {TagBuilding(sinkGo, world)} or use a High Pressure Vent.";
                        chain.Add($"{TagBuilding(sinkGo, world)} overpressurized ({Num(Grid.Mass[sinkCell], 2)}/{Num(vent.overpressureMass, 1)} kg)");
                        return;
                    }
                    if (state == Vent.State.Blocked)
                    {
                        key = $"vent_blocked:{IdOf(sinkGo)}";
                        cause = $"Output blocked: {TagBuilding(sinkGo, world)} is entombed/blocked by a solid tile.";
                        fix = $"Dig out the tile at {TagBuilding(sinkGo, world)}.";
                        chain.Add($"{TagBuilding(sinkGo, world)} blocked by solid tile");
                        return;
                    }
                }

                // Consumer sink: check if full or non-operational
                if (sinkGo.TryGetComponent(out Storage sinkStorage) && sinkStorage.RemainingCapacity() <= 0.01f)
                {
                    key = $"sink_full:{IdOf(sinkGo)}";
                    cause = $"Output blocked: downstream {TagBuilding(sinkGo, world)} is full ({Num(sinkStorage.MassStored(), 0)}/{Num(sinkStorage.capacityKg, 0)} kg).";
                    fix = $"Consume, empty, or add storage downstream of {TagBuilding(sinkGo, world)}.";
                    chain.Add($"downstream {TagBuilding(sinkGo, world)} storage full");
                    return;
                }
                if (sinkGo.TryGetComponent(out Operational sinkOp) && !sinkOp.IsOperational)
                {
                    DiagResult sinkDiag = DiagnoseBuilding(sinkGo, sinkGo.GetMyWorld() ?? world, ctx, depth + 1, new HashSet<int>(visitedBuildings));
                    if (sinkDiag.Causes.Count > 0)
                    {
                        DiagCause first = sinkDiag.Causes[0];
                        key = first.Key;
                        cause = $"Output blocked because downstream {TagBuilding(sinkGo, world)} is off: {first.Cause}";
                        fix = first.Fix;
                        chain.Add($"downstream {TagBuilding(sinkGo, world)} not running");
                        chain.AddRange(first.Chain);
                        return;
                    }
                }
                chain.Add($"sink {TagBuilding(sinkGo, world)}");
            }
        }

        // ---- 10: Room requirement ----

        private static void CheckRoom(DiagResult diag, GameObject go, WorldContainer world)
        {
            if (!go.TryGetComponent(out RoomTracker tracker)) return;
            if (tracker.requirement == RoomTracker.Requirement.TrackingOnly) return;
            if (tracker.IsInCorrectRoom()) return;

            bool required = tracker.requirement == RoomTracker.Requirement.Required || tracker.requirement == RoomTracker.Requirement.CustomRequired;
            RoomType wanted = Db.Get().RoomTypes.TryGet(tracker.requiredRoomType);
            string wantedName = wanted != null ? Clean(wanted.Name) : tracker.requiredRoomType;

            CavityInfo cavity = Game.Instance.roomProber.GetCavityForCell(Grid.PosToCell(go));
            string currentRoom;
            string detail;
            if (cavity == null)
            {
                currentRoom = "not enclosed";
                detail = "not enclosed by walls/doors";
            }
            else if (cavity.room == null || cavity.room.roomType == Db.Get().RoomTypes.Neutral)
            {
                currentRoom = "Miscellaneous Room";
                int cellCount = cavity.cells != null ? cavity.cells.Count : 0;
                detail = $"enclosed ({cellCount} tiles) but does not meet {wantedName} criteria";
            }
            else
            {
                currentRoom = Clean(cavity.room.roomType.Name);
                int cellCount = cavity.cells != null ? cavity.cells.Count : 0;
                detail = $"currently in {currentRoom} ({cellCount} tiles)";
            }

            AddCause(diag, required ? 110 : 145, "room", $"room:{IdOf(go)}:{tracker.requiredRoomType}",
                $"{TagBuilding(go, world)} {(required ? "requires" : "prefers")} a {wantedName} ({detail}).",
                $"Enclose {TagBuilding(go, world)} in a valid {wantedName} room.",
                $"{TagBuilding(go, world)} needs {wantedName}, found {currentRoom}");
        }

        // ---- 11: Materials, Fuel, Recipes, Filters ----

        private static bool CheckMaterials(DiagResult diag, GameObject go, WorldContainer world, DiagContext ctx)
        {
            bool needsDelivery = false;

            // Empty TreeFilterable (e.g. Storage Bin, Critter Feeder with nothing checked)
            if (go.TryGetComponent(out TreeFilterable tf) && tf.AcceptedTags != null && tf.AcceptedTags.Count == 0)
            {
                AddCause(diag, 120, "filter", $"filter_empty:{IdOf(go)}",
                    $"{TagBuilding(go, world)} has no items allowed in its filter.",
                    $"Select at least one material in {TagBuilding(go, world)}'s filter.",
                    $"{TagBuilding(go, world)} TreeFilterable.AcceptedTags is empty");
            }

            // ManualDeliveryKG
            ManualDeliveryKG[] deliveries = go.GetComponents<ManualDeliveryKG>();
            for (int i = 0; i < deliveries.Length; i++)
            {
                ManualDeliveryKG md = deliveries[i];
                if (md == null || !md.RequestedItemTag.IsValid) continue;
                if (md.IsPaused)
                {
                    AddCause(diag, 120, "materials", $"delivery_paused:{IdOf(go)}",
                        $"Delivery of {TagName(md.RequestedItemTag)} to {TagBuilding(go, world)} is paused.",
                        $"Resume delivery on {TagBuilding(go, world)}.",
                        $"{TagBuilding(go, world)} ManualDeliveryKG paused");
                    continue;
                }
                Storage st = ManualDeliveryStorage(md);
                float stored = st != null ? st.GetMassAvailable(md.RequestedItemTag) : 0f;
                float threshold = Mathf.Max(md.MinimumMass, md.refillMass);
                if (stored < threshold && stored < md.capacity)
                {
                    needsDelivery = true;
                    DiagnoseMissingMaterial(diag, go, world, md.RequestedItemTag, md.ForbiddenTags, stored, threshold);
                }
            }

            // EnergyGenerator fuel check (covers Coal/Wood/Hydrogen/NatGas/Petroleum generators)
            if (go.TryGetComponent(out EnergyGenerator eg) && eg.formula.inputs != null && eg.formula.inputs.Length > 0)
            {
                Storage st = EnergyGeneratorStorage(eg);
                if (st != null)
                {
                    for (int i = 0; i < eg.formula.inputs.Length; i++)
                    {
                        EnergyGenerator.InputItem inp = eg.formula.inputs[i];
                        float stored = st.GetMassAvailable(inp.tag);
                        if (stored < inp.consumptionRate * 0.2f)
                        {
                            // Avoid duplicating if already reported by pipe or ManualDeliveryKG for the same tag.
                            if (!HasCauseForTag(diag, inp.tag))
                                DiagnoseMissingMaterial(diag, go, world, inp.tag, null, stored, inp.consumptionRate);
                        }
                    }
                }
            }

            // ComplexFabricator recipes & ingredients
            if (go.TryGetComponent(out ComplexFabricator fab))
            {
                ComplexRecipe[] recipes = fab.GetRecipes();
                ComplexRecipe firstQueued = null;
                for (int i = 0; i < recipes.Length; i++)
                {
                    if (fab.GetRecipeQueueCount(recipes[i]) != 0)
                    {
                        firstQueued = recipes[i];
                        break;
                    }
                }
                if (firstQueued == null)
                {
                    if (go.TryGetComponent(out Operational op) && op.IsOperational && !op.IsActive && diag.Causes.Count == 0)
                    {
                        AddCause(diag, 155, "recipe", $"no_recipe:{IdOf(go)}",
                            $"{TagBuilding(go, world)} is idle because no recipes are queued.",
                            $"Queue a recipe on {TagBuilding(go, world)}.",
                            $"{TagBuilding(go, world)} has 0 queued recipes");
                    }
                }
                else if (fab.CurrentWorkingOrder == null)
                {
                    for (int i = 0; i < firstQueued.ingredients.Length; i++)
                    {
                        ComplexRecipe.RecipeElement ing = firstQueued.ingredients[i];
                        float have = (fab.inStorage != null ? fab.inStorage.GetMassAvailable(ing.material) : 0f)
                                   + (fab.buildStorage != null ? fab.buildStorage.GetMassAvailable(ing.material) : 0f);
                        if (have < ing.amount)
                        {
                            needsDelivery = true;
                            DiagnoseMissingMaterial(diag, go, world, ing.material, null, have, ing.amount);
                        }
                    }
                }
            }

            // ElementConverter consumed elements
            if (go.TryGetComponent(out ElementConverter conv) && conv.consumedElements != null && go.TryGetComponent(out Storage convSt))
            {
                for (int i = 0; i < conv.consumedElements.Length; i++)
                {
                    ElementConverter.ConsumedElement ce = conv.consumedElements[i];
                    if (!ce.IsActive) continue;
                    float have = convSt.GetMassAvailable(ce.Tag);
                    if (have < ce.MassConsumptionRate * 0.2f && !HasCauseForTag(diag, ce.Tag))
                        DiagnoseMissingMaterial(diag, go, world, ce.Tag, null, have, ce.MassConsumptionRate);
                }
            }

            return needsDelivery;
        }

        private static bool HasCauseForTag(DiagResult diag, Tag tag)
        {
            string suffix = ":" + tag.Name;
            for (int i = 0; i < diag.Causes.Count; i++)
                if (diag.Causes[i].Key != null && diag.Causes[i].Key.EndsWith(suffix, StringComparison.Ordinal))
                    return true;
            return false;
        }

        private static void DiagnoseMissingMaterial(DiagResult diag, GameObject go, WorldContainer world, Tag tag, Tag[] forbidden, float storedKg, float neededKg)
        {
            WorldInventory inv = world.worldInventory;
            string itemName = TagName(tag);
            if (inv == null)
            {
                diag.Unknown.Add($"Could not inspect inventory on {WorldName(world)}.");
                return;
            }
            if (!inv.HasValidCount)
                diag.Unknown.Add($"Resource counts still updating on {WorldName(world)}");

            float onWorldKg = inv.GetTotalAmount(tag, false);
            if (onWorldKg <= 0.001f)
            {
                // Check if another discovered planetoid has it.
                string elsewhere = FindMaterialOnOtherWorlds(world.id, tag);
                string extra = elsewhere != null ? $" (available on {elsewhere})" : "";
                AddCause(diag, 120, "materials", $"no_stock:{world.id}:{tag.Name}",
                    $"{TagBuilding(go, world)} needs {itemName}, but there is 0 kg on {WorldName(world)}{extra}.",
                    elsewhere != null ? $"Ship {itemName} from {elsewhere} or produce it on {WorldName(world)}." : $"Mine or produce {itemName} on {WorldName(world)}.",
                    $"{TagBuilding(go, world)} has {Num(storedKg, 1)} kg {itemName}; {WorldName(world)} stock = 0 kg{extra}");
                return;
            }

            // Stock exists on this planetoid: check reachability (capped scan).
            ICollection<Pickupable> items = inv.GetPickupables(tag, false);
            int scanned = 0;
            int reachableCount = 0;
            float reachableKg = 0f;
            if (items != null)
            {
                foreach (Pickupable p in items)
                {
                    if (p == null || p.KPrefabID.HasTag(GameTags.StoredPrivate)) continue;
                    if (forbidden != null && p.KPrefabID.HasAnyTags(forbidden)) continue;
                    if (scanned >= DiagMaxPickupableScan)
                    {
                        diag.Unknown.Add($"Reachability check for {itemName} capped at {DiagMaxPickupableScan} piles.");
                        break;
                    }
                    scanned++;
                    if (inv.IsReachable(p))
                    {
                        reachableCount++;
                        reachableKg += p.TotalAmount;
                    }
                }
            }

            if (scanned > 0 && reachableCount == 0)
            {
                AddCause(diag, 120, "materials", $"unreachable_stock:{world.id}:{tag.Name}",
                    $"{TagBuilding(go, world)} needs {itemName}: {Num(onWorldKg, 1)} kg on {WorldName(world)}, but none of the {scanned} checked piles are reachable.",
                    $"Build ladders/paths or unlock doors to the {itemName} piles on {WorldName(world)}.",
                    $"{TagBuilding(go, world)} needs {itemName}; {Num(onWorldKg, 1)} kg exists on {WorldName(world)} but 0/{scanned} checked piles reachable");
            }
            else
            {
                AddCause(diag, 125, "materials", $"awaiting_delivery:{IdOf(go)}:{tag.Name}",
                    $"{TagBuilding(go, world)} is waiting for {itemName} delivery ({Num(storedKg, 1)}/{Num(neededKg, 1)} kg stored; {Num(onWorldKg, 1)} kg on {WorldName(world)}).",
                    $"Raise priority on {TagBuilding(go, world)} or assign a Duplicant/Auto-Sweeper to supply {itemName}.",
                    $"{TagBuilding(go, world)} has {Num(storedKg, 1)} kg {itemName}, {Num(onWorldKg, 1)} kg available on {WorldName(world)}");
            }
        }

        private static string FindMaterialOnOtherWorlds(int skipWorldId, Tag tag)
        {
            List<WorldContainer> worlds = KnownWorlds();
            for (int i = 0; i < worlds.Count; i++)
            {
                WorldContainer w = worlds[i];
                if (w.id == skipWorldId || w.worldInventory == null) continue;
                float amt = w.worldInventory.GetTotalAmount(tag, false);
                if (amt > 0.001f) return $"{WorldName(w)} ({Num(amt, 0)} kg)";
            }
            return null;
        }

        // ---- 12: Special Generators (SolarPanel, SteamTurbine, ManualGenerator) ----

        private static void CheckSpecialGenerators(DiagResult diag, GameObject go, WorldContainer world, DiagContext ctx)
        {
            if (go.TryGetComponent(out SolarPanel solar))
            {
                if (solar.CurrentWattage <= 0.1f)
                {
                    int cell = Grid.PosToCell(go);
                    int lux = Grid.IsValidCell(cell) ? Grid.LightIntensity[cell] : 0;
                    AddCause(diag, 95, "environment", $"solar_dark:{IdOf(go)}",
                        $"{TagBuilding(go, world)} is generating 0 W (light intensity {lux} lux).",
                        "Expose the Solar Panel to sunlight or clear solid tiles/regolith above it.",
                        $"{TagBuilding(go, world)} CurrentWattage={Num(solar.CurrentWattage, 0)} W, lux={lux}");
                }
            }

            if (go.TryGetComponent(out SteamTurbine turbine))
            {
                if (turbine.BlockedInputs >= turbine.TotalInputs && turbine.TotalInputs > 0)
                {
                    AddCause(diag, 95, "environment", $"turbine_blocked:{IdOf(go)}",
                        $"{TagBuilding(go, world)} has all {turbine.TotalInputs} steam inputs blocked.",
                        "Clear solid tiles beneath the Steam Turbine's intake ports.",
                        $"{TagBuilding(go, world)} BlockedInputs={turbine.BlockedInputs}/{turbine.TotalInputs}");
                }
                else
                {
                    SteamTurbine.Instance turbineSmi = go.GetSMI<SteamTurbine.Instance>();
                    if (turbineSmi != null && !turbineSmi.IsInsideState(turbineSmi.sm.operational.active) &&
                        turbineSmi.IsInsideState(turbineSmi.sm.operational))
                    {
                        AddCause(diag, 95, "environment", $"turbine_steam:{IdOf(go)}",
                            $"{TagBuilding(go, world)} has insufficient steam or steam below {Celsius(turbine.minActiveTemperature, 0)}°C (needs >= {Num(turbine.requiredMass, 3)} kg).",
                            $"Supply steam at >= {Celsius(turbine.minActiveTemperature, 0)}°C beneath {TagBuilding(go, world)}.",
                            $"{TagBuilding(go, world)} idle: needs {turbine.srcElem} >= {Celsius(turbine.minActiveTemperature, 0)}°C, >= {Num(turbine.requiredMass, 3)} kg");
                    }
                }
            }

            if (go.TryGetComponent(out ManualGenerator manGen))
            {
                if (manGen.worker == null && go.TryGetComponent(out Operational op) && op.IsOperational && !op.IsActive)
                {
                    CheckDuplicantAvailability(diag, go, world, ctx, manGen, "operating Manual Generator");
                    if (diag.Causes.Count == 0)
                    {
                        AddCause(diag, 130, "duplicant", $"mangen_idle:{IdOf(go)}",
                            $"{TagBuilding(go, world)} has no Duplicant currently running it.",
                            $"Raise priority on {TagBuilding(go, world)} or ensure a Duplicant has Operate enabled.",
                            $"{TagBuilding(go, world)} waiting for a Duplicant");
                    }
                }
            }
        }

        // ---- 13: Duplicant availability (reachability, skill, priority/traits, schedule) ----

        private static void CheckDuplicantNeeds(DiagResult diag, GameObject go, WorldContainer world, DiagContext ctx, bool needsDelivery)
        {
            Workable workable = null;
            string reason = null;

            if (go.TryGetComponent(out ComplexFabricator fab) && fab.duplicantOperated && fab.CurrentWorkingOrder != null)
            {
                workable = go.GetComponent<ComplexFabricatorWorkable>();
                reason = "operating fabricator";
            }
            else if (go.TryGetComponent(out Workable w) && !(w is BuildingHP) && w.requireMinionToWork && w.worker == null)
            {
                workable = w;
                reason = "operating building";
            }
            else if (needsDelivery)
            {
                reason = "delivering materials";
            }

            if (reason == null) return;
            CheckDuplicantAvailability(diag, go, world, ctx, workable, reason);
        }

        private static void CheckDuplicantAvailability(DiagResult diag, GameObject go, WorldContainer world, DiagContext ctx, Workable workable, string purpose)
        {
            List<MinionIdentity> dupes = ctx.GetWorldDupes(world.id);
            if (dupes.Count == 0)
            {
                AddCause(diag, 130, "duplicant", $"no_dupes:{world.id}",
                    $"No Duplicants on {WorldName(world)} for {purpose} at {TagBuilding(go, world)}.",
                    $"Send a Duplicant to {WorldName(world)} or automate with Auto-Sweepers.",
                    $"{WorldName(world)} has 0 live Duplicants");
                return;
            }

            int targetCell = workable != null ? workable.GetCell() : Grid.PosToCell(go);
            IReadOnlyList<CellOffset> offsets = workable != null ? workable.GetOffsets() : null;

            // Find matching active chore on this building (if any) to get ChoreGroup.
            Chore activeChore = FindActiveChoreFor(go, world.id, ctx);
            string requiredPerk = workable != null && !string.IsNullOrEmpty(workable.requiredSkillPerk) ? workable.requiredSkillPerk : null;
            ChoreGroup[] choreGroups = activeChore?.choreType?.groups;
            ScheduleBlockType schedBlock = Db.Get().ScheduleBlockTypes.Work;

            int reachable = 0;
            int skilled = 0;
            int permitted = 0;
            int scheduledNow = 0;

            for (int i = 0; i < dupes.Count; i++)
            {
                MinionIdentity dupe = dupes[i];
                if (!dupe.TryGetComponent(out Navigator nav)) continue;
                bool canReach = offsets != null && offsets.Count > 0
                    ? nav.CanReach(targetCell, offsets)
                    : nav.CanReach(targetCell);
                if (!canReach) continue;
                reachable++;

                if (requiredPerk != null)
                {
                    if (!dupe.TryGetComponent(out MinionResume resume) || !resume.HasPerk(requiredPerk))
                        continue;
                }
                skilled++;

                if (choreGroups != null && choreGroups.Length > 0 && dupe.TryGetComponent(out ChoreConsumer consumer))
                {
                    bool allowed = false;
                    for (int g = 0; g < choreGroups.Length; g++)
                    {
                        if (consumer.IsPermittedByTraits(choreGroups[g]) && consumer.GetPersonalPriority(choreGroups[g]) > 0)
                        {
                            allowed = true;
                            break;
                        }
                    }
                    if (!allowed) continue;
                }
                permitted++;

                if (dupe.TryGetComponent(out Schedulable sched) && sched.IsAllowed(schedBlock))
                    scheduledNow++;
            }

            if (reachable == 0)
            {
                AddCause(diag, 130, "duplicant", $"unreachable:{IdOf(go)}",
                    $"No Duplicant on {WorldName(world)} (0/{dupes.Count}) can reach {TagBuilding(go, world)}.",
                    $"Build ladders/tiles or unlock doors so Duplicants can reach {Coord(world, targetCell)}.",
                    $"0/{dupes.Count} Duplicants on {WorldName(world)} can navigate to {TagBuilding(go, world)}");
                return;
            }

            if (requiredPerk != null && skilled == 0)
            {
                Database.SkillPerk perkObj = Db.Get().SkillPerks.TryGet(requiredPerk);
                string perkName = perkObj != null ? Clean(perkObj.Name) : requiredPerk;
                AddCause(diag, 130, "duplicant", $"no_skill:{world.id}:{requiredPerk}",
                    $"No reachable Duplicant on {WorldName(world)} has the required skill ({perkName}) for {TagBuilding(go, world)}.",
                    $"Train a Duplicant on {WorldName(world)} in the skill granting {perkName}.",
                    $"{reachable} reachable Duplicants, 0 have perk {perkName}");
                return;
            }

            if (choreGroups != null && choreGroups.Length > 0 && permitted == 0)
            {
                string groupNames = string.Join("/", choreGroups.Select(g => Clean(g.Name)));
                AddCause(diag, 130, "duplicant", $"errand_disabled:{world.id}:{groupNames}",
                    $"All {skilled} eligible Duplicants on {WorldName(world)} have {groupNames} errands disabled or disallowed by traits.",
                    $"Enable {groupNames} priority for a Duplicant in the Priorities screen.",
                    $"{skilled} skilled & reachable Duplicants, 0 permitted for {groupNames}");
                return;
            }

            if (permitted > 0 && scheduledNow == 0)
            {
                AddCause(diag, 132, "duplicant", $"schedule:{world.id}:{schedBlock.Id}",
                    $"All {permitted} eligible Duplicants on {WorldName(world)} are currently off-work (schedule).",
                    "Wait for the next Work shift or adjust schedules / enable Red Alert.",
                    $"{permitted} eligible Duplicants, 0 currently in {schedBlock.Name} block");
            }
        }

        private static Chore FindActiveChoreFor(GameObject go, int worldId, DiagContext ctx)
        {
            List<Chore> chores = ctx.GetWorldChores(worldId);
            if (chores == null) return null;
            for (int i = 0; i < chores.Count; i++)
            {
                Chore c = chores[i];
                if (c != null && c.target != null && c.target.gameObject == go)
                    return c;
            }
            return null;
        }

        // ---- 14: Catch-all for uncovered Operational.Flags and problem StatusItems ----

        private static void CheckRemainingFlagsAndStatus(DiagResult diag, GameObject go, WorldContainer world)
        {
            if (go.TryGetComponent(out Operational op) && op.Flags != null)
            {
                foreach (KeyValuePair<Operational.Flag, bool> pair in op.Flags)
                {
                    if (pair.Value) continue;
                    string name = pair.Key?.Name ?? "unknown";
                    if (diag.CoveredFlags.Contains(name)) continue;
                    AddCause(diag, 150, "operational", $"flag:{IdOf(go)}:{name}",
                        $"{TagBuilding(go, world)} is blocked by operational flag '{name}'.",
                        $"Resolve the '{name}' requirement on {TagBuilding(go, world)}.",
                        $"{TagBuilding(go, world)} Operational.Flag '{name}' = false");
                }
            }

            if (diag.Causes.Count == 0 && go.TryGetComponent(out KSelectable sel))
            {
                StatusItemGroup group = sel.GetStatusItemGroup();
                if (group != null)
                {
                    foreach (StatusItemGroup.Entry entry in group)
                    {
                        if (!IsProblemStatus(entry.item.notificationType)) continue;
                        string statusName = CollapseSpace(entry.GetName());
                        if (string.IsNullOrEmpty(statusName)) continue;
                        AddCause(diag, 160, "status", $"status:{entry.item.Id}",
                            $"{TagBuilding(go, world)} reports problem: {statusName}.",
                            $"Inspect {TagBuilding(go, world)} and resolve '{statusName}'.",
                            $"{TagBuilding(go, world)} status '{statusName}' ({entry.item.Id})");
                    }
                }
            }
        }

        // ---- Small formatting helpers ----

        private static DiagCause AddCause(DiagResult diag, int rank, string kind, string key, string cause, string fix, string firstChain = null)
        {
            var entry = new DiagCause { Rank = rank, Kind = kind, Key = key, Cause = cause, Fix = fix };
            if (!string.IsNullOrEmpty(firstChain)) entry.Chain.Add(firstChain);
            diag.Causes.Add(entry);
            return entry;
        }

        private static void SortCauses(DiagResult diag)
        {
            diag.Causes.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        }

        private static int IdOf(GameObject go) => go.TryGetComponent(out KPrefabID kpid) ? kpid.InstanceID : 0;

        private static string PrefabOf(GameObject go) => go.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : go.name;

        private static string Coord(WorldContainer world, int cell)
        {
            Grid.CellToXY(cell, out int gx, out int gy);
            return $"({gx - world.WorldOffset.x},{gy - world.WorldOffset.y})";
        }

        private static string TagBuilding(GameObject go, WorldContainer world)
        {
            WorldContainer w = go.GetMyWorld() ?? world;
            return $"{PrefabOf(go)} #{IdOf(go)} {Coord(w, Grid.PosToCell(go))}";
        }

        private static string BuildingStateLabel(GameObject go)
        {
            if (go.TryGetComponent(out BuildingUnderConstruction _)) return "build";
            if (go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled) return "disabled";
            if (go.TryGetComponent(out Operational op))
                return !op.IsOperational ? "off" : op.IsActive ? "on" : "idle";
            return null;
        }
    }
}
