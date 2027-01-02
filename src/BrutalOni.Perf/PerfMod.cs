using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace BrutalOni.Perf
{
    public sealed class PerfMod : UserMod2
    {
        internal static Harmony HarmonyInstance;

        public override void OnLoad(Harmony harmony)
        {
            HarmonyInstance = harmony;
            base.OnLoad(harmony);
            AdaptiveBrainBudgetPatch.Install(harmony);
            PropertyTexturesThrottlePatch.Install(harmony);
            bool throttleAnimations = Environment.GetEnvironmentVariable("BRUTAL_ONI_ANIM_THROTTLE") != "0";
            if (throttleAnimations)
                AnimUpdaterThrottlePatch.Install(harmony);
            RequireInputsMirrorPatch.Init();
            UnityEngine.Debug.Log($"[BrutalOni.Perf] Loaded. Room debounce={RoomProberDebouncePatch.Enabled}, animation throttle={throttleAnimations}, RequireInputs shadow={RequireInputsMirrorPatch.ShadowVerify}.");
        }
    }

    // Camera fix (not a perf change): opening or closing the starmap with a pan key held left stale pan state.
    //  - The starmap's KScrollRect sets panLeft/Right/Up/Down on key down and clears them on key up. Closed
    //    (Z) with a key still held, it never sees the up, so the next time it opens it scrolls by itself.
    //  - The colony camera keeps its eased pan (keyPanDelta) while the starmap is up and plays it out on
    //    return: a ~10-cell glide at 10x, measured with Moono's camera trace.
    // Both are cleared whenever the starmap is shown or hidden.
    [HarmonyPatch(typeof(ClusterMapScreen), "OnShow")]
    internal static class StarmapPanResetPatch
    {
        static readonly string[] ScrollFlags = { "panLeft", "panRight", "panUp", "panDown", "zoomInPan", "zoomOutPan" };
        static readonly AccessTools.FieldRef<CameraController, Vector3> KeyPanDelta =
            AccessTools.FieldRefAccess<CameraController, Vector3>("keyPanDelta");

        static void Prefix(ClusterMapScreen __instance)
        {
            try
            {
                if (AccessTools.Field(typeof(ClusterMapScreen), "mapScrollRect")?.GetValue(__instance) is object rect)
                {
                    var type = rect.GetType();
                    foreach (var name in ScrollFlags)
                        if (AccessTools.Field(type, name) is { FieldType: var t } f && t == typeof(bool)) f.SetValue(rect, false);
                    if (AccessTools.Field(type, "keyboardScrollDelta") is { } delta && delta.FieldType.IsValueType)
                        delta.SetValue(rect, Activator.CreateInstance(delta.FieldType));
                }
                if (CameraController.Instance != null) KeyPanDelta(CameraController.Instance) = Vector3.zero;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[BrutalOni.Perf] Starmap pan reset failed: {e.Message}");
            }
        }
    }

    // Stability fix (not a perf change): vanilla Storage.ConsumeAllIgnoringDisease(Tag) and
    // Storage.ConsumeIgnoringDisease(GameObject) lack the Unity null check that Constructable.OnCompleteWork
    // and Storage.ConsumeAndGetDisease already have. If a destroyed GameObject remains in Storage.items,
    // FinishConstruction -> ConsumeAllIgnoringDisease throws NullReferenceException inside GetComponent<PrimaryElement>().
    [HarmonyPatch(typeof(Storage), nameof(Storage.ConsumeAllIgnoringDisease), typeof(Tag))]
    internal static class StorageConsumeAllDestroyedGuardPatch
    {
        private static void Prefix(Storage __instance)
        {
            var items = __instance?.items;
            if (items == null)
                return;

            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (items[i] == null)
                    items.RemoveAt(i);
            }
        }
    }

    [HarmonyPatch(typeof(Storage), nameof(Storage.ConsumeIgnoringDisease), typeof(GameObject))]
    internal static class StorageConsumeItemDestroyedGuardPatch
    {
        private static bool Prefix(Storage __instance, GameObject item_go)
        {
            if (item_go != null)
                return true;

            __instance?.items?.Remove(item_go);
            return false;
        }
    }

    // Stability fix (not a perf change): Visual Fixes and Tweaks (Workshop 3455710156) draws the charger's first stored
    // item after every UpdateMeter without the null check the game's own QueueElectrobank has, so a destroyed power
    // bank left in Storage.items throws NullReferenceException. A prefix runs before its postfix.
    [HarmonyPatch(typeof(ElectrobankCharger.Instance), nameof(ElectrobankCharger.Instance.UpdateMeter))]
    internal static class ChargerDestroyedBankGuardPatch
    {
        private static void Prefix(ElectrobankCharger.Instance __instance)
        {
            var items = __instance.Storage.items;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (items[i] == null)
                    items.RemoveAt(i);
            }
        }
    }

    // Stability fix (not a perf change): the charger picks its bank when charging starts and never checks it again, so
    // a bank that is destroyed meanwhile throws NullReferenceException when the charge completes, and one that was
    // moved is converted wherever it is, destroying it under its new owner. Without its bank, the charger starts over;
    // noBattery queues another bank if one is stored.
    [HarmonyPatch(typeof(ElectrobankCharger.Instance), nameof(ElectrobankCharger.Instance.ChargeInternal))]
    internal static class ChargerLostBankPatch
    {
        private static bool Prefix(ElectrobankCharger.Instance __instance)
        {
            var bank = __instance.targetElectrobank;
            if (bank != null && __instance.Storage.items.Contains(bank))
                return true;

            UnityEngine.Debug.LogWarning($"[BrutalOni.Perf] Power Bank Charger at {Grid.CellToXY(Grid.PosToCell(__instance.gameObject))} lost its power bank while charging ({(bank == null ? "destroyed" : "moved")}); starting over.");
            __instance.DequeueElectrobank();
            __instance.GoTo(__instance.sm.noBattery);
            return false;
        }
    }

    // Stability fix (not a perf change): on load, a stored duplicant found outside any storage is respawned
    // (StoredMinionIdentity.CleanupLimboMinions), which queues the "Changed Outfit" effect. WearableAccessorizer.Update
    // can then run before the new colony's LockerNavigator activates, while the static still points at the previous
    // colony's destroyed one, and throws NullReferenceException. Waiting keeps the effect queued until it exists.
    [HarmonyPatch(typeof(WearableAccessorizer), "Update")]
    internal static class OutfitChangeFxLockerGuardPatch
    {
        private static bool Prefix() => LockerNavigator.Instance != null;
    }

    // Stability fix (not a perf change): a Trailblazer/Rover lander takes its module's material but starts at 293 K,
    // so one made of e.g. solid mercury (melts at 234 K) melted as soon as it left the module, and the duplicant
    // stored inside was lost. The melt is held back until the lander has landed and let its passenger or cargo out.
    // The sim repeats the melt event on every pass, so the lander then melts by itself.
    [HarmonyPatch(typeof(SimTemperatureTransfer), nameof(SimTemperatureTransfer.DoOreMeltTransition))]
    internal static class LanderMeltAfterLandingPatch
    {
        private static readonly Dictionary<int, SimTemperatureTransfer> Instances =
            AccessTools.StaticFieldRefAccess<Dictionary<int, SimTemperatureTransfer>>(
                AccessTools.Field(typeof(SimTemperatureTransfer), "handleInstanceMap"))();

        private static bool Prefix(int sim_handle)
        {
            if (!Instances.TryGetValue(sim_handle, out var transfer) || transfer == null)
                return true;
            if (transfer.gameObject.GetDef<CargoLander.Def>() == null)
                return true;

            var smi = transfer.gameObject.GetSMI<CargoLander.StatesInstance>();
            return smi != null && smi.IsInsideState(smi.sm.grounded.empty);
        }
    }

    // OPT-0007a: At 6x-10x speed, RoomProber.Sim1000ms fires 6-10 times per real second.
    // Debounce dirty cavity refreshes to at most once every 0.5 real seconds when timeScale > 3x
    // (still runs immediately at <=3x so vanilla responsiveness is untouched).
    [HarmonyPatch(typeof(RoomProber), "Sim1000ms")]
    internal static class RoomProberDebouncePatch
    {
        internal static readonly bool Enabled = Environment.GetEnvironmentVariable("BRUTAL_ONI_ROOM_DEBOUNCE") != "0";

        [HarmonyPrepare]
        private static bool Prepare() => Enabled;

        private static long _lastRefreshTicks;
        private static readonly long MinIntervalTicks = (long)(0.5 * Stopwatch.Frequency);

        private static bool Prefix()
        {
            if (Time.timeScale <= 3.01f)
                return true;

            long now = Stopwatch.GetTimestamp();
            if (now - _lastRefreshTicks < MinIntervalTicks)
                return false;

            _lastRefreshTicks = now;
            return true;
        }
    }

    // OPT-0007b: When frames exceed 28ms at high speed (>3x), gently cap non-priority
    // CreatureBrainGroup probe bursts down toward the vanilla 5/frame floor while keeping
    // Duplicant brains and priority brains at full scaled throughput.
    internal static class AdaptiveBrainBudgetPatch
    {
        internal static void Install(Harmony harmony)
        {
            var critterType = AccessTools.Inner(typeof(BrainScheduler), "CreatureBrainGroup");
            var method = critterType != null ? AccessTools.Method(critterType, "InitialProbeCount") : null;
            if (method != null)
            {
                // Run after TurboSpeed's scaling postfix so we can trim bursts on heavy frames
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(AdaptiveBrainBudgetPatch), nameof(TrimCritterBurst)) { priority = Priority.Low });
            }
        }

        private static void TrimCritterBurst(ref int __result)
        {
            if (Time.timeScale <= 3.01f || __result <= 5)
                return;

            float realMs = Time.unscaledDeltaTime * 1000f;
            if (realMs > 32f)
            {
                __result = Math.Max(5, __result / 2);
            }
            else if (realMs > 24f)
            {
                __result = Math.Max(5, (__result * 3) / 4);
            }
        }
    }

    // OPT-0011: At >3x speed, throttle PropertyTextures.UpdateProperty (CPU JobManager fill +
    // Texture2D.LoadRawTextureData + GPU upload) to half-rate (even frames) when the visible
    // camera rect and active overlay are unchanged. Updates immediately on any pan/zoom/overlay
    // change; zero flicker because Texture2D retains the previous frame on the GPU.
    internal static class PropertyTexturesThrottlePatch
    {
        private static int _lastX0 = int.MinValue, _lastY0, _lastX1, _lastY1;
        private static HashedString _lastOverlay;
        private static int _lastDecisionFrame = -1;
        private static bool _skipThisFrame;

        internal static bool SkipThisFrame => _skipThisFrame && _lastDecisionFrame == Time.frameCount;

        internal static void Install(Harmony harmony)
        {
            var method = AccessTools.Method(typeof(PropertyTextures), "UpdateProperty");
            if (method != null)
            {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(PropertyTexturesThrottlePatch), nameof(Prefix)));
            }
        }

        private static bool Prefix(int x0, int y0, int x1, int y1)
        {
            if (Time.timeScale <= 3.01f)
                return true;

            int fc = Time.frameCount;
            if (fc != _lastDecisionFrame)
            {
                _lastDecisionFrame = fc;
                HashedString overlay = OverlayScreen.Instance != null ? OverlayScreen.Instance.mode : OverlayModes.None.ID;
                bool viewChanged = x0 != _lastX0 || y0 != _lastY0 || x1 != _lastX1 || y1 != _lastY1 || overlay != _lastOverlay;
                _lastX0 = x0; _lastY0 = y0; _lastX1 = x1; _lastY1 = y1; _lastOverlay = overlay;
                // Always update on view/overlay change or even frames; skip odd frames when steady.
                _skipThisFrame = !viewChanged && ((fc & 1) == 1);
            }

            return !_skipThisFrame;
        }
    }

    // OPT-0034: Pair TextureLerper.Update() with OPT-0011 PropertyTexturesThrottlePatch.
    // On odd steady frames at >3x when UpdateProperty was already skipped (camera rect & overlay
    // unchanged), return the existing GPU RenderTexture directly instead of running ~12 redundant
    // fullscreen GPU blit passes (saves ~0.4-0.5 ms CPU + ~12 Vulkan render passes on odd frames).
    [HarmonyPatch(typeof(TextureLerper), "Update")]
    internal static class TextureLerperThrottlePatch
    {
        private static readonly AccessTools.FieldRef<TextureLerper, RenderTexture> FDest =
            AccessTools.FieldRefAccess<TextureLerper, RenderTexture>("dest");

        private static bool Prefix(TextureLerper __instance, ref Texture __result)
        {
            if (PropertyTexturesThrottlePatch.SkipThisFrame && !GameUtil.IsCapturingTimeLapse())
            {
                var d = FDest(__instance);
                if (d != null)
                {
                    __result = d;
                    return false;
                }
            }
            return true;
        }
    }

    // OPT-0012a: Debounce UI-only ColonyDiagnosticUtility.Sim1000ms to 1.0 real second at >3x speed.
    [HarmonyPatch(typeof(ColonyDiagnosticUtility), "Sim1000ms")]
    internal static class ColonyDiagnosticDebouncePatch
    {
        private static long _lastTicks;
        private static readonly long MinIntervalTicks = Stopwatch.Frequency; // 1.0s real time

        private static bool Prefix()
        {
            if (Time.timeScale <= 3.01f)
                return true;

            long now = Stopwatch.GetTimestamp();
            if (now - _lastTicks < MinIntervalTicks)
                return false;

            _lastTicks = now;
            return true;
        }
    }

    // OPT-0012b: Enable SustainedLowLatency GC during active gameplay to suppress blocking Gen2
    // hitches on .NET 10 CoreCLR; restore Interactive mode on save/destroy.
    [HarmonyPatch(typeof(Game), "OnSpawn")]
    internal static class GcLatencyStartPatch
    {
        private static void Postfix()
        {
            OffscreenIdleMovePatch.InstallDeferred(PerfMod.HarmonyInstance);
            KAnimStaticLoopOptimizer.BuildIndex();
            try
            {
                if (GCSettings.LatencyMode != GCLatencyMode.SustainedLowLatency)
                    GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Game), "OnDestroy")]
    internal static class GcLatencyStopPatch
    {
        private static void Prefix()
        {
            RequireInputsMirrorPatch.LogAndReset();
            AnimUpdaterThrottlePatch.Reset();
            PickupableSensorBusyThrottlePatch.Reset();
            try
            {
                if (GCSettings.LatencyMode == GCLatencyMode.SustainedLowLatency)
                    GCSettings.LatencyMode = GCLatencyMode.Interactive;
            }
            catch { }
        }
    }

    // OPT-0018: Read-only SoA state-mask mirror + shadow-execution verification oracle for
    // RequireInputs.Sim200ms (#3 heaviest managed bucket: 0.65 ms/frame, 741 buildings).
    // Packs all 9 boolean inputs of CheckRequirements() into an int bitmask stored in a flat
    // L1-cache-friendly array indexed by dense slot; skips redundant ToggleStatusItem / SetFlag /
    // RoomProber work when unchanged. When BRUTAL_ONI_SHADOW_VERIFY=1, runs vanilla on 1/8 steady
    // calls to verify 0% divergence on requirementsMet / previouslyConnected / previouslySatisfied.
    [HarmonyPatch(typeof(RequireInputs), "Sim200ms")]
    internal static class RequireInputsMirrorPatch
    {
        private static readonly AccessTools.FieldRef<RequireInputs, bool> FRequirePower =
            AccessTools.FieldRefAccess<RequireInputs, bool>("requirePower");
        private static readonly AccessTools.FieldRef<RequireInputs, bool> FRequireConduit =
            AccessTools.FieldRefAccess<RequireInputs, bool>("requireConduit");
        private static readonly AccessTools.FieldRef<RequireInputs, bool> FRequirementsMet =
            AccessTools.FieldRefAccess<RequireInputs, bool>("requirementsMet");
        private static readonly AccessTools.FieldRef<RequireInputs, bool> FPrevConnected =
            AccessTools.FieldRefAccess<RequireInputs, bool>("previouslyConnectedOpFlag");
        private static readonly AccessTools.FieldRef<RequireInputs, bool> FPrevSatisfied =
            AccessTools.FieldRefAccess<RequireInputs, bool>("previouslySatisfiedOpFlag");
        private static readonly AccessTools.FieldRef<RequireInputs, BuildingEnabledButton> FButton =
            AccessTools.FieldRefAccess<RequireInputs, BuildingEnabledButton>("button");
        private static readonly AccessTools.FieldRef<RequireInputs, IEnergyConsumer> FEnergy =
            AccessTools.FieldRefAccess<RequireInputs, IEnergyConsumer>("energy");

        internal static bool ShadowVerify;

        // Dense flat-array SoA mirror indexed by assigned slot (keyed by Unity InstanceID).
        private static readonly Dictionary<int, int> _idToSlot = new Dictionary<int, int>(1024);
        private static int[] _lastMask = new int[1024];
        private static byte[] _settled = new byte[1024];
        private static int _nextSlot;

        private static long _totalCalls;
        private static long _skippedCalls;
        private static long _shadowChecked;
        private static long _shadowDivergences;

        internal static void Init()
        {
            ShadowVerify = Environment.GetEnvironmentVariable("BRUTAL_ONI_SHADOW_VERIFY") == "1";
        }

        internal static void LogAndReset()
        {
            if (_totalCalls > 0)
            {
                double pct = 100.0 * _skippedCalls / _totalCalls;
                UnityEngine.Debug.Log($"[BrutalOni.Perf] OPT-0018 RequireInputs mirror: calls={_totalCalls}, skipped={_skippedCalls} ({pct:F1}%), shadowChecked={_shadowChecked}, divergences={_shadowDivergences}");
            }
            _idToSlot.Clear();
            _nextSlot = 0;
            _totalCalls = 0;
            _skippedCalls = 0;
            _shadowChecked = 0;
            _shadowDivergences = 0;
        }

        private static int ComputeInputMask(RequireInputs inst)
        {
            int m = 0;
            if (inst.enabled) m |= 1 << 0;
            bool reqPow = FRequirePower(inst);
            bool reqCond = FRequireConduit(inst);
            if (reqPow) m |= 1 << 1;
            if (reqCond) m |= 1 << 2;
            if (inst.requireConduitHasMass) m |= 1 << 3;
            var btn = FButton(inst);
            if (btn == null || btn.IsEnabled) m |= 1 << 4;
            if (reqPow)
            {
                var en = FEnergy(inst);
                if (en != null)
                {
                    if (en.IsConnected) m |= 1 << 5;
                    if (en.IsPowered) m |= 1 << 6;
                }
            }
            if (reqCond)
            {
                var cc = inst.conduitConsumer;
                if (cc != null)
                {
                    if (cc.IsConnected) m |= 1 << 7;
                    if (cc.IsSatisfied) m |= 1 << 8;
                }
            }
            return m;
        }

        private static int GetOrAddSlot(int instanceId)
        {
            if (_idToSlot.TryGetValue(instanceId, out int slot))
                return slot;
            slot = _nextSlot++;
            if (slot >= _lastMask.Length)
            {
                int newLen = _lastMask.Length * 2;
                Array.Resize(ref _lastMask, newLen);
                Array.Resize(ref _settled, newLen);
            }
            _lastMask[slot] = -1;
            _settled[slot] = 0;
            _idToSlot[instanceId] = slot;
            return slot;
        }

        private struct ShadowState
        {
            public bool Checking;
            public int Slot;
            public bool BeforeMet;
            public bool BeforeConn;
            public bool BeforeSat;
        }

        private static bool Prefix(RequireInputs __instance, out ShadowState __state)
        {
            __state = default;
            _totalCalls++;
            int slot = GetOrAddSlot(__instance.GetInstanceID());
            int mask = ComputeInputMask(__instance);

            if (_settled[slot] >= 2 && _lastMask[slot] == mask)
            {
                // In shadow-verification mode, sample 1 in 8 steady calls against vanilla!
                if (ShadowVerify && ((_totalCalls & 7) == 0))
                {
                    __state = new ShadowState
                    {
                        Checking = true,
                        Slot = slot,
                        BeforeMet = FRequirementsMet(__instance),
                        BeforeConn = FPrevConnected(__instance),
                        BeforeSat = FPrevSatisfied(__instance),
                    };
                    return true;
                }
                _skippedCalls++;
                return false;
            }

            _lastMask[slot] = mask;
            if (_settled[slot] < 2) _settled[slot]++;
            return true;
        }

        private static void Postfix(RequireInputs __instance, ShadowState __state)
        {
            if (!__state.Checking) return;
            _shadowChecked++;
            bool afterMet = FRequirementsMet(__instance);
            bool afterConn = FPrevConnected(__instance);
            bool afterSat = FPrevSatisfied(__instance);
            if (afterMet != __state.BeforeMet || afterConn != __state.BeforeConn || afterSat != __state.BeforeSat)
            {
                _shadowDivergences++;
                _settled[__state.Slot] = 0;
                _lastMask[__state.Slot] = -1;
            }
        }
    }

    // OPT-0019: At >3x speed, half-rate KBatchedAnimUpdater.UpdateRegisteredAnims with exact
    // dt accumulation per controller list (updates on even frames with dt_prev + dt_curr).
    // Preserves exact animation speed while cutting Global.LateUpdate, KAnimBatchManager.UpdateDirty,
    // and ~138/frame Vulkan texture uploads nearly in half. 100% vanilla at <=3x.
    internal static class AnimUpdaterThrottlePatch
    {
        private static readonly Dictionary<object, float> _accDt = new Dictionary<object, float>(8);

        internal static void Reset() => _accDt.Clear();

        internal static void Install(Harmony harmony)
        {
            var method = AccessTools.Method(typeof(KBatchedAnimUpdater), "UpdateRegisteredAnims");
            if (method != null)
            {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(AnimUpdaterThrottlePatch), nameof(Prefix)));
            }
        }

        private static bool Prefix(object list, ref float dt)
        {
            if (list == null)
                return true;

            if (Time.timeScale <= 3.01f)
            {
                if (_accDt.TryGetValue(list, out float rem) && rem > 0f)
                {
                    dt += rem;
                    _accDt[list] = 0f;
                }
                return true;
            }

            if ((Time.frameCount & 1) == 1)
            {
                _accDt.TryGetValue(list, out float cur);
                _accDt[list] = cur + dt;
                return false;
            }

            if (_accDt.TryGetValue(list, out float acc) && acc > 0f)
            {
                dt += acc;
                _accDt[list] = 0f;
            }
            return true;
        }
    }

    // OPT-0020a (ported from FastTrack, MIT): Cancel SafeCellQuery BFS as soon as a cell
    // meets all SafeFlags criteria at <= current cost, instead of scanning the entire NavGrid.
    [HarmonyPatch(typeof(SafeCellQuery), nameof(SafeCellQuery.IsMatch), typeof(int), typeof(int), typeof(int))]
    internal static class SafeCellQueryEarlyExitPatch
    {
        private const SafeCellQuery.SafeFlags MaxFlags =
            (SafeCellQuery.SafeFlags)(((int)SafeCellQuery.SafeFlags.IsNotLiquid * 2) - 1);
        private static readonly AccessTools.FieldRef<SafeCellQuery, int> FTargetCost =
            AccessTools.FieldRefAccess<SafeCellQuery, int>("targetCost");

        private static void Postfix(SafeCellQuery __instance, ref bool __result, int cost)
        {
            if (cost >= FTargetCost(__instance) && __instance.targetCellFlags >= MaxFlags)
                __result = true;
        }
    }

    // OPT-0020b (ported from FastTrack, MIT): Replace ColonyAchievementTracker.RenderEveryTick's
    // O(N) dictionary-by-index linear scan with O(1) indexed Db resource lookup.
    [HarmonyPatch(typeof(ColonyAchievementTracker), "RenderEveryTick")]
    internal static class AchievementTrackerO1Patch
    {
        private static readonly AccessTools.FieldRef<ColonyAchievementTracker, int> FUpdating =
            AccessTools.FieldRefAccess<ColonyAchievementTracker, int>("updatingAchievement");
        private static readonly AccessTools.FieldRef<ColonyAchievementTracker, List<string>> FCompleted =
            AccessTools.FieldRefAccess<ColonyAchievementTracker, List<string>>("completedAchievementsToDisplay");
        private static readonly Action<string> MUnlockPlatform =
            AccessTools.MethodDelegate<Action<string>>(AccessTools.Method(typeof(ColonyAchievementTracker), "UnlockPlatformAchievement"));
        private static readonly Action<ColonyAchievementTracker, string, GameObject> MTriggerCompleted =
            AccessTools.MethodDelegate<Action<ColonyAchievementTracker, string, GameObject>>(AccessTools.Method(typeof(ColonyAchievementTracker), "TriggerNewAchievementCompleted"));

        private static bool Prefix(ColonyAchievementTracker __instance)
        {
            var db = Db.Get();
            if (db == null || db.ColonyAchievements == null)
                return true;
            var all = db.ColonyAchievements.resources;
            var achievements = __instance.achievements;
            if (all == null || all.Count == 0 || achievements == null || achievements.Count == 0)
                return false;

            int idx = FUpdating(__instance);
            if (idx < 0 || idx >= all.Count)
                idx = 0;
            string key = all[idx].Id;
            FUpdating(__instance) = idx + 1;

            if (achievements.TryGetValue(key, out var status) && !status.success && !status.failed)
            {
                status.UpdateAchievement();
                if (status.success && !status.failed)
                {
                    MUnlockPlatform?.Invoke(key);
                    FCompleted(__instance)?.Add(key);
                    MTriggerCompleted?.Invoke(__instance, key, null);
                    RetireColonyUtility.SaveColonySummaryData();
                }
            }
            return false;
        }
    }

    // OPT-0020c (ported from FastTrack, MIT): Throttle random idle wandering of OFF-SCREEN
    // critters (90% skip when outside visible camera area; 100% normal on-screen or for real
    // chores like eating/laying eggs). Patched lazily in Game.OnSpawn to avoid IdleStates .cctor.
    internal static class OffscreenIdleMovePatch
    {
        private static bool _installed;

        internal static void InstallDeferred(Harmony harmony)
        {
            if (_installed || harmony == null) return;
            _installed = true;
            try
            {
                var ground = AccessTools.Method(typeof(IdleStates), "MoveToNewCell");
                if (ground != null)
                    harmony.Patch(ground, prefix: new HarmonyMethod(typeof(OffscreenIdleMovePatch), nameof(GroundPrefix)));
                var air = AccessTools.Method(typeof(BuzzStates), "MoveToNewCell");
                if (air != null)
                    harmony.Patch(air, prefix: new HarmonyMethod(typeof(OffscreenIdleMovePatch), nameof(AirPrefix)));
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[BrutalOni.Perf] OffscreenIdleMovePatch skipped: {ex.Message}");
            }
        }

        private static readonly AccessTools.FieldRef<IdleStates, IdleStates.State> FIdleLoop =
            AccessTools.FieldRefAccess<IdleStates, IdleStates.State>("loop");

        private static bool GroundPrefix(IdleStates.Instance smi)
        {
            if (Time.timeScale <= 3.01f)
                return true;
            if (!GridVisibleArea.GetVisibleArea().Contains(Grid.PosToCell(smi)) &&
                UnityEngine.Random.Range(0, 10) != 0)
            {
                smi.GoTo(FIdleLoop(smi.sm));
                return false;
            }
            return true;
        }

        private static bool AirPrefix(BuzzStates.Instance smi)
        {
            if (Time.timeScale <= 3.01f)
                return true;
            if (!GridVisibleArea.GetVisibleArea().Contains(Grid.PosToCell(smi)) &&
                UnityEngine.Random.Range(0, 10) != 0)
            {
                smi.GoTo(smi.sm.idle);
                return false;
            }
            return true;
        }
    }

    // OPT-0022a (ported from FastTrack, MIT): Avoid unconditionally dirtying/re-registering
    // synchronized KAnim controllers (rockets, dupe overlays, etc.) when Offset/Pivot/Rotation/Flip
    // have not changed.
    [HarmonyPatch(typeof(KAnimSynchronizedController), "Dirty")]
    internal static class KAnimSyncDirtyPatch
    {
        private static readonly AccessTools.FieldRef<KAnimSynchronizedController, KAnimControllerBase> FSync =
            AccessTools.FieldRefAccess<KAnimSynchronizedController, KAnimControllerBase>("synchronizedController");
        private static readonly AccessTools.FieldRef<KAnimSynchronizedController, KAnimControllerBase> FBase =
            AccessTools.FieldRefAccess<KAnimSynchronizedController, KAnimControllerBase>("controller");

        private static bool Prefix(KAnimSynchronizedController __instance)
        {
            var sync = FSync(__instance);
            var ctrl = FBase(__instance);
            if (sync != null && ctrl != null)
            {
                if (sync.Offset != ctrl.Offset) sync.Offset = ctrl.Offset;
                if (sync.Pivot != ctrl.Pivot) sync.Pivot = ctrl.Pivot;
                if (!Mathf.Approximately(sync.Rotation, ctrl.Rotation)) sync.Rotation = ctrl.Rotation;
                if (sync.FlipX != ctrl.FlipX) sync.FlipX = ctrl.FlipX;
                if (sync.FlipY != ctrl.FlipY) sync.FlipY = ctrl.FlipY;
            }
            return false;
        }
    }

    // OPT-0022b (ported from FastTrack KAnimLoopOptimizer, MIT): Index static "idle" animations
    // whose frames are visually identical and switch PlayMode.Loop -> PlayMode.Once when no other
    // anims are queued, eliminating needless per-frame KAnim updates & Vulkan uploads at ALL speeds.
    internal static class KAnimStaticLoopOptimizer
    {
        private const int LongThreshold = 30;
        private static readonly Dictionary<HashedString, KAnim.Anim> StaticAnims = new Dictionary<HashedString, KAnim.Anim>(256);
        private static bool _indexed;

        internal static void BuildIndex()
        {
            if (_indexed) return;
            _indexed = true;
            try
            {
                var mgr = KAnimBatchManager.Instance();
                if (mgr == null || Assets.Anims == null) return;
                StaticAnims.Clear();
                foreach (var file in Assets.Anims)
                {
                    var data = file != null ? file.GetData() : null;
                    if (data == null || data.build == null) continue;
                    var bgd = mgr.GetBatchGroupData(data.build.batchTag);
                    if (bgd == null) continue;
                    bool hasFg = false;
                    var symbols = data.build.symbols;
                    if (symbols != null)
                    {
                        for (int s = 0; s < symbols.Length; s++)
                        {
                            if ((symbols[s].flags & (int)KAnim.SymbolFlags.FG) != 0) { hasFg = true; break; }
                        }
                    }
                    if (hasFg) continue;

                    int n = data.animCount;
                    for (int i = 0; i < n; i++)
                    {
                        var anim = data.GetAnim(i);
                        if (anim == null || anim.numFrames >= LongThreshold) continue;
                        bool trivial = true;
                        if (anim.numFrames > 1)
                        {
                            int start = anim.firstFrameIdx;
                            int end = start + anim.numFrames;
                            if (!bgd.TryGetFrame(start, out var first)) { trivial = false; }
                            else
                            {
                                for (int j = start + 1; j < end && trivial; j++)
                                {
                                    if (!bgd.TryGetFrame(j, out var next) || !FramesEqual(bgd, ref first, ref next))
                                        trivial = false;
                                }
                            }
                        }
                        if (trivial && !StaticAnims.ContainsKey(anim.id))
                            StaticAnims[anim.id] = anim;
                    }
                }
                UnityEngine.Debug.Log($"[BrutalOni.Perf] OPT-0022b KAnimStaticLoopOptimizer indexed {StaticAnims.Count} static idle animations.");
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[BrutalOni.Perf] KAnimStaticLoopOptimizer failed: {ex.Message}");
            }
        }

        private static bool FramesEqual(KBatchGroupData bgd, ref KAnim.Anim.Frame a, ref KAnim.Anim.Frame b)
        {
            int ne = a.numElements;
            if (ne != b.numElements) return false;
            int sa = a.firstElementIdx, sb = b.firstElementIdx;
            if (sa == sb) return true;
            for (int i = 0; i < ne; i++)
            {
                var ea = bgd.GetFrameElement(sa + i);
                var eb = bgd.GetFrameElement(sb + i);
                if (ea.symbol != eb.symbol || ea.frame != eb.frame ||
                    !Mathf.Approximately(ea.multAlpha, eb.multAlpha) || ea.transform != eb.transform)
                    return false;
            }
            return true;
        }

        internal static bool IsStatic(KAnim.Anim anim) =>
            anim != null && StaticAnims.TryGetValue(anim.id, out var found) && found == anim;
    }

    [HarmonyPatch(typeof(KAnimControllerBase), "StartQueuedAnim")]
    internal static class KAnimStartQueuedAnimPatch
    {
        private static readonly AccessTools.FieldRef<KAnimControllerBase, KAnim.PlayMode> FMode =
            AccessTools.FieldRefAccess<KAnimControllerBase, KAnim.PlayMode>("mode");

        private static void Postfix(KAnimControllerBase __instance)
        {
            if (FMode(__instance) == KAnim.PlayMode.Loop &&
                __instance.GetCurrentAnim() is KAnim.Anim anim &&
                KAnimStaticLoopOptimizer.IsStatic(anim))
            {
                FMode(__instance) = KAnim.PlayMode.Once;
            }
        }
    }

    // OPT-0025c: Throttle PickupableSensor.Update() to every 2nd brain tick at >3x speed ONLY
    // when the Duplicant is already executing a non-idle chore. Idle/free Duplicants and <=3x
    // stay 100% vanilla every tick; busy Duplicants retain vanilla 3x real-time interrupt latency
    // because TurboSpeed scales DupeBrainGroup.InitialProbeCount proportionally above 3x.
    [HarmonyPatch(typeof(PickupableSensor), "Update")]
    internal static class PickupableSensorBusyThrottlePatch
    {
        private static readonly AccessTools.FieldRef<PickupableSensor, WorkerBase> FWorker =
            AccessTools.FieldRefAccess<PickupableSensor, WorkerBase>("worker");
        private static readonly HashSet<int> _skipNext = new HashSet<int>(64);

        internal static void Reset() => _skipNext.Clear();

        private static bool Prefix(PickupableSensor __instance)
        {
            if (Time.timeScale <= 3.01f)
                return true;
            var worker = FWorker(__instance);
            if (worker == null)
                return true;
            var driver = worker.GetComponent<ChoreDriver>();
            if (driver == null)
                return true;
            var chore = driver.GetCurrentChore();
            if (chore == null || chore is IdleChore)
                return true;

            int id = worker.GetInstanceID();
            if (_skipNext.Remove(id))
                return false;
            _skipNext.Add(id);
            return true;
        }
    }
}
