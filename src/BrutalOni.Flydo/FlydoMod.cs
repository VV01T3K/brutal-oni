using System;
using System.Collections.Generic;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace BrutalOni.Flydo
{
    public sealed class FlydoMod : UserMod2
    {
        internal static readonly Tag FlydoTag = new Tag(FetchDroneConfig.ID);

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            Debug.Log("[BrutalOni.Flydo] Loaded (priority 9 + Eco Power Banks + Flydo counting).");
        }

        public override void OnAllModsLoaded(Harmony harmony, IReadOnlyList<Mod> mods)
        {
            base.OnAllModsLoaded(harmony, mods);

            // On-Demand Production (Workshop 3797420331) is optional.
            Type inventory = AccessTools.TypeByName("StockProduction.StockInventory");
            if (inventory != null)
            {
                harmony.Patch(AccessTools.Method(inventory, "UsesUnits"),
                    postfix: new HarmonyMethod(typeof(FlydoMod), nameof(FlydoUsesUnits)));
            }
        }

        // Robots have no unit category, so the mod would label a Flydo target in kg.
        private static void FlydoUsesUnits(Tag tag, ref bool __result)
        {
            __result |= tag == FlydoTag;
        }
    }

    // Defaults apply only when a Flydo is crafted, so later changes by the player survive save/load.
    [HarmonyPatch(typeof(ComplexFabricator), "SpawnOrderProduct")]
    internal static class CraftedFlydoPatch
    {
        private static void Postfix(List<GameObject> __result)
        {
            foreach (GameObject go in __result)
            {
                if (go.PrefabID() != FlydoMod.FlydoTag)
                {
                    continue;
                }

                go.GetComponent<Prioritizable>().SetMasterPriority(
                    new PrioritySetting(PriorityScreen.PriorityClass.basic, 9));
                PowerBankDefaults.EnableEcoPowerBanks(go.GetComponent<TreeFilterable>());
            }
        }
    }

    // TreeFilterable only points at the Flydo's battery storage once it has spawned, which happens
    // after SpawnOrderProduct returns.
    [HarmonyPatch(typeof(TreeFilterable), "OnSpawn")]
    internal static class PowerBankDefaults
    {
        private static readonly HashSet<TreeFilterable> AwaitingSpawn = new HashSet<TreeFilterable>();

        internal static void EnableEcoPowerBanks(TreeFilterable filter)
        {
            if (filter.isSpawned)
            {
                Apply(filter);
            }
            else
            {
                AwaitingSpawn.Add(filter);
            }
        }

        private static void Postfix(TreeFilterable __instance)
        {
            if (AwaitingSpawn.Remove(__instance))
            {
                Apply(__instance);
            }
        }

        private static void Apply(TreeFilterable filter)
        {
            // On load the game drops filter entries that were never discovered.
            DiscoveredResources.Instance.Discover(ElectrobankConfig.ID);
            filter.AddTagToFilter(ElectrobankConfig.ID);
        }
    }

    // Robots are left out of the world inventory, so anything asking how many Flydos exist gets 0.
    // On-Demand Production reads this for its Maintain mode.
    [HarmonyPatch(typeof(WorldInventory), nameof(WorldInventory.GetTotalAmount))]
    internal static class FlydoCountPatch
    {
        private static void Postfix(WorldInventory __instance, Tag tag, ref float __result)
        {
            if (tag != FlydoMod.FlydoTag)
            {
                return;
            }

            int worldId = __instance.WorldContainer.id;
            int count = 0;
            foreach (RobotAi.Instance robot in Components.LiveRobotsIdentities.Items)
            {
                // A dying Flydo stays registered until its death animation ends.
                if (robot.gameObject.PrefabID() == FlydoMod.FlydoTag &&
                    !robot.HasTag(GameTags.Creatures.Die) &&
                    robot.gameObject.GetMyWorldId() == worldId)
                {
                    count++;
                }
            }

            __result = count;
        }
    }
}
