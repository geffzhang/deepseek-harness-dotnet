"""§209 的变异测试（B3.9f：`run_code` 桥的三件 registry 侧前置）。

模板照 §205 那份（`mutate_timeoutpolicy.py`）：先 `rmtree` 再 `snapshot()`、变异后
`--no-incremental` 重建、跑重建出来的那个 exe、输出走**文件重定向**、末尾从 pristine
还原并重建。**基线绿了才拍快照。**

与上一片的三处差别：

1. **只有一个源目录**（`src/Dsh.Tools`）：这一片三件东西全在注册表里——staged 门面、
   dispatch-log 瀑布、cwd 闭包。桥（B3.9h）与定义面（B3.9g）都还没写。
2. **只有一个判据工程、一个类**（`Dsh.Tools.Tests` 的 `ToolRuntimeStagedTests`）：
   这一片的 16 条判据自成一体，跑整工程会把另外 229 条无关用例的失败混进来。
3. **"故障注入式"变异多于"删一句"**：上游这四步是私有件、没有判据，所以本片钉的是
   "少做一步/多做一步/换个落点"。四处刻意换**落点**而不是删代码：
   prepare 顺手派发（M1）、dispatch 一律终局（M2）、finish 也过策略（M4）、
   落盘内容重新投影一份（M15）。

  M1   prepare 顺手把体也跑了
  M2   dispatch 一律给终局（丢掉 NeedsPostExecute）
  M3   finalize 不跑 post-execute
  M4   finish 也跑 post-execute
  M5   prepare 把 post-result 归一成终局
  M6   派发前被放弃的调用当成"还有一圈"
  M7   闸门里抛出的不兜住（管线直接抛）
  M8   瀑布的返回值被丢掉（照原内容落盘）
  M9   监听器抛了不收敛
  M10  瀑布不按外层调用的主体过滤
  M11  瀑布挂到 tools/result 上
  M12a 无主体也去问工作目录服务
  M12b 谁都不问工作目录（一律返回空）
  M13  响亮失败那句文案改一个词
  M14  ensure 收到的不是本次运行的信号
  M15  没有监听器时落盘的是重新投影的一份
  M16  staged 门面改成 public（打的是架构护栏那条元数据判据）
  M17  形状类型 `StagedStep` 改成 public

⚠️ **故意不写的一条**：**S5（提交序是调用方给的）**。它判的是"这一层自己不排序"——
而这一层根本没有可排序的状态（四个门面各自只看得见一次调用）。任何单行改动都改不出
"内部排队"，因为那个队列得先被发明出来。所以它是**护栏**：记 GREEN、不计覆盖，理由与
§166 那条 "leaves the supplied layers untouched" 同一族。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCES = [
    REPO / "src" / "Dsh.Tools",
]

SUITES = {
    "stages": (
        REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
        REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    ),
    # M16 打的是"这道边只对本程序集开"（元数据面），判据住在架构护栏里。
    "arch": (
        REPO / "test" / "Dsh.Architecture.Tests" / "Dsh.Architecture.Tests.csproj",
        REPO / "test" / "Dsh.Architecture.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Architecture.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-stages-pristine"
LOCK = PRISTINE.parent / "mut-stages.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名） ────────────────────────────────────────────────
K_WALK = "WalkingTheStagesProducesTheSameResultAndTheSameEventSequenceAsOneShot"
K_PREPARE = "PrepareRunsTheGateAndNeverStartsTheBody"
K_DISPATCH = "DispatchRunsOnlyTheAroundAndBodyStage"
K_FINALIZE = "FinalizeRunsPostExecuteWhileFinishLeavesTheSettledResultAlone"
K_COMMIT = "TheCallerOwnsTheCommitOrderSoPostExecuteSeesSubmissionOrder"
K_ABORTED = "ACallAbortedBeforeDispatchIsTerminalAndNeverStartsTheBody"
K_DENIAL = "AGateDenialStillReachesPostExecute"
K_BAD_GATE = "AThrowingPreExecuteListenerIsAPipelineFailureThatPostExecuteNeverSees"
K_NO_LISTENER = "WithoutAListenerTheSettledContentIsLoggedAsIs"
K_REPLACE = "AListenerReplacesOnlyTheCopyThatGetsLogged"
K_THROWING = "AThrowingListenerFallsBackToTheSettledContent"
K_SCOPED = "OnlyTheOuterCallsAgentSeesTheDispatchLog"
K_NOT_RESULT = "TheDispatchLogWaterfallIsNotTheResultEvent"
K_UNOWNED = "AnUnownedProgramRunsWithoutAWorkingDirectory"
K_NO_SERVICE = "AnAgentOwnedProgramWithoutTheServiceFailsLoud"
K_ENSURE = "AnAgentOwnedProgramAsksTheServiceToEnsureItsDirectory"
K_VISIBLE = "TheStagedFacadesAreInternalAndTheListIsExactlyWhatItSays"
K_SHAPE_VISIBLE = "TheStagedStepTypesAreNotPublic"

SUITE = "stages#ToolRuntimeStagedTests"
ARCH = "arch#ToolSeamVisibilityTests"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 prepare 顺手派发",
        [("ToolRuntime.cs",
          '''            StepKind.Dispatch => new StagedStep(ToolStage.Dispatch, prepared.Run),''',
          '''            StepKind.Dispatch => new StagedStep(ToolStage.PostResult, prepared.Run, (await DispatchExecutionAsync(prepared.Run).ConfigureAwait(false)).Result),''')],
        # ⚠️ 实测：**K_WALK 不红**（预判写宽了）。prepare 顺手派发之后，`WalkStagesAsync`
        # 看到的是 `PostResult`，于是它接着调 finalize——事件序列与一次跑完**逐位相同**，
        # 变的只是"哪一段在哪个门面里跑"。所以 S1 判的是"分段的总和等于一次跑完"，
        # 判不了"阶段边界挪了"；边界由 S2/S3/S5 判。
        [K_PREPARE, K_DISPATCH, K_COMMIT],
        SUITE,
    ),
    (
        "M2 dispatch 一律终局",
        [("ToolRuntime.cs",
          '''        return dispatched.NeedsPostExecute
            ? new StagedStep(ToolStage.PostResult, run, dispatched.Result)
            : new StagedStep(ToolStage.FinalResult, run, dispatched.Result);''',
          '''        _ = dispatched.NeedsPostExecute;
        return new StagedStep(ToolStage.FinalResult, run, dispatched.Result);''')],
        [K_WALK, K_FINALIZE],
        SUITE,
    ),
    (
        "M3 finalize 不跑 post-execute",
        [("ToolRuntime.cs",
          '''    internal Task<ToolExecutionResult> FinalizeStagedAsync(ToolRunContext run, ToolExecutionResult result) =>
        FinalizeExecutionAsync(run, result);''',
          '''    internal Task<ToolExecutionResult> FinalizeStagedAsync(ToolRunContext run, ToolExecutionResult result) =>
        Task.FromResult(FinishExecution(run, result));''')],
        [K_WALK, K_FINALIZE, K_DENIAL],
        SUITE,
    ),
    (
        "M4 finish 也过策略",
        [("ToolRuntime.cs",
          '''    internal ToolExecutionResult FinishStaged(ToolRunContext run, ToolExecutionResult result) =>
        FinishExecution(run, result);''',
          '''    internal ToolExecutionResult FinishStaged(ToolRunContext run, ToolExecutionResult result) =>
        Task.Run(() => FinalizeExecutionAsync(run, result)).GetAwaiter().GetResult();''')],
        [K_FINALIZE],
        SUITE,
    ),
    (
        "M5 prepare 把否决归一成终局",
        [("ToolRuntime.cs",
          '''            StepKind.PostResult => new StagedStep(ToolStage.PostResult, prepared.Run, prepared.Result ?? throw MissingResult()),''',
          '''            StepKind.PostResult => new StagedStep(ToolStage.FinalResult, prepared.Run, prepared.Result ?? throw MissingResult()),''')],
        [K_DENIAL],
        SUITE,
    ),
    (
        "M6 放弃当成还有一圈",
        [("ToolRuntime.cs",
          '''        var run = created.Run;
        if (CallerCancelled(run))
        {
            return new ScheduledStep(StepKind.FinalResult, run, ToolOutcomes.AbortedBeforeDispatch());
        }''',
          '''        var run = created.Run;
        if (CallerCancelled(run))
        {
            return new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.AbortedBeforeDispatch());
        }''')],
        [K_ABORTED],
        SUITE,
    ),
    (
        "M7 闸门里抛出的不兜住",
        [("ToolRuntime.cs",
          '''        catch (Exception error)
        {
            return new ScheduledStep(StepKind.FinalResult, run, ToolOutcomes.Failure(error));
        }''',
          '''        catch (Exception error)
        {
            _ = error;
            throw;
        }''')],
        [K_BAD_GATE],
        SUITE,
    ),
    (
        "M8 瀑布的返回值被丢掉",
        [("ToolRuntime.cs",
          '''                () => Task.FromResult<object?>(dispatch.Content));

            return await SettleAsync<IReadOnlyList<ContentBlock>>(value).ConfigureAwait(false);''',
          '''                () => Task.FromResult<object?>(dispatch.Content));

            _ = await SettleAsync<IReadOnlyList<ContentBlock>>(value).ConfigureAwait(false);
            return dispatch.Content;''')],
        [K_REPLACE],
        SUITE,
    ),
    (
        "M9 监听器抛了不收敛",
        [("ToolRuntime.cs",
          '''        catch (Exception error)
        {
            _ctx.Logger.Error(new InvalidOperationException(''',
          '''        catch (Exception error) when (error.Message.Length < 0)
        {
            _ctx.Logger.Error(new InvalidOperationException(''')],
        [K_THROWING],
        SUITE,
    ),
    (
        "M10 瀑布不按主体过滤",
        [("ToolRuntime.cs",
          '''            var value = _ctx.Filtered(carrier.Admits).Waterfall(''',
          '''            _ = carrier;
            var value = _ctx.Waterfall(''')],
        [K_SCOPED],
        SUITE,
    ),
    (
        "M11 瀑布挂到 tools/result 上",
        [("ToolRuntime.cs",
          '''                ToolEvents.PtcDispatchLog,
                [dispatch],''',
          '''                ToolEvents.Result,
                [dispatch],''')],
        [K_REPLACE, K_SCOPED, K_NOT_RESULT],
        SUITE,
    ),
    (
        "M12a 无主体也问服务",
        [("ToolRuntime.cs",
          '''        if (run.Execution.Agent is not { } agent)
        {
            return null;
        }''',
          '''        if (run.Execution.Agent is not { } agent)
        {
            agent = new object();
        }''')],
        [K_UNOWNED],
        SUITE,
    ),
    (
        "M12b 谁都不问工作目录",
        [("ToolRuntime.cs",
          '''        if (run.Execution.Agent is not { } agent)
        {
            return null;
        }

        var directories = _ctx.Get<IWorkingDirectorySeam>(WorkingDirectoryServiceName)
            ?? throw new InvalidOperationException(
                "dsh-tools: run_code with an Agent requires workingDirectory");

        return await directories.EnsureAsync(agent, signal).ConfigureAwait(false);''',
          '''        return await Task.FromResult<string?>(null).ConfigureAwait(false);''')],
        [K_NO_SERVICE, K_ENSURE],
        SUITE,
    ),
    (
        "M13 文案改一个词",
        [("ToolRuntime.cs",
          '''                "dsh-tools: run_code with an Agent requires workingDirectory");''',
          '''                "dsh-tools: run_code with an Agent requires a working directory");''')],
        [K_NO_SERVICE],
        SUITE,
    ),
    (
        "M14 ensure 收到的不是本次运行的信号",
        [("ToolRuntime.cs",
          '''        return await directories.EnsureAsync(agent, signal).ConfigureAwait(false);''',
          '''        return await directories.EnsureAsync(agent, run.Execution.Signal).ConfigureAwait(false);''')],
        [K_ENSURE],
        SUITE,
    ),
    (
        "M15 落盘的是重新投影的一份",
        [("ToolRuntime.cs",
          '''                () => Task.FromResult<object?>(dispatch.Content));''',
          '''                () => Task.FromResult<object?>(new List<ContentBlock>(dispatch.Content)));''')],
        [K_NO_LISTENER],
        SUITE,
    ),
    (
        "M16 门面改成 public",
        # ⚠️ 不能打那两个返回 `StagedStep` 的门面：把它们的 `internal` 改成 `public`
        # **编译不过**（CS0050，返回类型可访问性更低）——编译器自己就已经守住那一半。
        # 剩下四个的签名全是公开类型，靠人才守得住 ⇒ 判据与这条变异钉的是那一半。
        [("ToolRuntime.cs",
          '''    internal async Task<IReadOnlyList<ContentBlock>> ShapeDispatchLogAsync(PtcDispatchLog dispatch)''',
          '''    public async Task<IReadOnlyList<ContentBlock>> ShapeDispatchLogAsync(PtcDispatchLog dispatch)''')],
        [K_VISIBLE],
        ARCH,
    ),
    (
        # ⚠️ 只把 `StagedStep` 改 public **编译不过**（CS0051，构造与 Deconstruct 的参数类型
        # `ToolStage` 可访问性更低）⇒ 两个类型必须一起改。这条变异因此是"一次成对放宽"：
        # 它正是那种"看起来只动了一个词、其实松了整道边"的改动。
        "M17 形状类型改成 public",
        [("ToolStages.cs",
          '''internal enum ToolStage''',
          '''public enum ToolStage'''),
         ("ToolStages.cs",
          '''internal readonly record struct StagedStep(ToolStage Stage, ToolRunContext Run, ToolExecutionResult? Result = null);''',
          '''public readonly record struct StagedStep(ToolStage Stage, ToolRunContext Run, ToolExecutionResult? Result = null);''')],
        [K_SHAPE_VISIBLE],
        ARCH,
    ),
]


def target_of(filename):
    for source in SOURCES:
        if (source / filename).exists():
            return source
    raise SystemExit(f"missing file: {filename}")


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-stages-run.txt"
    with log.open("wb") as handle:
        try:
            code = subprocess.run(
                command,
                stdout=handle,
                stderr=subprocess.STDOUT,
                timeout=timeout,
                cwd=cwd,
                check=False,
            ).returncode
        except subprocess.TimeoutExpired:
            return 124, log.read_text(encoding="utf-8", errors="replace")
    return code, log.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for index, source in enumerate(SOURCES):
        bucket = PRISTINE / f"{index:02d}-{source.name}"
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for index, source in enumerate(SOURCES):
        for path in (PRISTINE / f"{index:02d}-{source.name}").iterdir():
            target = source / path.name
            shutil.copyfile(path, target)
            # 还原必须换 mtime：`shutil.copy2` 会保留旧时间戳，`.cs` 比 bin/ 还旧
            # ⇒ MSBuild 跳过编译 ⇒ "还原后仍红"（§228 踩过一次）。
            os.utime(target, None)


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
            return match
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected, suite in MUTATIONS:
        if suite.partition("#")[0] not in SUITES:
            print(f"{label}: UNKNOWN SUITE {suite}", flush=True)
            problems += 1
        for filename, old, _new in patches:
            try:
                target = target_of(filename) / filename
            except SystemExit as error:
                print(f"{label}: {error}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def baseline(suites):
    """选中的判据工程都要绿：任何一格红着，后面每一格的红都不可信。"""
    verdicts = {}
    for suite in sorted(suites):
        project, runner = SUITES[suite.partition("#")[0]]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            print(f"BASELINE BUILD FAILED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None

        found = None
        for attempt in (1, 2):
            code, out = run([str(runner), "-class", f"{runner.stem}.{suite.partition('#')[2]}"], timeout=180, cwd=REPO)
            found = summary(out)
            print(f"BASELINE {suite} (attempt {attempt}): "
                  f"{found.group(0) if found else '<no summary line>'}", flush=True)
            if code == 0 and found is not None:
                break
            found = None

        if found is None:
            print(f"BASELINE IS RED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None
        verdicts[suite] = found
    return verdicts


def run_all():
    for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    chosen = [entry for entry in MUTATIONS if not ONLY or entry[0].split()[0] in ONLY]
    suites = {entry[3] for entry in chosen}

    if baseline(suites) is None:
        return 4

    snapshot()
    total = sum(1 for bucket in PRISTINE.iterdir() for _ in bucket.iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    verdicts = []
    for label, patches, expected, suite in chosen:
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename) / filename
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        base, _, klass = suite.partition("#")
        project, runner = SUITES[base]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(runner), "-class", f"{runner.stem}.{klass}"], timeout=180, cwd=REPO)
        if code == 124:
            for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    after = baseline(suites)
    print(f"RESTORE: {'ok' if after else 'FAILED'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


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


if __name__ == "__main__":
    sys.exit(main())
