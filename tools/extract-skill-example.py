#!/usr/bin/env python3
"""SKILL.md に載せた .c7 の例を取り出す(tools/install-skill.sh の関門が使う)。

★ 例はちょうど 1 つであること。0 個なら消えた、2 個以上ならどちらを検めたのか
   分からなくなる —— どちらも「検めたつもり」で素通りする形なので、数で止める。
"""
import pathlib
import re
import sys

if len(sys.argv) != 3:
    sys.exit("usage: extract-skill-example.py <SKILL.md> <out.c7>")

text = pathlib.Path(sys.argv[1]).read_text(encoding="utf-8")
blocks = re.findall(r"^```\n(.*?)^```", text, re.S | re.M)
examples = [b for b in blocks if b.lstrip().startswith("---\nc7:")]
if len(examples) != 1:
    sys.exit(f"★ .c7 の例が {len(examples)} 個ある(1 個であるべき)")

pathlib.Path(sys.argv[2]).write_text(examples[0], encoding="utf-8")
