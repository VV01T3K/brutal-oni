#!/usr/bin/env bash
# Launch Oxygen Not Included via Moono with brutal-oni's PGO v4 SimDLL_Rust and OPT-0024 Moono tweaks.
# Uses your normal Steam account, saves, and mods.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
SIMDLL="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS/target-pgo-use/release/libSimDLL.so"

# Prefer locally built Moono origin/master (includes smooth-camera + 2341d3c2 rail heat fix) when present
if [ -x "$ROOT/vendor/oni-moono/out/player/OniMoono" ]; then
  MOONO="$ROOT/vendor/oni-moono/out/player/OniMoono"
  EXTRA_MOONO_FLAGS=(--smooth-camera on --game-tweak off-screen-conveyors)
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
