r"""§262 的变异测试（上游 `contract-regressions.spec.ts` 的 `:82`／`:132`／`:187`）。

模板照 §261 的 `mut_tool_interception_contexts.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异跨两个工程**：`src/Dsh.AgentLoop`（`ReactLoopAgent.cs` 的 `Cancel`、
`TurnAsync` 空批次分支与终局 reason、`DispatchToolCallsAsync` 的 `acceptContext`、
`BuildStepRequestAsync` 的逐条落盘；`ToolCallScheduler.cs` 的 `AppendToolResult`）与
`src/Dsh.Tools`（`ToolRuntime.cs` 的 `PostExecuteAsync` 合并）。判据全在
`test/Dsh.AgentLoop.Tests/AbortedToolBatchContextsTests.cs`，脚本只跑这一个工程的 exe
⇒ `extra` 来源被限定在 `Dsh.AgentLoop.Tests` 内（§256 通则）。
**按子目录各存一份 pristine**（30＋35＝65 个 `.cs`），还原时逐目录逐文件比对。

判据名字（各对应上游一条 `it`）：
  · T1 PARK  = ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort             (`:82`)
  · T2 BATCH = RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch   (`:132`)
  · T3 EMPTY = ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep                        (`:187`)

⚠️ **四层自愈沿用 §261**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈重跑并
另存首次真实输出；再加 `FLAKY` 已知偶发族，变异轮 `extra` **全部**命中时另存首次输出
并重跑一次 exe，**重跑后仍有 extra 如实记、真红抹不掉**。`UNSTABLE` 保留按标号的
历史判决记录，两层不互相替代（§261：冷构建偶发落点是随机的，按标号逐个补接不住）。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的
`using`，`Take(1)` 走文件里已有的隐式 `System.Linq`。

**工程纪律**：超时要能杀进程树（输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上
⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。
**构建失败只看退出码**（§257 M1 的子串误报教训），并另存原始输出。

⚠️ **第一轮 `/tmp/mut262a.log`：8 红 0 绿、8 个问题**，按实测三处修正，
都不是偶发、不是改 expected 去凑：
  · T2 的 `Assert.Empty(InjectedTexts)`／`Assert.Empty(NextStep)` 是**死断言** ——
    M4 把 post-execute 的 contexts 全删了也绿 ⇒ 给判据补 `AgentInboxSplicedEvent`
    恰好一条且 inserted 是那条 context（上游 `:206` 同款观察面；
    `Inbox.Clear()` 抹不掉已落盘的 splice 事件）。补格后 M3 也把 T2 加进 expected。
  · M5 `Take(1)` 对 T1 绿得有理：二次唤醒时 NextStep 的 context 是
    `enter.Messages` 的**第一条**；M8 对 T2 绿得有理：`aborter` 取消后
    `AppendSkippedToolCall` 补齐第二条 result ⇒ 两条按实测收 expected，
    标 `RED-BUT-COLLATERAL`，不冒充判别性。
  · M2 的 `extra` 撞出一条**侦察时漏点名的既有同族**
    `AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall`：
    它已判 `:187` 的「零模型调用 ＋ CompletedTurnEnd」两格，本片 T3 补的是
    边界序列／turn 坐标／NextTurn／状态四格与监听器置位 ⇒ 判据头注补点名、
    `COLLATERAL` 按实测补。
  · 其余 `extra` 全是同一个因的既有落点（M1 四条 Cancel、M3／M4／M5／M7
    的 §260／§261 落点、M6 的 28 条终局判据）⇒ 按实测补 `COLLATERAL`；
    **M6 是最宽变异，`RED-BUT-COLLATERAL`，不冒充判别性证明**。
判别性由 M1／M2／M3／M4／M7 五条（都红本片判据 + 同因既有落点）证明。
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
    "Dsh.Tools": REPO / "src" / "Dsh.Tools",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-aborted-tool-batch-contexts"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

REACT_LOOP = "ReactLoopAgent.cs"
SCHEDULER = "ToolCallScheduler.cs"
RUNTIME = "ToolRuntime.cs"
FILES = {
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    SCHEDULER: SOURCES["Dsh.AgentLoop"] / SCHEDULER,
    RUNTIME: SOURCES["Dsh.Tools"] / RUNTIME,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort"
T2 = "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch"
T3 = "ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep"

# 整个测试工程的规模下限：§261 收口后的 368 条存量（本片 +3 ⇒ 371）。
TOTAL_FLOOR = 368

# 按 §252 的按标号历史记录；当前为空，若实测出现与变异无因果的偶发红再按标号补，
# 不删变异、不改宽 expected。
UNSTABLE = {}

# ⚠️ 已知冷构建偶发族（§261 实测）：落点随机，与变异标号无关。
# 只用于「extra 全命中 ⇒ 另存首次输出并自愈重跑一次」，重跑仍有 extra 如实记。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：Cancel 不带 KeepInbox 时先清 inbox（判断反转，不是 if (false)）。
CANCEL_CLEAR = r"""        if (options?.KeepInbox != true)
        {
            Inbox.Clear();"""

# M2：空批次「不花一次模型调用」的早退分支。
EMPTY_BATCH = r"""                if (phase.Step == 0 && messages.Count == 0)
                {
                    turnEnds = new CompletedTurnEnd();
                    return false;
                }"""

# M3／M8：驱动器把每条 context 缓冲进 next-step inbox（同一锚点，两种替换）。
INBOX_SPLICE = r"""            context => Inbox.Splice(InboxTarget.NextStep, Inbox.NextStep.Count, 0, [context]))"""

# M4：post-execute 的 AcceptContent 分支把监听器带回的 contexts 并进结果。
POST_EXECUTE_MERGE = r"""                    ToolOutcomes.WithContexts(
                        ToolOutcomes.WithContent(result, content),
                        MergeContexts(ToolOutcomes.ContextsOf(result), accept.AdditionalContexts)));"""

# M5：下一圈 enter.Messages 的逐条落盘。
FOREACH_ENTER = r"""            foreach (var message in enter.Messages)"""

# M6：TurnAsync 的 finally 落终局原因（只改落盘值，不改控制流 ⇒ 不会挂）。
TURN_END_FINALLY = r"""        finally
        {
            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));
        }"""

# M7：落盘时逐条消息的原样追加（§261 M5 同一处）。
APPEND_MESSAGE = r"""                    Session.Append(new UserMessageEvent(message)"""

# M8：调度器每条结果都落一次 tool/result。
APPEND_TOOL_RESULT = r"""                AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);
                foreach (var context in ToolOutcomes.ContextsOf(result) ?? [])"""

MUTATIONS = [
    (
        # Cancel 不清 inbox ⇒ T1 的 inject 那条留下来（NextStep 变两条）、
        # T2 的 c1 context 也留下来（NextStep 从空变一条）。T3 不调 Cancel ⇒ 绿得有理。
        "M1 Cancel 不清 inbox",
        [(REACT_LOOP, CANCEL_CLEAR,
          r"""        if (options?.KeepInbox == true)
        {
            Inbox.Clear();""")],
        [T1, T2],
    ),
    (
        # 空批次不再早退 ⇒ 照常落 step/start 并发出请求；T3 的四格全红。
        # T1／T2 的 enter.Messages 非空 ⇒ 绿得有理。
        "M2 空批次分支不再早退",
        [(REACT_LOOP, EMPTY_BATCH,
          r"""                if (phase.Step == 0 && messages.Count == 0 && turn < 0)
                {
                    turnEnds = new CompletedTurnEnd();
                    return false;
                }""")],
        [T3],
    ),
    (
        # acceptContext 不再 splice ⇒ T1 的 NextStep 空，红；
        # T2 本来就期望 NextStep 空 ⇒ 绿得有理。§261 T1 判同一条接缝 ⇒ collateral。
        # ⚠️ 第二轮起 T2 补了 `agent/inbox/spliced` 正对照 ⇒ 这条变异也让 T2 红
        # （splice 根本不发生，日志里没有那条事件）。
        "M3 contexts 不再进 inbox",
        [(REACT_LOOP, INBOX_SPLICE,
          r"""            context => { _ = context; })""")],
        [T1, T2],
    ),
    (
        # post-execute 丢掉监听器的 contexts ⇒ T1／T2 的 context 全不出现。
        # §261 T1 判同一处 ⇒ collateral 按实测补。
        "M4 post-execute 丢掉监听器的 contexts",
        [(RUNTIME, POST_EXECUTE_MERGE,
          r"""                    ToolOutcomes.WithContexts(
                        ToolOutcomes.WithContent(result, content),
                        ToolOutcomes.ContextsOf(result)));""")],
        [T1, T2],
    ),
    (
        # ⚠️ 第一轮实测 T1 **绿得有理**：二次唤醒时 claim 把 NextStep 的 context
        # 排在 enter.Messages 的**第一条**，`Take(1)` 落下的正是它。
        # 按实测收 expected（只剩同因的既有落点），标 `RED-BUT-COLLATERAL`，
        # 不冒充判别性证明；T2／T3 也绿得有理。
        "M5 enter 只落第一条消息",
        [(REACT_LOOP, FOREACH_ENTER,
          r"""            foreach (var message in enter.Messages.Take(1))""")],
        [],
    ),
    (
        # 终局 reason 恒 Completed ⇒ T1／T2 的 AbortedTurnEnd 红；
        # T3 本来就期望 Completed ⇒ 绿得有理。宽变异，既有 aborted 判据按实测补。
        "M6 终局原因恒 Completed",
        [(REACT_LOOP, TURN_END_FINALLY,
          r"""        finally
        {
            Session.Append(new TurnEndEvent(turn, new CompletedTurnEnd()));
        }""")],
        [T1, T2],
    ),
    (
        # 落盘时丢掉来源 ⇒ T1 二次唤醒后注入消息 source 变 user，InjectedTexts 空；
        # §260 T3 判同一处 ⇒ collateral。T2 本来就期望空 ⇒ 绿得有理。
        "M7 落盘时丢掉消息来源",
        [(REACT_LOOP, APPEND_MESSAGE,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(message.Content))""")],
        [T1],
    ),
    (
        # ⚠️ 第一轮实测 T2 **绿得有理**：`aborter` 取消后调度器走
        # `AppendSkippedToolCall` 补齐第二条 result，那条路径不受
        # `if (committed == 0)` 影响 ⇒ 日志里仍是两条。按实测收 expected
        # （只剩四条同因的假接缝判据），标 `RED-BUT-COLLATERAL`。
        "M8 调度器只落第一条结果",
        [(SCHEDULER, APPEND_TOOL_RESULT,
          r"""                if (committed == 0)
                {
                    AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);
                }
                foreach (var context in ToolOutcomes.ContextsOf(result) ?? [])""")],
        [],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／…／§261 口径：按实测补进 expected 并逐条注明；
# 不删变异、不改宽 expected 去凑、不把变异收窄成只为判据定做的形状。
COLLATERAL = {
    # M1 把 `Cancel` 的清 inbox 判断反转 ⇒ 四条既有 Cancel 判据一起红在
    # 「队列该清没清／闩该丢没丢」，与本片 T1／T2 的 `NextStep` 多出一条是同一个因。
    "M1": [
        "ACancelDropsTheLatchedWakeSoItIsNotReplayed",
        "ACancelMidStepDropsEveryQueuedTailItem",
        "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
        "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
    ],
    # M2 空批次不再早退 ⇒ `ReactLoopAgentTests` 那条同源判据（零模型调用 +
    # CompletedTurnEnd）一起红。⚠️ 这正是本片侦察时漏点名的既有同族，头注已补。
    "M2": ["AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall"],
    # M3 contexts 不进 inbox ⇒ §261 两条正常路径判据一起红（同一条 acceptContext 缝）。
    "M3": [
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
    ],
    # M4 post-execute 丢 contexts ⇒ §261 T1 一起红（同一处 MergeContexts）。
    "M4": ["AppendsEachCallsContextsOnlyAfterAllToolResults"],
    # M5 enter 只落第一条 ⇒ §260 T3 与 §261 T1／T2 一起红（同一处 foreach）。
    # ⚠️ 本片三条全绿得有理 ⇒ `RED-BUT-COLLATERAL`，不冒充判别性证明。
    "M5": [
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
    ],
    # ⚠️ M6 是全场最宽的变异：终局 reason 恒 Completed，所有判 aborted／blocked／
    # error／max-tokens 终局的既有判据一起红（28 条，同一个因）。
    # 按 §259 如实记 `RED-BUT-COLLATERAL`，**不冒充判别性证明**。
    "M6": [
        "ACancelDuringThePreStepWaterfallBeatsTheRejection",
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ACancelledTurnRecordsTheAbortedReasonAndCloses",
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "ADisposalDuringStreamingProducesTheDisposedTurnReason",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked",
        "ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep",
        "AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "AnAgentWithoutProviderOrModelFailsWithAClearError",
        "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep",
        "DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart",
        "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "FinalizesNothingWhenCancelledBeforeAnyVisibleContent",
        "KeepsMaxTokensOutOfTheNextTurn",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "LetsCancellationWinOverARetryAction",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RendersACodedErrorThrownFromAPlugin",
        "SurfacesMaxTokensAsTheTurnEndReason",
        "TheFirstTypedCauseWinsForAnActiveTurn",
        "ThrowsWhenToolCallsArriveWithoutTheToolsService",
    ],
    # M7 落盘丢来源 ⇒ §260 T3 与 §261 T1／T2 一起红（同一处 Session.Append）。
    "M7": [
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
    ],
    # ⚠️ M8 是本片唯一「对本片三条全绿得有理」的宽变异：只落第一条 result
    # 时 `aborter` 取消走 `AppendSkippedToolCall` 补齐第二条，T2 仍是两条。
    # 四条既有 `ToolCallSchedulerTests` 假接缝判据一起红，同一个因。
    # 按 §261 收 expected 并标 `RED-BUT-COLLATERAL`，不冒充判别性证明。
    "M8": [
        "CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst",
        "DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving",
        "StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts",
        "StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            # ⚠️ TIMEOUT 也要另存**真实输出**：只存占位串就查不出卡在哪一条判据。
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

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏。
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

    # ⚠️ `--no-incremental` 冷构建后的**首跑**偶发（C294 同形），给基线一次自愈重跑。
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
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR} -- 报数口径可疑，先查 exe", flush=True)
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

        # ⚠️ 构建失败只看退出码（§257 M1：`" error " in out` 会子串误报）。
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
            print(f"{label}: TIMEOUT RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / (STEM + "-" + label.split()[0] + "-timeout.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        tag = label.split()[0]

        def observed():
            return [
                name for name in failed_tests(out)
                if name not in UNSTABLE.get(tag, set())
            ]

        # ⚠️ 冷构建偶发落点随机（§261 四层自愈），extra 全命中已知族才重跑。
        reds = observed()
        extra = [name for name in reds if name not in expected]
        if extra and all(name in FLAKY for name in extra):
            (OUT.parent / (STEM + "-" + tag + "-flaky-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: FLAKY RETRY -- extra 全在已知偶发族 {extra}，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            (OUT.parent / (STEM + "-" + tag + ".txt")).write_text(
                out, encoding="utf-8", errors="replace")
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
        print("RESTORE TEST: skipped（源码已还原，但产物是空的）", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        restored = summary(out)
        # ⚠️ 还原后也是冷构建，首跑同样偶发 ⇒ 与 BASELINE 一样自愈重跑一次。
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
