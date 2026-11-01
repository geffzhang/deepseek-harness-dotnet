"""§206 的变异测试（B3.9d：`session/session-checkpoint-policy`）。

模板与硬要求照 §205 那份（`mutate_timeoutpolicy.py`）：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑重建出来的那个 exe、输出走**文件重定向**、
末尾从 pristine 还原并重建。**基线绿了才拍快照。**

与上一片的两处差别：

1. **只有一个源目录**（`Dsh.Session.CheckpointPolicy`）。上一片那两条打在注册表上的
   变异（`FuseSignals` / `DispatchBodyAsync` 的 `finally`）在 §205 已经补掉了，
   这一片不欠注册表什么。
2. **`--check` 只查片段唯一性、不查类型。** 本片有两条变异踩到了可空性：
   把 `options.SessionId is null` 的守卫删掉之后，下面那句 `new SessionId(options.SessionId)`
   会直接 `CS8604`（警告即错误）⇒ T1 必须**同时**把那句改成 `!`，否则得到的是
   BUILD-FAILED 而不是红。

  T1   请求没有会话 id 时也去查一次（守卫删掉）
  T2   会话已经脱离时也照样包（`session is null` 那半删掉）
  T3   下游流在检查点**之前**就被拉完（"延迟"被改成"先全收进缓冲"）
  T4   检查点拒绝被吞掉（仍然构造下游流）
  T5   包裹层把 chunk 全吞了（只等不转发）
  T6   嵌套派发也做检查点（`parent` 那半删掉）
  T7   没有主体也做检查点（`agent is null` 那半删掉）
  T8   检查点之后不复查信号（取消落在门里也照样派发）
  T9   "未派发就取消"换成"已派发后取消"那个码
  T10  `exec.agent` 不是会话主体时静默放行（而不是抛）
  T11  步骤边界不等检查点
  T12  步骤边界不摊平内层（直接交回 `next()` 那个任务）

⚠️ **故意不写的一条**：**"监听器随 fiber 卸载"**（判据 11）。它要红的错法是
"注册到一个活得比 fiber 久的静态服务上"，而本仓的 `Context.On` **只**提供
fiber 作用域这一条路（`global:` 那个参数管的是上下文过滤，不是生命周期）。
于是这条判据没有可打的变异：记账时记"无变异可打"，不计覆盖。

⚠️ **第一轮的两处 GREEN，以及各自的处置**（写在这里，免得下一个人重犯）：

1. **"把 `next()` 提到 `await flush` 之前"是哑变异。** 它在第一轮是绿的，而且**在上游也会绿**：
   `next()` 只是取回一个生成器对象，函数体要到第一次 `next()`（这里是 `MoveNextAsync`）才跑。
   于是"构造"这个时刻在 JS 和 C# 里都不可观测，上游注释里那句 *delay construction of the
   downstream model stream* 实际约束的是**拉取**。改成"先 `await foreach` 收进缓冲、再检查点"
   之后 T3 才红——那才是"没有延迟"这个缺陷的真实形态。
2. **"检查点之后不复查信号"被另一道闸门兜底。** 注册表在 `DispatchBodyAsync` 开头就有
   `signal.IsAborted ⇒ AbortedBeforeDispatch`，删掉策略那一句，**结论与事件顺序都不变**。
   处置不是删判据也不是删代码（代码与上游 1:1），而是给判据补一条能分出两者的断言：
   内层包装器**一次都没被叫**。策略自己拦住时它不运行，注册表兜底时它已经运行过。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCES = [
    REPO / "src" / "Dsh.Session.CheckpointPolicy",
]

SUITES = {
    "checkpoint": (
        REPO / "test" / "Dsh.Session.CheckpointPolicy.Tests" / "Dsh.Session.CheckpointPolicy.Tests.csproj",
        REPO / "test" / "Dsh.Session.CheckpointPolicy.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.CheckpointPolicy.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-checkpoint-pristine"
LOCK = PRISTINE.parent / "mut-checkpoint.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名） ────────────────────────────────────────────────
K_REQUEST = "AwaitsTheLiveSessionCheckpointBeforeConstructingTheDownstreamModelStream"
K_CHUNKS = "PassesTheDownstreamChunksThroughUnchanged"
K_NO_SESSION = "DelegatesARequestWithoutALiveSessionWithoutCheckpointing"
K_DETACHED = "DelegatesAnAlreadyDetachedSessionIdWithoutCheckpointing"
K_MODEL_FAILS = "DoesNotDispatchTheAdapterWhenTheCheckpointRejects"
K_TOOL = "AwaitsTheCheckpointBeforeATopLevelToolBody"
K_CANCEL = "DoesNotDispatchWhenCancellationLandsDuringTheToolCheckpoint"
K_TOOL_FAILS = "TurnsARejectedCheckpointIntoAnErrorResultWithoutRunningTheToolBody"
K_NESTED = "ReusesTheOuterCheckpointForANestedToolDispatch"
K_PRESTEP = "CheckpointsDuringPreStepProcessing"
K_DISPOSAL = "RemovesItsWrappersWhenTheOwningFiberIsDisposed"
K_DECLARATION = "KeepsTheLoaderSafeDeclarationShape"
K_NO_AGENT = "ATopLevelCallWithoutAnAgentDelegatesWithoutCheckpointing"
K_NOT_SUBJECT = "TreatsANonSubjectAgentAsAProgrammingError"

CHECKPOINT = "checkpoint#CheckpointPolicyTests"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "T1 无会话 id 也去查",
        [("CheckpointPolicy.cs",
          '''        if (options.SessionId is null)
        {
            return next();
        }''',
          '''        _ = options.SessionId;'''),
         ("CheckpointPolicy.cs",
          '''        var session = _sessions.Get(new SessionId(options.SessionId));''',
          '''        var session = _sessions.Get(new SessionId(options.SessionId!));''')],
        # 红在异常（`SessionId(null)` 拒绝构造）而不是断言——这一格的失真形态就是"崩"。
        [K_NO_SESSION],
        CHECKPOINT,
    ),
    (
        "T2 脱离的会话也照样包",
        [("CheckpointPolicy.cs",
          '''        var session = _sessions.Get(new SessionId(options.SessionId));
        return session is null ? next() : AfterCheckpointAsync(session, next);''',
          '''        var session = _sessions.Get(new SessionId(options.SessionId));
        return AfterCheckpointAsync(session!, next);''')],
        [K_DETACHED],
        CHECKPOINT,
    ),
    (
        "T3 下游流提前拉完",
        [("CheckpointPolicy.cs",
          '''        await _sessions.FlushAsync(session).ConfigureAwait(false);

        var downstream = next() as IAsyncEnumerable<StreamChunk>
            ?? throw new InvalidOperationException(
                "session-checkpoint-policy: the llm/stream chain below the checkpoint produced no chunk stream");

        await foreach (var chunk in downstream.ConfigureAwait(false))
        {
            yield return chunk;
        }''',
          '''        var downstream = next() as IAsyncEnumerable<StreamChunk>
            ?? throw new InvalidOperationException(
                "session-checkpoint-policy: the llm/stream chain below the checkpoint produced no chunk stream");

        var buffered = new List<StreamChunk>();

        await foreach (var chunk in downstream.ConfigureAwait(false))
        {
            buffered.Add(chunk);
        }

        await _sessions.FlushAsync(session).ConfigureAwait(false);

        foreach (var chunk in buffered)
        {
            yield return chunk;
        }''')],
        [K_REQUEST, K_MODEL_FAILS],
        CHECKPOINT,
    ),
    (
        "T4 检查点拒绝被吞",
        [("CheckpointPolicy.cs",
          '''        await _sessions.FlushAsync(session).ConfigureAwait(false);

        var downstream''',
          '''        try
        {
            await _sessions.FlushAsync(session).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }

        var downstream''')],
        [K_MODEL_FAILS],
        CHECKPOINT,
    ),
    (
        "T5 chunk 全吞掉",
        [("CheckpointPolicy.cs",
          '''        await foreach (var chunk in downstream.ConfigureAwait(false))
        {
            yield return chunk;
        }''',
          '''        await foreach (var chunk in downstream.ConfigureAwait(false))
        {
            _ = chunk;
        }

        yield break;''')],
        [K_CHUNKS],
        CHECKPOINT,
    ),
    (
        "T6 嵌套派发也做检查点",
        [("CheckpointPolicy.cs",
          '''        if (execution.Agent is null || execution.Parent is not null)''',
          '''        if (execution.Agent is null)''')],
        [K_NESTED],
        CHECKPOINT,
    ),
    (
        "T7 没有主体也做检查点",
        [("CheckpointPolicy.cs",
          '''        if (execution.Agent is null || execution.Parent is not null)''',
          '''        if (execution.Parent is not null)''')],
        [K_NO_AGENT],
        CHECKPOINT,
    ),
    (
        "T8 检查点后不复查信号",
        [("CheckpointPolicy.cs",
          '''        return execution.Signal.IsAborted
            ? ToolOutcomes.AbortedBeforeDispatch()
            : await ToolOutcomes.SettleResultAsync(next()).ConfigureAwait(false);''',
          '''        return await ToolOutcomes.SettleResultAsync(next()).ConfigureAwait(false);''')],
        [K_CANCEL],
        CHECKPOINT,
    ),
    (
        "T9 取消码换成已派发那个",
        [("CheckpointPolicy.cs",
          '''            ? ToolOutcomes.AbortedBeforeDispatch()''',
          '''            ? ToolOutcomes.Aborted()''')],
        [K_CANCEL],
        CHECKPOINT,
    ),
    (
        "T10 不是主体时静默放行",
        [("CheckpointPolicy.cs",
          '''        if (execution.Agent is null || execution.Parent is not null)''',
          '''        if (execution.Agent is not Dsh.SystemPrompt.IPromptSubject || execution.Parent is not null)''')],
        [K_NOT_SUBJECT],
        CHECKPOINT,
    ),
    (
        "T11 步骤边界不等检查点",
        [("CheckpointPolicy.cs",
          '''        await _sessions.FlushAsync(payload.Agent.Session).ConfigureAwait(false);
        return await AgentEvents.SettleAsync<PreStepDecision>(next()).ConfigureAwait(false);''',
          '''        return await AgentEvents.SettleAsync<PreStepDecision>(next()).ConfigureAwait(false);''')],
        [K_PRESTEP],
        CHECKPOINT,
    ),
    (
        "T12 步骤边界不摊平内层",
        [("CheckpointPolicy.cs",
          '''    private async Task<PreStepDecision> FlushThenStepAsync(AgentPreStepPayload payload, Func<object?> next)
    {
        await _sessions.FlushAsync(payload.Agent.Session).ConfigureAwait(false);
        return await AgentEvents.SettleAsync<PreStepDecision>(next()).ConfigureAwait(false);
    }''',
          '''    private async Task<object?> FlushThenStepAsync(AgentPreStepPayload payload, Func<object?> next)
    {
        await _sessions.FlushAsync(payload.Agent.Session).ConfigureAwait(false);
        return next();
    }''')],
        [K_PRESTEP],
        CHECKPOINT,
    ),
    (
        # 收尾复查补的两条：判据 6 与判据 8（工具边界自己的"等"与"拒绝成结论"）
        # 在 13 条里一条变异都没打。它们与步骤、模型两处边界的变异体**不共用落点**——
        # 删掉的是工具派发那句 flush，不是 llm/stream 那句。
        "T13 工具边界不等检查点",
        [("CheckpointPolicy.cs",
          '''        await _sessions.FlushAsync(SessionOf(execution.Agent!)).ConfigureAwait(false);

        return execution.Signal.IsAborted''',
          '''        return execution.Signal.IsAborted''')],
        [K_TOOL],
        CHECKPOINT,
    ),
    (
        "T14 工具检查点拒绝被吞",
        [("CheckpointPolicy.cs",
          '''        await _sessions.FlushAsync(SessionOf(execution.Agent!)).ConfigureAwait(false);

        return execution.Signal.IsAborted''',
          '''        try
        {
            await _sessions.FlushAsync(SessionOf(execution.Agent!)).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }

        return execution.Signal.IsAborted''')],
        [K_TOOL_FAILS],
        CHECKPOINT,
    ),
    (
        "T15 声明里少一个服务依赖",
        [("CheckpointPolicy.cs",
          '''        [ToolRuntime.ServiceName] = null,
''',
          '''''')],
        [K_DECLARATION],
        CHECKPOINT,
    ),
]


def target_of(filename):
    for source in SOURCES:
        if (source / filename).exists():
            return source
    raise SystemExit(f"missing file: {filename}")


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-checkpoint-run.txt"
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
    for image in ("Dsh.Session.CheckpointPolicy.Tests.exe", "testhost.exe"):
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
            for image in ("Dsh.Session.CheckpointPolicy.Tests.exe", "testhost.exe"):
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
