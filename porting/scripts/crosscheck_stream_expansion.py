"""§620 对拍：上游 expandAssistantStream vs 本仓 AssistantStreamExpansion。

用法：
    python porting/scripts/crosscheck_stream_expansion.py

它做三件事：
1. 造几组紧凑记录（覆盖 text / reasoning / tool-call / raw / 混合）；
2. 让**上游** `packages/llm/llm/lib/index.js`（或 `assistant-stream` 子路径）
   展开一次，拿到基准；
3. 让**本仓** `Dsh.Corpus stream-expand` 展开一次，逐字节比对。

⚠️ 对拍只能比"能表达的部分"。上游的 `name` 缺席与 `null` 在 JSON 里都看不到区别，
所以工具链会先归一化成 `"name": null`。
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
NODE_RUNNER = UPSTREAM / "porting-crosscheck-stream.js"

CASES: list[dict] = [
    {
        "name": "text-run",
        "stream": [
            {"type": "text-chunks", "time0": 100, "index": 0, "dt": [10, 20], "texts": ["a", "b", "c"]},
        ],
    },
    {
        "name": "reasoning-run",
        "stream": [
            {"type": "reasoning-chunks", "time0": 0, "index": 1, "dt": [5], "texts": ["x", "y"]},
        ],
    },
    {
        "name": "tool-call-with-name",
        "stream": [
            {
                "type": "tool-call-chunks", "time0": 0, "index": 2, "dt": [7],
                "id": "call-1", "name": "read_file", "args": ["{\"pa", "th\":\"a\"}"],
            },
        ],
    },
    {
        "name": "tool-call-without-name",
        "stream": [
            {"type": "tool-call-chunks", "time0": 0, "index": 0, "dt": [], "id": "c", "args": ["{}"]},
        ],
    },
    {
        "name": "mixed",
        "stream": [
            {"type": "reasoning-chunks", "time0": 0, "index": 0, "dt": [], "texts": ["r"]},
            {"type": "text-chunks", "time0": 10, "index": 1, "dt": [], "texts": ["t"]},
        ],
    },
]

NODE_SOURCE = """\
import { readFileSync } from 'node:fs'
import { expandAssistantStream } from './packages/llm/llm/lib/types/assistant-stream.js'

const request = JSON.parse(readFileSync(0, 'utf8'))
const out = expandAssistantStream(request.stream)
process.stdout.write(JSON.stringify(out))
"""


def write_runner() -> None:
    NODE_RUNNER.write_text(NODE_SOURCE, encoding="utf-8")


def upstream_expand(case: dict) -> list:
    result = subprocess.run(
        ["node", "--experimental-strip-types", str(NODE_RUNNER)],
        cwd=str(UPSTREAM),
        input=json.dumps(case, ensure_ascii=False).encode("utf-8"),
        capture_output=True,
        timeout=120,
    )
    if result.returncode != 0:
        print(f"  upstream FAILED: {result.stderr.decode('utf-8', 'replace')[:300]}")
        return []
    return json.loads(result.stdout.decode("utf-8"))


def corpus_expand(case: dict) -> list:
    exe = REPO / "src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe"
    result = subprocess.run(
        [str(exe), "stream-expand"],
        input=json.dumps(case, ensure_ascii=False).encode("utf-8"),
        capture_output=True,
        timeout=120,
    )
    if result.returncode != 0:
        print(f"  corpus FAILED: {result.stderr.decode('utf-8', 'replace')[:300]}")
        return []
    return json.loads(result.stdout.decode("utf-8"))


def main() -> int:
    write_runner()
    bad = 0
    for case in CASES:
        mine = corpus_expand(case)
        theirs = upstream_expand(case)
        if mine == theirs:
            print(f"OK     {case['name']}  ({len(mine)} chunks)")
        else:
            bad += 1
            print(f"DIFFER {case['name']}")
            print(f"  upstream: {json.dumps(theirs, ensure_ascii=False)[:300]}")
            print(f"  corpus  : {json.dumps(mine, ensure_ascii=False)[:300]}")
    NODE_RUNNER.unlink(missing_ok=True)
    print(f"--- {len(CASES) - bad}/{len(CASES)} 一致 ---")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
