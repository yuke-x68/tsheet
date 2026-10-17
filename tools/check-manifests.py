#!/usr/bin/env python3
"""marketplace / plugin / SKILL.md の名前が互いに一致しているかを検める。

★ なぜ自前で見るのか: `claude plugin validate --strict` は
  (a) marketplace の plugins[].name と plugin.json の name のずれ
  (b) SKILL.md の前付けから name が消えていること
  のどちらも **素通しする**(2026-09-21 実測、陽性対照つき)。
  ★ どちらも「marketplace には出るのに使えない」という、両方の側に誤りが見えない形で落ちる。
"""
import json
import pathlib
import re
import sys

if len(sys.argv) < 3:
    sys.exit("usage: check-manifests.py <marketplace の根(リポジトリの根)> <SKILL.md>...")

root = pathlib.Path(sys.argv[1])
skills = [pathlib.Path(a) for a in sys.argv[2:]]

market = json.loads((root / ".claude-plugin" / "marketplace.json").read_text(encoding="utf-8"))
names = []
for entry in market["plugins"]:
    src = (root / entry["source"]).resolve()
    manifest = json.loads((src / ".claude-plugin" / "plugin.json").read_text(encoding="utf-8"))
    if manifest["name"] != entry["name"]:
        sys.exit(f"★★ 名前がずれている: marketplace は {entry['name']!r}、plugin.json は {manifest['name']!r}")
    # ★ 版もずれていないか。Claude Code は版ごとにキャッシュする(install-skill.sh の ⓪b)。
    if entry.get("version") != manifest.get("version"):
        sys.exit(f"★★ 版がずれている: marketplace は {entry.get('version')!r}、plugin.json は {manifest.get('version')!r}")
    names.append(entry["name"])

    # ★ Antigravity は manifest を **ディレクトリ直下の plugin.json** で読む
    #   (Claude Code の .claude-plugin/plugin.json とは別物。公式文書 antigravity.google/docs/plugins/)。
    #   ★★ 無くても Claude Code 側は何も言わない —— ★ agy で「載らない」だけで、誰も気づかない。
    agy = src / "plugin.json"
    if not agy.is_file():
        sys.exit(f"★★ Antigravity の manifest が無い: {agy} — agy では載らない(plugin.json はディレクトリ直下)")
    agy_manifest = json.loads(agy.read_text(encoding="utf-8"))
    if agy_manifest.get("name") != entry["name"]:
        sys.exit(f"★★ Antigravity の名前がずれている: {agy_manifest.get('name')!r} ≠ {entry['name']!r}")
    if not re.fullmatch(r"[a-zA-Z0-9\-_]+", agy_manifest["name"]):
        sys.exit(f"★★ Antigravity が許す名前の形ではない(^[a-zA-Z0-9-_]+$): {agy_manifest['name']!r}")

declared_names = []
for skill in skills:
    # ★ BOM は先に名指しする。両エージェントとも BOM を前付けの一部として読んでしまうので
    #   前付けが丸ごと無いのと同じ結果になるが、★ 直し方が全く違う ∴ 別の文面で言う。
    if skill.read_bytes().startswith(b"\xef\xbb\xbf"):
        sys.exit(f"★★ BOM が付いている: {skill} — 前付けが読まれなくなる(UTF-8 の BOM 無しで保存すること)")

    # SKILL.md の前付けの name は、それを入れているディレクトリ名と一致していなければならない。
    text = skill.read_text(encoding="utf-8")
    front = re.match(r"---\n(.*?)\n---\n", text, re.S)
    if front is None:
        sys.exit(f"★★ 前付けが無い: {skill}")
    declared = re.search(r"^name:\s*(\S+)\s*$", front.group(1), re.M)
    if declared is None:
        sys.exit(f"★★ 前付けに name が無い: {skill}")
    if declared.group(1) != skill.parent.name:
        sys.exit(f"★★ スキル名がずれている: 前付けは {declared.group(1)!r}、ディレクトリは {skill.parent.name!r}")
    if not re.search(r"^description:\s*\S", front.group(1), re.M):
        sys.exit(f"★★ 前付けに description が無い: {skill}")

    declared_names.append(declared.group(1))

print(f"名前の照合: marketplace={names} / Antigravity の plugin.json / スキル={declared_names} — すべて一致")
