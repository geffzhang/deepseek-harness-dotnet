"""§205 的变异测试（B3.9c：`guard/timeout-policy` ＋ 派发体的信号所有权）。

模板与硬要求照 §204 那份（`mutate_toolpipeline.py`）：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑重建出来的那个 exe、输出走**文件重定向**、
末尾从 pristine 还原并重建。**基线绿了才拍快照。**

与上一片的两处差别：

1. **两个源目录**。这个包装器的行为一半在它自己（`Dsh.Guard.TimeoutPolicy`）、
   一半在注册表（`Dsh.Tools` 的 `FuseSignals` 与 `DispatchBodyAsync` 的 `finally`）——
   §204 明确把这两句挂账到本片（"删掉融合、或删掉 finally 里的还原，本片一条都不红"）。
   于是 D1/D2 打的是 `Dsh.Tools`。
2. **两个判据工程**。`timeout` 跑新工程的 13 条，`tools` 只跑
   `ToolRuntimePipelineTests`（`Dsh.Tools.Tests` 另有一百多条与信号无关）。

  T1   没声明预算的工具也补一条默认死线（`?? 60_000`）
  T2   不换信号（`exec.signal` 上不去死线）
  T3   `finally` 里不还原调用方信号
  T4   回收超时原因时不带自己的码
  T5   无论死线响没响都替换结论
  T6   超时文案里的数字翻倍
  T7   替换结论的错误类名换掉
  T8   码常量的**值**换掉（判据自己引用常量，所以只有"契约"那条会红）
  T9   依赖表里去掉 `tools`
  T10  插件体不构造那个类（声明还在，什么都不挂）
  D1   注册表不融合调用方信号（只把包装器那条递下去）
  D2   派发体跑完不把包装器那条换回去

⚠️ **故意不写的一条**：**"监听器随 fiber 卸载"**（判据 10）。它要红的错法是
"注册到一个活得比 fiber 久的静态服务上"，而本仓的 `Context.On` **只**提供
fiber 作用域这一条路（`global:` 那个参数管的是上下文过滤，不是生命周期）。
于是这条判据没有可打的变异：记账时记"无变异可打"，不计覆盖。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCES = [
    REPO / "src" / "Dsh.Guard.TimeoutPolicy",
    REPO / "src" / "Dsh.Tools",
]

SUITES = {
    "timeout": (
        REPO / "test" / "Dsh.Guard.TimeoutPolicy.Tests" / "Dsh.Guard.TimeoutPolicy.Tests.csproj",
        REPO / "test" / "Dsh.Guard.TimeoutPolicy.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Guard.TimeoutPolicy.Tests.exe",
    ),
    "tools": (
        REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
        REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-timeout-pristine"
LOCK = PRISTINE.parent / "mut-timeout.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名） ────────────────────────────────────────────────
K_NO_BUDGET = "AToolWithNoDeclaredBudgetDelegatesUnchangedAndNeverTouchesTheSignal"
K_FAST = "ABudgetedToolThatReturnsFastKeepsItsOwnResult"
K_DERIVED = "ABudgetedToolReceivesADerivedSignalItsOwnDeadlineCanAbort"
K_RESTORE = "RestoresTheCallerSignalForPostExecuteAfterWrapping"
K_COOPERATIVE = "ReplacesACooperativeToolResultWithToolTimeoutWhenItsOwnDeadlineFires"
K_ABORT_THROW = "ReplacesAProviderOwnedAbortErrorWithToolTimeoutWhenTheSignalWasOurs"
K_CALLER_ABORT = "PreservesRegistryAbortedWhenTheCallerAbortsFirst"
K_TIMEOUT_FIRST = "PreservesToolTimeoutWhenTheDeadlineWinsBeforeALaterCallerAbort"
K_CONSTANT = "ExposesTheOwnedCodeConstant"
K_DISPOSAL = "RemovesItsExecuteListenerWhenThePluginFiberDisposes"
K_DECLARATION = "TheDeclarationCarriesItsNameAndItsToolsDependency"
K_BOOTS = "BootsOverTheRegistryDeclarationAndWrapsABudgetedTool"
K_OUTER = "KeepsTheRegistryOutcomeWhenAnOuterDeadlineFiredFirst"

# `tools` 那一侧：§204 挂账、本片新补的两条。
K_WRAPPER_OWNS = "AnAroundWrapperStillSeesItsOwnSignalOnTheExecutionAfterTheBodyRan"
K_FUSION = "ACallerAbortStillReachesTheBodyWhenTheWrapperSignalDoesNotCarryIt"

TIMEOUT = "timeout#TimeoutPolicyTests"
TOOLS = "tools#ToolRuntimePipelineTests"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "T1 无预算也造默认死线",
        [("TimeoutPolicy.cs",
          '''        var timeoutMs = _tools.Get(execution.Name, execution.Agent)?.TimeoutMs;''',
          '''        var timeoutMs = _tools.Get(execution.Name, execution.Agent)?.TimeoutMs ?? (int?)60_000;''')],
        [K_NO_BUDGET],
        TIMEOUT,
    ),
    (
        "T2 不换信号",
        [("TimeoutPolicy.cs",
          '''        var upstream = execution.Signal;
        execution.Signal = deadline.Signal;''',
          '''        var upstream = execution.Signal;''')],
        # 后两条也读"工具体看到的是哪条信号"：没有预算也会被换信号这件事，
        # 在 `Boots…` 与 `RemovesItsExecuteListener…` 里同样被判住了。
        [K_DERIVED, K_COOPERATIVE, K_ABORT_THROW, K_TIMEOUT_FIRST, K_BOOTS, K_DISPOSAL],
        TIMEOUT,
    ),
    (
        "T3 不还原调用方信号",
        [("TimeoutPolicy.cs",
          '''        finally
        {
            execution.Signal = upstream;
        }''',
          '''        finally
        {
            _ = upstream;
        }''')],
        [K_RESTORE],
        TIMEOUT,
    ),
    (
        "T4 回收原因不带码",
        [("TimeoutPolicy.cs",
          '''            return Timeouts.TimeoutOf(deadline.Signal, ToolTimeoutCode) is not null''',
          '''            return Timeouts.TimeoutOf(deadline.Signal) is not null''')],
        [K_OUTER],
        TIMEOUT,
    ),
    (
        "T5 总是替换结论",
        [("TimeoutPolicy.cs",
          '''            return Timeouts.TimeoutOf(deadline.Signal, ToolTimeoutCode) is not null
                ? ToolTimeoutResult(timeoutMs.Value)
                : result;''',
          '''            _ = result;
            return ToolTimeoutResult(timeoutMs.Value);''')],
        [K_FAST, K_CALLER_ABORT, K_BOOTS, K_OUTER],
        TIMEOUT,
    ),
    (
        "T6 文案数字翻倍",
        [("TimeoutPolicy.cs",
          '''            $"tool call timed out after {timeoutMs}ms",''',
          '''            $"tool call timed out after {timeoutMs * 2}ms",''')],
        [K_COOPERATIVE, K_ABORT_THROW, K_TIMEOUT_FIRST],
        TIMEOUT,
    ),
    (
        "T7 错误类名换掉",
        [("TimeoutPolicy.cs",
          '''            new ToolErrorInfo(TimeoutErrorName, ToolTimeoutCode));''',
          '''            new ToolErrorInfo("HarnessError", ToolTimeoutCode));''')],
        [K_COOPERATIVE, K_ABORT_THROW],
        TIMEOUT,
    ),
    (
        "T8 码常量的值换掉",
        [("TimeoutPolicy.cs",
          '''    public const string ToolTimeoutCode = "TOOL_TIMEOUT";''',
          '''    public const string ToolTimeoutCode = "TIMEOUT";''')],
        [K_CONSTANT],
        TIMEOUT,
    ),
    (
        "T9 依赖表去掉 tools",
        [("TimeoutPolicy.cs",
          '''        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [ToolRuntime.ServiceName] = null,
        });''',
          '''        new Dictionary<string, object?>(StringComparer.Ordinal));''')],
        [K_DECLARATION],
        TIMEOUT,
    ),
    (
        "T10 插件体不构造",
        [("TimeoutPolicy.cs",
          '''            _ = new TimeoutPolicy(ctx);
            return Effect.None.Instance;''',
          '''            return Effect.None.Instance;''')],
        [K_DISPOSAL, K_BOOTS],
        TIMEOUT,
    ),
    (
        "D1 注册表不融合调用方信号",
        [("ToolRuntime.cs",
          '''        var link = AbortSignal.Any(caller, wrapper);
        return (link.Signal, link.Dispose);''',
          '''        return (wrapper, static () => { });''')],
        [K_FUSION],
        TOOLS,
    ),
    (
        "D2 派发体不还原包装器信号",
        [("ToolRuntime.cs",
          '''            dispose();
            execution.Signal = wrapperSignal;''',
          '''            dispose();''')],
        [K_WRAPPER_OWNS],
        TOOLS,
    ),
]


def target_of(filename):
    for source in SOURCES:
        if (source / filename).exists():
            return source
    raise SystemExit(f"missing file: {filename}")


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-timeout-run.txt"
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
    for image in ("Dsh.Tools.Tests.exe", "Dsh.Guard.TimeoutPolicy.Tests.exe", "testhost.exe"):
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
            command += ["-class", f"{runner.stem}.{klass}"]
        code, out = run(command, timeout=180, cwd=REPO)
        if code == 124:
            for image in ("Dsh.Tools.Tests.exe", "Dsh.Guard.TimeoutPolicy.Tests.exe", "testhost.exe"):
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
