#!/usr/bin/env python3
"""プラグインを、それだけで立つ 1 つのディレクトリにまとめる。

  tools/make-plugin-bundle.py <出力先> [<足すプラグインのディレクトリ>...]

出力先にできるもの:
  <出力先>/tsheet-c7/…                        ← plugin/tsheet-c7 の写し(Antigravity はこれを直接読む)
  <出力先>/.claude-plugin/marketplace.json    ← Claude Code がこのディレクトリを marketplace として指すため

使う所は 2 つ:
  - tools/install-skill.sh <木>: <木>/.agents/plugins/ に置く。
  - Release の zip(tools/package-release.sh): 展開した所に、上と同じ形ができる。

足すプラグイン(.claude-plugin/plugin.json を持つディレクトリ)は、同じ marketplace に並べて入れる。
別のリポジトリで持つ非公開のプラグインを、同じ置き場に置く時に使う。

★ marketplace.json は手で書かずに、リポジトリの根の .claude-plugin/marketplace.json から起こす。
  2 枚を手で持つと、必ず片方が腐る。
  ★ 根の物は source が "./plugin/tsheet-c7" で、まとめた物では "./tsheet-c7" になる。
    plugins[].source は marketplace の根からの相対でしか書けず、'..' を含められない。
"""
import json
import pathlib
import shutil
import sys

if len(sys.argv) < 2:
    sys.exit("usage: make-plugin-bundle.py <出力先> [<足すプラグインのディレクトリ>...]")

repo = pathlib.Path(__file__).resolve().parent.parent
out = pathlib.Path(sys.argv[1])
market = json.loads((repo / ".claude-plugin" / "marketplace.json").read_text(encoding="utf-8"))

out.mkdir(parents=True, exist_ok=True)
for entry in market["plugins"]:
    src = (repo / entry["source"]).resolve()
    dst = out / src.name
    if dst.exists():
        shutil.rmtree(dst)
    shutil.copytree(src, dst)
    entry["source"] = f"./{src.name}"

for extra in sys.argv[2:]:
    src = pathlib.Path(extra).resolve()
    manifest = json.loads((src / ".claude-plugin" / "plugin.json").read_text(encoding="utf-8"))
    if any(e["name"] == manifest["name"] for e in market["plugins"]):
        sys.exit(f"★★ 同じ名前のプラグインが既にある: {manifest['name']}")
    dst = out / src.name
    if dst.exists():
        shutil.rmtree(dst)
    shutil.copytree(src, dst)
    market["plugins"].append({k: manifest[k] for k in ("name", "description", "version", "author") if k in manifest}
                             | {"source": f"./{src.name}"})

(out / ".claude-plugin").mkdir(exist_ok=True)
(out / ".claude-plugin" / "marketplace.json").write_text(
    json.dumps(market, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
print(f"まとめた: {out}/ ({', '.join(e['name'] for e in market['plugins'])})")
