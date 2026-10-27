namespace Dsh.Boot.Host.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Cordis;
using Dsh.Loader;
using Dsh.Schema;

/// <summary>
/// 树真的装起来了吗、失败了之后元数据对不对（上游 <c>describe('boot')</c> 里剩下的那几条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组用的是假插件源，不是真模块加载。</b> 上游每条都要往临时目录写一个 <c>.mjs</c>
/// 再让 Node 去 import；本仓的插件就是委托，六种失败形态（解析不到 / 校验不过 / 禁用表达式 /
/// 同步抛 / 异步抛 / 缺依赖）都能在表里造出来，判据落在**同一条失败路径**上。
/// 这不是"简化"，是两种语言里"一个插件"的最小表示不同。
/// </para>
/// <para>
/// <b>两种形态换了形状（<c>C047</c>）。</b> 上游的 <c>config expression</c> 与
/// <c>invalid-config</c> 两条靠"<c>!!js</c> 求值抛错"造失败；本仓不求值表达式，
/// 于是"配置里的表达式"不会失败（值原样保留）。前者**搬不过来**（会变成一次成功启动，
/// 判据就成了假的），后者的位置由"schema 校验失败"替代——那在本仓是真路径。
/// </para>
/// </remarks>
public sealed class BootTreeTests
{
    [Fact]
    public async Task BootsALeafConfigThroughTheRealLoaderAndSettlesTheTree()
    {
        var files = await BootFixtures.FilesWith(BootFixtures.Yaml(
            "- id: noop",
            "  name: noop"));

        var ctx = await Boot.RunAsync(BootFixtures.Options(BootFixtures.NoopTable(), files));

        try
        {
            var loader = Assert.IsType<Loader>(ctx.GetService(Loader.ServiceName, strict: false));

            // 判"那一条真的挂上去了"：名字对、**fiber 在**（fiber 缺席说明导入或激活没走到）。
            Assert.Contains(
                loader.Entries(),
                entry => entry.Options.Name == "noop" && entry.Fiber is not null);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task KeepsSuccessfulEntriesAndWarnsAboutEveryOptionalFailureShape()
    {
        // 六个可选条目 + 一个必成功的 `good`。数字是判据的一部分：
        // 少算一种失败形态，"6 entries did not activate" 立刻对不上。
        var config = BootFixtures.Yaml(
            "- id: good",
            "  name: good",
            "- id: import-failure",
            "  name: missing",
            "- id: schema-failure",
            "  name: schema-failure",
            "- id: disabled-failure",
            "  name: noop",
            "  disabled: !!js \"JSON.parse('invalid')\"",
            "- id: sync-failure",
            "  name: sync-failure",
            "- id: async-failure",
            "  name: async-failure",
            "- id: waiting",
            "  name: waiting");

        var plugins = new PluginTable()
            .Register("good", static (ctx, _) =>
            {
                ctx.Provide("goodStarted", true);
                return Effect.None.Instance;
            })
            .Register("noop", static (_, _) => Effect.None.Instance)
            .Register("schema-failure", new Plugin(
                static (_, _) => Effect.None.Instance,
                "schema-failure",
                config: new FailingSchema("schema failure")))
            .Register("sync-failure", static (_, _) => throw new InvalidOperationException("sync apply failure"))
            .Register("async-failure", static (_, _) => new Effect.Deferred(FailLater()))
            .Register(
                "waiting",
                static (_, _) => Effect.None.Instance,
                inject: new Dictionary<string, object?>(StringComparer.Ordinal) { ["neverProvided"] = null });

        var files = await BootFixtures.FilesWith(config);
        var warn = new List<string>();

        var ctx = await Boot.RunAsync(BootFixtures.Options(plugins, files, warn: warn.Add));

        try
        {
            Assert.Equal(true, ctx.GetService("goodStarted", strict: false));

            var loader = Assert.IsType<Loader>(ctx.GetService(Loader.ServiceName, strict: false));
            var entries = loader.Entries().ToList();

            Assert.NotNull(entries.Single(entry => entry.Options.Id == "good").Fiber);
            Assert.Null(entries.Single(entry => entry.Options.Id == "import-failure").Fiber);
            Assert.Null(entries.Single(entry => entry.Options.Id == "disabled-failure").Fiber);

            // 这三种"起来了但没激活"：fiber 在，状态是 Failed(3)。
            foreach (var id in new[] { "schema-failure", "sync-failure", "async-failure" })
            {
                Assert.Equal(
                    (int)FiberState.Failed,
                    (int)entries.Single(entry => entry.Options.Id == id).Fiber!.State);
            }

            // `waiting` 一个服务都没等到，仍是 Pending(0)。
            Assert.Equal(
                (int)FiberState.Pending,
                (int)entries.Single(entry => entry.Options.Id == "waiting").Fiber!.State);

            var text = string.Concat(warn);
            Assert.Contains("dsh: warning: 6 entries did not activate", text, StringComparison.Ordinal);
            Assert.Contains("import-failure (missing): failed to import", text, StringComparison.Ordinal);
            Assert.Contains("schema failure", text, StringComparison.Ordinal);
            Assert.Contains("disabled expression failed", text, StringComparison.Ordinal);
            Assert.Contains("sync apply failure", text, StringComparison.Ordinal);
            Assert.Contains("async apply failure", text, StringComparison.Ordinal);
            Assert.Contains("waiting for service: neverProvided", text, StringComparison.Ordinal);

            // 只告警、不改写：可选失败**不许**让配置被回写成"已禁用"。
            Assert.Equal(config, await files.ReadAllTextAsync(BootFixtures.ConfigPath));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposesSuccessfulEntriesAndRejectsWhenARequiredEntryFails()
    {
        // 一个成功的兄弟 + 一个必需失败：兄弟的清理必须跑到（否则"起来一半"的东西会泄漏），
        // 而整体必须拒绝。
        var disposed = false;
        var plugins = new PluginTable()
            .Register("good", (_, _) =>
            {
                disposed = true;
                return new Effect.Disposer(static () => ValueTask.CompletedTask);
            })
            .Register("required-failure", static (_, _) =>
                throw new InvalidOperationException("required apply failure"));

        var files = await BootFixtures.FilesWith(BootFixtures.Yaml(
            "- id: good",
            "  name: good",
            "- id: webserver",
            "  name: required-failure"));

        var thrown = await Assert.ThrowsAsync<StartupError>(() => Boot.RunAsync(
            BootFixtures.Options(plugins, files)));

        Assert.Contains("startup failed: 1 required plugin did not activate", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("webserver (required)", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("required apply failure", thrown.Message, StringComparison.Ordinal);

        // `disposed` 在 apply 里就置真了，所以它单独证明不了清理跑过——
        // 真正的判据是下面这条：清理条目真的被调用了。
        Assert.True(disposed);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("schema")]
    [InlineData("disabled")]
    [InlineData("sync")]
    [InlineData("async")]
    [InlineData("dependency")]
    public async Task DisposesStartupAfterARequiredEntryFailure(string kind)
    {
        // 无论哪一步失败，**已经挂上的宿主 effect 都必须被清掉**。
        // 不判具体错误消息：那是 `KeepsSuccessfulEntriesAndWarnsAboutEveryOptionalFailureShape`
        // 与 `StartupAuditTests` 的面，这里只判"拆了没有"。
        var disposed = false;
        var plugins = new PluginTable().Register("noop", static (_, _) => Effect.None.Instance);

        // 每一行声明要加载的插件名，以及"这一种失败形态该怎么造"。
        // `disabled` 与 `missing` 不注册插件——前者在解析前就被禁用表达式拒掉，后者本就解析不到。
        var (module, expression) = kind switch
        {
            "missing" => ("missing", string.Empty),
            "disabled" => ("noop", "  disabled: !!js \"JSON.parse('invalid')\"\n"),
            "schema" => ("webserver", string.Empty),
            "sync" => ("webserver", string.Empty),
            "async" => ("webserver", string.Empty),
            "dependency" => ("webserver", string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        switch (kind)
        {
            case "schema":
                plugins.Register("webserver", new Plugin(
                    static (_, _) => Effect.None.Instance,
                    "webserver",
                    config: new FailingSchema("schema failure")));
                break;
            case "sync":
                plugins.Register("webserver", static (_, _) =>
                    throw new InvalidOperationException("sync failure"));
                break;
            case "async":
                plugins.Register("webserver", static (_, _) => new Effect.Deferred(FailLater()));
                break;
            case "dependency":
                plugins.Register(
                    "webserver",
                    static (_, _) => Effect.None.Instance,
                    inject: new Dictionary<string, object?>(StringComparer.Ordinal) { ["missingRequiredService"] = null });
                break;
            default:
                break;
        }

        var files = await BootFixtures.FilesWith(
            $"- id: webserver\n  name: {module}\n{expression}");

        await Assert.ThrowsAsync<StartupError>(() => Boot.RunAsync(
            BootFixtures.Options(plugins, files, prepare: host =>
            {
                host.Effect(() => new Effect.Disposer(() =>
                {
                    disposed = true;
                    return ValueTask.CompletedTask;
                }));
                return Task.CompletedTask;
            })));

        Assert.True(disposed);
    }

    [Fact]
    public async Task ResolvesBarePluginNamesFromTheHostWhenTheConfigProjectShadowsThem()
    {
        // 上游 `can resolve bare plugins from the harness when the config project shadows
        // their package name`。它判的是 `boot` 的第五个参数 `bareModuleBaseUrl`——宿主自己的
        // 模块基址；本仓的对应物是 `BootOptions.HostPlugins`（**另一个** `IPluginSource`）。
        //
        // 两件事必须同时成立，少一件这条判据就退化成"裸名能解析"：
        //   ① 给了宿主源之后，**裸名改由宿主回答**（配置项目里那份同名插件不再被加载）；
        //   ② `.` 开头的相对名**仍然走配置项目**。
        // ②是唯一能抓住"宿主源把一切都接过去"的东西——只判①的话，一个恒走宿主源的
        // 实现照样绿（相对名在宿主表里也注册一份就查得到）。
        //
        // 绝对路径那一条判的是 `HostResolvedPlugins` 里最容易抄错的那句：绝对路径
        // **不以 `.` 开头 ⇒ 走宿主**（原委写在 `HostResolvedPlugins` 的 remarks 里）。
        const string Bare = "@deepseek-ai/dsh-system-prompt";
        const string Relative = "./relative.mjs";
        var absolute = Path.Combine(BootFixtures.Dir, "absolute.mjs");

        var plugins = new PluginTable()
            .Register(Bare, static (ctx, _) =>
            {
                ctx.Provide("shadowPluginLoaded", true);
                return Effect.None.Instance;
            })
            .Register(Relative, static (ctx, _) =>
            {
                ctx.Provide("relativePluginLoaded", true);
                return Effect.None.Instance;
            });

        var host = new PluginTable()
            .Register(Bare, static (ctx, _) =>
            {
                ctx.Provide("harnessPluginLoaded", true);
                return Effect.None.Instance;
            })
            .Register(absolute, static (ctx, _) =>
            {
                ctx.Provide("absolutePluginLoaded", true);
                return Effect.None.Instance;
            });

        // 第一份：不接受宿主源。裸名按配置项目自己的解析，绝对路径那条**不写进来**
        //（它本来就该由宿主回答，没有宿主源时问不到——上游也是把这一条放在第二份里）。
        var configOwned = await Boot.RunAsync(BootFixtures.Options(
            plugins,
            await BootFixtures.FilesWith(BootFixtures.Yaml(
                "- id: prompt",
                $"  name: '{Bare}'",
                "- id: relative",
                $"  name: '{Relative}'"))));
        try
        {
            Assert.Equal(true, configOwned.GetService("shadowPluginLoaded", strict: false));
            Assert.Null(configOwned.GetService("harnessPluginLoaded", strict: false));
            Assert.Equal(true, configOwned.GetService("relativePluginLoaded", strict: false));
        }
        finally
        {
            await configOwned.Fiber.DisposeAsync();
        }

        // 第二份：接受宿主源，并多一条绝对路径。
        var hostOwned = await Boot.RunAsync(BootFixtures.Options(
            plugins,
            await BootFixtures.FilesWith(BootFixtures.Yaml(
                "- id: prompt",
                $"  name: '{Bare}'",
                "- id: relative",
                $"  name: '{Relative}'",
                "- id: absolute",
                $"  name: '{absolute}'"))) with { HostPlugins = host });
        try
        {
            Assert.Equal(true, hostOwned.GetService("harnessPluginLoaded", strict: false));
            Assert.Null(hostOwned.GetService("shadowPluginLoaded", strict: false));
            Assert.Equal(true, hostOwned.GetService("relativePluginLoaded", strict: false));
            Assert.Equal(true, hostOwned.GetService("absolutePluginLoaded", strict: false));
        }
        finally
        {
            await hostOwned.Fiber.DisposeAsync();
        }
    }

    /// <summary>一个永远失败的异步 effect。</summary>
    private static async Task<DisposableFn> FailLater()
    {
        await Task.Yield();
        throw new InvalidOperationException("async apply failure");
    }

    /// <summary>一个永远报一条问题的小校验器。</summary>
    private sealed class FailingSchema(string message) : IConfigSchema
    {
        /// <inheritdoc />
        public ConfigValidationResult Validate(object? value) =>
            ConfigValidationResult.Invalid(new ConfigIssue(message));
    }
}
