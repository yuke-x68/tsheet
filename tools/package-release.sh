#!/usr/bin/env bash
# Pack what tools/build-dist.sh wrote into dist/ as the files a GitHub Release carries.
#
#   tools/package-release.sh <version> <out-dir>      # e.g. tools/package-release.sh 0.2.0 out/
#
# Run tools/build-dist.sh (with TSHEET_VERSION=<version>) first. Writes into <out-dir>:
#   tsheet-<version>-win-x64.zip        CLI, tsheetw (no console window), register/unregister-c7.cmd
#   tsheet-<version>-osx-arm64.tar.gz   CLI, tsheetw, register/unregister-c7-mac.sh (tar keeps the execute bits)
#   tsheet-<version>-linux-x64.tar.gz   CLI
#   tsheet-<version>-unity.zip          Tsheet.Core.dll, Tsheet.Formula.dll, Tsheet.Binding.dll, README.txt
#   Tsheet.{Formula,Core,Binding,Xlsx}.<version>.nupkg  NuGet packages (local feed / CI restore)
#   tsheet-c7-plugin-<version>.zip      the agent plugin: unzip into <project>/.agents/plugins/
#                                       (the same shape tools/install-skill.sh places)
#   SHA256SUMS.txt
# Every archive also carries LICENSE and NOTICE.
set -euo pipefail

version="${1:?usage: package-release.sh <version> <out-dir>}"
out="${2:?usage: package-release.sh <version> <out-dir>}"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dist="$here/dist"

need() { for f in "$@"; do test -f "$dist/$f" || { echo "missing dist/$f -- run tools/build-dist.sh first" >&2; exit 1; }; done; }
need tsheet-win-x64.exe tsheetw-win-x64.exe register-c7.cmd unregister-c7.cmd \
     tsheet-osx-arm64 tsheetw-osx-arm64 register-c7-mac.sh unregister-c7-mac.sh \
     tsheet-linux-x64 unity/Tsheet.Core.dll unity/Tsheet.Formula.dll unity/Tsheet.Binding.dll unity/README.txt \
     nuget/Tsheet.Formula."$version".nupkg nuget/Tsheet.Core."$version".nupkg \
     nuget/Tsheet.Binding."$version".nupkg nuget/Tsheet.Xlsx."$version".nupkg

python3 "$here/tools/check-nupkg.py" "$dist/nuget" --version "$version"

# A release must say its own version: a binary built without TSHEET_VERSION says 0.1.0-dev.
said="$("$dist/tsheet-linux-x64" --version | sed -n 's/^ *version: *//p')"
if [ "$said" != "$version" ]; then
  echo "dist/tsheet-linux-x64 says version '$said', not '$version' -- rebuild with TSHEET_VERSION=$version" >&2
  exit 1
fi

mkdir -p "$out"
out="$(cd "$out" && pwd)"
stage="$(mktemp -d)"; trap 'rm -rf "$stage"' EXIT

# zip/tar one staged directory: <name>/ with the given dist files plus LICENSE and NOTICE.
pack() {
  local kind="$1" name="$2"; shift 2
  local dir="$stage/$name"
  mkdir -p "$dir"
  for f in "$@"; do cp -p "$dist/$f" "$dir/"; done
  cp "$here/LICENSE" "$here/NOTICE" "$dir/"
  if [ "$kind" = zip ]; then
    (cd "$stage" && python3 - "$name" "$out/$name.zip" <<'PY'
import os, sys, zipfile
name, dest = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk(name):
        for f in sorted(files):
            path = os.path.join(root, f)
            info = zipfile.ZipInfo.from_file(path)
            info.compress_type = zipfile.ZIP_DEFLATED
            with open(path, "rb") as fh:
                z.writestr(info, fh.read())
PY
    )
  else
    tar -C "$stage" -czf "$out/$name.tar.gz" "$name"
  fi
}

pack zip "tsheet-$version-win-x64" tsheet-win-x64.exe tsheetw-win-x64.exe register-c7.cmd unregister-c7.cmd
pack tar "tsheet-$version-osx-arm64" tsheet-osx-arm64 tsheetw-osx-arm64 register-c7-mac.sh unregister-c7-mac.sh
pack tar "tsheet-$version-linux-x64" tsheet-linux-x64
pack zip "tsheet-$version-unity" unity/Tsheet.Core.dll unity/Tsheet.Formula.dll unity/Tsheet.Binding.dll unity/README.txt

for pkg in Tsheet.Formula Tsheet.Core Tsheet.Binding Tsheet.Xlsx; do
  cp -p "$dist/nuget/$pkg.$version.nupkg" "$out/$pkg.$version.nupkg"
done

# The plugin: the bundle tools/install-skill.sh places, zipped with its top level being the
# .agents/plugins/ contents (so it unzips straight into that directory).
python3 "$here/tools/make-plugin-bundle.py" "$stage/plugin" > /dev/null
(cd "$stage/plugin" && python3 - "$out/tsheet-c7-plugin-$version.zip" <<'PY'
import os, sys, zipfile
with zipfile.ZipFile(sys.argv[1], "w", zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk("."):
        for f in sorted(files):
            z.write(os.path.join(root, f), os.path.relpath(os.path.join(root, f), "."))
PY
)

(cd "$out" && sha256sum -- *.zip *.tar.gz *.nupkg > SHA256SUMS.txt)
ls -l "$out"
