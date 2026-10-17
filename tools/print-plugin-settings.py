#!/usr/bin/env python3
"""この配布物を有効にするための settings.json の 2 キーを、manifest から起こして印字する。

  tools/print-plugin-settings.py                        # この clone を指す(絶対パス)
  tools/print-plugin-settings.py --github <owner/repo>  # GitHub のリポジトリを指す
  tools/print-plugin-settings.py --claude-project-dir   # <プロジェクト>/.agents/plugins に置いた物を指す

★ なぜ道具にするのか: 値を覚えてもらう形にしている限り、相手が持っている値は必ずどこかで古くなる
  (2026-09-21 に、便が 3 回続けて行き違い、そのたびに marketplace の根と plugin の名前が変わっていた)。
∴ 値を渡さず、値の出し方を渡す。ここが印字するものは、常に今の manifest から出ている。
"""
import json
import pathlib
import sys

repo = pathlib.Path(__file__).resolve().parent.parent
market = json.loads((repo / ".claude-plugin" / "marketplace.json").read_text(encoding="utf-8"))
args = sys.argv[1:]

if "--github" in args:
    slug = args[args.index("--github") + 1]
    source = {"source": "github", "repo": slug}
    note = [f"★ GitHub の {slug} を marketplace として指す。版を上げた物が、次のセッションで入る。",
            f"  (対話で入れるなら: /plugin marketplace add {slug} → /plugin install "
            + ", ".join(f"{p['name']}@{market['name']}" for p in market["plugins"]) + ")"]
elif "--claude-project-dir" in args:
    source = {"source": "directory", "path": '"$CLAUDE_PROJECT_DIR"/.agents/plugins'}
    note = ["★ path は $CLAUDE_PROJECT_DIR からの相対である ∴ そのリポジトリを clone した",
            "  他の利用者の手元でもそのまま効く(絶対パスだと必ず外れる)。"]
else:
    source = {"source": "directory", "path": str(repo)}
    note = ["★ path は絶対パスである —— この clone を動かすと、エラーではなく",
            "  「スキルが無い」という顔で黙って載らなくなる。動かしたらここを回し直すこと。"]

snippet = {
    "extraKnownMarketplaces": {market["name"]: {"source": source}},
    "enabledPlugins": {f"{p['name']}@{market['name']}": True for p in market["plugins"]},
}
print("★ この 2 キーを、使う側の settings.json に足す(値はこの manifest から起こしてある):")
print(json.dumps(snippet, ensure_ascii=False, indent=2))
print()
print("\n".join(note))
print()
print("★ Antigravity(agy)は marketplace を使わない —— <プロジェクト>/.agents/plugins/ に置いた時点で載る。")
print("  ただし `agy plugin list` には出ない(作業空間に手で置いた物は載らない。実測)。")
print("  確かめ方 = agy を起動してスキルが出るかを見る。")
