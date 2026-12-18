"""§787 定向变异：ACP 注册完整性守卫的四条边各有牙齿。

M261 少注册一个 request / M262 ContainsRequest 假真 / M263 ContainsNotification 假假 / M264 surface 假真。

用法：python porting/scripts/mut_acp_registration.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
TABLE = REPO / "src/Dsh.Acp/AcpHandlerTable.cs"
SURFACE = REPO / "src/Dsh.Acp/AcpMethodSurface.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

REGISTER = '        table.OnRequest("session/set_config_option", async (parameters, _) =>'
REGISTER_OFF = '        table.OnRequest("session/list", async (parameters, _) =>  // 变异 M261'
CONTAINS_REQ = "    public bool ContainsRequest(string method) => _requests.ContainsKey(method);"
CONTAINS_REQ_OFF = "    public bool ContainsRequest(string method) => true;  // 变异 M262"
CONTAINS_NOTE = "    public bool ContainsNotification(string method) => _notifications.ContainsKey(method);"
CONTAINS_NOTE_OFF = "    public bool ContainsNotification(string method) => false;  // 变异 M263"
SURFACE_REQ = """    public static bool IsServerRequest(string method) =>
"""
SURFACE_REQ_OFF = """    public static bool IsServerRequest(string method) =>
        true ||  // 变异 M264
"""

MUTATIONS = [
    ("M261", HANDLERS, REGISTER, REGISTER_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire", "T222", "T241", "T242", "T243", "T244", "T263", "T264", "T265", "T266", "T271", "T293", "T295", "T296", "T298", "T311", "T313", "T314", "T316", "T331", "T333", "T334", "T335", "T337", "T343", "T344", "T346", "T347", "T349", "T350", "T351", "T352", "T354", "T355", "T357", "T361", "T364", "T373", "T374", "T375", "T377", "T378", "T380", "T381", "T387", "T399" , "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute"}),
    ("M262", TABLE, CONTAINS_REQ, CONTAINS_REQ_OFF, {"T273", "T274"}),
    ("M263", TABLE, CONTAINS_NOTE, CONTAINS_NOTE_OFF, {"T272"}),
    ("M264", SURFACE, SURFACE_REQ, SURFACE_REQ_OFF, {"Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent", "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup", "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsParsedMcpServersToCreator", "Dsh.Acp.Tests.AcpCliHostTests.CliHostInstallsRequiredServicesAndAnswersInitializeOnEof", "Dsh.Acp.Tests.AcpCliHostTests.CliHostPropagatesInputFailureToTheCaller", "Dsh.Acp.Tests.AcpPermissionWireTests.AClientErrorResponseFailsTheQuestionClosed", "Dsh.Acp.Tests.AcpPermissionWireTests.AnAllowedOnceClientAnswerWritesTheRealRequestAndMapsBackToAllowedOnce", "Dsh.Acp.Tests.AcpPermissionWireTests.ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary", "Dsh.Acp.Tests.AcpPermissionWireTests.UnownedAgentsAndCallLessRequestsNeverReachTheWire", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimFromAnUnownedImpostorNeverBindsThePromptTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AClaimedTurnEndSetsTheWireStopReasonThroughRealEvents", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantFromAnotherTurnNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantProjectionRejectsTheClaimedTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AFailedAssistantWithoutAClaimNeverRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateClaimAndEndAfterSettlementNeverStrikeTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AStatusAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent", "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangeNeverRepublishesAClosedSession", "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangePublishesCompleteConfigOptionsToTheActiveSession", "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangePublishesToEveryActiveSession", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorBeforeTheMessageIsQueuedNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorFromAnUnownedImpostorNeverStrikesTheTurn", "Dsh.Acp.Tests.AcpProcessHostTests.AnEndFromAnotherTurnNeverSettlesThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle", "Dsh.Acp.Tests.AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain", "Dsh.Acp.Tests.AcpProcessHostTests.AnOutputFailureAfterBridgeDisposeIsIgnored", "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ConfiguredRouteAloneDoesNotAdvertiseImageInput", "Dsh.Acp.Tests.AcpProcessHostTests.ConfiguredRouteAndFactsAdvertiseImageInputOnInitialize", "Dsh.Acp.Tests.AcpProcessHostTests.DisposedBridgeStopsListeningToAdapterTopologyChanges", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteStillSeedsSessionNewFromAgentOptions", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitProviderAndModelAreUsedByTheCapabilityGate", "Dsh.Acp.Tests.AcpProcessHostTests.HostFactoryStillWinsOverProfileFallback", "Dsh.Acp.Tests.AcpProcessHostTests.HungTopologyDiscoveryDoesNotBlockPromptOrClose", "Dsh.Acp.Tests.AcpProcessHostTests.IdleCancelReachesTheRegisteredAgentThroughTheProcessHost", "Dsh.Acp.Tests.AcpProcessHostTests.LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverConsultsTheCapabilityResolver", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteNeverSeedsConfigOptionsOrPersona", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire", "Dsh.Acp.Tests.AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions", "Dsh.Acp.Tests.AcpProcessHostTests.PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout", "Dsh.Acp.Tests.AcpProcessHostTests.QueuedAgentErrorRejectsTheTurnThroughTheRealEvent", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "Dsh.Acp.Tests.AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.SessionEventProjectsToStdoutThroughTheProcessHostSink", "Dsh.Acp.Tests.AcpProcessHostTests.StdioProcessHostAnswersInitializeAndCompletesOnEof", "Dsh.Acp.Tests.AcpProcessHostTests.UnknownSessionCancelNeverReachesAnyRegisteredAgent", "Dsh.Acp.Tests.AcpProductionBridgeTests.RuntimeRejectsForeignSessionAndWiresDrainToRegistry", "T197", "T199", "T201", "T202", "T203", "T205", "T206", "T209", "T221", "T222", "T223", "T224", "T225", "T226", "T227", "T228", "T229", "T230", "T231", "T232", "T233", "T234", "T235", "T236", "T237", "T238", "T239", "T240", "T241", "T242", "T243", "T244", "T253", "T258", "T2591", "T2592", "T2593", "T261", "T262", "T263", "T264", "T265", "T266", "T267", "T268", "T269", "T270", "T271", "T272", "T273", "T274", "T275", "T276", "T277", "T278", "T279", "T280", "T281", "T282", "T283", "T284", "T285", "T286", "T287", "T288", "T289", "T291", "T292", "T293", "T294", "T295", "T296", "T297", "T298", "T299", "T300", "T301", "T302", "T303", "T304", "T305", "T306", "T311", "T312", "T313", "T314", "T315", "T316", "T317", "T318", "T319", "T320", "T321", "T322", "T323", "T324", "T325", "T326", "T327", "T328", "T329", "T330", "T331", "T332", "T333", "T334", "T335", "T336", "T337", "T338", "T339", "T340", "T341", "T342", "T343", "T344", "T345", "T346", "T347", "T348", "T349", "T350", "T351", "T352", "T353", "T354", "T355", "T357", "T358", "T361", "T362", "T363", "T364", "T373", "T374", "T375", "T376", "T377", "T378", "T379", "T380", "T381", "T385", "T386", "T387", "T388", "T389", "T390", "T391", "T392", "T393", "T394", "T395", "T396", "T397", "T398", "T399", "T400", "T401", "T402", "T403", "T404", "T405", "T406", "T407", "T408", "T409", "T410", "T411", "T412", "T413", "T414", "T415", "T416", "T417", "T418", "T419", "T420", "T421" , "Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionNewCreatesAgentThroughTheRealFactory", "Dsh.Acp.Tests.AcpCliHostTests.CliHostWithoutFactoryLeavesSessionWithoutAnAgent", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenAgentLeavesIdleDuringJoin", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleRejoinsWhenChildrenWereJoined", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleUsesContextSubagentWaiterByDefault", "Dsh.Acp.Tests.AcpProcessHostTests.ASettleWaitsForIdleBeforeJoiningChildren", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainBreaksWhenCancellationFiresBeforeIdle", "Dsh.Acp.Tests.AcpProcessHostTests.ASettlementDrainWaitsForCancellationDoneBeforeResponding", "Dsh.Acp.Tests.AcpProcessHostTests.ASubagentFailureJoinedBeforeSettleRejectsThePrompt", "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteHandsEmptyAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.MissingRouteHandsNullAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsProfileAgentOptionsToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer", "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute", "Dsh.Acp.Tests.AcpProcessHostTests.SessionNewHandsTheControllerSelectionRefToCreator", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders" }),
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
                (LOGDIR / f"mut787_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*504\b", restore_output) is not None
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
