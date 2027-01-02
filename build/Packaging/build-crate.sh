set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
CRATE="${1:?A Rust library name is required, or prepare}"
RID="${2:?A runtime identifier is required}"
GLIBC_FLOOR=2.17

skip() {
  echo "$CRATE: $1, Voidstrap uses its built in replacement"
  exit 0
}

case "$RID" in
  linux-x64) TRIPLE=x86_64-unknown-linux-gnu ;;
  linux-arm64) TRIPLE=aarch64-unknown-linux-gnu ;;
  linux-musl-x64) TRIPLE=x86_64-unknown-linux-musl ;;
  linux-musl-arm64) TRIPLE=aarch64-unknown-linux-musl ;;
  osx-x64) TRIPLE=x86_64-apple-darwin ;;
  osx-arm64) TRIPLE=aarch64-apple-darwin ;;
  freebsd-x64|freebsd.*-x64) TRIPLE=x86_64-unknown-freebsd ;;
  *) skip "there is no native build for $RID" ;;
esac

HOST="$(uname -s)"
case "$HOST:$TRIPLE" in
  Linux:*-linux-*|Linux:*-apple-darwin|Darwin:*-apple-darwin|FreeBSD:*-freebsd) ;;
  *) skip "$RID cannot be built on $HOST" ;;
esac

PATH="$PATH:$HOME/.cargo/bin"
command -v cargo >/dev/null 2>&1 || skip "cargo is not installed"

ZIGBUILD_HOME="${XDG_CACHE_HOME:-$HOME/.cache}/voidstrap/zigbuild"
WANTS_ZIGBUILD=0
case "$HOST:$TRIPLE" in
  Linux:*-linux-*) [ "${VOIDSTRAP_VOIDIMAGE_NO_ZIG:-0}" = 1 ] || WANTS_ZIGBUILD=1 ;;
esac

zigbuild_works() {
  [ -x "$ZIGBUILD_HOME/bin/cargo-zigbuild" ] && "$ZIGBUILD_HOME/bin/cargo-zigbuild" --version >/dev/null 2>&1 && "$ZIGBUILD_HOME/bin/python" -c "import ziglang" >/dev/null 2>&1
}

prepare() {
  if command -v rustup >/dev/null 2>&1; then
    rustup target list --installed 2>/dev/null | grep -qx "$TRIPLE" || rustup target add "$TRIPLE" >/dev/null 2>&1 || true
  fi
  [ "$WANTS_ZIGBUILD" = 1 ] && ! zigbuild_works || return 0
  rm -rf "$ZIGBUILD_HOME"
  if python3 -m venv "$ZIGBUILD_HOME" >/dev/null 2>&1 && "$ZIGBUILD_HOME/bin/python" -m pip install --quiet --disable-pip-version-check ziglang==0.17.0 cargo-zigbuild==0.23.4 >/dev/null 2>&1; then
    echo "Prepared cargo-zigbuild for old glibc and musl builds"
  else
    rm -rf "$ZIGBUILD_HOME"
  fi
}

if command -v flock >/dev/null 2>&1 && mkdir -p "$(dirname "$ZIGBUILD_HOME")"; then
  exec 9>"$ZIGBUILD_HOME.lock"
  flock 9
  prepare
  exec 9>&-
else
  prepare
fi
[ "$CRATE" = prepare ] && exit 0

OUTPUT="${3:?An output library is required}"
TARGET_DIR="${4:-$ROOT/native/$CRATE/target}"
[ -n "${VOIDSTRAP_NATIVE_TARGET_ROOT:-}" ] && TARGET_DIR="$VOIDSTRAP_NATIVE_TARGET_ROOT/$CRATE"
case "$OUTPUT" in [A-Za-z]:*) OUTPUT="$(wslpath -u "$OUTPUT")" ;; esac
case "$TARGET_DIR" in [A-Za-z]:*) TARGET_DIR="$(wslpath -u "$TARGET_DIR")" ;; esac
case "$TRIPLE" in
  *-apple-darwin) FILE="lib$CRATE.dylib" ;;
  *) FILE="lib$CRATE.so" ;;
esac

COMMAND=(cargo build)
BUILD_TARGET="$TRIPLE"
case "$HOST:$TRIPLE" in
  *-apple-darwin) COMMAND+=(--config "target.$TRIPLE.rustflags=['--remap-path-prefix=$HOME=/home','-Clink-arg=-install_name','-Clink-arg=@rpath/$FILE']") ;;
  *) export RUSTFLAGS="${RUSTFLAGS:-} --remap-path-prefix=$HOME=/home" ;;
esac
case "$HOST:$TRIPLE" in
  Linux:*-apple-darwin) COMMAND+=(--config "$ROOT/native/macos-sdk/cargo.toml") ;;
esac

[ -x "$ZIGBUILD_HOME/bin/cargo-zigbuild" ] && PATH="$ZIGBUILD_HOME/bin:$PATH"
if [ "$WANTS_ZIGBUILD" = 1 ] && command -v cargo-zigbuild >/dev/null 2>&1 && { command -v zig >/dev/null 2>&1 || "$(dirname "$(command -v cargo-zigbuild)")/python" -c "import ziglang" >/dev/null 2>&1 || python3 -c "import ziglang" >/dev/null 2>&1; }; then
  case "$TRIPLE" in
    *-linux-gnu) BUILD_TARGET="$TRIPLE.$GLIBC_FLOOR" ;;
    *-linux-musl) RUSTFLAGS="$RUSTFLAGS -C target-feature=-crt-static" ;;
  esac
  COMMAND=(cargo zigbuild)
else
  case "$HOST:$TRIPLE" in
    Linux:aarch64-unknown-linux-gnu)
      if [ "$(uname -m)" != "aarch64" ]; then
        command -v aarch64-linux-gnu-gcc >/dev/null 2>&1 || skip "no aarch64 linker is installed"
        export CARGO_TARGET_AARCH64_UNKNOWN_LINUX_GNU_LINKER=aarch64-linux-gnu-gcc
      fi
      ;;
    Linux:*-linux-musl) skip "$RID needs cargo-zigbuild" ;;
  esac
fi

if ! "${COMMAND[@]}" --release --locked --quiet --target "$BUILD_TARGET" --manifest-path "$ROOT/native/$CRATE/Cargo.toml" --target-dir "$TARGET_DIR"; then
  rm -f "$OUTPUT"
  skip "the native build failed for $RID"
fi

mkdir -p "$(dirname "$OUTPUT")"
cp "$TARGET_DIR/$TRIPLE/release/$FILE" "$OUTPUT"
chmod 644 "$OUTPUT"
echo "$CRATE: built $FILE for $RID"
