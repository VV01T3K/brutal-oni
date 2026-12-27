<#
.SYNOPSIS
  Fresh-machine Windows bootstrap for brutal-oni (ONI build 766861 + Moono v2026.12.25.01 + SimDLL_Rust RC-4.4 + OPT-0001..0035).
  Prerequisites: Git, .NET 10 SDK (dotnet), Rust stable (cargo + MSVC build tools), Python 3 (benchmark Steam stub).
.EXAMPLE
  .\scripts\setup-windows.ps1
  .\scripts\setup-windows.ps1 -InstallMods -OniGameDir "D:\SteamLibrary\steamapps\common\OxygenNotIncluded"
#>
param(
    [string]$OniGameDir = "C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded",
    [switch]$InstallMods
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$MoonoVer = "2026.12.25.01"
# Bump these with $MoonoVer, once `gh attestation verify <zip> -R tigin-backwards/oni-moono` passes.
$MoonoCommit = "7fca9cd2ec64c0e6d2b8346e10fb9a76ab481fe4"
$MoonoZipSha256 = "e1db2ba75c853dd85ee5dd579222bd52cd66cba838b60a0cf4661b71eaf54c08"
# Microsoft's .NET runtime, put into the Moono release when that bundles an older one (security fixes).
$NetVer = "10.0.16"
$NetNupkgSha256 = "e5ecd16b22cc7e7268a7974845e343f893749e17d60a0c5af3913401c534bcfc"
$SimDllRepo = "https://github.com/KeringFa/ONI-SimDLL_Rust.git"
$SimDllCommit = "1f222992bde3f85dc6980d55c0a0acfd67909b83"
$PatchFile = Join-Path $Root "patches\simdll-rust-rc44-opt0006-0035.patch"

$ManagedDir = Join-Path $OniGameDir "OxygenNotIncluded_Data\Managed"
if (-not (Test-Path (Join-Path $ManagedDir "Assembly-CSharp.dll"))) {
    throw "ONI not found at '$OniGameDir'. Pass -OniGameDir 'D:\Path\To\OxygenNotIncluded'."
}

Write-Host "=== [1/5] Downloading & SHA-256 verifying ONI Moono v$MoonoVer (Windows) ==="
$RelDir = Join-Path $Root "vendor\moono-release"
$MoonoDir = Join-Path $RelDir "oni-moono"
$MoonoExe = Join-Path $MoonoDir "player\OniMoono.exe"
New-Item -ItemType Directory -Force -Path $RelDir | Out-Null

$VersionFile = Join-Path $MoonoDir ".version"
if (!(Test-Path $MoonoExe) -or !(Test-Path $VersionFile) -or (Get-Content $VersionFile -Raw).Trim() -ne $MoonoVer) {
    $BaseUrl = "https://github.com/tigin-backwards/oni-moono/releases/download/v$MoonoVer"
    $ZipPath = Join-Path $RelDir "oni-moono-$MoonoVer-windows-x64.zip"
    Invoke-WebRequest -Uri "$BaseUrl/oni-moono-$MoonoVer-windows-x64.zip" -OutFile $ZipPath
    $ZipHash = (Get-FileHash -Algorithm SHA256 $ZipPath).Hash
    if ($ZipHash -ne $MoonoZipSha256) { throw "SHA-256 mismatch for ${ZipPath}: expected $MoonoZipSha256, got $ZipHash" }
    $Stage = Join-Path $RelDir ([guid]::NewGuid().ToString())
    Expand-Archive -Path $ZipPath -DestinationPath $Stage
    $Candidate = Join-Path $Stage "oni-moono"

    Set-Content (Join-Path $Candidate ".version") $MoonoVer -Encoding ascii
    if (Test-Path $MoonoDir) {
        Move-Item $MoonoDir (Join-Path $RelDir "previous.$([guid]::NewGuid())")
    }
    Move-Item $Candidate $MoonoDir
    Remove-Item $Stage
    Write-Host "  -> Verified Moono v$MoonoVer"
} else {
    Write-Host "  -> Already installed: $MoonoExe"
}

$Player = Split-Path -Parent $MoonoExe
$NetPack = "Microsoft.NETCore.App.Runtime.win-x64"
$DepsFile = Join-Path $Player "OniMoono.deps.json"
$Deps = [IO.File]::ReadAllText($DepsFile)
if ($Deps -notmatch "runtimepack\.$([regex]::Escape($NetPack))/([0-9.]+)") { throw "No .NET runtime version in $DepsFile" }
$BundledNet = $Matches[1]
if ([version]$BundledNet -lt [version]$NetVer) {
    $NetStage = Join-Path $RelDir "dotnet.$([guid]::NewGuid())"
    New-Item -ItemType Directory -Path $NetStage | Out-Null
    try {
        $NetZip = Join-Path $NetStage "net.zip"
        $NetId = $NetPack.ToLowerInvariant()
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$NetId/$NetVer/$NetId.$NetVer.nupkg" -OutFile $NetZip
        $NetHash = (Get-FileHash -Algorithm SHA256 $NetZip).Hash
        if ($NetHash -ne $NetNupkgSha256) { throw "SHA-256 mismatch for ${NetPack}: expected $NetNupkgSha256, got $NetHash" }
        Expand-Archive -Path $NetZip -DestinationPath (Join-Path $NetStage "pack")
        $PackDir = Join-Path $NetStage "pack\runtimes\win-x64"
        # The debugger library's name holds the runtime's build number, and deps.json names it.
        $OldDac = Get-ChildItem $Player -Filter "mscordaccore_amd64_amd64_*.dll"
        $NewDac = Get-ChildItem (Join-Path $PackDir "native") -Filter "mscordaccore_amd64_amd64_*.dll"
        # Only the files deps.json takes from the runtime: Moono replaces some of .NET's own, such as
        # System.Runtime.Serialization.Formatters.dll, whose stock copy crashes the game.
        $Runtime = ($Deps | ConvertFrom-Json).targets.PSObject.Properties |
            ForEach-Object { $_.Value.PSObject.Properties["runtimepack.$NetPack/$BundledNet"] } |
            Select-Object -First 1 -ExpandProperty Value
        if (-not $Runtime) { throw "No .NET runtime files listed in $DepsFile" }
        foreach ($Name in $Runtime.runtime.PSObject.Properties.Name) {
            Copy-Item (Join-Path $PackDir "lib\net10.0\$Name") $Player -Force
        }
        foreach ($Name in $Runtime.native.PSObject.Properties.Name) {
            Copy-Item (Join-Path $PackDir "native\$($Name.Replace($OldDac.Name, $NewDac.Name))") $Player -Force
        }
        $ConfigFile = Join-Path $Player "OniMoono.runtimeconfig.json"
        $Config = [IO.File]::ReadAllText($ConfigFile).Replace("`"version`": `"$BundledNet`"", "`"version`": `"$NetVer`"")
        [IO.File]::WriteAllText($ConfigFile, $Config)
        $Deps = $Deps.Replace("runtimepack.$NetPack/$BundledNet", "runtimepack.$NetPack/$NetVer").
            Replace("`"runtimepack.$NetPack`": `"$BundledNet`"", "`"runtimepack.$NetPack`": `"$NetVer`"").
            Replace($OldDac.Name, $NewDac.Name)
        [IO.File]::WriteAllText($DepsFile, $Deps)
        Remove-Item $OldDac.FullName -Force
    } finally {
        Remove-Item $NetStage -Recurse -Force
    }
    Write-Host "  -> Updated Moono's .NET runtime from $BundledNet to $NetVer"
}

Write-Host "=== [2/5] Generating Moono's offline steam_api64.dll stub (for scripts\bench-windows.ps1) ==="
# Test double from Moono's own source at the release tag (tools/SteamStub/gen.py writes the PE32+ DLL
# directly; needs Python 3). Benchmarks load it via --native-override steam_api64=... so they never
# reach Steam (no IPC, achievements, or Cloud/Workshop sync). Live play does not use it.
$MoonoSrc = Join-Path $Root "vendor\oni-moono-src"
$StubDll = Join-Path $MoonoSrc "out\steamstub-dlc\steam_api64.dll"
if (-not (Test-Path $StubDll)) {
    $Python = (Get-Command python -ErrorAction SilentlyContinue).Source
    if (-not $Python) {
        Write-Warning "Python 3 not found: skipping the Steam stub. Install Python and re-run setup before using bench-windows.ps1."
    } else {
        if (-not (Test-Path (Join-Path $MoonoSrc ".git"))) {
            git clone --filter=blob:none --sparse --no-checkout https://github.com/tigin-backwards/oni-moono.git $MoonoSrc
            if ($LASTEXITCODE -ne 0) { throw "git clone of Moono source failed" }
        }
        # Guard: if $MoonoSrc\.git is broken, `git -C` would walk up to the brutal-oni repo and the
        # sparse-checkout below would hide most of brutal-oni's own files. Only proceed when
        # $MoonoSrc is its own repository root.
        $top = git -C $MoonoSrc rev-parse --show-toplevel 2>$null
        if (-not $top -or ([IO.Path]::GetFullPath($top) -ne [IO.Path]::GetFullPath($MoonoSrc))) {
            throw "'$MoonoSrc' is not a valid git repository (delete it and re-run setup)."
        }
        git -C $MoonoSrc sparse-checkout set tools/SteamStub src/ThirdParty/Steamworks.NET/Runtime/autogen
        git -C $MoonoSrc -c advice.detachedHead=false checkout $MoonoCommit
        if ($LASTEXITCODE -ne 0) { throw "git checkout of Moono $MoonoCommit failed" }
        New-Item -ItemType Directory -Force -Path (Split-Path $StubDll) | Out-Null
        & $Python -I (Join-Path $MoonoSrc "tools\SteamStub\gen.py") `
            (Join-Path $MoonoSrc "src\ThirdParty\Steamworks.NET\Runtime\autogen\NativeMethods.cs") $StubDll --dlc
        if (-not (Test-Path $StubDll)) { throw "Steam stub generation failed: $StubDll" }
        Write-Host "  -> Generated $StubDll"
    }
} else {
    Write-Host "  -> Already generated: $StubDll"
}

Write-Host "=== [3/5] Cloning ONI-SimDLL_Rust (RC-4.4) & applying brutal-oni patch ==="
$SimDllRoot = Join-Path $Root "vendor\ONI-SimDLL_Rust"
if (-not (Test-Path (Join-Path $SimDllRoot ".git"))) {
    git clone $SimDllRepo $SimDllRoot
    git -C $SimDllRoot checkout $SimDllCommit
    git -C $SimDllRoot apply $PatchFile
    Write-Host "  -> Applied $(Split-Path -Leaf $PatchFile)"
} else {
    Write-Host "  -> Already cloned: $SimDllRoot"
}

Write-Host "=== [4/5] Building native Windows SimDLL.dll (d3-rayon + target-cpu=native) ==="
$SimDllCrate = Join-Path $SimDllRoot "simDLL_RS_Kit\simDLL_RS"
# Upstream has no Cargo.lock, so without ours cargo would pick the newest crates.
Copy-Item (Join-Path $Root "patches\simdll-rust-Cargo.lock") (Join-Path $SimDllCrate "Cargo.lock") -Force
Push-Location $SimDllCrate
try {
    $env:RUSTFLAGS = "-C target-cpu=native"
    cargo build --locked --release --features d3-rayon --target-dir target-pgo-use
    if ($LASTEXITCODE -ne 0) { throw "cargo build of SimDLL.dll failed (exit $LASTEXITCODE)" }
} finally {
    Remove-Item Env:RUSTFLAGS -ErrorAction SilentlyContinue
    Pop-Location
}
$SimDllOut = Join-Path $SimDllCrate "target-pgo-use\release\SimDLL.dll"
if (-not (Test-Path $SimDllOut)) { throw "Expected SimDLL.dll not found at $SimDllOut" }
Write-Host "  -> Built $SimDllOut"

Write-Host "=== [5/5] Building C# Harmony mods ==="
$Dotnet = "dotnet"
$UserDotnet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
if ((Test-Path $UserDotnet) -and -not (& dotnet --list-sdks 2>$null)) {
    $Dotnet = $UserDotnet
}
foreach ($proj in @(
    "src\BrutalOni.BenchMod\BrutalOni.BenchMod.csproj",
    "src\BrutalOni.TurboSpeed\BrutalOni.TurboSpeed.csproj",
    "src\BrutalOni.Perf\BrutalOni.Perf.csproj",
    "src\BrutalOni.Sweepy\BrutalOni.Sweepy.csproj",
    "src\BrutalOni.Flydo\BrutalOni.Flydo.csproj",
    "src\BrutalOni.MiniFridge\BrutalOni.MiniFridge.csproj"
)) {
    & $Dotnet build (Join-Path $Root $proj) -c Release -v minimal "-p:OniManagedDir=$ManagedDir"
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $proj (exit $LASTEXITCODE)" }
}

if ($InstallMods) {
    $ModsLocal = Join-Path $env:USERPROFILE "Documents\Klei\OxygenNotIncluded\mods\Local"
    foreach ($mod in @("BrutalOni.TurboSpeed", "BrutalOni.Perf", "BrutalOni.Sweepy", "BrutalOni.Flydo", "BrutalOni.MiniFridge")) {
        $dst = Join-Path $ModsLocal $mod
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
        $srcDir = Join-Path $Root "src\$mod\bin\Release\netstandard2.1"
        Copy-Item (Join-Path $srcDir "$mod.dll"), (Join-Path $srcDir "mod.yaml"), (Join-Path $srcDir "mod_info.yaml") $dst -Force
        Write-Host "  -> Installed $mod to $dst"
    }
}

Write-Host ""
Write-Host "=== Setup complete! ==="
Write-Host "Run directly:  .\scripts\play-moono.ps1"
$NoSkyDll = Join-Path $RelDir "windows-no-sky-$MoonoVer\OniMoono.UnityEngine.dll"
$CameraFlags = if (Test-Path $NoSkyDll) { " --smooth-camera on --smooth-camera-margin off" } else { "" }
Write-Host "Or Steam Launch Options (direct, no cmd /c so Steam overlay works and no console window opens):"
Write-Host "  `"$MoonoExe`" --native-override `"SimDLL=$SimDllOut`" --vsync-count 0 --max-frame-rate 120 --game-tweak all --game-tweak -brain-rate --game-tweak -low-fps-timing --game-tweak -more-critter-turns --game-tweak -keep-mods-after-crash$CameraFlags -- %command%"
if ([Environment]::GetEnvironmentVariable("ONI_HOST_NO_DIALOG", "User") -ne "1") {
    Write-Host "Note: to skip Moono's launcher dialog without cmd /c, set ONI_HOST_NO_DIALOG=1 in your Windows user environment (then restart Steam):"
    Write-Host "  [Environment]::SetEnvironmentVariable('ONI_HOST_NO_DIALOG', '1', 'User')"
}
