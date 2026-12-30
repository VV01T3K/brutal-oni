using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace BrutalOni.TurboSpeed
{
    public sealed class TurboSpeedMod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            // base.OnLoad(harmony) already calls harmony.PatchAll(assembly) in ONI's UserMod2.
            TurboConfig.Init();
            base.OnLoad(harmony);
            BrainQuotaPatches.Install(harmony);
            UnityEngine.Debug.Log(
                $"[BrutalOni.TurboSpeed] Loaded. TargetSpeed={TurboConfig.TargetSpeed:F1}x, ScaleBrains={TurboConfig.ScaleBrains}, MaxSubsteps={TurboConfig.MaxSubsteps}");
        }
    }

    internal static class TurboConfig
    {
        // Speed applied when ONI is on Speed 3 (ultraSpeed). Default 3.0f = vanilla unchanged.
        internal static float TargetSpeed = 3.0f;
        internal static bool ScaleBrains = true;
        // Max 0.2s sim chunks per rendered frame when TargetSpeed > 3x (3 = up to 0.6s game-time/frame).
        internal static int MaxSubsteps = 3;

        internal static void Init()
        {
            string envSpeed = Environment.GetEnvironmentVariable("BRUTAL_ONI_TURBO_SPEED");
            if (float.TryParse(envSpeed, NumberStyles.Float, CultureInfo.InvariantCulture, out float spd) && spd >= 1.0f && spd <= 20.0f)
            {
                TargetSpeed = spd;
            }

            string envBrains = Environment.GetEnvironmentVariable("BRUTAL_ONI_SCALE_BRAINS");
            if (envBrains == "0" || string.Equals(envBrains, "false", StringComparison.OrdinalIgnoreCase))
            {
                ScaleBrains = false;
            }

            string envSub = Environment.GetEnvironmentVariable("BRUTAL_ONI_MAX_SUBSTEPS");
            if (int.TryParse(envSub, out int sub) && sub >= 1 && sub <= 8)
            {
                MaxSubsteps = sub;
            }
        }

        internal static void SetSpeedAndApply(float speed)
        {
            TargetSpeed = Mathf.Clamp(speed, 1.0f, 20.0f);
            var screen = SpeedControlScreen.Instance;
            if (screen != null)
            {
                screen.ultraSpeed = TargetSpeed;
                if (!screen.IsPaused && screen.GetSpeed() == 2)
                {
                    Time.timeScale = TargetSpeed;
                }
            }
            UnityEngine.Debug.Log($"[BrutalOni.TurboSpeed] Speed 3 multiplier set to {TargetSpeed:F1}x");
        }
    }

    [HarmonyPatch(typeof(SpeedControlScreen), "OnPrefabInit")]
    internal static class SpeedControlInitPatch
    {
        private static void Postfix(SpeedControlScreen __instance)
        {
            __instance.ultraSpeed = TurboConfig.TargetSpeed;
        }
    }

    [HarmonyPatch(typeof(SpeedControlScreen), "OnChanged")]
    internal static class SpeedControlOnChangedPatch
    {
        private static void Prefix(SpeedControlScreen __instance)
        {
            __instance.ultraSpeed = TurboConfig.TargetSpeed;
        }
    }

    // When Time.timeScale > 3x and Time.deltaTime > 0.2f, Game.SimEveryTick normally drops everything
    // past 0.2f, capping effective speed at 0.2 * FPS and desyncing Time.time from the sim.
    // This runs the remaining dt in safe <=0.2f chunks (up to MaxSubsteps - 1 extra calls)
    // so SimDLL, StateMachineUpdater, and GameClock keep pace with Time.deltaTime.
    // It replaces the call in Game.Update, SimEveryTick's only caller, because Moono's paused-sim
    // tweak turns itself off when a mod patches SimEveryTick.
    [HarmonyPatch(typeof(Game), "Update")]
    internal static class MultiSubstepPatch
    {
        private static readonly MethodInfo SimEveryTick = AccessTools.Method(typeof(Game), "SimEveryTick");
        private static readonly Action<Game, float> CallSimEveryTick =
            AccessTools.MethodDelegate<Action<Game, float>>(SimEveryTick);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            int replaced = 0;
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(SimEveryTick))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(MultiSubstepPatch), nameof(Run));
                    replaced++;
                }
                yield return instruction;
            }
            if (replaced != 1)
                throw new InvalidOperationException($"expected one SimEveryTick call in Game.Update, found {replaced}");
        }

        private static void Run(Game game, float dt)
        {
            CallSimEveryTick(game, dt);
            if (Time.timeScale <= 3.01f || dt <= 0.2001f)
                return;

            float remaining = dt - 0.2f;
            for (int extra = 1; extra < TurboConfig.MaxSubsteps && remaining > 0.001f; extra++)
            {
                float chunk = Math.Min(remaining, 0.2f);
                CallSimEveryTick(game, chunk);
                remaining -= chunk;
            }
        }
    }

    [HarmonyPatch(typeof(Game), "Update")]
    internal static class TurboHotkeyPatch
    {
        private static void Postfix()
        {
            if (!(Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)))
                return;

            if (Input.GetKeyDown(KeyCode.Alpha3)) TurboConfig.SetSpeedAndApply(3.0f);
            else if (Input.GetKeyDown(KeyCode.Alpha4)) TurboConfig.SetSpeedAndApply(4.0f);
            else if (Input.GetKeyDown(KeyCode.Alpha5)) TurboConfig.SetSpeedAndApply(5.0f);
            else if (Input.GetKeyDown(KeyCode.Alpha6)) TurboConfig.SetSpeedAndApply(6.0f);
            else if (Input.GetKeyDown(KeyCode.Alpha8)) TurboConfig.SetSpeedAndApply(8.0f);
            else if (Input.GetKeyDown(KeyCode.Alpha0)) TurboConfig.SetSpeedAndApply(10.0f);
        }
    }

    internal static class BrainQuotaPatches
    {
        internal static void Install(Harmony harmony)
        {
            var postfix = new HarmonyMethod(typeof(BrainQuotaPatches), nameof(ScaleInitialProbeCount));
            foreach (string nested in new[] { "DupeBrainGroup", "CreatureBrainGroup" })
            {
                var t = AccessTools.Inner(typeof(BrainScheduler), nested);
                var m = t != null ? AccessTools.Method(t, "InitialProbeCount") : null;
                if (m != null)
                {
                    harmony.Patch(m, postfix: postfix);
                }
                else
                {
                    UnityEngine.Debug.LogWarning($"[BrutalOni.TurboSpeed] Could not find BrainScheduler+{nested}.InitialProbeCount");
                }
            }
        }

        private static void ScaleInitialProbeCount(BrainScheduler.BrainGroup __instance, ref int __result)
        {
            if (!TurboConfig.ScaleBrains || Time.timeScale <= 3.01f)
                return;

            int scaled = Mathf.CeilToInt(__result * (Time.timeScale / 3.0f));
            int cap = Math.Max(__result, __instance.BrainCount);
            __result = Math.Min(scaled, cap);
        }
    }
}
