#!/usr/bin/env bash
# Builds the Linux Moono player that play-moono.sh and bench-moono.sh prefer, with brutal-oni's
# smooth-camera patches (see build-moono-windows-patch.sh), for the Moono version setup-linux.sh pins.
# Needs a C compiler and the Vulkan headers (vulkan/vulkan.h).
# Run setup-linux.sh first, and run this again after each Moono version bump: the launch scripts pass
# tweak names that an older player refuses.
#
# Output: vendor/oni-moono/out/player/. The player it replaces is kept beside it as player-<version>.
#   scripts/build-moono-linux.sh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PATCHES=("$ROOT/patches/moono-smooth-camera-no-sky.patch" "$ROOT/patches/moono-smooth-camera-starmap-keys.patch")
GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
VER="$(sed -n 's/^MOONO_VER="\(.*\)"/\1/p' "$ROOT/scripts/setup-linux.sh")"
COMMIT="$(sed -n 's/^MOONO_COMMIT="\(.*\)"/\1/p' "$ROOT/scripts/setup-linux.sh")"
[ -n "$VER" ] && [ -n "$COMMIT" ] || { echo "No MOONO_VER or MOONO_COMMIT in scripts/setup-linux.sh" >&2; exit 1; }
[ -d "$ROOT/vendor/oni-moono/.git" ] || { echo "vendor/oni-moono is missing: run scripts/setup-linux.sh first" >&2; exit 1; }
[ -d "$GAME/OxygenNotIncluded_Data/Managed" ] || { echo "ONI not found at $GAME (set ONI_GAME_DIR)" >&2; exit 1; }
# Moono's native libraries come from the release, as building them needs Docker.
RELEASE="$ROOT/vendor/moono-release/oni-moono"
[ "$(cat "$RELEASE/.version" 2>/dev/null)" = "$VER" ] || { echo "Moono v$VER is not in $RELEASE: run scripts/setup-linux.sh first" >&2; exit 1; }
export ONI_NATIVE_LIBS="$RELEASE/player"
DOTNET="${DOTNET:-$(cd "$ROOT" && mise which dotnet 2>/dev/null || command -v dotnet)}"
OUT="$ROOT/vendor/oni-moono/out"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
"$ROOT/scripts/clone-moono.sh" "$VER" "$COMMIT" "$WORK/src"
for p in "${PATCHES[@]}"; do git -C "$WORK/src" apply "$p"; done

echo "=== Building Moono v$VER + brutal-oni smooth-camera patches ==="
# As Moono's own build.sh does, without its setup.sh, which would register this player with Steam.
export MOONO_TEST_HOOKS=0
(cd "$WORK/src" && "$DOTNET" build src/OniMoono.Host -c Release -r linux-x64 --self-contained true \
  -p:OniGameDir="$GAME" -v q -nologo "-clp:ErrorsOnly;NoSummary")
PLAYER="$WORK/src/out/bin/OniMoono.Host/release_linux-x64"
rm -f "$PLAYER"/FacadeGen*

HOST="$WORK/src/src/OniMoono.NativeHost"
mkdir "$WORK/host"
cp "$HOST"/*.c "$HOST"/*.h "$HOST/fonts_linux.S" "$HOST/exports_linux.list" "$HOST/build-linux.sh" \
  "$HOST"/fonts/*.ttf "$HOST/crash-moo.png" "$WORK/src/src/OniMoono.Host/Moo.ico" "$WORK/host/"
(cd "$WORK/host" && sh ./build-linux.sh)
cp "$WORK/host/OniMoono" "$PLAYER/OniMoono"
echo "$VER" > "$PLAYER/.version"

mkdir -p "$OUT"
if [ -d "$OUT/player" ]; then
  OLD="$OUT/player-$(cat "$OUT/player/.version" 2>/dev/null || date -r "$OUT/player" +%Y%m%d-%H%M%S)"
  [ -e "$OLD" ] && OLD="$(mktemp -u "$OLD.XXXXXX")"
  mv "$OUT/player" "$OLD"
  echo "  -> Kept the previous player: $OLD"
fi
cp -r "$PLAYER" "$OUT/player"
echo "=== Done: $OUT/player (v$VER) ==="
