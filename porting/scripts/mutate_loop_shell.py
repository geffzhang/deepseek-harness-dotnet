"""§183 的变异测试（B3.4g：`packages/core/agent-loop/src/index.ts` 的工厂外壳）。

模板照 §182 那份（`mutate_registry.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

本片与 §182 的两处不同：

1. **快照覆盖整个 `src/Dsh.AgentLoop/*.cs`。** 这一片新加四个文件
   （`AbortSignal.cs` / `AbortRaces.cs` / `AgentLoopFailures.cs` / `FactoryOwnership.cs`）
   又改了 `AgentLoopConfig.cs` 与 `TurnBoundaryProjection.cs`，变异点分散在六处。
2. **每个变异写清"预期红哪几条"**，跑完对撞 `missed` 与 `extra`——§176 M2 的教训是
   "红了七条无关的"，§182 记了"单打绿的两枪"。

⚠️ 三条**预期绿/不纳入**的说明，都是为了不让"全红"被读成"覆盖"：

  · `CollectedFailures` 里 `ExceptionDispatchInfo` 与 `throw failures[0]` 的区别是**栈**
    （上游 `throw value` 保留栈）。没有任何判据断言栈，所以这一处**不配变异**。
  · `FactoryOwnership.DisposeAsync` 那三件事（翻 accepting / 中止信号 / 放走等待者）
    是同步的，三者的**相对**顺序在本仓不可观测（任何读者看到的都是三者做完之后的样子）；
    能判的是"三者都在第一个 await 之前"，见 `DisposalStopsAcceptingBeforeItWaitsForAnything`。
  · `AbortSignal.IsAborted` 用令牌而不是"有没有原因"——那一瞬间的差在单线程测试里
    挤不出来，所以这条判据是**设计决定**而不是可测事实，理由写在类型注释里。

实测见脚本末尾的 VERDICT TABLE。**42 条变异：42 红 / 0 绿 / 0 编译失败**（第一轮有 3 条 TIMEOUT、
2 条 BUILD-FAILED、2 条绿，处置见 `05-roadmap.md` §183 第四节）：

  · **M19 第一版只改一行**（`pending = Task.FromResult(default(T)!)`），留下未使用的 `error`
    ⇒ **CS0168** ⇒ 改整块 `catch`。
  · **M20 第一版把 `_accepting` 变成只写字段** ⇒ **CS0414** ⇒ 改成块体并显式 `_ = _accepting;`。
  · **M18 第一版绿**：`AFailedOperationIsNotReleasedJustBecauseItWasAbandoned` 在"续体还没跑"的
    那一刻读到 0 —— 那个 0 是真值、不是判据。判据那一侧补了一个确定的落地点（先 await 那条
    已失败的任务，再给 50 ms 窗口）。**这正是"跑绿先问判据有没有牙齿"的一次实例。**
  · **M6 / M24 / M29 第一轮 TIMEOUT**（各跑满 300 s），单独重跑**三条全红**——撞上了本仓那个
    "挂住的家族"，不是判据问题。
  · **M41 的牙齿只在一格上**：`2.0` 这种"整数值写成小数"必须走 double 那一支；整数字面量
    走 `long` 那一支本来就认，所以那条正向用例（`ParsedFromText`）在 M41 下仍然绿。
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
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-shell-pristine"
LOCK = PRISTINE.parent / "mut-shell.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-shell-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

CONFIG = "AgentLoopConfig.cs"
ABORT = "AbortSignal.cs"
RACES = "AbortRaces.cs"
FAILS = "AgentLoopFailures.cs"
OWN = "FactoryOwnership.cs"
TURN = "TurnBoundaryProjection.cs"

FILES = {name: SOURCE / name for name in (CONFIG, ABORT, RACES, FAILS, OWN, TURN)}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
CLEAN = "ACleanLauncherIdentityReplacesTheConfiguredResumeKeyToo"
RESUMEID = "AResumeLauncherIdentityReplacesTheConfiguredSessionKeyToo"
UNMATCHED = "UnmatchedEntriesKeepTheirInstance"
NOLIST = "WithoutLauncherIdentitiesTheListIsReturnedAsIs"
EXCLUSIVE = "BothIdentityKeysOnOneEntryAreRejected"
DUPLICATE = "DuplicateExactIdentitiesAreRejectedNamingBothConfigLabels"
EMPTYID = "AnEmptyResumeIdentityIsAbsentWhileAnEmptySessionIdentityIsNot"
CAPS = "RejectedOptionsAreTheOnlyPlaceWhereTheSafeIntegerArmCanDisappear"

REASONFIRST = "TheReasonIsVisibleBeforeTheCancellationCallbacksRun"
FIRSTWINS = "TheFirstAbortKeepsItsReason"
RACEREASON = "AnAbortRacingAnOperationThrowsTheReasonItself"
PREABORT = "AnAlreadyAbortedSignalFailsWithoutStartingAnything"
RAWCAUSE = "ANonErrorReasonIsWrappedWithItsRawValueAsTheCause"
RELEASE = "AValueThatArrivesAfterCancellationIsReleasedExactlyOnce"
NORELEASE = "AFailedOperationIsNotReleasedJustBecauseItWasAbandoned"
SYNCTHROW = "ASynchronousThrowBecomesTheRacedRejection"

STATES = "PendingAndLoadingFibersCanStillOwnNewLifecycles"
FRESH = "AFreshFiberIsActive"
DISPOSEDFIBER = "ADisposedFibreMakesTheOwnershipInactiveEvenWhileItStillAccepts"
ACCEPTING = "DisposalStopsAcceptingBeforeItWaitsForAnything"
ORDER = "EveryTrackedTeardownRunsInRegistrationOrder"
UNTRACK = "UntrackingBeforeDisposalSkipsThatTeardown"
TWICE = "TrackingTheSameMethodTwiceKeepsTwoEntries"
WAITSTARTUP = "DisposalWaitsForTrackedStartupWork"
SINGLE = "ASingleFailureIsRethrownAsItself"
AGGREGATE = "SeveralFailuresAreAggregatedInOrderWithThePinnedMessage"
WRAPPER = "WrapperFailuresDoNotFailTheDisposal"
WAITSTOP = "WaitingStopsWhenDisposalBegins"
WAITFAIL = "WaitingSurfacesTheJobFailure"

INIT = "TheInitialStateCarriesTheFourDeclaredDefaults"
VERSION = "TheUnitDeclaresItsSharedKeyVersionAndNoClientView"
TURNEND = "TurnEndOnlyClosesTheOpenTurn"
STEPSTART = "StepStartRecordsBothTheStepSeqAndAStartBoundary"
STEPEND = "StepEndReplacesTheBoundaryAndKeepsTheStepSeq"
SAMEINST = "UnrelatedEventsKeepTheSameStateInstance"
IMMUTABLE = "FoldingNeverMutatesTheStateItWasGiven"
EMPTYFOLD = "FoldingOntoAnEmptyStateWritesOnlyTheNamedKeys"
NORMALIZE = "TheStateSchemaNormalizesAndStripsUndeclaredKeys"
PARSEDNUM = "TheStateSchemaAcceptsNumbersParsedFromText"
FRACTION = "TheStateSchemaAcceptsAnIntegralNumberWrittenWithAFraction"
BADSHAPE = "TheStateSchemaRejectsAnIncompleteOrImpossibleState"

# ── 片段 ────────────────────────────────────────────────────────────────
APPLY_LAUNCHER = """            applied.Add(identity.Resume
                ? agent with { SessionId = null, ResumeSessionId = identity.Id }
                : agent with { SessionId = identity.Id, ResumeSessionId = null });"""

MISS_IDENTITY = """            if (!identities.TryGetValue(agent.ConfigId, out var identity))
            {
                applied.Add(agent);
                continue;
            }"""

NULL_IDENTITIES = """        if (identities is null)
        {
            return agents;
        }"""

EXCLUSIVE_GUARD = """            if (agent.SessionId is not null && hasResumeId)
            {
                throw new InvalidOperationException(
                    $"agent \\"{agent.ConfigId}\\": sessionId and resumeSessionId are mutually exclusive");
            }

"""

RESUME_PRESENT = "            var hasResumeId = agent.ResumeSessionId is { IsEmpty: false };"

EXACT_IDENTITY = """            SessionId? exactIdentity = hasResumeId ? agent.ResumeSessionId : agent.SessionId;
            if (exactIdentity is not { } identity)
            {
                continue;
            }"""

DUPLICATE_GUARD = """            if (exactIdentities.TryGetValue(identity, out var firstId))
            {
                throw new InvalidOperationException(
                    $"agents \\"{firstId}\\" and \\"{agent.ConfigId}\\" use duplicate exact session identity \\"{identity}\\"");
            }

            exactIdentities.Add(identity, agent.ConfigId);"""

DUPLICATE_NAMES = r'$"agents \"{firstId}\" and \"{agent.ConfigId}\" use duplicate exact session identity \"{identity}\""'

MAXTOKENS = "        if (options.MaxTokens is { } maxTokens && maxTokens <= 0)"
MAXTOKENS_THROW = "            throw new ArgumentException(\"agent maxTokens must be a positive safe integer\");"

ABORT_BODY = """        if (Interlocked.CompareExchange(ref _reason, reason, null) is not null)
        {
            return false;
        }

        _source.Cancel();
        return true;"""

ABORT_NO_FIRST_WINS = """        Interlocked.Exchange(ref _reason, reason);
        _source.Cancel();
        return true;"""

TO_ABORT_ERROR = """    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        signal.Reason is Exception reason ? reason : new AgentCreationAbortedException(id, signal.Reason);"""

CALL_PREABORT = """        if (signal.IsAborted)
        {
            throw ToAbortError(signal, id);
        }

        Task<T> pending;"""

CALL_RELEASE = "                _ = ReleaseAsync(pending, releaseAbandoned);"

RELEASE_CATCH = """        catch (Exception)
        {
            return;
        }

        release(value);"""

SYNC_THROW_FOLD = """        catch (Exception error)
        {
            pending = Task.FromException<T>(error);
        }"""

IS_ACTIVE = "    public bool IsActive() => _accepting && !InactiveFiberStates.Contains(_fiber.State);"

INACTIVE_CONTAINS = "    public static bool Contains(FiberState state) => States.Contains(state);"

UNTRACK_ONE = "                _liveAgents.Remove(entry);"

CALL_TEARDOWNS = """        foreach (var entry in live)
        {
            // 同步抛出去的拆除动作会**直接从这里冒出去**，后面的条目不再被调用——
            // 上游 `[...liveAgents].map(dispose => dispose())` 是同一件事：
            // map 在构造 allSettled 的数组时就会炸。不要在这里加 try/catch 兜它。
            pending.Add(entry.Dispose());
        }"""

ABORT_TEARDOWN = '        _teardown.Abort(new InvalidOperationException("agent loop is not active"));'

RELEASE_WAITERS = "        _inactive.TrySetResult();"

ADD_STARTUP = "        pending.AddRange(startup);"

THROW_TAIL = '        CollectedFailures.Throw(failures, "agent loop disposal failed");'

COLLECT_ONE = """        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        if (failures.Count > 1)
        {
            throw new AgentLoopAggregateException(message, failures);
        }"""

PINNED_MESSAGE = """    private readonly string _message;

    /// <summary>聚合并钉住消息。</summary>
    /// <param name="message">上游传给 <c>AggregateError</c> 的那一句。</param>
    /// <param name="failures">按发生顺序的失败。</param>
    public AgentLoopAggregateException(string message, IEnumerable<Exception> failures)
        : base(message, failures) => _message = message;

    /// <inheritdoc />
    public override string Message => _message;"""

STATE_VERSION = "    public override int StateVersion => 2;"

TURN_END_ARM = "            TurnEndEvent => Replace(state, copy => copy[OpenTurnStartSeq] = null),"

STEP_END_ARM = """            StepEndEvent stepEnd => Replace(
                state,
                copy => copy[LastStepBoundary] = Boundary(BoundaryEnd, stepEnd.Seq.Value)),"""

DEFAULT_ARM = "            _ => state,"

DEEP_CLONE = "                copy[key] = value?.DeepClone();"

MISSING_KEY_READ = """        if (!state.TryGetPropertyValue(TurnBoundaryProjectionUnit.OpenTurnStartSeq, out var openNode)
            || !TryReadPosition(openNode, out var openTurnStartSeq))"""

LAST_TURN_READ = """        if (!state.TryGetPropertyValue(TurnBoundaryProjectionUnit.LastTurn, out var lastTurnNode)
            || lastTurnNode is null
            || !TryReadPosition(lastTurnNode, out var lastTurn))"""

INNER_BOUNDARY = """            boundary = new JsonObject
            {
                ["kind"] = kindValue,
                ["seq"] = JsonValue.Create(seq),
            };"""

DOUBLE_BRANCH = """        if (!json.TryGetValue<double>(out var real)
            || double.IsNaN(real)
            || double.IsInfinity(real)
            || Math.Floor(real) != real
            || real < long.MinValue
            || real > long.MaxValue)
        {
            return false;
        }

        value = (long)real;
        return true;"""

MUTATIONS = [
    (
        "M1 启动器身份只填不清（fresh 支）",
        [(CONFIG, APPLY_LAUNCHER, """            applied.Add(identity.Resume
                ? agent with { SessionId = null, ResumeSessionId = identity.Id }
                : agent with { SessionId = identity.Id });""")],
        [CLEAN],
    ),
    (
        "M2 启动器身份只填不清（resume 支）",
        [(CONFIG, APPLY_LAUNCHER, """            applied.Add(identity.Resume
                ? agent with { ResumeSessionId = identity.Id }
                : agent with { SessionId = identity.Id, ResumeSessionId = null });""")],
        [RESUMEID],
    ),
    (
        "M3 未命中也返回新对象",
        [(CONFIG, MISS_IDENTITY, MISS_IDENTITY.replace("applied.Add(agent);", "applied.Add(agent with { });"))],
        [UNMATCHED],
    ),
    (
        "M4 没有启动器身份时返回空表",
        [(CONFIG, NULL_IDENTITIES, """        if (identities is null)
        {
            return [];
        }""")],
        [NOLIST],
    ),
    (
        "M5 不判两键互斥",
        [(CONFIG, EXCLUSIVE_GUARD, "")],
        [EXCLUSIVE],
    ),
    (
        "M6 空串的 resume 也算身份",
        [(CONFIG, RESUME_PRESENT, "            var hasResumeId = agent.ResumeSessionId is not null;")],
        [EMPTYID],
    ),
    (
        "M7 空串的 session 不算身份",
        [(CONFIG, EXACT_IDENTITY, """            SessionId? exactIdentity = hasResumeId ? agent.ResumeSessionId : agent.SessionId;
            if (exactIdentity is not { IsEmpty: false } candidate)
            {
                continue;
            }

            var identity = candidate;""")],
        [EMPTYID],
    ),
    (
        "M8 重复身份后到覆盖先到",
        [(CONFIG, DUPLICATE_GUARD, "            exactIdentities[identity] = agent.ConfigId;")],
        [DUPLICATE, EMPTYID],
    ),
    (
        "M9 重复报错的两个名字反过来",
        [(CONFIG, DUPLICATE_NAMES,
          r'$"agents \"{agent.ConfigId}\" and \"{firstId}\" use duplicate exact session identity \"{identity}\""')],
        [DUPLICATE, EMPTYID],
    ),
    (
        "M10 输出上限放过 0",
        [(CONFIG, MAXTOKENS, "        if (options.MaxTokens is { } maxTokens && maxTokens < 0)")],
        [CAPS],
    ),
    (
        "M11 maxTokens 消息被 paramName 污染",
        [(CONFIG, MAXTOKENS_THROW,
          "            throw new ArgumentException(\"agent maxTokens must be a positive safe integer\", nameof(options));")],
        [CAPS],
    ),
    (
        "M12 先取消再写原因",
        [(ABORT, ABORT_BODY, """        _source.Cancel();
        Interlocked.Exchange(ref _reason, reason);
        return true;""")],
        [REASONFIRST, FIRSTWINS],
    ),
    (
        "M13 后来的中止覆盖原因",
        [(ABORT, """        if (Interlocked.CompareExchange(ref _reason, reason, null) is not null)
        {
            return false;
        }

        _source.Cancel();""", """        Interlocked.Exchange(ref _reason, reason);
        _source.Cancel();""")],
        [FIRSTWINS],
    ),
    (
        "M14 中止错误总是包一层",
        [(RACES, TO_ABORT_ERROR, """    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        new AgentCreationAbortedException(id, signal.Reason);""")],
        [RACEREASON, PREABORT, NORELEASE],
    ),
    (
        "M15 包一层时丢掉原因",
        [(RACES, TO_ABORT_ERROR, """    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        signal.Reason is Exception reason ? reason : new AgentCreationAbortedException(id, null);""")],
        [RAWCAUSE],
    ),
    (
        "M16 已中止也照样起操作",
        [(RACES, CALL_PREABORT, "        Task<T> pending;")],
        [PREABORT],
    ),
    (
        "M17 中止之后不回收产物",
        [(RACES, CALL_RELEASE, "                // 变异：被丢下的产物没人收")],
        [RELEASE],
    ),
    (
        "M18 失败的操作也回收（用默认值）",
        [(RACES, RELEASE_CATCH, """        catch (Exception)
        {
            release(default!);
            return;
        }

        release(value);""")],
        [NORELEASE],
    ),
    (
        "M19 同步抛被吞成默认值",
        [(RACES, SYNC_THROW_FOLD, """        catch (Exception error)
        {
            _ = error;
            pending = Task.FromResult(default(T)!);
        }""")],
        [SYNCTHROW],
    ),
    (
        "M20 IsActive 不看 accepting",
        [(OWN, IS_ACTIVE, """    public bool IsActive()
    {
        _ = _accepting;
        return !InactiveFiberStates.Contains(_fiber.State);
    }""")],
        [ACCEPTING],
    ),
    (
        "M21 IsActive 不看 fiber 状态",
        [(OWN, IS_ACTIVE, "    public bool IsActive() => _accepting;")],
        [DISPOSEDFIBER],
    ),
    (
        "M22 非活跃写成 !Active",
        [(OWN, INACTIVE_CONTAINS, "    public static bool Contains(FiberState state) => state != FiberState.Active;")],
        [STATES, FRESH],
    ),
    (
        "M23 撤销摘掉全部条目",
        [(OWN, UNTRACK_ONE, "                _liveAgents.RemoveAll(static _ => true);")],
        [TWICE],
    ),
    (
        "M24 拆除动作倒序调用",
        [(OWN, CALL_TEARDOWNS, """        for (var index = live.Length - 1; index >= 0; index--)
        {
            pending.Add(live[index].Dispose());
        }""")],
        [ORDER, AGGREGATE],
    ),
    (
        "M25 拆解不中止信号",
        [(OWN, ABORT_TEARDOWN, "        // 变异：不中止信号")],
        [ACCEPTING],
    ),
    (
        "M26 拆解不叫醒等待者",
        [(OWN, RELEASE_WAITERS, "        // 变异：不叫醒等待者")],
        [WAITSTOP],
    ),
    (
        "M27 拆解不等启动工作",
        [(OWN, ADD_STARTUP, "        // 变异：不等启动工作")],
        [WAITSTARTUP],
    ),
    (
        "M28 拆解不收集失败",
        [(OWN, THROW_TAIL, "        _ = failures;")],
        [SINGLE, AGGREGATE],
    ),
    (
        "M29 单条失败也聚合",
        [(FAILS, COLLECT_ONE, """        if (failures.Count >= 1)
        {
            throw new AgentLoopAggregateException(message, failures);
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }""")],
        [SINGLE],
    ),
    (
        "M30 聚合消息交给 BCL 改写",
        [(FAILS, PINNED_MESSAGE, """    /// <summary>聚合并钉住消息。</summary>
    /// <param name="message">上游传给 <c>AggregateError</c> 的那一句。</param>
    /// <param name="failures">按发生顺序的失败。</param>
    public AgentLoopAggregateException(string message, IEnumerable<Exception> failures)
        : base(message, failures)
    {
    }""")],
        [AGGREGATE],
    ),
    (
        "M31 包装续体的失败也算拆解失败",
        [(OWN, """        TrackStartup(job.ContinueWith(
            static settled => _ = settled,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default));""", "        TrackStartup(job);")],
        [WRAPPER],
    ),
    (
        "M32 等待只看 WhenAny 不 await 赢家",
        [(OWN, """        await (await Task.WhenAny(job, _inactive.Task).ConfigureAwait(false)).ConfigureAwait(false);""",
          """        await Task.WhenAny(job, _inactive.Task).ConfigureAwait(false);""")],
        [WAITFAIL],
    ),
    (
        "M33 状态版本写成 1",
        [(TURN, STATE_VERSION, "    public override int StateVersion => 1;")],
        [VERSION],
    ),
    (
        "M34 turn/end 顺手清掉步起点",
        [(TURN, TURN_END_ARM, """            TurnEndEvent => Replace(state, copy =>
            {
                copy[OpenTurnStartSeq] = null;
                copy[LastStepStartSeq] = null;
            }),""")],
        [TURNEND],
    ),
    (
        "M35 step/end 也写步起点",
        [(TURN, STEP_END_ARM, """            StepEndEvent stepEnd => Replace(
                state,
                copy =>
                {
                    copy[LastStepStartSeq] = JsonValue.Create(stepEnd.Seq.Value);
                    copy[LastStepBoundary] = Boundary(BoundaryEnd, stepEnd.Seq.Value);
                }),""")],
        [STEPEND],
    ),
    (
        "M36 无关事件也造新树",
        [(TURN, DEFAULT_ARM, "            _ => Replace(state, static _ => { }),")],
        [SAMEINST],
    ),
    (
        "M37 复制不深拷贝",
        [(TURN, DEEP_CLONE, "                copy[key] = value;")],
        [IMMUTABLE, EMPTYFOLD, STEPSTART],
    ),
    (
        "M38 schema 用索引器读（缺席当 null）",
        [(TURN, MISSING_KEY_READ,
          "        if (!TryReadPosition(state[TurnBoundaryProjectionUnit.OpenTurnStartSeq], out var openTurnStartSeq))")],
        [BADSHAPE],
    ),
    (
        "M39 schema 不要求 lastTurn 存在",
        [(TURN, LAST_TURN_READ,
          "        if (!TryReadPosition(state[TurnBoundaryProjectionUnit.LastTurn], out var lastTurn))")],
        [BADSHAPE],
    ),
    (
        "M40 内层边界对象不剥键",
        [(TURN, INNER_BOUNDARY, "            boundary = raw;")],
        [NORMALIZE],
    ),
    (
        "M41 数字只认 long 背书",
        [(TURN, DOUBLE_BRANCH, "        return false;")],
        # ⚠️ 只红「写成 2.0」那一条。`TheStateSchemaAcceptsNumbersParsedFromText` 在 M41 下**仍然绿**：
        # 它那棵树里的数字是整数字面量，`JsonElement` 背后的 `TryGetValue<long>` 本来就认。
        # 也就是说 double 那一支的牙齿**只在"整数值但写成小数"上**——第一版预期把那条也算进来，
        # 于是"漏红"看起来像判据没牙齿，其实是预期写宽了。
        [FRACTION],
    ),
    (
        "M42 小数不判（截断成整数）",
        [(TURN, "            || Math.Floor(real) != real\n", "")],
        [BADSHAPE],
    ),
]


def run(cmd, timeout=600, cwd=None):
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
    # ⚠️ 直接跑测试 exe 得到的汇总行是**英文**的（`Total: 92, Errors: 0, ...`），
    # 只有 `dotnet test` 才打中文那句。两条都要认（§182 踩过：只认中文会把绿基线判成红）。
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

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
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

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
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
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{state:12s} {label} | missed={missed} extra={extra}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
