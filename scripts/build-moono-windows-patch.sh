#!/usr/bin/env bash
# Builds Windows Moono's OniMoono.UnityEngine.dll and OniMoono.GameTweaks.dll with brutal-oni's
# smooth-camera patches, for the Moono version setup-windows.ps1 pins:
#   - patches/moono-smooth-camera-no-sky.patch      (UnityEngine: no second sky render)
#   - patches/moono-smooth-camera-starmap-keys.patch (GameTweaks: no drift after the starmap)
# The patches change managed C# only, so these two DLLs are all that differ from the release; the
# release's Windows and Linux copies hold the same IL, and they are built with the release's flags
# (AnyCPU, -p:MoonoRelease). Runs on Linux or in Git Bash on Windows.
#
# Output: vendor/moono-release/windows-no-sky-<version>/ (both DLLs + SHA256SUMS). Built on Linux,
# copy that folder to the same path in the Windows checkout; play-moono.ps1 -SmoothCamera native
# installs it into the player.
#   scripts/build-moono-windows-patch.sh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PATCHES=("$ROOT/patches/moono-smooth-camera-no-sky.patch" "$ROOT/patches/moono-smooth-camera-starmap-keys.patch")
DLLS=(OniMoono.UnityEngine OniMoono.GameTweaks)
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) DEFAULT_GAME="/c/Program Files (x86)/Steam/steamapps/common/OxygenNotIncluded" ;;
  *) DEFAULT_GAME="$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded" ;;
esac
GAME="${ONI_GAME_DIR:-$DEFAULT_GAME}"
VER="$(sed -n 's/^\$MoonoVer = "\(.*\)"/\1/p' "$ROOT/scripts/setup-windows.ps1")"
COMMIT="$(sed -n 's/^\$MoonoCommit = "\(.*\)"/\1/p' "$ROOT/scripts/setup-windows.ps1")"
[ -n "$VER" ] && [ -n "$COMMIT" ] || { echo "No \$MoonoVer or \$MoonoCommit in scripts/setup-windows.ps1" >&2; exit 1; }
TAG="v$VER"
OUT="$ROOT/vendor/moono-release/windows-no-sky-$VER"

[ -d "$GAME/OxygenNotIncluded_Data/Managed" ] || { echo "ONI not found at $GAME (set ONI_GAME_DIR)" >&2; exit 1; }
DOTNET="${DOTNET:-$(cd "$ROOT" && mise which dotnet 2>/dev/null || command -v dotnet)}"
if [ -x "$HOME/.dotnet/dotnet.exe" ] && ! "$DOTNET" --list-sdks 2>/dev/null | grep -q .; then
  DOTNET="$HOME/.dotnet/dotnet.exe"
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
"$ROOT/scripts/clone-moono.sh" "$VER" "$COMMIT" "$WORK/src"
for p in "${PATCHES[@]}"; do git -C "$WORK/src" apply "$p"; done
# Moono's global.json pins an exact SDK; use whichever .NET 10 SDK is installed.
"$DOTNET" --list-sdks | grep -q "^$(sed -n 's/.*"version": "\(.*\)".*/\1/p' "$WORK/src/global.json") " || rm "$WORK/src/global.json"

mkdir -p "$OUT"
for dll in "${DLLS[@]}"; do
  echo "=== Building $dll ($TAG + brutal-oni smooth-camera patches) ==="
  (cd "$WORK/src" && "$DOTNET" build "src/$dll" -c Release \
    -p:OniGameDir="$GAME" -p:MoonoRelease="$TAG" -v q -nologo "-clp:ErrorsOnly;NoSummary")
  cp "$WORK/src/out/bin/$dll/release/$dll.dll" "$OUT/"
done
(cd "$OUT" && sha256sum "${DLLS[@]/%/.dll}" > SHA256SUMS)
echo "=== Done: $OUT ==="
cat "$OUT/SHA256SUMS"
