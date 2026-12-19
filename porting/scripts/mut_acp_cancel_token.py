"""§791 定向变异：ACP cancel 令牌接线的四条边各有牙齿。

M277 不取消 / M278 取消错会话 / M279 不传令牌 / M280 不清理记录。

用法：python porting/scripts/mut_acp_cancel_token.py [M277 ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
CANCEL = REPO / "src/Dsh.Acp/AcpPromptCancellation.cs"
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

# §1081 后 session/cancel 薄入口在 AcpBridgeHandlers 的 TryCancel 分支；已登记会话走 AcpSession.Cancel。
CANCEL_BLOCK = """                if (!cancellations.TryCancel(sessionId))
                {
                    cancelAutonomousWork?.Invoke(sessionId);
                }
"""
NOOP = CANCEL_BLOCK
NOOP_OFF = """                if (!cancellations.IsActive(sessionId))
                {
                    cancelAutonomousWork?.Invoke(sessionId);
                }
"""
WRONG = "                if (!cancellations.TryCancel(sessionId))"
WRONG_OFF = '                if (!cancellations.TryCancel("sess_missing"))'
TOKEN = "                result = await executor(sessionId, prompt, promptToken).ConfigureAwait(false);"
TOKEN_OFF = "                result = await executor(sessionId, prompt, CancellationToken.None).ConfigureAwait(false);  // 变异 M279"
FINISH = """    public void Finish(string sessionId)
    {
        _running.TryRemove(sessionId, out _);
        lock (_activeGate)
        {
            if (_active.TryRemove(sessionId, out var source)) source.Dispose();
            if (_slotLeases.Remove(sessionId, out var lease))
            {
                lease.Dispose();
                if (_retireAfterFinish.Remove(sessionId)) _slots.Remove(sessionId);
            }
        }
    }
"""
FINISH_OFF = """    public void Finish(string sessionId)  // 变异 M280：不清理
    {
    }
"""

CANCEL_HOST = {
    "Dsh.Acp.Tests.AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt",
    "Dsh.Acp.Tests.AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent",
    "Dsh.Acp.Tests.AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle",
    "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt",
    "Dsh.Acp.Tests.AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding",
}
MUTATIONS = [
    ("M277", HANDLERS, NOOP, NOOP_OFF, CANCEL_HOST | {"T2592", "T287", "T289", "T318", "T403"}),
    ("M278", HANDLERS, WRONG, WRONG_OFF, CANCEL_HOST | {"T2592", "T287", "T289", "T318", "T403"}),
    ("M279", SESSION, TOKEN, TOKEN_OFF, CANCEL_HOST | {
        "T2592", "T287", "T289", "T315", "T318", "T409", "T414", "T416", "T417", "T419",
        "Dsh.Acp.Tests.AcpSessionTests.CancelSurfaceStopsActivePromptAndDelegatesAutonomousWhenIdle",
        "Dsh.Acp.Tests.AcpSessionTests.CloseSurfaceCancelsPromptFlushesDisposesAndSharesOneTeardown",
        "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing",
    }),
    ("M280", CANCEL, FINISH, FINISH_OFF, {
        "T2590", "T290", "T311", "T313", "T327", "T381", "T400", "T402", "T403", "T404",
        "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession",
        "Dsh.Acp.Tests.AcpProcessHostTests.ALateClaimAndEndAfterSettlementNeverStrikeTheNextPrompt",
        "Dsh.Acp.Tests.AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt",
        "Dsh.Acp.Tests.AcpProcessHostTests.LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt",
        "Dsh.Acp.Tests.AcpSessionTests.CancelSurfaceStopsActivePromptAndDelegatesAutonomousWhenIdle",
        "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing",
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


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut791_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*609\b", restore_output) is not None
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
