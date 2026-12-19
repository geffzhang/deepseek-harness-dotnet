"""§788 定向变异：ACP prompt 执行接线的四条边各有牙齿。

M265 永远不执行 / M266 执行器返回值被丢 / M267 不校验 stopReason / M268 入口门被摘。

用法：python porting/scripts/mut_acp_prompt_execution.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Acp/AcpSession.cs"  # §1081：编排迁入会话模块 RunPromptAsync
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

GUARD = "            if (executor is null)"
GUARD_OFF = "            if (executor is null || DateTime.UtcNow.Ticks > 0)  // 变异 M265"
CALL = "                result = await executor(sessionId, prompt, promptToken).ConfigureAwait(false);"
CALL_OFF = """                result = new AcpPromptResult("end_turn");  // 变异 M266
                _ = executor;
"""
VALIDATE = """            if (string.IsNullOrEmpty(result.StopReason))
            {
                throw AcpProtocolError.Internal("prompt executor must return a stopReason");
            }
"""
VALIDATE_OFF = """            // 变异 M267：不校验 stopReason
"""
GATE = "            AcpPromptRequestGate.AdmitPrompt(parameters);"
GATE_OFF = "            // 变异 M268：不查 prompt 入口门"

MUTATIONS = [
    ("M265", SOURCE, GUARD, GUARD_OFF, { "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimFromAnUnownedImpostorNeverBindsThePromptTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimedTurnEndSetsTheWireStopReasonThroughRealEvents", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantFromAnotherTurnNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantProjectionRejectsTheClaimedTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantWithoutAClaimNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateClaimAndEndAfterSettlementNeverStrikeTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenAgentLeavesIdleDuringJoin", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenChildrenWereJoined", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleUsesContextSubagentWaiterByDefault", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleWaitsForIdleBeforeJoiningChildren", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainBreaksWhenCancellationFiresBeforeIdle", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainWaitsForCancellationDoneBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.ASubagentFailureJoinedBeforeSettleRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorBeforeTheMessageIsQueuedNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorFromAnUnownedImpostorNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AnEndFromAnotherTurnNeverSettlesThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle", "Dsh.Acp.Tests.AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain", "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.HungTopologyDiscoveryDoesNotBlockPromptOrClose", "Dsh.Acp.Tests.AcpProcessHostTests.LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverSeedsConfigOptionsOrPersona", "Dsh.Acp.Tests.AcpProcessHostTests.OwnedSessionPromptUsesTheBoundSessionControl", "Dsh.Acp.Tests.AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory", "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpProcessHostTests.QueuedAgentErrorRejectsTheTurnThroughTheRealEvent", "Dsh.Acp.Tests.AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding", "Dsh.Acp.Tests.AcpSessionTests.CancelSurfaceStopsActivePromptAndDelegatesAutonomousWhenIdle", "Dsh.Acp.Tests.AcpSessionTests.CloseSurfaceCancelsPromptFlushesDisposesAndSharesOneTeardown", "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing", "T2596", "T275", "T279", "T281", "T282", "T283", "T285", "T286", "T287", "T289", "T311", "T312", "T313", "T314", "T315", "T316", "T318", "T319", "T320", "T321", "T322", "T323", "T324", "T325", "T326", "T327", "T328", "T329", "T338", "T362", "T376", "T379", "T381", "T398", "T400", "T401", "T402", "T403", "T404", "T409", "T414", "T416", "T417", "T419" }),
    ("M266", SOURCE, CALL, CALL_OFF, { "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimedTurnEndSetsTheWireStopReasonThroughRealEvents", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantProjectionRejectsTheClaimedTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenAgentLeavesIdleDuringJoin", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenChildrenWereJoined", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleUsesContextSubagentWaiterByDefault", "Dsh.Acp.Tests.AcpProcessHostTests.ASubagentFailureJoinedBeforeSettleRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent", "Dsh.Acp.Tests.AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle", "Dsh.Acp.Tests.AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain", "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverSeedsConfigOptionsOrPersona", "Dsh.Acp.Tests.AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory", "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpProcessHostTests.QueuedAgentErrorRejectsTheTurnThroughTheRealEvent", "Dsh.Acp.Tests.AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding", "Dsh.Acp.Tests.AcpSessionTests.CancelSurfaceStopsActivePromptAndDelegatesAutonomousWhenIdle", "Dsh.Acp.Tests.AcpSessionTests.CloseSurfaceCancelsPromptFlushesDisposesAndSharesOneTeardown", "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing", "T2596", "T275", "T278", "T279", "T281", "T283", "T285", "T287", "T289", "T311", "T312", "T313", "T314", "T315", "T316", "T318", "T319", "T320", "T323", "T400", "T401", "T402", "T403", "T404", "T409", "T414", "T416", "T417", "T419" }),
    ("M267", SOURCE, VALIDATE, VALIDATE_OFF, { "T278" }),
    ("M268", SOURCE, GATE, GATE_OFF, { "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing", "T226" }),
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
    for label, _, anchor, replacement, _ in MUTATIONS:
        if original.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={original.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, _, anchor, replacement, expected in MUTATIONS:
            write(original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut788_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*609\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and (not expected or expected == actual)
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
