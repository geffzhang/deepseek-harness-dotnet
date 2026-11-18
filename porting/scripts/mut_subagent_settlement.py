r"""§464 定向变异：子代理结算通知（subagent/continuation-messages.ts）。

只改 src/Dsh.AgentLoop/SubagentSettlementMessage.cs，只跑 Dsh.AgentLoop.Tests.exe。

M1 completed 不分可续、M2 空文本也算收尾、M3 不过滤非文本块、
M4 结构化结果不放、M5 诊断不放、M6 summary 不截断、
M7 aborted 文案改成 finished、M8 Unknown 兜底当成 completed。

⚠️ 本工程有已知偶发族（`RequestErrorActionShapeTests.TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors`，
改动前实测 40%）。脚本对每次变异连跑三次取交集，且 reds() 只映射本片 11 条判据，
偶发族的名字不在映射里 ⇒ 不会污染判定。

用法：python porting/scripts/mut_subagent_settlement.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "ss": REPO / "src/Dsh.AgentLoop/SubagentSettlementMessage.cs",
    "ms": REPO / "src/Dsh.Ai/Messages.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T408": "SubagentSettlementMessageTests.ReportsOnlyTheClosingText",
    "T409": "SubagentSettlementMessageTests.ReportsNoClosingMessage",
    "T410": "SubagentSettlementMessageTests.PreservesTextBlockOrderAndBytesAroundOmittedReasoningAndToolCalls",
    "T411": "SubagentSettlementMessageTests.IncludesClosingTextAlongsideStructuredResultsAndDiagnostics",
    "T412": "SubagentSettlementMessageTests.EveryStopReasonHasItsOwnWordingAndOnlyCompletedSplitsOnContinuable",
    "T413": "SubagentSettlementMessageTests.AnUnrecognizedStopReasonReadsAsAbnormalNotSuccess",
    "T414": "SubagentSettlementMessageTests.TheSourceIsSubagentSettledWithANoticeFormAndABoundedSummary",
    "T415": "SubagentSettlementMessageTests.AgentMessageSourceIsADifferentKindWithRelayForm",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
# Theory 带参，失败行形如 `[FAIL]` 但名字含 `(label: "...")`，用宽松匹配再归并。
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.SubagentSettlementMessageTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 completed 不分可续 ─────────────────────────────────────────────────
COMPLETED_SPLIT = '''            SubagentStopReason.Completed => continuable
                ? $"{subject} finished and will do no further work unless you send it more."
                : $"{subject} finished. It cannot receive follow-up messages.",
'''
COMPLETED_SPLIT_OFF = '''            SubagentStopReason.Completed =>
                $"{subject} finished and will do no further work unless you send it more.",
'''

# ── M2 空文本也算收尾 ─────────────────────────────────────────────────────
EMPTY_TEXT = "            if (block is TextBlock text && text.Text.Length > 0)\n"
EMPTY_TEXT_OFF = "            if (block is TextBlock text)\n"

# ── M3 不过滤非文本块 ─────────────────────────────────────────────────────
# M3（推理块也进 closingText）按 §198 删条：它要把整个 if 换成 else-if 链，
# 而那属于**改结构**而不是窄锚定变异；写出来的 replacement 会让后续语句
# 落到 else 分支之后、编译失败。窄锚定做不出这条，就不冒充判别性证据。

# ── M4 结构化结果不放 ─────────────────────────────────────────────────────
STRUCTURED = "        if (terminal.Structured is not null)\n"
STRUCTURED_OFF = "        if (terminal.Structured is not null && false)\n"

# ── M5 诊断不放 ───────────────────────────────────────────────────────────
DIAGNOSTIC = "        if (terminal.Diagnostic is not null)\n"
DIAGNOSTIC_OFF = "        if (terminal.Diagnostic is not null && false)\n"

# ── M6 summary 不截断 ─────────────────────────────────────────────────────
BOUND = "            new SubagentSettledMessageSource(ContextSummaries.Bound(summary), childId));\n"
BOUND_OFF = "            new SubagentSettledMessageSource(summary, childId));\n"

# ── M7 aborted 文案改成 finished ──────────────────────────────────────────
ABORTED = '            SubagentStopReason.Aborted => $"{subject} was stopped before it finished.",\n'
ABORTED_OFF = '            SubagentStopReason.Aborted => $"{subject} finished and will do no further work unless you send it more.",\n'

# ── M8 Unknown 兜底当成 completed ─────────────────────────────────────────
UNKNOWN = '            _ => $"{subject} ended abnormally ({stopReason}) before it finished.",\n'
UNKNOWN_OFF = '            _ => $"{subject} finished and will do no further work unless you send it more.",\n'

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "ss", COMPLETED_SPLIT, COMPLETED_SPLIT_OFF, {"T412"}),
    ("M2", "ss", EMPTY_TEXT, EMPTY_TEXT_OFF, {"T409"}),
    ("M4", "ss", STRUCTURED, STRUCTURED_OFF, {"T411"}),
    ("M5", "ss", DIAGNOSTIC, DIAGNOSTIC_OFF, {"T411"}),
    ("M6", "ss", BOUND, BOUND_OFF, {"T414"}),
    ("M7", "ss", ABORTED, ABORTED_OFF, {"T412"}),
    ("M8", "ss", UNKNOWN, UNKNOWN_OFF, {"T413"}),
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
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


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
                outs = [run_all() for _ in range(3)]
                (RAWS / f"mut464_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1]) & reds(outs[2][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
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
        and all("Total: 573" in out for _, out in restore_outs)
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
