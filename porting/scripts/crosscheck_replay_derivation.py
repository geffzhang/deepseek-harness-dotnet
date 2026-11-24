"""§621 对拍：上游 deriveReplayScript vs 本仓 Dsh.Corpus derive。

用法：
    python porting/scripts/crosscheck_replay_derivation.py

上游吃的是**事件对象数组**（不是 JSONL 文本），所以这里先造事件、
两边各跑一次、逐结构比。

⚠️ 上游的 `parseSessionLog` 与本仓的 `SessionEventReader` 对"surfaceOp"的处理不同：
上游把 surfaceOp 放在信封上，本仓读时会校验它。所以造输入时按**上游的形状**写，
由本仓的解码器负责接受——两边吃的必须是同一份字节，否则比的不是同一件事。
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
RUNNER = UPSTREAM / "porting-crosscheck-derive.js"

HEADER = {
    "type": "session", "version": 4, "id": "s1", "createdAt": 0,
    "isSeeded": False, "delegationDepth": 0,
}


def message(seq: int, turn: int, step: int, texts: list[str], finished: bool = True) -> dict:
    stream: list[dict] = [
        {"type": "text-chunks", "time0": 0, "index": 0,
         "dt": [1] * (len(texts) - 1), "texts": texts},
    ]
    if finished:
        stream.append(
            {"type": "chunk", "time": len(texts), "chunk": {"type": "finish", "reason": {"kind": "stop"}}})
    return {
        "type": "assistant/message", "seq": seq, "time": 0, "surfaceOp": "append",
        "data": {
            "turn": turn, "step": step,
            "message": {
                "id": f"m{seq}", "role": "assistant", "content": [],
                "source": {"kind": "model", "provider": "p", "model": "m"},
            },
            "stream": stream,
        },
    }


def attempt(seq: int, turn: int, step: int, texts: list[str]) -> dict:
    row = message(seq, turn, step, texts)
    row["type"] = "assistant/attempt"
    row.pop("surfaceOp")
    row["data"].pop("message")
    return row


CASES: list[dict] = [
    {"name": "single-message", "events": [message(0, 1, 1, ["hi"])]},
    {"name": "two-messages", "events": [message(0, 1, 1, ["a"]), message(1, 2, 1, ["b"])]},
    {"name": "retry-same-turn-step", "events": [
        attempt(0, 1, 1, ["first"]),
        attempt(1, 1, 1, ["second"]),
        message(2, 1, 1, ["third"]),
    ]},
    {"name": "no-stream-events", "events": [
        {"type": "turn/start", "seq": 0, "time": 0, "data": {"turn": 1}},
        message(1, 1, 1, ["x"]),
    ]},
]

NODE_SOURCE = """\
import { readFileSync } from 'node:fs'
import { deriveReplayScript } from './packages/test-support/llm-replay/lib/index.js'

const request = JSON.parse(readFileSync(0, 'utf8'))
process.stdout.write(JSON.stringify(deriveReplayScript(request.events)))
"""


def write_runner() -> None:
    RUNNER.write_text(NODE_SOURCE, encoding="utf-8")


def upstream_derive(events: list) -> object:
    result = subprocess.run(
        ["node", str(RUNNER)],
        cwd=str(UPSTREAM),
        input=json.dumps({"events": events}, ensure_ascii=False).encode("utf-8"),
        capture_output=True,
        timeout=120,
    )
    if result.returncode != 0:
        return {"error": result.stderr.decode("utf-8", "replace")[:300]}
    return json.loads(result.stdout.decode("utf-8"))


def corpus_derive(events: list) -> object:
    exe = REPO / "src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe"
    text = "\n".join(json.dumps(row, ensure_ascii=False) for row in [HEADER, *events])
    result = subprocess.run(
        [str(exe), "derive"],
        input=text.encode("utf-8"),
        capture_output=True,
        timeout=120,
    )
    if result.returncode != 0:
        return {"error": result.stderr.decode("utf-8", "replace")[:300]}
    parsed = json.loads(result.stdout.decode("utf-8"))
    return parsed


def main() -> int:
    write_runner()
    bad = 0
    for case in CASES:
        mine = corpus_derive(case["events"])
        theirs = upstream_derive(case["events"])
        if mine == theirs:
            label = "OK    "
            print(f"{label} {case['name']}  ({len(mine) if isinstance(mine, list) else 'err'} calls)")
        else:
            bad += 1
            print(f"DIFFER {case['name']}")
            print(f"  upstream: {json.dumps(theirs, ensure_ascii=False)[:260]}")
            print(f"  corpus  : {json.dumps(mine, ensure_ascii=False)[:260]}")
    RUNNER.unlink(missing_ok=True)
    print(f"--- {len(CASES) - bad}/{len(CASES)} 一致 ---")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
