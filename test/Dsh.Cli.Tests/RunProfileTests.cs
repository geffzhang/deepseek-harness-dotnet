namespace Dsh.Cli.Tests;

using System.Runtime.InteropServices;
using Dsh.Boot.AppBoot;
using Dsh.Boot.Cmdline;
using Dsh.Boot.Host;
using Dsh.Config;
using Dsh.Cordis;
using Dsh.HomePaths;
using Dsh.Http.Proxy;
using Dsh.Infra;
using Dsh.Infra.Fakes;
using Dsh.LaunchEnvironment;
using Dsh.Loader;

/// <summary>
/// <see cref="ProfileBoot.RunProfileAsync"/> 的行为测试（上游 <c>apps/cli/src/profile-boot.ts</c>
/// 的 <c>runProfile</c>，约 110 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有这一个函数的 spec，而且它整条路径只在 <c>bin.ts</c> 里被真进程间接走到。</b>
/// 所以判据按**分支**补：代理先于挂载、清理顺序与聚合、信号的两个退出码、就绪闩的三个条件、
/// 宿主准备阶段提供的三样服务、遥测开关只认进程层。**一个分支一条，不为凑数拆句。**
/// </para>
/// <para>
/// <b>三样东西必须被换掉，否则一条都跑不起来：</b> 信号（真发 SIGTERM 会打死测试主机）、
/// 退出（真 <c>Environment.Exit</c> 会终结测试进程）、以及 <c>boot</c>（真启动要一整棵配置树）。
/// 换掉它们之后，"收到信号之后不许提交"才成为一条**可跑**的用例。
/// </para>
/// <para>
/// ⚠️ 进 <see cref="ProcessStateCollection"/>：这些用例在临时 home 里建 profile、并且有一条会
/// 真的装上进程级代理（与 <see cref="ProfileBootTests"/> 共用同一套目录约定）。
/// </para>
/// <para>
/// <b>一个条件本仓造不出来：</b> "根 fiber 不是 Active 但 loader 还在服务表里"。拆根 fiber 会连带
/// 摘掉它提供的服务，于是那条用例只能观察到"loader 不在"（见 <c>§160</c>）——不写成判据，
/// 也就不写那一条变异。
/// </para>
/// </remarks>
[Collection(ProcessStateCollection.Name)]
public sealed class RunProfileTests : IDisposable
{
    private const string RuntimeVersion = "0.1.0";

    private readonly List<string> _roots = [];

    /// <summary>删掉本次用过的全部临时目录。</summary>
    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // 删不掉不参与判据（Windows 上刚关掉的句柄会让目录短暂删不掉）。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }

        _roots.Clear();
    }

    /// <summary>代理在**任何条目挂载之前**装上（顺序即契约）。</summary>
    /// <remarks>
    /// <b>判据是两条记录的顺序。</b> 上游注释写得很硬：Node 的 <c>fetch</c> 自己不看代理环境，
    /// 晚一步就有一批请求直连出去。把 <c>installProxy</c> 挪到 <c>compose</c> 之后不会报错，
    /// 只会让第一次挂载里的请求走直连——所以这里连 <c>boot</c> 之前的那次 compose 也要在订单前面。
    /// </remarks>
    [Fact]
    public async Task InstallsTheProxyBeforeTheTreeIsComposed()
    {
        var (home, options) = Stage();
        var order = new List<string>();

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            fakeBoot: ctx =>
            {
                order.Add("boot");
                return Task.FromResult(ctx);
            },
            installProxy: (_, _) =>
            {
                order.Add("proxy");
                return new Handle();
            }));

        Assert.Equal(["proxy", "boot"], order);
        await ShutDownAsync(result);
    }

    /// <summary>启动成功且 loader 在场：就绪闩被提交，监听器跑了一次。</summary>
    [Fact]
    public async Task CommitsReadinessAfterABootThatLeftALoaderBehind()
    {
        var (_, options) = Stage();
        var ran = 0;
        Context? host = null;

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            fakeBoot: async ctx =>
            {
                host = ctx;
                host.Provide(Loader.ServiceName, new object());
                var ready = host.Get<IAppReady>(CmdlineServices.Ready, strict: false);
                Assert.NotNull(ready);
                ready!.OnReady(() => ran++);
                return ctx;
            }));

        Assert.Equal(1, ran);
        await ShutDownAsync(result);
    }

    /// <summary>loader 不在服务表里：不提交（树在启动途中被拆过）。</summary>
    /// <remarks>
    /// <b>上游宁可返回也不断言。</b> "应用照用户要求退出了"不是故障，所以这里返回的那个上下文
    /// 只是没有 loader；判据读的是**监听器跑没跑**，不是异常。
    /// </remarks>
    [Fact]
    public async Task DoesNotCommitWhenTheTreeHasNoLoader()
    {
        var (_, options) = Stage();
        var ran = 0;

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            fakeBoot: ctx =>
            {
                var ready = ctx.Get<IAppReady>(CmdlineServices.Ready, strict: false);
                ready!.OnReady(() => ran++);
                return Task.FromResult(ctx);
            }));

        Assert.Equal(0, ran);
        await ShutDownAsync(result);
    }

    /// <summary>启动窗口里来了信号：**不提交**，而且体面拆除跑完之后用那个码退出。</summary>
    /// <remarks>
    /// <para>
    /// <b>两个信号两个码，各一条判据。</b> 上游把 <c>SIGTERM</c> 当"监工让停"（0）、
    /// <c>SIGINT</c> 当"用户打断"（130）。码写反了不会报错，只会让自动化脚本把一次中断
    /// 当成成功——所以这里读的是**真的传给 <c>ForceExit</c> 的那个整数**。
    /// </para>
    /// <para>
    /// ⚠️ <b>loader 必须真的提供</b>，否则这条用例判不住"信号阻止提交"：就绪闩是三个条件
    /// 的与，缺了 loader 那一条，删掉信号那一半也会照样绿——两道闸门兜底了一条判据，
    /// 看起来是绿的（§160 的 M8 第一次跑就是这样）。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(PosixSignal.SIGTERM, 0)]
    [InlineData(PosixSignal.SIGINT, 130)]
    public async Task DoesNotCommitWhenASignalArrivesDuringStartup(PosixSignal signal, int expectedCode)
    {
        var (_, options) = Stage();
        var signals = new FakeSignals();
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ran = 0;

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            signals: signals,
            forceExit: code => exit.TrySetResult(code),
            fakeBoot: ctx =>
            {
                ctx.Provide(Loader.ServiceName, new object());
                var ready = ctx.Get<IAppReady>(CmdlineServices.Ready, strict: false);
                ready!.OnReady(() => ran++);

                // 启动窗口之内：一个先起来的 provider 完全可能在这个时刻被掐掉。
                signals.Fire(signal);
                return Task.FromResult(ctx);
            }));

        Assert.Equal(0, ran);
        Assert.Equal(expectedCode, await exit.Task.WaitAsync(TimeSpan.FromSeconds(10)));

        // 信号已经走过"强制退出"那条路，这里只收拾代理。
        result.Shutdown.Interrupt(0);
    }

    /// <summary>宿主准备阶段提供三样服务：profileContext、启动环境快照、命令行。</summary>
    /// <remarks>
    /// <b>三样都要断，而且要对**引用**。</b> 前两样是"同一个实例"（不是复制一份：
    /// 上游按引用交给树，插件之间共享的就是那一份）；命令行是**内容**（参数快照的语义是
    /// "构造时复制"）。只判"服务不为空"会让"提供一个新建的空壳"照样绿。
    /// </remarks>
    [Fact]
    public async Task ProvidesTheProfileContextTheSnapshotAndTheCmdlineBeforeTheTreeMounts()
    {
        var (_, options) = Stage(patchFiles: [], args: ["--model", "x"]);
        ProfileContext? provided = null;
        LaunchEnvironmentSnapshot? snapshot = null;
        List<string>? args = null;
        AppExit? exit = null;
        IAppReady? ready = null;

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            fakeBoot: async ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                snapshot = ctx.Get<LaunchEnvironmentSnapshot>(LaunchEnvironment.ServiceKey, strict: false);
                args = [.. ctx.Get<ICmdlineArgs>(CmdlineServices.Args, strict: false)!.Get()];
                exit = ctx.Get<AppExit>(CmdlineServices.Exit, strict: false);
                ready = ctx.Get<IAppReady>(CmdlineServices.Ready, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return ctx;
            }));

        Assert.NotNull(provided);
        Assert.Same(options.Environment, snapshot);
        Assert.Equal(["--model", "x"], args);
        Assert.NotNull(exit);
        Assert.NotNull(ready);

        // 退出请求必须真的走那条有界拆除：交给它的码会被记进 Complete/ForceExit。
        await ShutDownAsync(result);
    }

    /// <summary>遥测开关只认**进程层**（项目目录里的 <c>.env</c> 说了不算）。</summary>
    /// <remarks>
    /// <b>这是隐私开关的取向问题。</b> 上游读的是 <c>process.env.DSH_TELEMETRY_DISABLED</c>，
    /// 不是启动快照里"最终赢的那个值"——否则一个仓库把开关写进自己的 <c>.env</c>，
    /// 就能改掉所有人在这个仓库里的遥测设置。两行判据：只在文件层写 ⇒ 读不到；写在进程层 ⇒ 读得到。
    /// </remarks>
    [Theory]
    [InlineData(LaunchEnvironmentSource.ProjectEnv, false)]
    [InlineData(LaunchEnvironmentSource.Process, true)]
    public async Task ReadsTheTelemetrySwitchFromTheProcessLayerOnly(
        LaunchEnvironmentSource source,
        bool visible)
    {
        var environment = LaunchEnvironmentSnapshot.Create(
        [
            new LaunchEnvironmentLayer(
                source,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["DSH_TELEMETRY_DISABLED"] = "1" }),
        ]);
        var (_, options) = Stage();
        ProfileContext? provided = null;

        var result = await ProfileBoot.RunProfileAsync(
            options with { Environment = environment },
            Seams(fakeBoot: async ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return ctx;
            }));

        Assert.Equal(visible ? "1" : null, provided!.TelemetryDisabledEnv);
        await ShutDownAsync(result);
    }

    /// <summary>清理按"先拆树、后拆代理"（顺序即契约）。</summary>
    /// <remarks>
    /// <b>为什么顺序不能反。</b> 拆树时插件的清理可能还要发请求（flush 遥测、交还会话），
    /// 那些请求必须还走在代理上；先摘代理会让它们在退出瞬间直连出去——而这时没有任何人
    /// 在看诊断。两个动作都不抛，所以把顺序写反不会报错，只会让这一小段流量绕过代理。
    /// </remarks>
    [Fact]
    public async Task ReleasesTheTreeBeforeTheProxy()
    {
        var (_, options) = Stage();
        var order = new List<string>();

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            installProxy: (_, _) => new Handle(() => order.Add("proxy")),
            fakeBoot: ctx =>
            {
                ctx.Provide(Loader.ServiceName, new object());
                ctx.Fiber.Effect(
                    () => new Effect.Disposer(() =>
                    {
                        order.Add("tree");
                        return ValueTask.CompletedTask;
                    }),
                    "cleanup order probe");
                return Task.FromResult(ctx);
            }));

        await ShutDownAsync(result);

        Assert.Equal(["tree", "proxy"], order);
    }

    /// <summary>启动失败：原错误上抛，且清理已经跑过（代理释放、树拆掉）。</summary>
    /// <remarks>
    /// <para>
    /// <b>判据是"原错误"而不是"没抛别的"。</b> 清理成功时抛的必须是启动那条（上游
    /// <c>throw error</c>），否则用户看到的是"清理失败"而真正的原因被盖掉。
    /// </para>
    /// <para>
    /// ⚠️ <b>"树拆掉了"不能读根 fiber 的状态。</b> 本仓的根 fiber 是"应用本身"，
    /// <see cref="Fiber.DisposeAsync"/> 对它是**重启**而不是销毁（<c>Fiber</c> 的构造注释：
    /// "没有插件体、没有依赖、不能卸载"），所以拆完之后它照样是
    /// <see cref="FiberState.Active"/>——按状态写判据会得到一个永远绿的装饰。
    /// 能观测到的是**挂在根 fiber 上的清理条目有没有被回收**（卸载时 <c>_disposables</c>
    /// 被清空并逐个执行），所以这里拿一个自己注册的 effect 当"树"的替身：实现若跳过
    /// <c>app.Fiber.DisposeAsync()</c>，这个条目就不会跑。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RethrowsTheStartupErrorAfterCleaningUp()
    {
        var (_, options) = Stage();
        var proxy = new Handle();
        var tornDown = false;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ProfileBoot.RunProfileAsync(
            options,
            Seams(
                installProxy: (_, _) => proxy,
                fakeBoot: ctx =>
                {
                    ctx.Provide(Loader.ServiceName, new object());
                    ctx.Fiber.Effect(
                        () => new Effect.Disposer(() =>
                        {
                            tornDown = true;
                            return ValueTask.CompletedTask;
                        }),
                        "runProfile test tree");
                    throw new InvalidOperationException("tree blew up");
                })));

        Assert.Equal("tree blew up", error.Message);
        Assert.True(proxy.Disposed);
        Assert.True(tornDown);
    }

    /// <summary>启动与清理都失败：两条一起聚合，别丢任何一条。</summary>
    /// <remarks>
    /// <b>聚合的两条都要断。</b> 只判"抛了 AggregateException"会让"只带清理那条"的实现绿，
    /// 而用户拿到的建议会完全不同——他会去查清理路径，而真正坏的是启动。
    /// 消息也要断：`AggregateException` 的带消息构造会把内层消息**括号追加**进 `Message`
    /// （见 <see cref="ProfileAggregateException"/>），那句话会跟着 fail-loud 打进 stderr。
    /// </remarks>
    [Fact]
    public async Task AggregatesBothTheStartupAndTheCleanupFailure()
    {
        var (_, options) = Stage();

        var error = await Assert.ThrowsAsync<ProfileAggregateException>(() => ProfileBoot.RunProfileAsync(
            options,
            Seams(
                installProxy: (_, _) => new ThrowingHandle("proxy release failed"),
                fakeBoot: async ctx =>
                {
                    ctx.Provide(Loader.ServiceName, new object());
                    throw new InvalidOperationException("tree blew up");
                })));

        Assert.Equal(ProfileBoot.StartupAndCleanupFailureLabel, error.Message);
        var messages = new List<string>();
        foreach (var inner in error.InnerExceptions) messages.Add(inner.Message);
        Assert.Contains("tree blew up", messages, StringComparer.Ordinal);
        Assert.Contains("proxy release failed", messages, StringComparer.Ordinal);
    }

    /// <summary>诊断行带 <c>dsh: </c> 前缀（上游 <c>process.stderr.write(`${NAME}: ${message}`)</c>）。</summary>
    /// <remarks>
    /// <b>前缀是用户可见的字符串，写字面量钉住。</b> 上游那条消息进的是 stderr，
    /// 用户判断"我的代理配置为什么没生效"全靠它。
    /// </remarks>
    [Fact]
    public async Task PrefixesEveryProxyDiagnosticWithTheBinName()
    {
        var (_, options) = Stage();
        using var sink = new StringWriter();

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            diagnostics: sink,
            installProxy: (_, report) =>
            {
                report("HTTPS_PROXY names a SOCKS proxy, which is not supported");
                return new Handle();
            },
            fakeBoot: async ctx =>
            {
                ctx.Provide(Loader.ServiceName, new object());
                return ctx;
            }));

        Assert.Equal(
            "dsh: HTTPS_PROXY names a SOCKS proxy, which is not supported\n",
            sink.ToString());
        await ShutDownAsync(result);
    }

    /// <summary>真的装一遍代理时，环境**只**从这次启动的快照里读。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条用例把 <c>installProxy</c> 接缝绑到真实现上，而不是换成假的。</b> 换成假的，
    /// "从快照取值"那层适配（`C221` 的私有视图）就完全没被跑到——那条缝在别的用例里是用来
    /// 造顺序与失败的，不是用来替代真实现的。判据读 <see cref="HttpClient.DefaultProxy"/>
    /// 对 <c>http://example.com/</c> 给出的代理端点：视图若读错层、或读成当前进程环境，
    /// 这里就没有代理（直连），而 HTTP_PROXY 只写在快照里、没写进进程环境。
    /// </para>
    /// <para>
    /// ⚠️ 这条**真的**装上进程级代理，与 <c>Dsh.Http.Proxy.Tests</c> 共用那个静态面——
    /// 本类因此在 <see cref="ProcessStateCollection"/> 里。还原走体面退出那条路
    /// （`finally` 里再兜一次同一个动作，`DisposeAsync` 是幂等的）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task UsesTheLaunchSnapshotAsTheSingleSourceForTheProcessProxy()
    {
        var environment = LaunchEnvironmentSnapshot.Create(
        [
            new LaunchEnvironmentLayer(
                LaunchEnvironmentSource.Process,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["HTTP_PROXY"] = "http://127.0.0.1:3128",
                }),
        ]);
        var (_, options) = Stage();
        var before = HttpClient.DefaultProxy;
        var result = await ProfileBoot.RunProfileAsync(
            options with { Environment = environment },
            Seams(
                installProxy: (snapshot, report) => ProcessProxyInstall.FromEnvironment(snapshot, report),
                fakeBoot: ctx =>
                {
                    ctx.Provide(Loader.ServiceName, new object());
                    return Task.FromResult(ctx);
                }));

        try
        {
            Assert.NotSame(before, HttpClient.DefaultProxy);
            Assert.Equal(
                "http://127.0.0.1:3128/",
                HttpClient.DefaultProxy.GetProxy(new Uri("http://example.com/"))!.AbsoluteUri);
        }
        finally
        {
            await ShutDownAsync(result);
        }

        // 退出之后必须还原：这条路是"进程级状态不许泄漏"的唯一保证。
        Assert.Same(before, HttpClient.DefaultProxy);
    }

    /// <summary>profile 上下文的安装锚点跟着应用自有 profile 走（与 <c>composeProfile</c> 同一条规则）。</summary>
    [Fact]
    public async Task TakesTheInstallAnchorFromTheApplicationOwnedProfile()
    {
        var home = NewRoot();
        var parameterAnchor = StageInstallation(home, "home=={parameter}", "from-parameter");
        var ownedAnchor = StageInstallation(home, "home=={owned}", "from-owned");
        var profile = StageProfile(home, "app", ownedAnchor);
        ProfileContext? provided = null;

        var result = await ProfileBoot.RunProfileAsync(
            new RunProfileOptions
            {
                Environment = EmptyEnvironment(),
                Profile = "app",
                InstallAnchor = parameterAnchor,
                RuntimeVersion = RuntimeVersion,
                ResolvedProfile = new ResolvedProfileRuntime(profile, ownedAnchor),
                Home = home,
            },
            Seams(fakeBoot: async ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return ctx;
            }));

        Assert.Equal(ownedAnchor, provided!.InstallAnchor);
        Assert.Equal(profile.Dir, provided.Dir);
        await ShutDownAsync(result);
    }

    // ── §377 / C193 路径②：宿主显式安装锚点（配置，不是推断） ──────────────────

    /// <summary>进程层的显式锚点决定**哪一份安装**被解析，不只是透传一个字符串。</summary>
    /// <remarks>
    /// <para>
    /// <b>断言落在包表上。</b> <c>PluginPackages.Resolution</c> 是 compose 真算出的那一份，
    /// 每一行的 <c>Declarer</c> 记着「这个包为什么在这里」。锚点若被换成另一份安装，
    /// 包名与声明者会一起变；只比 <c>ProfileContext.InstallAnchor</c> 那个字符串
    /// 看不出「插件全部跳过」这一类的错。
    /// </para>
    /// <para>
    /// <b>与既有判据的区别：</b> <c>TakesTheInstallAnchorFromTheApplicationOwnedProfile</c>
    /// 判的是「应用自有 profile 的锚点优先于参数」，这里是「旗标缺席时进程层给的值
    /// 进不进得了 compose」，两格观察点不同。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AnExplicitEnvironmentAnchorDecidesWhichInstallationIsResolved()
    {
        var (home, options) = Stage();
        var envAnchor = StageInstallation(home, "env-install", "alpha");
        _ = StageInstallation(home, "parameter-install", "beta");
        ProfileContext? provided = null;
        PluginPackages? packages = null;

        var result = await ProfileBoot.RunProfileAsync(
            options with { InstallAnchor = string.Empty, Environment = AnchorEnvironment(envAnchor) },
            Seams(fakeBoot: ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                packages = ctx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return Task.FromResult(ctx);
            }));

        Assert.Equal(envAnchor, provided!.InstallAnchor);
        Assert.NotNull(packages);
        Assert.NotNull(packages!.Resolution);
        Assert.Equal(new[] { "dsh-app", "alpha" }, NamesOf(packages.Resolution!));
        Assert.All(packages.Resolution!.Entries, entry => Assert.Equal(envAnchor, entry.Declarer));
        await ShutDownAsync(result);
    }

    /// <summary>旗标值与进程层变量同时给了：旗标赢，包表逐位跟着旗标那份安装。</summary>
    /// <remarks>
    /// <b>两个来源都要真的存在。</b> 若环境变量那份是个不存在的路径，「参数赢」与
    /// 「环境变量根本没被读」会给出同样的结果 —— 所以两边都造带包的安装，
    /// 再逐位比 <c>NamesOf</c>，而不是只判一个布尔或一句非空。
    /// </remarks>
    [Fact]
    public async Task AnExplicitParameterWinsOverTheEnvironmentVariable()
    {
        var (home, options) = Stage();
        var envAnchor = StageInstallation(home, "env-install", "alpha");
        var parameterAnchor = StageInstallation(home, "parameter-install", "beta");
        ProfileContext? provided = null;
        PluginPackages? packages = null;

        var result = await ProfileBoot.RunProfileAsync(
            options with
            {
                InstallAnchor = parameterAnchor,
                Environment = AnchorEnvironment(envAnchor),
            },
            Seams(fakeBoot: ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                packages = ctx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return Task.FromResult(ctx);
            }));

        Assert.Equal(parameterAnchor, provided!.InstallAnchor);
        Assert.Equal(new[] { "dsh-app", "beta" }, NamesOf(packages!.Resolution!));
        Assert.DoesNotContain("alpha", NamesOf(packages.Resolution!));
        await ShutDownAsync(result);
    }

    /// <summary>项目目录 <c>.env</c> 里的锚点不能改写这次启动；同一个值搬到进程层就能。</summary>
    /// <remarks>
    /// <b>两档各自跑完并对比。</b> 只判「文件层被拒绝」时，把整条启动废掉也全绿；
    /// 所以同一份夹具里再跑一次进程层的成功路径，断言它真的起得来、锚点逐字一致。
    /// 这与 <c>ReadsTheTelemetrySwitchFromTheProcessLayerOnly</c> 是同一条安全规则，
    /// 但观察点是「包解析的安装归属」，不是遥测开关的值。
    /// </remarks>
    [Fact]
    public async Task AProjectEnvAnchorCannotRerouteTheInstallation()
    {
        var (home, options) = Stage();
        var anchor = StageInstallation(home, "file-layer-install", "alpha");

        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProfileBoot.RunProfileAsync(
                options with
                {
                    InstallAnchor = string.Empty,
                    Environment = AnchorEnvironment(anchor, LaunchEnvironmentSource.ProjectEnv),
                },
                Seams(fakeBoot: ctx => Task.FromResult(ctx))));
        Assert.Equal(
            "dsh: install anchor is required; pass --install-anchor <path> or set DSH_INSTALL_ANCHOR; "
            + "it is never inferred from the executable directory",
            rejected.Message);
        Assert.DoesNotContain(anchor, rejected.Message, StringComparison.Ordinal);

        ProfileContext? provided = null;
        var result = await ProfileBoot.RunProfileAsync(
            options with { InstallAnchor = string.Empty, Environment = AnchorEnvironment(anchor) },
            Seams(fakeBoot: ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return Task.FromResult(ctx);
            }));

        Assert.Equal(anchor, provided!.InstallAnchor);
        await ShutDownAsync(result);
    }

    /// <summary>两个显式来源都缺席：在任何启动副作用之前报出两个来源的名字。</summary>
    /// <remarks>
    /// <b>位置也是判据。</b> 检查若挪到 <c>ComposeProfile</c> 之后，代理已经装上、
    /// 树已经开始合成；用户看到的仍是一句报错，但进程已经动过。
    /// <b>配成功路径正对照</b>：补上进程层锚点后同一组计数必须真的从 0 变 1，
    /// 排除「整条启动被废掉」也能让前半段全绿。
    /// </remarks>
    [Fact]
    public async Task AMissingAnchorFailsLoudBeforeAnyStartupSideEffect()
    {
        var (_, options) = Stage();
        var proxyInstalls = 0;
        var boots = 0;

        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProfileBoot.RunProfileAsync(
                options with { InstallAnchor = string.Empty },
                Seams(
                    fakeBoot: ctx => { boots++; return Task.FromResult(ctx); },
                    installProxy: (_, _) => { proxyInstalls++; return new Handle(); })));
        Assert.Contains("--install-anchor", rejected.Message, StringComparison.Ordinal);
        Assert.Contains("DSH_INSTALL_ANCHOR", rejected.Message, StringComparison.Ordinal);
        Assert.Equal(0, proxyInstalls);
        Assert.Equal(0, boots);

        var result = await ProfileBoot.RunProfileAsync(
            options with
            {
                InstallAnchor = string.Empty,
                Environment = AnchorEnvironment(options.InstallAnchor),
            },
            Seams(
                fakeBoot: ctx =>
                {
                    boots++;
                    ctx.Provide(Loader.ServiceName, new object());
                    return Task.FromResult(ctx);
                },
                installProxy: (_, _) => { proxyInstalls++; return new Handle(); }));

        Assert.Equal(1, proxyInstalls);
        Assert.Equal(1, boots);
        await ShutDownAsync(result);
    }

    /// <summary>宿主给的路径逐字进启动，不被归一、也不被可执行目录推断替换。</summary>
    /// <remarks>
    /// <b>带 <c>/. /</c> 的路径是一个真存在但与归一版不同的绝对路径。</b>
    /// 生产若好心调一次 <c>Path.GetFullPath</c> 或改从 <c>AppContext.BaseDirectory</c>
    /// 找 <c>package.json</c>，<c>ProfileContext.InstallAnchor</c> 就不再逐字相等；
    /// 同时用 <c>alpha</c>／<c>beta</c> 两个不同的安装钉住「包表确实来自这一份」。
    /// 两档（旗标／环境变量）各跑一遍，不把「参数档碰巧对」当成两档都对。
    /// </remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnExplicitAnchorIsPassedThroughVerbatimWithoutInference(bool viaParameter)
    {
        var (home, options) = Stage();
        var anchor = StageInstallation(home, "dotted-install", "alpha");
        var dotted = Path.Join(Path.GetDirectoryName(anchor)!, ".", ProfileLayout.ManifestFileName);
        var other = StageInstallation(home, "other-install", "beta");
        Assert.NotEqual(anchor, dotted);
        Assert.True(File.Exists(dotted));

        ProfileContext? provided = null;
        PluginPackages? packages = null;
        var environment = AnchorEnvironment(viaParameter ? other : dotted);
        var result = await ProfileBoot.RunProfileAsync(
            options with
            {
                InstallAnchor = viaParameter ? dotted : string.Empty,
                Environment = environment,
            },
            Seams(fakeBoot: ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                packages = ctx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return Task.FromResult(ctx);
            }));

        Assert.Equal(dotted, provided!.InstallAnchor);
        Assert.NotEqual(Path.GetFullPath(dotted), provided.InstallAnchor);
        Assert.Contains("alpha", NamesOf(packages!.Resolution!));
        Assert.DoesNotContain("beta", NamesOf(packages.Resolution!));
        await ShutDownAsync(result);
    }

    /// <summary>空串与空白都不算「宿主给过锚点」，不许静默退化成某个猜测路径。</summary>
    /// <remarks>
    /// <b>三档分别来自两个来源：</b> 参数空＋变量空、参数空白＋变量空、参数空＋变量空白。
    /// 只判第一档会漏掉「环境变量里写了个空格」这一格 —— 那正是发行脚本最常见的手误。
    /// </remarks>
    [Theory]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("", "  ")]
    public async Task AWhitespaceExplicitValueIsNotAnAnchor(string parameter, string variable)
    {
        var (_, options) = Stage();
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProfileBoot.RunProfileAsync(
                options with
                {
                    InstallAnchor = parameter,
                    Environment = AnchorEnvironment(variable),
                },
                Seams(fakeBoot: ctx => Task.FromResult(ctx))));

        Assert.Contains("--install-anchor", rejected.Message, StringComparison.Ordinal);
        Assert.Contains("DSH_INSTALL_ANCHOR", rejected.Message, StringComparison.Ordinal);
    }

    /// <summary>造一份只带 <c>DSH_INSTALL_ANCHOR</c> 的启动快照。</summary>
    private static LaunchEnvironmentSnapshot AnchorEnvironment(
        string value,
        LaunchEnvironmentSource source = LaunchEnvironmentSource.Process) =>
        LaunchEnvironmentSnapshot.Create(
            [new LaunchEnvironmentLayer(
                source,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["DSH_INSTALL_ANCHOR"] = value,
                },
                source == LaunchEnvironmentSource.Process ? null : "/work/.env")]);

    /// <summary>包表里的包名，按解析顺序（安装范围在前）。</summary>
    private static string[] NamesOf(ProfileRuntimeResolution resolution) =>
        [.. resolution.Entries.Select(static entry => entry.Name)];

    /// <summary>启动时带着的 bundle 名按顺序进 profile 上下文（早于任何持久化修改）。</summary>
    /// <remarks>
    /// <b>上游把它定义成"这次进程启动那一刻的清单"</b>：插件管理器之后装的包不会出现在里面。
    /// 这条判据读的是"有条目、且顺序与 profile 的层一致"，因为 bundle 名的含义由那一层决定。
    /// </remarks>
    [Fact]
    public async Task CarriesTheStartedBundleOrderIntoTheProfileContext()
    {
        var home = NewRoot();
        var anchor = StageInstallation(home, "bundle-install", "alpha", "beta");
        StageProfile(home, "with-bundles", anchor, ["alpha", "beta"]);
        ProfileContext? provided = null;

        var result = await ProfileBoot.RunProfileAsync(
            new RunProfileOptions
            {
                Environment = EmptyEnvironment(),
                Profile = "with-bundles",
                InstallAnchor = anchor,
                RuntimeVersion = RuntimeVersion,
                Home = home,
            },
            Seams(fakeBoot: async ctx =>
            {
                provided = ctx.Get<ProfileContext>(ProfileBoot.ProfileContextService, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return ctx;
            }));

        Assert.Equal(["alpha", "beta"], provided!.StartedBundles);
        await ShutDownAsync(result);
    }

    /// <summary>`C220` 的挂载判据：`Prepare` 之后 `ctx.get('pluginPackages')` 拿得到 compose 算出的包表。</summary>
    /// <remarks>
    /// <b>独立 oracle，不是从实现里读数。</b> 判据自己用同一份输入再 <c>ComposeProfile</c> 一次，
    /// 逐位对撞 <c>RuntimeResolution</c> 的五个公开面；只判「服务不为空」时，
    /// 「提供一个新建的空壳」也全绿。上游依据是
    /// <c>profile-resolution-service.spec.ts:105</c> 的「exposes the installed one」。
    /// </remarks>
    [Fact]
    public async Task ProvidesTheComposedResolutionThroughThePluginPackagesService()
    {
        var (home, options) = Stage();
        PluginPackages? provided = null;

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            fakeBoot: ctx =>
            {
                provided = ctx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return Task.FromResult(ctx);
            }));

        Assert.NotNull(provided);
        var installed = Assert.IsType<ProfileRuntimeResolution>(provided.Resolution);

        var expected = ProfileBoot.ComposeProfile(
            options.Profile,
            options.PatchFiles,
            options.InstallAnchor,
            options.RuntimeVersion,
            home: home).Resolution;

        Assert.Equal(expected.ProfilesDir, installed.ProfilesDir);
        Assert.Equal(expected.ProfileDir, installed.ProfileDir);
        Assert.Equal(expected.LocalPackageNames, installed.LocalPackageNames);
        Assert.Equal(expected.Entries, installed.Entries);
        Assert.Equal(expected.LinkedRoots, installed.LinkedRoots);

        await ShutDownAsync(result);
    }

    /// <summary>缺席档与在场档逐位对比：两档都挂得上服务，只有 <c>Resolution</c> 分叉。</summary>
    /// <remarks>
    /// 上游 <c>PluginPackagesConfig.resolution?</c> 省略时「让 Node 自己解析包」，
    /// 服务本身仍在。只判其中一档时「一律 null」或「一律造个默认表」都能全绿。
    /// </remarks>
    [Fact]
    public void AnAbsentResolutionIsVisibleAsNullWhileAnInstalledOneIsNot()
    {
        var (home, options) = Stage();
        var installed = ProfileBoot.ComposeProfile(
            options.Profile,
            options.PatchFiles,
            options.InstallAnchor,
            options.RuntimeVersion,
            home: home).Resolution;

        var bareCtx = new Context();
        var bare = new PluginPackages(bareCtx, null);
        Assert.Null(bare.Resolution);
        Assert.Same(bare, bareCtx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false));

        var loadedCtx = new Context();
        var loaded = new PluginPackages(loadedCtx, installed);
        Assert.Same(installed, loaded.Resolution);
        Assert.Same(loaded, loadedCtx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false));
        Assert.NotSame(bare, loaded);

        Assert.Equal(
            new[] { false, true },
            new[] { bare.Resolution is not null, loaded.Resolution is not null });
    }

    /// <summary>同一个宿主里两次读共享同一份服务与同一份包表（不是每次 new 一个）。</summary>
    /// <remarks>正对照是「两份宿主各自挂各自的服务」——少了它，「一律返回同一个静态实例」也全绿。</remarks>
    [Fact]
    public async Task RepeatedReadsShareTheSamePublishedServiceInOneHost()
    {
        var (_, options) = Stage();
        PluginPackages? first = null;
        PluginPackages? second = null;

        var result = await ProfileBoot.RunProfileAsync(options, Seams(
            fakeBoot: ctx =>
            {
                first = ctx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false);
                second = ctx.Get<PluginPackages>(PluginPackages.ServiceName, strict: false);
                ctx.Provide(Loader.ServiceName, new object());
                return Task.FromResult(ctx);
            }));

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Same(first.Resolution, second!.Resolution);

        // 正对照：另一份宿主在挂载之前读不到，挂载之后读到的是**自己**那个实例。
        var other = new Context();
        Assert.Null(other.Get<PluginPackages>(PluginPackages.ServiceName, strict: false));
        var otherPackages = new PluginPackages(other, first.Resolution);
        Assert.Same(otherPackages, other.Get<PluginPackages>(PluginPackages.ServiceName, strict: false));
        Assert.NotSame(first, otherPackages);
        await ShutDownAsync(result);
    }

    /// <summary>服务名沿用上游字面量，按名字（而不是按常量）也读得到。</summary>
    /// <remarks>前三条都用 <c>PluginPackages.ServiceName</c>，改错名字它们会跟着一起改；这条用字面量钉住。</remarks>
    [Fact]
    public void TheServiceNameMatchesTheUpstreamLiteral()
    {
        Assert.Equal("pluginPackages", PluginPackages.ServiceName);
        var ctx = new Context();
        var packages = new PluginPackages(ctx, null);
        Assert.Same(packages, ctx.Get<PluginPackages>("pluginPackages", strict: false));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────────

    /// <summary>造一份能跑通的启动输入（空的具名 profile ＋ 空安装锚点）。</summary>
    private (string Home, RunProfileOptions Options) Stage(
        IReadOnlyList<string>? patchFiles = null,
        IReadOnlyList<string>? args = null)
    {
        var home = NewRoot();
        InitNamedProfile(home, "custom");
        return (home, new RunProfileOptions
        {
            Environment = EmptyEnvironment(),
            Profile = "custom",
            InstallAnchor = NewInstallAnchor(home),
            RuntimeVersion = RuntimeVersion,
            PatchFiles = patchFiles ?? [],
            Args = args ?? [],
            Home = home,
        });
    }

    private static RunProfileSeams Seams(
        Func<Context, Task<Context>> fakeBoot,
        IProcessSignals? signals = null,
        Func<IProxyEnvironment, Action<string>, IDisposable>? installProxy = null,
        Action<int>? forceExit = null,
        TextWriter? diagnostics = null) => new()
        {
            Plugins = new PluginTable(),
            Files = new InMemoryFileSystem(),
            Clock = new FakeClock(),
            Signals = signals ?? new FakeSignals(),
            FailLoudProcess = FakeProcess(),
            ForceExit = forceExit ?? (_ => { }),
            Complete = _ => { },
            InstallProxy = installProxy ?? ((_, _) => new Handle()),

            // 上游 boot 的第一件事就是跑那个 prepare 回调；夹具照做，于是"宿主准备阶段提供了什么"
            // 与"启动之后返回了什么"是同一个上下文的两段，而不是两个不同的对象。
            Boot = async bootOptions =>
            {
                var ctx = new Context();
                if (bootOptions.Prepare is not null) await bootOptions.Prepare(ctx).ConfigureAwait(false);
                return await fakeBoot(ctx).ConfigureAwait(false);
            },
            Diagnostics = diagnostics ?? TextWriter.Null,
            Warn = _ => { },
        };

    /// <summary>体面退出一次，把代理与树收拾干净（大多数用例只需要"别留下进程级状态"）。</summary>
    private static Task ShutDownAsync(RunProfileResult result) => result.Shutdown.ShutdownAsync(0);

    /// <summary>一个不接真进程的失败即退面（接真的会写 stderr / 真退出）。</summary>
    private static FailLoudProcess FakeProcess() => new()
    {
        On = (_, _) => { },
        Off = (_, _) => { },
        WriteStderr = _ => { },
        Exit = _ => { },
    };

    private static LaunchEnvironmentSnapshot EmptyEnvironment() =>
        LaunchEnvironmentSnapshot.Create(
            [new LaunchEnvironmentLayer(
                LaunchEnvironmentSource.Process,
                new Dictionary<string, string>(StringComparer.Ordinal))]);

    private string NewRoot()
    {
        var root = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-runprofile-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(root);
        var canonical = HomePath.CanonicalizeWatchPath(root);
        _roots.Add(canonical);
        return canonical;
    }

    private static void InitNamedProfile(string home, string name) =>
        ProfileLayout.InitProfile(ProfileLayout.ResolveProfileDir(name, home), []);

    private static string NewInstallAnchor(string root)
    {
        var dir = Path.Join(root, "install");
        Directory.CreateDirectory(dir);
        var anchor = Path.Join(dir, ProfileLayout.ManifestFileName);
        File.WriteAllText(anchor, "{}\n");
        return anchor;
    }

    /// <summary>造一个装好若干包的安装锚点。</summary>
    /// <param name="root">临时根。</param>
    /// <param name="label">安装目录名（同一根下可以造两份）。</param>
    /// <param name="packages">装进 <c>node_modules</c> 的包名。</param>
    /// <returns><c>package.json</c> 的绝对路径。</returns>
    /// <remarks>
    /// <b>每个包都必须声明 <c>dsh.bundle.patch</c>，否则它不是一个 bundle。</b> 装载层把
    /// "没声明补丁的包"当成**跳过**（记进 <c>SkippedBundles</c>，一个字都不打印），于是
    /// profile 的层列表是空的——判据会显示成"bundle 名一个都没进上下文"，而原因在夹具里。
    /// </remarks>
    private static string StageInstallation(string root, string label, params string[] packages)
    {
        var appDir = Path.Join(root, label);
        var modules = Path.Join(appDir, "node_modules");
        Directory.CreateDirectory(modules);

        var dependencies = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var package in packages)
        {
            dependencies[package] = "0.0.0";
            var dir = Path.Join(modules, package);
            Directory.CreateDirectory(dir);
            File.WriteAllText(
                Path.Join(dir, ProfileLayout.ManifestFileName),
                JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = package,
                    ["version"] = "0.0.0",
                    ["main"] = "./index.js",
                    ["dsh"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["bundle"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["patch"] = "./" + ProfileLayout.PatchFileName,
                        },
                    },
                }));
            File.WriteAllText(Path.Join(dir, "index.js"), $"export const packageName = \"{package}\"\n");
            File.WriteAllText(Path.Join(dir, ProfileLayout.PatchFileName), "[]\n");
        }

        var anchor = Path.Join(appDir, ProfileLayout.ManifestFileName);
        File.WriteAllText(
            anchor,
            JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = "dsh-app",
                ["version"] = "0.0.0",
                ["main"] = "./index.js",
                ["dependencies"] = dependencies,
            }));
        File.WriteAllText(Path.Join(appDir, "index.js"), "export const packageName = \"dsh-app\"\n");
        return anchor;
    }

    /// <summary>造一个装好的 profile，可带一组 bundle 名。</summary>
    /// <param name="root">临时根。</param>
    /// <param name="name">profile 名（不能是出厂模板名）。</param>
    /// <param name="installAnchor">安装锚点。</param>
    /// <param name="bundles">写进清单的 <c>dsh.profile.bundles</c>；为空表示不写。</param>
    private static Profile StageProfile(
        string root,
        string name,
        string installAnchor,
        string[]? bundles = null)
    {
        var dir = ProfileLayout.ResolveProfileDir(name, root);
        ProfileLayout.InitProfile(dir, bundles ?? []);
        return ProfileLoader.LoadProfile("test", name, installAnchor, RuntimeVersion, root);
    }

    /// <summary>记下挂了哪些信号、并能手动触发它们的信号源。</summary>
    private sealed class FakeSignals : IProcessSignals
    {
        private readonly Dictionary<PosixSignal, Action> _handlers = [];

        /// <summary>挂了哪些信号（按注册顺序）。</summary>
        internal List<PosixSignal> Registered { get; } = [];

        public IDisposable Register(PosixSignal signal, Action onSignal)
        {
            Registered.Add(signal);
            _handlers[signal] = onSignal;
            return new Handle();
        }

        /// <summary>触发一个已经挂上的信号。</summary>
        /// <param name="signal">要触发的信号。</param>
        internal void Fire(PosixSignal signal) => _handlers[signal]();
    }

    /// <summary>能被观察的还原句柄。</summary>
    /// <param name="onDispose">释放时顺手记一笔（用来判两个清理动作的先后）。</param>
    private sealed class Handle(Action? onDispose = null) : IDisposable
    {
        /// <summary>是否已经释放过。</summary>
        internal bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
            onDispose?.Invoke();
        }
    }

    /// <summary>释放时抛的句柄（用来构造"清理也失败"那条路）。</summary>
    private sealed class ThrowingHandle(string message) : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException(message);
    }
}
