"""§775 定向变异：ACP prompt 入口门的四条边各有牙齿。

M209 未知会话放行 / M210 prompt 数组不校验 / M211 假 stopReason / M212 prompt handler 没挂上。

用法：python porting/scripts/mut_acp_prompt_gate.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
GATE = REPO / "src/Dsh.Acp/AcpPromptRequestGate.cs"
BRIDGE = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
ACPSESSION = REPO / "src/Dsh.Acp/AcpSession.cs"  # §1081：prompt 编排迁入 RunPromptAsync
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

SESSION = "        if (!registry.Contains(sessionId))"
SESSION_OFF = "        if (false && !registry.Contains(sessionId))  // 变异 M209"
PROMPT = """        if (parameters["prompt"] is not JsonArray prompt)
        {
            throw AcpProtocolError.InvalidParams("session/prompt requires a prompt array");
        }
"""
PROMPT_OFF = """        var prompt = parameters["prompt"] as JsonArray ?? new JsonArray();  // 变异 M210
"""
FAKE = """            if (executor is null)
            {
                throw AcpProtocolError.Internal("session/prompt execution is not implemented");
            }
"""
FAKE_OFF = """            if (executor is null)
            {
                return "end_turn";  // 变异 M211
            }
"""
REGISTER = '        table.OnRequest("session/prompt", async (parameters, cancellationToken) =>'
REGISTER_OFF = '        table.OnRequest("session/resume", async (parameters, cancellationToken) =>  // 变异 M212'

MUTATIONS = [
    ("M209", GATE, SESSION, SESSION_OFF, { "T225", "T235", "T277", "T387", "T393" }),
    ("M210", GATE, PROMPT, PROMPT_OFF, { "Dsh.Acp.Tests.AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing", "T226" }),
    ("M211", ACPSESSION, FAKE, FAKE_OFF, { "T227", "T276", "T345" }),
    ("M212", BRIDGE, REGISTER, REGISTER_OFF, { "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimFromAnUnownedImpostorNeverBindsThePromptTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimedTurnEndSetsTheWireStopReasonThroughRealEvents", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantFromAnotherTurnNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantProjectionRejectsTheClaimedTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantWithoutAClaimNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateClaimAndEndAfterSettlementNeverStrikeTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenAgentLeavesIdleDuringJoin", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenChildrenWereJoined", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleUsesContextSubagentWaiterByDefault", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleWaitsForIdleBeforeJoiningChildren", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainBreaksWhenCancellationFiresBeforeIdle", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainWaitsForCancellationDoneBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.ASubagentFailureJoinedBeforeSettleRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorBeforeTheMessageIsQueuedNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorFromAnUnownedImpostorNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AnEndFromAnotherTurnNeverSettlesThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle", "Dsh.Acp.Tests.AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain", "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.HungTopologyDiscoveryDoesNotBlockPromptOrClose", "Dsh.Acp.Tests.AcpProcessHostTests.LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.LiveSessionOutsideTheBridgeIsExcludedFromListAndResume", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverSeedsConfigOptionsOrPersona", "Dsh.Acp.Tests.AcpProcessHostTests.OwnedSessionPromptUsesTheBoundSessionControl", "Dsh.Acp.Tests.AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory", "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpProcessHostTests.QueuedAgentErrorRejectsTheTurnThroughTheRealEvent", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "Dsh.Acp.Tests.AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend", "Dsh.Acp.Tests.AcpSessionListPersistenceTests.ColdContextListsPersistedSessionsFromTheRealBackend", "T225", "T226", "T227", "T235", "T237", "T238", "T239", "T240", "T2592", "T267", "T268", "T269", "T271", "T275", "T276", "T277", "T278", "T279", "T281", "T282", "T283", "T285", "T286", "T287", "T289", "T292", "T299", "T301", "T302", "T311", "T312", "T313", "T314", "T315", "T316", "T318", "T319", "T320", "T321", "T322", "T323", "T324", "T325", "T326", "T327", "T328", "T329", "T331", "T332", "T333", "T334", "T336", "T337", "T338", "T339", "T340", "T341", "T342", "T344", "T345", "T347", "T348", "T349", "T350", "T353", "T358", "T362", "T376", "T379", "T381", "T386", "T387", "T390", "T393", "T395", "T398", "T400", "T401", "T402", "T403", "T404", "T408", "T409", "T414", "T416", "T417", "T419" }),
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
    originals = {path: read(path) for path in {entry[1] for entry in MUTATIONS}}
    for label, path, anchor, replacement, _ in MUTATIONS:
        if originals[path][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[path][0].count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut775_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*571\b", restore_output) is not None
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
