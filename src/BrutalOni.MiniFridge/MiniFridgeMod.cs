using System;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace BrutalOni.MiniFridge
{
    public sealed class MiniFridgeMod : UserMod2
    {
        // The game has no "floor or wall" rule, and its foundation checks only see the rule, not the
        // building, so the Mini-Fridge gets a rule of its own.
        internal const BuildLocationRule FloorOrWall = (BuildLocationRule)0x4D46;

        internal const string FailReason = "Must be built on solid ground or a wall";

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            Debug.Log("[BrutalOni.MiniFridge] Loaded (Mini-Fridge on walls).");
        }
    }

    [HarmonyPatch(typeof(MiniFridgeConfig), nameof(MiniFridgeConfig.CreateBuildingDef))]
    internal static class MiniFridgeDefPatch
    {
        private static void Postfix(BuildingDef __result)
        {
            __result.BuildLocationRule = MiniFridgeMod.FloorOrWall;
        }
    }

    [HarmonyPatch(typeof(BuildingDef), nameof(BuildingDef.CheckFoundation),
        typeof(int), typeof(Orientation), typeof(BuildLocationRule), typeof(int), typeof(int), typeof(Tag), typeof(Tag))]
    internal static class CheckFoundationPatch
    {
        private static bool Prefix(int cell, Orientation orientation, BuildLocationRule location_rule, int width,
            int height, Tag optionalFoundationRequiredTag, Tag optionalFoundationForbiddenTag, ref bool __result)
        {
            if (location_rule != MiniFridgeMod.FloorOrWall)
            {
                return true;
            }

            __result =
                BuildingDef.CheckBaseFoundation(cell, orientation, BuildLocationRule.OnFloor, width, height,
                    optionalFoundationRequiredTag, optionalFoundationForbiddenTag) ||
                BuildingDef.CheckWallFoundation(cell, width, height, true, optionalFoundationForbiddenTag) ||
                BuildingDef.CheckWallFoundation(cell, width, height, false, optionalFoundationForbiddenTag) ||
                BuildingDef.CheckBackWallFoundation(cell, width, height, orientation, optionalFoundationForbiddenTag);
            return false;
        }
    }

    // The game skips the foundation check for rules it doesn't know.
    [HarmonyPatch(typeof(BuildingDef), nameof(BuildingDef.IsValidBuildLocation),
        new[] { typeof(GameObject), typeof(int), typeof(Orientation), typeof(bool), typeof(string) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out })]
    internal static class IsValidBuildLocationPatch
    {
        private static void Postfix(BuildingDef __instance, int cell, Orientation orientation,
            ref string fail_reason, ref bool __result)
        {
            if (__result && __instance.BuildLocationRule == MiniFridgeMod.FloorOrWall &&
                !BuildingDef.CheckFoundation(cell, orientation, MiniFridgeMod.FloorOrWall,
                    __instance.WidthInCells, __instance.HeightInCells))
            {
                __result = false;
                fail_reason = MiniFridgeMod.FailReason;
            }
        }
    }

    // A planned fridge ignores drywall changes, so one planned before its drywall would never get built.
    [HarmonyPatch(typeof(Constructable), "OnSpawn")]
    internal static class ConstructablePatch
    {
        private static readonly Action<Constructable, object> Recheck =
            AccessTools.MethodDelegate<Action<Constructable, object>>(
                AccessTools.Method(typeof(Constructable), "OnSolidChangedOrDigDestroyed"));

        // Only ladders use this entry, and the game frees it with the blueprint.
        private static void Postfix(Constructable __instance, ref HandleVector<int>.Handle ___ladderPartitionerEntry)
        {
            Building building = __instance.GetComponent<Building>();
            if (building.Def.BuildLocationRule != MiniFridgeMod.FloorOrWall)
            {
                return;
            }

            GameScenePartitioner partitioner = GameScenePartitioner.Instance;
            ___ladderPartitionerEntry = partitioner.Add_obsolete("MiniFridge.PlannedBackwall", __instance.gameObject,
                building.GetExtents(), partitioner.objectLayers[(int)ObjectLayer.Backwall],
                data => Recheck(__instance, data));
        }
    }

    // A built fridge only listens for changes to the cells below it. Listen to the side walls and the
    // back wall too, so it notices when its support is removed or put back.
    [HarmonyPatch(typeof(RequiresFoundation), nameof(RequiresFoundation.Add), typeof(GameObject))]
    internal static class RequiresFoundationPatch
    {
        private static void Postfix(RequiresFoundation __instance, GameObject go, HandleVector<int>.Handle __result)
        {
            RequiresFoundation.Data data = __instance.GetData(__result);
            if (data.buildRule != MiniFridgeMod.FloorOrWall)
            {
                return;
            }

            GameScenePartitioner partitioner = GameScenePartitioner.Instance;
            partitioner.Free(ref data.partitionerEntry1);
            partitioner.Free(ref data.partitionerEntry2);

            Building building = go.GetComponent<Building>();
            data.partitionerEntry1 = partitioner.Add_obsolete("MiniFridge.Solids", go,
                building.GetValidPlacementExtents(), partitioner.solidChangedLayer, data.changeCallback);
            // The entry this replaces tracks unfinished tiles, which never support a finished building.
            data.partitionerEntry2 = partitioner.Add_obsolete("MiniFridge.Backwall", go,
                building.GetExtents(), partitioner.objectLayers[(int)ObjectLayer.Backwall], data.changeCallback);
            __instance.SetData(__result, data);
        }
    }
}
