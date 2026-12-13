#!/usr/bin/env bash
# Launch Oxygen Not Included via Moono with brutal-oni's PGO v5 SimDLL_Rust and OPT-0024 Moono tweaks.
# Uses your normal Steam account, saves, and mods.
# Set MOONO_SMOOTH_CAMERA=1 (or pass --smooth-camera on) to enable Moono's async smooth-camera thread
# (note: on Intel Iris Xe with --vsync-count 0, smooth-camera trades ~45% game-loop FPS for decoupled panning).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
SIMDLL="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS/target-pgo-use/release/libSimDLL.so"

# Prefer locally built Moono origin/master (includes 2341d3c2 rail heat fix + optional smooth-camera) when present
if [ -x "$ROOT/vendor/oni-moono/out/player/OniMoono" ]; then
  MOONO="$ROOT/vendor/oni-moono/out/player/OniMoono"
  EXTRA_MOONO_FLAGS=(--game-tweak off-screen-conveyors)
  if [ "${MOONO_SMOOTH_CAMERA:-0}" = "1" ]; then
    EXTRA_MOONO_FLAGS+=(--smooth-camera on)
  fi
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
