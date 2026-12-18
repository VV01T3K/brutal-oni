#!/usr/bin/env bash
# Builds Windows Moono's OniMoono.UnityEngine.dll with patches/moono-smooth-camera-no-sky.patch,
# on Linux, for the Moono version setup-windows.ps1 pins. The patch changes managed C# only, so
# this one DLL is all that differs from the release; the release's Windows and Linux copies hold
# the same IL, and this is built with the release's flags (AnyCPU, -p:MoonoRelease).
#
# Output: vendor/moono-release/windows-no-sky-<version>/ (OniMoono.UnityEngine.dll + SHA256SUMS).
# Copy that folder to the same path in the Windows checkout; play-moono.ps1 -SmoothCamera native
# installs it into the player.
#   scripts/build-moono-windows-patch.sh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/vendor/oni-moono"
PATCH="$ROOT/patches/moono-smooth-camera-no-sky.patch"
GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
VER="$(sed -n 's/^\$MoonoVer = "\(.*\)"/\1/p' "$ROOT/scripts/setup-windows.ps1")"
[ -n "$VER" ] || { echo "No \$MoonoVer in scripts/setup-windows.ps1" >&2; exit 1; }
TAG="v$VER"
OUT="$ROOT/vendor/moono-release/windows-no-sky-$VER"

[ -d "$GAME/OxygenNotIncluded_Data/Managed" ] || { echo "ONI not found at $GAME (set ONI_GAME_DIR)" >&2; exit 1; }
git -C "$SRC" rev-parse -q --verify "refs/tags/$TAG" >/dev/null || git -C "$SRC" fetch -q origin tag "$TAG"

WORK="$(mktemp -d)"
cleanup() { git -C "$SRC" worktree remove --force "$WORK/src" 2>/dev/null || true; rm -rf "$WORK"; }
trap cleanup EXIT
git -C "$SRC" worktree add -q --detach "$WORK/src" "$TAG"
git -C "$WORK/src" apply "$PATCH"

echo "=== Building OniMoono.UnityEngine ($TAG + no-sky patch) ==="
DOTNET="$(cd "$ROOT" && mise which dotnet)"   # mise.toml's SDK; the worktree is outside it
(cd "$WORK/src" && "$DOTNET" build src/OniMoono.UnityEngine -c Release \
  -p:OniGameDir="$GAME" -p:MoonoRelease="$TAG" -v q -nologo "-clp:ErrorsOnly;NoSummary")

mkdir -p "$OUT"
cp "$WORK/src/out/bin/OniMoono.UnityEngine/release/OniMoono.UnityEngine.dll" "$OUT/"
(cd "$OUT" && sha256sum OniMoono.UnityEngine.dll > SHA256SUMS)
echo "=== Done: $OUT ==="
cat "$OUT/SHA256SUMS"
