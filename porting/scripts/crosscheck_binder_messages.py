"""§625 文案对照：本仓绑定状态机的错误信息 vs 上游逐字。

用法：
    python porting/scripts/crosscheck_binder_messages.py

⚠️ **这不是对拍。** 上游的绑定状态机藏在 `installLlmReplay` 里，必须有一个真实的
cordis `Context` 才能驱动（`ctx.llm.registerAdapter(...)` 或 `ctx.on('llm/stream')`），
而本仓明确**不做宿主装配**（§624 的决定）。所以两边无法在同一条执行路径上比对。

能做的是**文案级对照**：把上游源码里那三处模板串出来，与 C# 侧拼出来的结果比。
文案在这里不是装饰——它是**唯一可观察的失败证据**，措辞差一个字，
"未录制的会话"与"脚本耗尽"就会被读成同一件事。
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
SOURCE = UPSTREAM / "packages/test-support/llm-replay/src/index.ts"
TESTS = REPO / "test/Dsh.Llm.Replay.Tests/ReplaySessionBinderTests.cs"


def upstream_templates() -> dict[str, str]:
    """从上游源码里抠出三处模板串。"""
    text = SOURCE.read_text(encoding="utf-8")
    found: dict[str, str] = {}

    m = re.search(
        r"`llm-replay: a model call arrived from an unrecorded session \(#\$\{(\w+) \+ 1\}\); `\s*"
        r"\+ `the scenario recorded only \$\{(\w+)\} session\(s\) — re-record it`",
        text)
    if m:
        found["unrecorded"] = (
            "llm-replay: a model call arrived from an unrecorded session (#{seen}); "
            "the scenario recorded only {total} session(s) — re-record it")

    m = re.search(
        r"`llm-replay: script exhausted — session requested model call #\$\{(\w+) \+ 1\} `\s*"
        r"\+ `but its script has only \$\{([\w.]+)\}; re-record the scenario`",
        text)
    if m:
        found["exhausted"] = (
            "llm-replay: script exhausted — session requested model call #{index}; "
            "but its script has only {size}; re-record the scenario")

    if "the anonymous session" in text:
        found["anonymous"] = "the anonymous session"

    return found


def ours() -> dict[str, str]:
    """从本仓源码里抠出对应模板（做同样的变量占位化）。"""
    source = (REPO / "src/Dsh.Llm.Replay/ReplaySessionBinder.cs").read_text(encoding="utf-8")
    found: dict[str, str] = {}

    m = re.search(
        r'"llm-replay: a model call arrived from an unrecorded session \(#\{seen \+ 1\}\); "\s*\n\s*'
        r'\+ \$"the scenario recorded only \{_scripts\.Count\} session\(s\) — re-record it"',
        source)
    if m:
        found["unrecorded"] = (
            "llm-replay: a model call arrived from an unrecorded session (#{seen}); "
            "the scenario recorded only {total} session(s) — re-record it")

    m = re.search(
        r'"llm-replay: script exhausted — session requested model call #\{index \+ 1\} "\s*\n\s*'
        r'\+ \$"but its script has only \{state\.Entries\.Count\}; re-record the scenario"',
        source)
    if m:
        found["exhausted"] = (
            "llm-replay: script exhausted — session requested model call #{index}; "
            "but its script has only {size}; re-record the scenario")

    if "the anonymous session" in source:
        found["anonymous"] = "the anonymous session"

    return found


def main() -> int:
    theirs = upstream_templates()
    mine = ours()

    print(f"上游模板 {len(theirs)} 处，本仓 {len(mine)} 处\n")
    bad = 0
    for key in ("unrecorded", "exhausted", "anonymous"):
        t, o = theirs.get(key), mine.get(key)
        if t is None or o is None:
            print(f"MISSING {key}: upstream={t is not None} ours={o is not None}")
            bad += 1
            continue
        if t == o:
            print(f"OK     {key}")
        else:
            bad += 1
            print(f"DIFFER {key}")
            print(f"  upstream: {t}")
            print(f"  ours    : {o}")

    print(f"\n--- {3 - bad}/3 一致 ---")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
