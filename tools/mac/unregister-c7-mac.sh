#!/bin/bash
# tsheet - undo everything register-c7-mac.sh did (the macOS counterpart of unregister-c7.cmd).
# Removes ~/Applications/tsheetw.app and unregisters it from Launch Services. Like
# unregister-c7.cmd, this does NOT restore whatever .c7 was associated with before -- nothing was
# recorded to restore it from; macOS falls back to asking which app to use.
#
# ★ Written without a Mac to run it on -- not yet exercised on a real machine.
set -euo pipefail

app="$HOME/Applications/tsheetw.app"
lsregister=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister

if [ "$(uname)" != "Darwin" ]; then
  echo "unregister-c7-mac.sh: this is for macOS (use unregister-c7.cmd on Windows)." >&2
  exit 1
fi

if [ -d "$app" ]; then
  "$lsregister" -u "$app" || true
  rm -rf "$app"
fi

echo
echo "Removed $app (the .c7 file association tsheet's register-c7-mac.sh created)."
