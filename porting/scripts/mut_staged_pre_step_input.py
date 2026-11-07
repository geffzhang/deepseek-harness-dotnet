r"""§276 的变异测试（上游 `packages/core/agent-loop/tests/interception.spec.ts` 的
`:273`／`:335`／`:440`，`describe('agent/pre-step')` 里的三条）。

模板照 §275 的 `mut_session_properties.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片只在 `src/Dsh.AgentLoop` 一份 pristine（30 个 `.cs`）里**，改到三个源文件：
`ReactLoopAgent.cs`（Inject/Steer 的 wakeup、blocked 终局、消息落盘、默认 enter）、
`ReactLoopInbox.cs`（Claim 的 NextStep 范围）、
`AgentEvents.cs`（SettleAsync 的 Task<T> 分支、PreStepAsync 的 Messages 载荷）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 ENTER  = StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision          (`:273`)
  · T2 REJECT = RejectedBatchKeepsStagedInputForTheResumedRequest                   (`:335`)
  · T3 CTXONLY= ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest     (`:440`)

⚠️ **本片推翻 §260／§261 的「JS 微任务时序结构性挡住」旧结论**：
`AgentEvents.SettleAsync<T>` 的第一支 `case Task<T> typed: return await typed`
让「监听器返回 pending `Task<PreStepDecision>`」真的把整条前步瀑布挂住，
于是上游 `Promise.withResolvers()` 的 `decision.promise` 在本仓有等价物
`TaskCompletionSource<PreStepDecision>`（§270／§274 同款）。

⚠️ **三条都是绝对断言（不是 §275 那种两边对称比较）** ⇒ 变异落点自由度更大，
但仍要按「这一刻有没有落差」逐条预判：
① `Inject` 的 `wakeup: false` 是 T3 与 T2 的唯一区别 ⇒ 翻成 `true` 只该碰 T3；
② `turnEnds = new BlockedTurnEnd()` 只在 reject 路径 ⇒ 换终局只该碰 T2／T3；
③ `AgentPreStepPayload.Messages` 只有 T1 的 `claimed` 读 ⇒ 抹空只该碰 T1；
④ 消息落盘顺序／认领范围／SettleAsync 是三条共用的宽路径 ⇒ 按实测记 COLLATERAL。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑。
⚠️ **四层自愈沿用 §261–§275**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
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
STEM = "mut-staged-pre-step-input"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT = "ReactLoopAgent.cs"
INBOX = "ReactLoopInbox.cs"
EVENTS = "AgentEvents.cs"
FILES = {
    AGENT: SOURCES["Dsh.AgentLoop"] / AGENT,
    INBOX: SOURCES["Dsh.AgentLoop"] / INBOX,
    EVENTS: SOURCES["Dsh.AgentLoop"] / EVENTS,
}

T1 = "StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision"
T2 = "RejectedBatchKeepsStagedInputForTheResumedRequest"
T3 = "ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest"

# §274 收口后的 392 条存量（本片 +3 ⇒ 395）。
TOTAL_FLOOR = 392

# ⚠️ 第三轮实测：`AFinishErrorWithoutACodeEndsTheTurnAsUnknown` 第二轮在 M8 里
# 红过、第三轮没红 ⇒ 已知 `FLAKY` 偶发（不是同因真红）。按 §252 从
# `COLLATERAL["M8"]` 删掉、按标号写 `UNSTABLE`，不预判、不抹掉真红。
UNSTABLE = {"M8": {"AFinishErrorWithoutACodeEndsTheTurnAsUnknown"}}

# ⚠️ 已知冷构建偶发落点（§261–§275 实测，跨工程沿用）；
# 真正的兜底是骨架里的 `c294_names(out)` **按症状族**识别。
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

# Inject 不唤醒 / Steer 唤醒（各唯一）。
INJECT_WAKEUP = r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, false);"""
STEER_WAKEUP = r"""    public void Steer(UserMessage message) => Send(message, InboxTarget.NextStep, true);"""

# reject 的终局（唯一）。
BLOCKED_END = r"""                    turnEnds = new BlockedTurnEnd();"""

# 用户消息逐条落盘（唯一，缩进 20/20/24/20）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# 落盘顺序的 foreach（唯一）。
FOREACH_MESSAGES = r"""            foreach (var message in enter.Messages)"""

# 收口之后再看队列时的下一轮 target（唯一）。
TARGET_NEXT_STEP = r"""                target = InboxTarget.NextStep;"""

# Claim 一次认领整份 NextStep（唯一）。
CLAIM_NEXT_STEP = r"""            var claimed = new List<UserMessage>(Mutate(InboxTarget.NextStep, 0, NextStep.Count, [], discardRemoved: false));"""

# SettleAsync 的 Task<T> 分支（唯一）。
SETTLE_TASK = r"""            case Task<T> typed:
                return await typed.ConfigureAwait(false);"""

# PreStepAsync 的 Messages 载荷（唯一，§273 同款锚点）。
PRE_STEP_MESSAGES = r"""                Messages = messages,"""

# 默认 enter 决策（唯一）。
DEFAULT_ENTER = r"""                    new EnterPreStep(context is null ? claimed : [.. claimed, context]));"""

MUTATIONS = [
    (
        # ① 三版落点：第一版「Inject 也唤醒」对本片全绿得有理（只红既有 wakeup 判据）；
        # 第二版「单条 NextStep 漏认领」两次有界跑 TIMEOUT —— 队列里留下未认领的
        # 那一条，`KickAsync` 的 while 一直开空回合（§274 `Claim` 一条都不认领同款）。
        # 按 §253 再换落点、不补夹具：改成 reject 时把 claimed 也落盘，
        # **队列照常清空、不挂**。T3 的「决策前零条 user/message」与
        # T2 恢复后的三条按序断言一起红；T1 走 enter，不经过这一行 ⇒ 绿。
        "M1 否决时把认领消息也落盘",
        [(AGENT, BLOCKED_END,
          r"""                    turnEnds = new BlockedTurnEnd();
                    foreach (var message in claimed)
                    {
                        Session.Append(new UserMessageEvent(message)
                        {
                            SurfaceOp = SurfaceOp.Append,
                        });
                    }""")],
        [T2, T3],
    ),
    (
        # ② reject 路径独有：把 blocked 换成 completed ⇒ T2／T3 的
        # `Assert.Contains(... BlockedTurnEnd)` 红；T1 走 enter，不经过这一行。
        "M2 否决终局写成 completed",
        [(AGENT, BLOCKED_END,
          r"""                    turnEnds = new CompletedTurnEnd();""")],
        [T2, T3],
    ),
    (
        # ③ 落盘顺序反了 ⇒ T1 的三条 user/message 按序断言、T2 恢复后的三条
        # 按序断言一起红。⚠️ 第一轮实测 T3 **绿得有理**：T3 只判决策前的
        # 「零条 user/message」与恢复后的请求文本，没有恢复后日志顺序断言
        # ⇒ 按实测收 expected，不补夹具、不量身改样本去凑红。
        "M3 用户消息逆序落盘",
        [(AGENT, FOREACH_MESSAGES,
          r"""            foreach (var message in enter.Messages.Reverse())""")],
        [T1, T2],
    ),
    (
        # ④ 认领范围：一次只认领一条 NextStep ⇒ T1 的次请求少一条、
        # T2 的恢复请求少一条；T3 只有一条 staged ⇒ 绿得有理。
        "M4 一次只认领一条 NextStep",
        [(INBOX, CLAIM_NEXT_STEP,
          r"""            var claimed = new List<UserMessage>(Mutate(InboxTarget.NextStep, 0, Math.Min(1, NextStep.Count), [], discardRemoved: false));""")],
        [T1, T2],
    ),
    (
        # ⑤ 第一版「SettleAsync 不等待 Task」两次有界跑都 TIMEOUT：决策变 null
        # 之后活动异常终止、`_activityDone` 没置位 ⇒ `WhenIdleAsync()` 永久挂住。
        # 按 §253 换落点、不补夹具：改成 reject 时连 NextStep 一起清掉。
        # T2／T3 的 staged 保留与恢复请求都红；T1 走 enter，不经过这一行 ⇒ 绿。
        "M5 否决时清掉 NextStep",
        [(AGENT, BLOCKED_END,
          r"""                    turnEnds = new BlockedTurnEnd();
                    Inbox.Clear();""")],
        [T2, T3],
    ),
    (
        # ⑥ 第一版「Steer 不唤醒」对本片两条全绿得有理（`KickAsync` 的 while
        # 靠 `Inbox.NextStep.Count > 0` 仍会继续，staged 一样被认领）⇒ 换落点：
        # 把 Inject 塞进 NextTurn。三条的 NextStepTexts／恢复请求都少一条
        # ⇒ 一起红（宽变异，同因明确，如实记 collateral）。
        "M6 Inject 塞进 NextTurn",
        [(AGENT, INJECT_WAKEUP,
          r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextTurn, false);""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ 只有 T1 读 `AgentPreStepPayload.Messages`（`claimed`）⇒ 抹空后
        # 放行决策不带原 prompt，首请求与落盘都少一条；T2／T3 的监听器
        # 直接返回 decision.Task、不读载荷 ⇒ 绿。
        "M7 前步载荷抹空认领消息",
        [(EVENTS, PRE_STEP_MESSAGES,
          r"""                Messages = [],""")],
        [T1],
    ),
    (
        # ⑧ 第一版「默认 enter 丢掉认领消息」两次有界跑都 TIMEOUT（空 messages
        # 走 `phase.Step == 0` 的 no-step 分支，活动边界异常 ⇒ WhenIdleAsync 挂住）
        # ⇒ 按 §253 换落点：用户消息干脆不落盘。三条的日志／请求断言一起红
        # （宽变异，同因明确）。
        "M8 用户消息不落盘",
        [(AGENT, APPEND_USER,
          r"""                    _ = message;""")],
        [T1, T2, T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut276a.log：6 红 0 绿 2 TIMEOUT。逐条按堆栈确认同因（不是偶发），按实测点名：
# · `APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked`／
#   `ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected`／
#   `TheSamePluginBlocksADestructivePromptInsideANoStepTurn`：
#   三条既有判据都判 `BlockedTurnEnd` ⇒ M2（把终局换成 completed）同因。
# · `AllFourSeamsFireForARealAllowedTurnWithAToolCall`／
#   `AppendsEachCallsContextsOnlyAfterAllToolResults`／
#   `AppendsMultipleContextsDeferredByOneCompositeTool`：
#   都判落盘顺序／contexts 位置 ⇒ M3（逆序落盘）同因。
# · `ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards`：
#   判 NextStep 整批被消费 ⇒ M4（一次只认领一条）同因；
#   上面两条 contexts 判据也同因。
# · `ADefaultNextEnterKeepsTheClaimedMessageUnchanged`／
#   `ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps`／
#   `AnEnterWithAdditionalMessagesRecordsSeparateSources`／
#   `PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation`／
#   `AllFourSeamsFireForARealAllowedTurnWithAToolCall`／
#   `TheSamePluginBlocksADestructivePromptInsideANoStepTurn`：
#   全部读 `AgentPreStepPayload.Messages` ⇒ M7（抹空载荷）同因。
# ⚠️ M1／M5／M6／M8 的变异文本在第二轮换过（第一版分别「对本片全绿得有理」
# 与「两次有界跑 TIMEOUT」），第一轮红单不作数；第二轮照新日志重收了
# M6（4 条）与 M8（36 条）。M1 第二版又因「队列留未认领消息 ⇒ KickAsync 空转」
# 两次 TIMEOUT，第三版再换落点 ⇒ 第三轮照新日志收，不把旧名字搬过来。
# /tmp/mut276b.log：7 红 0 绿 1 TIMEOUT，M2–M5／M7 五条全 missed=[] extra=[]。
COLLATERAL = {
    "M2": [
        "APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "TheSamePluginBlocksADestructivePromptInsideANoStepTurn",
    ],
    "M3": [
        "AllFourSeamsFireForARealAllowedTurnWithAToolCall",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
    ],
    "M4": [
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
        "ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards",
    ],
    "M7": [
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "AllFourSeamsFireForARealAllowedTurnWithAToolCall",
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "TheSamePluginBlocksADestructivePromptInsideANoStepTurn",
    ],
    # 第二轮实测：M6 把 Inject 从 NextStep 改到 NextTurn，4 条既有判据同因
    # （都判 inject 的归属／blocked 场景的落盘位置）。
    "M6": [
        "ACancelDropsTheLatchedWakeSoItIsNotReplayed",
        "AllFourSeamsFireForARealAllowedTurnWithAToolCall",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "TheSamePluginBlocksADestructivePromptInsideANoStepTurn",
    ],
    # 第二轮实测：M8「用户消息不落盘」是打穿全仓的宽变异，35 条 extra 全是
    # 同一个因（凡是判 `user/message` 落盘、请求历史或 inbox 归属的既有判据）。
    # ⚠️ 第二轮另有 `AFinishErrorWithoutACodeEndsTheTurnAsUnknown` 也红了，
    # 但第三轮没红 ⇒ 已知 `FLAKY` 偶发，按 §252 不写进 collateral、
    # 按标号记 `UNSTABLE["M8"]`。按实测逐条点名，标 `RED-BUT-COLLATERAL`。
    "M8": [
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "AFollowupOpensOneTurnAndOneStep",
        "ALatchedWakeAfterAnAbortIsReplayedAtConvergence",
        "AMaintenanceWakeIsLatchedAndReplayedAtConvergence",
        "APreStepListenerCanRewriteTheMessages",
        "ASteerFromATurnStoppingListenerContinuesTheSameTurn",
        "ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn",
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
        "MixedSettledAndSameTickSendsPreserveOneTurnPerMessage",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers",
        "SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt",
        "TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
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
    """本次输出里以 `service "llm" has no isolation label` 开头的 `[FAIL]` 判据名。"""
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
