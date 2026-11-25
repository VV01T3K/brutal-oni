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
        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            AdaptiveBrainBudgetPatch.Install(harmony);
            PropertyTexturesThrottlePatch.Install(harmony);
            AnimUpdaterThrottlePatch.Install(harmony);
            RequireInputsMirrorPatch.Init();
            UnityEngine.Debug.Log($"[BrutalOni.Perf] Loaded (RoomProber + ColonyDiagnostic debounce, adaptive critter brain pacing, PropertyTextures + KAnim half-rate >3x, SustainedLowLatency GC, RequireInputs SoA mirror [shadow={RequireInputsMirrorPatch.ShadowVerify}]).");
        }
    }

    // OPT-0007a: At 6x-10x speed, RoomProber.Sim1000ms fires 6-10 times per real second.
    // Debounce dirty cavity refreshes to at most once every 0.5 real seconds when timeScale > 3x
    // (still runs immediately at <=3x so vanilla responsiveness is untouched).
    [HarmonyPatch(typeof(RoomProber), "Sim1000ms")]
    internal static class RoomProberDebouncePatch
    {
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
}
