using HarmonyLib;
using KMod;
using UnityEngine;

namespace BrutalOni.Sweepy
{
    public sealed class SweepyMod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            Debug.Log("[BrutalOni.Sweepy] Loaded (Eggs + Portable Power Banks).");
        }
    }

    // Vanilla SweepStates.TryStore only picks up items with pickupable.absorbable == true
    // (stackable chunks/entities with ElementSplitterComponents or EntitySplitter).
    // Critter eggs and portable power banks are unitMass items (absorbable == false),
    // so we handle them here without calling EntitySplitter.Split.
    [HarmonyPatch(typeof(SweepStates), "TryStore")]
    internal static class SweepStatesTryStorePatch
    {
        private static readonly Tag GarbageElectrobankTag = new Tag(GarbageElectrobankConfig.ID);

        private static void Postfix(GameObject go, SweepStates.Instance smi, ref bool __result)
        {
            if (__result || go == null || smi == null)
            {
                return;
            }

            Storage dustbin = smi.dustbinStorage;
            if (dustbin == null || dustbin.IsFull())
            {
                return;
            }

            Pickupable pickupable = go.GetComponent<Pickupable>();
            if (pickupable == null || pickupable.absorbable)
            {
                return;
            }

            SingleEntityReceptacle receptacle = smi.displayReceptacle;
            if (receptacle != null && pickupable.gameObject == receptacle.Occupant)
            {
                return;
            }

            KPrefabID prefabId = pickupable.KPrefabID;
            if (prefabId == null || !IsExtraSweepable(prefabId))
            {
                return;
            }

            // Don't overfill a partially filled dustbin with a heavy indivisible item
            // (e.g. a 20 kg Empty Eco Power Bank when only 5 kg remains); Sweepy will
            // unload first and pick it up on the next pass.
            PrimaryElement pe = pickupable.PrimaryElement;
            float mass = pe != null ? pe.Mass : 0f;
            if (!dustbin.IsEmpty() && mass > dustbin.RemainingCapacity())
            {
                return;
            }

            dustbin.Store(pickupable.gameObject, false, false, true, false);
            __result = true;
        }

        private static bool IsExtraSweepable(KPrefabID prefabId)
        {
            if (prefabId.HasTag(GameTags.Stored) ||
                prefabId.HasTag(GameTags.Creature) ||
                prefabId.HasTag(GameTags.BaseMinion) ||
                prefabId.HasTag(GameTags.Robot))
            {
                return false;
            }

            return prefabId.HasTag(GameTags.Egg) ||
                   prefabId.HasTag(GameTags.ChargedPortableBattery) ||
                   prefabId.HasTag(GameTags.EmptyPortableBattery) ||
                   prefabId.HasTag(GameTags.DisposablePortableBattery) ||
                   prefabId.PrefabTag == GarbageElectrobankTag;
        }
    }
}
