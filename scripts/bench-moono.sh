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
#   --extra-arg ARG      Extra arg passed to OniMoono (repeatable)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ONI_GAME="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
MOONO_EXE="$ROOT/vendor/moono-release/oni-moono/player/OniMoono"
STUB="$ROOT/vendor/oni-moono/out/steamstub-dlc/libsteam_api.so"
BENCH_DLL="$ROOT/src/BrutalOni.BenchMod/bin/Release/netstandard2.1/BrutalOni.BenchMod.dll"

if [ $# -lt 1 ]; then
  echo "usage: $0 <save-path> [--name NAME] [--speed 0|1|2] [--warmup SEC] [--duration SEC] [--interval SEC] [--workspace N] [--simdll PATH]" >&2
  exit 2
fi

SAVE_SRC="$1"; shift
NAME="$(basename "$SAVE_SRC" .sav)"
SPEED=2
WARMUP=5
DURATION=20
INTERVAL=5
WORKSPACE=9
SIMDLL=""
EXTRA_ARGS=()

while [ $# -gt 0 ]; do
  case "$1" in
    --name) NAME="$2"; shift 2 ;;
    --speed) SPEED="$2"; shift 2 ;;
    --warmup) WARMUP="$2"; shift 2 ;;
    --duration) DURATION="$2"; shift 2 ;;
    --interval) INTERVAL="$2"; shift 2 ;;
    --workspace) WORKSPACE="$2"; shift 2 ;;
    --simdll) SIMDLL="$2"; shift 2 ;;
    --extra-arg) EXTRA_ARGS+=("$2"); shift 2 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
done

[ -f "$SAVE_SRC" ] || { echo "save not found: $SAVE_SRC" >&2; exit 1; }
[ -x "$MOONO_EXE" ] || { echo "OniMoono not found: $MOONO_EXE" >&2; exit 1; }

if [ ! -f "$STUB" ]; then
  STUB="$("$ROOT/vendor/oni-moono/tools/SteamStub/build.sh" --dlc)"
fi

if [ ! -f "$BENCH_DLL" ]; then
  (cd "$ROOT" && mise exec -- dotnet build src/BrutalOni.BenchMod/BrutalOni.BenchMod.csproj -c Release)
fi

RUN_DIR="$ROOT/benchmarks/raw/run-$NAME"
HOME_DIR="$RUN_DIR/home"
ONI_CFG="$HOME_DIR/config/unity3d/Klei/Oxygen Not Included"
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

printf 'strings: {}\nints:\n  ResolutionWidth: 1280\n  ResolutionHeight: 720\n  RefreshRateNumerator: 60\n  RefreshRateDenominator: 1\n  FullScreen: 0\nfloats: {}\n' > "$ONI_CFG/kplayerprefs.yaml"

OVERRIDE_ARGS=(--native-override "steam_api=$STUB")
if [ -n "$SIMDLL" ]; then
  OVERRIDE_ARGS+=(--native-override "SimDLL=$SIMDLL")
fi

WRAPPER="$RUN_DIR/launch.sh"
cat > "$WRAPPER" <<EOF
#!/usr/bin/env bash
unset SteamAppId SteamGameId STEAM_COMPAT_DATA_PATH SteamOverlayGameId
env \
  BRUTAL_ONI_AUTO_LOAD="$SAVE_DST" \
  BRUTAL_ONI_AUTO_SPEED="$SPEED" \
  BRUTAL_ONI_BENCH_WARMUP_SEC="$WARMUP" \
  BRUTAL_ONI_BENCH_INTERVAL_SEC="$INTERVAL" \
  BRUTAL_ONI_BENCH_DURATION_SEC="$DURATION" \
  BRUTAL_ONI_AUTO_QUIT=1 \
  BRUTAL_ONI_BENCH_OUT="$OUT_JSONL" \
  timeout 180 "$MOONO_EXE" \
    --game "$ONI_GAME" \
    --run-home "$HOME_DIR" \
    --no-focus --vsync-count 0 --frame-stats --splash none --log-paths full \
    -screen-width 1280 -screen-height 720 -screen-fullscreen 0 \
    ${OVERRIDE_ARGS[@]+"$(printf '%q ' "${OVERRIDE_ARGS[@]}")"} \
    ${EXTRA_ARGS[@]+"$(printf '%q ' "${EXTRA_ARGS[@]}")"} \
    --log "$LOG_FILE" \
    > "$RUN_DIR/stdout.log" 2>&1
echo \$? > "$DONE_FILE"
EOF
chmod +x "$WRAPPER"

echo "[bench-moono] Launching '$NAME' (offline Steam stub, isolated home) silently on workspace $WORKSPACE..."
hyprctl eval "hl.dispatch(hl.dsp.exec_cmd(\"[workspace ${WORKSPACE} silent] $WRAPPER\"))" >/dev/null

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
