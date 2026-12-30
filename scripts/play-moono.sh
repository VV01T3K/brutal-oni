#!/usr/bin/env bash
# Launch Oxygen Not Included via Moono with brutal-oni's PGO v6 SimDLL_Rust and Moono game tweaks.
# Uses your normal Steam account, saves, and mods.
#
# Smooth camera modes (MOONO_SMOOTH_CAMERA, default: native when local patched Moono is built):
#   native    - Native C display thread + zero-lag hover cards + ONI_SMOOTH_CAMERA_NO_SKY=1 + margin off
#               (+60% faster than stock Moono smooth-camera on Intel Iris Xe)
#   presenter - Presenter-thread smooth camera (ONI_ASYNC_CAMERA_THREAD=0, margin off)
#               (smooth panning, ~3% FPS cost)
#   off       - Smooth camera disabled (max raw FPS; PGO v6: lumas 6x 75.03 FPS, ice-city 6x 45.53 FPS)
#   full      - Stock Moono smooth camera with sky separation + normal margin
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
SIMDLL="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS/target-pgo-use/release/libSimDLL.so"

# Prefer locally built patched Moono (includes NO_SKY + starmap-keys smooth-camera patches)
EXTRA_MOONO_FLAGS=()
if [ -x "$ROOT/vendor/oni-moono/out/player/OniMoono" ]; then
  MOONO="$ROOT/vendor/oni-moono/out/player/OniMoono"
  SC_MODE="${MOONO_SMOOTH_CAMERA:-native}"
  case "$SC_MODE" in
    native|1)
      export ONI_SMOOTH_CAMERA_NO_SKY=1
      EXTRA_MOONO_FLAGS+=(--smooth-camera on --smooth-camera-margin off)
      ;;
    presenter)
      export ONI_ASYNC_CAMERA_THREAD=0
      EXTRA_MOONO_FLAGS+=(--smooth-camera on --smooth-camera-margin off)
      ;;
    full)
      EXTRA_MOONO_FLAGS+=(--smooth-camera on)
      ;;
    off|0)
      EXTRA_MOONO_FLAGS+=(--smooth-camera off)
      ;;
    *)
      echo "Unknown MOONO_SMOOTH_CAMERA='$SC_MODE' (expected: native|presenter|off|full)" >&2
      exit 2
      ;;
  esac
else
  MOONO="$ROOT/vendor/moono-release/oni-moono/player/OniMoono"
fi

export ONI_HOST_NO_DIALOG=1
exec "$MOONO" \
  --game "$GAME" \
  --native-override "SimDLL=$SIMDLL" \
  --vsync-count 0 \
  --max-frame-rate 120 \
  --game-tweak all \
  --game-tweak -brain-rate \
  --game-tweak -low-fps-timing \
  --game-tweak -more-critter-turns \
  --game-tweak -keep-mods-after-crash \
  --game-tweak -sim-step-pace \
  "${EXTRA_MOONO_FLAGS[@]}" \
  "$@"
