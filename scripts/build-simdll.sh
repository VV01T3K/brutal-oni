#!/usr/bin/env bash
# Builds the native Linux libSimDLL.so that play-moono.sh loads (d3-rayon + target-cpu=native), with the
# newest PGO profile in benchmarks/raw/ if there is one. Used by setup-linux.sh and build-all.sh, which
# share target-pgo-use/, so neither replaces a PGO build with a plain one.
# PGO_PROFDATA=/path/to/merged.profdata overrides the profile.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SIMDLL_DIR="$ROOT/vendor/ONI-SimDLL_Rust/simDLL_RS_Kit/simDLL_RS"
CARGO=(cargo)
if command -v mise >/dev/null 2>&1; then CARGO=(mise exec -- cargo); fi

PROFILE=""
for p in "${PGO_PROFDATA:-}" "$ROOT"/benchmarks/raw/simdll-pgo-v{6,5,4}/merged.profdata; do
  if [ -f "$p" ]; then PROFILE="$p"; break; fi
done

FLAGS="-C target-cpu=native"
if [ -n "$PROFILE" ]; then
  echo "  -> Using PGO profdata: $PROFILE"
  FLAGS+=" -C profile-use=$PROFILE -C llvm-args=-pgo-warn-missing-function=false"
else
  echo "  -> No PGO profdata found; building without PGO"
fi

cd "$SIMDLL_DIR"
RUSTFLAGS="$FLAGS" "${CARGO[@]}" build --locked --release --features d3-rayon --target-dir target-pgo-use
ls -lh "$SIMDLL_DIR/target-pgo-use/release/libSimDLL.so"
