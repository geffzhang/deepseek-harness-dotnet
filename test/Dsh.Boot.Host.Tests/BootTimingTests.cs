namespace Dsh.Boot.Host.Tests;

using Dsh.Cordis;
using Dsh.HomePaths;
using Dsh.Loader;

/// <summary>
/// 启动的时序：<c>prepare</c> 落在哪一刻、提供出去的是什么、树在途中被拆掉时怎么返回
/// （上游 <c>describe('boot')</c> 里那三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>"提前返回"那一类的判据只能看服务表。</b> 上游读 <c>ctx.get('loader')</c>，
/// 本仓读 <see cref="Context.GetService"/>——两者都不是"我刚才拿到那个对象还在不在"。
/// 后者永远在，判它会得到恒真的绿。
/// </para>
/// <para>
/// <b>搬不过来一条</b>：上游 <c>returns when disposal completes before root entry creation returns</c>
/// 用 <c>vi.spyOn(ctx.loader, 'create')</c> 在 <c>prepare</c> 里换掉建行的动作。
/// 本仓 <see cref="EntryTree.CreateAsync"/> 不是 virtual，要判它就得给生产类型开一个
/// 可替换点——那比判据本身宽（理由写在 csproj 头注）。
/// </para>
/// </remarks>
public sealed class BootTimingTests
{
    [Fact]
    public async Task RunsHostPreparationBeforeTheLoaderTreeMounts()
    {
        // 上游断言两件事：prepare 收到的上下文里 **loader 已经在了**，且 **它的条目还是空的**。
        // 第一件决定"宿主能装服务给插件看见"，第二件决定"宿主准备失败不会被算成配置错误"。
        Context? prepared = null;
        var files = await BootFixtures.FilesWith("[]\n");

        var ctx = await Boot.RunAsync(BootFixtures.Options(files: files, prepare: host =>
        {
            prepared = host;
            var loader = Assert.IsType<Loader>(host.GetService(Loader.ServiceName, strict: false));
            Assert.Empty(loader.Entries());
            return Task.CompletedTask;
        }));

        try
        {
            // 同一个上下文，不是复制一份：上游 `expect(prepared).toEqual([ctx])`。
            Assert.Same(ctx, prepared);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ProvidesTheDshHomePathUnderTheServiceNameTheConfigExpressionUses()
    {
        // ⚠️ 上游这条判的是 `!!js dshHomePath('sessions')` 求值到 `<home>/sessions`。
        // 本仓不求值表达式（`C047`），所以判**被提供出去的那个东西**：
        // ① 名字就是配置表达式里那个词；② 调它得到的路径确实拼在解析出来的 home 下。
        // 少了 ②，"服务里放了个不拼 home 的函数"也会绿。
        Assert.Equal("dshHomePath", Boot.DshHomePathService);

        Func<string[], string>? join = null;
        var files = await BootFixtures.FilesWith("[]\n");

        var ctx = await Boot.RunAsync(BootFixtures.Options(files: files, prepare: host =>
        {
            join = Assert.IsType<Func<string[], string>>(host.GetService(Boot.DshHomePathService));
            return Task.CompletedTask;
        }));

        try
        {
            Assert.NotNull(join);
            Assert.Equal(HomePath.DshHomePath("sessions"), join(["sessions"]));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetsTheBaseUrlToTheConfigDirectoryBeforeAnythingLoads()
    {
        // 相对插件名按**配置文件所在目录**解析，不是按进程的工作目录。
        // 少了这一步，同一份配置在不同目录下启动会指向不同的插件——错得静默。
        string? baseUrl = null;
        var files = await BootFixtures.FilesWith("[]\n");

        var ctx = await Boot.RunAsync(BootFixtures.Options(files: files, prepare: host =>
        {
            baseUrl = host.BaseUrl;
            return Task.CompletedTask;
        }));

        try
        {
            Assert.NotNull(baseUrl);

            // 判**形状**而不是跟 `RootInclude.BaseUrl(...)` 比：后者是实现自己调的那个函数，
            // 拿它当期望值等于让实现自己给自己判分。
            Assert.StartsWith("file:///", baseUrl, StringComparison.Ordinal);
            Assert.EndsWith("/cfg/", baseUrl, StringComparison.Ordinal);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReturnsInsteadOfAssertingWhenTheLoaderServiceIsGone()
    {
        // 一个 surface 在启动途中让 `loader` 服务消失了——用户按了 Ctrl-C 就是这样。
        // 此时再读它去审计会炸在一个"用户本来就要退出"的应用上。
        //
        // ⚠️ **判据不是 `GetService` 为 null。** 那一句在两种实现下都为真（服务确实没了），
        // 把守卫删掉改成读局部 `loader` 照样过——实测跑绿过一轮。
        // 可观测的差别是**审计有没有跑**：跑起来就会为"那一行没激活"发一条告警，
        // 而"照用户要求退出了"不该在终端上留下一句话。所以判的是 `warn` 一条都没收到。
        //
        // 试过但**不成立**的造法：在配置里放一个必需且会失败的条目，让"越过守卫 ⇒ 抛
        // `StartupError`"。不行——服务一没，根 include 自己的 fiber 就是 Failed，
        // 子条目**根本挂不上**（探针实测：树里只有 `include` 一行），于是没有"必需失败"可言。
        //
        // ⚠️ 造法也不是"在 prepare 里拆根 fiber"。试过，不能用：拆掉之后 `boot` 还要在
        // 那棵废树上跑 `mountRootInclude`，留下的任务**永不完成**，于是测试进程不退出、
        // 锁住 bin 里的 dll，下一次编译直接 MSB3027（症状是"条数偏少"＋"文件被锁"）。
        // 这里改成把那个槽置空——观察上等价，且没有悬挂任务。
        // "真拆树之后服务就没了"由 Dsh.Loader.Tests 的
        // `Loader_WhenItsContextIsDisposed_ShouldNoLongerBeInTheServiceTable` 覆盖，
        // 两段合起来才是完整场景。
        var warnings = new List<string>();
        var files = await BootFixtures.FilesWith(BootFixtures.Yaml(
            "- id: noop",
            "  name: noop"));

        var ctx = await Boot.RunAsync(BootFixtures.Options(
            BootFixtures.NoopTable(),
            files,
            warn: warnings.Add,
            prepare: static host =>
            {
                host.Reflect.Set(host, Loader.ServiceName, null);
                return Task.CompletedTask;
            }));

        try
        {
            // 返回值**必须**给出，而不是抛。
            Assert.Null(ctx.GetService(Loader.ServiceName, strict: false));

            // 审计没跑：一句"没激活"的话都不该有。
            Assert.DoesNotContain(warnings, line => line.Contains("did not activate", StringComparison.Ordinal));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
