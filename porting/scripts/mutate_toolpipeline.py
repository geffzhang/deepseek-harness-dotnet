"""§204 的变异测试（B3.9b：`tools` 的执行管线六段）。

模板与硬要求照 §203 那份（`mutate_toolruntime.py`）：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑重建出来的那个 exe、输出走**文件重定向**、
末尾从 pristine 还原并重建。**基线绿了才拍快照。**

这一片与上一片的差别只有一处：**判据全在 `ToolRuntimePipelineTests` 一个类里**，
于是 `suite` 用 `tools#ToolRuntimePipelineTests` 把范围收窄到那一个类——
整份跑也没问题，但收窄之后"红了"与"判住了"之间少一层猜。

  M1   守卫在 Allow 分支里被删掉（策略放行即等于全部放行）
  M2   `pre-execute` 的最内层从"放行"翻成"拒绝"
  M3   非无损参数不拒（TrySnapshot 的失败分支吞掉）
  M4   令牌每次读都新建（同一条管线的四段拿不到同一个令牌）
  M5   折叠调用也交给策略（`!collapsed` 那个短路翻成恒真）
  M6   取消结局恒选"派发前"（`BodyInvoked` 反过来读）
  M7   取消不替换已经成功的结论（派发段的取消分支删掉）
  M8   派发结论一律不进 `post-execute`（`NeedsPostExecute` 恒 false）
  M9   工具自己攒的上下文不合并进结论
  M10  拦截（block）不丢掉工具体攒的上下文
  M11  替换值被忽略（一律换成固定值，于是"非法值要被拒"那条不再成立）
  M12  无审批服务时默认放行（降级路径翻成 allow）
  M13  审批被拒的文案换掉（模型分不清"人说不"与"通道不存在"）
  M14  `tools/result` 的分发上下文传 null（作用域过滤整体失效）

⚠️ **故意不写的几条**：

① **"内容收尾（finalizeContent）恰好一次"没有判据**：本仓没有一条判据装一个
   `FinalizeContent` 回调（`DefineTool` 那条构造路径不暴露它）。删掉
   `FinishExecution` 里那一次调用，**一条都不会红** ⇒ 这是"本仓此刻不可观测"，
   记 GREEN，别算覆盖。等有工具真的声明它时再补。
② **"物化失败要有兜底"那两层 `try` 同理**：`Materialize` 在本仓几乎不会抛
   （结论是只读记录），构造不出那个失败面（`C310`）。
③ **`projectContent` 的"用一次就丢"**：只有裸注册才挂得上 `ProjectContent`，
   而本片判据都走 `DefineTool.Create`。删掉 `run.ProjectContent = null` 不红。
④ **`tools/execute` 包装器换信号、以及"融合回调用方那条"**：要一条判据装一个
   改造信号的包装器才能红，而那属于超时策略那一片（`guard/timeout-policy`）。
   删掉 `FuseSignals` 的融合、或删掉 `finally` 里的还原，本片一条都不红。
⑤ **"渲染器的异常归一成 `INVALID_TOOL_OUTPUT`"**：要一个会抛的渲染器，而
   `DefineTool.Create` 交进来的渲染器是判据自己写的。M11 打到的是"值被换掉"，
   不是"异常被归一"。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCES = [REPO / "src" / "Dsh.Tools"]

SUITES = {
    "tools": (
        REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
        REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-pipeline-pristine"
LOCK = PRISTINE.parent / "mut-pipeline.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名） ────────────────────────────────────────────────
K_SCOPED_PRE = "AnAgentScopedPreExecuteListenerGatesOnlyItsOwnAgentAndNeverSubjectLessCalls"
K_SCOPED_GUARD = "ScopedGuardsRunAfterPreExecuteAndUnwindDuplicateRegistrationsIndependently"
K_GLOBAL_GUARD = "GlobalGuardsComposeMonotonicallyWhenOneAbstainsAndALaterOneDenies"
K_LIVE_GUARD = "AGuardRegisteredByAnEarlierGuardIsLiveIterated"
K_DEFER_GUARD = "AScopedGuardThatReplacesTheLastGuardInItsGenerationIsDeferred"
K_TOKEN = "OneTokenAndOneMaterializedArgumentValueAreSharedAcrossThePipeline"
K_ARGS = "ArgumentsThatAreNotLosslessJsonFailBeforePolicyAndStillPublishOneScopedOutcome"
K_THROWN = "AThrownToolStillReachesPostExecuteAndTheFinalObserver"
K_BLOCK = "ABlockDecisionTurnsTheCallIntoAnErrorAndDropsTheToolsOwnContexts"
K_REPLACE = "AReplacedValueGoesThroughTheToolsOwnOutputContractAgain"
K_REPLACE_BAD = "AReplacedValueThatViolatesTheContractBecomesAnInvalidOutputFailure"
K_ASK_DEGRADE = "AnAskDecisionWithoutAnApprovalServiceDeniesWithTheDegradeReason"
K_ASK_MAP = "AnAskDecisionWithAnApprovalServiceMapsEachOutcomeToOneDecision"
K_CANCEL_BEFORE = "ACallCancelledBeforeDispatchSelectsAbortedBeforeDispatchAndSkipsPolicy"
K_CANCEL_AFTER = "ACallCancelledAfterTheBodyStartedReplacesTheSuccessButKeepsItsContexts"
K_WRAPPER = "AnAroundWrapperThatConcludesWithoutTheBodyStillYieldsTheCancellationOutcome"
K_BLOCK_OWN = "ABlockDecisionReplacesTheToolsOwnContextsWithItsOwn"
K_FAILURE_KEPT = "ACancelledCallKeepsTheToolsOwnFailureInsteadOfReplacingIt"
K_COLLAPSED = "ACollapsedModelDirectCallTerminatesBeforeThePolicyPipeline"

SUITE = "tools#ToolRuntimePipelineTests"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 守卫删掉",
        [("ToolRuntime.cs", """                    if (GuardReason(run.Execution) is { } reason)
                    {
                        return new ScheduledStep(
                            StepKind.PostResult,
                            run,
                            ToolOutcomes.Materialize(ToolOutcomes.Failure(reason)));
                    }

""", "")],
        [K_SCOPED_GUARD, K_GLOBAL_GUARD, K_LIVE_GUARD, K_DEFER_GUARD],
        SUITE,
    ),
    (
        "M2 最内层翻成拒绝",
        [("ToolRuntime.cs",
          "static () => Task.FromResult<object?>(PreToolDecisions.Allow)",
          "static () => Task.FromResult<object?>(PreToolDecisions.Deny(\"always denied\"))")],
        [K_SCOPED_PRE, K_TOKEN, K_THROWN, K_REPLACE, K_CANCEL_AFTER, K_WRAPPER],
        SUITE,
    ),
    (
        "M3 非无损参数不拒",
        [("ToolRuntime.cs",
          """            if (!JsonValues.TrySnapshot(input.Arguments, out detached))
            {
                throw new ArgumentException("tool execution arguments must be losslessly JSON-serializable");
            }""",
          """            if (!JsonValues.TrySnapshot(input.Arguments, out detached))
            {
                detached = input.Arguments;
            }""")],
        [K_ARGS],
        SUITE,
    ),
    (
        "M4 令牌每次新建",
        [("ToolDefinition.cs",
          "    public object Token { get; } = new();",
          "    public object Token => new();")],
        [K_TOKEN],
        SUITE,
    ),
    (
        "M5 折叠调用也交给策略",
        [("ToolRuntime.cs",
          """        if (!collapsed)
        {
            return new ScheduledStep(StepKind.Ready, run);
        }""",
          """        if (collapsed || !collapsed)
        {
            return new ScheduledStep(StepKind.Ready, run);
        }""")],
        [K_COLLAPSED],
        SUITE,
    ),
    (
        "M6 取消恒选派发前",
        [("ToolRuntime.cs",
          """        run.BodyInvoked
            ? ToolOutcomes.Aborted(ToolOutcomes.ContextsOf(prior))
            : ToolOutcomes.AbortedBeforeDispatch(ToolOutcomes.ContextsOf(prior));""",
          """        !run.BodyInvoked
            ? ToolOutcomes.Aborted(ToolOutcomes.ContextsOf(prior))
            : ToolOutcomes.AbortedBeforeDispatch(ToolOutcomes.ContextsOf(prior));""")],
        [K_WRAPPER],
        SUITE,
    ),
    (
        "M7 取消不替换成功结论",
        [("ToolRuntime.cs",
          """            return new DispatchOutcome(
                true,
                CallerCancelled(run) && !ToolOutcomes.IsError(withContexts)
                    ? CancellationResult(run, withContexts)
                    : withContexts);""",
          """            return new DispatchOutcome(
                true,
                withContexts);""")],
        [K_WRAPPER],
        SUITE,
    ),
    (
        "M8 派发结论不进 post-execute",
        [("ToolRuntime.cs",
          """            return new DispatchOutcome(
                true,""",
          """            return new DispatchOutcome(
                false,""")],
        [K_THROWN, K_BLOCK, K_BLOCK_OWN, K_REPLACE, K_REPLACE_BAD],
        SUITE,
    ),
    (
        "M9 工具上下文不合并",
        [("ToolRuntime.cs",
          """            var withContexts = run.DeferredContexts.Count == 0
                ? normalized
                : MarkCanonical(run, ToolOutcomes.WithContexts(normalized, MergeContexts(run.DeferredContexts, ToolOutcomes.ContextsOf(normalized))));""",
          """            var withContexts = normalized;""")],
        [K_REPLACE, K_CANCEL_AFTER],
        SUITE,
    ),
    (
        "M10 拦截把工具攒的上下文也带出来",
        [("ToolRuntime.cs",
          "                    AdditionalContexts: block.AdditionalContexts is { Count: > 0 } ? [.. block.AdditionalContexts] : null));",
          "                    AdditionalContexts: MergeContexts(run.DeferredContexts, block.AdditionalContexts)));")],
        [K_BLOCK_OWN],
        SUITE,
    ),
    (
        "M11 替换值被忽略",
        [("ToolRuntime.cs",
          "                var replaced = CreateSuccessResult(run, tool, accept.Value);",
          '                var replaced = CreateSuccessResult(run, tool, "replaced");')],
        [K_REPLACE_BAD],
        SUITE,
    ),
    (
        "M12 无审批服务时默认放行",
        [("ToolRuntime.cs",
          """            return (new PreToolDecision.Deny(
                ask.Reason ?? $"tool \\"{execution.Name}\\" requires approval (not yet supported)"), false);""",
          """            return (new PreToolDecision.Allow(), false);""")],
        [K_ASK_DEGRADE],
        SUITE,
    ),
    (
        "M13 审批被拒文案换掉",
        [("ToolRuntime.cs",
          """            ApprovalOutcome.Rejected => (new PreToolDecision.Deny($"the user rejected tool \\"{execution.Name}\\""), false),""",
          """            ApprovalOutcome.Rejected => (new PreToolDecision.Deny("approval denied"), false),""")],
        [K_ASK_MAP],
        SUITE,
    ),
    (
        "M14 结果通知不带过滤",
        [("ToolRuntime.cs",
          """        scoped.Events.EmitContained(
            scoped,""",
          """        scoped.Events.EmitContained(
            null,""")],
        [K_ARGS],
        SUITE,
    ),
    (
        "M15 取消连失败结论一起替换",
        [("ToolRuntime.cs",
          """                CallerCancelled(run) && !ToolOutcomes.IsError(withContexts)
                    ? CancellationResult(run, withContexts)""",
          """                CallerCancelled(run)
                    ? CancellationResult(run, withContexts)""")],
        [K_FAILURE_KEPT],
        SUITE,
    ),
]


def target_of(filename):
    for source in SOURCES:
        if (source / filename).exists():
            return source
    raise SystemExit(f"missing file: {filename}")


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-tools-run.txt"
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
            code, out = run([str(runner)], timeout=180, cwd=REPO)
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

        command = [str(runner)]
        if klass:
            command += ["-class", f"Dsh.Tools.Tests.{klass}"]
        code, out = run(command, timeout=180, cwd=REPO)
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
