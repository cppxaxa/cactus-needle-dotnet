#!/usr/bin/env bash
# Downloads the official Cactus engine (libcactus shared library, cactus.h, LICENSE) and the Needle 3
# weights, pinned and SHA-256 verified. No Python is required. See fetch-runtime.ps1 for details.
#
# Usage: native/fetch-runtime.sh [--skip-model] [rid ...]
#   rid: win-x64 win-arm64 linux-x64 linux-arm64 linux-musl-x64 linux-musl-arm64 osx-arm64 osx-x64
#        (default: current machine)
# Requires: curl, unzip, and sha256sum or shasum.
set -euo pipefail

ENGINE_VERSION=4.2.2
ENGINE_REVISION=7a7cdaecce37d83bea9060a1b8be81daba02c00c
MANIFEST_SHA256=bf121e6c66e933b0a310d39e36606509aff1e1aa4ff63aa7544683ee32b5e1a7
MODEL_REVISION=d6c7d6a2e9655505e0f8e23339356dd1705900eb
MODEL_SHA256=c9d915eca282ed42d1a09b143b592adb4cc6744ffe2d294adf5cfc5548170c38
ENGINE_BASE="https://huggingface.co/Cactus-Compute/cactus/resolve/$ENGINE_REVISION/releases/$ENGINE_VERSION"
MODEL_URL="https://huggingface.co/Cactus-Compute/needle3/resolve/$MODEL_REVISION/needle3.cact"

NATIVE_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(dirname "$NATIVE_DIR")"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

SKIP_MODEL=0
RIDS=()
for arg in "$@"; do
  case "$arg" in
    --skip-model) SKIP_MODEL=1 ;;
    *) RIDS+=("$arg") ;;
  esac
done

sha256() {
  if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

fetch() { # url dest sha256
  if [[ -f "$2" && "$(sha256 "$2")" == "$3" ]]; then return; fi
  curl -fsSL -o "$2.part" "$1"
  local actual; actual="$(sha256 "$2.part")"
  if [[ "$actual" != "$3" ]]; then rm -f "$2.part"; echo "checksum mismatch for $1" >&2; exit 1; fi
  mv "$2.part" "$2"
}

manifest_sha() { # file key
  grep -A3 "\"$2\"" "$1" | grep -o '"sha256": *"[0-9a-f]*"' | head -1 | grep -o '[0-9a-f]\{64\}'
}

current_rid() {
  local arch; arch="$(uname -m)"
  case "$arch" in x86_64|amd64) arch=x64 ;; aarch64|arm64) arch=arm64 ;; esac
  case "$(uname -s)" in
    Darwin) echo "osx-$arch" ;;
    *) if ls /lib/ld-musl-* >/dev/null 2>&1; then echo "linux-musl-$arch"; else echo "linux-$arch"; fi ;;
  esac
}

platform() { # rid -> "tag library"
  case "$1" in
    win-x64) echo "win_amd64 libcactus.dll" ;;
    win-arm64) echo "win_arm64 libcactus.dll" ;;
    linux-x64) echo "manylinux2014_x86_64 libcactus.so" ;;
    linux-arm64) echo "manylinux2014_aarch64 libcactus.so" ;;
    linux-musl-x64) echo "musllinux_1_2_x86_64 libcactus.so" ;;
    linux-musl-arm64) echo "musllinux_1_2_aarch64 libcactus.so" ;;
    osx-arm64) echo "macosx_11_0_arm64 libcactus.dylib" ;;
    osx-x64) echo "macosx_11_0_x86_64 libcactus.dylib" ;;
    *) echo "unsupported runtime identifier: $1" >&2; exit 1 ;;
  esac
}

[[ ${#RIDS[@]} -eq 0 ]] && RIDS=("$(current_rid)")

MANIFEST="$TMP/manifest.json"
fetch "$ENGINE_BASE/manifest.json" "$MANIFEST" "$MANIFEST_SHA256"

mkdir -p "$NATIVE_DIR/include" "$NATIVE_DIR/build"
fetch "$ENGINE_BASE/LICENSE" "$NATIVE_DIR/build/LICENSE-cactus.txt" "$(manifest_sha "$MANIFEST" LICENSE)"
fetch "$ENGINE_BASE/linux-x86_64/cactus.h" "$NATIVE_DIR/include/cactus.h" "$(manifest_sha "$MANIFEST" linux-x86_64/cactus.h)"

for rid in "${RIDS[@]}"; do
  read -r tag library <<<"$(platform "$rid")"
  wheel_name="python/cactus_runtime-$ENGINE_VERSION-py3-none-$tag.whl"
  echo "[$rid] downloading $wheel_name"
  fetch "$ENGINE_BASE/$wheel_name" "$TMP/$tag.whl" "$(manifest_sha "$MANIFEST" "$wheel_name")"
  mkdir -p "$NATIVE_DIR/build/$rid"
  unzip -o -j -q "$TMP/$tag.whl" "cactus/$library" -d "$NATIVE_DIR/build/$rid"
  echo "[$rid] $library -> $NATIVE_DIR/build/$rid"
done

if [[ $SKIP_MODEL -eq 0 ]]; then
  mkdir -p "$REPO_ROOT/models"
  echo "downloading needle3.cact"
  fetch "$MODEL_URL" "$REPO_ROOT/models/needle3.cact" "$MODEL_SHA256"
  echo "needle3.cact -> $REPO_ROOT/models"
fi
