"""§237 的变异测试（`agent.ts` 的 `step()` 后半边：流消费、四种结局、重试、工具派发）。

模板照 §183 那份（`mutate_loop_shell.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

本片与 §183 的三处不同：

1. **快照覆盖整个 `src/Dsh.AgentLoop/*.cs`，但变异只落在两个文件上**
   （`ReactLoopAgent.cs` / `ToolCallScheduler.cs`）。前者这一片加了约 340 行，
   后者修了一处**真缺陷**（见 M15）。
2. **判据子集只有 19 条，全是"经整条循环观察"的**，所以一个变异红两三条是常态，
   而不是"红了七条无关的"。每条变异都写清**同一个因**覆盖了哪几条判据。
3. ⚠️ **两处 src 缺陷是这一片写判据时打出来的，不是变异打出来的**：
   · `ToolCallScheduler.ParseArguments` 把 `JsonNode` 直接当实参交出去 ⇒ 任何带参工具
     第一次真实调用都会在 `DefineTool` 的校验上失败（"arguments" must be an object）。
     §232 那一整片都看不见它：那时接缝是假的，假接缝不校验参数（`C325` 同族）。
   · `TurnAsync` 把上游**两次** `nextStep.length === 0` 检查合成了一次 ⇒ `agent/turn-stopping`
     里的 `steer()` 变成"新开一个回合"，max-tokens 的黏性跟着丢在回合边界上。

⚠️ 三处**不配变异**的说明，都是为了不让"全红"被读成"覆盖"：

  · `using var registration = signal.Register(...)` 的释放是**强引用泄漏**，
    一次会话里几千次工具调用才显形；单条判据挤不出来（`_phase` 一收口就没人读了）。
  · `signal.ThrowIfCancellationRequested();`（chunk 循环里那句）判的是"取消到达时这一帧不进日志"。
    要判它得让"取消"与"下一帧到达"赛跑，而本仓的适配器在取消时的失败形态是终态 chunk
    ⇒ 那一帧本来就到不了循环体内（§231 记过同一形状）。
  · `return concluded ? new CompletedTurnEnd() : null;` 的 `null` 那一支要求工具显式"结束回合"，
    夹具里没有这样的工具；上游那半边的判据在 `tool-calls.spec.ts`，等 §238 一起。

实测：**18 条变异 / 16 红 / 2 绿（各带理由）/ 0 挂住 / 0 编译失败**（第一轮 3 条 BUILD-FAILED、
2 条挂住，处置见下）。基线是**整份工程 263 条全绿**（不是子集：这一片改了两处 `src`，
边界与请求两片必须一起绿）。

  · **M5 第一版 BUILD-FAILED（CS0168）**：`new AggregateException(msg, settlementError)` 让
    `error` 没人用了；警告即错误。改成先 `_ = error;` 再抛。
  · **M6 第一版 BUILD-FAILED（CA2200）**：`throw settlementError;` 是"重抛捕获到的异常"。
    改成"把聚合里两条的顺序反过来"——同样只红那一条，且与怎么抛无关。
  · **M7 第一版把判断反过来**（`action is RetryRequestErrorAction` ⇒ 不重试那一支变成
    `continue`）⇒ **死循环**：跑到 2.7 GB、10 分钟超时被掐。判别性要求变异窄到只碰一条路，
    这里只改"说了重试也抛"，`NoRetry` 那一支一个字没动。
  · **M18 第一版返回 `false`**（"这一步没结束"）⇒ 循环再走一步、模型脚本永远给同一个工具调用
    ⇒ **空转**。改成"当作已完成"（返回 `true`）。
  · ⚠️ **M8 GREEN，而且是"同一规则写了两遍"**：删掉瀑布之后那句 `ThrowIfCancellationRequested()`
    之后，`BuildStepRequestAsync` 的第一段（`PrepareRequestAsync`）又查了一次 ⇒ 回合照样以
    aborted 收口、请求条数照样是 1。**判据只能钉行为，钉不到"哪一道拦住的"**。上游那边没有这
    第二道闸门（它的 `prepareRequest` 不查信号），本仓有 ⇒ 这一条记成"闸门两处、删任一处都绿"，
    不假装它有牙齿。
  · ⚠️ **M10 GREEN**：见 `C357`（`finish === aborted` 在本仓不可达）。预期空，留着是为了让下一次
    有人"顺手删掉那一臂"时能看见它本来就没人守。
  · ⚠️ **三条的 `extra` 都是同一个因**（M2 多红「结算被拒」、M11 多红「不跨回合泄漏」、
    M15 多红「重试」）：它们与被标称的那条判据走过同一处代码。这不是变宽，而是"一条规则、
    多条判据都经过它"——判决表把 `extra` 留空是因为预期里已经写全了。
  · ⚠️ **M17 一次红十格，十格都在 §232 那 9 条调度器判据 ＋ 本片那条回环上**：它们的夹具
    **直接读参数形状**（`IdOf` 读 `IReadOnlyDictionary`）。形状回归会同时打穿它们，这正是
    线上会看到的样子；判据本身没错，错的是"十处各自认识同一个形状"。

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "src" / "Dsh.AgentLoop"
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-step-pristine"
LOCK = PRISTINE.parent / "mut-step.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-step-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT = "ReactLoopAgent.cs"
SCHED = "ToolCallScheduler.cs"

FILES = {name: SOURCE / name for name in (AGENT, SCHED)}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
DENSE = "PublishesOneDenseAttemptAndCommitsOneMessageWithTheExactStream"
NESTING = "KeepsTheBoundaryNestingForASimpleTurn"
SETTLESFAILED = "SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt"
NOENDFRAME = "DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart"
PRESERVESSTREAM = "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected"
ABANDONS = "AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails"
ROUNDTRIP = "RoundTripsToolCallsThroughTheScheduler"
SURFACESMAXTOKENS = "SurfacesMaxTokensAsTheTurnEndReason"
STICKYMAXTOKENS = "KeepsMaxTokensStickyAcrossALaterCompletedStep"
MAXTOKENSNEXT = "KeepsMaxTokensOutOfTheNextTurn"
RETRYEACH = "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses"
NOTRETRY = "DoesNotRetryWhenTheRecoveryListenerFails"
CANCELWINS = "LetsCancellationWinOverARetryAction"
FINALIZEPREFIX = "FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled"
DROPSHALF = "DropsAHalfStreamedToolCallAndKeepsTheCompletedTextBeforeIt"
DOESNOTFINALIZE = "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery"
FINALIZESNOTHING = "FinalizesNothingWhenCancelledBeforeAnyVisibleContent"
NOSEAM = "ThrowsWhenToolCallsArriveWithoutTheToolsService"

# ⚠️ M17 的额外红格：§232 那 9 条调度器判据的夹具**直接读参数形状**（`IdOf` 读字典），
# 于是"形状变了"会把它们全部打红。这不是变宽了，而是同一处形状被十处依赖。
SCHEDULER_FIXTURE_REDS = [
    "AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier",
    "CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst",
    "DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving",
    "DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts",
    "KeepsCommittedResultsWhenFinalizeFails",
    "ReclassifiesPendingCallsAfterAnExclusiveBarrierReplacesTheirTool",
    "RunsParallelSafeSiblingsConcurrently",
    "StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts",
    "StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive",
]

# ── 片段 ────────────────────────────────────────────────────────────────
STARTED_GUARD = """                if (!started)
                {
                    throw;
                }"""

INTERRUPTED_GATE = """                    if (signal.IsCancellationRequested)
                    {
                        SettleInterrupted(live, turn, step, request.Options);
                    }
                    else
                    {
                        SettleAttempt(live, turn, step);
                    }"""

INTERRUPTED_FLAG = "                Interrupted = true,"

EMPTY_FALLBACK = """        var content = live.InterruptedBlocks();
        if (content.Count == 0)
        {
            SettleAttempt(live, turn, step);
            return;
        }"""

AGGREGATE = """                    throw new AggregateException(
                        "Assistant stream failed and its durable settlement was rejected",
                        error,
                        settlementError);"""

RETRY_BRANCH = """                    if (action is not RetryRequestErrorAction)
                    {
                        throw new LlmError(failure.Message, failure.Code, failure);
                    }

                    continue;"""

POST_WATERFALL_SIGNAL = """                    // ⚠️ 瀑布之后还要查一次信号。上游那一次检查落在"是不是重试"**之前**：
                    // 一个监听器一边说重试、一边取消时，回合要以中止收口，而不是再发一次请求。
                    signal.ThrowIfCancellationRequested();

"""

ERROR_FINISH_ARM = "        ErrorFinish error => error.Failure,"
ABORTED_FINISH_ARM = "        AbortedFinish aborted => aborted.Failure,"

MAXTOKENS_RETURN = """                if (live.Finish is MaxTokensFinish)
                {
                    return new MaxTokensTurnEnd();
                }"""

STICKY_GUARD = """                    if (turnEnds is not MaxTokensTurnEnd)
                    {
                        turnEnds = stepEnd;
                    }"""

SECOND_CHECK = """                if (turnEnds is not null && Inbox.NextStep.Count == 0)
                {
                    break;
                }

                target = InboxTarget.NextStep;"""

FIRST_ATTEMPT_GUARD = """        var contextAdmitted = false;
        if (firstAttempt)
        {"""

SETTLE_KIND = """                live.Settle(
                    AssistantSettlement.Message,
                    () => Session.Append(new AssistantMessageEvent("""

ABANDON_GUARD = """                if (!live.Ended)
                {
                    live.Abandon();
                }"""

PARSE_ARGUMENTS = "            return JsonNodes.From(JsonNode.Parse(raw));"

SEAM_LOOKUP = """        var seam = _loopCtx.Get<IToolSchedulerSeam>(ToolRuntime.SchedulerServiceName)
            ?? throw new InvalidOperationException(
                $"agent \\"{Id.Value}\\": tool calls require the tools service; load the tools plugin first");"""

MUTATIONS = [
    (
        "M1 开始帧之前失败也去结算",
        [(AGENT, STARTED_GUARD, """                if (!started)
                {
                    // 变异：不再原样上抛
                }""")],
        [NOENDFRAME],
    ),
    (
        "M2 打断与失败两条路反了",
        [(AGENT, INTERRUPTED_GATE, """                    if (!signal.IsCancellationRequested)
                    {
                        SettleInterrupted(live, turn, step, request.Options);
                    }
                    else
                    {
                        SettleAttempt(live, turn, step);
                    }""")],
        [FINALIZEPREFIX, DROPSHALF, PRESERVESSTREAM],
    ),
    (
        "M3 被打断的消息不标记 interrupted",
        [(AGENT, INTERRUPTED_FLAG, "                Interrupted = false,")],
        [FINALIZEPREFIX],
    ),
    (
        "M4 前缀为空也造一条消息",
        [(AGENT, EMPTY_FALLBACK, """        var content = live.InterruptedBlocks();
        if (content.Count < 0)
        {
            SettleAttempt(live, turn, step);
            return;
        }""")],
        [FINALIZESNOTHING],
    ),
    (
        # ⚠️ 第一版写成 `new AggregateException(msg, settlementError)` ⇒ **CS0168**（`error` 没人用了），
        # 警告即错误把这一条变成 BUILD-FAILED。留一句 `_ = error;` 才是"丢掉"而不是"没写"。
        "M5 聚合里丢掉流失败",
        [(AGENT, AGGREGATE, """                    _ = error;
                    throw new AggregateException(
                        "Assistant stream failed and its durable settlement was rejected",
                        settlementError);""")],
        [PRESERVESSTREAM],
    ),
    (
        # ⚠️ 第一版写 `throw settlementError;` ⇒ **CA2200**（重抛捕获到的异常会改栈）。改成
        # "把两条的顺序反过来"：同样只红那一条，而且不依赖怎么抛。
        "M6 聚合里两个失败的顺序反了",
        [(AGENT, AGGREGATE, """                    throw new AggregateException(
                        "Assistant stream failed and its durable settlement was rejected",
                        settlementError,
                        error);""")],
        [PRESERVESSTREAM],
    ),
    (
        # ⚠️ 第一版把判断反过来（`action is RetryRequestErrorAction`），于是**不重试**那一支变成
        # `continue` ⇒ 死循环（M7 跑到 2.7 GB 内存、10 分钟超时）。判别性要求变异窄到只碰一条路：
        # 这里只把"说了重试就继续"改成"说了重试也抛"，NoRetry 那一支一个字没动。
        "M7 说了重试也照样抛",
        [(AGENT, RETRY_BRANCH, """                    if (action is not RetryRequestErrorAction)
                    {
                        throw new LlmError(failure.Message, failure.Code, failure);
                    }

                    throw new LlmError(failure.Message, failure.Code, failure);""")],
        [SETTLESFAILED, RETRYEACH],
    ),
    (
        "M8 瀑布之后不查信号",
        [(AGENT, POST_WATERFALL_SIGNAL, "")],
        [CANCELWINS],
    ),
    (
        # 一条规则、五条判据都经过它：`finish === error` 是"模型失败"的唯一入口，
        # 把它抹成 null 之后每一条失败都会被当成正常收尾。
        "M9 error 结束原因不算失败",
        [(AGENT, ERROR_FINISH_ARM, "        ErrorFinish error => null,")],
        [SETTLESFAILED, RETRYEACH, NOTRETRY, CANCELWINS, DOESNOTFINALIZE],
    ),
    (
        # ⚠️ 预期绿：本仓没有一条判据把 `finish === aborted`（且信号未中止）交到这一步。
        # 中止在运行时边界上被收敛成 `AbortedFinish` chunk，而 step 在枚举**结束之后**
        # 先查信号 ⇒ 走了 catch 那一支，`FinishFailureOf` 根本看不到 aborted。
        # 处置见 05-roadmap.md §237（记成缺口，不造判据）。
        "M10 aborted 结束原因不算失败",
        [(AGENT, ABORTED_FINISH_ARM, "        AbortedFinish aborted => null,")],
        [],
    ),
    (
        "M11 撞上限当成正常收尾",
        [(AGENT, MAXTOKENS_RETURN, """                if (live.Finish is MaxTokensFinish)
                {
                    return new CompletedTurnEnd();
                }""")],
        [SURFACESMAXTOKENS, STICKYMAXTOKENS, MAXTOKENSNEXT],
    ),
    (
        "M12 撞上限不黏（后步覆盖前步）",
        [(AGENT, STICKY_GUARD, "                    turnEnds = stepEnd;")],
        [STICKYMAXTOKENS],
    ),
    (
        "M13 收口之后不复查队列（两次检查塌成一次）",
        [(AGENT, SECOND_CHECK, """                if (turnEnds is not null)
                {
                    break;
                }

                target = InboxTarget.NextStep;""")],
        [STICKYMAXTOKENS],
    ),
    (
        "M14 重试也重提用户消息",
        [(AGENT, FIRST_ATTEMPT_GUARD, """        var contextAdmitted = false;
        if (firstAttempt || enter.Messages.Count >= 0)
        {""")],
        [SETTLESFAILED],
    ),
    (
        "M15 正常结算报成一次尝试",
        [(AGENT, SETTLE_KIND, """                live.Settle(
                    AssistantSettlement.Attempt,
                    () => Session.Append(new AssistantMessageEvent(""")],
        [DENSE, SETTLESFAILED],
    ),
    (
        "M16 装配失败不放弃",
        [(AGENT, ABANDON_GUARD, """                if (!live.Ended)
                {
                    // 变异：不放弃
                }""")],
        [ABANDONS],
    ),
    (
        # 这条变异**复原的是 §232 留下的那个真实缺陷**：把注册表那侧的值形状换回 JSON 树。
        "M17 实参不换向（直接交出 JsonNode）",
        [(SCHED, PARSE_ARGUMENTS, "            return JsonNode.Parse(raw);")],
        [ROUNDTRIP, *SCHEDULER_FIXTURE_REDS],
    ),
    (
        "M18 缺工具服务时静默跳过派发",
        [(AGENT, SEAM_LOOKUP, """        var seam = _loopCtx.Get<IToolSchedulerSeam>(ToolRuntime.SchedulerServiceName);
        if (seam is null)
        {
            return true;
        }""")],
        [NOSEAM],
    ),
]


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
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for path in SOURCE.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in SOURCE.glob("*.cs"):
        target = PRISTINE / path.name
        shutil.copyfile(target, path)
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
    print(f"pristine snapshot: {len(list(PRISTINE.iterdir()))} files", flush=True)

    # ⚠️ 整份工程跑（不是一条子集）：§237 改了两处 src，边界判据与请求判据也必须一起绿。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=600, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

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
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=600, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(
            f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}",
            flush=True,
        )
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER)], timeout=600, cwd=RUNNER.parent)
    print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{state:12s} {label} | missed={missed} extra={extra}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
