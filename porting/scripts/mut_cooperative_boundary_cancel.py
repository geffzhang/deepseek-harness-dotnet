"""§428 定向变异：证明协作边界显式取消的三条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.AgentLoop.Tests.exe`（547 条）/ `[FAIL]` 未映射全名计入 `extra` /
每轮双跑 exe 取红单交集（§252）+ 一次 TIMEOUT 自愈重跑（§261）。

⚠️ 只改两个生产文件：`ReactLoopAgent.cs`（装配上下文／中止收口／边界）与
`AgentEvents.cs`（两个瀑布载荷）。两者都是 LF。
⚠️ 刻意不碰 `ToolRuntime.CallSignal`／`ExecutionMode`／工具体执行路径：
那些会让靠取消唤醒的 gated 世界挂住（§425 M2 的 TIMEOUT 教训）。

M1 只丢装配上下文信号；M2／M3 只把 stopping／request 载荷换成一条永不取消的 token；
M4 是 abort catch 判据同一行的互补方向；M7 只删 stopping 瀑布之后那道信号门 —— 五条都是窄变异。
M5／M6 是宽变异，按 §198 由实测红单逐位补进 `expected`、不收窄。

用法：python porting/scripts/mut_cooperative_boundary_cancel.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "loop": REPO / "src/Dsh.AgentLoop/ReactLoopAgent.cs",
    "events": REPO / "src/Dsh.AgentLoop/AgentEvents.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T122": "CooperativeBoundaryCancellationTests.EveryHeldCooperativeBoundarySettlesFromTheExplicitUserCancel",
    "T123": "CooperativeBoundaryCancellationTests.TheExplicitTurnSignalReachesEveryBoundaryAndTheAssemblyContext",
    "T124": "CooperativeBoundaryCancellationTests.ACancelledCooperativeTurnKeepsItsStageShapeAndServesTheNextPrompt",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE = {
    "Dsh.AgentLoop.Tests.ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors",
    "Dsh.AgentLoop.Tests.ReactLoopAgentTests.CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
    "Dsh.AgentLoop.Tests.AbortedFinishEntryChainTests.AnAdapterReportedAbortWithoutACancelledSignalEndsTheTurnAsACodedError",
}

# M1：装配上下文丢掉回合信号 ⇒ 上游 `context.signal === undefined` 的等价物消失。
ASSEMBLE_SIGNAL = (
    "            Scope = _scope,\n"
    "            Signal = signal,\n"
    "            Agent = this,"
)
ASSEMBLE_SIGNAL_BAD = (
    "            Scope = _scope,\n"
    "            Signal = null,\n"
    "            Agent = this,"
)

# M2：turn-stopping 载荷换成永不取消的 token。
STOPPING_PAYLOAD = "new AgentTurnStoppingPayload { Agent = _agent, Turn = turn, Signal = signal }"
STOPPING_PAYLOAD_BAD = "new AgentTurnStoppingPayload { Agent = _agent, Turn = turn, Signal = CancellationToken.None }"

# M3：agent/request 载荷换成永不取消的 token。
REQUEST_PAYLOAD = "new AgentRequestPayload { Agent = _agent, Turn = turn, Step = step, Signal = signal },"
REQUEST_PAYLOAD_BAD = "new AgentRequestPayload { Agent = _agent, Turn = turn, Step = step, Signal = CancellationToken.None },"

# M4：同一行的**互补方向**（§299／§427 最窄证据）。
# ⚠️ 第一版写成 `catch (OperationCanceledException)` 对本片零落差、只红一条既有判据：
# `ThrowIfCancellationRequested()` 抛的正好就是 OCE，取消时仍走第一个 catch。
# 改成 `when (!signal.IsCancellationRequested)` ⇒ 取消时反而不认中止，走 error 分支。
ABORT_CATCH = "        catch (Exception) when (signal.IsCancellationRequested)\n"
ABORT_CATCH_BAD = "        catch (Exception) when (!signal.IsCancellationRequested)\n"

# M5：丢掉显式的取消原因，退回 LegacyAgentCancel。
ABORT_CAUSE = "            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());"
ABORT_CAUSE_BAD = "            turnEnds = new AbortedTurnEnd(new LegacyAgentCancel());"

# M6：不落 step/start ⇒ 各档的落盘边界形状改变。
STEP_START = "                Session.Append(new StepStartEvent(turn, step));"
STEP_START_BAD = "                GC.KeepAlive(step);"

# M7：删掉 stopping 瀑布之后那道信号门 ⇒ 取消后不再由它收口。
STOPPING_GATE = (
    "                    await _dispatch.SerialTurnStoppingAsync(turn, signal).ConfigureAwait(false);\n"
    "                    signal.ThrowIfCancellationRequested();"
)
STOPPING_GATE_BAD = (
    "                    await _dispatch.SerialTurnStoppingAsync(turn, signal).ConfigureAwait(false);"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "loop", ASSEMBLE_SIGNAL, ASSEMBLE_SIGNAL_BAD, {'T123'}),
    ("M2", "events", STOPPING_PAYLOAD, STOPPING_PAYLOAD_BAD, {'Dsh.AgentLoop.Tests.AgentEventsTests.DispatchesSerialListenersWithTheFusedAgentSubject', 'T122', 'T123'}),
    ("M3", "events", REQUEST_PAYLOAD, REQUEST_PAYLOAD_BAD, {'T122', 'T123'}),
    ("M4", "loop", ABORT_CATCH, ABORT_CATCH_BAD, {'Dsh.AgentLoop.Tests.AbortedFinishEntryChainTests.BothFinishArmsReachTheSameErrorTurnEndButKeepTheirBoundaryShapes', 'Dsh.AgentLoop.Tests.AbortedFinishEntryChainTests.CancellingInTheWaterfallRoutesTheSameAbortedFinishIntoAnAbortedTurnEnd', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.AdapterRegistrationRoutingTests.AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn', 'Dsh.AgentLoop.Tests.DisposalTwoStateContractTests.ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced', 'Dsh.AgentLoop.Tests.FailedPathBoundaryRecoveryTests.APreStepThrowDuringDisposalClosesABalancedNoStepTurn', 'Dsh.AgentLoop.Tests.FailedPathBoundaryRecoveryTests.AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn', 'Dsh.AgentLoop.Tests.FailedPathBoundaryRecoveryTests.AThrowingStepEndObserverCannotInterruptErrorFinalization', 'Dsh.AgentLoop.Tests.FailedTurnSettlementTests.ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal', 'Dsh.AgentLoop.Tests.FailedTurnSettlementTests.RendersACodedErrorThrownFromAPlugin', 'Dsh.AgentLoop.Tests.FinishErrorTurnEndTests.AFinishErrorWithoutACodeEndsTheTurnAsUnknown', 'Dsh.AgentLoop.Tests.FinishErrorTurnEndTests.AFullFinishErrorReachesEveryObserverWithItsFiveFields', 'Dsh.AgentLoop.Tests.FinishErrorTurnEndTests.AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted', 'Dsh.AgentLoop.Tests.FreezeRetryIdentityTests.AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest', 'Dsh.AgentLoop.Tests.FreezeRetryIdentityTests.ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.LateExtensionPointContainmentTests.AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry', 'Dsh.AgentLoop.Tests.LateExtensionPointContainmentTests.AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives', 'Dsh.AgentLoop.Tests.LateRetryCancellationTests.ACancellationAfterTheRecoveryWaterfallBeatsALateRetry', 'Dsh.AgentLoop.Tests.LateRetryCancellationTests.ARecoveryWaterfallThatRunsToCompletionStillClosesOneBalancedTurn', 'Dsh.AgentLoop.Tests.PreCommitBoundaryVetoTests.APreCommitStepStartFailureDoesNotInventAStepBoundary', 'Dsh.AgentLoop.Tests.PreCommitBoundaryVetoTests.AStepEndValidationFailureEndsTheTurnWithThatError', 'Dsh.AgentLoop.Tests.PreCommitSettlementVetoTests.APersistentStepCloseVetoStillPublishesTheTerminalStatus', 'Dsh.AgentLoop.Tests.PreCommitSettlementVetoTests.APreCommitSettlementVetoIsNotOfferedToRequestRecovery', 'Dsh.AgentLoop.Tests.PreStepAssemblyAbortTests.ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision', 'Dsh.AgentLoop.Tests.PreStepAssemblyAbortTests.ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn', 'Dsh.AgentLoop.Tests.PreStepAssemblyAbortTests.ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ACancelDuringThePreStepWaterfallBeatsTheRejection', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ACancelMidStepDropsEveryQueuedTailItem', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ACancelledTurnRecordsTheAbortedReasonAndCloses', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.TheFirstTypedCauseWinsForAnActiveTurn', 'Dsh.AgentLoop.Tests.RejectedStepQueuedWorkTests.AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork', 'Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.TheDecisionNarrowsOnTheConcreteRetryTypeNotTheBaseBrand', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.AnAgentWithoutProviderOrModelFailsWithAClearError', 'Dsh.AgentLoop.Tests.SchedulerFailureForkRecoveryTests.ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError', 'Dsh.AgentLoop.Tests.StepStreamingTests.AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails', 'Dsh.AgentLoop.Tests.StepStreamingTests.DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart', 'Dsh.AgentLoop.Tests.StepStreamingTests.DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery', 'Dsh.AgentLoop.Tests.StepStreamingTests.DoesNotRetryWhenTheRecoveryListenerFails', 'Dsh.AgentLoop.Tests.StepStreamingTests.FinalizesNothingWhenCancelledBeforeAnyVisibleContent', 'Dsh.AgentLoop.Tests.StepStreamingTests.LetsCancellationWinOverARetryAction', 'Dsh.AgentLoop.Tests.StepStreamingTests.PreservesTheStreamFailureWhenItsDurableSettlementIsRejected', 'Dsh.AgentLoop.Tests.StepStreamingTests.ThrowsWhenToolCallsArriveWithoutTheToolsService', 'Dsh.AgentLoop.Tests.ThrownValueSettlementTests.AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary', 'Dsh.AgentLoop.Tests.ThrownValueSettlementTests.AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode', 'Dsh.AgentLoop.Tests.TurnBoundaryDecisionsTests.ADisposalDuringStreamingProducesTheDisposedTurnReason', 'Dsh.AgentLoop.Tests.TurnBoundaryFailsafeTests.RecordsNormalizedModelErrorsOnTheTurnBoundary', 'Dsh.AgentLoop.Tests.UnrenderableFailureSettlementTests.ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement', 'Dsh.AgentLoop.Tests.UnrenderableFailureSettlementTests.ADurableFailureKeepsItsFactsWhenTheErrorChainIsUnrenderable', 'Dsh.AgentLoop.Tests.UnrenderableFailureSettlementTests.TheErrorNotificationAndTheDurableTurnEndShareTheSameAdapterFacts', 'T122', 'T123', 'T124'}),
    ("M5", "loop", ABORT_CAUSE, ABORT_CAUSE_BAD, {'Dsh.AgentLoop.Tests.AbortedFinishEntryChainTests.CancellingInTheWaterfallRoutesTheSameAbortedFinishIntoAnAbortedTurnEnd', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.DisposalTwoStateContractTests.ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced', 'Dsh.AgentLoop.Tests.FailedPathBoundaryRecoveryTests.APreStepThrowDuringDisposalClosesABalancedNoStepTurn', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.LateRetryCancellationTests.ACancellationAfterTheRecoveryWaterfallBeatsALateRetry', 'Dsh.AgentLoop.Tests.PreStepAssemblyAbortTests.ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision', 'Dsh.AgentLoop.Tests.PreStepAssemblyAbortTests.ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn', 'Dsh.AgentLoop.Tests.PreStepAssemblyAbortTests.ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ACancelDuringThePreStepWaterfallBeatsTheRejection', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ACancelMidStepDropsEveryQueuedTailItem', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ACancelledTurnRecordsTheAbortedReasonAndCloses', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep', 'Dsh.AgentLoop.Tests.ReactLoopAgentTests.TheFirstTypedCauseWinsForAnActiveTurn', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch', 'Dsh.AgentLoop.Tests.StepStreamingTests.DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery', 'Dsh.AgentLoop.Tests.StepStreamingTests.FinalizesNothingWhenCancelledBeforeAnyVisibleContent', 'Dsh.AgentLoop.Tests.StepStreamingTests.LetsCancellationWinOverARetryAction', 'Dsh.AgentLoop.Tests.TurnBoundaryDecisionsTests.ADisposalDuringStreamingProducesTheDisposedTurnReason', 'T122'}),
    ("M6", "loop", STEP_START, STEP_START_BAD, {'Dsh.AgentLoop.Tests.BoundaryObserverContainmentTests.AStepStartObserverFailureCannotChangeASuccessfulTurn', 'Dsh.AgentLoop.Tests.CommittedEventObservationTests.StepStartIsVisibleInTheSnapshotWhenItsObserverFires', 'Dsh.AgentLoop.Tests.EarlyFactoryTests.ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle', 'Dsh.AgentLoop.Tests.FailedPathBoundaryRecoveryTests.AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn', 'Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults', 'Dsh.AgentLoop.Tests.LateExtensionPointContainmentTests.ASteerFromATurnStoppingListenerContinuesTheSameTurn', 'Dsh.AgentLoop.Tests.PreCommitBoundaryVetoTests.APreCommitStepStartFailureDoesNotInventAStepBoundary', 'Dsh.AgentLoop.Tests.PreCommitBoundaryVetoTests.AStepEndValidationFailureEndsTheTurnWithThatError', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix', 'Dsh.AgentLoop.Tests.RequestReconstructionTests.TheRequestIsDispatchedAfterTheStepIsOpened', 'Dsh.AgentLoop.Tests.ResumeLineageAndReloadTests.ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering', 'Dsh.AgentLoop.Tests.ResumeRoundTripTests.AgentCreatedFiresStartupForCreateAndResumeForResume', 'Dsh.AgentLoop.Tests.ResumeRoundTripTests.ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader', 'Dsh.AgentLoop.Tests.StepEndObserverBothTurnsTests.ASecondTurnCompletesWithPairedStepBoundariesAfterTheObserverThrows', 'Dsh.AgentLoop.Tests.StepEndObserverBothTurnsTests.AStepEndObserverFailureKeepsTheFirstTurnBalancedAndCompleted', 'Dsh.AgentLoop.Tests.StepStreamingTests.KeepsMaxTokensStickyAcrossALaterCompletedStep', 'Dsh.AgentLoop.Tests.StepStreamingTests.KeepsTheBoundaryNestingForASimpleTurn', 'Dsh.AgentLoop.Tests.StepStreamingTests.RoundTripsToolCallsThroughTheScheduler', 'Dsh.AgentLoop.Tests.ThrownValueSettlementTests.AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity', 'Dsh.AgentLoop.Tests.TurnBoundaryDecisionsTests.ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected', 'T124'}),
    ("M7", "loop", STOPPING_GATE, STOPPING_GATE_BAD, {'T122', 'T124'}),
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
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


# 还原按**原始行尾**写回（§425 起的做法）。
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

    # --check：只验锚点，不跑变异。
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
                (RAWS / f"mut428_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut428_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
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

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 547" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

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
