<#
.SYNOPSIS
  Launch Oxygen Not Included on Windows via Moono with brutal-oni's native SimDLL.dll and OPT-0024 tweaks.
.PARAMETER SmoothCamera
  native    - smooth camera without the second sky render (ONI_SMOOTH_CAMERA_NO_SKY=1), margin off.
              Needs vendor\moono-release\windows-no-sky-<version>\ from scripts/build-moono-windows-patch.sh
              (built on Linux, copied here); the default when that folder exists.
  presenter - presenter-thread smooth camera (ONI_ASYNC_CAMERA_THREAD=0), margin off.
  full      - stock Moono smooth camera.
  off       - smooth camera off.
  Without -SmoothCamera and without the patched DLL, Moono's own setting is used.
#>
param(
    [string]$OniGameDir = "C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded",
    [ValidateSet("native", "presenter", "full", "off")]
    [string]$SmoothCamera = "",
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ExtraArgs
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$MoonoExe = Join-Path $Root "vendor\moono-release\oni-moono\player\OniMoono.exe"
$SimDll = Join-Path $Root "vendor\ONI-SimDLL_Rust\simDLL_RS_Kit\simDLL_RS\target-pgo-use\release\SimDLL.dll"

if (-not (Test-Path $MoonoExe)) { throw "Moono not found at $MoonoExe. Run .\scripts\setup-windows.ps1 first." }
if (-not (Test-Path $SimDll))   { throw "SimDLL.dll not found at $SimDll. Run .\scripts\setup-windows.ps1 first." }

$MoonoDir = Split-Path -Parent (Split-Path -Parent $MoonoExe)
$MoonoVer = (Get-Content (Join-Path $MoonoDir ".version") -Raw).Trim()
$NoSkyDir = Join-Path $Root "vendor\moono-release\windows-no-sky-$MoonoVer"
$NoSkyDll = Join-Path $NoSkyDir "OniMoono.UnityEngine.dll"
if ($SmoothCamera -eq "" -and (Test-Path $NoSkyDll)) { $SmoothCamera = "native" }

$CameraArgs = @()
switch ($SmoothCamera) {
    "native" {
        if (-not (Test-Path $NoSkyDll)) {
            throw "No patched DLLs for Moono v$MoonoVer at $NoSkyDir. Run scripts/build-moono-windows-patch.sh (Git Bash or Linux)."
        }
        # Every DLL SHA256SUMS lists (no-sky UnityEngine, starmap-keys GameTweaks) goes into the player.
        foreach ($line in Get-Content (Join-Path $NoSkyDir "SHA256SUMS")) {
            if ($line -notmatch '^([0-9a-fA-F]{64})\s+\*?(.+)$') { continue }
            $Expected = $Matches[1].ToLowerInvariant(); $Name = $Matches[2].Trim()
            $Patched = Join-Path $NoSkyDir $Name
            if ((Get-FileHash -Algorithm SHA256 $Patched).Hash.ToLowerInvariant() -ne $Expected) { throw "$Patched doesn't match its SHA256SUMS" }
            $Installed = Join-Path $MoonoDir "player\$Name"
            if ((Get-FileHash -Algorithm SHA256 $Installed).Hash.ToLowerInvariant() -ne $Expected) {
                Copy-Item $Patched $Installed -Force
                Write-Host "Installed the patched $Name for Moono v$MoonoVer"
            }
        }
        $env:ONI_SMOOTH_CAMERA_NO_SKY = "1"
        $CameraArgs = @("--smooth-camera", "on", "--smooth-camera-margin", "off")
    }
    "presenter" {
        $env:ONI_ASYNC_CAMERA_THREAD = "0"
        $CameraArgs = @("--smooth-camera", "on", "--smooth-camera-margin", "off")
    }
    "full" { $CameraArgs = @("--smooth-camera", "on") }
    "off"  { $CameraArgs = @("--smooth-camera", "off") }
}

$env:ONI_HOST_NO_DIALOG = "1"
& $MoonoExe `
    --game $OniGameDir `
    --native-override "SimDLL=$SimDll" `
    --vsync-count 0 `
    --max-frame-rate 120 `
    --game-tweak all `
    --game-tweak -brain-rate `
    --game-tweak -low-fps-timing `
    --game-tweak -more-critter-turns `
    --game-tweak -keep-mods-after-crash `
    --game-tweak -sim-step-pace `
    @CameraArgs `
    @ExtraArgs
