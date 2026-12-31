set -euo pipefail
status=0
for app in "$@"; do
  name="$(basename "$app")"
  files="$(mktemp -d)"
  unzip -o -q "$app" -d "$files"
  ls "$files"/classes*.dex "$files/resources.arsc" "$files/AndroidManifest.xml" > /dev/null
  for word in Matchmaker RobloxLogin SignInActivity Reroute gamejoin ROBLOSECURITY; do
    if grep --quiet --text "$word" "$files"/classes*.dex; then
      echo "::error::$name contains $word, keep that code in android/app/src/direct"
      status=1
    fi
  done
  if grep --quiet --text --ignore-case matchmak "$files/resources.arsc" || [ -n "$(find "$files" -iname '*matchmak*')" ]; then
    echo "::error::$name contains a matchmaker resource, keep it in android/app/src/direct"
    status=1
  fi
  if grep --quiet --text REQUEST_INSTALL_PACKAGES "$files/AndroidManifest.xml"; then
    echo "::error::$name asks for REQUEST_INSTALL_PACKAGES, keep that permission in android/app/src/direct"
    status=1
  fi
done
exit "$status"
