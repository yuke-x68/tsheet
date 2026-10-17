#!/bin/bash
# tsheet - make .c7 files open with tsheet on macOS, for the CURRENT USER ONLY
# (the macOS counterpart of register-c7.cmd; 依頼「Mac 版も tsheetw を」2026-09-24).
#
# Run it once, on the Mac, from the folder that holds tsheetw-osx-arm64:
#   bash register-c7-mac.sh
#
# Why an .app at all: when a file is double-clicked in Finder, macOS hands it to the app through
# an Apple Event, not as a command-line argument -- a bare executable (tsheetw-osx-arm64) never
# sees it. So this builds a tiny AppleScript app, ~/Applications/tsheetw.app, whose only job is to
# receive the file and pass it on:  tsheetw-osx-arm64 <file>  (run in the background, so several
# files can be open at once). tsheetw-osx-arm64 itself shows a dialog only when something fails,
# exactly like tsheetw-win-x64.exe does on Windows.
#
# Uses only tools every macOS already has (osacompile, plutil, codesign, lsregister, osascript) --
# no Xcode needed. Writes nothing outside ~/Applications/tsheetw.app and the current user's
# Launch Services settings. Run unregister-c7-mac.sh (in this same folder) to undo it.
#
# ★ Written without a Mac to run it on -- not yet exercised on a real machine.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
target="$here/tsheetw-osx-arm64"
app="$HOME/Applications/tsheetw.app"
bundle_id="local.tsheet.tsheetw"
uti="local.tsheet.c7"
lsregister=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister

if [ "$(uname)" != "Darwin" ]; then
  echo "register-c7-mac.sh: this is for macOS (use register-c7.cmd on Windows)." >&2
  exit 1
fi
if [ ! -f "$target" ]; then
  echo "register-c7-mac.sh: not found: $target" >&2
  exit 1
fi

# git on Windows does not record the executable bit, and a browser download adds the quarantine
# flag -- either one stops these from starting at all.
for f in "$target" "$here/tsheet-osx-arm64"; do
  if [ -f "$f" ]; then
    chmod +x "$f"
    xattr -d com.apple.quarantine "$f" 2>/dev/null || true
  fi
done

# The path goes inside an AppleScript string literal: escape \ and " for it.
target_as=$(printf '%s' "$target" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g')

src="$(mktemp -d)/tsheetw.applescript"
cat > "$src" <<APPLESCRIPT
on open theItems
	repeat with anItem in theItems
		do shell script quoted form of "$target_as" & " " & quoted form of (POSIX path of anItem) & " > /dev/null 2>&1 &"
	end repeat
end open

on run
	display dialog "Double-click a .c7 file (or drop one onto this app) to open it with tsheet." buttons {"OK"} default button "OK" with title "tsheet"
end run
APPLESCRIPT

mkdir -p "$HOME/Applications"
rm -rf "$app"
osacompile -o "$app" "$src"
rm -f "$src"

plist="$app/Contents/Info.plist"
plutil -replace CFBundleIdentifier -string "$bundle_id" "$plist"
plutil -remove CFBundleDocumentTypes "$plist" 2>/dev/null || true
plutil -insert CFBundleDocumentTypes -xml "<array><dict>
  <key>CFBundleTypeName</key><string>tsheet C7 table</string>
  <key>CFBundleTypeRole</key><string>Editor</string>
  <key>LSHandlerRank</key><string>Owner</string>
  <key>LSItemContentTypes</key><array><string>$uti</string></array>
</dict></array>" "$plist"
plutil -remove UTImportedTypeDeclarations "$plist" 2>/dev/null || true
plutil -insert UTImportedTypeDeclarations -xml "<array><dict>
  <key>UTTypeIdentifier</key><string>$uti</string>
  <key>UTTypeDescription</key><string>tsheet C7 table</string>
  <key>UTTypeConformsTo</key><array><string>public.plain-text</string></array>
  <key>UTTypeTagSpecification</key><dict>
    <key>public.filename-extension</key><array><string>c7</string></array>
  </dict>
</dict></array>" "$plist"

# Editing Info.plist breaks the signature osacompile gave the app; Apple Silicon will not start an
# app whose signature does not match, so sign it again (ad hoc -- no developer account involved).
codesign --force --deep --sign - "$app"

"$lsregister" -f "$app"

# Make tsheetw.app the default for .c7. LSSetDefaultRoleHandlerForContentType is deprecated but
# still the only non-GUI way; if it refuses, say how to do the same thing by hand.
status=$(osascript -l JavaScript -e "ObjC.import('CoreServices'); \$.LSSetDefaultRoleHandlerForContentType(\$('$uti'), 0xFFFFFFFF, \$('$bundle_id'))" 2>&1 || true)

echo
echo "Registered .c7 files to open with:"
echo "  $app  ->  $target"
if [ "$status" != "0" ]; then
  echo
  echo "Could not set it as the default automatically ($status). Do it once by hand:"
  echo "  Finder: select any .c7 file -> Get Info -> Open with: tsheetw -> Change All..."
fi
echo "Run unregister-c7-mac.sh (in this same folder) to undo this."
