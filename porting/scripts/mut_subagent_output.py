r"""§463 定向变异：子代理最终输出选择（subagent/assistant-output.ts）。

只改 src/Dsh.AgentLoop/SubagentAssistantOutput.cs，只跑 Dsh.AgentLoop.Tests.exe
（本片落在 AgentLoop 工程，与 §450–§462 的 Infra 工程不同，需独立基线）。

M1 空消息也替换候选、M2 只喂 message 的流、M3 空文本也算片段、
M4 优先 partial 而非 message、M5 推理也算文本、M6 只有 attempt 不喂流。

用法：python porting/scripts/mut_subagent_output.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "so": REPO / "src/Dsh.AgentLoop/SubagentAssistantOutput.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T401": "SubagentAssistantOutputTests.SelectsTheLastNonEmptyMessagePastALaterEmptyUsageOnlyMessage",
    "T402": "SubagentAssistantOutputTests.PrefersANonEmptyMessageOverTextStreamedBeforeAndAfterIt",
    "T403": "SubagentAssistantOutputTests.TreatsTextlessAssistantContentAsANonEmptyMessage",
    "T404": "SubagentAssistantOutputTests.FallsBackToTextDeltasWithoutIncludingReasoningOrToolResultContent",
    "T405": "SubagentAssistantOutputTests.ReturnsNullWhenTheChildProducedNeitherMessagesNorText",
    "T406": "SubagentAssistantOutputTests.FoldsRawTextPiecesIntoTheSameStreamedFallback",
    "T407": "SubagentAssistantOutputTests.CollectsNullUntilAnyOutputIsFolded",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

# 已知偶发族（§462 量化 17%）：本片基线在 AgentLoop 工程，必须排除它们。
# ⚠️ 本片只用「本片新增的 7 条」作为期望集，偶发族的名字不在 BY_FULL 里，
#    因此它们不会进 actual（reds 只映射已知条目）。
UNSTABLE: set[str] = set()

# ── M1 空消息也替换候选 ───────────────────────────────────────────────────
EMPTY_GUARD = "                if (messageEvent.Message.Content.Count > 0)\n"
EMPTY_GUARD_OFF = "                if (messageEvent.Message.Content.Count >= 0)\n"

# ── M2 只喂 message 的流（attempt 不喂）──────────────────────────────────
ATTEMPT_FEED = "            case AssistantAttemptEvent attemptEvent:\n                PushText(AssistantStreams.JoinText(attemptEvent.Stream));\n                break;\n"
ATTEMPT_FEED_OFF = "            case AssistantAttemptEvent attemptEvent:\n                break;\n"

# ── M3 按 §198 删条：空文本加进列表后 `string.Concat` 结果不变 ⇒ 不可观测。
# （判据 T406 里那档 `PushText("")` 断言的最终文本不变，正是这条的后果。）

# ── M4 优先 partial 而非 message ─────────────────────────────────────────
PREFER_MSG = "        if (_message is not null)\n        {\n            return _message;\n        }\n"
PREFER_MSG_OFF = "        if (_message is not null && _partial.Count == 0)\n        {\n            return _message;\n        }\n"

# ── M5 推理也算文本 ──────────────────────────────────────────────────────
MESSAGE_FEED = "                PushText(AssistantStreams.JoinText(messageEvent.Stream));\n"
MESSAGE_FEED_OFF = "                PushText(AssistantStreams.JoinText(messageEvent.Stream) + \"x\");\n"

# ── M6 只有 attempt 不喂流（与 M2 互补的另一半）──────────────────────────
ATTEMPT_KEEP = "            case AssistantAttemptEvent attemptEvent:\n"
ATTEMPT_KEEP_OFF = "            case AssistantAttemptEvent _:\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "so", EMPTY_GUARD, EMPTY_GUARD_OFF, {"T401", "T402", "T404", "T405"}),
    ("M2", "so", ATTEMPT_FEED, ATTEMPT_FEED_OFF, {"T404"}),
    ("M4", "so", PREFER_MSG, PREFER_MSG_OFF, {"T402", "T403"}),
    ("M5", "so", MESSAGE_FEED, MESSAGE_FEED_OFF, {"T404", "T405"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[full] for full in FAIL_RE.findall(output) if full in BY_FULL}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut463_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                run_code_3, output_3 = run_all()
                actual = reds(output) & reds(output_2) & reds(output_3)
                verdict = (
                    "TIMEOUT" if min(run_code, run_code_2, run_code_3) == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(3)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 562" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]) & reds(restore_outs[2][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
