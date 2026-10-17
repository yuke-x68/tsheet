#!/usr/bin/env bash
# プラグインの中身を変えたのに、版を上げ忘れていないかを検める。
#
#   tools/check-version-bump.sh <plugin.json(.claude-plugin/ の物)> <中身のパス>...
#
# ★ Claude Code は marketplace のプラグインを **版ごとに**キャッシュする
#   (~/.claude/plugins/cache/<marketplace>/<plugin>/<版>/)。版が同じなら中身を読み直さない。
#   エラーは出ない —— 古いスキルが黙って効き続ける。
#   実測 2026-09-28: 置き場の写しは新しくなっていたのに、Claude Code は版 0.1.0 のキャッシュにある
#   1 週間前のスキルを読み続けていた。(Antigravity は置き場を直接読むので、この穴は無い。)
# 判定: 版が HEAD と同じで、かつ、最後に版を変えた commit の後(作業ツリーを含む)で中身が変わっていれば止まる。
# git の作業ツリーでない所(展開した zip など)では何もしない。
set -euo pipefail

pj="${1:?usage: check-version-bump.sh <plugin.json> <path>...}"; shift
[ "$#" -gt 0 ] || { echo "usage: check-version-bump.sh <plugin.json> <path>..." >&2; exit 2; }
repo="$(git -C "$(dirname "$pj")" rev-parse --show-toplevel 2>/dev/null || true)"
ver_of() { python3 -c 'import json,sys; print(json.load(sys.stdin)["version"])'; }
now_ver="$(ver_of < "$pj")"
[ -n "$repo" ] || { echo "版の上げ忘れ: git の外なので見ない(プラグイン $now_ver)"; exit 0; }

rel_pj="$(realpath --relative-to="$repo" "$pj")"
paths=(); for p in "$@"; do paths+=("$(realpath --relative-to="$repo" "$p")"); done
head_ver="$(git -C "$repo" show "HEAD:$rel_pj" 2>/dev/null | ver_of 2>/dev/null || true)"
if [ "$now_ver" = "$head_ver" ]; then
  last="$(git -C "$repo" log -1 --format=%H -G'"version"' -- "$rel_pj")"
  changed="$( { [ -n "$last" ] && git -C "$repo" diff --name-only "$last" HEAD -- "${paths[@]}"
                git -C "$repo" status --porcelain --untracked-files=all -- "${paths[@]}" | cut -c4-; } | sort -u)"
  if [ -n "$changed" ]; then
    echo "★★ プラグインの中身が版 $now_ver の後で変わっているのに、版が上がっていない:" >&2
    echo "$changed" | sed 's/^/  /' >&2
    echo "★  $rel_pj の version を上げること(marketplace.json に版があれば、そちらも)。" >&2
    exit 1
  fi
fi
echo "版の上げ忘れ: なし(${rel_pj%/.claude-plugin/plugin.json} $now_ver)"
