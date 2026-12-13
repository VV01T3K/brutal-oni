#!/usr/bin/env bash
# Launch Oxygen Not Included via Moono with brutal-oni's PGO v5 SimDLL_Rust and OPT-0024 Moono tweaks.
# Uses your normal Steam account, saves, and mods.
#
# Smooth camera modes (MOONO_SMOOTH_CAMERA, default: native when local origin/master Moono is built):
#   native    - Native C display thread + zero-lag hover cards + ONI_SMOOTH_CAMERA_NO_SKY=1 + margin off
#               (lumas 6x: 55.72 FPS, ice-city 6x: 33.88 FPS — +60% faster than stock Moono smooth-camera)
#   presenter - Presenter-thread smooth camera (ONI_ASYNC_CAMERA_THREAD=0, margin off)
#               (lumas 6x: 67.32 FPS, ice-city 6x: 37.08 FPS — smooth panning, ~3% FPS cost)
#   off       - Smooth camera disabled (max raw FPS: lumas 6x: 69.55 FPS, ice-city 6x: 41.47 FPS)
#   full      - Stock Moono smooth camera with sky separation + normal margin (lumas 6x: 34.75 FPS)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
SIMDLL="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS/target-pgo-use/release/libSimDLL.so"

# Prefer locally built Moono origin/master (includes 2341d3c2 rail heat fix + smooth-camera + NO_SKY patch)
if [ -x "$ROOT/vendor/oni-moono/out/player/OniMoono" ]; then
  MOONO="$ROOT/vendor/oni-moono/out/player/OniMoono"
  EXTRA_MOONO_FLAGS=(--game-tweak off-screen-conveyors)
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
  EXTRA_MOONO_FLAGS=(--game-tweak -off-screen-conveyors)
fi

export ONI_HOST_NO_DIALOG=1
exec "$MOONO" \
  --game "$GAME" \
  --native-override "SimDLL=$SIMDLL" \
  --vsync-count 0 \
  --max-frame-rate 120 \
  --game-tweak all \
  --game-tweak fetch-by-cell \
  --game-tweak off-world-fallers \
  --game-tweak critter-needs-first \
  "${EXTRA_MOONO_FLAGS[@]}" \
  "$@"
