"""§782 定向变异：ACP batch 分派的四条边各有牙齿。

M237 batch 不回帧 / M238 畸形成员被丢 / M239 notification 回帧 / M240 batch 响应成员放行。

用法：python porting/scripts/mut_acp_batch.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Acp/AcpJsonRpcDispatcher.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

WRITE = "            if (replies.Count > 0) Write(new JsonArray(replies.Cast<JsonNode?>().ToArray()));"
WRITE_OFF = "            // 变异 M237：batch 不回帧"
NODE = """            return [InvalidRequest()];
        }

        if (!versionOk
"""
NODE_OFF = """            return [];  // 变异 M238
        }

        if (!versionOk
"""
NOTIFY = """        if (kind == AcpMessageKind.Notification)
        {
            await handlers.DispatchAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            return [];
        }
"""
NOTIFY_OFF = """        if (kind == AcpMessageKind.Notification)
        {
            await handlers.DispatchAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            return [InvalidRequest()];  // 变异 M239
        }
"""
ALLOW = """            if (allowResponseShaped
                && versionOk
"""
ALLOW_OFF = """            if (false && allowResponseShaped
                && versionOk
"""

MUTATIONS = [
    ("M237", WRITE, WRITE_OFF, {"T251", "T252", "T254"}),
    ("M238", NODE, NODE_OFF, {"T248", "T250", "T252", "T254"}),
    # §1058 collateral：通知多回一帧会改变空闲取消/取消通知的时序锚点，
    # 这四条与 T253 同一因；此前未对齐，本轮按实测补上。
    ("M239", NOTIFY, NOTIFY_OFF, {
        "T209", "T228", "T235", "T253",
        "Dsh.Acp.Tests.AcpProcessHostTests.IdleCancelReachesTheRegisteredAgentThroughTheProcessHost",
        "T2591", "T2593", "T288",
    }),
    # §1059 collateral：M240 关掉"响应形状单帧"，新接的 approval wire 也拿不到客户端应答，
    # 三条判据与 T249 同一因，一起进期望集（不是新红）。
    ("M240", ALLOW, ALLOW_OFF, {
        "T249",
        "Dsh.Acp.Tests.AcpPermissionWireTests.AClientErrorResponseFailsTheQuestionClosed",
        "Dsh.Acp.Tests.AcpPermissionWireTests.AnAllowedOnceClientAnswerWritesTheRealRequestAndMapsBackToAllowedOnce",
        "Dsh.Acp.Tests.AcpPermissionWireTests.ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary",
    }),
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
                (LOGDIR / f"mut782_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"(?:Total:\s*480\b|通过:\s*480\b)", restore_output) is not None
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
