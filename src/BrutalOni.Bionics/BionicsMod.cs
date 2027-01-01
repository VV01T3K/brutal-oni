using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace BrutalOni.Bionics
{
    public sealed class BionicsMod : UserMod2
    {
        internal static readonly Tag FlydoTag = new Tag(FetchDroneConfig.ID);
        internal static readonly Tag ElectrobankTag = new Tag(ElectrobankConfig.ID);
        internal static readonly Tag EmptyElectrobankTag = new Tag(EmptyElectrobankConfig.ID);

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            Debug.Log("[BrutalOni.Bionics] Loaded (Flydo defaults + On-Demand Flydo & spare Eco Power Bank counting).");
        }

        public override void OnAllModsLoaded(Harmony harmony, IReadOnlyList<Mod> mods)
        {
            base.OnAllModsLoaded(harmony, mods);

            // On-Demand Production (Workshop 3797420331) is optional.
            Type inventory = AccessTools.TypeByName("StockProduction.StockInventory");
            if (inventory == null)
            {
                return;
            }

            MethodInfo usesUnits = AccessTools.Method(inventory, "UsesUnits", new[] { typeof(Tag) });
            if (usesUnits != null)
            {
                harmony.Patch(usesUnits,
                    postfix: new HarmonyMethod(typeof(BionicsMod), nameof(FlydoUsesUnits)));
            }
            else
            {
                Debug.LogWarning("[BrutalOni.Bionics] StockProduction.StockInventory.UsesUnits(Tag) not found.");
            }

            MethodInfo getAmount = AccessTools.Method(
                inventory, "GetAmount", new[] { typeof(KMonoBehaviour), typeof(Tag) });
            if (getAmount != null)
            {
                harmony.Patch(getAmount,
                    prefix: new HarmonyMethod(typeof(BionicsMod), nameof(EcoPowerBankStockPrefix)));
            }
            else
            {
                Debug.LogWarning("[BrutalOni.Bionics] StockProduction.StockInventory.GetAmount(KMonoBehaviour, Tag) not found.");
            }
        }

        // Robots have no unit category, so On-Demand Production would label a Flydo target in kg.
        private static void FlydoUsesUnits(Tag __0, ref bool __result)
        {
            __result |= __0 == FlydoTag;
        }

        // The Soldering Station's Eco Power Bank recipe outputs EmptyElectrobank. Without this patch,
        // On-Demand Production only counts loose/bin EmptyElectrobanks and keeps crafting once they
        // are charged or placed in a Power Bank Charger. Count all spare full and empty Eco Power
        // Banks on the same world, excluding ones currently installed inside Bionic Duplicants or Flydos.
        private static bool EcoPowerBankStockPrefix(KMonoBehaviour __0, Tag __1, ref float __result)
        {
            if (__1 != EmptyElectrobankTag)
            {
                return true;
            }

            __result = EcoPowerBankTracker.CountSpare(__0);
            return false;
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
                if (go.PrefabID() != BionicsMod.FlydoTag)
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

        internal static void Clear()
        {
            AwaitingSpawn.Clear();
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
            if (tag != BionicsMod.FlydoTag)
            {
                return;
            }

            int worldId = __instance.WorldContainer.id;
            int count = 0;
            foreach (RobotAi.Instance robot in Components.LiveRobotsIdentities.Items)
            {
                // A dying Flydo stays registered until its death animation ends.
                if (robot.gameObject.PrefabID() == BionicsMod.FlydoTag &&
                    !robot.HasTag(GameTags.Creatures.Die) &&
                    robot.gameObject.GetMyWorldId() == worldId)
                {
                    count++;
                }
            }

            __result = count;
        }
    }

    // One "Move To" marker can hold items and critters. The game checks the wrangling skill only when
    // it creates the chore for the first target, then the same worker goes on to the rest. A Flydo that
    // delivered an item would go on to wrangle a critter and crash the game on its missing "capture"
    // animation. Ending the chore here makes CancellableMove create a new one with the right checks.
    [HarmonyPatch(typeof(MovePickupableChore.States), "IsDeliveryComplete")]
    internal static class MoveCritterSkillPatch
    {
        private static void Postfix(MovePickupableChore.StatesInstance smi, ref bool __result)
        {
            if (__result)
            {
                return;
            }

            // Same choice of next target as the game makes when the delivery is not complete.
            GameObject marker = smi.sm.deliverypoint.Get(smi);
            GameObject next = smi.sm.pickupablesource.Get(smi);
            if (next == null || Grid.PosToCell(next) == Grid.PosToCell(marker))
            {
                next = marker.GetComponent<CancellableMove>().GetNextTarget();
            }

            if (next == null || !Movable.IsCritterPickupable(next))
            {
                return;
            }

            MinionResume resume = smi.sm.deliverer.Get(smi).GetComponent<MinionResume>();
            __result = resume == null || !resume.HasPerk(Db.Get().SkillPerks.CanWrangleCreatures);
        }
    }

    // Tracks live Eco Power Banks (full and empty) so On-Demand Production can count the spare pool
    // in O(power banks) without scanning all Pickupables or touching WorldInventory/Resources panel.
    internal static class EcoPowerBankTracker
    {
        private static readonly HashSet<Pickupable> Tracked = new HashSet<Pickupable>();

        internal static void Track(Pickupable pickupable)
        {
            if (pickupable == null || !pickupable.isSpawned || pickupable.KPrefabID == null)
            {
                return;
            }

            Tag prefab = pickupable.KPrefabID.PrefabTag;
            if (prefab == BionicsMod.ElectrobankTag || prefab == BionicsMod.EmptyElectrobankTag)
            {
                Tracked.Add(pickupable);
            }
        }

        internal static void Untrack(Pickupable pickupable)
        {
            Tracked.Remove(pickupable);
        }

        internal static void Clear()
        {
            Tracked.Clear();
        }

        internal static float CountSpare(KMonoBehaviour building)
        {
            if (building == null)
            {
                return 0f;
            }

            WorldContainer world = building.GetMyWorld();
            if (world == null)
            {
                return 0f;
            }

            int worldId = world.id;
            float total = 0f;
            foreach (Pickupable bank in Tracked)
            {
                if (bank == null || !bank.isSpawned)
                {
                    continue;
                }

                Storage storage = bank.storage;
                if (IsInstalledBattery(storage))
                {
                    continue;
                }

                int bankWorldId = storage != null ? storage.GetMyWorldId() : bank.GetMyWorldId();
                if (bankWorldId == worldId)
                {
                    total += bank.TotalAmount;
                }
            }

            return total;
        }

        // Excludes internal battery storages on Bionic Duplicants and Flydos, while still counting
        // banks being hauled in carrying storages, charging in Power Bank Chargers, discharging in
        // Dischargers, riding conveyor rails, or sitting in bins / on the floor.
        private static bool IsInstalledBattery(Storage storage)
        {
            if (storage == null)
            {
                return false;
            }

            Tag storageId = storage.storageID;
            return storageId == GameTags.StoragesIds.BionicBatteryStorage ||
                   storageId == GameTags.ChargedPortableBattery;
        }
    }

    [HarmonyPatch(typeof(Pickupable), "OnSpawn")]
    internal static class PickupableOnSpawnPatch
    {
        private static void Postfix(Pickupable __instance)
        {
            EcoPowerBankTracker.Track(__instance);
        }
    }

    [HarmonyPatch(typeof(Pickupable), "OnCleanUp")]
    internal static class PickupableOnCleanUpPatch
    {
        private static void Postfix(Pickupable __instance)
        {
            EcoPowerBankTracker.Untrack(__instance);
        }
    }

    [HarmonyPatch(typeof(Game), "OnDestroy")]
    internal static class GameOnDestroyPatch
    {
        private static void Postfix()
        {
            EcoPowerBankTracker.Clear();
            PowerBankDefaults.Clear();
        }
    }
}
