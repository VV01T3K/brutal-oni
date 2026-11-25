using System;
using System.Diagnostics;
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
            UnityEngine.Debug.Log("[BrutalOni.Perf] Loaded (RoomProber debounce + adaptive critter brain pacing).");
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
}
