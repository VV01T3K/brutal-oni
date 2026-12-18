#!/usr/bin/env bash
# 100% Steam-detached, file-isolated Moono benchmark runner.
# - Overrides libsteam_api.so with the offline --dlc stub (zero Steam IPC, zero achievements, zero Workshop sync).
# - Runs in an isolated --run-home inside benchmarks/raw/ (never touches ~/.config/unity3d/Klei/Oxygen Not Included).
# - Launches silently on an empty Hyprland workspace (default: 9) with --vsync-count 0.
#
# Usage:
#   scripts/bench-moono.sh <save-path> [options]
# Options:
#   --name NAME          Output prefix (default: basename of save)
#   --speed 0|1|2        0=1x, 1=2x, 2=3x (default: 2)
#   --warmup SEC         Warmup seconds before recording (default: 5)
#   --duration SEC       Recording duration in seconds (default: 20)
#   --interval SEC       JSONL flush interval in seconds (default: 5)
#   --workspace N        Hyprland workspace (default: 9)
#   --simdll PATH        Optional native override for SimDLL
#   --moono PATH         Optional OniMoono executable override
#   --no-frame-stats     Omit --frame-stats (measures real-world FPS without Moono HUD overhead)
#   --env KEY=VAL        Extra environment variable passed to OniMoono (repeatable)
#   --extra-arg ARG      Extra arg passed to OniMoono (repeatable)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ONI_GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
if [ -x "$ROOT/vendor/oni-moono/out/player/OniMoono" ]; then
  MOONO_EXE="$ROOT/vendor/oni-moono/out/player/OniMoono"
else
  MOONO_EXE="$ROOT/vendor/moono-release/oni-moono/player/OniMoono"
fi
STUB="$ROOT/vendor/oni-moono/out/steamstub-dlc/libsteam_api.so"
BENCH_DLL="$ROOT/src/BrutalOni.BenchMod/bin/Release/netstandard2.1/BrutalOni.BenchMod.dll"

if [ $# -lt 1 ]; then
  echo "usage: $0 <save-path> [--name NAME] [--speed 0|1|2] [--warmup SEC] [--duration SEC] [--interval SEC] [--workspace N] [--simdll PATH]" >&2
  exit 2
fi

SAVE_SRC="$1"; shift
NAME="$(basename "$SAVE_SRC" .sav)"
SPEED=2
TURBO_SPEED=""
WARMUP=5
DURATION=20
INTERVAL=5
WORKSPACE=9
WIDTH=1280
HEIGHT=720
FLOAT=0
LIVE_STRESS=0
PERF_MOD=0
HOTSPOTS=0
FRAME_STATS=1
SIMDLL=""
EXTRA_ENVS=()
EXTRA_ARGS=()

while [ $# -gt 0 ]; do
  case "$1" in
    --name) NAME="$2"; shift 2 ;;
    --speed) SPEED="$2"; shift 2 ;;
    --turbo-speed) TURBO_SPEED="$2"; shift 2 ;;
    --warmup) WARMUP="$2"; shift 2 ;;
    --duration) DURATION="$2"; shift 2 ;;
    --interval) INTERVAL="$2"; shift 2 ;;
    --workspace) WORKSPACE="$2"; shift 2 ;;
    --width) WIDTH="$2"; shift 2 ;;
    --height) HEIGHT="$2"; shift 2 ;;
    --float) FLOAT=1; shift ;;
    --live-stress) LIVE_STRESS=1; shift ;;
    --perf) PERF_MOD=1; shift ;;
    --hotspots) HOTSPOTS=1; shift ;;
    --no-frame-stats) FRAME_STATS=0; shift ;;
    --moono) MOONO_EXE="$2"; shift 2 ;;
    --simdll) SIMDLL="$2"; shift 2 ;;
    --env) EXTRA_ENVS+=("$2"); shift 2 ;;
    --extra-arg) EXTRA_ARGS+=("$2"); shift 2 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
done

[ -f "$SAVE_SRC" ] || { echo "save not found: $SAVE_SRC" >&2; exit 1; }
[ -x "$MOONO_EXE" ] || { echo "OniMoono not found: $MOONO_EXE" >&2; exit 1; }
if [ -n "$SIMDLL" ]; then
  SIMDLL="$(readlink -f "$SIMDLL")"
  [ -f "$SIMDLL" ] || { echo "SimDLL not found: $SIMDLL" >&2; exit 1; }
fi

if [ ! -f "$STUB" ]; then
  STUB="$("$ROOT/vendor/oni-moono/tools/SteamStub/build.sh" --dlc)"
fi

if [ ! -f "$BENCH_DLL" ]; then
  (cd "$ROOT" && mise exec -- dotnet build src/BrutalOni.BenchMod/BrutalOni.BenchMod.csproj -c Release)
fi

TURBO_DLL="$ROOT/src/BrutalOni.TurboSpeed/bin/Release/netstandard2.1/BrutalOni.TurboSpeed.dll"
if [ -n "$TURBO_SPEED" ] && [ ! -f "$TURBO_DLL" ]; then
  (cd "$ROOT" && mise exec -- dotnet build src/BrutalOni.TurboSpeed/BrutalOni.TurboSpeed.csproj -c Release)
fi

RUN_DIR="$ROOT/benchmarks/raw/run-$NAME"
HOME_DIR="$RUN_DIR/home"
ONI_CFG="$HOME_DIR/config/unity3d/Klei/Oxygen Not Included"
MOD_DIR="$ONI_CFG/mods/Local/BrutalOni.BenchMod"
TURBO_MOD_DIR="$ONI_CFG/mods/Local/BrutalOni.TurboSpeed"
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

TURBO_JSON=""
TURBO_ENV=""
if [ -n "$TURBO_SPEED" ]; then
  mkdir -p "$TURBO_MOD_DIR"
  cp "$TURBO_DLL" "$TURBO_MOD_DIR/"
  cp "$ROOT/src/BrutalOni.TurboSpeed/bin/Release/netstandard2.1/mod.yaml" "$TURBO_MOD_DIR/"
  cp "$ROOT/src/BrutalOni.TurboSpeed/bin/Release/netstandard2.1/mod_info.yaml" "$TURBO_MOD_DIR/"
  TURBO_JSON=',
    {
      "label": {
        "distribution_platform": 0,
        "id": "BrutalOni.TurboSpeed",
        "title": "BrutalOni Turbo Speed (4x-10x)",
        "version": 1
      },
      "status": 1,
      "enabled": true,
      "enabledForDlc": ["", "EXPANSION1_ID"],
      "crash_count": 0,
      "reinstall_path": null,
      "staticID": "BrutalOni.TurboSpeed"
    }'
  TURBO_ENV="BRUTAL_ONI_TURBO_SPEED=$TURBO_SPEED"
fi

PERF_JSON=""
if [ "$PERF_MOD" = "1" ]; then
  PERF_DLL="$ROOT/src/BrutalOni.Perf/bin/Release/netstandard2.1/BrutalOni.Perf.dll"
  if [ ! -f "$PERF_DLL" ]; then
    (cd "$ROOT" && mise exec -- dotnet build src/BrutalOni.Perf/BrutalOni.Perf.csproj -c Release)
  fi
  PERF_MOD_DIR="$ONI_CFG/mods/Local/BrutalOni.Perf"
  mkdir -p "$PERF_MOD_DIR"
  cp "$PERF_DLL" "$PERF_MOD_DIR/"
  cp "$ROOT/src/BrutalOni.Perf/bin/Release/netstandard2.1/mod.yaml" "$PERF_MOD_DIR/"
  cp "$ROOT/src/BrutalOni.Perf/bin/Release/netstandard2.1/mod_info.yaml" "$PERF_MOD_DIR/"
  PERF_JSON=',
    {
      "label": {
        "distribution_platform": 0,
        "id": "BrutalOni.Perf",
        "title": "BrutalOni Perf (U60-766861)",
        "version": 1
      },
      "status": 1,
      "enabled": true,
      "enabledForDlc": ["", "EXPANSION1_ID"],
      "crash_count": 0,
      "reinstall_path": null,
      "staticID": "BrutalOni.Perf"
    }'
  # OPT-0024: enable Moono's safe opt-in fetch-by-cell & off-screen tweaks unless caller already passed --game-tweak
  HAS_TWEAK=0
  for a in "${EXTRA_ARGS[@]+"${EXTRA_ARGS[@]}"}"; do
    if [ "$a" = "--game-tweak" ]; then HAS_TWEAK=1; break; fi
  done
  if [ "$HAS_TWEAK" = "0" ]; then
    CONVEYOR_TWEAK="-off-screen-conveyors"
    if [[ "$MOONO_EXE" == *"/vendor/oni-moono/out/player/OniMoono" ]]; then
      CONVEYOR_TWEAK="off-screen-conveyors"
    fi
    EXTRA_ARGS+=(
      --game-tweak all
      --game-tweak fetch-by-cell
      --game-tweak "$CONVEYOR_TWEAK"
      --game-tweak off-world-fallers
      --game-tweak critter-needs-first
      --game-tweak -brain-rate
      --game-tweak -low-fps-timing
    )
  fi
fi

cat > "$ONI_CFG/mods/mods.json" <<JSON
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
    }${TURBO_JSON}${PERF_JSON}
  ]
}
JSON

printf 'strings: {}\nints:\n  ResolutionWidth: %s\n  ResolutionHeight: %s\n  RefreshRateNumerator: 60\n  RefreshRateDenominator: 1\n  FullScreen: 0\nfloats: {}\n' "$WIDTH" "$HEIGHT" > "$ONI_CFG/kplayerprefs.yaml"

OVERRIDE_ARGS=(--native-override "steam_api=$STUB")
if [ -n "$SIMDLL" ]; then
  OVERRIDE_ARGS+=(--native-override "SimDLL=$SIMDLL")
fi

STRESS_ENV=""
if [ "$LIVE_STRESS" = "1" ]; then
  STRESS_ENV="BRUTAL_ONI_LIVE_STRESS=1"
fi

HOTSPOTS_ENV=""
HOTSPOTS_FILE="$ROOT/benchmarks/raw/$NAME-hotspots.txt"
PATCH_DUMP_FILE="$ROOT/benchmarks/raw/$NAME-patches.txt"
if [ "$HOTSPOTS" = "1" ]; then
  rm -f "$HOTSPOTS_FILE" "$PATCH_DUMP_FILE"
  HOTSPOTS_ENV="BRUTAL_ONI_HOTSPOTS=1 BRUTAL_ONI_HOTSPOTS_OUT=$HOTSPOTS_FILE BRUTAL_ONI_PATCH_DUMP=$PATCH_DUMP_FILE BRUTAL_ONI_SHADOW_VERIFY=1"
fi

FRAME_STATS_ARG=""
if [ "$FRAME_STATS" = "1" ]; then
  FRAME_STATS_ARG="--frame-stats"
fi

WRAPPER="$RUN_DIR/launch.sh"
cat > "$WRAPPER" <<EOF
#!/usr/bin/env bash
unset SteamAppId SteamGameId STEAM_COMPAT_DATA_PATH SteamOverlayGameId
env \\
  ONI_HOST_NO_DIALOG=1 \\
  ${TURBO_ENV} \\
  ${STRESS_ENV} \\
  ${HOTSPOTS_ENV} \\
  ${EXTRA_ENVS[@]+"$(printf '%q ' "${EXTRA_ENVS[@]}")"} \\
  SIMDLL_LOG_DIR="$RUN_DIR" \\
  BRUTAL_ONI_AUTO_LOAD="$SAVE_DST" \\
  BRUTAL_ONI_AUTO_SPEED="$SPEED" \\
  BRUTAL_ONI_BENCH_WARMUP_SEC="$WARMUP" \\
  BRUTAL_ONI_BENCH_INTERVAL_SEC="$INTERVAL" \\
  BRUTAL_ONI_BENCH_DURATION_SEC="$DURATION" \\
  BRUTAL_ONI_AUTO_QUIT=1 \\
  BRUTAL_ONI_BENCH_OUT="$OUT_JSONL" \\
  timeout 180 "$MOONO_EXE" \\
    --game "$ONI_GAME" \\
    --run-home "$HOME_DIR" \\
    --no-focus --vsync-count 0 ${FRAME_STATS_ARG} --splash none --log-paths full \\
    -screen-width "$WIDTH" -screen-height "$HEIGHT" -screen-fullscreen 0 \\
    ${OVERRIDE_ARGS[@]+"$(printf '%q ' "${OVERRIDE_ARGS[@]}")"} \\
    ${EXTRA_ARGS[@]+"$(printf '%q ' "${EXTRA_ARGS[@]}")"} \\
    --log "$LOG_FILE" \\
    > "$RUN_DIR/stdout.log" 2>&1
echo \$? > "$DONE_FILE"
EOF
chmod +x "$WRAPPER"

HYPR_RULES="workspace ${WORKSPACE} silent"
if [ "$FLOAT" = "1" ]; then
  HYPR_RULES="${HYPR_RULES}; float; size ${WIDTH} ${HEIGHT}"
fi

echo "[bench-moono] Launching '$NAME' (${WIDTH}x${HEIGHT}, float=${FLOAT}, stress=${LIVE_STRESS}) on workspace $WORKSPACE..."
hyprctl eval "hl.dispatch(hl.dsp.exec_cmd(\"[${HYPR_RULES}] $WRAPPER\"))" >/dev/null

for _ in $(seq 1 185); do
  [ -f "$DONE_FILE" ] && break
  sleep 1
done

EXIT_CODE="$(cat "$DONE_FILE" 2>/dev/null || echo TIMEOUT)"
echo "[bench-moono] Finished '$NAME' with EXIT=$EXIT_CODE"
if [ -f "$OUT_JSONL" ]; then
  python3 - "$OUT_JSONL" <<'PY'
import json, sys, statistics
rows = [json.loads(line.lstrip('\ufeff')) for line in open(sys.argv[1], encoding='utf-8') if line.strip()]
steady = [r for r in rows if not r.get("paused") and r.get("frames", 0) > 5]
if not steady:
    print("No steady-state rows:", rows)
    sys.exit(0)
def avg(k): return statistics.mean(r[k] for r in steady)
print(f"Windows: {len(steady)} | Cycle: {steady[0]['cycle']}->{steady[-1]['cycle']} | Speed setting: {steady[0]['speed_setting']}x")
print(f"  Effective speed: {avg('effective_speed_x'):.3f}x  (min {min(r['effective_speed_x'] for r in steady):.3f}x, max {max(r['effective_speed_x'] for r in steady):.3f}x)")
print(f"  FPS:             {avg('fps'):.2f}  (frame avg {avg('frame_ms_avg'):.2f} ms, p95 {avg('frame_ms_p95'):.2f} ms)")
print(f"  SimEveryTick:    {avg('sim_every_tick_ms_avg'):.2f} ms/frame")
print(f"  UnsafeSim200ms:  {avg('unsafe_sim_200ms_avg'):.2f} ms/step  (StepTheSim native: {avg('step_the_sim_ms_avg'):.2f} ms/step)")
print(f"  BrainScheduler:  {avg('brains_ms_avg'):.2f} ms/frame")
PY
else
  echo "(no JSONL output; check $LOG_FILE)"
fi
