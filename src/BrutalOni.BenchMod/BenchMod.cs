using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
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
            // base.OnLoad(harmony) already calls harmony.PatchAll(assembly) in ONI's UserMod2.
            BenchState.Init();
            base.OnLoad(harmony);
            if (BenchState.HotspotsEnabled)
                LateUpdateHotspotPatch.Install(harmony);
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
        internal static bool LiveStress;
        internal static bool HotspotsEnabled;
        internal static string HotspotsOutPath;
        internal static string PatchDumpOutPath;

        internal static bool AutoLoadTriggered;
        internal static bool AutoSpeedApplied;

        private static long _sessionStartTicks;
        private static long _windowStartTicks;
        private static long _lastFrameTicks;
        private static bool _warmupDone;

        private static int _frames;
        private static int _lastUnityFrameCount = -1;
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
            LiveStress = Environment.GetEnvironmentVariable("BRUTAL_ONI_LIVE_STRESS") == "1";
            HotspotsEnabled = Environment.GetEnvironmentVariable("BRUTAL_ONI_HOTSPOTS") == "1";
            HotspotsOutPath = Environment.GetEnvironmentVariable("BRUTAL_ONI_HOTSPOTS_OUT");
            PatchDumpOutPath = Environment.GetEnvironmentVariable("BRUTAL_ONI_PATCH_DUMP");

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

            int fc = Time.frameCount;
            bool isNewRenderFrame = fc != _lastUnityFrameCount;
            _lastUnityFrameCount = fc;

            if (isNewRenderFrame)
            {
                double frameMs = (now - _lastFrameTicks) * TicksToMs;
                _lastFrameTicks = now;
                if (frameMs > 0 && frameMs < 60000)
                    _frameMs.Add(frameMs);
                _frames++;
                if (dt <= 0f) _pausedFrames++;
                if (dt > 0.2f) _cappedFrames++;
            }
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
                if (HotspotsEnabled)
                {
                    HotspotTracker.Dump(HotspotsOutPath);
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

            // Colony health & physics integrity telemetry for soak verification (3x vs 6x/10x)
            int dupes = 0, idleDupes = 0, critters = 0;
            double avgStress = 0.0, totalKcal = 0.0;
            double gasMassT = 0.0, liquidMassT = 0.0, solidMassT = 0.0, avgTempK = 0.0;
            try
            {
                if (Components.LiveMinionIdentities != null)
                {
                    dupes = Components.LiveMinionIdentities.Count;
                    double stressSum = 0.0;
                    for (int i = 0; i < dupes; i++)
                    {
                        var mi = Components.LiveMinionIdentities[i];
                        if (mi == null) continue;
                        var amounts = mi.GetComponent<Klei.AI.Modifiers>()?.amounts;
                        var stress = amounts != null ? Db.Get().Amounts.Stress.Lookup(mi) : null;
                        if (stress != null) stressSum += stress.value;
                        var choreDriver = mi.GetComponent<ChoreDriver>();
                        if (choreDriver != null && choreDriver.GetCurrentChore() is IdleChore)
                            idleDupes++;
                    }
                    if (dupes > 0) avgStress = stressSum / dupes;
                }
                if (Components.Brains != null)
                {
                    critters = Math.Max(0, Components.Brains.Count - dupes);
                }
                if (Components.Edibles != null)
                {
                    for (int e = 0; e < Components.Edibles.Count; e++)
                    {
                        var ed = Components.Edibles[e];
                        if (ed != null) totalKcal += ed.Calories / 1000.0;
                    }
                }
                if (Grid.CellCount > 0 && Grid.Element != null)
                {
                    int n = Grid.CellCount;
                    double tempSum = 0.0;
                    int tempCount = 0;
                    // Sample stride 4 for negligible (<0.1ms) overhead while tracking global mass & thermal conservation
                    for (int c = 0; c < n; c += 4)
                    {
                        var el = Grid.Element[c];
                        if (el == null) continue;
                        float m = Grid.Mass[c];
                        if (m <= 0f) continue;
                        if (el.IsGas) gasMassT += m;
                        else if (el.IsLiquid) liquidMassT += m;
                        else if (el.IsSolid) solidMassT += m;
                        float t = Grid.Temperature[c];
                        if (t > 0f && t < 10000f) { tempSum += t; tempCount++; }
                    }
                    gasMassT = (gasMassT * 4.0) / 1000.0;
                    liquidMassT = (liquidMassT * 4.0) / 1000.0;
                    solidMassT = (solidMassT * 4.0) / 1000.0;
                    if (tempCount > 0) avgTempK = tempSum / tempCount;
                }
            }
            catch { /* telemetry is best-effort */ }

            string line = string.Format(
                CultureInfo.InvariantCulture,
                "{{\"ts\":\"{0}\",\"runtime\":\"{1}\",\"stress\":{2},\"cycle\":{3},\"game_time_s\":{4:F2},\"speed_setting\":{5},\"paused\":{6},\"wall_s\":{7:F3},\"frames\":{8},\"fps\":{9:F2},\"clock_delta_s\":{10:F3},\"effective_speed_x\":{11:F3},\"capped_frames\":{12},\"sim_steps\":{13},\"sim_steps_per_real_s\":{14:F2},\"frame_ms_avg\":{15:F2},\"frame_ms_p50\":{16:F2},\"frame_ms_p95\":{17:F2},\"frame_ms_p99\":{18:F2},\"sim_every_tick_ms_avg\":{19:F2},\"unsafe_sim_200ms_avg\":{20:F2},\"step_the_sim_ms_avg\":{21:F2},\"brains_ms_avg\":{22:F2},\"dupes\":{23},\"idle_dupes\":{24},\"avg_stress\":{25:F2},\"total_kcal\":{26:F1},\"critters\":{27},\"gas_mass_t\":{28:F1},\"liquid_mass_t\":{29:F1},\"solid_mass_t\":{30:F0},\"avg_temp_k\":{31:F2} }}",
                System.DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                RuntimeName,
                LiveStress ? "true" : "false",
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
                brainsMs,
                dupes,
                idleDupes,
                avgStress,
                totalKcal,
                critters,
                gasMassT,
                liquidMassT,
                solidMassT,
                avgTempK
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
        [DllImport("SimDLL", CallingConvention = CallingConvention.Cdecl)]
        private static extern int RS_SetLogEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);

        // Include patches installed by Perf during Game.OnSpawn in the runtime graph.
        [HarmonyAfter("BrutalOni.Perf")]
        private static void Postfix()
        {
            BenchState.ResetAll();
            if (BenchState.AutoQuit)
            {
                try
                {
                    Application.runInBackground = true;
                    QualitySettings.vSyncCount = 0;
                    Application.targetFrameRate = -1;
                    if (Klei.GenericGameSettings.instance != null)
                    {
                        var prop = AccessTools.Property(typeof(Klei.GenericGameSettings), "sleepWhenOutOfFocus");
                        prop?.SetValue(Klei.GenericGameSettings.instance, false, null);
                    }
                    var fFocus = AccessTools.Field(typeof(App), "hasFocus");
                    if (fFocus != null && App.instance != null)
                        fFocus.SetValue(App.instance, true);
                }
                catch { }
            }
            if (BenchState.HotspotsEnabled)
            {
                try
                {
                    int rc = RS_SetLogEnabled(true);
                    UnityEngine.Debug.Log($"[BrutalOni.BenchMod] RS_SetLogEnabled(true) -> {rc}");
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.Log($"[BrutalOni.BenchMod] RS_SetLogEnabled skipped: {ex.GetType().Name}");
                }
            }
            if (!string.IsNullOrWhiteSpace(BenchState.PatchDumpOutPath))
            {
                PatchGraphDumper.Dump(BenchState.PatchDumpOutPath);
            }
        }
    }

    // OPT-0017: Runtime Harmony patch-graph dumper (Harmony.GetAllPatchedMethods + GetPatchInfo).
    internal static class PatchGraphDumper
    {
        private static bool _dumped;

        internal static void Dump(string outPath)
        {
            if (_dumped) return;
            _dumped = true;
            try
            {
                var methods = new List<System.Reflection.MethodBase>(Harmony.GetAllPatchedMethods());
                methods.Sort((a, b) => string.CompareOrdinal(
                    (a.DeclaringType?.FullName ?? "") + "." + a.Name,
                    (b.DeclaringType?.FullName ?? "") + "." + b.Name));

                var sb = new StringBuilder();
                int multiOwner = 0;
                sb.AppendLine($"=== RUNTIME HARMONY PATCH GRAPH ({methods.Count} patched methods) ===");
                foreach (var m in methods)
                {
                    var info = Harmony.GetPatchInfo(m);
                    if (info == null) continue;
                    var owners = new HashSet<string>(info.Owners);
                    if (owners.Count > 1) multiOwner++;
                    string tag = owners.Count > 1 ? "[OVERLAP] " : "";
                    sb.AppendLine($"{tag}{m.DeclaringType?.FullName}.{m.Name} (owners={owners.Count}: {string.Join(", ", owners)})");
                    AppendGroup(sb, "prefix", info.Prefixes);
                    AppendGroup(sb, "postfix", info.Postfixes);
                    AppendGroup(sb, "transpiler", info.Transpilers);
                    AppendGroup(sb, "finalizer", info.Finalizers);
                }
                sb.AppendLine($"=== SUMMARY: {methods.Count} methods, {multiOwner} multi-owner overlaps ===");
                File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
                UnityEngine.Debug.Log($"[BrutalOni.BenchMod] Wrote Harmony patch graph ({methods.Count} methods, {multiOwner} overlaps) -> {outPath}");
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[BrutalOni.BenchMod] PatchGraphDumper failed: {ex.Message}");
            }
        }

        private static void AppendGroup(StringBuilder sb, string kind, IReadOnlyCollection<Patch> patches)
        {
            if (patches == null || patches.Count == 0) return;
            foreach (var p in patches)
            {
                sb.AppendLine($"    {kind} prio={p.priority} owner={p.owner} -> {p.PatchMethod?.DeclaringType?.Name}.{p.PatchMethod?.Name}");
            }
        }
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

    // Optional true-to-life gameplay stress driver (BRUTAL_ONI_LIVE_STRESS=1):
    // smoothly pans camera across 32-tile chunk boundaries, zooms in/out, and cycles
    // common overlays (None -> Oxygen -> Temperature -> Power -> LiquidConduits).
    [HarmonyPatch(typeof(Game), "Update")]
    internal static class LiveStressPatch
    {
        private static bool _hasOrigin;
        private static Vector3 _origin;
        private static float _elapsed;
        private static int _lastOverlayIdx = -1;

        private static readonly HashedString[] Overlays = new[]
        {
            OverlayModes.None.ID,
            OverlayModes.Oxygen.ID,
            OverlayModes.Temperature.ID,
            OverlayModes.Power.ID,
            OverlayModes.LiquidConduits.ID,
        };

        private static void Postfix()
        {
            if (!BenchState.LiveStress || CameraController.Instance == null)
                return;
            if (SpeedControlScreen.Instance != null && SpeedControlScreen.Instance.IsPaused)
                return;

            var cam = CameraController.Instance;
            if (!_hasOrigin)
            {
                _origin = cam.baseCamera != null ? cam.baseCamera.transform.position : Vector3.zero;
                _hasOrigin = true;
                _elapsed = 0f;
                _lastOverlayIdx = -1;
            }

            _elapsed += Time.unscaledDeltaTime;

            // Pan in a figure-8 (+/- 45 tiles X, +/- 30 tiles Y) crossing multiple 32-tile chunks,
            // while sweeping zoom between close-up (10) and wide base view (32).
            float angle = _elapsed * 0.65f;
            float x = _origin.x + Mathf.Sin(angle) * 45f;
            float y = _origin.y + Mathf.Sin(angle * 2f) * 30f;
            float zoom = 21f + Mathf.Sin(_elapsed * 0.45f) * 11f;
            cam.SetPosition(new Vector3(x, y, _origin.z));
            cam.SetTargetPos(new Vector3(x, y, _origin.z), zoom, false);

            // Cycle overlays every 4 real seconds
            int idx = ((int)(_elapsed / 4f)) % Overlays.Length;
            if (idx != _lastOverlayIdx && OverlayScreen.Instance != null)
            {
                _lastOverlayIdx = idx;
                OverlayScreen.Instance.ToggleOverlay(Overlays[idx], false);
            }
        }
    }

    internal static class HotspotTracker
    {
        private struct Acc { public long Ticks; public long Calls; public long Items; }
        private static readonly Dictionary<string, Acc> _buckets = new Dictionary<string, Acc>(256);
        private static readonly Dictionary<string, Acc> _jobs = new Dictionary<string, Acc>(64);
        private static readonly Dictionary<string, Acc> _brainParts = new Dictionary<string, Acc>(64);
        private static readonly Dictionary<string, Acc> _lateUpdates = new Dictionary<string, Acc>(128);
        private static long _totalFrames;
        private static int _lastFc = -1;

        internal static void NoteFrame()
        {
            int fc = Time.frameCount;
            if (fc != _lastFc) { _lastFc = fc; _totalFrames++; }
        }

        internal static void AddBucket(string key, long ticks, int items)
        {
            _buckets.TryGetValue(key, out var a);
            a.Ticks += ticks;
            a.Calls++;
            a.Items += items;
            _buckets[key] = a;
        }

        internal static void AddJob(string key, long ticks, int items)
        {
            _jobs.TryGetValue(key, out var a);
            a.Ticks += ticks;
            a.Calls++;
            a.Items += items;
            _jobs[key] = a;
        }

        internal static void AddBrainPart(string key, long ticks)
        {
            _brainParts.TryGetValue(key, out var a);
            a.Ticks += ticks;
            a.Calls++;
            a.Items++;
            _brainParts[key] = a;
        }

        internal static void AddLateUpdate(string key, long ticks)
        {
            _lateUpdates.TryGetValue(key, out var a);
            a.Ticks += ticks;
            a.Calls++;
            a.Items++;
            _lateUpdates[key] = a;
        }

        internal static void Dump(string outPath)
        {
            double ticksToMs = 1000.0 / Stopwatch.Frequency;
            double frames = Math.Max(1, _totalFrames);
            var sb = new StringBuilder();
            sb.AppendLine($"=== MANAGED HOTSPOTS OVER {_totalFrames} FRAMES ===");
            sb.AppendLine("--- TOP 25 STATE MACHINE / SIM BUCKETS (ms/frame) ---");
            var bList = new List<KeyValuePair<string, Acc>>(_buckets);
            bList.Sort((x, y) => y.Value.Ticks.CompareTo(x.Value.Ticks));
            for (int i = 0; i < Math.Min(25, bList.Count); i++)
            {
                var kv = bList[i];
                double msPerFrame = (kv.Value.Ticks * ticksToMs) / frames;
                double avgItems = kv.Value.Calls > 0 ? (double)kv.Value.Items / kv.Value.Calls : 0;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,2}. {1,6:F2} ms/frame | {2,7} calls | {3,7:F0} avg items | {4}",
                    i + 1, msPerFrame, kv.Value.Calls, avgItems, kv.Key));
            }
            sb.AppendLine("--- TOP 15 JOBMANAGER JOBS (ms/frame) ---");
            var jList = new List<KeyValuePair<string, Acc>>(_jobs);
            jList.Sort((x, y) => y.Value.Ticks.CompareTo(x.Value.Ticks));
            for (int i = 0; i < Math.Min(15, jList.Count); i++)
            {
                var kv = jList[i];
                double msPerFrame = (kv.Value.Ticks * ticksToMs) / frames;
                double avgItems = kv.Value.Calls > 0 ? (double)kv.Value.Items / kv.Value.Calls : 0;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,2}. {1,6:F2} ms/frame | {2,7} calls | {3,7:F0} avg items | {4}",
                    i + 1, msPerFrame, kv.Value.Calls, avgItems, kv.Key));
            }
            if (_brainParts.Count > 0)
            {
                sb.AppendLine("--- TOP 20 BRAINSCHEDULER SENSORS & CHORE PARTS (ms/frame) ---");
                var sList = new List<KeyValuePair<string, Acc>>(_brainParts);
                sList.Sort((x, y) => y.Value.Ticks.CompareTo(x.Value.Ticks));
                for (int i = 0; i < Math.Min(20, sList.Count); i++)
                {
                    var kv = sList[i];
                    double msPerFrame = (kv.Value.Ticks * ticksToMs) / frames;
                    double usPerCall = kv.Value.Calls > 0 ? (kv.Value.Ticks * ticksToMs * 1000.0) / kv.Value.Calls : 0;
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,2}. {1,6:F2} ms/frame | {2,8} calls | {3,7:F1} us/call | {4}",
                        i + 1, msPerFrame, kv.Value.Calls, usPerCall, kv.Key));
                }
            }
            if (_lateUpdates.Count > 0)
            {
                sb.AppendLine("--- TOP 25 LATEUPDATE & RENDER-EVERY-TICK METHODS (ms/frame) ---");
                var lList = new List<KeyValuePair<string, Acc>>(_lateUpdates);
                lList.Sort((x, y) => y.Value.Ticks.CompareTo(x.Value.Ticks));
                for (int i = 0; i < Math.Min(25, lList.Count); i++)
                {
                    var kv = lList[i];
                    double msPerFrame = (kv.Value.Ticks * ticksToMs) / frames;
                    double usPerCall = kv.Value.Calls > 0 ? (kv.Value.Ticks * ticksToMs * 1000.0) / kv.Value.Calls : 0;
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,2}. {1,6:F2} ms/frame | {2,8} calls | {3,7:F1} us/call | {4}",
                        i + 1, msPerFrame, kv.Value.Calls, usPerCall, kv.Key));
                }
            }
            string text = sb.ToString();
            if (!string.IsNullOrWhiteSpace(outPath))
            {
                try { File.WriteAllText(outPath, text, Encoding.UTF8); } catch { }
            }
            UnityEngine.Debug.Log(text);
        }
    }

    [HarmonyPatch(typeof(StateMachineUpdater.BucketGroup), "AdvanceOneSubTick")]
    internal static class BucketHotspotPatch
    {
        private static readonly AccessTools.FieldRef<StateMachineUpdater.BucketGroup, List<List<StateMachineUpdater.BaseUpdateBucket>>> BucketFrames =
            AccessTools.FieldRefAccess<StateMachineUpdater.BucketGroup, List<List<StateMachineUpdater.BaseUpdateBucket>>>("bucketFrames");
        private static readonly AccessTools.FieldRef<StateMachineUpdater.BucketGroup, int> NextUpdateIndex =
            AccessTools.FieldRefAccess<StateMachineUpdater.BucketGroup, int>("nextUpdateIndex");

        private static bool Prefix(StateMachineUpdater.BucketGroup __instance, float dt)
        {
            if (!BenchState.HotspotsEnabled)
                return true;
            if (SpeedControlScreen.Instance != null && SpeedControlScreen.Instance.IsPaused)
                return true;

            HotspotTracker.NoteFrame();
            var frames = BucketFrames(__instance);
            int idx = NextUpdateIndex(__instance);
            var list = frames[idx];
            string rate = __instance.updateRate.ToString();
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                long t0 = Stopwatch.GetTimestamp();
                b.Update(dt);
                long dtTicks = Stopwatch.GetTimestamp() - t0;
                HotspotTracker.AddBucket(rate + ":" + b.name, dtTicks, b.count);
            }
            NextUpdateIndex(__instance) = (idx + 1) % frames.Count;
            return false;
        }
    }

    [HarmonyPatch(typeof(JobManager), "Run")]
    internal static class JobHotspotPatch
    {
        // Only with hotspots on: Moono turns its fast-jobs tweak off while a mod patches JobManager.Run, so a
        // plain benchmark would run without a tweak that real play has.
        [HarmonyPrepare]
        private static bool Prepare() => BenchState.HotspotsEnabled;

        private static void Prefix(out long __state)
        {
            __state = BenchState.HotspotsEnabled ? Stopwatch.GetTimestamp() : 0;
        }

        private static void Postfix(IWorkItemCollection work_items, long __state)
        {
            if (!BenchState.HotspotsEnabled || __state == 0 || work_items == null)
                return;
            if (SpeedControlScreen.Instance != null && SpeedControlScreen.Instance.IsPaused)
                return;
            HotspotTracker.NoteFrame();
            HotspotTracker.AddJob(work_items.GetType().FullName, Stopwatch.GetTimestamp() - __state, work_items.Count);
        }
    }

    [HarmonyPatch(typeof(Sensors), "UpdateSensors")]
    internal static class SensorHotspotPatch
    {
        private static readonly AccessTools.FieldRef<Sensors, List<Sensor>> FSensors =
            AccessTools.FieldRefAccess<Sensors, List<Sensor>>("sensors");

        private static bool Prefix(Sensors __instance)
        {
            if (!BenchState.HotspotsEnabled)
                return true;
            if (SpeedControlScreen.Instance != null && SpeedControlScreen.Instance.IsPaused)
                return true;
            var list = FSensors(__instance);
            if (list == null) return false;
            HotspotTracker.NoteFrame();
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                if (s != null && s.IsEnabled)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    s.Update();
                    HotspotTracker.AddBrainPart("Sensor:" + s.GetType().Name, Stopwatch.GetTimestamp() - t0);
                }
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(ChoreConsumer), "FindNextChore")]
    internal static class ChoreFindHotspotPatch
    {
        private static void Prefix(out long __state)
        {
            __state = BenchState.HotspotsEnabled ? Stopwatch.GetTimestamp() : 0;
        }

        private static void Postfix(ChoreConsumer __instance, long __state)
        {
            if (!BenchState.HotspotsEnabled || __state == 0)
                return;
            if (SpeedControlScreen.Instance != null && SpeedControlScreen.Instance.IsPaused)
                return;
            HotspotTracker.NoteFrame();
            string tag = __instance.GetComponent<MinionIdentity>() != null
                ? "Chore:FindNextChore(Dupe)"
                : "Chore:FindNextChore(Critter)";
            HotspotTracker.AddBrainPart(tag, Stopwatch.GetTimestamp() - __state);
        }
    }

    internal static class LateUpdateHotspotPatch
    {
        private static readonly HarmonyMethod PrefixMethod =
            new HarmonyMethod(typeof(LateUpdateHotspotPatch), nameof(Prefix));
        private static readonly HarmonyMethod PostfixMethod =
            new HarmonyMethod(typeof(LateUpdateHotspotPatch), nameof(Postfix));

        internal static void Install(Harmony harmony)
        {
            var assemblies = new[] { typeof(Game).Assembly, typeof(KMonoBehaviour).Assembly };
            var patched = new HashSet<MethodBase>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var asm in assemblies)
            {
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                if (types == null) continue;
                foreach (var t in types)
                {
                    if (t == null || t.IsGenericTypeDefinition || !typeof(MonoBehaviour).IsAssignableFrom(t))
                        continue;
                    var m = t.GetMethod("LateUpdate", flags, null, Type.EmptyTypes, null);
                    if (m == null || m.IsAbstract || m.ContainsGenericParameters || !patched.Add(m))
                        continue;
                    try { harmony.Patch(m, prefix: PrefixMethod, postfix: PostfixMethod); } catch { }
                }
            }
            // Also time key sub-calls inside Game.LateUpdate / Global.LateUpdate
            var extraTargets = new (Type, string)[]
            {
                (typeof(KAnimBatchManager), "UpdateDirty"),
                (typeof(KAnimBatchManager), "Render"),
                (typeof(KAnimBatchManager), "CompleteActive"),
                (typeof(ConduitFlowVisualizer), "Render"),
                (typeof(PropertyTextures), "Update"),
                (typeof(StatusItemRenderer), "RenderEveryTick"),
                (typeof(SimAndRenderScheduler), "RenderEveryTick"),
            };
            foreach (var (t, name) in extraTargets)
            {
                try
                {
                    foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (m.Name != name || m.IsAbstract || m.ContainsGenericParameters || !patched.Add(m)) continue;
                        harmony.Patch(m, prefix: PrefixMethod, postfix: PostfixMethod);
                    }
                }
                catch { }
            }
            UnityEngine.Debug.Log($"[BrutalOni.BenchMod] LateUpdate profiler patched {patched.Count} methods");
        }

        private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();

        private static void Postfix(MethodBase __originalMethod, long __state)
        {
            if (SpeedControlScreen.Instance != null && SpeedControlScreen.Instance.IsPaused)
                return;
            HotspotTracker.NoteFrame();
            string key = (__originalMethod.DeclaringType?.Name ?? "?") + "." + __originalMethod.Name;
            HotspotTracker.AddLateUpdate(key, Stopwatch.GetTimestamp() - __state);
        }
    }
}
