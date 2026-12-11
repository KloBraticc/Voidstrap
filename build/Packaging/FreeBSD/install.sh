#!/bin/sh
set -eu

SOURCE=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ -z "${PREFIX:-}" ]; then
  : "${HOME:?HOME must be set, or set PREFIX}"
  PREFIX="$HOME/.local"
fi
case "$PREFIX" in
  /*) ;;
  *) echo "PREFIX must be an absolute path" >&2; exit 1 ;;
esac
if [ "$PREFIX" = "/" ]; then
  echo "PREFIX must not be the root directory" >&2
  exit 1
fi
DEST="$PREFIX/lib/voidstrap"
BIN="$PREFIX/bin"
APPLICATIONS="$PREFIX/share/applications"
ICONS="$PREFIX/share/icons/hicolor/256x256/apps"
METAINFO="$PREFIX/share/metainfo"
LICENSES="$PREFIX/share/licenses/voidstrap"
APPLICATION_ID=io.github.KloBraticc.Voidstrap

if [ ! -x "$SOURCE/Voidstrap" ]; then
  echo "Voidstrap was not found next to install.sh" >&2
  exit 1
fi
if [ ! -d "$SOURCE/share" ]; then
  echo "The share directory is missing from this package" >&2
  exit 1
fi

install -d "$BIN" "$APPLICATIONS" "$ICONS" "$METAINFO" "$LICENSES"
STAGE="$DEST.new.$$"
BACKUP="$DEST.old.$$"
rm -rf "$STAGE" "$BACKUP"
install -d "$STAGE"
install -m 755 "$SOURCE/Voidstrap" "$STAGE/Voidstrap"
if [ -d "$DEST" ]; then
  mv "$DEST" "$BACKUP"
fi
if mv "$STAGE" "$DEST"; then
  rm -rf "$BACKUP"
else
  if [ -d "$BACKUP" ]; then
    mv "$BACKUP" "$DEST"
  fi
  exit 1
fi
ln -sf "$DEST/Voidstrap" "$BIN/voidstrap"
ln -sf "$DEST/Voidstrap" "$BIN/Voidstrap"

if [ -f "$SOURCE/share/applications/$APPLICATION_ID.desktop" ]; then
  sed -e "s|^Exec=Voidstrap|Exec=\"$DEST/Voidstrap\"|" -e "s|^TryExec=Voidstrap|TryExec=$DEST/Voidstrap|" \
    "$SOURCE/share/applications/$APPLICATION_ID.desktop" > "$APPLICATIONS/$APPLICATION_ID.desktop"
  chmod 644 "$APPLICATIONS/$APPLICATION_ID.desktop"
fi
if [ -f "$SOURCE/share/icons/hicolor/256x256/apps/$APPLICATION_ID.png" ]; then
  install -m 644 "$SOURCE/share/icons/hicolor/256x256/apps/$APPLICATION_ID.png" "$ICONS/$APPLICATION_ID.png"
fi
if [ -f "$SOURCE/share/metainfo/$APPLICATION_ID.metainfo.xml" ]; then
  install -m 644 "$SOURCE/share/metainfo/$APPLICATION_ID.metainfo.xml" "$METAINFO/$APPLICATION_ID.metainfo.xml"
fi
if [ -d "$SOURCE/share/licenses/voidstrap" ]; then
  cp -R "$SOURCE/share/licenses/voidstrap/." "$LICENSES/"
fi

if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database "$APPLICATIONS" >/dev/null 2>&1 || true
fi

echo "Installed Voidstrap in $DEST"
echo "Run: $BIN/voidstrap"
