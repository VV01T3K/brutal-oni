using System;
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
            UnityEngine.Debug.Log("[BrutalOni.Perf] Loaded (RoomProber + ColonyDiagnostic debounce, adaptive critter brain pacing, PropertyTextures half-rate >3x, SustainedLowLatency GC).");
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
            try
            {
                if (GCSettings.LatencyMode == GCLatencyMode.SustainedLowLatency)
                    GCSettings.LatencyMode = GCLatencyMode.Interactive;
            }
            catch { }
        }
    }
}
