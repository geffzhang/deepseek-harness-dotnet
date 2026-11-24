"""§623 对拍：上游 `loadReplayScript` vs 本仓 override 解析。

用法：
    python porting/scripts/crosscheck_replay_override.py

⚠️ 上游 `readOverrideDoc` / `readReplayEntry` 是**内部函数、不导出**（已核实导出清单）。
所以对拍走**公开面** `loadReplayScript({file, overrideFile})`：
  · 当 `overrideFile` 存在且是 **整份 ReplayEntry[]** 时，它直接返回那份脚本，不做推导；
  · 这正好只考验 override 的解析与校验，不牵动"从会话推导"。
本仓侧：`Dsh.Corpus override` 输出规范形，两边比"条目的种类与关键字段"。

⚠️ 差异是**结构层面的**，不是内容层面的：上游返回 chunk 原对象，
本仓规范形只报 `kind` + `chunkCount` / `message` / `code` / `accepted` / `readyFile`。
比对时把上游结果**投影**成同样的规范形再比。
"""

from __future__ import annotations

import json
import subprocess
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
EXE = REPO / "src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe"
RUNNER = UPSTREAM / "porting-crosscheck-override.js"

NODE_SOURCE = """\
import { readFileSync } from 'node:fs'
import { loadReplayScript } from './packages/test-support/llm-replay/lib/index.js'

const req = JSON.parse(readFileSync(0, 'utf8'))
try {
  const script = loadReplayScript({ file: req.file, overrideFile: req.overrideFile })
  process.stdout.write(JSON.stringify({ ok: script }))
} catch (error) {
  process.stdout.write(JSON.stringify({ error: String(error && error.message) }))
}
"""


def normal(entry: dict) -> dict:
    """把上游的条目投影成本仓的规范形。"""
    kind = entry.get("kind")
    if kind == "chunks":
        return {"kind": "chunks", "chunkCount": len(entry.get("chunks", []))}
    if kind == "throw":
        return {
            "kind": "throw",
            "chunkCount": len(entry.get("chunks", [])),
            "message": entry.get("message"),
            "code": entry.get("code"),
            "accepted": entry.get("accepted"),
        }
    if kind == "hang":
        return {"kind": "hang", "readyFile": entry.get("readyFile")}
    return {"kind": kind}


DOCS: list[tuple[str, object]] = [
    ("chunks-entry", [
        {"kind": "chunks", "chunks": [{"type": "text-delta", "index": 0, "text": "a"},
                                        {"type": "finish", "reason": {"kind": "stop"}}]},
    ]),
    ("throw-with-accepted", [
        {"kind": "throw", "chunks": [], "message": "boom", "code": "E_BOOM", "accepted": True},
    ]),
    ("throw-without-accepted", [
        {"kind": "throw", "chunks": [], "message": "boom", "code": "E_BOOM"},
    ]),
    ("hang-with-ready-file", [{"kind": "hang", "readyFile": "/tmp/r"}]),
    ("hang-without-ready-file", [{"kind": "hang"}]),
    ("mixed", [
        {"kind": "chunks", "chunks": []},
        {"kind": "throw", "chunks": [], "message": "m", "code": "c"},
        {"kind": "hang"},
    ]),
]


def upstream(doc: object) -> object:
    with tempfile.TemporaryDirectory() as tmp:
        sidecar = Path(tmp) / "override.json"
        sidecar.write_text(json.dumps(doc, ensure_ascii=False), encoding="utf-8")
        payload = json.dumps(
            {"file": str(Path(tmp) / "missing.jsonl"), "overrideFile": str(sidecar)},
            ensure_ascii=False).encode("utf-8")
        result = subprocess.run(
            ["node", str(RUNNER)], cwd=str(UPSTREAM), input=payload,
            capture_output=True, timeout=120)
    if result.returncode != 0:
        return {"error": result.stderr.decode("utf-8", "replace")[:200]}
    parsed = json.loads(result.stdout.decode("utf-8"))
    if "error" in parsed:
        return parsed
    return [normal(entry) for entry in parsed["ok"]]


def mine(doc: object) -> object:
    result = subprocess.run(
        [str(EXE), "override"],
        input=json.dumps(doc, ensure_ascii=False).encode("utf-8"),
        capture_output=True,
        timeout=120,
    )
    if result.returncode != 0:
        return {"error": result.stderr.decode("utf-8", "replace")[:200]}
    return json.loads(result.stdout.decode("utf-8"))


def main() -> int:
    RUNNER.write_text(NODE_SOURCE, encoding="utf-8")
    bad = 0
    for name, doc in DOCS:
        theirs = upstream(doc)
        ours = mine(doc)
        if theirs == ours:
            print(f"OK     {name}")
        else:
            bad += 1
            print(f"DIFFER {name}")
            print(f"  upstream: {json.dumps(theirs, ensure_ascii=False)[:220]}")
            print(f"  corpus  : {json.dumps(ours, ensure_ascii=False)[:220]}")
    RUNNER.unlink(missing_ok=True)
    print(f"--- {len(DOCS) - bad}/{len(DOCS)} 一致 ---")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
