#!/usr/bin/env bash
# Reproducible one-command build & verification script for brutal-oni (ONI U60-766861).
# Builds:
#   1. All 8 C# Harmony mods (BrutalOni.BenchMod, BrutalOni.Bionics, BrutalOni.Bridge, BrutalOni.TurboSpeed, BrutalOni.Perf, BrutalOni.Sweepy, BrutalOni.MiniFridge, BrutalOni.QuietPens)
#   2. Moono's offline --dlc Steam stub (libsteam_api.so)
#   3. Native Linux SimDLL_Rust (--features d3-rayon, -C target-cpu=native, PGO if profdata exists)
#   4. Runs Rust c2_physics + c_simulation + d3_rayon unit tests
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SIMDLL_DIR="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS"

echo "=== [1/4] Building C# Harmony mods (.NET 10 via mise) ==="
mise exec -- dotnet build "$ROOT/src/BrutalOni.slnx" -c Release -v minimal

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
  mise exec -- cargo test --locked --features d3-rayon --lib c2_physics:: -- --test-threads=1 -q
  mise exec -- cargo test --locked --features d3-rayon --lib c_simulation:: -- --test-threads=1 -q
  mise exec -- cargo test --locked --features d3-rayon --lib d3_rayon:: -- --test-threads=1 -q
)

echo "=== [4/4] Building native Linux libSimDLL.so (d3-rayon + target-cpu=native) ==="
"$ROOT/scripts/build-simdll.sh"

echo "=== Build complete! ==="
