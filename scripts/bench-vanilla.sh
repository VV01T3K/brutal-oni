#!/usr/bin/env bash
# 100% Steam-detached, file-isolated VANILLA Unity ONI benchmark runner.
# - Builds a symlinked copy of the ONI game folder in benchmarks/raw/vanilla-game/
#   replacing ONLY libsteam_api.so with Moono's offline --dlc stub (never touches Steam install).
# - Isolates HOME / XDG_CONFIG_HOME inside benchmarks/raw/run-vanilla-<name>/home
#   (never touches ~/.config/unity3d/Klei/Oxygen Not Included or Steam achievements).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ONI_GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
STUB="$ROOT/vendor/oni-moono/out/steamstub-dlc/libsteam_api.so"
BENCH_DLL="$ROOT/src/BrutalOni.BenchMod/bin/Release/netstandard2.1/BrutalOni.BenchMod.dll"

if [ $# -lt 1 ]; then
  echo "usage: $0 <save-path> [--name NAME] [--speed 0|1|2] [--warmup SEC] [--duration SEC] [--workspace N] [--float] [--width W] [--height H]" >&2
  exit 2
fi

SAVE_SRC="$1"; shift
NAME="vanilla-$(basename "$SAVE_SRC" .sav)"
SPEED=2
WARMUP=5
DURATION=20
INTERVAL=5
WORKSPACE=9
WIDTH=640
HEIGHT=360
FLOAT=1

while [ $# -gt 0 ]; do
  case "$1" in
    --name) NAME="$2"; shift 2 ;;
    --speed) SPEED="$2"; shift 2 ;;
    --warmup) WARMUP="$2"; shift 2 ;;
    --duration) DURATION="$2"; shift 2 ;;
    --interval) INTERVAL="$2"; shift 2 ;;
    --workspace) WORKSPACE="$2"; shift 2 ;;
    --width) WIDTH="$2"; shift 2 ;;
    --height) HEIGHT="$2"; shift 2 ;;
    --float) FLOAT=1; shift ;;
    --tiled) FLOAT=0; shift ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
done

[ -f "$SAVE_SRC" ] || { echo "save not found: $SAVE_SRC" >&2; exit 1; }
[ -f "$STUB" ] || STUB="$("$ROOT/vendor/oni-moono/tools/SteamStub/build.sh" --dlc)"
[ -f "$BENCH_DLL" ] || (cd "$ROOT" && mise exec -- dotnet build src/BrutalOni.BenchMod/BrutalOni.BenchMod.csproj -c Release)

# Prepare symlinked vanilla game dir with offline Steam stub
VGAME="$ROOT/benchmarks/raw/vanilla-game"
rm -rf "$VGAME"
mkdir -p "$VGAME/OxygenNotIncluded_Data/Plugins/AnyCPU"
for item in "$ONI_GAME"/*; do
  base="$(basename "$item")"
  if [ "$base" = "OxygenNotIncluded_Data" ]; then
    continue
  elif [ "$base" = "OxygenNotIncluded" ]; then
    cp -p "$item" "$VGAME/$base"
  else
    ln -s "$item" "$VGAME/$base"
  fi
done
for item in "$ONI_GAME/OxygenNotIncluded_Data"/*; do
  base="$(basename "$item")"
  if [ "$base" = "Plugins" ]; then
    continue
  fi
  ln -s "$item" "$VGAME/OxygenNotIncluded_Data/$base"
done
for item in "$ONI_GAME/OxygenNotIncluded_Data/Plugins"/*; do
  base="$(basename "$item")"
  if [ "$base" = "AnyCPU" ]; then
    continue
  fi
  ln -s "$item" "$VGAME/OxygenNotIncluded_Data/Plugins/$base"
done
for item in "$ONI_GAME/OxygenNotIncluded_Data/Plugins/AnyCPU"/*; do
  base="$(basename "$item")"
  if [ "$base" = "libsteam_api.so" ]; then
    ln -s "$STUB" "$VGAME/OxygenNotIncluded_Data/Plugins/AnyCPU/libsteam_api.so"
  else
    ln -s "$item" "$VGAME/OxygenNotIncluded_Data/Plugins/AnyCPU/$base"
  fi
done

RUN_DIR="$ROOT/benchmarks/raw/run-$NAME"
HOME_DIR="$RUN_DIR/home"
ONI_CFG="$HOME_DIR/.config/unity3d/Klei/Oxygen Not Included"
MOD_DIR="$ONI_CFG/mods/Local/BrutalOni.BenchMod"
SAVE_DST="$ONI_CFG/save_files/bench/$NAME.sav"
OUT_JSONL="$ROOT/benchmarks/raw/$NAME.jsonl"
LOG_FILE="$ROOT/benchmarks/raw/$NAME.log"
DONE_FILE="$RUN_DIR/done"

rm -rf "$RUN_DIR" "$OUT_JSONL"
mkdir -p "$MOD_DIR" "$(dirname "$SAVE_DST")"

cp "$BENCH_DLL" "$MOD_DIR/"
cp "$ROOT/src/BrutalOni.BenchMod/bin/Release/netstandard2.1/mod.yaml" "$MOD_DIR/"
cp "$ROOT/src/BrutalOni.BenchMod/bin/Release/netstandard2.1/mod_info.yaml" "$MOD_DIR/"
cp "$SAVE_SRC" "$SAVE_DST"
chmod 644 "$SAVE_DST"

cat > "$ONI_CFG/mods/mods.json" <<'JSON'
{
  "version": 1,
  "mods": [
    {
      "label": {
        "distribution_platform": 0,
        "id": "BrutalOni.BenchMod",
        "title": "BrutalOni Benchmark Harness",
        "version": 1
      },
      "status": 1,
      "enabled": true,
      "enabledForDlc": ["", "EXPANSION1_ID"],
      "crash_count": 0,
      "reinstall_path": null,
      "staticID": "BrutalOni.BenchMod"
    }
  ]
}
JSON

printf 'strings: {}\nints:\n  ResolutionWidth: %s\n  ResolutionHeight: %s\n  RefreshRateNumerator: 60\n  RefreshRateDenominator: 1\n  FullScreen: 0\nfloats: {}\n' "$WIDTH" "$HEIGHT" > "$ONI_CFG/kplayerprefs.yaml"

WRAPPER="$RUN_DIR/launch.sh"
cat > "$WRAPPER" <<EOF
#!/usr/bin/env bash
unset SteamAppId SteamGameId STEAM_COMPAT_DATA_PATH SteamOverlayGameId
env \
  vblank_mode=0 \
  __GL_SYNC_TO_VBLANK=0 \
  MESA_VK_WSI_PRESENT_MODE=immediate \
  HOME="$HOME_DIR" \
  XDG_CONFIG_HOME="$HOME_DIR/.config" \
  XDG_DATA_HOME="$HOME_DIR/.local/share" \
  BRUTAL_ONI_AUTO_LOAD="$SAVE_DST" \
  BRUTAL_ONI_AUTO_SPEED="$SPEED" \
  BRUTAL_ONI_BENCH_WARMUP_SEC="$WARMUP" \
  BRUTAL_ONI_BENCH_INTERVAL_SEC="$INTERVAL" \
  BRUTAL_ONI_BENCH_DURATION_SEC="$DURATION" \
  BRUTAL_ONI_AUTO_QUIT=1 \
  BRUTAL_ONI_BENCH_OUT="$OUT_JSONL" \
  timeout 180 "$VGAME/OxygenNotIncluded" \
    -screen-width "$WIDTH" -screen-height "$HEIGHT" -screen-fullscreen 0 \
    -logFile "$LOG_FILE" \
    > "$RUN_DIR/stdout.log" 2>&1
echo \$? > "$DONE_FILE"
EOF
chmod +x "$WRAPPER"

HYPR_RULES="workspace ${WORKSPACE} silent"
if [ "$FLOAT" = "1" ]; then
  HYPR_RULES="${HYPR_RULES}; float; size ${WIDTH} ${HEIGHT}"
fi

echo "[bench-vanilla] Launching '$NAME' (${WIDTH}x${HEIGHT}, float=${FLOAT}) on workspace $WORKSPACE..."
hyprctl eval "hl.dispatch(hl.dsp.exec_cmd(\"[${HYPR_RULES}] $WRAPPER\"))" >/dev/null

for _ in $(seq 1 185); do
  [ -f "$DONE_FILE" ] && break
  sleep 1
done

EXIT_CODE="$(cat "$DONE_FILE" 2>/dev/null || echo TIMEOUT)"
echo "[bench-vanilla] Finished '$NAME' with EXIT=$EXIT_CODE"
if [ -f "$OUT_JSONL" ]; then
  python3 - "$OUT_JSONL" <<'PY'
import json, sys, statistics
rows = [json.loads(line.lstrip('\ufeff')) for line in open(sys.argv[1], encoding='utf-8') if line.strip()]
steady = [r for r in rows if not r.get("paused") and r.get("frames", 0) > 2]
if not steady:
    print("No steady-state rows:", rows)
    sys.exit(0)
def avg(k): return statistics.mean(r[k] for r in steady)
print(f"Windows: {len(steady)} | Runtime: {steady[0]['runtime']} | Cycle: {steady[0]['cycle']}->{steady[-1]['cycle']} | Speed: {steady[0]['speed_setting']}x")
print(f"  Effective speed: {avg('effective_speed_x'):.3f}x  (min {min(r['effective_speed_x'] for r in steady):.3f}x, max {max(r['effective_speed_x'] for r in steady):.3f}x)")
print(f"  FPS:             {avg('fps'):.2f}  (frame avg {avg('frame_ms_avg'):.2f} ms, p95 {avg('frame_ms_p95'):.2f} ms)")
print(f"  SimEveryTick:    {avg('sim_every_tick_ms_avg'):.2f} ms/frame")
print(f"  UnsafeSim200ms:  {avg('unsafe_sim_200ms_avg'):.2f} ms/step  (StepTheSim native: {avg('step_the_sim_ms_avg'):.2f} ms/step)")
print(f"  BrainScheduler:  {avg('brains_ms_avg'):.2f} ms/frame")
PY
else
  echo "(no JSONL output; check $LOG_FILE)"
fi
