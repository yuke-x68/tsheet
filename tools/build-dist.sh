#!/usr/bin/env bash
# Build the tsheet binaries that get handed to someone who does not have .NET installed, plus
# (task021, R9) the Tsheet.Core/Tsheet.Formula DLLs Unity's own .NET (Mono, editor-side) can reference
# directly.
#
# Each CLI output is ONE self-contained, single-file executable: the .NET runtime is inside it, so
# there is nothing to install on the machine it is copied to and nothing else to copy alongside it.
# That is deliberate -- these are placed by hand, so "which files do I copy?" must have one answer.
#
#   ./tools/build-dist.sh              # every CLI platform (win-x64, linux-x64, osx-arm64), unity, and nuget
#   ./tools/build-dist.sh win-x64      # just one
#   ./tools/build-dist.sh unity        # just the Unity DLLs
#   ./tools/build-dist.sh nuget        # just the NuGet packages (Tsheet.Formula/Core/Binding/Xlsx)
#   TSHEET_VERSION=0.2.0 ./tools/build-dist.sh   # a release build: `tsheet --version` says 0.2.0
#                                                # (without it: 0.1.0-dev -- see src/Directory.Build.props)
#
# Output: dist/tsheet-<rid>[.exe], dist/unity/{Tsheet.Core.dll,Tsheet.Formula.dll,Tsheet.Binding.dll,README.txt},
# dist/nuget/Tsheet.{Formula,Core,Binding,Xlsx}.<version>.nupkg
# On win-x64, also: dist/tsheetw-win-x64.exe (task026, D28 item 2 -- the GUI build, WinExe, no
# console window; win-x64 only, since MessageBoxW is a Windows API -- linux-x64's own output does
# not grow), dist/register-c7.cmd, dist/unregister-c7.cmd.
# On osx-arm64, also: dist/tsheetw-osx-arm64 (the same GUI build; its dialog is osascript),
# dist/register-c7-mac.sh, dist/unregister-c7-mac.sh (copied from tools/mac/).
set -euo pipefail

cd "$(dirname "$0")/.."
targets=("$@")
# ★ osx-arm64 (依頼 2026-09-24、Intel Mac は不要): Apple Silicon の Mac 用。Linux の上で発行でき、
# ★ SDK が ad-hoc 署名(LC_CODE_SIGNATURE)まで付ける(実測)—— Apple Silicon は署名の無い実行ファイルを
# 起動しない。★ Mac の実機では確かめていない(こちらに Mac が無い)。
if [ ${#targets[@]} -eq 0 ]; then targets=(win-x64 linux-x64 osx-arm64 unity nuget); fi

# `tsheet --version` (task015 C1/C2) reports this commit. Measured 2026-09-21: the .NET 10 SDK
# already auto-populates SourceRevisionId (and so the commit) by running git itself when the
# working tree is a git checkout, with no property needed -- but that auto-detection depends on
# a `git` binary being on PATH at build time, which is not guaranteed on every machine this script
# might run on. Passing it explicitly here makes the commit independent of that: if git is
# missing or this is not a checkout, leave the property unset -- the SDK then omits the
# '+revision' suffix from the informational version, and VersionInfo.Commit() reports "unknown"
# rather than a fabricated hash.
revision=""
if command -v git > /dev/null && git rev-parse HEAD > /dev/null 2>&1; then
  revision="$(git rev-parse HEAD)"
fi

mkdir -p dist
for target in "${targets[@]}"; do
  if [ "$target" = "unity" ]; then
    # task021 B/R9 (D23, 2026-09-21 "Unity用はDLLで"): Tsheet.Core and
    # Tsheet.Formula already multi-target netstandard2.1 (see their .csproj files) precisely for
    # this -- Unity's Mono runtime can load a netstandard2.1 assembly directly, no .NET
    # host or single-file bundling involved, so this is a plain `dotnet build`, not `publish`.
    # Building Tsheet.Binding alone pulls in Tsheet.Core and Tsheet.Formula (via ProjectReference)
    # into the same output directory, so one netstandard2.1 build produces all three Unity DLLs.
    # ★ Tsheet.Xlsx (ClosedXML) is deliberately NOT built or copied here (task021 B2, R9): Unity
    # only ever reads the input columns its own importer already produces -- it has no need
    # for tsheet's own xlsx read/write path, and ClosedXML is not netstandard2.1-safe to assume
    # Unity can host anyway.
    out="$(mktemp -d)"
    dotnet build src/Tsheet.Binding/Tsheet.Binding.csproj \
      -c Release -f netstandard2.1 -p:DebugType=none ${TSHEET_VERSION:+-p:Version=$TSHEET_VERSION} \
      -o "$out" --nologo -v q > /dev/null

    mkdir -p dist/unity
    for dll in Tsheet.Core.dll Tsheet.Formula.dll Tsheet.Binding.dll; do
      test -f "$out/$dll" || { echo "unity build produced no $dll (looked in $out)" >&2; exit 1; }
      cp "$out/$dll" "dist/unity/$dll"
      printf '%s  %s\n' "$(du -h "dist/unity/$dll" | cut -f1)" "dist/unity/$dll"
    done
    rm -rf "$out"

    # task021 B3: says outright what is and is not in here, and that Unity itself was never run
    # against this -- this environment has no Unity to test with, so this must not claim it does.
    cat > dist/unity/README.txt <<'EOF'
tsheet for Unity
================

What this is
-------------
Tsheet.Core.dll, Tsheet.Formula.dll, and Tsheet.Binding.dll, built for netstandard2.1, so Unity's
own .NET runtime (Mono, in the editor) can reference them directly -- drop the DLLs into a Unity
project's Assets (e.g. Assets/Plugins/) the same way any other netstandard2.1 plugin DLL is added.

What is in these three DLLs
---------------------------
Tsheet.Core: reading and writing C7 text (.c7 files) -- parsing, validation, and the in-memory
document model.
Tsheet.Formula: the C7 formula allow-list and expression parser Tsheet.Core depends on.
Tsheet.Binding: attribute- and reflection-based schema validation and typed row binding over
Tsheet.Core (optional if you only read TsheetRow directly).

What is deliberately NOT in here
----------------------------------
Tsheet.Xlsx (the ClosedXML-based xlsx generate/read-back path) is not included. A Unity-side
importer only ever reads the input columns its own tooling already produces -- it does not need
tsheet's own spreadsheet round trip, so there is no xlsx (or ClosedXML) dependency to carry into
a Unity project.

Verified on real Unity (editor only)
------------------------------------
Tsheet.Core.dll and Tsheet.Formula.dll were verified on Unity 6000.3.21f1 (Mono 6.13) against a
170KB .c7 file. Tsheet.Binding.dll targets the same netstandard2.1 surface and references only
Tsheet.Core and netstandard 2.1, and has not been separately exercised in a Unity editor host
from this build environment.

IL2CPP is deliberately out of scope: these DLLs are for editor-side tooling and are not going into
a game build, so there is no AOT target to verify. Nothing here was written to avoid AOT hazards
(reflection, generic instantiation over value types) -- if these DLLs ever do need to go into a
player build, that is an unmeasured question, not a settled one.
EOF
    printf 'wrote dist/unity/README.txt\n'
    continue
  fi

  if [ "$target" = "nuget" ]; then
    # Pack through the full solution so every ProjectReference and PackageReference is resolved
    # into each .nuspec (an isolated single-project or --no-build pack can omit dependency groups).
    # dist/nuget is recreated on every run; do not point a consumer's live local feed directly at it.
    nuget_version="${TSHEET_VERSION:-0.1.0-dev}"
    revision_prop=()
    if [ -n "$revision" ]; then revision_prop=(-p:SourceRevisionId="$revision"); fi
    if [ -n "${TSHEET_VERSION:-}" ]; then revision_prop+=(-p:Version="$TSHEET_VERSION"); fi
    rm -rf dist/nuget
    mkdir -p dist/nuget
    pack_log="$(mktemp)"
    if ! dotnet pack Tsheet.slnx -c Release "${revision_prop[@]}" -o dist/nuget --nologo -v q > "$pack_log" 2>&1; then
      cat "$pack_log" >&2
      rm -f "$pack_log"
      exit 1
    fi
    rm -f "$pack_log"
    python3 tools/check-nupkg.py dist/nuget --version "$nuget_version"
    for pkg in dist/nuget/*.nupkg; do
      printf '%s  %s\n' "$(du -h "$pkg" | cut -f1)" "$pkg"
    done
    continue
  fi

  rid="$target"
  out="$(mktemp -d)"
  # DebugType=none keeps the .pdb out: a debug symbol file next to the executable is one more
  # thing to explain to whoever copies it, and it is not needed to run.
  revision_prop=()
  if [ -n "$revision" ]; then revision_prop=(-p:SourceRevisionId="$revision"); fi
  if [ -n "${TSHEET_VERSION:-}" ]; then revision_prop+=(-p:Version="$TSHEET_VERSION"); fi
  dotnet publish src/Tsheet.Cli \
    -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
    "${revision_prop[@]}" \
    -o "$out" --nologo -v q > /dev/null

  case "$rid" in
    win-*) src="$out/tsheet.exe"; dst="dist/tsheet-$rid.exe" ;;
    *)     src="$out/tsheet";     dst="dist/tsheet-$rid" ;;
  esac
  # Fail loudly rather than leaving a stale dist/ file looking like a fresh build.
  test -f "$src" || { echo "build produced no executable for $rid (looked for $src)" >&2; exit 1; }
  cp "$src" "$dst"
  chmod +x "$dst"
  rm -rf "$out"
  printf '%s  %s\n' "$(du -h "$dst" | cut -f1)" "$dst"

  if [ "$rid" = "osx-arm64" ]; then
    # ★(依頼「Mac 版も tsheetw を」2026-09-24): the same GUI build (Tsheet.Gui --
    # CliApp.Run, a dialog only on failure; the dialog is osascript on macOS instead of MessageBoxW),
    # plus the macOS counterpart of register-c7.cmd. Finder hands a double-clicked file to an .app
    # through an Apple Event, never as argv, so register-c7-mac.sh builds a tiny AppleScript app on
    # the Mac itself (osacompile -- a Mac-only tool) that passes the file on to tsheetw-osx-arm64.
    # The scripts live in tools/mac/ as ordinary files (they embed an AppleScript heredoc of their
    # own; nesting that inside a heredoc here is exactly the shape that silently eats text).
    # ★ Not exercised on a real Mac (none here).
    gui_out="$(mktemp -d)"
    dotnet publish src/Tsheet.Gui \
      -c Release -r osx-arm64 --self-contained true \
      -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
      "${revision_prop[@]}" \
      -o "$gui_out" --nologo -v q > /dev/null
    test -f "$gui_out/tsheetw" || { echo "build produced no executable for tsheetw osx-arm64 (looked for $gui_out/tsheetw)" >&2; exit 1; }
    cp "$gui_out/tsheetw" dist/tsheetw-osx-arm64
    chmod +x dist/tsheetw-osx-arm64
    rm -rf "$gui_out"
    printf '%s  %s\n' "$(du -h dist/tsheetw-osx-arm64 | cut -f1)" dist/tsheetw-osx-arm64

    for f in register-c7-mac.sh unregister-c7-mac.sh; do
      bash -n "tools/mac/$f"
      cp "tools/mac/$f" "dist/$f"
      chmod +x "dist/$f"
    done
    printf 'wrote dist/register-c7-mac.sh, dist/unregister-c7-mac.sh\n'
  fi

  if [ "$rid" = "win-x64" ]; then
    # task026 (docs/design.md D28 item 2): the GUI build -- OutputType=WinExe, no console
    # window -- is the .c7 file association target now (item 1: the tsheet-open.cmd launcher this
    # used to build is gone, along with the bridge-via-.cmd idea itself). MessageBoxW is a Windows
    # API, so this is only ever built for win-x64 (item 6 / A6) -- linux-x64's own dist output
    # does not grow.
    gui_out="$(mktemp -d)"
    dotnet publish src/Tsheet.Gui \
      -c Release -r win-x64 --self-contained true \
      -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
      "${revision_prop[@]}" \
      -o "$gui_out" --nologo -v q > /dev/null

    gui_src="$gui_out/tsheetw.exe"
    gui_dst="dist/tsheetw-win-x64.exe"
    test -f "$gui_src" || { echo "build produced no executable for tsheetw win-x64 (looked for $gui_src)" >&2; exit 1; }
    cp "$gui_src" "$gui_dst"
    chmod +x "$gui_dst"
    rm -rf "$gui_out"
    printf '%s  %s\n' "$(du -h "$gui_dst" | cut -f1)" "$gui_dst"

    # task026 (docs/design.md D28 item 6): a pair of HKCU-only (no admin rights needed) register/
    # unregister scripts that point Windows' file association straight at the GUI build's own
    # .exe -- no launcher script in between (item 1). Written as plain, human-readable batch files
    # rather than from any code here, since these are the only things in this repo that touch a
    # person's own machine's registry -- this is a registration tool, not the association target
    # itself, so being readable wins over being generated (same judgment as D26 item 5).
    #
    # ★ Cannot be exercised in this environment (no Windows to run it on) -- only that
    # build-dist.sh produces it (docs/design.md D28's own "未完").
    cat > dist/register-c7.cmd <<'EOF'
@echo off
setlocal
rem tsheet - register the .c7 file association for the CURRENT USER ONLY (task026,
rem docs/design.md D28 item 6). Everything below is written under HKCU\Software\Classes, never
rem HKLM, so this needs no administrator rights and does not touch any other user's settings or
rem any machine-wide file association.
rem
rem What this writes (four registry values, all under HKCU\Software\Classes):
rem   .c7                                (default) = tsheet.c7file
rem   .c7\ShellNew                       NullFile  = (empty)
rem   tsheet.c7file                      (default) = tsheet C7 table
rem   tsheet.c7file\shell\open\command   (default) = "<this folder>\tsheetw-win-x64.exe" "%1"
rem
rem .c7\ShellNew puts "tsheet C7 table" in Explorer's right-click New menu: it makes an empty .c7,
rem and double-clicking an empty .c7 starts a new book (the same as "tsheet new") -- type the
rem column names in row 1, the rows below, and save.
rem
rem This points straight at the GUI build (tsheetw-win-x64.exe) -- no launcher script in between,
rem the same way python.exe/pythonw.exe are two separate binaries a file association names
rem directly, not a wrapper batch file.
rem
rem Run unregister-c7.cmd (in this same folder) to remove exactly these values again.
set "TARGET=%~dp0tsheetw-win-x64.exe"
reg add "HKCU\Software\Classes\.c7" /ve /d "tsheet.c7file" /f
reg add "HKCU\Software\Classes\.c7\ShellNew" /v NullFile /t REG_SZ /d "" /f
reg add "HKCU\Software\Classes\tsheet.c7file" /ve /d "tsheet C7 table" /f
reg add "HKCU\Software\Classes\tsheet.c7file\shell\open\command" /ve /d "\"%TARGET%\" \"%%1\"" /f
echo.
echo Registered .c7 files to open with:
echo   %TARGET%
echo Right-click New now has "tsheet C7 table" (if it does not show yet, sign out and back in).
echo Run unregister-c7.cmd (in this same folder) to undo this.
endlocal
EOF

    cat > dist/unregister-c7.cmd <<'EOF'
@echo off
setlocal
rem tsheet - undo everything register-c7.cmd wrote (task024 C2, docs/design.md D26 item 5).
rem Removes exactly the two keys register-c7.cmd created under HKCU\Software\Classes (.c7 takes its
rem ShellNew entry -- the right-click New menu item -- with it). This does
rem NOT restore whatever .c7 was associated with before register-c7.cmd ran (if anything) --
rem register-c7.cmd never recorded a prior value, so there is nothing saved to restore it from.
reg delete "HKCU\Software\Classes\.c7" /f
reg delete "HKCU\Software\Classes\tsheet.c7file" /f
echo.
echo Removed the .c7 file association tsheet's register-c7.cmd created.
endlocal
EOF

    # Windows batch files are conventionally CRLF; heredocs above wrote plain LF.
    for f in dist/register-c7.cmd dist/unregister-c7.cmd; do
      sed -i 's/$/\r/' "$f"
    done
    printf 'wrote dist/register-c7.cmd, dist/unregister-c7.cmd\n'
  fi
done
