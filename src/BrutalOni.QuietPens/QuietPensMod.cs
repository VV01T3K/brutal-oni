using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KMod;
using KSerialization;
using UnityEngine;

namespace BrutalOni.QuietPens
{
    public sealed class QuietPensMod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            Debug.Log("[BrutalOni.QuietPens] Loaded.");
        }
    }

    /// <summary>The button on a Critter Pick-Up. Off until the player turns it on; saved with the building.</summary>
    [SerializationConfig(MemberSerialization.OptIn)]
    public sealed class QuietPen : KMonoBehaviour
    {
        internal static readonly List<QuietPen> All = new List<QuietPen>();

        private static readonly System.Action<object, object> OnRefreshUserMenuDelegate =
            (pen, data) => ((QuietPen)pen).AddMenuButton();
        private static readonly System.Action<object, object> OnCopySettingsDelegate =
            (pen, data) => ((QuietPen)pen).CopyFrom(data);

        [Serialize]
        private bool _quiet;

        internal CavityInfo QuietRoom =>
            _quiet ? Game.Instance.roomProber.GetCavityForCell(Grid.PosToCell(this)) : null;

        protected override void OnSpawn()
        {
            base.OnSpawn();
            All.Add(this);
            Subscribe((int)GameHashes.RefreshUserMenu, OnRefreshUserMenuDelegate, this);
            Subscribe((int)GameHashes.CopySettings, OnCopySettingsDelegate, this);
        }

        protected override void OnCleanUp()
        {
            All.Remove(this);
            base.OnCleanUp();
        }

        private void AddMenuButton()
        {
            KIconButtonMenu.ButtonInfo button = _quiet
                ? new KIconButtonMenu.ButtonInfo("action_building_disabled", "Show Starvation Alerts",
                    Toggle, tooltipText: "Show starvation alerts for critters in this room again")
                : new KIconButtonMenu.ButtonInfo("action_building_disabled", "Hide Starvation Alerts",
                    Toggle, tooltipText: "Hide starvation alerts for critters in this room. They still starve, age and die as usual");
            Game.Instance.userMenu.AddButton(gameObject, button, UserMenu.AUTODISINFECT_PRIORITY);
        }

        private void Toggle()
        {
            _quiet = !_quiet;
            StarvationAlerts.Instance.Refresh();
        }

        private void CopyFrom(object data)
        {
            if (data is GameObject source && source.TryGetComponent(out QuietPen other))
            {
                _quiet = other._quiet;
                StarvationAlerts.Instance.Refresh();
            }
        }
    }

    /// <summary>
    /// Holds every starvation alert the game raises and shows only those outside quiet rooms. It looks
    /// again every 4 game seconds because critters move and rooms change while the alert exists.
    /// </summary>
    public sealed class StarvationAlerts : KMonoBehaviour, ISim4000ms
    {
        internal static StarvationAlerts Instance { get; private set; }

        private readonly Dictionary<Notification, Notifier> _alerts = new Dictionary<Notification, Notifier>();
        private readonly HashSet<CavityInfo> _quietRooms = new HashSet<CavityInfo>();
        private bool _showing;

        protected override void OnPrefabInit()
        {
            base.OnPrefabInit();
            Instance = this;
        }

        protected override void OnCleanUp()
        {
            Instance = null;
            base.OnCleanUp();
        }

        public void Sim4000ms(float dt) => Refresh();

        /// <summary>Takes over an alert the game wants to show. False when it isn't a starvation alert.</summary>
        internal bool Hold(Notifier notifier, Notification alert)
        {
            if (_showing || alert == null || alert.titleText != STRINGS.CREATURES.STATUSITEMS.STARVING.NOTIFICATION_NAME)
            {
                return false;
            }
            _alerts[alert] = notifier;
            return true;
        }

        internal void Drop(Notification alert)
        {
            if (!_showing && alert != null)
            {
                _alerts.Remove(alert);
            }
        }

        /// <summary>A critter that dies or is taken away can go without its alert being removed first.</summary>
        internal void Forget(Notifier notifier)
        {
            foreach (Notification alert in _alerts.Where(entry => entry.Value == notifier).Select(entry => entry.Key).ToList())
            {
                _alerts.Remove(alert);
            }
        }

        internal void Refresh()
        {
            _quietRooms.Clear();
            foreach (QuietPen pen in QuietPen.All)
            {
                CavityInfo room = pen.QuietRoom;
                if (room != null)
                {
                    _quietRooms.Add(room);
                }
            }

            _showing = true;
            try
            {
                foreach (KeyValuePair<Notification, Notifier> entry in _alerts)
                {
                    CavityInfo room = Game.Instance.roomProber.GetCavityForCell(Grid.PosToCell(entry.Value));
                    bool quiet = room != null && _quietRooms.Contains(room);
                    bool shown = entry.Key.Notifier != null;
                    if (quiet && shown)
                    {
                        entry.Value.Remove(entry.Key);
                    }
                    else if (!quiet && !shown)
                    {
                        entry.Value.Add(entry.Key);
                    }
                }
            }
            finally
            {
                _showing = false;
            }
        }
    }

    [HarmonyPatch(typeof(Game), "OnPrefabInit")]
    internal static class GameInitPatch
    {
        private static void Postfix(Game __instance) => __instance.gameObject.AddOrGet<StarvationAlerts>();
    }

    [HarmonyPatch(typeof(CritterPickUpConfig), nameof(CritterPickUpConfig.DoPostConfigureComplete))]
    internal static class CritterPickUpPatch
    {
        private static void Postfix(GameObject go) => go.AddOrGet<QuietPen>();
    }

    // There is no StarvationAlerts in the main menu, nor while a colony is being unloaded.
    [HarmonyPatch(typeof(Notifier), nameof(Notifier.Add))]
    internal static class NotifierAddPatch
    {
        private static bool Prefix(Notifier __instance, Notification notification) =>
            StarvationAlerts.Instance == null || !StarvationAlerts.Instance.Hold(__instance, notification);
    }

    [HarmonyPatch(typeof(Notifier), nameof(Notifier.Remove))]
    internal static class NotifierRemovePatch
    {
        private static void Prefix(Notification notification) => StarvationAlerts.Instance?.Drop(notification);
    }

    [HarmonyPatch(typeof(Notifier), "OnCleanUp")]
    internal static class NotifierCleanUpPatch
    {
        private static void Prefix(Notifier __instance) => StarvationAlerts.Instance?.Forget(__instance);
    }
}
