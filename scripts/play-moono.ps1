<#
.SYNOPSIS
  Launch Oxygen Not Included on Windows via Moono with brutal-oni's native SimDLL.dll and OPT-0024 tweaks.
#>
param(
    [string]$OniGameDir = "C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded",
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ExtraArgs
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$MoonoExe = Join-Path $Root "vendor\moono-release\oni-moono\player\OniMoono.exe"
$SimDll = Join-Path $Root "vendor\ONI-SimDLL_Rust\simDLL_RS_Kit\simDLL_RS\target-pgo-use\release\SimDLL.dll"

if (-not (Test-Path $MoonoExe)) { throw "Moono not found at $MoonoExe. Run .\scripts\setup-windows.ps1 first." }
if (-not (Test-Path $SimDll))   { throw "SimDLL.dll not found at $SimDll. Run .\scripts\setup-windows.ps1 first." }

$env:ONI_HOST_NO_DIALOG = "1"
& $MoonoExe `
    --game $OniGameDir `
    --native-override "SimDLL=$SimDll" `
    --vsync-count 0 `
    --max-frame-rate 120 `
    --game-tweak all `
    --game-tweak fetch-by-cell `
    --game-tweak -off-screen-conveyors `
    --game-tweak off-world-fallers `
    --game-tweak critter-needs-first `
    @ExtraArgs
