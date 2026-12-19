"""§789 定向变异：ACP 会话通知的四条边各有牙齿。

M269 不通知 / M270 通知类型错 / M271 文本丢 / M272 响应泄漏文本。

用法：python porting/scripts/mut_acp_session_update.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Acp/AcpSession.cs"  # §1081：通知发射迁入 RunPromptAsync
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

SINK = """            if (result.MessageText is not null && lifecycle.SessionUpdateSink is not null)
"""
SINK_OFF = """            if (false && result.MessageText is not null && lifecycle.SessionUpdateSink is not null)  // 变异 M269
"""
TYPE = '                    ["sessionUpdate"] = "agent_message_chunk",'
TYPE_OFF = '                    ["sessionUpdate"] = "private_message",  // 变异 M270'
TEXT = '                        ["text"] = result.MessageText,'
TEXT_OFF = '                        ["text"] = "",  // 变异 M271'
RESPONSE = '            return stopReason;'
RESPONSE_OFF = '            return result.MessageText ?? stopReason;  // 变异 M272：响应泄漏助手文本'

MUTATIONS = [
    ("M269", SINK, SINK_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing", "T279", "T281", "T283", "T285" }),
    ("M270", TYPE, TYPE_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing", "T279", "T283" }),
    ("M271", TEXT, TEXT_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "T279" }),
    ("M272", RESPONSE, RESPONSE_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing", "T282", "T286" }),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        m = re.search(r"\.T(\d+)", full)
        result.add("T" + m.group(1) if m else full)
    return result


def read() -> tuple[str, str]:
    with SOURCE.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(text: str, newline: str) -> None:
    with SOURCE.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    original, newline = read()
    for label, anchor, replacement, _ in MUTATIONS:
        if original.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={original.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut789_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(original, newline)
    finally:
        write(original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*612\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
