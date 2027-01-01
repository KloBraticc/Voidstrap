set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
RID="${1:?A runtime identifier is required}"
OUTPUT="${2:?An output library is required}"
TARGET_DIR="${3:-$ROOT/native/voidcache/target}"
[ -n "${VOIDSTRAP_NATIVE_TARGET_ROOT:-}" ] && TARGET_DIR="$VOIDSTRAP_NATIVE_TARGET_ROOT/voidcache"
GLIBC_FLOOR="${VOIDSTRAP_VOIDCACHE_GLIBC:-2.17}"

case "$RID" in
  linux-x64) TRIPLE=x86_64-unknown-linux-gnu; FILE=libvoidcache.so ;;
  linux-arm64) TRIPLE=aarch64-unknown-linux-gnu; FILE=libvoidcache.so ;;
  linux-musl-x64) TRIPLE=x86_64-unknown-linux-musl; FILE=libvoidcache.so ;;
  linux-musl-arm64) TRIPLE=aarch64-unknown-linux-musl; FILE=libvoidcache.so ;;
  *) echo "voidcache: no native build for $RID"; exit 0 ;;
esac

case "$TRIPLE" in
  *-linux-*) [ "$(uname -s)" = "Linux" ] || { echo "voidcache: $RID is only built on Linux"; exit 0; } ;;
esac

PATH="$PATH:$HOME/.cargo/bin"
command -v cargo >/dev/null 2>&1 || { echo "voidcache: cargo is not installed"; exit 0; }

if command -v rustup >/dev/null 2>&1; then
  rustup target list --installed 2>/dev/null | grep -qx "$TRIPLE" || rustup target add "$TRIPLE" >/dev/null 2>&1 || true
fi

case "$TRIPLE" in
  *-linux-musl) export RUSTFLAGS="${RUSTFLAGS:-} -C target-feature=-crt-static" ;;
esac

BUILD_TARGET="$TRIPLE"
ZIGBUILD_HOME="${XDG_CACHE_HOME:-$HOME/.cache}/voidstrap/zigbuild"
[ -x "$ZIGBUILD_HOME/bin/cargo-zigbuild" ] && PATH="$ZIGBUILD_HOME/bin:$PATH"

if [ "$(uname -s)" = "Linux" ] && command -v cargo-zigbuild >/dev/null 2>&1 && { command -v zig >/dev/null 2>&1 || "$(dirname "$(command -v cargo-zigbuild)")/python" -c "import ziglang" >/dev/null 2>&1 || python3 -c "import ziglang" >/dev/null 2>&1; }; then
  case "$TRIPLE" in
    *-linux-gnu) BUILD_TARGET="$TRIPLE.$GLIBC_FLOOR" ;;
  esac
  COMMAND=(cargo zigbuild)
else
  case "$TRIPLE" in
    aarch64-unknown-linux-gnu)
      if [ "$(uname -m)" != "aarch64" ]; then
        command -v aarch64-linux-gnu-gcc >/dev/null 2>&1 || { echo "voidcache: no aarch64 linker is installed"; exit 0; }
        export CARGO_TARGET_AARCH64_UNKNOWN_LINUX_GNU_LINKER=aarch64-linux-gnu-gcc
      fi
      ;;
    *-linux-musl)
      echo "voidcache: musl builds need cargo-zigbuild"
      exit 0
      ;;
  esac
  COMMAND=(cargo build)
fi

if ! "${COMMAND[@]}" --release --locked --quiet --target "$BUILD_TARGET" --manifest-path "$ROOT/native/voidcache/Cargo.toml" --target-dir "$TARGET_DIR"; then
  echo "voidcache: the native build failed for $RID"
  rm -f "$OUTPUT"
  exit 0
fi

mkdir -p "$(dirname "$OUTPUT")"
cp "$TARGET_DIR/$TRIPLE/release/$FILE" "$OUTPUT"
chmod 644 "$OUTPUT"
echo "voidcache: built $FILE for $RID"
