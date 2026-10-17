#!/usr/bin/env bash
# tsheet の配布プラグインを検め、エージェントの木に置く。
#
# ★ 正本は plugin/tsheet-c7/skills/tsheet-c7/SKILL.md ただ 1 つ。
#   Antigravity と Claude Code は skills の前付けの形が同じなので、変換は要らない(素の複製)。
#
# 使い方:
#   tools/install-skill.sh                            # 検めるだけ(置かない)
#   tools/install-skill.sh <エージェントの木のルート>  # 検めてから置く
#
# 置く先: <木>/.agents/plugins/(tools/make-plugin-bundle.py がまとめた形)。1 箇所で両方に効く。
#   <木>/.agents/plugins/tsheet-c7/plugin.json          ← Antigravity が読む manifest
#   <木>/.agents/plugins/tsheet-c7/skills/…/SKILL.md    ← 本文(両者が同じものを読む)
#   <木>/.agents/plugins/.claude-plugin/marketplace.json ← Claude Code の marketplace
#
# ★ Antigravity の作法(公式文書 https://antigravity.google/docs/plugins/):
#   - プラグイン = ディレクトリ。manifest は **ディレクトリ直下の plugin.json**
#     (Claude Code の .claude-plugin/plugin.json とは別物。両方置いてある)。
#   - 置き場は <木>/.agents/plugins/(作業空間単位)か ~/.gemini/config/plugins/(全体)。
# ★ Claude Code は、写しを置かずに marketplace を指すのが本筋。
#   このリポジトリの根の .claude-plugin/marketplace.json がそれである(GitHub のリポジトリとしても指せる)。
#   有効化の 2 キーは tools/print-plugin-settings.py が印字する。
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
src="$here/plugin/tsheet-c7/skills/tsheet-c7/SKILL.md"
target="${1:-}"

[ -f "$src" ] || { echo "★ 正本が無い: $src" >&2; exit 1; }
if [ -n "$target" ] && [ ! -d "$target" ]; then
  echo "★ 置き先が無い: $target" >&2
  exit 1
fi

# ★ 腐り検出 ⓪: marketplace の plugins[].name と、その plugin.json の name・版が一致しているか。
#   ずれていると marketplace には出るのに有効化できない。
#   `claude plugin validate --strict` はこのずれを素通しする(実測 2026-09-21)∴ 自分で見る。
skills=( "$here"/plugin/tsheet-c7/skills/*/SKILL.md )
python3 "$here/tools/check-manifests.py" "$here" "${skills[@]}"

# ★ 腐り検出 ⓪b: 中身を変えたのに、プラグインの版を上げ忘れていないか(理由は check-version-bump.sh の冒頭)。
pj="$here/plugin/tsheet-c7/.claude-plugin/plugin.json"
now_ver="$(python3 -c 'import json,sys; print(json.load(sys.stdin)["version"])' < "$pj")"
"$here/tools/check-version-bump.sh" "$pj" "$here/plugin" "$here/.claude-plugin"

# ★ 腐り検出 ①: スキル本文が名乗る C7 の版と、実物の tsheet が実装している版を突き合わせる。
declared="$(grep -o 'C7 v[0-9]\+\.[0-9]\+' "$src" | head -1 | sed 's/^C7 v//')"
tsheet_bin=""
for cand in "$(command -v tsheet || true)" "$here/dist/tsheet-linux-x64"; do
  [ -n "$cand" ] && [ -x "$cand" ] && { tsheet_bin="$cand"; break; }
done
if [ -n "$tsheet_bin" ]; then
  actual="$("$tsheet_bin" --version 2>/dev/null | sed -n 's/^ *c7: *//p' | head -1)"
  if [ -n "$actual" ] && [ "$actual" != "$declared" ]; then
    echo "★★ スキルは C7 v$declared を名乗っているが、tsheet は v$actual を実装している。" >&2
    echo "★  先に $src を直すこと(置かずに終わる)。" >&2
    exit 1
  fi
  echo "版の照合: スキル=v$declared / tsheet=v${actual:-?} — 一致"
else
  echo "版の照合: tsheet が見つからないので飛ばした(スキルは v$declared を名乗っている)"
fi

# ★ 腐り検出 ②: スキル本文に載せた .c7 の例が、実物の tsheet を本当に通るか。
#   agent はここをそのまま写す ∴ 通らない例を配ると、写した相手が失敗する。
#   check だけでなく fmt --check も見る(整形用の空白は check を通るが正規形ではない)。
if [ -n "$tsheet_bin" ]; then
  ex="$(mktemp)"; trap 'rm -f "$ex"' EXIT
  python3 "$here/tools/extract-skill-example.py" "$src" "$ex"
  for step in check "fmt --check"; do
    if ! "$tsheet_bin" $step "$ex" >/dev/null 2>&1; then
      echo "★★ スキル本文の .c7 の例が 'tsheet $step' を通らない。置かずに終わる。" >&2
      "$tsheet_bin" $step "$ex" >&2 || true
      exit 1
    fi
  done
  "$tsheet_bin" eval "$ex" >/dev/null || { echo "★★ 例の数式が評価できない。置かずに終わる。" >&2; exit 1; }
  echo "例の検証: check / fmt --check / eval — すべて通った"
fi

# ★ 腐り検出 ③(任意): 公式の検証も通す。上の ⓪ が見るものは見てくれないので、足し算である。
if command -v claude >/dev/null 2>&1; then
  for root in "$here" "$here/plugin/tsheet-c7"; do
    claude plugin validate "$root" --strict >/dev/null 2>&1 \
      || { echo "★★ claude plugin validate --strict が '$root' で落ちた。置かずに終わる。" >&2
           claude plugin validate "$root" --strict >&2 || true; exit 1; }
  done
  echo "公式の検証: marketplace と plugin — どちらも緑(--strict)"
fi

if [ -z "$target" ]; then
  echo "★ 検めるだけで終わった(置き先が指定されていない)。"
  echo
  # 有効化の 2 キーは、覚えてもらわず毎回ここから起こす(tools/print-plugin-settings.py の冒頭参照)。
  python3 "$here/tools/print-plugin-settings.py"
  exit 0
fi

dst="$target/.agents/plugins"
python3 "$here/tools/make-plugin-bundle.py" "$dst"
find "$dst" -type f | sed 's/^/  /'
echo
echo "★ Antigravity(agy): 作業空間単位の置き場に入った。"
echo "★ 'agy plugin list' には出ない —— あれは CLI で install して ~/.gemini/antigravity-cli/plugins/ に"
echo "  staged された物の一覧であって、作業空間に手で置いた物は載らない(実測 2026-09-21)。"
echo "★ 確かめ方 = agy を起動して、スキルが出るかを見る。出れば効いている。"
echo "★ CLI から使うなら --add-dir <木の絶対パス> が要る(実測。相対パスでは 0 件)。"
echo "★ 写しは置いた時点の版である —— スキルを直したら、ここをもう一度回すこと。"
echo "★ Claude Code: 次にセッションを始めた時に、版 $now_ver が入る(marketplace の autoUpdate が有効なら)。"
echo "  確かめ方 = ~/.claude/plugins/cache/tsheet/tsheet-c7/$now_ver/ ができているか。古い版の所しか無ければ、まだ古いスキルが効いている。"
echo
python3 "$here/tools/print-plugin-settings.py" --claude-project-dir
