r"""§240 的变异测试（`agent-loop/src/resume.spec.ts` 的 `creation and resume cancellation edges`，`:1100`–`:1300` 八条）。

模板照 §239 那份（`mut_configured_startup.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

这一片的变异落在两个文件上：`AbortRaces.cs`（三个"可中止的等待"）与 `AgentLoop.cs`
（恢复的装载序列、装配与发布、句柄收口）。

实测（VERDICT TABLE）：**15 条变异 / 7 红 / 7 绿（各带理由）/ 1 挂住 / 0 编译失败**。
基线是**整个工程 304 条全绿**（295 ＋ 本片 9），还原后 304 条再跑一遍仍全绿。

  · **M1** `CallAsync` 去掉预先中止检查 —— RED：本片 `ResumeWithAPreAborted…`（`OpenCount`
    必须为 0）＋ §233 的 `AnAlreadyAbortedSignalFailsWithoutStartingAnything`（同一个因）。
  · **M2** 被放弃的操作不交给回收函数 —— RED：`AnAbortedCreate…`／`FactoryTeardownDuringAHung…`
    ＋ 两条 §233 的回收判据。
  · **M3** 中止原因一律包一层（异常原因不再原样抛）—— RED 宽变异，一次 **12 格**
    （本片 5 条 ＋ 旧判据 7 条）。落点是"所有中止都经过"的那一格，只能记 `RED-BUT-COLLATERAL`。
  · **M4** `RaceAsync` 去掉预先中止检查 —— RED，但**打中的不是本片**：
    `Dsh.AgentLoop.Tests` 里 `ANonErrorReasonIsWrappedWithItsRawValueAsTheCause`（直接喂这个
    帮助类的判据）红了，本片八条**一条没动**。
  · **M5** `Prepare` 不再复查调用方信号 —— GREEN（见下）。
  · **M6** 装配不等中止、直接 `await` —— **挂住（TIMEOUT）**，900 秒超时被杀。
  · **M7** 关句柄不再吞失败 —— GREEN（见下）。
  · **M8** 恢复读完不再 `ThrowIfAborted` —— GREEN（见下）。
  · **M9** M8 ＋ 恢复路径不再验所有权 —— GREEN（见下）。
  · **M10** 恢复路径的四道闸门一起拆 —— GREEN（见下）。
  · **M11** 恢复失败后不关已经拿到手的句柄 —— RED：`ClosesTheResumeWriteHandle…`（重开写所有权）。
  · **M12** 创建被放弃时传空动作 —— RED：`AnAbortedCreateClosesTheWriteHandle…`。
  · **M13** 回收不看中止 —— GREEN（见下）。
  · **M14** `AssertLive` 退化成空操作 —— GREEN（见下）。
  · **M15** 调用方中止的原因不再归一化（登记回调里换一句废话）—— RED：
    `WrapsANonErrorAbortReasonThatArrivesDuringSetup`／`RejectsWhenSetupSynchronouslyAborts…`
    ＋ §185 的 `UsesTheSignalOnlyForCreation`。

覆盖按**去重后的判据名**数：**八条全被打红过**
（T1←M3；T2←M15；T3←M3／M15；T4←M1／M3；T5←M3；T6←M2／M3／M12；T7←M11；T8←M2）。
⚠️ **但"条条有牙齿"不等于"每一格都有判据"**：七条绿说的正是反面，见下面五条。

**七条绿（外加一条挂住）逐条给理由**——这一片最贵的信息在这里：

  · **M5／M14 绿：拒绝的那条路上闸门太多，拆一道看不出来。** 一次"信号在中途被按下"要穿过
    五处：`CallAsync` 的预检查、`RaceAsync` 的预检查、**已中止令牌登记时的同步回调**、
    `OnCallerAbort` 的归一化、`Publish` 里那三处 `AssertLive()`，最后还有下游拿
    `abort.Signal.Token` 触发取消。实测：拆 `Prepare` 的复查（M5）绿、把 `AssertLive`
    整个变成空操作（M14）**也绿**——能把它打红的只有改"原因怎么归一化"（M3／M15）。
    **判据钉的是"被拒＋原因形状＋没有残留"，钉不到"哪一道拦住的"**（§239 的同族，第二次）。
    ⚠️ 这条改了我原先写在判据注释里的归属：`AnAbortLandingBetween…` 的 remarks 以前写成
    "`Prepare` 里那句复查"，实测**不是**，已改成"`Publish` 开头那次 `AssertLive()`，
    而且拆掉它也不红"。
  · **M8／M9／M10 绿：同一句话写了四遍。** 恢复路径上 `ThrowIfAborted`、`_ownership.IsActive()`、
    `Prepare` 里同一句 `agent loop is not active`、`ownerCtx.Fiber.AssertActive()`
    抛的都是"不活跃"。删一道、两道、甚至四道**都不红**——因为还有第五道（`AssertLive`
    读融合信号的原因，即 M14 那一格）。**要给它牙齿得先决定"哪一道是权威"**，而这是设计
    决定、不是判据决定。`ClosesTheResumeWriteHandle…` 的 remarks 已把这一条写进去。
  · **M7 绿：`CloseQuietlyAsync` 吞不吞失败，在这份夹具里不可观测。** 关句柄发生在一个
    **没有人 await 的续体**里（`_ = CloseQuietlyAsync(abandoned)`），.NET 的未观察任务异常
    不进崩溃路径。上游那条判据说的是"关不掉也不许再抛"——在 JS 里那是一个未处理的 rejection，
    在 .NET 里它根本没有落点。**这不是判据不够，是这一格在 .NET 上不可观测**（`C364` 的 ②）。
  · **M13 绿：回收条件那半句是空操作。** `ReleaseAsync` 先 `await pending`、失败就 `return`，
    所以"操作自己失败时也叫回收"与"不叫"完全等价——连 §233 的
    `AFailedOperationIsNotReleasedJustBecauseItWasAbandoned` 都照样绿。
    那条判据的牙齿在 `ReleaseAsync` 的 `catch`，不在 `signal.IsAborted &&` 这半句上。
  · **M6 挂着（不是红）**：装配直接 `await` 之后，被中止的那条创建把后果推到了拆解阶段
    ——`DisposeAsync` 等一个永不结算的东西，整份无汇总行。**第二次罚法是"挂"**（§231 记过
    同一个形状）。它没有判决，只证明"装配那条 `RaceAsync` 不能省"。

⚠️ **两条不在变异能判的范围里的**：

  · `C364`：上游用 `vi.spyOn` 改真后端的 `create`／`open`／句柄的 `append`／`close`，
    本仓 `JsonlSessionPersistence` 是 sealed，改不动，夹具换成 `ScriptedPersistence`。
    "替身会不会替上游的语义撒谎"不在变异能判的范围里——真后端自己的语义在
    `Dsh.Session.Persistence.Jsonl.Tests` 里判过。所以这一片没有"把后端换掉"的变异。
  · 上游 `:1263` 靠 mock `ownership.isActive()` 一次性返回 false；本仓那道方法不可 mock，
    判据 7 改成"在读的窗口里真的拆解"。于是它判的是那条拒绝的**后果**，
    不是"这个判定被调用过"——后者在 C# 里没有落点（同一件事记在 `C364` 的 decision 里）。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-resume-cancel-pristine"
LOCK = PRISTINE.parent / "mut-resume-cancel.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-resume-cancel-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

RACES = "AbortRaces.cs"
LOOP = "AgentLoop.cs"

FILES = {RACES: SOURCE / RACES, LOOP: SOURCE / LOOP}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
PREABORTCREATE = "RejectsCreateWithAPreAbortedSignalIncludingANonErrorReason"
SETUPSTRING = "WrapsANonErrorAbortReasonThatArrivesDuringSetup"
SETUPSYNC = "RejectsWhenSetupSynchronouslyAbortsItsCallerSignal"
PREABORTRESUME = "ResumeWithAPreAbortedCallerSignalRejectsOutOfTheLoadRace"
LATEABORT = "AnAbortLandingBetweenCrashRepairAndPublicationRefusesResume"
ABANDONEDCREATE = "AnAbortedCreateClosesTheWriteHandleItsAbandonedBackendCreateLaterResolves"
INACTIVEOPEN = "ClosesTheResumeWriteHandleWhenTheLoopIsInactiveBeforeSetup"
TEARDOWNOPEN = "FactoryTeardownDuringAHungResumeOpenRejectsPromptlyAndClosesTheLateHandle"

# 回收那一格的旧判据（§233 那一片）：本片 M13 会打中它，而不是打中本片任何一条。
FAILEDNOTRELEASED = "AFailedOperationIsNotReleasedJustBecauseItWasAbandoned"

# ── 片段 ────────────────────────────────────────────────────────────────
CALL_PREABORT = """        // 已经中止就**一次都不调** operation。上游把它写在
        // `Promise.resolve().then(operation)` 之前，顺序就是这条判据。
        if (signal.IsAborted)
        {
            throw ToAbortError(signal, id);
        }"""

CALL_RELEASE = """            if (signal.IsAborted && releaseAbandoned is not null)
            {
                _ = ReleaseAsync(pending, releaseAbandoned);
            }"""

TO_ABORT_ERROR = """    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        signal.Reason is Exception reason ? reason : new AgentCreationAbortedException(id, signal.Reason);"""

RACE_PREABORT = """        if (signal.IsAborted)
        {
            throw ToAbortError(signal, id);
        }

        var aborted = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);"""

PREPARE_CALLER_RECHECK = """        if (callerSignal is { IsAborted: true })
        {
            throw AbortRaces.ToAbortError(callerSignal, id);
        }"""

PREPARE_ACTIVE = """        // 每个调用方都是从"Cordis 已经要求活工厂 fiber"的服务方法里同步走到这里的，
        // 或者在自己的等待之后重新验过所有权（resume 的装载屏障）。所以这一句是不可达的兜底。
        if (!_ownership.IsActive())
        {
            throw new InvalidOperationException("agent loop is not active");
        }"""

PREPARE_ASSERT = """        AgentLoopAdmission.AssertAgentOptions(options);
        ownerCtx.Fiber.AssertActive();"""

SETUP_RACE = """                var setupCommit = setup is null
                    ? null
                    : await AbortRaces.RaceAsync(setup(prepared.Agent.Ctx, prepared.Agent), prepared.Signal, id)
                        .ConfigureAwait(false);"""

CLOSE_SWALLOW = """    private static async Task CloseQuietlyAsync(ISessionHandle handle)
    {
        try
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 有意为之：关不掉的那一次不该盖住主因（上游 `catch(() => {})`）。
        }
    }"""

READ_THEN_RECHECK = """                var coldRead = await handle.ReadAsync(0, null, fused.Signal.Token).ConfigureAwait(false);
                fused.Signal.ThrowIfAborted();"""

RESUME_ACTIVE = """            ownerCtx.Fiber.AssertActive();
            if (!_ownership.IsActive())
            {
                throw new InvalidOperationException("agent loop is not active");
            }"""

RESUME_FINALLY_CLOSE = """            preparation?.Dispose();
            if (handle is not null)
            {
                await CloseQuietlyAsync(handle).ConfigureAwait(false);
            }"""

CREATE_RELEASE_ARG = """                    options.SessionId,
                    abandoned => _ = CloseQuietlyAsync(abandoned)).ConfigureAwait(false);"""

ASSERT_LIVE = """        void AssertLive()
        {
            if (!abort.Signal.IsAborted)
            {
                return;
            }

            // 每一个融合进来的中止源都带一个 Error 原因：onCallerAbort 与 raceAbort 会把
            // 非异常的调用方原因包一层，工厂与生命周期这两个所有者中止时构造的就是 Error。
            throw abort.Signal.Reason as Exception
                ?? new InvalidOperationException(abort.Signal.Reason?.ToString() ?? "agent setup aborted");
        }"""

ON_CALLER_ABORT = """        void OnCallerAbort() => abort.Abort(
            callerSignal!.Reason is Exception reason
                ? reason
                : new AgentCreationAbortedException(id, callerSignal.Reason));"""

MUTATIONS = [
    (
        "M1 恢复/创建的 CallAsync 去掉预先中止检查（operation 会被调一次）",
        [(RACES, CALL_PREABORT, """        // 变异：预先中止也照样调一次 operation。""")],
        [PREABORTRESUME],
    ),
    (
        "M2 被放弃的操作不交给回收函数",
        [(RACES, CALL_RELEASE, """            if (signal.IsAborted && releaseAbandoned is not null)
            {
                _ = pending;
            }""")],
        [ABANDONEDCREATE, TEARDOWNOPEN],
    ),
    (
        "M3 中止原因一律包一层（异常原因不再原样抛）",
        [(RACES, TO_ABORT_ERROR, """    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        new AgentCreationAbortedException(id, signal.Reason);""")],
        [PREABORTCREATE, SETUPSYNC, PREABORTRESUME, LATEABORT, ABANDONEDCREATE],
    ),
    (
        "M4 RaceAsync 去掉预先中止检查（预期绿：装配那条路被 AssertLive 兜住）",
        [(RACES, RACE_PREABORT, """        var aborted = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);""")],
        [],
    ),
    (
        "M5 Prepare 不再复查调用方信号（预期绿：同一规则在 Publish 的 AssertLive 里又写了三遍）",
        [(LOOP, PREPARE_CALLER_RECHECK, """        _ = callerSignal;""")],
        [],
    ),
    (
        "M6 装配不等中止，直接 await（回到 Promise.resolve().then 之前的形状）",
        [(LOOP, SETUP_RACE, """                var setupCommit = setup is null
                    ? null
                    : await setup(prepared.Agent.Ctx, prepared.Agent).ConfigureAwait(false);""")],
        [SETUPSTRING, SETUPSYNC],
    ),
    (
        # ⚠️ 预期绿：关不掉的异常落在一个没有人 await 的续体里，.NET 不把它变成红。
        "M7 关句柄不再吞失败（预期绿：未观察的任务异常不可观测）",
        [(LOOP, CLOSE_SWALLOW, """    private static async Task CloseQuietlyAsync(ISessionHandle handle)
    {
        await handle.CloseAsync().ConfigureAwait(false);
    }""")],
        [],
    ),
    (
        # ⚠️ 预期绿：下一道闸门（_ownership.IsActive）抛的是同一句文案。
        "M8 恢复路径读完不再 ThrowIfAborted（预期绿：所有权闸门同一句）",
        [(LOOP, READ_THEN_RECHECK, """                var coldRead = await handle.ReadAsync(0, null, fused.Signal.Token).ConfigureAwait(false);""")],
        [],
    ),
    (
        # ⚠️ 预期绿：两道都拆了，第三道（Fiber.AssertActive）还是同一句。
        "M9 M8 ＋ 恢复路径不再验所有权（预期绿：Fiber.AssertActive 兜住）",
        [
            (LOOP, READ_THEN_RECHECK, """                var coldRead = await handle.ReadAsync(0, null, fused.Signal.Token).ConfigureAwait(false);"""),
            (LOOP, RESUME_ACTIVE, """            ownerCtx.Fiber.AssertActive();"""),
        ],
        [],
    ),
    (
        # 一个因、四个落点：三处"不活跃"检查 ＋ Prepare 里的 fiber 断言一起拆。
        "M10 恢复路径的四道闸门一起拆（预期绿：还有第五道 AssertLive）",
        [
            (LOOP, READ_THEN_RECHECK, """                var coldRead = await handle.ReadAsync(0, null, fused.Signal.Token).ConfigureAwait(false);"""),
            (LOOP, RESUME_ACTIVE, """            ownerCtx.Fiber.AssertActive();"""),
            (LOOP, PREPARE_ACTIVE, """        _ = _ownership;"""),
            (LOOP, PREPARE_ASSERT, """        AgentLoopAdmission.AssertAgentOptions(options);"""),
        ],
        [],
    ),
    (
        "M11 恢复失败后不关已经拿到手的句柄（finally 那一段）",
        [(LOOP, RESUME_FINALLY_CLOSE, """            preparation?.Dispose();""")],
        [INACTIVEOPEN],
    ),
    (
        "M12 创建被放弃时传一个空动作（不关迟到句柄）",
        [(LOOP, CREATE_RELEASE_ARG, """                    options.SessionId,
                    static _ => { }).ConfigureAwait(false);""")],
        [ABANDONEDCREATE],
    ),
    (
        # 同一个因的另一半：回收不看 IsAborted ⇒ 操作自己失败时也叫回收。
        "M13 回收不看中止（预期绿：回收函数对失败的操作本来就是空操作）",
        [(RACES, CALL_RELEASE, """            if (releaseAbandoned is not null)
            {
                _ = ReleaseAsync(pending, releaseAbandoned);
            }""")],
        [],
    ),
    (
        # 第五道闸门：装配与发布里那三处 AssertLive()。本片有两格（SETUPSYNC／LATEABORT）
        # 与"不活跃"那一格（INACTIVEOPEN）真正的牙齿都在这里——上面的 M4／M5／M10 打不中，
        # 就是因为它们各自只拆了这道闸门**上游**的某一道。
        "M14 AssertLive 退化成空操作（装配与发布不再看中止）",
        [(LOOP, ASSERT_LIVE, """        void AssertLive()
        {
            _ = abort;
        }""")],
        [SETUPSYNC, LATEABORT, INACTIVEOPEN],
    ),
    (
        # 装配期的那一格：包装发生在**登记回调**里，不在 ToAbortError 里（两处各有各的判据）。
        "M15 调用方中止的原因不再归一化（登记回调里换一句无关的话）",
        [(LOOP, ON_CALLER_ABORT, """        void OnCallerAbort() => abort.Abort(new InvalidOperationException("caller walked away"));""")],
        [SETUPSTRING, SETUPSYNC],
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

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏（§237 记过这一条）。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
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

        code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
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
    if code != 0:
        # ⚠️ 重建失败时**不许**再去跑那个 exe：产物已经被 --no-incremental 清掉，
        # 直接抛 FileNotFoundError 会把 build 的真实报错一起盖掉。
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped（源码已还原，但产物是空的）", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
        print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
