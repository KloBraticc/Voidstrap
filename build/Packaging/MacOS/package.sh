set -euo pipefail
umask 022

ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
RID="${1:?A macOS runtime identifier is required}"
VERSION="${2:-}"
OUTPUT="${3:?An output directory is required}"
PUBLISHED_EXECUTABLE="${4:-}"

case "$RID" in
  osx-x64|osx-arm64) ;;
  *) echo "Unsupported macOS runtime identifier"; exit 1 ;;
esac

if [ -z "$VERSION" ]; then
  VERSION="$(sed -n 's:^[[:space:]]*<VoidstrapVersion>\(.*\)</VoidstrapVersion>[[:space:]]*$:\1:p' "$ROOT/Directory.Build.props" | head -n 1)"
fi

if [[ ! "$VERSION" =~ ^[0-9]+([.][0-9]+){1,3}$ ]]; then
  echo "The package version is invalid"
  exit 1
fi

mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
DMG_TARGET="$OUTPUT/Voidstrap-$RID.dmg"
ARCHIVE_TARGET="$OUTPUT/Voidstrap-$RID.zip"
TARBALL_TARGET="$OUTPUT/Voidstrap-$RID.tar.gz"

if [ -e "$DMG_TARGET" ] || [ -e "$ARCHIVE_TARGET" ] || [ -e "$TARBALL_TARGET" ]; then
  echo "The requested output already exists"
  exit 1
fi

LOCK="$OUTPUT/.voidstrap-macos-$RID.lock"
if ! mkdir "$LOCK" 2>/dev/null; then
  echo "Another package operation is already running"
  exit 1
fi
STAGE=""
MOUNTPOINT=""
MOUNTED=0

cleanup() {
  if [ "$MOUNTED" -eq 1 ] && [ -n "$MOUNTPOINT" ]; then
    if hdiutil detach "$MOUNTPOINT" >/dev/null 2>&1; then
      MOUNTED=0
    elif hdiutil detach "$MOUNTPOINT" -force >/dev/null 2>&1; then
      MOUNTED=0
    else
      echo "Unable to detach the macOS disk image at $MOUNTPOINT" >&2
    fi
  fi
  if [ -n "$STAGE" ] && [ -e "$STAGE" ]; then
    if [ "$MOUNTED" -eq 0 ]; then
      rm -rf "$STAGE"
    fi
  fi
  rmdir "$LOCK" 2>/dev/null || true
}

trap cleanup EXIT
STAGE="$(mktemp -d "${TMPDIR:-/tmp}/voidstrap-macos.XXXXXX")"
PUBLISH="$STAGE/publish"
APPLICATION="$STAGE/Voidstrap.app"
DMG="$STAGE/Voidstrap-$RID.dmg"
ARCHIVE="$STAGE/Voidstrap-$RID.zip"
ISO="$STAGE/Voidstrap-$RID.iso"

commit_artifact() {
  mv -n "$1" "$2"
  if [ -e "$1" ]; then
    echo "The requested output already exists"
    exit 1
  fi
}

mkdir -p "$PUBLISH"
if [ -n "$PUBLISHED_EXECUTABLE" ]; then
  [ -f "$PUBLISHED_EXECUTABLE" ] && [ -s "$PUBLISHED_EXECUTABLE" ] || { echo "The published Voidstrap executable is unavailable"; exit 1; }
  cp "$PUBLISHED_EXECUTABLE" "$PUBLISH/Voidstrap"
else
  dotnet publish "$ROOT/src/Voidstrap.Cross/Voidstrap.Cross.csproj" -c Release -r "$RID" --self-contained true -o "$PUBLISH" -p:VoidstrapLinuxPackagingRoot="$STAGE/" -p:VoidstrapCompact=true -p:Version="$VERSION" -p:DebugType=none -p:DebugSymbols=false
fi
if [ "${VOIDSTRAP_PACKAGE_NET11:-0}" = "1" ]; then
  source "$ROOT/build/Packaging/publish-net11.sh"
  publish_net11 "$ROOT" "$RID" "$VERSION" "$STAGE" "$PUBLISH/Voidstrap.net11"
fi
mkdir -p "$APPLICATION/Contents/MacOS" "$APPLICATION/Contents/Resources"
cp -R "$PUBLISH/." "$APPLICATION/Contents/MacOS/"
case "$RID" in
  osx-arm64) RUST_TARGET=aarch64-apple-darwin ;;
  osx-x64) RUST_TARGET=x86_64-apple-darwin ;;
esac
if [ "$(uname -s)" = "Darwin" ]; then
  rustup target add "$RUST_TARGET"
  CARGO_TARGET_DIR="$STAGE/rust" RUSTFLAGS="--remap-path-prefix=$ROOT=/src --remap-path-prefix=${CARGO_HOME:-$HOME/.cargo}=/cargo" cargo build --manifest-path "$ROOT/src/VirtualDisplay/Cargo.toml" --locked --release --target "$RUST_TARGET"
  cp "$STAGE/rust/$RUST_TARGET/release/voidstrap-virtualdisplay" "$APPLICATION/Contents/MacOS/voidstrap-virtualdisplay"
  chmod 755 "$APPLICATION/Contents/MacOS/voidstrap-virtualdisplay"
elif [ -s "${VOIDSTRAP_VIRTUALDISPLAY_BINARY:-$ROOT/external/virtualdisplay/$RID/voidstrap-virtualdisplay}" ]; then
  if [ -z "${VOIDSTRAP_VIRTUALDISPLAY_BINARY:-}" ]; then
    (cd "$ROOT" && sha256sum -c external/virtualdisplay/SOURCES.sha256)
    (cd "$ROOT/external/virtualdisplay/$RID" && sha256sum -c SHA256SUMS)
  fi
  cp "${VOIDSTRAP_VIRTUALDISPLAY_BINARY:-$ROOT/external/virtualdisplay/$RID/voidstrap-virtualdisplay}" "$APPLICATION/Contents/MacOS/voidstrap-virtualdisplay"
  chmod 755 "$APPLICATION/Contents/MacOS/voidstrap-virtualdisplay"
else
  echo "A macOS virtual display binary is required for this package"
  exit 1
fi
mkdir -p "$APPLICATION/Contents/Resources/licenses"
cp "$ROOT/THIRD-PARTY-NOTICES.txt" "$ROOT/legal/sources/Bibata-Cursor-v2.0.7.tar.gz" "$APPLICATION/Contents/Resources/licenses/"
chmod 755 "$APPLICATION/Contents/Resources/licenses"
chmod 644 "$APPLICATION/Contents/Resources/licenses/"*
cp "$ROOT/src/VirtualDisplay/THIRD-PARTY-NOTICES.txt" "$APPLICATION/Contents/Resources/VirtualDisplay-Notices.txt"
cp "$ROOT/LICENSE" "$APPLICATION/Contents/Resources/VirtualDisplay-License.txt"
chmod 644 "$APPLICATION/Contents/Resources/VirtualDisplay-Notices.txt" "$APPLICATION/Contents/Resources/VirtualDisplay-License.txt"
NOTICES="$APPLICATION/Contents/MacOS/LibreWPF/Notices"
if [ -d "$NOTICES" ]; then
  while IFS= read -r directory; do
    base="$(basename "$directory")"
    case "$base" in
      *.*) mv "$directory" "$(dirname "$directory")/${base//./-}" ;;
    esac
  done < <(find "$NOTICES" -depth -type d)
fi
cp "$ROOT/build/Packaging/MacOS/Info.plist" "$APPLICATION/Contents/Info.plist"
cp "$ROOT/build/Packaging/MacOS/Voidstrap.icns" "$APPLICATION/Contents/Resources/Voidstrap.icns"
cp "$ROOT/src/Voidstrap.App/Voidstrap.png" "$APPLICATION/Contents/Resources/Voidstrap.png"
chmod 755 "$APPLICATION/Contents/MacOS/Voidstrap" "$APPLICATION/Contents/MacOS/voidstrap-virtualdisplay"

if [ "$(uname -s)" != "Darwin" ]; then
  if [ -n "${MACOS_SIGN_IDENTITY:-}" ] || [ -n "${MACOS_NOTARY_PROFILE:-}" ]; then
    echo "Developer ID signing and notarization require packaging on macOS"
    exit 1
  fi
  sed -i -e "/<key>CFBundleShortVersionString<\/key>/{n;s|<string>[^<]*</string>|<string>$VERSION</string>|}" -e "/<key>CFBundleVersion<\/key>/{n;s|<string>[^<]*</string>|<string>$VERSION</string>|}" "$APPLICATION/Contents/Info.plist"
  chmod 644 "$APPLICATION/Contents/Info.plist"
  chmod -R go-w "$APPLICATION"
  case "$(uname -s):$(uname -m)" in
    Linux:x86_64)
      SIGNER_TARGET=x86_64-unknown-linux-musl
      SIGNER_HASH=dbe85cedd8ee4217b64e9a0e4c2aef92ab8bcaaa41f20bde99781ff02e600002
      ;;
    Linux:aarch64|Linux:arm64)
      SIGNER_TARGET=aarch64-unknown-linux-musl
      SIGNER_HASH=4af92c87ddf52f5f2d1258a3b4e56c7dcb8f1b2468df744976c5f139e031961f
      ;;
    MINGW*:x86_64|MSYS*:x86_64|CYGWIN*:x86_64)
      SIGNER_TARGET=x86_64-pc-windows-msvc
      SIGNER_HASH=54bb500e2da7a8de02fcae0f331d1cac6e6d7173b4281042ff9c528ba3159aaa
      ;;
    *) echo "This host cannot sign macOS app bundles"; exit 1 ;;
  esac
  SIGNER_RELEASE="apple-codesign-0.29.0-$SIGNER_TARGET"
  SIGNER_EXTENSION=tar.gz
  case "$SIGNER_TARGET" in *windows*) SIGNER_EXTENSION=zip ;; esac
  SIGNER_CACHE="${XDG_CACHE_HOME:-$HOME/.cache}/voidstrap/rcodesign"
  SIGNER_ARCHIVE="$SIGNER_CACHE/$SIGNER_RELEASE.$SIGNER_EXTENSION"
  mkdir -p "$SIGNER_CACHE"
  if command -v flock >/dev/null 2>&1; then
    exec 9>"$SIGNER_CACHE/.download.lock"
    flock 9
  fi
  if ! printf '%s  %s\n' "$SIGNER_HASH" "$SIGNER_ARCHIVE" | sha256sum -c - >/dev/null 2>&1; then
    rm -f "$SIGNER_ARCHIVE"
    curl --fail --location --retry 8 --retry-delay 10 --retry-all-errors --connect-timeout 30 --max-time 300 --output "$SIGNER_ARCHIVE.part" "https://github.com/indygreg/apple-platform-rs/releases/download/apple-codesign/0.29.0/$SIGNER_RELEASE.$SIGNER_EXTENSION"
    mv "$SIGNER_ARCHIVE.part" "$SIGNER_ARCHIVE"
  fi
  if command -v flock >/dev/null 2>&1; then
    exec 9>&-
  fi
  printf '%s  %s\n' "$SIGNER_HASH" "$SIGNER_ARCHIVE" | sha256sum -c -
  mkdir "$STAGE/signer"
  if [ "$SIGNER_EXTENSION" = zip ]; then
    unzip -q "$SIGNER_ARCHIVE" -d "$STAGE/signer"
    SIGNER="$STAGE/signer/$SIGNER_RELEASE/rcodesign.exe"
  else
    tar -xzf "$SIGNER_ARCHIVE" -C "$STAGE/signer"
    SIGNER="$STAGE/signer/$SIGNER_RELEASE/rcodesign"
  fi
  touch "$STAGE/signing.toml"
  (cd "$ROOT" && "$SIGNER" --config-file "$STAGE/signing.toml" sign --timestamp-url none --entitlements-xml-file build/Packaging/MacOS/Entitlements.plist "$APPLICATION")
  test -s "$APPLICATION/Contents/_CodeSignature/CodeResources"
  if [ "$(uname -s)" = "Linux" ]; then
    command -v genisoimage >/dev/null 2>&1 || { echo "genisoimage is required to create a macOS disk image on Linux"; exit 1; }
    genisoimage -D -J -V Voidstrap -no-pad -r -graft-points -o "$ISO" "Voidstrap.app=$APPLICATION"
    mv "$ISO" "$DMG"
    [ -s "$DMG" ] || { echo "The macOS disk image is empty"; exit 1; }
    commit_artifact "$DMG" "$DMG_TARGET"
  fi
  if command -v python3 >/dev/null 2>&1 && [ "$(uname -s)" = "Linux" ]; then
    python3 - "$APPLICATION" "$ARCHIVE" <<'PYTHON'
import os
import sys
import zipfile

application, archive = sys.argv[1:]
parent = os.path.dirname(application)
paths = sorted(os.path.join(folder, name) for folder, _, names in os.walk(application) for name in names)
with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as output:
    for path in paths:
        entry = zipfile.ZipInfo(os.path.relpath(path, parent))
        entry.create_system = 3
        entry.external_attr = os.stat(path).st_mode << 16
        entry.compress_type = zipfile.ZIP_DEFLATED
        with open(path, "rb") as source, output.open(entry, "w") as target:
            while block := source.read(1 << 20):
                target.write(block)
PYTHON
    commit_artifact "$ARCHIVE" "$ARCHIVE_TARGET"
    exit 0
  fi
  TARBALL="$STAGE/Voidstrap-$RID.tar"
  EXECUTABLES=(Voidstrap.app/Contents/MacOS/Voidstrap Voidstrap.app/Contents/MacOS/voidstrap-virtualdisplay)
  if [ -f "$APPLICATION/Contents/MacOS/Voidstrap.net11" ]; then
    EXECUTABLES+=(Voidstrap.app/Contents/MacOS/Voidstrap.net11)
  fi
  EXCLUDES=()
  for executable in "${EXECUTABLES[@]}"; do
    EXCLUDES+=("--exclude=$executable")
  done
  tar --sort=name --mtime="@${SOURCE_DATE_EPOCH:-0}" --owner=0 --group=0 --numeric-owner "${EXCLUDES[@]}" -C "$STAGE" -cf "$TARBALL" Voidstrap.app
  tar --mtime="@${SOURCE_DATE_EPOCH:-0}" --owner=0 --group=0 --numeric-owner --mode=0755 -C "$STAGE" -rf "$TARBALL" "${EXECUTABLES[@]}"
  gzip -n -f "$TARBALL"
  commit_artifact "$TARBALL.gz" "$TARBALL_TARGET"
  exit 0
fi

/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" "$APPLICATION/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $VERSION" "$APPLICATION/Contents/Info.plist"

if [ -n "${MACOS_SIGN_IDENTITY:-}" ]; then
  codesign --force --options runtime --sign "$MACOS_SIGN_IDENTITY" "$APPLICATION/Contents/MacOS/voidstrap-virtualdisplay"
  codesign --force --deep --options runtime --entitlements "$ROOT/build/Packaging/MacOS/Entitlements.plist" --sign "$MACOS_SIGN_IDENTITY" "$APPLICATION"
else
  codesign --force --sign - "$APPLICATION/Contents/MacOS/voidstrap-virtualdisplay"
  codesign --force --deep --entitlements "$ROOT/build/Packaging/MacOS/Entitlements.plist" --sign - "$APPLICATION"
fi

codesign --verify --deep --strict --verbose=2 "$APPLICATION"
ditto -c -k --keepParent "$APPLICATION" "$ARCHIVE"

if [ -n "${MACOS_NOTARY_PROFILE:-}" ] && [ -n "${MACOS_SIGN_IDENTITY:-}" ]; then
  xcrun notarytool submit "$ARCHIVE" --keychain-profile "$MACOS_NOTARY_PROFILE" --wait
  xcrun stapler staple "$APPLICATION"
  rm "$ARCHIVE"
  ditto -c -k --keepParent "$APPLICATION" "$ARCHIVE"
fi

create_disk_image_macos() {
  local volname
  local writable_dmg="$STAGE/Voidstrap-writable.dmg"
  local dmg_contents="$STAGE/dmg-contents"
  local attach_output

  rm -rf "$dmg_contents"
  mkdir -p "$dmg_contents/.background"
  cp -R "$APPLICATION" "$dmg_contents/Voidstrap.app" || return 1
  ln -s /Applications "$dmg_contents/Applications" || return 1
  cp "$ROOT/build/Packaging/MacOS/background.tiff" "$dmg_contents/.background/background.tiff" || return 1

  hdiutil create -volname Voidstrap -srcfolder "$dmg_contents" -ov -format UDRW "$writable_dmg" || return 1
  attach_output="$(hdiutil attach -readwrite -noverify -noautoopen "$writable_dmg")" || return 1
  MOUNTPOINT="$(printf '%s\n' "$attach_output" | awk -F '\t' '$3 ~ /^\/Volumes\// { print $3; exit }')"
  [ -z "$MOUNTPOINT" ] && return 1
  MOUNTED=1
  volname="$(basename "$MOUNTPOINT")"

  rm -f "$MOUNTPOINT/.DS_Store"

  osascript <<APPLESCRIPT || { hdiutil detach "$MOUNTPOINT" -force >/dev/null 2>&1 || true; MOUNTED=0; return 1; }
tell application "Finder"
  tell disk "$volname"
    open
    delay 2
    set current view of container window to icon view
    set toolbar visible of container window to false
    set statusbar visible of container window to false
    set bounds of container window to {100, 100, 740, 500}
    set viewOptions to icon view options of container window
    set arrangement of viewOptions to not arranged
    set icon size of viewOptions to 128
    set background picture of viewOptions to POSIX file "$MOUNTPOINT/.background/background.tiff"
    set position of item "Voidstrap.app" to {170, 200}
    set position of item "Applications" to {470, 200}
    update without registering applications
    delay 2
    close
  end tell
end tell
APPLESCRIPT

  sync
  sleep 2
  hdiutil detach "$MOUNTPOINT" >/dev/null 2>&1 || hdiutil detach "$MOUNTPOINT" -force >/dev/null 2>&1 || return 1
  MOUNTED=0
  MOUNTPOINT=""

  hdiutil convert "$writable_dmg" -ov -format UDZO -o "$DMG" || return 1
  rm -f "$writable_dmg"
  [ -s "$DMG" ] || return 1
}

create_disk_image() {
  if create_disk_image_macos; then
    return 0
  fi
  echo "The styled disk image could not be created, using the standard layout"
  if [ "$MOUNTED" -eq 1 ]; then
    hdiutil detach "$MOUNTPOINT" -force >/dev/null 2>&1 || true
    MOUNTED=0
    MOUNTPOINT=""
  fi
  rm -f "$DMG" "$STAGE/Voidstrap-writable.dmg"
  local attempt
  for attempt in 1 2 3 4 5 6; do
    if hdiutil create -volname Voidstrap -srcfolder "$APPLICATION" -ov -format UDZO "$DMG"; then
      return 0
    fi
    echo "hdiutil create failed on attempt $attempt, retrying"
    rm -f "$DMG"
    sleep $((attempt * 5))
  done
  echo "The disk image could not be created"
  return 1
}

create_disk_image

if [ -n "${MACOS_SIGN_IDENTITY:-}" ]; then
  codesign --force --sign "$MACOS_SIGN_IDENTITY" "$DMG"
fi

if [ -n "${MACOS_NOTARY_PROFILE:-}" ] && [ -n "${MACOS_SIGN_IDENTITY:-}" ]; then
  xcrun notarytool submit "$DMG" --keychain-profile "$MACOS_NOTARY_PROFILE" --wait
  xcrun stapler staple "$DMG"
  xcrun stapler validate "$APPLICATION"
  xcrun stapler validate "$DMG"
fi

commit_artifact "$ARCHIVE" "$ARCHIVE_TARGET"
commit_artifact "$DMG" "$DMG_TARGET"
