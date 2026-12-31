<#
.SYNOPSIS
  Steam-detached, file-isolated Windows Moono benchmark runner (Windows port of bench-moono.sh).
  - Copies the save into an isolated --run-home under benchmarks\raw\win-bench\ (Moono maps
    Documents/AppData/LocalLow there), so the real Documents\Klei\OxygenNotIncluded is never touched.
  - Replaces steam_api64 with Moono's offline steam stub (vendor\oni-moono-src\tools\SteamStub\gen.py --dlc):
    zero Steam IPC, zero achievements, zero Cloud/Workshop sync.
  - Unsets SteamAppId/SteamGameId and sets ONI_HOST_NO_DIALOG=1 so --native-override is honored.
.EXAMPLE
  .\scripts\bench-windows.ps1 -Save "C:\...\Lumas Shadow.sav" -Name vanilla-1
  .\scripts\bench-windows.ps1 -Save $sav -Name final-6x -SimDll $dll -Perf -TurboSpeed 6
#>
param(
    [Parameter(Mandatory = $true)][string]$Save,
    [Parameter(Mandatory = $true)][string]$Name,
    [int]$Speed = 2,
    [double]$Warmup = 5,
    [double]$Duration = 20,
    [double]$Interval = 5,
    [string]$SimDll = "",
    [switch]$Perf,
    [int]$TurboSpeed = 0,
    [switch]$ShadowVerify,
    # Loads BrutalOni.Bridge; its session file is <run folder>\bridge.json (set BRUTAL_ONI_BRIDGE_FILE to it).
    [switch]$Bridge,
    # More mods from src\ to load, by folder name.
    [string[]]$ExtraMods = @(),
    # No window and no rendering: sim-side metrics only (speed, SimEveryTick, StepTheSim, Brains).
    # FPS / frame times are NOT meaningful, and turbo speeds read higher than real play.
    [switch]$Headless,
    # By default the game window is pushed behind all other windows (never activated, not minimized,
    # so it keeps rendering at full rate). -OnTop leaves it where Windows puts it.
    [switch]$OnTop,
    [int]$Width = 1280,
    [int]$Height = 720,
    [int]$TimeoutSec = 300,
    [string]$OniGameDir = "C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded",
    [string[]]$ExtraArgs = @()
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$MoonoExe = Join-Path $Root "vendor\moono-release\oni-moono\player\OniMoono.exe"
$Stub = Join-Path $Root "vendor\oni-moono-src\out\steamstub-dlc\steam_api64.dll"
$BenchRoot = Join-Path $Root "benchmarks\raw\win-bench"
$StubSteamId = "76561197960265729"   # the stub's SteamID (0x0110000100000001)

foreach ($p in @($Save, $MoonoExe, $Stub)) { if (-not (Test-Path $p)) { throw "Not found: $p" } }
if ($SimDll) { $SimDll = (Resolve-Path $SimDll).Path }

$RunDir = Join-Path $BenchRoot "run-$Name"
$HomeDir = Join-Path $RunDir "home"
$Cfg = Join-Path $HomeDir "Documents\Klei\OxygenNotIncluded"
$SaveBase = [IO.Path]::GetFileNameWithoutExtension($Save)
$SaveDst = Join-Path $Cfg "cloud_save_files\$StubSteamId\$SaveBase\$SaveBase.sav"
$OutJsonl = Join-Path $BenchRoot "$Name.jsonl"
$LogFile = Join-Path $BenchRoot "$Name.log"

# Safety: everything we write must be under the bench root.
if (-not $RunDir.StartsWith($BenchRoot)) { throw "Refusing to write outside $BenchRoot" }
if (Test-Path $RunDir) { Remove-Item -Recurse -Force $RunDir }
Remove-Item -Force $OutJsonl, $LogFile -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path (Split-Path $SaveDst) | Out-Null
Copy-Item -LiteralPath $Save -Destination $SaveDst

# Mods
$mods = @("BrutalOni.BenchMod")
if ($Perf) { $mods += "BrutalOni.Perf" }
if ($TurboSpeed -gt 0) { $mods += "BrutalOni.TurboSpeed" }
if ($Bridge) { $mods += "BrutalOni.Bridge" }
$mods += $ExtraMods
$entries = @()
foreach ($m in $mods) {
    $src = Join-Path $Root "src\$m\bin\Release\netstandard2.1"
    $dst = Join-Path $Cfg "mods\Local\$m"
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    Copy-Item (Join-Path $src "$m.dll"), (Join-Path $src "mod.yaml"), (Join-Path $src "mod_info.yaml") $dst
    $entries += "{`"label`":{`"distribution_platform`":0,`"id`":`"$m`",`"title`":`"$m`",`"version`":1},`"status`":1,`"enabled`":true,`"enabledForDlc`":[`"`",`"EXPANSION1_ID`"],`"crash_count`":0,`"reinstall_path`":null,`"staticID`":`"$m`"}"
}
[IO.File]::WriteAllText((Join-Path $Cfg "mods\mods.json"), "{`"version`":1,`"mods`":[$($entries -join ',')],`"mod_load_in_progress`":false}")

# Spaced Out detection from the save header (same logic as Moono's scripts/windows-run-home.sh)
$py = @'
import json, sys
head = open(sys.argv[1], 'rb').read(65536).decode('latin1')
start = head.index('{', 16); depth = 0
for i, c in enumerate(head[start:], start):
    depth += (c == '{') - (c == '}')
    if depth == 0: break
info = json.loads(head[start:i + 1])
print(1 if 'EXPANSION1_ID' in (info.get('dlcIds') or []) or str(info.get('clusterId', '')).startswith('expansion1::') else 0)
'@
$exp1 = (($py | python -I - $SaveDst) | Out-String).Trim()
if ($exp1 -ne "1") { $exp1 = "0" }
$prefs = "strings: {}`nints:`n  ResolutionWidth: $Width`n  ResolutionHeight: $Height`n  RefreshRateNumerator: 60`n  RefreshRateDenominator: 1`n  FullScreen: 0`n  EXPANSION1_ID.ENABLED: $exp1`nfloats:`n  Volume_Master: 0`n  Volume_SFX: 0`n  Volume_Music: 0`n  Volume_Ambience: 0`n  Volume_UI: 0`n  Volume_VO: 0`n"
[IO.File]::WriteAllText((Join-Path $Cfg "kplayerprefs.yaml"), $prefs)

# Arguments
$argv = @("--game", $OniGameDir, "--run-home", $HomeDir,
          "--native-override", "steam_api64=$Stub",
          "--no-focus", "--vsync-count", "0", "--frame-stats", "--splash", "none", "--log-paths", "full",
          "--crash-dialog", "off",
          "-screen-width", "$Width", "-screen-height", "$Height", "-screen-fullscreen", "0")
if ($Headless) { $argv += @("--headless") }
if ($SimDll) { $argv += @("--native-override", "SimDLL=$SimDll") }
if ($Perf -and -not ($ExtraArgs -contains "--game-tweak")) {
    $argv += @("--game-tweak", "all", "--game-tweak", "-brain-rate", "--game-tweak", "-low-fps-timing",
               "--game-tweak", "-more-critter-turns", "--game-tweak", "-keep-mods-after-crash",
               "--game-tweak", "-sim-step-pace")
}
$argv += $ExtraArgs
$argv += @("--log", $LogFile)

# Environment (process-scoped; restored afterwards)
$envSet = @{
    ONI_HOST_NO_DIALOG = "1"; SIMDLL_LOG_DIR = $RunDir
    BRUTAL_ONI_AUTO_LOAD = $SaveDst; BRUTAL_ONI_AUTO_SPEED = "$Speed"
    BRUTAL_ONI_BENCH_WARMUP_SEC = "$Warmup"; BRUTAL_ONI_BENCH_INTERVAL_SEC = "$Interval"
    BRUTAL_ONI_BENCH_DURATION_SEC = "$Duration"; BRUTAL_ONI_AUTO_QUIT = "1"; BRUTAL_ONI_BENCH_OUT = $OutJsonl
}
if ($TurboSpeed -gt 0) { $envSet.BRUTAL_ONI_TURBO_SPEED = "$TurboSpeed" }
if ($ShadowVerify) { $envSet.BRUTAL_ONI_SHADOW_VERIFY = "1" }
if ($Bridge) { $envSet.BRUTAL_ONI_BRIDGE_FILE = Join-Path $RunDir "bridge.json" }
$envUnset = @("SteamAppId", "SteamGameId", "SteamOverlayGameId", "SteamClientLaunch", "SteamEnv")
$saved = @{}
foreach ($k in $envSet.Keys + $envUnset) { $saved[$k] = [Environment]::GetEnvironmentVariable($k, "Process") }

function Quote([string]$a) { if ($a -match '[\s"]') { '"' + ($a -replace '"', '\"') + '"' } else { $a } }
$argLine = ($argv | ForEach-Object { Quote $_ }) -join ' '
Set-Content -Encoding utf8 (Join-Path $RunDir "launch.txt") "`"$MoonoExe`" $argLine`n`n$(($envSet.GetEnumerator() | Sort Name | % { "$($_.Name)=$($_.Value)" }) -join "`n")"

Write-Host "[bench-windows] '$Name' (simdll=$([bool]$SimDll), perf=$Perf, turbo=$TurboSpeed, shadow=$ShadowVerify, headless=$Headless, exp1=$exp1)"

# Keep the game window behind everything without a flash: Moono creates its window hidden and
# shows it later without activating it (FocusOnShow off under --no-focus), but a new window starts
# at the top of the z-order. A WinEvent hook catches the window at creation, while still hidden,
# and moves it to the bottom, so it appears there. Not minimized, so it renders at full rate.
$Behind = -not $OnTop -and -not $Headless
if ($Behind) {
    if (-not ("BrutalOni.WinZ" -as [type])) {
        Add-Type -TypeDefinition @'
using System; using System.Threading; using System.Diagnostics; using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace BrutalOni {
public static class WinZ {
    delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr h, IntPtr lp);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int x; public int y; }
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    const uint SWP = 0x0001 | 0x0002 | 0x0010 | 0x0200; // NOSIZE|NOMOVE|NOACTIVATE|NOOWNERZORDER
    static readonly Dictionary<uint, bool> isGame = new Dictionary<uint, bool>();
    static DateTime since; static uint loopThread; static Thread t; static WinEventProc keep;
    public static int Hooked, Polled;

    static bool IsGame(uint pid) {
        lock (isGame) {
            bool r;
            if (isGame.TryGetValue(pid, out r)) return r;
            try { var p = Process.GetProcessById((int)pid); r = p.ProcessName == "OniMoono" && p.StartTime >= since; } catch { r = false; }
            isGame[pid] = r; return r;
        }
    }
    static void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time) {
        if (hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;   // OBJID_WINDOW only
        if (GetAncestor(hwnd, 2) != hwnd) return;                             // top-level only (GA_ROOT)
        uint pid; GetWindowThreadProcessId(hwnd, out pid);
        if (!IsGame(pid)) return;
        SetWindowPos(hwnd, new IntPtr(1), 0, 0, 0, 0, SWP);                   // HWND_BOTTOM
        Interlocked.Increment(ref Hooked);
    }
    public static void Start(DateTime launchedAfter) {
        since = launchedAfter; Hooked = 0; Polled = 0; lock (isGame) isGame.Clear();
        var ready = new ManualResetEventSlim();
        keep = OnEvent;
        t = new Thread(() => {
            loopThread = GetCurrentThreadId();
            // EVENT_OBJECT_CREATE..EVENT_OBJECT_SHOW, all processes, WINEVENT_OUTOFCONTEXT|WINEVENT_SKIPOWNPROCESS
            IntPtr h = SetWinEventHook(0x8000, 0x8002, IntPtr.Zero, keep, 0, 0, 0x0000 | 0x0002);
            ready.Set();
            MSG m; while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessage(ref m); }
            UnhookWinEvent(h);
        });
        t.IsBackground = true; t.Start(); ready.Wait(2000);
    }
    public static void Stop() { PostThreadMessage(loopThread, 0x0012, IntPtr.Zero, IntPtr.Zero); if (t != null) t.Join(2000); }
    // Backup: any visible game window found by enumeration goes to the bottom too.
    public static void Poll() {
        EnumWindows((h, lp) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (IsWindowVisible(h) && IsGame(pid)) { SetWindowPos(h, new IntPtr(1), 0, 0, 0, 0, SWP); Polled++; }
            return true;
        }, IntPtr.Zero);
    }
}
}
'@
    }
    [BrutalOni.WinZ]::Start((Get-Date).AddSeconds(-1))
}
$sw = [Diagnostics.Stopwatch]::StartNew()
try {
    foreach ($k in $envUnset) { [Environment]::SetEnvironmentVariable($k, $null, "Process") }
    foreach ($kv in $envSet.GetEnumerator()) { [Environment]::SetEnvironmentVariable($kv.Name, $kv.Value, "Process") }
    $proc = Start-Process -FilePath $MoonoExe -ArgumentList $argLine -WorkingDirectory (Split-Path $MoonoExe) -PassThru `
        -RedirectStandardOutput (Join-Path $RunDir "stdout.log") -RedirectStandardError (Join-Path $RunDir "stderr.log")
    $null = $proc.Handle   # cache the handle so ExitCode is readable after exit
} finally {
    foreach ($kv in $saved.GetEnumerator()) { [Environment]::SetEnvironmentVariable($kv.Name, $kv.Value, "Process") }
}
if ($Behind) {
    try {
        # The hook does the real work; this poll only catches anything that re-raises the window.
        while (-not $proc.HasExited -and $sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
            [BrutalOni.WinZ]::Poll()
            Start-Sleep -Milliseconds 500
        }
    } finally {
        [BrutalOni.WinZ]::Stop()
        Write-Host "[bench-windows] kept window behind (hook events=$([BrutalOni.WinZ]::Hooked), poll pushes=$([BrutalOni.WinZ]::Polled))"
    }
}
if (-not $proc.WaitForExit([Math]::Max(1000, ($TimeoutSec - $sw.Elapsed.TotalSeconds) * 1000))) {
    Write-Host "[bench-windows] TIMEOUT after ${TimeoutSec}s, killing"
    Get-CimInstance Win32_Process -Filter "Name = 'OniMoono.exe'" | Where-Object { $_.CommandLine -like "*$HomeDir*" } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $exit = "TIMEOUT"
} else { $exit = $proc.ExitCode }
Write-Host ("[bench-windows] Finished '{0}' EXIT={1} in {2:N0}s" -f $Name, $exit, $sw.Elapsed.TotalSeconds)
Set-Content (Join-Path $RunDir "done") "$exit"
if (-not (Test-Path $OutJsonl)) { Write-Host "(no JSONL output; check $LogFile)" }
