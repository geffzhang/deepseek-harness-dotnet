"""§783 定向变异：ACP stdio 流适配的四条边各有牙齿。

M241 不吐数据 / M242 不吐 End / M243 不吐 Error / M244 host 不自动启动输入。

用法：python porting/scripts/mut_acp_stream_jsonrpc.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
STREAM = REPO / "src/Dsh.Acp/AcpStreamJsonRpc.cs"
HOST = REPO / "src/Dsh.Acp/AcpBridgeHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

DATA = "                Data?.Invoke(buffer.AsMemory(0, count));"
DATA_OFF = "                Data?.Invoke(buffer.AsMemory(0, count)); Data?.Invoke(buffer.AsMemory(0, count));  // 变异 M241：重复吐"
END = "            End?.Invoke();"
END_OFF = "            GC.KeepAlive(End);  // 变异 M242：不吐 End"
ERROR = "            Error?.Invoke(error);"
ERROR_OFF = "            Error?.Invoke(new IOException(\"mutated read error\", error));  // 变异 M243：吐错 Error"
START = "        if (input is IStartableJsonRpcInput startable) startable.Start();"
START_OFF = "        throw new IOException(\"mutated: no auto start\");  // 变异 M244：构造期失败"

MUTATIONS = [
    ("M241", STREAM, DATA, DATA_OFF, {"Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent", "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup", "Dsh.Acp.Tests.AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent", "Dsh.Acp.Tests.AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle", "Dsh.Acp.Tests.AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain", "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding", "T255", "T258" , "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenAgentLeavesIdleDuringJoin", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenChildrenWereJoined", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleUsesContextSubagentWaiterByDefault", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleWaitsForIdleBeforeJoiningChildren", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainBreaksWhenCancellationFiresBeforeIdle", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainWaitsForCancellationDoneBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsProfileAgentOptionsToCreator", "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend" }),
    ("M242", STREAM, END, END_OFF, {"Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent", "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup", "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsParsedMcpServersToCreator", "Dsh.Acp.Tests.AcpCliHostTests.CliHostInstallsRequiredServicesAndAnswersInitializeOnEof", "Dsh.Acp.Tests.AcpProcessHostTests.ConfiguredRouteAloneDoesNotAdvertiseImageInput", "Dsh.Acp.Tests.AcpProcessHostTests.ConfiguredRouteAndFactsAdvertiseImageInputOnInitialize", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteStillSeedsSessionNewFromAgentOptions", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitProviderAndModelAreUsedByTheCapabilityGate", "Dsh.Acp.Tests.AcpProcessHostTests.HostFactoryStillWinsOverProfileFallback", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverConsultsTheCapabilityResolver", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverSeedsConfigOptionsOrPersona", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire", "Dsh.Acp.Tests.AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions", "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "Dsh.Acp.Tests.AcpProcessHostTests.StdioProcessHostAnswersInitializeAndCompletesOnEof", "T255" , "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewCreatesAgentThroughTheRealFactory", "Dsh.Acp.Tests.AcpCliHostTests.CliHostWithoutFactoryLeavesSessionWithoutAnAgent", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteHandsEmptyAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteHandsNullAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsProfileAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsTheControllerSelectionRefToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders" }),
    ("M243", STREAM, ERROR, ERROR_OFF, { "Dsh.Acp.Tests.AcpCliHostTests.CliHostPropagatesInputFailureToTheCaller", "T256" }),
    ("M244", HOST, START, START_OFF, {"Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent", "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup", "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsParsedMcpServersToCreator", "Dsh.Acp.Tests.AcpCliHostTests.CliHostInstallsRequiredServicesAndAnswersInitializeOnEof", "Dsh.Acp.Tests.AcpCliHostTests.CliHostPropagatesInputFailureToTheCaller", "Dsh.Acp.Tests.AcpPermissionWireTests.AClientErrorResponseFailsTheQuestionClosed", "Dsh.Acp.Tests.AcpPermissionWireTests.AnAllowedOnceClientAnswerWritesTheRealRequestAndMapsBackToAllowedOnce", "Dsh.Acp.Tests.AcpPermissionWireTests.ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary", "Dsh.Acp.Tests.AcpPermissionWireTests.UnownedAgentsAndCallLessRequestsNeverReachTheWire", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimFromAnUnownedImpostorNeverBindsThePromptTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimedTurnEndSetsTheWireStopReasonThroughRealEvents", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantFromAnotherTurnNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantProjectionRejectsTheClaimedTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantWithoutAClaimNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateClaimAndEndAfterSettlementNeverStrikeTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AStatusAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent", "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangeNeverRepublishesAClosedSession", "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangePublishesCompleteConfigOptionsToTheActiveSession", "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangePublishesToEveryActiveSession", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorBeforeTheMessageIsQueuedNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorFromAnUnownedImpostorNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AnEndFromAnotherTurnNeverSettlesThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle", "Dsh.Acp.Tests.AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain", "Dsh.Acp.Tests.AcpProcessHostTests.AnOutputFailureAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ConfiguredRouteAloneDoesNotAdvertiseImageInput", "Dsh.Acp.Tests.AcpProcessHostTests.ConfiguredRouteAndFactsAdvertiseImageInputOnInitialize", "Dsh.Acp.Tests.AcpProcessHostTests.DisposedBridgeStopsListeningToAdapterTopologyChanges", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteStillSeedsSessionNewFromAgentOptions", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitProviderAndModelAreUsedByTheCapabilityGate", "Dsh.Acp.Tests.AcpProcessHostTests.HostFactoryStillWinsOverProfileFallback", "Dsh.Acp.Tests.AcpProcessHostTests.HungTopologyDiscoveryDoesNotBlockPromptOrClose", "Dsh.Acp.Tests.AcpProcessHostTests.IdleCancelReachesTheRegisteredAgentThroughTheProcessHost", "Dsh.Acp.Tests.AcpProcessHostTests.LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverConsultsTheCapabilityResolver", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverSeedsConfigOptionsOrPersona", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire", "Dsh.Acp.Tests.AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions", "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpProcessHostTests.QueuedAgentErrorRejectsTheTurnThroughTheRealEvent", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "Dsh.Acp.Tests.AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.SessionEventProjectsToStdoutThroughTheProcessHostSink", "Dsh.Acp.Tests.AcpProcessHostTests.StdioProcessHostAnswersInitializeAndCompletesOnEof", "Dsh.Acp.Tests.AcpProcessHostTests.UnknownSessionCancelNeverReachesAnyRegisteredAgent", "Dsh.Acp.Tests.AcpProductionBridgeTests.RuntimeRejectsForeignSessionAndWiresDrainToRegistry", "T233", "T234", "T235", "T236", "T258", "T2593", "T303", "T304", "T305", "T306", "T312", "T409", "T410", "T411", "T412", "T413", "T414", "T415", "T416", "T417", "T418", "T419", "T420", "T421" , "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewCreatesAgentThroughTheRealFactory", "Dsh.Acp.Tests.AcpCliHostTests.CliHostWithoutFactoryLeavesSessionWithoutAnAgent", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenAgentLeavesIdleDuringJoin", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenChildrenWereJoined", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleUsesContextSubagentWaiterByDefault", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleWaitsForIdleBeforeJoiningChildren", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainBreaksWhenCancellationFiresBeforeIdle", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainWaitsForCancellationDoneBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.ASubagentFailureJoinedBeforeSettleRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteHandsEmptyAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteHandsNullAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsProfileAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer", "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsTheControllerSelectionRefToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders" }),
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
                (LOGDIR / f"mut783_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*546\b", restore_output) is not None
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
