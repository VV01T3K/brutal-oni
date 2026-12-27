#!/usr/bin/env bash
# Clones Moono's source at a release tag, and fails if the tag isn't the pinned commit.
#   scripts/clone-moono.sh VERSION COMMIT DEST
set -euo pipefail
ver="$1" commit="$2" dest="$3"

stage="$(mktemp -d "$dest.XXXXXX")"
trap 'rm -rf "$stage"' EXIT
git -c advice.detachedHead=false clone -q --depth 1 --branch "v$ver" https://github.com/tigin-backwards/oni-moono.git "$stage/src"
got="$(git -C "$stage/src" rev-parse HEAD)"
[ "$got" = "$commit" ] || { echo "ERROR: Moono v$ver is $got, expected $commit" >&2; exit 1; }
mv -T "$stage/src" "$dest"
