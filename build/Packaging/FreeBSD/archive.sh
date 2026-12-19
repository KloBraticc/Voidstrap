#!/usr/bin/env bash
set -euo pipefail
umask 022

ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
VERSION="${1:?Usage: bash archive.sh <version> <output directory> <executable> [native directory]}"
OUTPUT="${2:?Usage: bash archive.sh <version> <output directory> <executable> [native directory]}"
EXECUTABLE="${3:?Usage: bash archive.sh <version> <output directory> <executable> [native directory]}"
NATIVE="${4:-$ROOT/external/LibreWPF/freebsd-x64}"
APPLICATION_ID="io.github.KloBraticc.Voidstrap"
RUNTIME_DEPENDENCIES="libX11 libXext libXrandr libXinerama libXcursor libXi libXcomposite libXdamage libxkbcommon fontconfig freetype2 vulkan-loader mesa-libs sqlite3 libarchive krb5 icu libunwind libinotify brotli terminfo-db sdl3 curl ca-certificates xrandr xdg-utils"
OPTIONAL_DEPENDENCIES="onnxruntime ffmpeg polkit libnotify desktop-file-utils gtk-update-icon-cache pipewire wireplumber pulseaudio"
PUBLISH="$(cd "$(dirname "$EXECUTABLE")" && pwd)"

[ -s "$EXECUTABLE" ] || { echo "The FreeBSD executable is missing"; exit 1; }
mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
FINAL_TARGET="$OUTPUT/Voidstrap_${VERSION}_freebsd-x64.tar.gz"

STAGE="$(mktemp -d "${TMPDIR:-/tmp}/voidstrap-freebsd.XXXXXX")"
trap 'rm -rf "$STAGE"' EXIT
BUNDLE="$STAGE/Voidstrap"
mkdir -p "$BUNDLE/share/applications" "$BUNDLE/share/icons/hicolor/256x256/apps" "$BUNDLE/share/metainfo" "$BUNDLE/share/licenses/voidstrap"
cp "$EXECUTABLE" "$BUNDLE/Voidstrap"
chmod 755 "$BUNDLE/Voidstrap"
cp "$ROOT/build/Packaging/FreeBSD/install.sh" "$BUNDLE/install.sh"
chmod 755 "$BUNDLE/install.sh"
cp "$ROOT/build/Packaging/FreeBSD/voidstrap.desktop" "$BUNDLE/share/applications/$APPLICATION_ID.desktop"
cp "$ROOT/src/Voidstrap.App/Voidstrap.png" "$BUNDLE/share/icons/hicolor/256x256/apps/$APPLICATION_ID.png"
cp "$ROOT/build/Packaging/FreeBSD/$APPLICATION_ID.metainfo.xml" "$BUNDLE/share/metainfo/$APPLICATION_ID.metainfo.xml"
cp "$ROOT/LICENSE" "$BUNDLE/share/licenses/voidstrap/LICENSE"
cp "$ROOT/THIRD-PARTY-NOTICES.txt" "$ROOT/legal/sources/Bibata-Cursor-v2.0.7.tar.gz" "$BUNDLE/share/licenses/voidstrap/"
[ ! -f "$NATIVE/GLFW-LICENSE.txt" ] || cp "$NATIVE/GLFW-LICENSE.txt" "$BUNDLE/share/licenses/voidstrap/GLFW-LICENSE.txt"
[ ! -d "$PUBLISH/licenses" ] || find "$PUBLISH/licenses" -maxdepth 1 -type f -exec cp {} "$BUNDLE/share/licenses/voidstrap/" \;
cat > "$BUNDLE/README.txt" <<EOF
Voidstrap for FreeBSD

Required packages:

  pkg install $RUNTIME_DEPENDENCIES

Optional packages for RiShade, the Clipper, Snap Tap, links and menu updates:

  pkg install $OPTIONAL_DEPENDENCIES

Voidstrap needs an X11 session. Start it from an X11 desktop, or set DISPLAY.

Extract this archive to a writable folder. Voidstrap updates itself in place, so keep the folder writable.

Rosemary is downloaded on first launch. To install a menu entry, run:

  ./install.sh

Then start Voidstrap with ./Voidstrap or with the menu entry.
EOF
find "$BUNDLE" -type f ! -path "$BUNDLE/Voidstrap" ! -path "$BUNDLE/install.sh" -exec chmod 644 {} +
chmod 755 "$BUNDLE/install.sh"
chmod -R go-w "$BUNDLE"

UNCOMPRESSED="$STAGE/Voidstrap_${VERSION}_freebsd-x64.tar"
ARCHIVE="$STAGE/Voidstrap_${VERSION}_freebsd-x64.tar.gz"
if tar --version 2>/dev/null | grep -q 'GNU tar'; then
  tar --sort=name --mtime="@${SOURCE_DATE_EPOCH:-0}" --owner=0 --group=0 --numeric-owner --mode=u=rwX,go=rX --exclude="Voidstrap/Voidstrap" -C "$STAGE" -cf "$UNCOMPRESSED" Voidstrap
  tar --mtime="@${SOURCE_DATE_EPOCH:-0}" --owner=0 --group=0 --numeric-owner --mode=0755 -C "$STAGE" -rf "$UNCOMPRESSED" Voidstrap/Voidstrap
else
  tar --uid 0 --gid 0 --numeric-owner -C "$STAGE" -cf "$UNCOMPRESSED" Voidstrap
fi
if split -n 8 -a 1 "$UNCOMPRESSED" "$STAGE/part." 2>/dev/null; then
  pids=()
  for part in "$STAGE"/part.?; do
    gzip -n -1 "$part" &
    pids+=("$!")
  done
  for pid in "${pids[@]}"; do wait "$pid"; done
  cat "$STAGE"/part.?.gz > "$ARCHIVE"
else
  gzip -n -1 -c "$UNCOMPRESSED" > "$ARCHIVE"
fi
TEMP_TARGET="$OUTPUT/.Voidstrap_${VERSION}_freebsd-x64.tar.gz.$$"
trap 'rm -rf "$STAGE"; rm -f "$TEMP_TARGET"' EXIT
cp "$ARCHIVE" "$TEMP_TARGET"
mv -f "$TEMP_TARGET" "$FINAL_TARGET"
echo "Built $FINAL_TARGET"
echo "Runtime packages: pkg install $RUNTIME_DEPENDENCIES"
