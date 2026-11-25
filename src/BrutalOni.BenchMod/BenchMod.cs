using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace BrutalOni.BenchMod
{
    public sealed class BenchMod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            BenchState.Init();
            harmony.PatchAll();
            UnityEngine.Debug.Log($"[BrutalOni.BenchMod] Loaded on {BenchState.RuntimeName}; output -> {BenchState.OutputPath}");
        }
    }

    internal static class BenchState
    {
        internal static string RuntimeName = "unknown";
        internal static string OutputPath = "";
        internal static string AutoLoadPath;
        internal static int AutoSpeed = -1; // 0=1x, 1=2x, 2=3x
        internal static double IntervalSec = 5.0;
        internal static double WarmupSec = 5.0;
        internal static double DurationSec = 0.0; // 0 = run forever
        internal static bool AutoQuit;

        internal static bool AutoLoadTriggered;
        internal static bool AutoSpeedApplied;

        private static long _sessionStartTicks;
        private static long _windowStartTicks;
        private static long _lastFrameTicks;
        private static bool _warmupDone;

        private static int _frames;
        private static int _pausedFrames;
        private static int _cappedFrames;
        private static int _simSteps;
        private static double _askedGameSec;
        private static double _givenGameSec;
        private static float _windowStartGameTime = -1f;

        private static long _simEveryTickTicks;
        private static long _unsafeSim200Ticks;
        private static long _stepTheSimTicks;
        private static long _brainsTicks;
        private static int _brainsCalls;

        private static readonly List<double> _frameMs = new List<double>(1024);

        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;
        private static readonly double TicksToSec = 1.0 / Stopwatch.Frequency;

        internal static void Init()
        {
            string fw = RuntimeInformation.FrameworkDescription ?? "unknown";
            RuntimeName = fw.IndexOf(".NET Framework", StringComparison.OrdinalIgnoreCase) >= 0
                          || fw.IndexOf("Mono", StringComparison.OrdinalIgnoreCase) >= 0
                ? "unity-mono"
                : "moono-coreclr";

            string envOut = Environment.GetEnvironmentVariable("BRUTAL_ONI_BENCH_OUT");
            OutputPath = !string.IsNullOrWhiteSpace(envOut)
                ? envOut
                : Path.Combine(Application.persistentDataPath, "brutal-oni-bench.jsonl");

            AutoLoadPath = Environment.GetEnvironmentVariable("BRUTAL_ONI_AUTO_LOAD");
            if (int.TryParse(Environment.GetEnvironmentVariable("BRUTAL_ONI_AUTO_SPEED"), out int spd))
                AutoSpeed = spd;
            if (double.TryParse(Environment.GetEnvironmentVariable("BRUTAL_ONI_BENCH_INTERVAL_SEC"), NumberStyles.Float, CultureInfo.InvariantCulture, out double iv) && iv > 0.2)
                IntervalSec = iv;
            if (double.TryParse(Environment.GetEnvironmentVariable("BRUTAL_ONI_BENCH_WARMUP_SEC"), NumberStyles.Float, CultureInfo.InvariantCulture, out double wu) && wu >= 0)
                WarmupSec = wu;
            if (double.TryParse(Environment.GetEnvironmentVariable("BRUTAL_ONI_BENCH_DURATION_SEC"), NumberStyles.Float, CultureInfo.InvariantCulture, out double dur) && dur > 0)
                DurationSec = dur;
            AutoQuit = Environment.GetEnvironmentVariable("BRUTAL_ONI_AUTO_QUIT") == "1";

            ResetAll();
        }

        internal static void ResetAll()
        {
            long now = Stopwatch.GetTimestamp();
            _sessionStartTicks = now;
            _windowStartTicks = now;
            _lastFrameTicks = now;
            _warmupDone = WarmupSec <= 0;
            AutoSpeedApplied = false;
            ResetWindow(now);
        }

        private static void ResetWindow(long now)
        {
            _windowStartTicks = now;
            _frames = 0;
            _pausedFrames = 0;
            _cappedFrames = 0;
            _simSteps = 0;
            _askedGameSec = 0;
            _givenGameSec = 0;
            _windowStartGameTime = GameClock.Instance != null ? GameClock.Instance.GetTime() : -1f;
            _simEveryTickTicks = 0;
            _unsafeSim200Ticks = 0;
            _stepTheSimTicks = 0;
            _brainsTicks = 0;
            _brainsCalls = 0;
            _frameMs.Clear();
        }

        internal static void RecordSimEveryTick(float dt, long elapsedTicks)
        {
            long now = Stopwatch.GetTimestamp();

            if (AutoSpeed >= 0 && SpeedControlScreen.Instance != null)
            {
                if (!AutoSpeedApplied)
                {
                    SpeedControlScreen.Instance.SetSpeed(AutoSpeed);
                    AutoSpeedApplied = true;
                }
                if (SpeedControlScreen.Instance.IsPaused)
                {
                    // ONI uses a ref-counted pause stack; pop once per tick until actually running.
                    SpeedControlScreen.Instance.Unpause(false);
                    _sessionStartTicks = now;
                    _windowStartTicks = now;
                    _lastFrameTicks = now;
                    _warmupDone = WarmupSec <= 0;
                    ResetWindow(now);
                    return;
                }
            }

            if (!_warmupDone)
            {
                if ((now - _sessionStartTicks) * TicksToSec >= WarmupSec)
                {
                    _warmupDone = true;
                    _sessionStartTicks = now;
                    _lastFrameTicks = now;
                    ResetWindow(now);
                }
                return;
            }

            double frameMs = (now - _lastFrameTicks) * TicksToMs;
            _lastFrameTicks = now;
            if (frameMs > 0 && frameMs < 60000)
                _frameMs.Add(frameMs);

            _frames++;
            if (dt <= 0f) _pausedFrames++;
            if (dt > 0.2f) _cappedFrames++;
            if (dt > 0f)
            {
                _askedGameSec += dt;
                _givenGameSec += Math.Min(dt, 0.2f);
            }
            _simEveryTickTicks += elapsedTicks;

            double windowSec = (now - _windowStartTicks) * TicksToSec;
            if (windowSec >= IntervalSec)
            {
                FlushWindow(now, windowSec);
                ResetWindow(now);
            }

            if (DurationSec > 0 && (now - _sessionStartTicks) * TicksToSec >= DurationSec)
            {
                if (_frames > 0)
                {
                    double rem = (now - _windowStartTicks) * TicksToSec;
                    if (rem > 0.1) FlushWindow(now, rem);
                }
                if (AutoQuit)
                {
                    UnityEngine.Debug.Log("[BrutalOni.BenchMod] Benchmark duration reached; quitting.");
                    Application.Quit();
                }
                DurationSec = 0;
            }
        }

        internal static void RecordUnsafeSim200(float dt, long elapsedTicks)
        {
            if (!_warmupDone) return;
            if (dt > 0f) _simSteps++;
            _unsafeSim200Ticks += elapsedTicks;
        }

        internal static void RecordStepTheSim(long elapsedTicks)
        {
            if (!_warmupDone) return;
            _stepTheSimTicks += elapsedTicks;
        }

        internal static void RecordBrains(long elapsedTicks)
        {
            if (!_warmupDone) return;
            _brainsTicks += elapsedTicks;
            _brainsCalls++;
        }

        private static double Percentile(List<double> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            int idx = (int)Math.Floor(p * (sorted.Count - 1));
            if (idx < 0) idx = 0;
            if (idx >= sorted.Count) idx = sorted.Count - 1;
            return sorted[idx];
        }

        private static void FlushWindow(long now, double wallSec)
        {
            if (_frames <= 0 || wallSec <= 0) return;

            _frameMs.Sort();
            double fps = _frames / wallSec;
            int cycle = GameClock.Instance != null ? GameClock.Instance.GetCycle() : -1;
            float gameTime = GameClock.Instance != null ? GameClock.Instance.GetTime() : 0f;
            double clockDelta = (_windowStartGameTime >= 0f && gameTime >= _windowStartGameTime)
                ? (gameTime - _windowStartGameTime)
                : _givenGameSec;
            double effSpeed = clockDelta / wallSec;
            double simStepsPerSec = _simSteps / wallSec;

            double avgFrameMs = (wallSec * 1000.0) / _frames;
            double p50 = Percentile(_frameMs, 0.50);
            double p95 = Percentile(_frameMs, 0.95);
            double p99 = Percentile(_frameMs, 0.99);

            double simEveryTickMs = (_simEveryTickTicks * TicksToMs) / _frames;
            double unsafeSimMs = _simSteps > 0 ? (_unsafeSim200Ticks * TicksToMs) / _simSteps : 0.0;
            double stepTheSimMs = _simSteps > 0 ? (_stepTheSimTicks * TicksToMs) / _simSteps : 0.0;
            double brainsMs = _brainsCalls > 0 ? (_brainsTicks * TicksToMs) / _brainsCalls : 0.0;

            int speedSetting = SpeedControlScreen.Instance != null ? SpeedControlScreen.Instance.GetSpeed() + 1 : 0;
            bool paused = SpeedControlScreen.Instance != null && SpeedControlScreen.Instance.IsPaused;

            string line = string.Format(
                CultureInfo.InvariantCulture,
                "{{\"ts\":\"{0}\",\"runtime\":\"{1}\",\"cycle\":{2},\"game_time_s\":{3:F2},\"speed_setting\":{4},\"paused\":{5},\"wall_s\":{6:F3},\"frames\":{7},\"fps\":{8:F2},\"clock_delta_s\":{9:F3},\"effective_speed_x\":{10:F3},\"capped_frames\":{11},\"sim_steps\":{12},\"sim_steps_per_real_s\":{13:F2},\"frame_ms_avg\":{14:F2},\"frame_ms_p50\":{15:F2},\"frame_ms_p95\":{16:F2},\"frame_ms_p99\":{17:F2},\"sim_every_tick_ms_avg\":{18:F2},\"unsafe_sim_200ms_avg\":{19:F2},\"step_the_sim_ms_avg\":{20:F2},\"brains_ms_avg\":{21:F2}}}",
                System.DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                RuntimeName,
                cycle,
                gameTime,
                speedSetting,
                paused ? "true" : "false",
                wallSec,
                _frames,
                fps,
                clockDelta,
                effSpeed,
                _cappedFrames,
                _simSteps,
                simStepsPerSec,
                avgFrameMs,
                p50,
                p95,
                p99,
                simEveryTickMs,
                unsafeSimMs,
                stepTheSimMs,
                brainsMs
            );

            try
            {
                string dir = Path.GetDirectoryName(OutputPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(OutputPath, line + "\n", Encoding.UTF8);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[BrutalOni.BenchMod] Failed to write stats: {ex.Message}");
            }

            UnityEngine.Debug.Log($"[BrutalOni.BenchMod] {line}");
        }
    }

    [HarmonyPatch(typeof(MainMenu), "OnSpawn")]
    internal static class MainMenuAutoLoadPatch
    {
        private static void Postfix()
        {
            if (BenchState.AutoLoadTriggered || string.IsNullOrWhiteSpace(BenchState.AutoLoadPath))
                return;
            if (!File.Exists(BenchState.AutoLoadPath))
            {
                UnityEngine.Debug.LogWarning($"[BrutalOni.BenchMod] Auto-load save not found: {BenchState.AutoLoadPath}");
                return;
            }
            BenchState.AutoLoadTriggered = true;
            UnityEngine.Debug.Log($"[BrutalOni.BenchMod] Auto-loading save: {BenchState.AutoLoadPath}");
            SaveLoader.SetActiveSaveFilePath(BenchState.AutoLoadPath);
            LoadingOverlay.Load(() => App.LoadScene("backend"));
        }
    }

    [HarmonyPatch(typeof(Game), "OnSpawn")]
    internal static class GameOnSpawnPatch
    {
        private static void Postfix() => BenchState.ResetAll();
    }

    [HarmonyPatch(typeof(Game), "SimEveryTick")]
    internal static class GameSimEveryTickPatch
    {
        private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();
        private static void Postfix(float dt, long __state) =>
            BenchState.RecordSimEveryTick(dt, Stopwatch.GetTimestamp() - __state);
    }

    [HarmonyPatch(typeof(Game), "UnsafeSim200ms")]
    internal static class GameUnsafeSim200Patch
    {
        private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();
        private static void Postfix(float dt, long __state) =>
            BenchState.RecordUnsafeSim200(dt, Stopwatch.GetTimestamp() - __state);
    }

    [HarmonyPatch(typeof(Game), "StepTheSim")]
    internal static class GameStepTheSimPatch
    {
        private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();
        private static void Postfix(long __state) =>
            BenchState.RecordStepTheSim(Stopwatch.GetTimestamp() - __state);
    }

    [HarmonyPatch(typeof(BrainScheduler), "RenderEveryTick")]
    internal static class BrainSchedulerPatch
    {
        private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();
        private static void Postfix(long __state) =>
            BenchState.RecordBrains(Stopwatch.GetTimestamp() - __state);
    }
}
