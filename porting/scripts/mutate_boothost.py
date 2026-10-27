"""§156/B4.21 的变异测试（`Dsh.Boot.Host/Boot.cs` ＋ `ActivationAudit.cs` ＋ `LoggerService.SinkCount`）。

沿用的硬要求（与 `mutate_proxysurface.py` 一致）：

  1. 先建 pristine 并**校验基线全绿**；
  2. 还原用整文件复制 ＋ `os.utime`（`copy2` 保留旧 mtime 会让 MSBuild 跳过编译）；
  3. 片段出现次数 ≠ 1 记 INVALID；
  4. `run_all()` 先 `rmtree` 再 `snapshot()`；
  5. 编译用 `--no-incremental`（§152 M7 的假绿）。

**这一轮的两次自伤都来自"被 SIGTERM 打断"，两条闸门是它们的对应物：**

  · **基线要先验、快照要后拍。** 原来的顺序是 `snapshot()` 再 `baseline()`。上一次跑被
    前台 SIGTERM 掐掉时，M7/M10/M21 三条变异留在工作树里；下一次跑进来就**先把这棵脏树
    快照成 pristine**，于是后面每一条"还原"都在还原一个已经变异过的文件——24 条里三条的
    前后件全错，而且它们会伪装成"这轮有 6 条判据变红"（看起来像回归）。顺序换过来之后，
    脏树会让基线直接红，整批在第一步就停。
  · **SIGTERM/SIGINT 要还原。** 前台被杀时 `finally` 不一定跑完。这里挂处理函数，
    保证退出前把工作树放回去（并且删锁）。

这一片跨**两个**测试工程（`Boot.Host.Tests` 与 `Loader.Tests`），所以每条变异自带
"该看哪个工程的汇总行"。跨工程的判据若不分开，`Loader` 那条投影身份判据就永远看不到。

各打一条通道：

  M1   `stage` 初值直接给"树装载失败"（宿主准备失败被报成配置错误）
  M2   `dshHomePath` 的服务名写错
  M3   提供的委托不拼 home（配置表达式会拿到裸段）
  M4   `finally` 不摘收集器（启动结束后还在攒日志）
  M5   catch 里不拆树（半成品泄漏，宿主 effect 不跑清理）
  M6   不挂 `Startup` 那一页
  M7   `Startup` 的配置路径写空（诊断里看不出是哪份配置）
  M8   `Deepest` 不特判聚合（只展开第一个成员）
  M9   `Deepest` 不沿 cause 链走（只用最外层那句）
  M10  `Render` 不看 StackTrace（有栈也不打）
  M11  `Wrap` 的 detail 取最深而不是最外层
  M12  提前返回改判局部变量（已拆的树照样去审计）
  M13  `RestartObserver` 把 `next()` 的结果透传出去（否决语义被改）
  M14  `RestartObserver` 把 `OnlyOnFaulted` 挑成 `OnlyOnRanToCompletion`（失败反而没人记）
  M15  `RestartObserver` 不调 `next()`（后半段瀑布被吞掉）
  M16  `StartupLogSink` 连信息级也收
  M17  `StartupLogSink` 的级别词恒 `warn`
  M18  `StartupLogSink` 把异常摊成消息（诊断里只剩一句话）
  M19  `Boot` 不设 `BaseUrl`（相对插件名按工作目录解析）
  M20  `provide` 挪到 `prepare` 之后（宿主看不见这个服务）
  M21  `SinkCount` 恒 0
  M22  `TreeAuditSource.For` 不缓存（投影身份丢失 ⇒ `bootstrapInclude` 恒假）
  M23  不把宿主插件源传给根 include（裸名回头按配置项目解析）

四条**没有列**，理由不是"删了太可惜"，是行为不可达：

  · `stage = 'plugin tree failed to load'` 那次**赋值本身**。本仓能到它的路径为零：
    配置读取发生在条目 fiber 里（失败进 `StartupError`）、准入拒收是**丢行**不是抛、
    `AwaitAsync` 吞异常。上游能到它是因为 `mountRootInclude` 里有同步 `import()`。
    实测删掉这一行没有任何判据会红 ⇒ 写了就是假绿。这一行留着（结构忠实上游），
    差异登记在 `C215`。
  · **`AggregateStack` 不展开成员**（原来的 M11，实测**跑绿**，而且绿得对）。
    `AggregateException.Message` 会把每个成员消息**括号追加**进来（BCL 行为，`C202` 记过），
    而展开段的第一句 `Render(aggregate)` 用的就是它——所以删掉成员展开之后，
    `first aggregate member` / `second aggregate member` 在用户看到的那句话里**一个不少**。
    展开段只在 `ActivationAggregateException`（覆盖了 `Message` 的那一支）身上才有内容增量，
    而 `Wrap` 这一片没有一条路径能收到它（实测：删掉后 31 条判据无一动）。
    代码留着（结构忠实上游，那一支将来会用上），变异删掉。
  · `await current.AwaitAsync()` 外面的"服务还在吗"守卫。要触发它，`include` 必须非 null
    而服务已经没了——本仓能造出这个状态的只有"`Prepare` 里拆树"，而那让 `MountAsync`
    直接返回 null。同样实测无判据。
  · **"先挂 `Startup` 再拆树"**（把 `catch` 里的两段调个个儿）。它原本是 M5，实测**跑绿**，
    而且这是对的：`StartupDiagnostic` 拿的是**同一个 `List` 实例**，先挂后挂最后都是同一份
    内容；上游 `<app-boot>/src/index.ts:1248` 的 `messages: startupLogs` 也是按引用挂的。
    所以那句话里的因果（"先挂就丢清理日志"）在两种语言里都不成立——它已被从代码注释里
    删掉，只剩"顺序照上游写"。真正把守"清理日志留得住"的是 `finally` 里那次 `removeLogSink()`
    （M4）。
  · 顺带一条**同族**的：把 `OnlyOnFaulted` 整个去掉（于是成功/取消也走续体）**不可观测**——
    此时续体在非 faulted 任务上取 `task.Exception`（null），`LoggerService.Error` 会
    `ThrowIfNull`，那异常死在一个没人观察的 `ContinueWith` 里；.NET 不因未观察的任务异常
    终止进程，日志也不多一条。所以 M15 挑的是**兄弟枚举成员**（`OnlyOnRanToCompletion`），
    那一个能红。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
HOST_SRC = REPO / "src" / "Dsh.Boot.Host"
LOADER_SRC = REPO / "src" / "Dsh.Loader"
CORDIS_SRC = REPO / "src" / "Dsh.Cordis"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-boothost-pristine")
LOCK = PRISTINE.parent / "mut-boothost.lock"

HOST_TESTS = str(REPO / "test" / "Dsh.Boot.Host.Tests" / "Dsh.Boot.Host.Tests.csproj")
LOADER_TESTS = str(REPO / "test" / "Dsh.Loader.Tests" / "Dsh.Loader.Tests.csproj")

BOOT = "Boot.cs"
AUDIT = "ActivationAudit.cs"
CONTEXT = "Context.cs"

# 当前正在跑哪一条（SIGTERM 的处理函数要把它印出来——不然只知道"被打断了"，
# 不知道树里现在留着哪一条变异）。
IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 stage 初值给树装载失败",
        BOOT,
        'var stage = HostPreparationFailed;',
        'var stage = PluginTreeFailedToLoad;',
        ["LabelsAHostPreparationFailureInsteadOfReportingItAsAStartupAudit"],
        HOST_TESTS,
    ),
    (
        "M2 dshHomePath 服务名写错",
        BOOT,
        'public const string DshHomePathService = "dshHomePath";',
        'public const string DshHomePathService = "homePath";',
        ["ProvidesTheDshHomePathUnderTheServiceNameTheConfigExpressionUses"],
        HOST_TESTS,
    ),
    (
        "M3 提供的委托不拼 home",
        BOOT,
        "ctx.Provide(DshHomePathService, (Func<string[], string>)HomePath.DshHomePath);",
        "ctx.Provide(DshHomePathService, (Func<string[], string>)(static segments => segments[0]));",
        ["ProvidesTheDshHomePathUnderTheServiceNameTheConfigExpressionUses"],
        HOST_TESTS,
    ),
    (
        "M4 finally 不摘收集器",
        BOOT,
        "            removeLogSink();",
        "            _ = removeLogSink;",
        ["StopsCollectingStartupDiagnosticsAfterASuccessfulBoot"],
        HOST_TESTS,
    ),
    (
        "M5 catch 里不拆树",
        BOOT,
        "            await ctx.Fiber.DisposeAsync().ConfigureAwait(false);\n\n"
        "            if (cause is StartupError startup)",
        "            if (cause is StartupError startup)",
        ["DisposesStartupAfterARequiredEntryFailure"],
        HOST_TESTS,
    ),
    (
        "M6 不挂 Startup 那一页",
        BOOT,
        "                startup.Startup = new StartupDiagnostic(options.AbsoluteConfigPath, startupLogs);",
        "                startup.Startup = null;",
        ["RetainsImportErrorsAndInactiveEntryMetadataAfterDisposingTheStartupTree"],
        HOST_TESTS,
    ),
    (
        "M7 Startup 的配置路径写空",
        BOOT,
        "                startup.Startup = new StartupDiagnostic(options.AbsoluteConfigPath, startupLogs);",
        '                startup.Startup = new StartupDiagnostic(string.Empty, startupLogs);',
        ["RetainsImportErrorsAndInactiveEntryMetadataAfterDisposingTheStartupTree"],
        HOST_TESTS,
    ),
    (
        "M8 Deepest 不特判聚合",
        BOOT,
        "        while (deepest is not AggregateException && deepest.InnerException is { } inner)",
        "        while (deepest.InnerException is { } inner)",
        ["ExpandsAStacklessAggregateAtTheDeepestCause"],
        HOST_TESTS,
    ),
    (
        "M9 Deepest 不沿 cause 链走",
        BOOT,
        "        while (deepest is not AggregateException && deepest.InnerException is { } inner)\n"
        "        {\n"
        "            deepest = inner;\n"
        "        }",
        "        _ = deepest;",
        ["FallsBackToTheDeepestCauseMessageWhenItsStackWasErased"],
        HOST_TESTS,
    ),
    (
        "M10 Render 不看 StackTrace",
        BOOT,
        '        error.StackTrace is { Length: > 0 } trace ? $"{error.Message}\\n{trace}" : error.Message;',
        "        error.Message;",
        ["KeepsTheDeepestCauseStackWhenItStillHasOne"],
        HOST_TESTS,
    ),
    (
        "M11 Wrap 的 detail 取最深",
        BOOT,
        '        return new Exception($"{binName}: {stage}: {cause.Message}{stack}", cause);',
        '        return new Exception($"{binName}: {stage}: {deepest.Message}{stack}", cause);',
        ["FallsBackToTheDeepestCauseMessageWhenItsStackWasErased"],
        HOST_TESTS,
    ),
    (
        "M12 提前返回改判局部变量",
        BOOT,
        "            if (ctx.GetService(Loader.ServiceName, strict: false) is not Loader live)\n"
        "            {\n"
        "                return ctx;\n"
        "            }",
        "            var live = loader;",
        ["ReturnsInsteadOfAssertingWhenTheLoaderServiceIsGone"],
        HOST_TESTS,
    ),
    (
        "M13 RestartObserver 透传 next 的结果",
        BOOT,
        "            return null;\n        };\n    }",
        "            return args[^1] is Func<object?> forward ? forward() : null;\n        };\n    }",
        ["LeavesTheWaterfallAlone"],
        HOST_TESTS,
    ),
    (
        "M14 RestartObserver 把 OnlyOnFaulted 挑成 OnlyOnRanToCompletion",
        BOOT,
        "                    TaskContinuationOptions.OnlyOnFaulted\n"
        "                        | TaskContinuationOptions.ExecuteSynchronously,",
        "                    TaskContinuationOptions.OnlyOnRanToCompletion\n"
        "                        | TaskContinuationOptions.ExecuteSynchronously,",
        ["ReportsAFaultedRestartThroughTheLogger"],
        HOST_TESTS,
    ),
    (
        "M15 RestartObserver 不调 next",
        BOOT,
        "            if (args[^1] is Func<object?> next && next() is Task restart)",
        "            if (args[^1] is Func<object?> next && next is not null && (object?)Task.CompletedTask is Task restart)",
        ["LeavesTheWaterfallAlone"],
        HOST_TESTS,
    ),
    (
        "M16 StartupLogSink 连信息级也收",
        BOOT,
        '            LogLevel.Error => "error",\n            _ => null,',
        '            LogLevel.Error => "error",\n            _ => "warn",',
        ["IgnoresLevelsNobodyReadsBackFromAStartupReport"],
        HOST_TESTS,
    ),
    (
        "M17 StartupLogSink 的级别词恒 warn",
        BOOT,
        '            LogLevel.Warning => "warn",\n            LogLevel.Error => "error",',
        '            LogLevel.Warning => "warn",\n            LogLevel.Error => "warn",',
        ["RetainsWarningsAndErrorsFromAsynchronousFailedStartupCleanup"],
        HOST_TESTS,
    ),
    (
        "M18 StartupLogSink 把异常摊成消息",
        BOOT,
        "                entry.Error is { } error ? [error] : [entry.Message],",
        "                [entry.Message],",
        ["RetainsWarningsAndErrorsFromAsynchronousFailedStartupCleanup"],
        HOST_TESTS,
    ),
    (
        "M19 Boot 不设 BaseUrl",
        BOOT,
        "            ctx.BaseUrl = RootInclude.BaseUrl(options.AbsoluteConfigPath);",
        "            _ = RootInclude.BaseUrl(options.AbsoluteConfigPath);",
        ["SetsTheBaseUrlToTheConfigDirectoryBeforeAnythingLoads"],
        HOST_TESTS,
    ),
    (
        "M20 provide 挪到 prepare 之后",
        BOOT,
        "            ctx.Provide(DshHomePathService, (Func<string[], string>)HomePath.DshHomePath);\n\n"
        "            ObserveRestarts(ctx);\n\n"
        "            var loader = new Loader(ctx, options.Plugins);\n\n"
        "            if (options.Prepare is not null)\n"
        "            {\n"
        "                await options.Prepare(ctx).ConfigureAwait(false);\n"
        "            }",
        "            ObserveRestarts(ctx);\n\n"
        "            var loader = new Loader(ctx, options.Plugins);\n\n"
        "            if (options.Prepare is not null)\n"
        "            {\n"
        "                await options.Prepare(ctx).ConfigureAwait(false);\n"
        "            }\n\n"
        "            ctx.Provide(DshHomePathService, (Func<string[], string>)HomePath.DshHomePath);",
        ["ProvidesTheDshHomePathUnderTheServiceNameTheConfigExpressionUses"],
        HOST_TESTS,
    ),
    (
        "M21 SinkCount 恒 0",
        CONTEXT,
        "    public int SinkCount => _sinks.Count;",
        "    public int SinkCount => _sinks.Count < 0 ? 1 : 0;",
        ["StopsCollectingStartupDiagnosticsAfterASuccessfulBoot"],
        HOST_TESTS,
    ),
    (
        "M22 TreeAuditSource.For 不缓存",
        AUDIT,
        "        if (!_projections.TryGetValue(entry, out var projection))\n"
        "        {\n"
        "            _projections[entry] = projection = new EntryAudit(entry);\n"
        "        }\n\n"
        "        return projection;",
        "        return new EntryAudit(entry);",
        ["GivesTheSameProjectionForTheSameEntryEveryTime"],
        LOADER_TESTS,
    ),
    (
        "M23 不把宿主插件源传给根 include",
        BOOT,
        "                    HostPlugins = options.HostPlugins,",
        "                    HostPlugins = null,",
        ["ResolvesBarePluginNamesFromTheHostWhenTheConfigProjectShadowsThem"],
        HOST_TESTS,
    ),
]


def run(cmd, timeout=None):
    """跑一条命令，超时后**先杀整棵树、再收尾读管道**。

    ⚠️ 两条都是被实测换来的：

    · `subprocess.run(capture_output=True, timeout=…)` 超时后只 kill 直接子进程，而 MSBuild
      的**孙节点**仍握着 stdout 管道，`subprocess.run` 内部那次收尾 `communicate()` 没有超时
      参数 ⇒ 永久阻塞（症状：日志十几分钟没有新行，进程还在）。§156 在 M6 上卡了 15 分钟。
    · 改成"输出落文件"也不行：`dotnet test` 在非控制台句柄下什么都不写，而且那一版整个进程
      被挂住——两次实测都是空的。所以仍然走管道，只是把顺序倒过来：
      **`taskkill /T` 杀整棵树 → 再 `communicate(timeout=30)`**，收尾这次有上限。
    """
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
        for image in ("Dsh.Boot.Host.Tests.exe", "Dsh.Loader.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        try:
            out, _ = proc.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            return 124, f"<timeout after {timeout}s; 管道仍未关闭>"
        return 124, (out or "") + f"\n<timeout after {timeout}s>"


def snapshot():
    for src in (HOST_SRC, LOADER_SRC, CORDIS_SRC):
        for path in src.glob("*.cs"):
            shutil.copy2(path, PRISTINE / f"{src.name}__{path.name}")


def restore():
    for src in (HOST_SRC, LOADER_SRC, CORDIS_SRC):
        for path in src.glob("*.cs"):
            saved = PRISTINE / f"{src.name}__{path.name}"
            if saved.exists():
                shutil.copyfile(saved, path)
                os.utime(path, None)


def still_mutated():
    """还原之后逐字节对比一遍：有没有哪条变异其实还留在工作树里。

    `restore()` 只在 `snapshot()` 拍过的文件上生效。快照漏了某个文件、
    或者该文件后来才被创建，那条变异就会一直留在树里——而它的症状是
    **下一轮看起来"多了几条红"**，不是"还原失败"。所以每轮结束后自己查一遍。
    """
    dirty = []
    for src in (HOST_SRC, LOADER_SRC, CORDIS_SRC):
        for path in src.glob("*.cs"):
            saved = PRISTINE / f"{src.name}__{path.name}"
            if saved.exists() and saved.read_bytes() != path.read_bytes():
                dirty.append(path.name)
    return dirty


def source_of(name):
    for src in (HOST_SRC, LOADER_SRC, CORDIS_SRC):
        candidate = src / name
        if candidate.exists():
            return candidate
    return None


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


def probe(project):
    # 编译也要有超时：`--no-incremental` 会重编整条依赖链，而 MSBuild 在文件锁上
    # 卡住时**不会**自己退出（§156 实测：整批在 35 分钟里一条都没推进）。
    code, out = run(["dotnet", "build", project, "--nologo", "--no-incremental"], timeout=420)
    if code == 124:
        return code, out
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", project, "--no-build", "--nologo"], timeout=300)


def baseline(project):
    code, out = run(["dotnet", "build", project, "--nologo"], timeout=420)
    if code != 0 or " error " in out:
        print(f"BASELINE BUILD FAILED for {project} -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return None

    # ⚠️ **"批量跑残缺汇总"这一族也会落到脚本里**（`Dsh.Loader.Tests` 是已知成员之一）：
    # 偶尔一次 `dotnet test` 会一行汇总都不给，单独重跑立刻正常。基线是**前置条件**不是判据，
    # 所以这里给它一次重跑的机会，并且把最后一屏打出来——不然只知道"没汇总"，
    # 不知道是编译挂了还是进程没起来。
    lines = []
    for attempt in ("第一次", "重跑"):
        _, out = run(["dotnet", "test", project, "--no-build", "--nologo"], timeout=300)
        lines = summaries(out)
        if any(line.startswith("已通过!") for line in lines):
            print(f"BASELINE {Path(project).stem}: {lines}", flush=True)
            return lines
        print(f"BASELINE {Path(project).stem}（{attempt}）没有汇总行", flush=True)
        print("\n".join(out.splitlines()[-12:]), flush=True)

    print("BASELINE MISSING A SUMMARY -- aborting", flush=True)
    return None


def selected():
    """`--only M1,M5` 只跑指定的几条；不带参数跑全部。

    分批跑是必须的：整批 24 条每条都要 `--no-incremental` 重编整条依赖链，
    一次跑完要半小时以上，而中途卡住时看不到已经跑到哪（输出被管道缓冲）。
    """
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

    # 前台 SIGTERM 不会让 `finally` 一定跑完（§156 实测：三条变异就那样留在了树里）。
    # 这里的处理函数是那件事的对应物——退出前把工作树放回去，并说清当前跑的是哪一条。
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
    for image in ("Dsh.Boot.Host.Tests.exe", "Dsh.Loader.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    # **先验基线，再拍快照。** 反过来的话，上一次被 SIGTERM 掐掉留下的变异会被这次
    # 快照吃成"原始状态"，整批的还原全错——而症状是"这轮多出几条红"，看起来像回归。
    for project in (HOST_TESTS, LOADER_TESTS):
        if baseline(project) is None:
            return 4

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    verdicts = []
    global IN_FLIGHT
    for label, name, old, new, expected, project in selected():
        IN_FLIGHT = label
        restore()
        target = source_of(name)
        if target is None:
            print(f"{label}: INVALID -- {name} not found", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = probe(project)
        if code == 124:
            print(f"{label}: TIMEOUT -- 到了 build/test 的上限", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        # **没有汇总行就不许判。** 这一条是被三条假绿换来的（§156 的 M11/M12/M13 第一轮
        # 全报 GREEN 且 `[]`）：编译失败但输出里没有 `" error "`（或测试进程根本没起来）时，
        # 原来的代码会拿**编译输出**去数失败用例，数出零个，于是"没跑起来"被记成"跑绿"。
        # 判据必须先是"它真的跑过"。
        sums = summaries(out)
        if not any(line.startswith("已通过!") or line.startswith("失败!") for line in sums):
            print(f"{label}: BROKEN -- 没有汇总行（编译失败，或测试进程没跑起来）", flush=True)
            for line in out.splitlines():
                if " error " in line or "error CS" in line:
                    print("    " + line.strip(), flush=True)
            verdicts.append((label, "BROKEN", []))
            continue

        hits = failed_tests(out)
        red = bool(hits) or any(line.startswith("失败!") for line in sums)
        missing = [name_ for name_ in expected if not any(name_ in hit for hit in hits)]
        state = "RED" if red and not missing else "GREEN"
        verdicts.append((label, state, hits))
        print(f"{label}: {state} -- {hits}", flush=True)

    IN_FLIGHT = ""
    restore()
    dirty = still_mutated()
    if dirty:
        print(f"\nRESTORE-MISMATCH: {dirty} -- 工作树里还留着变异，先查快照", flush=True)
        return 6

    print("\n==== 汇总 ====", flush=True)
    for label, state, hits in verdicts:
        print(f"  {state:<13} {label}", flush=True)
    reds = sum(1 for _, state, _ in verdicts if state == "RED")
    print(f"\n红 {reds} / 总 {len(verdicts)}", flush=True)
    return 0 if reds == len(verdicts) else 1


if __name__ == "__main__":
    sys.exit(main())
