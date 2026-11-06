r"""§274 的变异测试（上游 `packages/core/agent-loop/tests/properties.spec.ts` 的
`:110`／`:138`／`:160`，`describe('agent loop scheduling properties')` 整族三条）。

模板照 §273 的 `mut_native_hook_plugin.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片只在 `src/Dsh.AgentLoop` 一份 pristine（30 个 `.cs`）里**，改到两个源文件：
`ReactLoopAgent.cs`（回合编号／KickAsync 循环／状态通知／消息落盘／Followup 边界）
与 `ReactLoopInbox.cs`（`Claim(NextTurn, …)` 一次只认领一条）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 BURST = ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn      (`:110`)
  · T2 SEQ   = SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers             (`:138`)
  · T3 MIXED = MixedSettledAndSameTickSendsPreserveOneTurnPerMessage               (`:160`)

⚠️ 既有同因落点不少（回合编号／Claim／状态通知是全仓共用接缝）⇒ 第一轮按实测
把 `extra` 逐条抄进 `COLLATERAL`，不删变异、不改宽 `expected` 去凑。
**判别性由 M2（只碰回合编号）／M3（只碰 KickAsync 循环）／M5（只碰状态通知）
这类窄变异证明。**

⚠️ **四层自愈沿用 §261–§273**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种固定串。`extra` 全为偶发才自愈重跑，
**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**并另存原始输出。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-scheduling-properties"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

REACT = "ReactLoopAgent.cs"
INBOX = "ReactLoopInbox.cs"
FILES = {
    REACT: SOURCES["Dsh.AgentLoop"] / REACT,
    INBOX: SOURCES["Dsh.AgentLoop"] / INBOX,
}

T1 = "ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn"
T2 = "SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers"
T3 = "MixedSettledAndSameTickSendsPreserveOneTurnPerMessage"

# §273 收口后的 389 条存量（本片 +3 ⇒ 392）。
TOTAL_FLOOR = 389

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§273 实测，沿用）。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
    "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    "RejectsADirectTurnInvocationWithoutADriverReservation",
    "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：`Claim(NextTurn)` 一次认领全部排队消息 ⇒ N 条塞进同一个回合。
CLAIM_ONE = r"""                claimed.AddRange(Mutate(InboxTarget.NextTurn, 0, 1, [], discardRemoved: false));"""

# M2：回合编号不再递增。
TURN_INCREMENT = r"""        var turn = phase.Turn + 1;"""

# M3：驱动器一次活动只跑一个回合（顺序族每次唤醒本来就是一个回合 ⇒ 绿得有理）。
KICK_LOOP = r"""            while (await TurnAsync().ConfigureAwait(false))
            {
            }"""

# M4：每个回合的 turn/start 落两次 ⇒ 编号序列与每回合条数都翻倍。
# ⚠️ 第一版是 `:910` 的 `enter.Messages.Reverse()`：本族每个回合**恰好一条**消息，
# 反序没有落差，三条全绿得有理 ⇒ 按 §253「换变异落点、不补夹具」换到这里。
# M7 同理（`Take(1)` 对单条消息无落差）⇒ 换到 `Claim` 的另一个方向（一条都不认领）。
TURN_START = r"""        Session.Append(new TurnStartEvent(turn));"""

# M7：`user/message` 不落盘（认领照常移除，队列不会空转）。
# ⚠️ 第二版「Claim 一条都不认领」两次有界跑都 TIMEOUT：消息永远留在队列里，
# 驱动器会一直开空回合 ⇒ 按 §253「TIMEOUT 收窄或换落点，不补夹具」换到这里。
APPEND_USER = r"""                else
                {
                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });
                }"""

# M5：状态通知发两次 ⇒ T1 的 `['running','idle']` 轨迹被打破。
EMIT_STATUS = r"""            _dispatch.EmitStatus(status);"""

# M6：`turn/end` 的回合号偏移。
TURN_END = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

# M8：followup 排到下一步而不是下一回合。
FOLLOWUP = r"""    public void Followup(UserMessage message) => Send(message, InboxTarget.NextTurn, true);"""

MUTATIONS = [
    (
        # 一次认领全部 ⇒ 同步 burst 的第一个回合里塞进 N 条 user/message。
        # ⚠️ T2 顺序族每条 send 之间等过 idle、队列里始终只有 1 条，
        # T3 混合族没有闸门、每条 Followup 各自唤醒 ⇒ 两者都没有落差、绿得有理。
        "M1 Claim 一次认领全部 NextTurn 消息",
        [(INBOX, CLAIM_ONE,
          r"""                claimed.AddRange(Mutate(InboxTarget.NextTurn, 0, int.MaxValue, [], discardRemoved: false));""")],
        [T1],
    ),
    (
        # 编号恒为初值 ⇒ TurnNumbers／TurnEndNumbers 不再是 1..N。
        "M2 回合号不再递增",
        [(REACT, TURN_INCREMENT,
          r"""        var turn = phase.Turn;""")],
        [T1, T2, T3],
    ),
    (
        # 一次活动只跑一个回合：只有带闸门的同步 burst 会剩下排队消息。
        # ⚠️ 顺序族每条 send 各等一次 idle、混合族每条各自唤醒 ⇒ 两者都没有落差、绿得有理。
        "M3 驱动器一次活动只跑一个回合",
        [(REACT, KICK_LOOP,
          r"""            _ = await TurnAsync().ConfigureAwait(false);""")],
        [T1],
    ),
    (
        # 每个回合的 turn/start 落两次 ⇒ TurnNumbers 与每回合条数都翻倍。
        "M4 每个回合落两条 turn/start",
        [(REACT, TURN_START,
          r"""        Session.Append(new TurnStartEvent(turn));
        Session.Append(new TurnStartEvent(turn));""")],
        [T1, T2, T3],
    ),
    (
        # 状态通知重复 ⇒ T1 的 trace 变成 ['running','running','idle','idle']。
        "M5 状态迁移通知发两次",
        [(REACT, EMIT_STATUS,
          r"""            _dispatch.EmitStatus(status);
            _dispatch.EmitStatus(status);""")],
        [T1],
    ),
    (
        # turn/end 编号偏移 ⇒ TurnEndNumbers 与上游 1..N 不符。
        "M6 turn/end 回合号偏移一格",
        [(REACT, TURN_END,
          r"""            Session.Append(new TurnEndEvent(turn + 1, turnEnds ?? new CompletedTurnEnd()));""")],
        [T1, T2, T3],
    ),
    (
        # user/message 不落盘 ⇒ userMessageTexts 为空、每回合消息数为 0。
        "M7 认领到的用户消息不落盘",
        [(REACT, APPEND_USER,
          r"""                else
                {
                    _ = message;
                }""")],
        [T1, T2, T3],
    ),
    (
        # followup 排到 NextStep ⇒ 同步 burst 的排队边界从「下一回合」变成「同回合的下一步」。
        # ⚠️ T2／T3 每次唤醒时队列里只有一条，NextStep 与 NextTurn 没有落差 ⇒ 绿得有理。
        "M8 followup 落到 NextStep 边界",
        [(REACT, FOLLOWUP,
          r"""    public void Followup(UserMessage message) => Send(message, InboxTarget.NextStep, true);""")],
        [T1],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/s274-mut1.log：8 红 0 绿，基线／还原 392 全绿。
# · M1／M3／M8 的 T2／T3 绿得有理（每次唤醒队列里只有 1 条、或混合族没有闸门），
#   已按实测收 expected，不是漏判。
# · M4／M7 第一版（`enter.Messages.Reverse()` / `.Take(1)`）三条全绿得有理：
#   本族每个回合**恰好一条**消息，反序与截断都没有落差 ⇒ 换落点、不补夹具。
# · 其余 `extra` 逐条点名（M2／M6 改回合编号、M5 改状态通知、M8 改排队边界，
#   都是全仓共用接缝）：
# · M7 换落点后（`/tmp/s274-mut3.log`）的 33 条 `extra` 与 M4 逐位同因：
#   「用户消息不落盘」会打穿所有判 `user/message` 的既有判据，按实测逐条点名。
COLLATERAL = {
    "M2": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
        "ATurnEndObserverFailureIsContainedAndTheLoopSurvives",
        "ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage",
        "AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage",
        "ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone",
        "ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep",
        "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep",
        "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
        "PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch",
        "RecordsASecondCapacityWhenTheRouteChanges",
        "RematerializesTheAdapterMaxTokensAfterAProviderSwitch",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader",
        "StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne",
        "StepStartIsVisibleInTheSnapshotWhenItsObserverFires",
        "SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue",
    ],
    "M3": ["KeepInboxParksQueuedWorkAfterAnActiveTurnAborts"],
    "M4": [
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "APreStepThrowDuringDisposalClosesABalancedNoStepTurn",
        "ASteerFromATurnStoppingListenerContinuesTheSameTurn",
        "AStepStartObserverFailureCannotChangeASuccessfulTurn",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
        "ATurnEndObserverFailureIsContainedAndTheLoopSurvives",
        "ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool",
        "ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "LetsCancellationWinOverARetryAction",
        "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RoundTripsToolCallsThroughTheScheduler",
    ],
    "M5": [
        "AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry",
        "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
        "TheDriverReportsTheStatusTransitionOnlyWhenItChanges",
    ],
    "M6": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "ATurnEndObserverFailureIsContainedAndTheLoopSurvives",
        "ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
    ],
    "M7": [
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "AFollowupOpensOneTurnAndOneStep",
        "ALatchedWakeAfterAnAbortIsReplayedAtConvergence",
        "AMaintenanceWakeIsLatchedAndReplayedAtConvergence",
        "APreStepListenerCanRewriteTheMessages",
        "ASteerFromATurnStoppingListenerContinuesTheSameTurn",
        "AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne",
        "AllFourSeamsFireForARealAllowedTurnWithAToolCall",
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "AnInjectDuringTheRequestWaterfallJoinsTheNextRequest",
        "AnInjectedMessageDoesNotWakeTheDriver",
        "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage",
        "AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
        "CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns",
        "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
        "ConfigDrivenResumeSessionIdContinuesAPersistedSession",
        "DisposingThePluginFiberRemovesAllFourListeners",
        "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep",
        "DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource",
        "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
        "KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt",
        "TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
    ],
    "M8": [
        "DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource",
        "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
        "RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd, cwd=str(cwd or REPO), stdout=sink,
                stderr=subprocess.STDOUT, timeout=timeout)
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            partial = OUT.read_text(encoding="utf-8", errors="replace")
            return 124, f"<timeout after {timeout}s>\n{partial}"
    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for name, folder in SOURCES.items():
        destination = PRISTINE / name
        destination.mkdir(parents=True)
        for path in folder.glob("*.cs"):
            shutil.copy2(path, destination / path.name)


def restore():
    for name, folder in SOURCES.items():
        for path in folder.glob("*.cs"):
            shutil.copyfile(PRISTINE / name / path.name, path)
            os.utime(path, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def c294_names(output):
    """本次输出里以两个固定串为失败信息的 `[FAIL]` 判据名（按症状族识别）。"""
    names = set()
    pending = None
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            pending = stripped.split()[0].split("(")[0].split(".")[-1]
        elif pending is not None and (
                'service "llm" has no isolation label' in stripped
                or 'non-concurrent collections must have exclusive access' in stripped):
            names.add(pending)
            pending = None
        elif pending is not None and (
            stripped.startswith("Stack Trace:") or stripped.startswith("Finished:")):
            pending = None
    return names


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            total, errors, failed, skipped = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: {errors}, Failed: {failed}, Skipped: {skipped}"
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}"
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected in MUTATIONS:
        for filename, old, _new in patches:
            path = FILES.get(filename)
            if path is None:
                print(f"{label}: UNKNOWN FILE {filename}", flush=True)
                problems += 1
                continue
            count = path.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5
    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {sum(len(list((PRISTINE / n).iterdir())) for n in SOURCES)} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / (STEM + "-baseline-first.txt")).write_text(
            out, encoding="utf-8", errors="replace")
        print("BASELINE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        base = summary(out)

    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None or failed_count(base) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    total = int(re.search(r"Total:\s*(\d+)", base).group(1))
    if total < TOTAL_FLOOR:
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR}", flush=True)
        return 7

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = FILES[filename]
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", [], expected))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / (STEM + "-" + label.split()[0] + "-build.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            tag = label.split()[0]
            (OUT.parent / (STEM + "-" + tag + "-timeout-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT RETRY -- 重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / (STEM + "-" + label.split()[0] + "-timeout.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        tag = label.split()[0]

        def observed():
            return [name for name in failed_tests(out)
                    if name not in UNSTABLE.get(tag, set())]

        reds = observed()
        extra = [name for name in reds if name not in expected]
        symptoms = c294_names(out)
        flaky = {name for name in extra if name in FLAKY or name in symptoms}
        if extra and len(flaky) == len(extra):
            (OUT.parent / (STEM + "-" + tag + "-flaky-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: FLAKY RETRY -- extra 全为偶发 {sorted(flaky)}"
                  f"（症状命中 {len(symptoms)} 条），重跑一次 exe", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            reds = observed()
            extra = [name for name in reds if name not in expected]

        (OUT.parent / (STEM + "-" + tag + ".txt")).write_text(
            out, encoding="utf-8", errors="replace")

        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        restored = summary(out)
        if code != 0 or restored is None or failed_count(restored) != 0:
            (OUT.parent / (STEM + "-restore-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print("RESTORE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            restored = summary(out)
        print(f"RESTORE TEST: {restored or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    problems = 0
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        if state != "RED" or missed or extra:
            problems += 1
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    print(f"MUTATION SUITE: {'ALL DISCRIMINATING' if problems == 0 else f'{problems} PROBLEM(S)'}", flush=True)
    return 0 if problems == 0 else 8


if __name__ == "__main__":
    sys.exit(main())
