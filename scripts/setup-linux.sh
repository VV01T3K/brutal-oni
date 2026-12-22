#!/usr/bin/env bash
# Fresh-machine Linux bootstrap for brutal-oni (ONI build 766861 + Moono v2026.12.20.02 + SimDLL_Rust RC-4.4 + OPT-0001..0035).
# Prerequisites: git, curl, python3, dotnet SDK (10+), rust/cargo (stable).
# Usage:
#   ./scripts/setup-linux.sh [--install-mods] [--oni-dir /path/to/OxygenNotIncluded]
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ONI_GAME_DIR="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
MOONO_VER="2026.12.20.02"
SIMDLL_REPO="https://github.com/KeringFa/ONI-SimDLL_Rust.git"
SIMDLL_COMMIT="1f222992bde3f85dc6980d55c0a0acfd67909b83"
PATCH_FILE="$ROOT/patches/simdll-rust-rc44-opt0006-0035.patch"
INSTALL_MODS=0

while [ $# -gt 0 ]; do
  case "$1" in
    --install-mods) INSTALL_MODS=1; shift ;;
    --oni-dir) ONI_GAME_DIR="$2"; shift 2 ;;
    *) echo "Unknown arg: $1" >&2; exit 2 ;;
  esac
done

export ONI_GAME_DIR
[ -f "$ONI_GAME_DIR/OxygenNotIncluded_Data/Managed/Assembly-CSharp.dll" ] || {
  echo "ERROR: ONI not found at $ONI_GAME_DIR (pass --oni-dir /path/to/OxygenNotIncluded)" >&2
  exit 1
}

DOTNET=(dotnet)
CARGO=(cargo)
if command -v mise >/dev/null 2>&1 && [ -f "$ROOT/mise.toml" ]; then
  DOTNET=(mise exec -- dotnet)
  CARGO=(mise exec -- cargo)
fi

echo "=== [1/4] Downloading & SHA-256 verifying ONI Moono v${MOONO_VER} (Linux) ==="
REL="$ROOT/vendor/moono-release"
mkdir -p "$REL"
if [[ ! -x "$REL/oni-moono/player/OniMoono" || ! -f "$REL/oni-moono/.version" || $(<"$REL/oni-moono/.version") != "$MOONO_VER" ]]; then
  stage=$(mktemp -d "$REL/install.XXXXXXXX")
  trap 'rm -rf "$stage"' EXIT
  BASE_URL="https://github.com/tigin-backwards/oni-moono/releases/download/v${MOONO_VER}"
  curl -fsSL -o "$REL/oni-moono-${MOONO_VER}-linux-x64.zip" "$BASE_URL/oni-moono-${MOONO_VER}-linux-x64.zip"
  curl -fsSL -o "$REL/oni-moono-${MOONO_VER}-linux-x64.SHA256SUMS" "$BASE_URL/oni-moono-${MOONO_VER}-linux-x64.SHA256SUMS"
  python3 -m zipfile -e "$REL/oni-moono-${MOONO_VER}-linux-x64.zip" "$stage"
  (cd "$stage/oni-moono" && sha256sum -c "$REL/oni-moono-${MOONO_VER}-linux-x64.SHA256SUMS" --quiet)
  chmod +x "$stage/oni-moono/player/OniMoono"
  echo "$MOONO_VER" > "$stage/oni-moono/.version"
  if [ -d "$REL/oni-moono" ]; then
    mv "$REL/oni-moono" "$(mktemp -d "$REL/previous.XXXXXXXX")/"
  fi
  mv "$stage/oni-moono" "$REL/"
  echo "  -> Verified Moono v${MOONO_VER}"
else
  echo "  -> Already installed: $REL/oni-moono/player/OniMoono"
fi

echo "=== [2/4] Cloning ONI-SimDLL_Rust (RC-4.4) & applying brutal-oni patch ==="
SIMDLL_ROOT="$ROOT/vendor/ONI-SimDLL_Rust"
if [ ! -d "$SIMDLL_ROOT/.git" ]; then
  git clone "$SIMDLL_REPO" "$SIMDLL_ROOT"
  git -C "$SIMDLL_ROOT" checkout "$SIMDLL_COMMIT"
  git -C "$SIMDLL_ROOT" apply "$PATCH_FILE"
  echo "  -> Applied $(basename "$PATCH_FILE")"
else
  echo "  -> Already cloned: $SIMDLL_ROOT"
fi

echo "=== [3/4] Building native Linux libSimDLL.so (d3-rayon + target-cpu=native) ==="
SIMDLL_CRATE="$SIMDLL_ROOT/simDLL_RS_Kit/simDLL_RS"
(
  cd "$SIMDLL_CRATE"
  RUSTFLAGS="-C target-cpu=native" "${CARGO[@]}" build --release --features d3-rayon --target-dir target-pgo-use
)
ls -lh "$SIMDLL_CRATE/target-pgo-use/release/libSimDLL.so"

echo "=== [4/4] Building C# Harmony mods ==="
for proj in \
  "$ROOT/src/BrutalOni.BenchMod/BrutalOni.BenchMod.csproj" \
  "$ROOT/src/BrutalOni.TurboSpeed/BrutalOni.TurboSpeed.csproj" \
  "$ROOT/src/BrutalOni.Perf/BrutalOni.Perf.csproj" \
  "$ROOT/src/BrutalOni.Sweepy/BrutalOni.Sweepy.csproj"; do
  "${DOTNET[@]}" build "$proj" -c Release -v minimal
done

if [ "$INSTALL_MODS" = "1" ]; then
  MODS_LOCAL="$HOME/.config/unity3d/Klei/Oxygen Not Included/mods/Local"
  for mod in BrutalOni.TurboSpeed BrutalOni.Perf BrutalOni.Sweepy; do
    mkdir -p "$MODS_LOCAL/$mod"
    cp "$ROOT/src/$mod/bin/Release/netstandard2.1/"{"$mod.dll",mod.yaml,mod_info.yaml} "$MODS_LOCAL/$mod/"
    echo "  -> Installed $mod to $MODS_LOCAL/$mod"
  done
fi

echo ""
echo "=== Setup complete! ==="
echo "Run directly:  $ROOT/scripts/play-moono.sh"
echo "Or Steam Launch Options:"
echo "  ONI_HOST_NO_DIALOG=1 \"$REL/oni-moono/player/OniMoono\" --native-override \"SimDLL=$SIMDLL_CRATE/target-pgo-use/release/libSimDLL.so\" --vsync-count 0 --max-frame-rate 120 --game-tweak all --game-tweak -brain-rate --game-tweak -low-fps-timing -- %command%"
