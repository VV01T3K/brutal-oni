#!/usr/bin/env bash
# Launch Oxygen Not Included via Moono with brutal-oni's PGO v4 SimDLL_Rust and OPT-0024 Moono tweaks.
# Uses your normal Steam account, saves, and mods.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MOONO="$ROOT/vendor/moono-release/oni-moono/player/OniMoono"
GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
SIMDLL="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS/target-pgo-use/release/libSimDLL.so"

export ONI_HOST_NO_DIALOG=1
exec "$MOONO" \
  --game "$GAME" \
  --native-override "SimDLL=$SIMDLL" \
  --vsync-count 0 \
  --max-frame-rate 120 \
  --game-tweak all \
  --game-tweak fetch-by-cell \
  --game-tweak -off-screen-conveyors \
  --game-tweak off-world-fallers \
  --game-tweak critter-needs-first \
  "$@"
