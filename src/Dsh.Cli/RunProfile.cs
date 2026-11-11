namespace Dsh.Cli;

using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Dsh.Boot.AppBoot;
using Dsh.Boot.Cmdline;
using Dsh.Boot.Host;
using Dsh.Cordis;
using Dsh.HomePaths;
using Dsh.Http.Proxy;
using Dsh.Infra;
using Dsh.Infra.Host;
using Dsh.LaunchEnvironment;
using Dsh.Loader;

/// <summary>一次启动要用的全部输入（上游 <c>RunProfileOptions</c>）。</summary>
/// <remarks>
/// <b>比上游多三项，少的是一项。</b> 多的是 <see cref="InstallAnchor"/> 与
/// <see cref="RuntimeVersion"/>（上游是模块加载时算的常量与现取的全局，见 <c>C193</c>/<c>C183</c>）、
/// 以及 <see cref="Home"/>/<see cref="Cwd"/> 两个可空覆盖（测试与嵌入式宿主用，产品路径下留空现取）。
/// 少的是"进程环境"那一项：上游的 <c>runProfile</c> 在内部现读 <c>process.env</c>（遥测开关），
/// 本仓改成**从快照的进程层读**——见 <see cref="ProfileBoot.RunProfileAsync"/> 里的注释，
/// 那不是省略，是把一个隐藏输入摆到明面上。
/// </remarks>
public sealed record RunProfileOptions
{
    /// <summary>本次启动冻结的环境快照（在任何条目挂载之前交给树）。</summary>
    public required LaunchEnvironmentSnapshot Environment { get; init; }

    /// <summary>要启动的 profile 名；给了 <see cref="ResolvedProfile"/> 时**不读**它。</summary>
    public required string Profile { get; init; }

    /// <summary>拥有这个 profile 的 dsh 安装的 <c>package.json</c> 绝对路径（上游 <c>INSTALL_ANCHOR</c>）。</summary>
    /// <remarks>
    /// ⚠️ **§377 时效标注**：<c>C193</c> 的两条路已由用户选定②「宿主显式传入」。
    /// 本字段是宿主解析 <c>--install-anchor</c> 后填进来的值；空串或空白表示「旗标没给」，
    /// 此时由 <c>InstallAnchorSource.Resolve</c> 从进程层 <c>DSH_INSTALL_ANCHOR</c> 取，
    /// 两者都没有就 fail-loud。上游那个模块级常量不是被「算出来」了，
    /// 而是被**配置**取代 —— 不做任何目录推断。
    /// </remarks>
    public required string InstallAnchor { get; init; }

    /// <summary>正在跑的 DSH 版本（上游 <c>getDshRuntimeVersion()</c>）。</summary>
    public required string RuntimeVersion { get; init; }

    /// <summary><c>--patch</c> 覆盖层路径，按 argv 顺序。</summary>
    public IReadOnlyList<string> PatchFiles { get; init; } = [];

    /// <summary>这次调用的内层参数（经 <c>ctx.cmdlineArgs</c> 交给树）。</summary>
    public IReadOnlyList<string> Args { get; init; } = [];

    /// <summary>应用自有的 profile 与它独立的安装回退。</summary>
    public ResolvedProfileRuntime? ResolvedProfile { get; init; }

    /// <summary>启动前用这个出厂模板整份替换 profile。</summary>
    public string? FromDefaultProfile { get; init; }

    /// <summary>应用方自带的包管理器（只作用于包操作）。</summary>
    public ProfilePnpmInvocation? PackageManager { get; init; }

    /// <summary>harness home；为空时现取 <see cref="HomePath.ResolveDshHome"/>。</summary>
    public string? Home { get; init; }

    /// <summary>解析相对覆盖层的基目录（上游 <c>process.cwd()</c>）；为空时现取。</summary>
    public string? Cwd { get; init; }
}

/// <summary>一次启动的可换接缝；省略即接真进程与真磁盘。</summary>
/// <remarks>
/// <para>
/// <b>为什么要一整包接缝。</b> 上游这个函数直接摸五样进程面：<c>process.on</c> 两个信号、
/// <c>process.stderr</c>、<c>process.cwd()</c>、<c>process.env</c>、<c>process.exit</c>，
/// 还直接调 <c>boot()</c> 与 <c>installProxyFromEnvironment()</c>。它的 spec 一份都没有
/// （整条路径只在 <c>bin.ts</c> 里被真进程间接走到），所以本仓的判据只能靠**换掉这几样**来造：
/// 假信号源能让"收到 SIGTERM 之后不许提交"变成一条可跑的用例，而真发 SIGTERM 会把测试主机打死。
/// </para>
/// <para>
/// <b>默认值必须是产品路径。</b> 每个可空项省略时接真实现（真注册、真退出、真启动）；
/// 把默认值写成"什么都不做"会让产品在测试之外静默空转——那正是这一层最坏的失效方式（还是绿的）。
/// </para>
/// </remarks>
public sealed record RunProfileSeams
{
    /// <summary>插件名解析表；启动会往里注册两个内置插件，所以必须是可写的那一种。</summary>
    public required PluginTable Plugins { get; init; }

    /// <summary>读配置与补丁用的文件系统；省略用真磁盘。</summary>
    public IFileSystem Files { get; init; } = new PhysicalFileSystem();

    /// <summary>读文件时间戳用的时钟；省略用系统时钟。</summary>
    public IClock Clock { get; init; } = new SystemClock();

    /// <summary>进程信号源；省略接真信号。</summary>
    public IProcessSignals Signals { get; init; } = SystemSignals.Instance;

    /// <summary>失败即退的进程面；省略接真进程。</summary>
    public FailLoudProcess? FailLoudProcess { get; init; }

    /// <summary>强退动作；省略用 <see cref="Environment.Exit(int)"/>。</summary>
    public Action<int>? ForceExit { get; init; }

    /// <summary>记录自然结束码；省略写 <see cref="Environment.ExitCode"/>。</summary>
    public Action<int>? Complete { get; init; }

    /// <summary>体面拆除的宽限期（毫秒）。</summary>
    public int ShutdownTimeoutMs { get; init; } = ProcessShutdown.TimeoutMs;

    /// <summary>装上出站代理；省略用 <see cref="ProcessProxyInstall"/>。</summary>
    public Func<IProxyEnvironment, Action<string>, IDisposable>? InstallProxy { get; init; }

    /// <summary>把树拉起来；省略用 <see cref="Boot.RunAsync"/>。</summary>
    public Func<BootOptions, Task<Context>>? Boot { get; init; }

    /// <summary>代理诊断的去处（上游写 <c>stderr</c>）；省略用 <see cref="Console.Error"/>。</summary>
    public TextWriter? Diagnostics { get; init; }

    /// <summary>启动期告警的去处；省略走 <see cref="BootOptions.Warn"/> 的默认（标准错误）。</summary>
    public Action<string>? Warn { get; init; }
}

/// <summary>一次成功启动的结果（上游返回的 <c>{ ctx, shutdown }</c>）。</summary>
/// <param name="Ctx">沉下来的根上下文。</param>
/// <param name="Shutdown">退出控制器（应用自己的退出请求走它）。</param>
public sealed record RunProfileResult(Context Ctx, IProcessShutdown Shutdown);

/// <summary>进程信号源（上游 <c>process.on('SIGTERM' | 'SIGINT')</c>）。</summary>
/// <remarks>
/// <b>做成接缝的理由只有一个：真信号没法在测试里发。</b> 往测试主机发 SIGTERM 会把它打死，
/// 而这一层最要紧的两条判据恰恰在信号上（"收到信号之后不许提交"、"两个信号的退出码不同"）。
/// </remarks>
public interface IProcessSignals
{
    /// <summary>挂一个处理函数。</summary>
    /// <param name="signal">要听的信号。</param>
    /// <param name="onSignal">收到之后做什么。</param>
    /// <returns>摘掉这个处理函数的句柄。</returns>
    IDisposable Register(PosixSignal signal, Action onSignal);
}

/// <summary>接真信号的实现。</summary>
/// <remarks>
/// <para>
/// <b><c>Cancel = true</c> 是必须的，不是保险。</b> 上游 <c>process.on('SIGTERM')</c> 一装，
/// 默认的"直接终止"就被顶掉了；而 .NET 的 <see cref="PosixSignalRegistration"/> 是在**默认动作之前**
/// 跑回调——不设 <see cref="PosixSignalContext.Cancel"/>，进程会在回调返回后立刻死掉，
/// 于是体面拆除（拆树、释放代理）一次都跑不到，用户看到的症状是"Ctrl-C 之后什么都没打印"。
/// </para>
/// <para>
/// <b>两个信号在 Windows 上也注册得上。</b> <see cref="PosixSignal"/> 把 SIGINT/SIGTERM 映射到
/// 控制台事件；映射不到的那种（比如 SIGQUIT 的某些情形）不在这一层要管的范围内。
/// </para>
/// </remarks>
internal sealed class SystemSignals : IProcessSignals
{
    /// <summary>唯一实例（无状态）。</summary>
    internal static readonly SystemSignals Instance = new();

    /// <inheritdoc />
    public IDisposable Register(PosixSignal signal, Action onSignal)
    {
        ArgumentNullException.ThrowIfNull(onSignal);

        return PosixSignalRegistration.Create(signal, context =>
        {
            context.Cancel = true;
            onSignal();
        });
    }
}

/// <summary>
/// 把一次 profile 调用从头跑到尾（上游 <c>apps/cli/src/profile-boot.ts</c> 的 <c>runProfile</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>顺序是这一层唯一真正的复杂度，四处都承重：</b>
/// ① **代理在任何条目挂载之前装上**——Node 的 <c>fetch</c> 自己不看代理环境，晚一步就有一批
/// 请求直连出去；② **信号从启动窗口一开始就接管**，不是等 <c>boot()</c> 回来才装：
/// 一个先起来的 provider 可能在兄弟行还没挂完时就把消息发出去了；③ **就绪闩最后才提交**，
/// 且提交要同时满足"没被信号掐掉、根 fiber 是 Active、loader 还在服务表里"；
/// ④ **清理按"先拆树、后拆代理"**，两件都失败才聚合成一条。
/// </para>
/// <para>
/// <b>失败路径不吞原错误。</b> 启动抛了就先拆一遍，拆也抛了才把两条聚合成
/// <c>dsh: profile startup and cleanup failed</c>；拆成功则**原样重抛**那条启动错误
/// （保留它的栈——用户要看的是一开始坏在哪）。
/// </para>
/// </remarks>
public static partial class ProfileBoot
{
    /// <summary>清理阶段的聚合消息（上游字的字面量）。</summary>
    public const string CleanupFailureLabel = "dsh: profile cleanup failed";

    /// <summary>启动与清理都失败时的聚合消息。</summary>
    public const string StartupAndCleanupFailureLabel = "dsh: profile startup and cleanup failed";

    /// <summary>profile 上下文的服务名（上游 <c>hostCtx.provide('profileContext', …)</c>）。</summary>
    public const string ProfileContextService = "profileContext";

    /// <summary>跑一次完整的 profile 启动。</summary>
    /// <param name="options">这次启动的输入。</param>
    /// <param name="seams">可换接缝。</param>
    /// <returns>沉下来的根上下文与退出控制器。</returns>
    /// <exception cref="ArgumentNullException">参数为空。</exception>
    /// <exception cref="ProfileAggregateException">启动与清理都失败（两条都带着，消息是那句结论）。</exception>
    /// <exception cref="Exception">启动失败（清理成功时原样上抛）。</exception>
    /// <remarks>
    /// <para>
    /// <b>遥测开关从哪读，是一个刻意的选择。</b> 上游写 <c>process.env.DSH_TELEMETRY_DISABLED</c>——
    /// **只有进程环境**，项目目录里的 <c>.env</c> 说了不算（那是隐私开关，不能让一个仓库里的文件
    /// 把遥测打开）。本仓因此从快照的**进程层**读，而不是 <c>env.Get(...)</c>：
    /// 后者会看见文件层，症状是"某个仓库把开关写进 <c>.env</c> 就关掉了所有人的遥测"。
    /// </para>
    /// <para>
    /// <b>就绪闩的三个条件是"与"，而且第一个条件在信号回调里被置上。</b> 把任一条件写松都会让
    /// 一次被掐掉的启动报成"正常启动"，于是 stdio 应用会在失败之后才开始退。
    /// </para>
    /// </remarks>
    public static async Task<RunProfileResult> RunProfileAsync(
        RunProfileOptions options,
        RunProfileSeams seams)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(seams);
        ArgumentException.ThrowIfNullOrEmpty(options.Profile);
        ArgumentException.ThrowIfNullOrEmpty(options.RuntimeVersion);

        // ⚠️ §377 / C193 路径②：安装锚点只从宿主的显式来源取（旗标值填进本参数，
        // 或进程层的 DSH_INSTALL_ANCHOR），两者都没有就在**这一行** fail-loud。
        // 放在代理安装与 ComposeProfile 之前，是为了让「没配锚点」的报错不带任何
        // 启动副作用；也绝不用程序集基目录去猜发行物布局。
        var installAnchor = InstallAnchorSource.Resolve(options.InstallAnchor, options.Environment);

        // T003：进程启动即固定控制台编码为无 BOM UTF-8，且全仓只在这里接线一次。
        ConsoleEncoding.Apply();

        var diagnostics = seams.Diagnostics ?? Console.Error;
        var installProxy = seams.InstallProxy
            ?? (static (environment, report) => ProcessProxyInstall.FromEnvironment(environment, report));
        var boot = seams.Boot ?? (static bootOptions => Boot.RunAsync(bootOptions));

        // ① 在任何条目挂载之前、在任何东西能发请求之前。从启动快照解析（而不是读当前进程环境），
        //    是为了让 `.env` 层里声明的代理也生效——那是 NODE_USE_ENV_PROXY 做不到的。
        var disposeProxy = installProxy(
            new SnapshotProxyEnvironment(options.Environment),
            message => diagnostics.Write($"{BinName}: {message}\n"));

        // 上游 `const app = {}` + `let disposal`：当前上下文与"拆过了没有"都是这一层的状态。
        Context? app = null;
        Task? disposal = null;
        var disposalGate = new Lock();

        Task DisposeAsync()
        {
            lock (disposalGate)
            {
                return disposal ??= DisposeCoreAsync();
            }
        }

        async Task DisposeCoreAsync()
        {
            var failures = new List<Exception>(2);
            foreach (var release in new Func<Task>[]
            {
                () => app is null ? Task.CompletedTask : app.Fiber.DisposeAsync(),
                () => { disposeProxy.Dispose(); return Task.CompletedTask; },
            })
            {
                try
                {
                    await release().ConfigureAwait(false);
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
            }

            if (failures.Count == 1)
            {
                // 只坏一件：抛它本身（保留它的栈）。上游 `throw failures[0]`。
                ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }

            if (failures.Count > 1)
            {
                throw new ProfileAggregateException(CleanupFailureLabel, failures);
            }
        }

        try
        {
            var composed = ComposeProfile(
                options.Profile,
                options.PatchFiles,
                installAnchor,
                options.RuntimeVersion,
                options.ResolvedProfile,
                options.FromDefaultProfile,
                options.Home,
                BinName,
                diagnostics,
                options.Cwd);

            var appReady = new AppReadyLatch();
            var shutdown = ProcessShutdown.Create(
                DisposeAsync, seams.ForceExit, seams.Complete, seams.ShutdownTimeoutMs);

            // 上游 `new AbortController()` + `interrupt()`：先置位、再请求退出。
            // 顺序反过来会让"已经决定要退"的这一刻里还允许提交。
            using var signalShutdown = new CancellationTokenSource();
            void Interrupt(int code)
            {
                signalShutdown.Cancel();
                shutdown.Interrupt(code);
            }

            // 上游 `process.on('SIGTERM' | 'SIGINT')`。**这两个句柄刻意不摘也不存**：
            // 上游同样从不 `off`——信号处理只在进程活着的这段时间有意义，而"启动成功之后
            // 还留着"正是它要的（Ctrl-C 在第三个小时也要能体面退出）。存下来再在方法返回时
            // `Dispose()` 会让产品在启动成功那一刻就失去信号处理，那是这一层最坏的失效方式。
            _ = seams.Signals.Register(PosixSignal.SIGTERM, () => Interrupt(0));
            _ = seams.Signals.Register(PosixSignal.SIGINT, () => Interrupt(130));

            _ = FailLoud.Install(
                BinName,
                seams.FailLoudProcess,
                async () =>
                {
                    if (app is not null) await app.Fiber.DisposeAsync().ConfigureAwait(false);
                });

            var home = options.Home ?? HomePath.ResolveDshHome();
            var cwd = options.Cwd ?? Directory.GetCurrentDirectory();
            var startedBundles = new List<string>(composed.Profile.Layers.Count);
            foreach (var layer in composed.Profile.Layers) startedBundles.Add(layer.PackageName);

            var profileContext = new ProfileContext
            {
                Name = options.Profile,
                PackageManager = options.PackageManager,
                Dir = composed.Profile.Dir,
                PatchPath = composed.Profile.PatchPath,
                InstallAnchor = options.ResolvedProfile?.InstallAnchor ?? installAnchor,
                Cwd = cwd,
                Home = home,
                StartedBundles = startedBundles.AsReadOnly(),
                Overlays = composed.Overlays,
                TelemetryDisabledEnv = options.Environment
                    .GetFrom("DSH_TELEMETRY_DISABLED", [LaunchEnvironmentSource.Process])?.Value,
                RuntimeVersion = options.RuntimeVersion,
            };

            var ctx = await boot(new BootOptions
            {
                BinName = BinName,
                AbsoluteConfigPath = Path.Join(composed.Profile.Dir, ProfileRootFileName),
                Plugins = seams.Plugins,
                Files = seams.Files,
                Clock = seams.Clock,
                Patches = ProfilePatches.ReadProfilePatches(BinName, profileContext, composed.Profile),
                Profile = profileContext,
                Warn = seams.Warn,
                Prepare = hostCtx =>
                {
                    app = hostCtx;
                    hostCtx.Provide(ProfileContextService, profileContext);

                    // 任何配置条目挂载之前：所有插件从同一份不可变快照里解析启动期环境值。
                    hostCtx.Provide(LaunchEnvironment.ServiceKey, options.Environment);

                    // ⚠️ §370 / `C220`：上游 `await hostCtx.plugin(PluginPackages, { resolution })` 的
                    // 「挂载」这一半在这里落地——把 compose 算出的**同一份** Resolution 挂成服务，
                    // 让 `ctx.get('pluginPackages')` 拿得到。上游
                    // `profile-resolution-service.spec.ts:105` 判的正是「exposes the installed one」。
                    // 不实现 `packageOf`／`replace`／`refresh`：那半依赖 `plugin.ts` 包加载器与
                    // worker resolution（`C229`），本片不写空壳假装移植。
                    _ = new PluginPackages(hostCtx, composed.Resolution);

                    // ⚠️ `C220`：上游在这里还有一句 `await hostCtx.plugin(PluginPackages, { resolution })`。
                    // 那个服务是 `profile-resolution/` 包的入口，本仓没有移植它，也没有消费者
                    // ——`composed.Resolution` 算得出来，但没人读。**这一行是缺的，不是省略的**。
                    // ⚠️ **§370 时效标注**：上面三句是 §356 时点的快照，按 §337 保留作历史。
                    // 「没有消费者／这一行是缺的」已由 §370 收口「挂载并可读」这一支；
                    // 整个 `profile-resolution/` 服务面（`packageOf`／`replace`／`refresh`）
                    // 仍缺，`C220` 因此保持 `gap`。

                    Cmdline.Provide(hostCtx, new CmdlineHost(
                        options.Args,
                        code => { _ = shutdown.ShutdownAsync(code); },
                        appReady.Service));

                    return Task.CompletedTask;
                },
            }).ConfigureAwait(false);

            app = ctx;

            // 三个条件是"与"：被信号掐掉、根 fiber 不是 Active、loader 已经不在服务表里，
            // 任何一条成立都不许提交——提交意味着"启动成功"，而它在那种情况下是假的。
            if (!signalShutdown.IsCancellationRequested
                && ctx.Fiber.State == FiberState.Active
                && ctx.GetService(Loader.ServiceName, strict: false) is not null)
            {
                appReady.Commit();
            }

            return new RunProfileResult(ctx, shutdown);
        }
        catch (Exception error)
        {
            try
            {
                await DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                throw new ProfileAggregateException(StartupAndCleanupFailureLabel, error, cleanupError);
            }

            // 清理成功：原样重抛启动错误（`throw;` 保住它的栈）。
            throw;
        }
    }

    /// <summary>把"启动环境快照"看成代理层要的那个两方法接口（`C221`）。</summary>
    /// <remarks>
    /// <b>上游不需要这一层适配。</b> 它的 <c>LaunchEnvironmentSnapshot</c> 有 <c>get()</c>，
    /// 而 <c>policy.ts</c> 收的就是"有 <c>get</c> 的东西"，结构类型直接对上了。C# 的
    /// <see cref="IProxyEnvironment"/> 是显式接口，于是要一个两行的视图——
    /// 这不是"多一层抽象"，是同一个能力在两种类型系统里的最少代价。
    /// </remarks>
    private sealed class SnapshotProxyEnvironment(LaunchEnvironmentSnapshot snapshot) : IProxyEnvironment
    {
        /// <inheritdoc />
        public string? Get(string name) => snapshot.Get(name)?.Value;
    }
}

/// <summary>聚合多条失败，但**消息就是给定的那一句**（上游 <c>new AggregateError(errors, label)</c>）。</summary>
/// <remarks>
/// <para>
/// <b>不能直接用 <see cref="AggregateException"/> 的带消息构造：它会把每个内层消息追加进自己的
/// <c>Message</c>。</b> <c>new AggregateException("a", one, two).Message</c> 是
/// <c>"a (one) (two)"</c>——上游的 <c>AggregateError</c> 保持传入的那一句，多出来的括号会跟着
/// fail-loud 打进 stderr，于是用户看到的头条变成"启动和清理都失败了（树炸了）（代理放不掉）"，
/// 而**这句话本来只该是结论**；内层两条在 <see cref="AggregateException.InnerExceptions"/> 里。
/// </para>
/// <para>
/// 与 <c>StartupAudit</c> 里的 <c>ActivationAggregateException</c> 同因同法：
/// 凡消息会进用户诊断的聚合，都要把消息钉住。
/// </para>
/// </remarks>
public sealed class ProfileAggregateException : AggregateException
{
    private readonly string _message;

    /// <summary>把若干条失败聚合成一条，消息原样保留。</summary>
    /// <param name="message">给用户看的那一句结论。</param>
    /// <param name="failures">内层失败，按发生顺序。</param>
    public ProfileAggregateException(string message, IEnumerable<Exception> failures)
        : base(message, failures) => _message = message;

    /// <summary>把两条失败聚合成一条，消息原样保留。</summary>
    /// <param name="message">给用户看的那一句结论。</param>
    /// <param name="first">第一条失败。</param>
    /// <param name="second">第二条失败。</param>
    public ProfileAggregateException(string message, Exception first, Exception second)
        : base(message, first, second) => _message = message;

    /// <inheritdoc />
    public override string Message => _message;
}
