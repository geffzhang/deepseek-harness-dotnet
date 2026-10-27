namespace Dsh.Boot.Host.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Cordis;
using Dsh.Infra.Fakes;
using Dsh.Loader;

/// <summary>
/// 启动期间的告警收集器，以及它挂到的 <see cref="StartupError.Startup"/> 那一页
/// （上游 <c>describe('boot')</c> 里那三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这三条判的是同一件事的两侧：</b> 收集器在启动中**收得到**（失败的启动里
/// <c>Startup.Messages</c> 有那几句话），启动结束后**摘掉了**（<c>SinkCount</c> 少一）。
/// 只判一侧都不够——只判"少一"的话，一个从来不工作的收集器也会让计数少一；
/// 只判"收得到"的话，一直挂着的收集器会让程序跑三个小时还攒启动日志。
/// </para>
/// <para>
/// <b>顺序是契约。</b> <c>boot</c> 先拆树、再挂 <c>Startup</c>：拆树期间插件的异步清理
/// 还会写日志，先挂就等于把它们切在门外。上游为此专门有一条用例喂异步清理。
/// </para>
/// </remarks>
public sealed class BootDiagnosticsTests
{
    [Fact]
    public async Task StopsCollectingStartupDiagnosticsAfterASuccessfulBoot()
    {
        // 测试自己也挂一个收集器：这样"少一"才是**有意义的少一**
        //（若只剩 boot 的收集器，"从 1 变 0"与"把 sink 全清了"分不出来）。
        var seen = new List<LogEntry>();
        var before = 0;
        var files = await BootFixtures.FilesWith("[]\n");

        var ctx = await Boot.RunAsync(BootFixtures.Options(files: files, prepare: host =>
        {
            host.Logger.AddSink(new ListSink(seen));
            before = host.Logger.SinkCount;
            host.Logger.Log(LogLevel.Warning, "startup warning");
            return Task.CompletedTask;
        }));

        try
        {
            Assert.Equal(before - 1, ctx.Logger.SinkCount);

            ctx.Logger.Log(LogLevel.Warning, "warning after startup");

            // 测试自己那个还在收：boot 之后写的日志进得了它，证明摘掉的是 boot 那一个。
            Assert.Equal(
                ["startup warning", "warning after startup"],
                seen.Select(static entry => entry.Message));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task RetainsWarningsAndErrorsFromAsynchronousFailedStartupCleanup()
    {
        // `cleanup` 挂一个**异步**清理：清理时写告警、再抛错。这两句只有收集器还在时才留得下来。
        var plugins = new PluginTable().Register("cleanup", static (ctx, _) =>
        {
            ctx.Effect(() => new Effect.Disposer(async () =>
            {
                await Task.Yield();
                ctx.Logger.Log(LogLevel.Warning, "plugin cleanup warning");
                throw new InvalidOperationException("plugin cleanup error");
            }));

            return Effect.None.Instance;
        });

        // `webserver` 是必需 id 且解析不到 ⇒ 审计抛 `StartupError` ⇒ 走 catch 的拆树。
        var files = await BootFixtures.FilesWith(BootFixtures.Yaml(
            "- id: cleanup",
            "  name: cleanup",
            "- id: webserver",
            "  name: missing"));

        Context? root = null;
        var thrown = await Assert.ThrowsAsync<StartupError>(() => Boot.RunAsync(
            BootFixtures.Options(plugins, files, prepare: host =>
            {
                root = host;
                host.Effect(() => new Effect.Disposer(async () =>
                {
                    await Task.Yield();
                    host.Logger.Log(LogLevel.Warning, "root cleanup warning");
                }));
                return Task.CompletedTask;
            })));

        var args = thrown.Startup!.Messages.SelectMany(static message => message.Args).ToList();

        // 插件清理与宿主清理都在里面——少一侧就说明拆树的某一层没跑到收集器。
        Assert.Contains("plugin cleanup warning", args);
        Assert.Contains("root cleanup warning", args);
        Assert.Contains(args, static value =>
            value is Exception error && error.Message.Contains("plugin cleanup error", StringComparison.Ordinal));

        // 拒绝之后写的日志不再进这一页：`finally` 已经把收集器摘掉了。
        var count = thrown.Startup.Messages.Count;
        root!.Logger.Log(LogLevel.Warning, "after boot rejected");
        Assert.Equal(count, thrown.Startup.Messages.Count);

        // 两种形状各判一格：`Type` 是给诊断报告看的级别词，全写成 `warn` 会让"这里有个错误"
        // 在报告里读成一句提醒；`Args` 那条已在上面判过（错误是异常本身，不是它的消息）。
        Assert.Equal(
            "warn",
            Assert.Single(thrown.Startup.Messages, static message => message.Args.Contains("plugin cleanup warning")).Type);
        Assert.Equal(
            "error",
            Assert.Single(thrown.Startup.Messages, static message => message.Args.OfType<Exception>()
                .Any(error => error.Message.Contains("plugin cleanup error", StringComparison.Ordinal))).Type);
    }

    [Fact]
    public async Task IgnoresLevelsNobodyReadsBackFromAStartupReport()
    {
        // 上游的 exporter 声明 `levels: { default: 2 }`（警告及以上），但真正筛窄它的是
        // `export` 里那句 `if (type === 'warn' || type === 'error')`——信息级**会**进 export，
        // 只是不被记下。本仓直接在 sink 里筛。
        //
        // 判据必须拿一次**失败的**启动来读 `Messages`：成功的启动没有这一页。
        var files = await BootFixtures.FilesWith(BootFixtures.Yaml(
            "- id: webserver",
            "  name: missing"));

        var thrown = await Assert.ThrowsAsync<StartupError>(() => Boot.RunAsync(
            BootFixtures.Options(files: files, prepare: host =>
            {
                host.Logger.Log(LogLevel.Information, "startup information");
                host.Logger.Log(LogLevel.Debug, "startup detail");
                return Task.CompletedTask;
            })));

        Assert.DoesNotContain(
            thrown.Startup!.Messages,
            static message => message.Args.Contains("startup information") || message.Args.Contains("startup detail"));
    }

    [Fact]
    public async Task RetainsImportErrorsAndInactiveEntryMetadataAfterDisposingTheStartupTree()
    {
        var files = await BootFixtures.FilesWith(BootFixtures.Yaml(
            "- id: webserver",
            "  name: missing"));

        var thrown = await Assert.ThrowsAsync<StartupError>(() => Boot.RunAsync(
            BootFixtures.Options(files: files)));

        var entry = Assert.Single(thrown.Entries);
        Assert.Equal("webserver", entry.Id);
        Assert.Equal("missing", entry.Module);
        Assert.True(entry.Required);

        // 上游 `fiberState: undefined`：这一行**从来没有 fiber**（导入就失败了），
        // 不是"fiber 处于某个状态"。写成 4（Disposed）会把两件事混成一件。
        Assert.Null(entry.FiberState);
        Assert.Equal("failed to import", entry.Outcome.Phase);

        Assert.NotNull(thrown.Startup);
        Assert.Equal(BootFixtures.ConfigPath, thrown.Startup.ConfigurationPath);

        // 导入错误本身也要落在收集器里：诊断报告里没有它的话，用户只知道"没起来"。
        Assert.Contains(
            thrown.Startup.Messages,
            static message => message.Args.OfType<Exception>()
                .Any(error => error.Message.Contains("missing", StringComparison.Ordinal)));
    }

    /// <summary>把日志条目攒起来的去处。</summary>
    private sealed class ListSink(List<LogEntry> entries) : ILogSink
    {
        /// <inheritdoc />
        public void Write(LogEntry entry) => entries.Add(entry);
    }
}
