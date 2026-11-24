"""§622 对拍：上游 resolveScriptedEntry vs 本仓 ReplayPlaceholders。

用法：
    python porting/scripts/crosscheck_replay_placeholders.py

上游吃 `ReplayEntry`（`{kind:'chunks',chunks:[…]}`）与消息数组；
本仓走 `Dsh.Corpus placeholder` 模式，输入的**字节形态两边一致**——
都是"一份 JSON 对象，含 entry 与 messages"。

⚠️ 比的是"替换后的 chunk 序列"。语料的收集方式两边必须等价（见 §622 记录）：
上游用 `Object.values` 递归消息对象，本仓用消息的 JSON 形态递归——两者看到的叶子相同。
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
RUNNER = UPSTREAM / "porting-crosscheck-placeholder.js"


def msg(text: str, mid: str = "u1") -> dict:
    return {
        "role": "user",
        "content": [{"type": "text", "text": text}],
        "source": {"kind": "user"},
        "id": mid,
    }


def entry(*texts: str) -> dict:
    return {
        "kind": "chunks",
        "chunks": [{"type": "text-delta", "index": 0, "text": t} for t in texts],
    }


CASES: list[dict] = [
    {"name": "identity-pattern",
     "entry": entry("{{fromRequest:g-[0-9]+}}"),
     "messages": [msg("goal g-1234 began")]},
    {"name": "last-match-wins",
     "entry": entry("{{fromRequest:g-[0-9]+}}"),
     "messages": [msg("old g-1111 here", "u1"), msg("new g-2222 here", "u2")]},
    {"name": "capture-group",
     "entry": entry("{{fromRequest:id=(g-[0-9]+);}}"),
     "messages": [msg("id=g-9999;")]},
    {"name": "brace-quantifier",
     "entry": entry("{{fromRequest:[0-9a-f]{4}}}"),
     "messages": [msg("hash deadbeef ok")]},
    {"name": "two-placeholders",
     "entry": entry("{{fromRequest:a=([0-9]+)}}/{{fromRequest:b=([0-9]+)}}"),
     "messages": [msg("a=1 b=2")]},
    {"name": "tail-kept",
     "entry": entry("v={{fromRequest:n=([0-9]+)}}!"),
     "messages": [msg("n=42")]},
    {"name": "no-placeholder",
     "entry": entry("plain text"),
     "messages": [msg("anything")]},
]

NODE_SOURCE = """\
import { readFileSync } from 'node:fs'
import { resolveScriptedEntry } from './packages/test-support/llm-replay/lib/index.js'

const request = JSON.parse(readFileSync(0, 'utf8'))
process.stdout.write(JSON.stringify(resolveScriptedEntry(request.entry, request.messages)))
"""


def write_runner() -> None:
    RUNNER.write_text(NODE_SOURCE, encoding="utf-8")


def upstream(case: dict) -> object:
    result = subprocess.run(
        ["node", str(RUNNER)],
        cwd=str(UPSTREAM),
        input=json.dumps({"entry": case["entry"], "messages": case["messages"]},
                         ensure_ascii=False).encode("utf-8"),
        capture_output=True,
        timeout=120,
    )
    if result.returncode != 0:
        return {"error": result.stderr.decode("utf-8", "replace").strip().splitlines()[-1][:200]}
    return json.loads(result.stdout.decode("utf-8"))


def corpus(case: dict) -> object:
    exe = REPO / "src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe"
    result = subprocess.run(
        [str(exe), "placeholder"],
        input=json.dumps({"entry": case["entry"], "messages": case["messages"]},
                         ensure_ascii=False).encode("utf-8"),
        capture_output=True,
        timeout=120,
    )
    if result.returncode != 0:
        return {"error": result.stderr.decode("utf-8", "replace").strip().splitlines()[-1][:200]}
    return json.loads(result.stdout.decode("utf-8"))


def main() -> int:
    write_runner()
    bad = 0
    for case in CASES:
        mine = corpus(case)
        theirs = upstream(case)
        if mine == theirs:
            print(f"OK     {case['name']}")
        else:
            bad += 1
            print(f"DIFFER {case['name']}")
            print(f"  upstream: {json.dumps(theirs, ensure_ascii=False)[:240]}")
            print(f"  corpus  : {json.dumps(mine, ensure_ascii=False)[:240]}")
    RUNNER.unlink(missing_ok=True)
    print(f"--- {len(CASES) - bad}/{len(CASES)} 一致 ---")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
