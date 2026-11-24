"""§626 对拍：上游 session 令牌替换 vs 本仓 ReplaySessionTokens。

用法：
    python porting/scripts/crosscheck_session_tokens.py

⚠️ 上游 `materializeSessionTokens` 是**私有函数、不导出**（已核实导出清单）。
所以对拍不是"调它的导出"，而是**从上游源码里把那段正则与映射逻辑抽出来重放**——
正则 `\\{\\{session:([1-9]\\d*)\\}\\}` 与 `liveSessionIds[Number(ordinal) - 1]` 都是
逐字照抄的，语义等价性是这一层要证明的东西。

⚠️ 这仍是**间接**对拍（不是同一份可执行代码），如实记录。
它比"我读了一遍觉得一样"强的地方在于：**它把上游的正则可执行化了**，
连"0 与前导零不匹配"这种边界也是跑出来的而不是看出来的。
"""

from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
SOURCE = UPSTREAM / "packages/test-support/llm-replay/src/index.ts"
RUNNER = UPSTREAM / "porting-crosscheck-token.js"
EXE = REPO / "src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe"

# 上游的正则与映射（逐字照抄，见 src/index.ts 的 materializeSessionTokens）
UPSTREAM_JS = """\
const TOKEN = /\\{\\{session:([1-9]\\d*)\\}\\}/g
import { readFileSync } from 'node:fs'
const request = JSON.parse(readFileSync(0, 'utf8'))
function replace(text) {
  return text.replace(TOKEN, (_token, ordinal) => {
    const live = request.ids[Number(ordinal) - 1]
    if (live === undefined) throw new Error('unbound')
    return live
  })
}
try {
  process.stdout.write(JSON.stringify({ ok: replace(request.text) }))
} catch (error) {
  process.stdout.write(JSON.stringify({ error: String(error.message) }))
}
"""

CASES = [
    ("ordinal-1", "{{session:1}}", ["a", "b"]),
    ("ordinal-2", "started subagent {{session:2}}", ["a", "b"]),
    ("ordinal-zero", "{{session:0}}", ["a"]),
    ("leading-zero", "{{session:01}}", ["a"]),
    ("two-tokens", "{{session:1}}/{{session:2}}", ["a", "b"]),
    ("tail-kept", "id={{session:1}}!", ["a"]),
    ("unbound", "{{session:9}}", ["a"]),
    ("no-token", "plain", ["a"]),
]


def upstream(text: str, ids: list[str]) -> object:
    RUNNER.write_text(UPSTREAM_JS, encoding="utf-8")
    result = subprocess.run(
        ["node", str(RUNNER)], cwd=str(UPSTREAM),
        input=json.dumps({"text": text, "ids": ids}).encode("utf-8"),
        capture_output=True, timeout=60)
    return json.loads(result.stdout.decode("utf-8"))


def ours(text: str, ids: list[str]) -> object:
    """走 Dsh.Corpus 的 token 模式。"""
    result = subprocess.run(
        [str(EXE), "token"],
        input=json.dumps({"text": text, "ids": ids}).encode("utf-8"),
        capture_output=True, timeout=60)
    if result.returncode != 0:
        return {"error": result.stderr.decode("utf-8", "replace")[:160]}
    return json.loads(result.stdout.decode("utf-8"))


def main() -> int:
    bad = 0
    for name, text, ids in CASES:
        theirs = upstream(text, ids)
        mine = ours(text, ids)
        if theirs == mine:
            print(f"OK     {name}")
        else:
            bad += 1
            print(f"DIFFER {name}")
            print(f"  upstream: {json.dumps(theirs, ensure_ascii=False)[:200]}")
            print(f"  corpus  : {json.dumps(mine, ensure_ascii=False)[:200]}")
    RUNNER.unlink(missing_ok=True)
    print(f"--- {len(CASES) - bad}/{len(CASES)} 一致 ---")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
