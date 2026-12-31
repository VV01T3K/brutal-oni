using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private static readonly ObjectLayer[] PlanBuildingLayers =
        {
            ObjectLayer.Building,
            ObjectLayer.Gantry,
            ObjectLayer.AttachableBuilding,
            ObjectLayer.LogicGate,
        };

        private static bool TryResolveNetwork(
            string network,
            out ObjectLayer lineLayer,
            out ObjectLayer bridgeLayer,
            out IUtilityNetworkMgr manager,
            out ConduitType conduitType)
        {
            lineLayer = ObjectLayer.NumLayers;
            bridgeLayer = ObjectLayer.NumLayers;
            manager = null;
            conduitType = ConduitType.None;
            if (network == null) return false;
            switch (network.ToLowerInvariant())
            {
                case "power":
                    lineLayer = ObjectLayer.Wire;
                    bridgeLayer = ObjectLayer.WireConnectors;
                    manager = Game.Instance.electricalConduitSystem;
                    return true;
                case "liquid":
                    lineLayer = ObjectLayer.LiquidConduit;
                    bridgeLayer = ObjectLayer.LiquidConduitConnection;
                    manager = Game.Instance.liquidConduitSystem;
                    conduitType = ConduitType.Liquid;
                    return true;
                case "gas":
                    lineLayer = ObjectLayer.GasConduit;
                    bridgeLayer = ObjectLayer.GasConduitConnection;
                    manager = Game.Instance.gasConduitSystem;
                    conduitType = ConduitType.Gas;
                    return true;
                case "rail":
                    lineLayer = ObjectLayer.SolidConduit;
                    bridgeLayer = ObjectLayer.SolidConduitConnection;
                    manager = Game.Instance.solidConduitSystem;
                    conduitType = ConduitType.Solid;
                    return true;
                case "automation":
                    lineLayer = ObjectLayer.LogicWire;
                    bridgeLayer = ObjectLayer.LogicGate;
                    manager = Game.Instance.logicCircuitSystem;
                    return true;
                default:
                    throw new BridgeException($"Unknown network '{network}'. Valid: power, liquid, gas, rail, automation.");
            }
        }

        private static JToken Plan(JObject args)
        {
            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            bool hasOrigin = (args["x"] != null && args["x"].Type != JTokenType.Null)
                || (args["y"] != null && args["y"].Type != JTokenType.Null);
            int left = Int(args, "x", 0, 0, world.Width - 1);
            int bottom = Int(args, "y", 0, 0, world.Height - 1);
            int defaultW = hasOrigin ? Math.Min(64, world.Width - left) : world.Width - left;
            int defaultH = hasOrigin ? Math.Min(64, world.Height - bottom) : world.Height - bottom;
            int width = Math.Min(Int(args, "width", defaultW, 1, world.Width), world.Width - left);
            int height = Math.Min(Int(args, "height", defaultH, 1, world.Height), world.Height - bottom);

            string networkArg = Text(args, "network");
            string network = networkArg?.ToLowerInvariant();
            bool hasNetwork = TryResolveNetwork(
                network,
                out ObjectLayer lineLayer,
                out ObjectLayer bridgeLayer,
                out IUtilityNetworkMgr netMgr,
                out ConduitType conduitType);

            int ox = world.WorldOffset.x;
            int oy = world.WorldOffset.y;

            var visRows = new JArray();
            var visSb = new StringBuilder(width);
            int unexplored = 0;

            var solidTiles = new List<(int x, int y)>();
            var permTiles = new List<(int x, int y)>();
            var farmTiles = new List<(int x, int y)>();
            var backwalls = new List<(int x, int y)>();
            var ladders = new List<(int x, int y)>();
            var poles = new List<(int x, int y)>();

            var seenBuildings = new HashSet<int>();
            var buildings = new JArray();

            var seenBridges = hasNetwork ? new HashSet<int>() : null;
            var netCells = hasNetwork ? new JArray() : null;
            var netBridges = hasNetwork ? new JArray() : null;
            var netPorts = hasNetwork ? new JArray() : null;
            var seenNetIds = hasNetwork ? new HashSet<int>() : null;

            for (int y = bottom + height - 1; y >= bottom; y--)
            {
                visSb.Clear();
                char runChar = '\0';
                int runCount = 0;
                int wy = oy + y;

                for (int x = left; x < left + width; x++)
                {
                    int cell = Grid.XYToCell(ox + x, wy);
                    bool visible = Grid.IsVisible(cell);
                    char visCh = visible ? '.' : '?';
                    if (runCount == 0) { runChar = visCh; runCount = 1; }
                    else if (visCh == runChar) runCount++;
                    else { AppendRunChar(visSb, runChar, runCount); runChar = visCh; runCount = 1; }

                    if (!visible)
                    {
                        unexplored++;
                        continue;
                    }

                    // Foundation / plastic tiles.
                    GameObject tileGo = Grid.Objects[cell, (int)ObjectLayer.FoundationTile]
                        ?? Grid.Objects[cell, (int)ObjectLayer.PlasticTile];
                    if (tileGo != null)
                        ClassifyTile(tileGo, x, y, solidTiles, permTiles, farmTiles);

                    if (Grid.Objects[cell, (int)ObjectLayer.Backwall] != null)
                        backwalls.Add((x, y));

                    GameObject ladderGo = Grid.Objects[cell, (int)ObjectLayer.LadderTile];
                    if (ladderGo != null)
                    {
                        string lprefab = ladderGo.TryGetComponent(out KPrefabID lkpid) ? lkpid.PrefabTag.Name : ladderGo.name;
                        if (lprefab == "FirePole") poles.Add((x, y));
                        else ladders.Add((x, y));
                    }

                    // Buildings, doors, logic gates, joint plates.
                    for (int i = 0; i < PlanBuildingLayers.Length; i++)
                    {
                        GameObject go = Grid.Objects[cell, (int)PlanBuildingLayers[i]];
                        if (go == null) continue;
                        int instanceId = go.GetInstanceID();
                        if (!seenBuildings.Add(instanceId)) continue;

                        // Skip pure automation bridges in the building list; they belong to the automation network.
                        if (PlanBuildingLayers[i] == ObjectLayer.LogicGate && go.TryGetComponent(out LogicUtilityNetworkLink _))
                            continue;

                        if (!go.TryGetComponent(out Building building)) continue;

                        bool isDoor = go.TryGetComponent(out Door _);
                        bool isJoint = go.TryGetComponent(out WireUtilityNetworkLink jointLink);
                        bool isGate = go.TryGetComponent(out LogicGateBase _);
                        if (!isDoor && !isJoint && !isGate && IsStructure(building.Def))
                        {
                            // Structure piece that lives on Building layer (rare); classify as tile if needed.
                            if (building.Def.IsTilePiece) ClassifyTile(go, x, y, solidTiles, permTiles, farmTiles);
                            continue;
                        }

                        KPrefabID kpid = go.GetComponent<KPrefabID>();
                        int bid = kpid != null ? kpid.InstanceID : instanceId;
                        string prefab = kpid != null ? kpid.PrefabTag.Name : go.name;
                        string name = Clean(go.GetProperName());
                        Extents ext = building.GetExtents();
                        int bx = ext.x - ox;
                        int by = ext.y - oy;

                        string state = BuildingPlanState(go, building);
                        StatusInfo(go, out _, out bool hasProblem, out string problemText);
                        string kind = isDoor ? "door" : isJoint ? "joint" : isGate ? "gate" : null;

                        var row = new JArray
                        {
                            bid,
                            prefab,
                            name,
                            bx,
                            by,
                            ext.width,
                            ext.height,
                            state,
                            hasProblem ? (JToken)(problemText ?? "problem") : JValue.CreateNull(),
                            kind,
                        };
                        TrimTrailingNulls(row);
                        buildings.Add(row);

                        if (hasNetwork)
                        {
                            CollectBuildingPorts(go, building, bid, network, conduitType, netMgr, ox, oy, netPorts, seenNetIds);
                            if (isJoint && network == "power" && seenBridges.Add(instanceId))
                                TryAddLinkBridge(go, jointLink, netMgr, ox, oy, netBridges, seenNetIds);
                            else if (conduitType != ConduitType.None
                                && go.TryGetComponent(out ConduitBridge bBridge)
                                && bBridge.type == conduitType
                                && seenBridges.Add(instanceId))
                                TryAddDirectionalBridge(go, building, netMgr, ox, oy, netBridges, seenNetIds);
                        }
                    }

                    // Requested network: wires/pipes/rails/automation and bridges.
                    if (hasNetwork)
                    {
                        GameObject lineGo = Grid.Objects[cell, (int)lineLayer];
                        if (lineGo != null)
                        {
                            int mask = (int)netMgr.GetConnections(cell, true);
                            UtilityNetwork net = netMgr.GetNetworkForCell(cell);
                            int netId = net != null ? net.id : -1;
                            if (netId >= 0) seenNetIds.Add(netId);
                            int tier = LineTier(network, lineGo);
                            netCells.Add(new JArray(x, y, mask, netId, tier));
                        }

                        GameObject bridgeGo = Grid.Objects[cell, (int)bridgeLayer];
                        if (bridgeGo != null && seenBridges.Add(bridgeGo.GetInstanceID()))
                            TryCollectBridge(bridgeGo, network, conduitType, netMgr, ox, oy, netBridges, seenNetIds);
                    }
                }

                if (runCount > 0) AppendRunChar(visSb, runChar, runCount);
                visRows.Add(visSb.ToString());
            }

            var result = new JObject
            {
                ["world"] = world.id,
                ["world_name"] = WorldName(world),
                ["x"] = left,
                ["y"] = bottom,
                ["w"] = width,
                ["h"] = height,
                ["world_w"] = world.Width,
                ["world_h"] = world.Height,
            };
            if (hasNetwork) result["network"] = network;
            if (unexplored > 0)
            {
                result["unexplored"] = unexplored;
                result["vis"] = visRows;
            }

            var tilesObj = new JObject();
            if (solidTiles.Count > 0) tilesObj["solid"] = CompressCoords(solidTiles);
            if (permTiles.Count > 0) tilesObj["permeable"] = CompressCoords(permTiles);
            if (farmTiles.Count > 0) tilesObj["farm"] = CompressCoords(farmTiles);
            if (backwalls.Count > 0) tilesObj["backwall"] = CompressCoords(backwalls);
            if (ladders.Count > 0) tilesObj["ladder"] = CompressCoords(ladders);
            if (poles.Count > 0) tilesObj["pole"] = CompressCoords(poles);
            if (tilesObj.Count > 0) result["tiles"] = tilesObj;

            if (buildings.Count > 0)
                result["buildings"] = buildings;

            if (hasNetwork)
            {
                var netObj = new JObject
                {
                    ["kind"] = network,
                    ["cells"] = netCells,
                    ["bridges"] = netBridges,
                    ["ports"] = netPorts,
                };
                if (network == "power" && seenNetIds.Count > 0)
                {
                    CircuitManager circuits = Game.Instance.circuitManager;
                    var info = new JObject();
                    foreach (int id in seenNetIds)
                    {
                        if (id < 0 || id > ushort.MaxValue) continue;
                        ushort cid = (ushort)id;
                        info[id.ToString(CultureInfo.InvariantCulture)] = new JObject
                        {
                            ["use_w"] = Num(circuits.GetWattsUsedByCircuit(cid), 0),
                            ["limit_w"] = Num(circuits.GetMaxSafeWattageForCircuit(cid), 0),
                        };
                    }
                    if (info.Count > 0) netObj["info"] = info;
                }
                result["net"] = netObj;
            }

            return result;
        }

        private static void ClassifyTile(
            GameObject go,
            int x,
            int y,
            List<(int x, int y)> solid,
            List<(int x, int y)> permeable,
            List<(int x, int y)> farm)
        {
            string prefab = go.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : go.name;
            if (prefab == "GasPermeableMembrane" || prefab == "MeshTile")
                permeable.Add((x, y));
            else if (prefab == "FarmTile" || prefab == "HydroponicFarm")
                farm.Add((x, y));
            else
                solid.Add((x, y));
        }

        private static string BuildingPlanState(GameObject go, Building building)
        {
            if (building is BuildingUnderConstruction) return "build";
            if (go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled) return "disabled";
            if (go.TryGetComponent(out Operational op)) return !op.IsOperational ? "off" : op.IsActive ? "on" : "idle";
            return null;
        }

        private static int LineTier(string network, GameObject lineGo)
        {
            if (network == "power" && lineGo.TryGetComponent(out Wire wire))
            {
                switch (wire.MaxWattageRating)
                {
                    case Wire.WattageRating.Max2000: return 1;
                    case Wire.WattageRating.Max20000: return 2;
                    case Wire.WattageRating.Max50000: return 3;
                    default: return 0;
                }
            }
            if (network == "automation" && lineGo.TryGetComponent(out LogicWire logicWire))
                return logicWire.MaxBitDepth == LogicWire.BitDepth.FourBit ? 1 : 0;
            if (network == "liquid" || network == "gas")
            {
                string prefab = lineGo.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : lineGo.name;
                if (prefab.IndexOf("Insulated", StringComparison.Ordinal) >= 0) return 1;
                if (prefab.IndexOf("Radiant", StringComparison.Ordinal) >= 0) return 2;
            }
            return 0;
        }

        private static void TryCollectBridge(
            GameObject go,
            string network,
            ConduitType conduitType,
            IUtilityNetworkMgr netMgr,
            int ox,
            int oy,
            JArray netBridges,
            HashSet<int> seenNetIds)
        {
            if (network == "power")
            {
                if (go.TryGetComponent(out WireUtilityNetworkLink wireLink))
                    TryAddLinkBridge(go, wireLink, netMgr, ox, oy, netBridges, seenNetIds);
                return;
            }
            if (network == "automation")
            {
                if (go.TryGetComponent(out LogicUtilityNetworkLink logicLink))
                    TryAddLinkBridge(go, logicLink, netMgr, ox, oy, netBridges, seenNetIds);
                return;
            }
            if (!go.TryGetComponent(out Building building)) return;
            if (network == "rail")
            {
                if (go.TryGetComponent(out SolidConduitBridge _))
                    TryAddDirectionalBridge(go, building, netMgr, ox, oy, netBridges, seenNetIds);
                return;
            }
            if (conduitType != ConduitType.None && go.TryGetComponent(out ConduitBridge bridge) && bridge.type == conduitType)
                TryAddDirectionalBridge(go, building, netMgr, ox, oy, netBridges, seenNetIds);
        }

        private static void TryAddLinkBridge(
            GameObject go,
            UtilityNetworkLink link,
            IUtilityNetworkMgr netMgr,
            int ox,
            int oy,
            JArray netBridges,
            HashSet<int> seenNetIds)
        {
            link.GetCells(out int c1, out int c2);
            AddBridgeRecord(go, c1, c2, 0, netMgr, ox, oy, netBridges, seenNetIds);
        }

        private static void TryAddDirectionalBridge(
            GameObject go,
            Building building,
            IUtilityNetworkMgr netMgr,
            int ox,
            int oy,
            JArray netBridges,
            HashSet<int> seenNetIds)
        {
            int c1 = building.GetUtilityInputCell();
            int c2 = building.GetUtilityOutputCell();
            AddBridgeRecord(go, c1, c2, 1, netMgr, ox, oy, netBridges, seenNetIds);
        }

        private static void AddBridgeRecord(
            GameObject go,
            int c1,
            int c2,
            int directed,
            IUtilityNetworkMgr netMgr,
            int ox,
            int oy,
            JArray netBridges,
            HashSet<int> seenNetIds)
        {
            if (!Grid.IsValidCell(c1) || !Grid.IsValidCell(c2)) return;
            if (!Grid.IsVisible(c1) || !Grid.IsVisible(c2)) return;
            Grid.CellToXY(c1, out int gx1, out int gy1);
            Grid.CellToXY(c2, out int gx2, out int gy2);
            UtilityNetwork n1 = netMgr.GetNetworkForCell(c1);
            UtilityNetwork n2 = netMgr.GetNetworkForCell(c2);
            int id1 = n1 != null ? n1.id : -1;
            int id2 = n2 != null ? n2.id : -1;
            if (id1 >= 0) seenNetIds.Add(id1);
            if (id2 >= 0) seenNetIds.Add(id2);
            string prefab = go.TryGetComponent(out KPrefabID kpid) ? kpid.PrefabTag.Name : go.name;
            StatusInfo(go, out _, out bool hasProblem, out string problemText);
            var row = new JArray
            {
                gx1 - ox, gy1 - oy,
                gx2 - ox, gy2 - oy,
                directed,
                id1,
                id2,
                prefab,
                hasProblem ? (JToken)(problemText ?? "problem") : JValue.CreateNull(),
            };
            TrimTrailingNulls(row);
            netBridges.Add(row);
        }

        private static void CollectBuildingPorts(
            GameObject go,
            Building building,
            int bid,
            string network,
            ConduitType conduitType,
            IUtilityNetworkMgr netMgr,
            int ox,
            int oy,
            JArray netPorts,
            HashSet<int> seenNetIds)
        {
            BuildingDef def = building.Def;
            if (network == "power")
            {
                if (def.RequiresPowerInput)
                    AddPort(building.GetPowerInputCell(), "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                if (def.RequiresPowerOutput)
                {
                    string io = def.UseWhitePowerOutputConnectorColour ? "bat" : "out";
                    AddPort(building.GetPowerOutputCell(), io, bid, netMgr, ox, oy, netPorts, seenNetIds);
                }
                return;
            }

            if (conduitType != ConduitType.None)
            {
                if (def.InputConduitType == conduitType)
                    AddPort(building.GetUtilityInputCell(), "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                if (def.OutputConduitType == conduitType)
                    AddPort(building.GetUtilityOutputCell(), "out", bid, netMgr, ox, oy, netPorts, seenNetIds);

                int baseCell = building.GetBottomLeftCell();
                ISecondaryInput[] secIns = go.GetComponents<ISecondaryInput>();
                for (int i = 0; i < secIns.Length; i++)
                {
                    if (!secIns[i].HasSecondaryConduitType(conduitType)) continue;
                    int c = Grid.OffsetCell(baseCell, building.GetRotatedOffset(secIns[i].GetSecondaryConduitOffset(conduitType)));
                    AddPort(c, "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                }
                ISecondaryOutput[] secOuts = go.GetComponents<ISecondaryOutput>();
                for (int i = 0; i < secOuts.Length; i++)
                {
                    if (!secOuts[i].HasSecondaryConduitType(conduitType)) continue;
                    int c = Grid.OffsetCell(baseCell, building.GetRotatedOffset(secOuts[i].GetSecondaryConduitOffset(conduitType)));
                    AddPort(c, "out", bid, netMgr, ox, oy, netPorts, seenNetIds);
                }
                return;
            }

            if (network == "automation")
            {
                if (go.TryGetComponent(out LogicPorts lp))
                {
                    int baseCell = building.GetBottomLeftCell();
                    if (lp.inputPortInfo != null)
                    {
                        for (int i = 0; i < lp.inputPortInfo.Length; i++)
                        {
                            int c = Grid.OffsetCell(baseCell, building.GetRotatedOffset(lp.inputPortInfo[i].cellOffset));
                            AddPort(c, "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                        }
                    }
                    if (lp.outputPortInfo != null)
                    {
                        for (int i = 0; i < lp.outputPortInfo.Length; i++)
                        {
                            int c = Grid.OffsetCell(baseCell, building.GetRotatedOffset(lp.outputPortInfo[i].cellOffset));
                            AddPort(c, "out", bid, netMgr, ox, oy, netPorts, seenNetIds);
                        }
                    }
                }
                if (go.TryGetComponent(out LogicGateBase gate))
                {
                    AddPort(gate.InputCellOne, "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                    if (gate.RequiresTwoInputs || gate.RequiresFourInputs)
                        AddPort(gate.InputCellTwo, "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                    if (gate.RequiresFourInputs)
                    {
                        AddPort(gate.InputCellThree, "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                        AddPort(gate.InputCellFour, "in", bid, netMgr, ox, oy, netPorts, seenNetIds);
                    }
                    AddPort(gate.OutputCellOne, "out", bid, netMgr, ox, oy, netPorts, seenNetIds);
                    if (gate.RequiresFourOutputs)
                    {
                        AddPort(gate.OutputCellTwo, "out", bid, netMgr, ox, oy, netPorts, seenNetIds);
                        AddPort(gate.OutputCellThree, "out", bid, netMgr, ox, oy, netPorts, seenNetIds);
                        AddPort(gate.OutputCellFour, "out", bid, netMgr, ox, oy, netPorts, seenNetIds);
                    }
                    if (gate.RequiresControlInputs)
                    {
                        AddPort(gate.ControlCellOne, "ctrl", bid, netMgr, ox, oy, netPorts, seenNetIds);
                        AddPort(gate.ControlCellTwo, "ctrl", bid, netMgr, ox, oy, netPorts, seenNetIds);
                    }
                }
            }
        }

        private static void AddPort(
            int cell,
            string io,
            int bid,
            IUtilityNetworkMgr netMgr,
            int ox,
            int oy,
            JArray netPorts,
            HashSet<int> seenNetIds)
        {
            if (!Grid.IsValidCell(cell) || !Grid.IsVisible(cell)) return;
            Grid.CellToXY(cell, out int gx, out int gy);
            UtilityNetwork net = netMgr.GetNetworkForCell(cell);
            int netId = net != null ? net.id : -1;
            if (netId >= 0) seenNetIds.Add(netId);
            netPorts.Add(new JArray(gx - ox, gy - oy, io, netId, bid));
        }
    }
}
