"""§160/B4.22d 的变异测试（`Dsh.Cli/ProfileBoot.RunProfileAsync`）。

沿用的硬要求（理由见 `mutate_boothost.py` 与 `mutate_launchenv.py` 的头注）：先验基线再拍快照、
整文件复制 ＋ `os.utime`、片段次数 ≠ 1 记 INVALID、`--no-incremental` 构建 ＋ `--no-build` 跑、
**没有汇总行不许判**（BROKEN）、SIGTERM 先还原、单实例锁。

一条变异可以有多处替换（见 `pairs_of`）：M1 要**删一处、插一处**才叫"挪到后面"，
一处替换写不出"顺序变了"。

各打一条通道：

  M1  代理挪到 boot 之后才装（顺序即契约）
  M2  清理顺序反过来（先摘代理、后拆树）
  M3  单件清理失败被吞掉（不再抛它本身）
  M4  聚合只带清理那条（启动那条丢了）
  M5  聚合消息不钉（`AggregateException` 把内层消息括号追加进 `Message`）
  M6  SIGTERM 的退出码写成 130
  M7  SIGINT 的退出码写成 0
  M8  信号掐过之后照样提交就绪闩
  M9  loader 不在也提交就绪闩
  M10 profileContext 交给树的是**另造的**一份（不是同一个实例）
  M11 安装锚点不看应用自有 profile（优先级没了）
  M12 启动环境快照换成空的
  M13 命令行参数换成空的
  M14 遥测开关看所有层（项目目录的 `.env` 也算）
  M15 诊断行不带 `dsh: ` 前缀
  M16 bundle 名倒序进上下文
  M17 快照视图读不到值（真实现退回"直连"）

⚠️ 两条**不写**，都是"条件在本仓造不出来"，不是"判据没判住"：

  · **就绪闩的第二个条件 `ctx.Fiber.State == FiberState.Active`**：拆根 fiber 会连带摘掉它提供的
    服务，于是"fiber 不是 Active 但 loader 还在"这个状态在测试里根本不存在——删掉这个条件后
    三条用例全绿，而那不是判据的错（原委见 `RunProfileTests` 的类 remarks 与 §160）。
  · **`signalShutdown.Cancel()` 与 `shutdown.Interrupt()` 的先后**：两个动作之后都能观察到
    "已取消"与"请求过退出"，中间的窗口没有观测量。顺序照上游写，不当判据。

⚠️ **M8 第一次跑是绿的，原因是判据被另一道闸门兜住了**：那条用例当时没有提供 `loader`，
于是"没提交"是因为第三个条件不成立，跟信号一点关系没有——删掉信号那一半照样绿。
修法不是改变异，是改夹具（`ctx.Provide(Loader.ServiceName, …)`）：**三个条件同时成立的夹具
才判得住其中任何一个**。这也是"跑绿先问是哪种绿"的实例（§160 第四节）。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Cli"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-runprofile-pristine")
LOCK = PRISTINE.parent / "mut-runprofile.lock"

TESTS = str(REPO / "test" / "Dsh.Cli.Tests" / "Dsh.Cli.Tests.csproj")

MAIN = "RunProfile.cs"

PROXY_INSTALL = (
    '        var disposeProxy = installProxy(\n'
    '            new SnapshotProxyEnvironment(options.Environment),\n'
    '            message => diagnostics.Write($"{BinName}: {message}\\n"));'
)

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 代理挪到 boot 之后",
        (
            PROXY_INSTALL + "\n",
            "            app = ctx;\n",
        ),
        (
            "        IDisposable disposeProxy = null!;\n",
            "            disposeProxy = installProxy(\n"
            "                new SnapshotProxyEnvironment(options.Environment),\n"
            '                message => diagnostics.Write($"{BinName}: {message}\\n"));\n'
            "            app = ctx;\n",
        ),
        ["InstallsTheProxyBeforeTheTreeIsComposed"],
    ),
    (
        "M2 清理顺序反过来",
        "                () => app is null ? Task.CompletedTask : app.Fiber.DisposeAsync(),\n"
        "                () => { disposeProxy.Dispose(); return Task.CompletedTask; },",
        "                () => { disposeProxy.Dispose(); return Task.CompletedTask; },\n"
        "                () => app is null ? Task.CompletedTask : app.Fiber.DisposeAsync(),",
        ["ReleasesTheTreeBeforeTheProxy"],
    ),
    (
        "M3 单件清理失败被吞",
        "            if (failures.Count == 1)",
        "            if (failures.Count == 2)",
        ["AggregatesBothTheStartupAndTheCleanupFailure"],
    ),
    (
        "M4 聚合只带清理那条",
        (
            "                throw new ProfileAggregateException(StartupAndCleanupFailureLabel, error, cleanupError);",
            "            try\n"
            "            {\n"
            "                await DisposeAsync().ConfigureAwait(false);\n"
            "            }\n"
            "            catch (Exception cleanupError)",
        ),
        (
            "                throw new ProfileAggregateException(StartupAndCleanupFailureLabel, [cleanupError]);",
            # 启动那条从聚合里丢掉之后 `error` 就没人读了 ⇒ CS0168（本仓警告即错误）。
            # 补一句 discarding 让它仍被"用到"，变异才编译得出来——但这条变异**不许**
            # 因此变得无害：`error` 只是被丢弃，聚合里确实少了它。
            "            _ = error;\n"
            "            try\n"
            "            {\n"
            "                await DisposeAsync().ConfigureAwait(false);\n"
            "            }\n"
            "            catch (Exception cleanupError)",
        ),
        ["AggregatesBothTheStartupAndTheCleanupFailure"],
    ),
    (
        "M5 聚合消息不钉",
        "    public override string Message => _message;",
        '    public override string Message => _message is null ? "" : base.Message;',
        ["AggregatesBothTheStartupAndTheCleanupFailure"],
    ),
    (
        "M6 SIGTERM 码写成 130",
        "_ = seams.Signals.Register(PosixSignal.SIGTERM, () => Interrupt(0));",
        "_ = seams.Signals.Register(PosixSignal.SIGTERM, () => Interrupt(130));",
        ["DoesNotCommitWhenASignalArrivesDuringStartup"],
    ),
    (
        "M7 SIGINT 码写成 0",
        "_ = seams.Signals.Register(PosixSignal.SIGINT, () => Interrupt(130));",
        "_ = seams.Signals.Register(PosixSignal.SIGINT, () => Interrupt(0));",
        ["DoesNotCommitWhenASignalArrivesDuringStartup"],
    ),
    (
        "M8 信号掐过照样提交",
        "            if (!signalShutdown.IsCancellationRequested\n"
        "                && ctx.Fiber.State == FiberState.Active",
        "            if (ctx.Fiber.State == FiberState.Active",
        ["DoesNotCommitWhenASignalArrivesDuringStartup"],
    ),
    (
        "M9 loader 不在也提交",
        "                && ctx.GetService(Loader.ServiceName, strict: false) is not null)",
        "                && ctx.GetService(Loader.ServiceName, strict: false) is null)",
        [
            "DoesNotCommitWhenTheTreeHasNoLoader",
            "CommitsReadinessAfterABootThatLeftALoaderBehind",
        ],
    ),
    (
        "M10 上下文交给树的是另造的一份",
        "                    hostCtx.Provide(ProfileContextService, profileContext);",
        "                    hostCtx.Provide(ProfileContextService, profileContext with { InstallAnchor = options.InstallAnchor });",
        ["TakesTheInstallAnchorFromTheApplicationOwnedProfile"],
    ),
    (
        "M11 安装锚点不看应用自有 profile",
        "                InstallAnchor = options.ResolvedProfile?.InstallAnchor ?? options.InstallAnchor,",
        "                InstallAnchor = options.InstallAnchor,",
        ["TakesTheInstallAnchorFromTheApplicationOwnedProfile"],
    ),
    (
        "M12 启动环境快照换成空的",
        "                    hostCtx.Provide(LaunchEnvironment.ServiceKey, options.Environment);",
        "                    hostCtx.Provide(LaunchEnvironment.ServiceKey, LaunchEnvironmentSnapshot.Create([]));",
        ["ProvidesTheProfileContextTheSnapshotAndTheCmdlineBeforeTheTreeMounts"],
    ),
    (
        "M13 命令行参数换成空的",
        "                        options.Args,\n"
        "                        code => { _ = shutdown.ShutdownAsync(code); },",
        "                        [],\n"
        "                        code => { _ = shutdown.ShutdownAsync(code); },",
        ["ProvidesTheProfileContextTheSnapshotAndTheCmdlineBeforeTheTreeMounts"],
    ),
    (
        "M14 遥测开关看所有层",
        '                    .GetFrom("DSH_TELEMETRY_DISABLED", [LaunchEnvironmentSource.Process])?.Value,',
        '                    .GetFrom("DSH_TELEMETRY_DISABLED",\n'
        "                        [LaunchEnvironmentSource.Process, LaunchEnvironmentSource.ProjectEnv, LaunchEnvironmentSource.UserEnv])?.Value,",
        ["ReadsTheTelemetrySwitchFromTheProcessLayerOnly"],
    ),
    (
        "M15 诊断行不带前缀",
        '            message => diagnostics.Write($"{BinName}: {message}\\n"));',
        '            message => diagnostics.Write($"{message}\\n"));',
        ["PrefixesEveryProxyDiagnosticWithTheBinName"],
    ),
    (
        "M16 bundle 名倒序进上下文",
        "            foreach (var layer in composed.Profile.Layers) startedBundles.Add(layer.PackageName);",
        "            foreach (var layer in composed.Profile.Layers) startedBundles.Insert(0, layer.PackageName);",
        ["CarriesTheStartedBundleOrderIntoTheProfileContext"],
    ),
    (
        "M17 快照视图读不到值（代理退回直连）",
        "        public string? Get(string name) => snapshot.Get(name)?.Value;",
        "        public string? Get(string name) => name.Length < 0 ? snapshot.Get(name)?.Value : null;",
        ["UsesTheLaunchSnapshotAsTheSingleSourceForTheProcessProxy"],
    ),
]


def run(cmd, timeout=None):
    proc = subprocess.Popen(
        cmd,
        cwd=str(REPO),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
    )

    try:
        out, _ = proc.communicate(timeout=timeout)
        return proc.returncode, out or ""
    except subprocess.TimeoutExpired:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True)
        # ⚠️ xunit v3 的测试工程**本身就是可执行文件**（`Dsh.Cli.Tests.exe`），
        # 只杀 testhost 会留下锁着 `Dsh.Cli.dll` 的进程 ⇒ 下一轮构建报 MSB3027。
        for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        try:
            out, _ = proc.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            return 124, f"<timeout after {timeout}s; 管道仍未关闭>"
        return 124, (out or "") + f"\n<timeout after {timeout}s>"


def pairs_of(old, new):
    olds = old if isinstance(old, tuple) else (old,)
    news = new if isinstance(new, tuple) else (new,)
    if len(olds) != len(news):
        raise SystemExit("mutation has mismatched edit counts")
    return list(zip(olds, news))


def snapshot():
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists():
            shutil.copyfile(saved, path)
            # `copyfile` 不碰 mtime ⇒ 必须显式 utime，否则增量编译会跳过这次还原。
            os.utime(path, None)


def still_mutated():
    dirty = []
    for path in SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists() and saved.read_bytes() != path.read_bytes():
            dirty.append(path.name)
    return dirty


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summaries(output):
    return [
        line.strip()
        for line in output.splitlines()
        if line.startswith("已通过!") or line.startswith("失败!")
    ]


def probe():
    # 编译与测试**分开两句**：合成一句 `dotnet test` 时增量的 mtime 会挤在同一秒里，
    # 于是"变异没被编进去"而用例全绿（§159 第六节）。
    code, out = run(["dotnet", "build", TESTS, "--nologo", "--no-incremental"], timeout=900)
    if code == 124:
        return code, out
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", TESTS, "--no-build", "--nologo"], timeout=300)


def baseline():
    code, out = run(["dotnet", "build", TESTS, "--nologo"], timeout=600)
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return None

    for attempt in ("第一次", "重跑"):
        _, out = run(["dotnet", "test", TESTS, "--no-build", "--nologo"], timeout=300)
        lines = summaries(out)
        if any(line.startswith("已通过!") for line in lines):
            print(f"BASELINE: {lines}", flush=True)
            return lines
        print(f"BASELINE（{attempt}）没有汇总行", flush=True)
        print("\n".join(out.splitlines()[-12:]), flush=True)

    print("BASELINE MISSING A SUMMARY -- aborting", flush=True)
    return None


def selected():
    for index, arg in enumerate(sys.argv):
        if arg == "--only" and index + 1 < len(sys.argv):
            wanted = {item.strip() for item in sys.argv[index + 1].split(",") if item.strip()}
            return [row for row in MUTATIONS if row[0].split()[0] in wanted]
    return MUTATIONS


def main():
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)

    def bail(signum, _frame):
        if PRISTINE.exists():
            restore()
        LOCK.unlink(missing_ok=True)
        print(f"\nSIGNAL {signum}: 已还原工作树（在跑 {IN_FLIGHT or '（未开始）'}）", flush=True)
        sys.exit(128 + signum)

    signal.signal(signal.SIGTERM, bail)
    signal.signal(signal.SIGINT, bail)

    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    if baseline() is None:
        return 4

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    verdicts = []
    global IN_FLIGHT
    for label, old, new, expected in selected():
        IN_FLIGHT = label
        restore()
        target = SRC / MAIN
        if not target.exists():
            print(f"{label}: INVALID -- {MAIN} not found", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        text = target.read_text(encoding="utf-8")
        edits = pairs_of(old, new)
        counts = [text.count(one_old) for one_old, _ in edits]
        if any(count != 1 for count in counts):
            print(f"{label}: INVALID -- fragment occurs {counts} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        mutated = text
        for one_old, one_new in edits:
            mutated = mutated.replace(one_old, one_new, 1)
        target.write_text(mutated, encoding="utf-8")

        code, out = probe()
        if code == 124:
            print(f"{label}: TIMEOUT -- 到了 build/test 的上限", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        sums = summaries(out)
        if not any(line.startswith("已通过!") or line.startswith("失败!") for line in sums):
            print(f"{label}: BROKEN -- 没有汇总行（编译失败，或测试进程没跑起来）", flush=True)
            for line in out.splitlines():
                if " error " in line or "error CS" in line:
                    print("    " + line.strip(), flush=True)
            verdicts.append((label, "BROKEN", []))
            continue

        failures = failed_tests(out)
        if failures:
            landed = [name for name in expected if any(name in red for red in failures)]
            print(f"{label}: RED -- {failures} | expected-hit={landed}", flush=True)
            verdicts.append((label, "RED", landed))
        else:
            print(f"{label}: GREEN -- 判据没判住（期望它红的是 {expected}）", flush=True)
            verdicts.append((label, "GREEN", []))

    restore()
    dirty = still_mutated()
    if dirty:
        print(f"\nSTILL MUTATED: {dirty}", flush=True)

    print("\n=== 汇总 ===", flush=True)
    for label, verdict, landed in verdicts:
        print(f"{verdict:8} {label} -> {landed}", flush=True)

    counts = {}
    for _, verdict, _ in verdicts:
        counts[verdict] = counts.get(verdict, 0) + 1
    print(f"\n{counts}", flush=True)
    return 0 if counts.get("RED", 0) == len(verdicts) and not dirty else 1


if __name__ == "__main__":
    sys.exit(main())
