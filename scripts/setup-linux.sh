#!/usr/bin/env bash
# Fresh-machine Linux bootstrap for brutal-oni (ONI build 766861 + Moono v2026.12.25.01 + SimDLL_Rust RC-4.4 + OPT-0001..0035).
# Prerequisites: git, curl, python3, C compiler (cc), dotnet SDK (10+), rust/cargo (stable).
# Usage:
#   ./scripts/setup-linux.sh [--install-mods] [--oni-dir /path/to/OxygenNotIncluded]
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ONI_GAME_DIR="${ONI_GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/OxygenNotIncluded}"
MOONO_VER="2026.12.25.01"
# Bump these with MOONO_VER, once `gh attestation verify <zip> -R tigin-backwards/oni-moono` passes.
MOONO_COMMIT="7fca9cd2ec64c0e6d2b8346e10fb9a76ab481fe4"
MOONO_ZIP_SHA256="c9ce4ec526af4895cef0fa468ca405da7da52c00ecc0d5bd8e789f39d486bd89"
# Microsoft's .NET runtime, put into the Moono release when that bundles an older one (security fixes).
NET_VER="10.0.16"
NET_NUPKG_SHA256="6a811607ee89e2927046bf0786cf8c8d0acbb884dbd2a6606cac3ad6f0ba234d"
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
if command -v mise >/dev/null 2>&1 && [ -f "$ROOT/mise.toml" ]; then
  DOTNET=(mise exec -- dotnet)
fi

echo "=== [1/5] Downloading & SHA-256 verifying ONI Moono v${MOONO_VER} (Linux) ==="
REL="$ROOT/vendor/moono-release"
mkdir -p "$REL"
if [[ ! -x "$REL/oni-moono/player/OniMoono" || ! -f "$REL/oni-moono/.version" || $(<"$REL/oni-moono/.version") != "$MOONO_VER" ]]; then
  stage=$(mktemp -d "$REL/install.XXXXXXXX")
  trap 'rm -rf "$stage"' EXIT
  BASE_URL="https://github.com/tigin-backwards/oni-moono/releases/download/v${MOONO_VER}"
  curl -fsSL -o "$REL/oni-moono-${MOONO_VER}-linux-x64.zip" "$BASE_URL/oni-moono-${MOONO_VER}-linux-x64.zip"
  echo "$MOONO_ZIP_SHA256  $REL/oni-moono-${MOONO_VER}-linux-x64.zip" | sha256sum -c --quiet
  python3 -m zipfile -e "$REL/oni-moono-${MOONO_VER}-linux-x64.zip" "$stage"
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

PLAYER="$REL/oni-moono/player"
NET_PACK="Microsoft.NETCore.App.Runtime.linux-x64"
BUNDLED_NET="$(grep -oPm1 "runtimepack\.$NET_PACK/\K[0-9.]+" "$PLAYER/OniMoono.deps.json")"
if [ "$BUNDLED_NET" != "$NET_VER" ] && [ "$(printf '%s\n' "$BUNDLED_NET" "$NET_VER" | sort -V | tail -1)" = "$NET_VER" ]; then
  net=$(mktemp -d "$REL/dotnet.XXXXXXXX")
  trap 'rm -rf "${stage:-}" "$net"' EXIT
  curl -fsSL -o "$net/net.nupkg" "https://api.nuget.org/v3-flatcontainer/${NET_PACK,,}/$NET_VER/${NET_PACK,,}.$NET_VER.nupkg"
  echo "$NET_NUPKG_SHA256  $net/net.nupkg" | sha256sum -c --quiet
  python3 -m zipfile -e "$net/net.nupkg" "$net/pack"
  # Only the files deps.json takes from the runtime: Moono replaces some of .NET's own, such as
  # System.Runtime.Serialization.Formatters.dll, whose stock copy crashes the game.
  python3 - "$PLAYER" "$net/pack/runtimes/linux-x64" <<'PY'
import json, os, shutil, sys
player, pack = sys.argv[1:]
deps = json.load(open(f"{player}/OniMoono.deps.json"))
libraries = next(t for t in deps["targets"].values() if t)
runtime = next(v for k, v in libraries.items() if k.startswith("runtimepack.Microsoft.NETCore.App.Runtime."))
for kind, folder in (("runtime", "lib/net10.0"), ("native", "native")):
    for name in runtime[kind]:
        # A new file, not a write into the old one, which a running game may have mapped.
        os.remove(f"{player}/{name}")
        shutil.copyfile(f"{pack}/{folder}/{name}", f"{player}/{name}")
PY
  chmod +x "$PLAYER/createdump"
  sed -i "s/\"version\": \"$BUNDLED_NET\"/\"version\": \"$NET_VER\"/" "$PLAYER/OniMoono.runtimeconfig.json"
  sed -i "/runtimepack\.$NET_PACK/s/$BUNDLED_NET/$NET_VER/" "$PLAYER/OniMoono.deps.json"
  echo "  -> Updated Moono's .NET runtime from $BUNDLED_NET to $NET_VER"
fi

echo "=== [2/5] Building Moono's offline Steam stub (for benchmarks and build-all.sh) ==="
# From Moono's own source at the release tag. Live play does not use it.
MOONO_SRC="$ROOT/vendor/oni-moono"
if [ ! -d "$MOONO_SRC/.git" ]; then
  "$ROOT/scripts/clone-moono.sh" "$MOONO_VER" "$MOONO_COMMIT" "$MOONO_SRC"
fi
if [ ! -f "$MOONO_SRC/out/steamstub-dlc/libsteam_api.so" ]; then
  "$MOONO_SRC/tools/SteamStub/build.sh" --dlc
else
  echo "  -> Already built: $MOONO_SRC/out/steamstub-dlc/libsteam_api.so"
fi

echo "=== [3/5] Cloning ONI-SimDLL_Rust (RC-4.4) & applying brutal-oni patch ==="
SIMDLL_ROOT="$ROOT/vendor/ONI-SimDLL_Rust"
if [ ! -d "$SIMDLL_ROOT/.git" ]; then
  git clone "$SIMDLL_REPO" "$SIMDLL_ROOT"
  git -C "$SIMDLL_ROOT" checkout "$SIMDLL_COMMIT"
  git -C "$SIMDLL_ROOT" apply "$PATCH_FILE"
  echo "  -> Applied $(basename "$PATCH_FILE")"
else
  echo "  -> Already cloned: $SIMDLL_ROOT"
fi

echo "=== [4/5] Building native Linux libSimDLL.so (d3-rayon + target-cpu=native) ==="
SIMDLL_CRATE="$SIMDLL_ROOT/simDLL_RS_Kit/simDLL_RS"
# Upstream has no Cargo.lock, so without ours cargo would pick the newest crates.
cp "$ROOT/patches/simdll-rust-Cargo.lock" "$SIMDLL_CRATE/Cargo.lock"
"$ROOT/scripts/build-simdll.sh"

echo "=== [5/5] Building C# Harmony mods ==="
for proj in \
  "$ROOT/src/BrutalOni.BenchMod/BrutalOni.BenchMod.csproj" \
  "$ROOT/src/BrutalOni.TurboSpeed/BrutalOni.TurboSpeed.csproj" \
  "$ROOT/src/BrutalOni.Perf/BrutalOni.Perf.csproj" \
  "$ROOT/src/BrutalOni.Sweepy/BrutalOni.Sweepy.csproj" \
  "$ROOT/src/BrutalOni.Flydo/BrutalOni.Flydo.csproj" \
  "$ROOT/src/BrutalOni.MiniFridge/BrutalOni.MiniFridge.csproj"; do
  "${DOTNET[@]}" build "$proj" -c Release -v minimal
done

if [ "$INSTALL_MODS" = "1" ]; then
  MODS_LOCAL="$HOME/.config/unity3d/Klei/Oxygen Not Included/mods/Local"
  for mod in BrutalOni.TurboSpeed BrutalOni.Perf BrutalOni.Sweepy BrutalOni.Flydo BrutalOni.MiniFridge; do
    mkdir -p "$MODS_LOCAL/$mod"
    cp "$ROOT/src/$mod/bin/Release/netstandard2.1/"{"$mod.dll",mod.yaml,mod_info.yaml} "$MODS_LOCAL/$mod/"
    echo "  -> Installed $mod to $MODS_LOCAL/$mod"
  done
fi

echo ""
echo "=== Setup complete! ==="
echo "Run directly:  $ROOT/scripts/play-moono.sh"
echo "Or Steam Launch Options:"
echo "  ONI_HOST_NO_DIALOG=1 \"$REL/oni-moono/player/OniMoono\" --native-override \"SimDLL=$SIMDLL_CRATE/target-pgo-use/release/libSimDLL.so\" --vsync-count 0 --max-frame-rate 120 --game-tweak all --game-tweak -brain-rate --game-tweak -low-fps-timing --game-tweak -more-critter-turns --game-tweak -keep-mods-after-crash -- %command%"
