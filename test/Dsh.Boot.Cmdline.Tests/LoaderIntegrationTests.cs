namespace Dsh.Boot.Cmdline.Tests;

using Dsh.Cordis;
using Dsh.Loader;

/// <summary>接在真实 Loader 树上：宿主提供的服务、动作里发布的服务，行都看得见。</summary>
/// <remarks>
/// <para>
/// <b>这一条不是在测 Loader。</b> 它测的是本层的两条前提，而那两条只有在真树上才成立：
/// ① <c>Cmdline.Provide</c> 是在<b>树挂载之前</b>调在宿主上下文上的，依赖 <c>cmdlineArgs</c> 的行
/// 必须能读到它（否则每个应用都得自己再转发一遍）；
/// ② 动作是在<b>一行的 apply 里</b>发布服务的，而同一次挂载里另一行通过 <c>inject</c> 必须能看见它
/// （否则"应用把自己的旗标值发布成服务"这件事整个不成立）。
/// </para>
/// <para>
/// <b>创建顺序刻意反过来：先建读者行，后建提供者行。</b> 若顺序决定结局，这条用例会红；
/// 它绿才有资格说"行是按注入等待的，不是按调用顺序"。
/// </para>
/// <para>
/// 上游那四条用例的另一半——行的配置写 <c>port: !!js ctx.demoStartup.port ?? 3080</c>
/// 并在注入就绪后求值——本仓不可移植（`C047`：`!!js` 只解析不求值，不执行）。
/// 这半边记在 `C047`，不在这里假装。
/// </para>
/// </remarks>
[Collection(CmdlineInternalsCollection.Name)]
public sealed class LoaderIntegrationTests : CmdlineTestBase
{
    [Fact]
    public async Task AServicePublishedFromTheActionIsInjectableWithinTheSameMount()
    {
        var ctx = new Context();
        DemoStartup? seen = null;

        var plugins = new PluginTable()
            .Register("demo-startup", Startup, Inject(CmdlineServices.Args))
            .Register("reader", Reader, Inject("demoStartup"));

        Cmdline.Provide(ctx, Host(["--port", "8080"]));

        var loader = new Loader(ctx, plugins);
        try
        {
            await loader.CreateAsync(new EntryOptions { Id = "reader", Name = "reader" });
            await loader.CreateAsync(new EntryOptions { Id = "startup", Name = "demo-startup" });
            await loader.AwaitAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.NotNull(seen);
            Assert.Equal(8080, seen.Port);
            Assert.Empty(Exits);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }

        // 夹具应用的动作发布的就是这一个值；读者行读到的必须是同一份。
        Effect Startup(Context row, object? config)
        {
            var program = new TestProgram(
                DemoApp.Name,
                DemoApp.Body(port => row.Provide("demoStartup", new DemoStartup(port))));
            Cmdline.Parse(row, program);
            return Effect.None.Instance;
        }

        Effect Reader(Context row, object? config)
        {
            seen = row.Get<DemoStartup>("demoStartup", strict: false);
            return Effect.None.Instance;
        }
    }

    [Fact]
    public async Task TheLauncherFactsAreReadableThroughInjectionWithoutRelayRows()
    {
        var ctx = new Context();
        IReadOnlyList<string>? observed = null;
        var plugins = new PluginTable()
            .Register(
                "observer",
                (row, _) =>
                {
                    observed = row.Get<ICmdlineArgs>(CmdlineServices.Args, strict: false)?.Get();
                    return Effect.None.Instance;
                },
                Inject(CmdlineServices.Args));

        Cmdline.Provide(ctx, Host(["--resume", "abc"]));
        var loader = new Loader(ctx, plugins);
        try
        {
            await loader.CreateAsync(new EntryOptions { Id = "observer", Name = "observer" });
            await loader.AwaitAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(["--resume", "abc"], observed);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static IReadOnlyDictionary<string, object?> Inject(string name) =>
        new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = null };

    /// <summary>夹具应用从动作里发布出去的那个服务值。</summary>
    /// <param name="Port">解析出来的端口；没给 <c>--port</c> 时为空。</param>
    private sealed record DemoStartup(int? Port);
}
