#!/usr/bin/env bash
# Reproducible one-command build & verification script for brutal-oni (ONI U60-766861).
# Builds:
#   1. All 4 C# Harmony mods (BrutalOni.BenchMod, BrutalOni.TurboSpeed, BrutalOni.Perf, BrutalOni.Sweepy)
#   2. Moono's offline --dlc Steam stub (libsteam_api.so)
#   3. Native Linux SimDLL_Rust (--features d3-rayon, -C target-cpu=native, PGO if profdata exists)
#   4. Runs Rust c2_physics + c_simulation + d3_rayon unit tests
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SIMDLL_DIR="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS"
PGO_PROF="${PGO_PROFDATA:-$ROOT/benchmarks/raw/simdll-pgo-v6/merged.profdata}"
if [ ! -f "$PGO_PROF" ] && [ -f "$ROOT/benchmarks/raw/simdll-pgo-v5/merged.profdata" ]; then
  PGO_PROF="$ROOT/benchmarks/raw/simdll-pgo-v5/merged.profdata"
fi
if [ ! -f "$PGO_PROF" ] && [ -f "$ROOT/benchmarks/raw/simdll-pgo-v4/merged.profdata" ]; then
  PGO_PROF="$ROOT/benchmarks/raw/simdll-pgo-v4/merged.profdata"
fi

echo "=== [1/4] Building C# Harmony mods (.NET 10 via mise) ==="
for proj in \
  "$ROOT/src/BrutalOni.BenchMod/BrutalOni.BenchMod.csproj" \
  "$ROOT/src/BrutalOni.TurboSpeed/BrutalOni.TurboSpeed.csproj" \
  "$ROOT/src/BrutalOni.Perf/BrutalOni.Perf.csproj" \
  "$ROOT/src/BrutalOni.Sweepy/BrutalOni.Sweepy.csproj"; do
  echo "  -> $(basename "$proj")"
  mise exec -- dotnet build "$proj" -c Release -v minimal
done

echo "=== [2/4] Ensuring offline --dlc Steam stub ==="
STUB="$ROOT/vendor/oni-moono/out/steamstub-dlc/libsteam_api.so"
if [ ! -f "$STUB" ]; then
  "$ROOT/vendor/oni-moono/tools/SteamStub/build.sh" --dlc
else
  echo "  -> Already built: $STUB"
fi

echo "=== [3/4] Running SimDLL_Rust unit tests ==="
(
  cd "$SIMDLL_DIR"
  mise exec -- cargo test --features d3-rayon --lib c2_physics:: -- --test-threads=1 -q
  mise exec -- cargo test --features d3-rayon --lib c_simulation:: -- --test-threads=1 -q
  mise exec -- cargo test --features d3-rayon --lib d3_rayon:: -- --test-threads=1 -q
)

echo "=== [4/4] Building native Linux libSimDLL.so (d3-rayon + target-cpu=native) ==="
(
  cd "$SIMDLL_DIR"
  if [ -f "$PGO_PROF" ]; then
    echo "  -> Using PGO profdata: $PGO_PROF"
    RUSTFLAGS="-C target-cpu=native -C profile-use=$PGO_PROF -C llvm-args=-pgo-warn-missing-function=false" \
      mise exec -- cargo build --release --features d3-rayon --target-dir target-pgo-use
    OUT="$SIMDLL_DIR/target-pgo-use/release/libSimDLL.so"
  else
    echo "  -> No PGO profdata found; building non-PGO target-cpu=native release"
    RUSTFLAGS="-C target-cpu=native" \
      mise exec -- cargo build --release --features d3-rayon --target-dir target-pgo-use
    OUT="$SIMDLL_DIR/target-pgo-use/release/libSimDLL.so"
  fi
  ls -lh "$OUT"
)

echo "=== Build complete! ==="
