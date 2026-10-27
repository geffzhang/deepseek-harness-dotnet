namespace Dsh.Boot.Host;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.Cordis;
using Dsh.HomePaths;
using Dsh.Infra;
using Dsh.Loader;

/// <summary>
/// 一次启动要用到的全部外部接缝（上游 <c>boot</c> 的五个位置参数，加上它从环境里直接取的东西）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么比上游多出四个必填项。</b> 上游在这个函数里直接用 Node 的 <c>fs</c>、<c>Date</c>
/// 与动态 <c>import()</c>；本仓这三样都是接缝（<see cref="Files"/> / <see cref="Clock"/> /
/// <see cref="Plugins"/>），不注入就写不出可判的代码。这不是"设计得更好"，是**同一个行为
/// 在两种语言里的最少依赖集不同**——判据只能打在"给了这份文件内容，它怎么走"上。
/// </para>
/// <para>
/// <b><see cref="Plugins"/> 与 <see cref="HostPlugins"/> 是两件事，不要合并。</b>
/// 前者是装载器解析插件名的**默认**来源（配置文件旁边的那棵树），后者只在"宿主而非配置项目
/// 拥有整套插件"时才换掉（上游的 <c>bareModuleBaseUrl</c>，见 <c>HostResolvedPlugins</c>）。
/// 合并成一个就会让"根 include 与嵌套 include 用不同来源"这件能力消失。
/// </para>
/// </remarks>
public sealed record BootOptions
{
    /// <summary>诊断前缀（上游 <c>binName</c>）；失败消息以它开头。</summary>
    public required string BinName { get; init; }

    /// <summary>要被挂起来的配置文件绝对路径（上游要求调用方已经解析成绝对路径）。</summary>
    public required string AbsoluteConfigPath { get; init; }

    /// <summary>
    /// 插件名解析的**可写**表。启动要往它上面注册两个内置插件（<c>cordis:include</c> 与
    /// <c>cordis:group</c>），所以这里收的是 <see cref="PluginTable"/> 而不是 <see cref="IPluginSource"/>。
    /// </summary>
    /// <remarks>
    /// <b>上游没有这个参数，因为它自己建那张表。</b> <c>ctx.plugin(Loader)</c> 的 Loader 自带
    /// 一个可写的 <c>builtins</c>；本仓的 Loader 接受注入的源（插件怎么解析是宿主的事），
    /// 于是"可写"这件事必须由调用方给到。类型收窄到 <see cref="PluginTable"/> 是刻意的：
    /// 传一个只读源进来，<see cref="RootInclude.MountAsync"/> 会在运行期抛
    /// <c>root include requires a writable plugin table</c>——那是一个**编译期就该拦住**的错。
    /// </remarks>
    public required PluginTable Plugins { get; init; }

    /// <summary>读配置与补丁用的文件系统。</summary>
    public required IFileSystem Files { get; init; }

    /// <summary>读文件时间戳用的时钟。</summary>
    public required IClock Clock { get; init; }

    /// <summary>根 include 之上再叠的补丁层；空表表示不叠。</summary>
    public IReadOnlyList<PatchOptions> Patches { get; init; } = [];

    /// <summary>
    /// 宿主准备：在 <c>loader</c> 装好之后、配置树任何条目挂载之前跑（上游 <c>prepare</c>）。
    /// </summary>
    /// <remarks>
    /// <b>它跑的位置就是"两个失败标签"的分界线。</b> 在这里抛 ⇒ <c>host preparation failed</c>；
    /// 之后抛 ⇒ <c>plugin tree failed to load</c>。把顺序调换会让一条配置错误被报成宿主故障，
    /// 而用户拿到的建议完全不同。
    /// </remarks>
    public Func<Context, Task>? Prepare { get; init; }

    /// <summary>安装宿主提供的插件源；为空表示根 include 与嵌套 include 用同一张表。</summary>
    public IPluginSource? HostPlugins { get; init; }

    /// <summary>当前 profile；为空表示这不是一次 profile 启动（准入对非 profile 组合没有意见）。</summary>
    public ProfileContext? Profile { get; init; }

    /// <summary>包清单查询；为空时准入不判 <c>engines</c> 与 peers。</summary>
    public PackageManifestLookup? Manifests { get; init; }

    /// <summary>告警去处；为空写标准错误。</summary>
    public Action<string>? Warn { get; init; }
}

/// <summary>
/// 把装载树立起来并等它沉淀（上游 <c>app-boot/src/index.ts</c> 的 <c>boot</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它的返回值有两种含义，调用方要自己分辨。</b> 正常路径给一个跑着的上下文；但如果某个
/// surface 在启动途中把整棵树拆了（用户按了 Ctrl-C、或者进程已经在退出），它<b>照样返回</b>
/// 那个上下文——只是里面已经没有 <c>loader</c> 服务了。上游宁可返回也不断言，因为
/// "应用照用户要求退出了"不是故障；本仓同样返回，判据读的是"服务表里查不到 loader"。
/// </para>
/// <para>
/// <b>两条失败标签的分界点是 <see cref="BootOptions.Prepare"/>。</b> 见那里的 remarks。
/// </para>
/// </remarks>
public static class Boot
{
    /// <summary>提供给加载器上下文的"home 路径拼接"服务名（上游 <c>ctx.provide('dshHomePath', …)</c>）。</summary>
    public const string DshHomePathService = "dshHomePath";

    /// <summary>第一个失败标签：宿主准备阶段抛了。</summary>
    public const string HostPreparationFailed = "host preparation failed";

    /// <summary>第二个失败标签：配置树装载阶段抛了。</summary>
    public const string PluginTreeFailedToLoad = "plugin tree failed to load";

    /// <summary>跑一次启动，等整棵树沉淀下来。</summary>
    /// <param name="options">这次启动的全部接缝。</param>
    /// <returns>
    /// 跑着的根上下文；若树在启动途中被拆掉，返回的那个上下文里<b>没有</b> <c>loader</c> 服务。
    /// </returns>
    /// <exception cref="StartupError">
    /// 有必需条目没激活（消息里列出全部未激活条目），或者禁用表达式抛了。
    /// <see cref="StartupError.Startup"/> 在拆树之后填好。
    /// </exception>
    /// <exception cref="Exception">
    /// 其余失败：先拆掉半成品上下文，再包一句
    /// <c>{binName}: {stage}: {detail}{stack}</c>。
    /// </exception>
    public static async Task<Context> RunAsync(BootOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var ctx = new Context();
        var startupLogs = new List<StartupLogRecord>();

        // 收集器挂在**共享的** LoggerService 上：上游让 `diagnostics.logger` 指向
        // 同一个 logger，于是它在 finally 里被 dispose 时连同 exporter 一起消失。
        // 本仓没有"哪个 context 拥有这个 sink"这一层，移除动作就是那句 dispose 的对应物。
        var removeLogSink = ctx.Logger.AddSink(new StartupLogSink(startupLogs));

        var stage = HostPreparationFailed;

        try
        {
            // 上游 `pathToFileURL(dirname(configPath)).href + '/'`。与准入判定用的是**同一个**
            // 归一化（`RootInclude.BaseUrl`）——两边各写一份的话，准入判的和实际加载的
            // 可能是两个目录，而这类偏差不会报错。
            ctx.BaseUrl = RootInclude.BaseUrl(options.AbsoluteConfigPath);

            // 上游 `ctx.provide('dshHomePath', dshHomePath)`。提供的是**函数**而不是值：
            // 配置表达式里写的是 `dshHomePath('sessions')`，每次调用都要重新解析 home
            // （环境变量可能在两次调用之间被改）。本仓按 `Func<string[], string>` 提供，
            // 与 `HomePath.DshHomePath(params string[])` 逐位对应。
            ctx.Provide(DshHomePathService, (Func<string[], string>)HomePath.DshHomePath);

            ObserveRestarts(ctx);

            var loader = new Loader(ctx, options.Plugins);

            if (options.Prepare is not null)
            {
                await options.Prepare(ctx).ConfigureAwait(false);
            }

            // 从这里起，失败不再是"宿主准备"。
            stage = PluginTreeFailedToLoad;

            var include = await RootInclude.MountAsync(
                loader,
                options.Files,
                options.Clock,
                new RootIncludeMountOptions
                {
                    ConfigPath = options.AbsoluteConfigPath,
                    Patches = options.Patches,
                    Profile = options.Profile,
                    Manifests = options.Manifests,
                    HostPlugins = options.HostPlugins,
                    BinName = options.BinName,
                    Write = options.Warn,
                }).ConfigureAwait(false);

            // 上游 `await ctx.get('loader')?.await()`：**问的是服务表**，不是手里那个对象。
            // 树被拆了服务就没了，此时连"等它沉淀"都不该做——它会一直等下去。
            if (ctx.GetService(Loader.ServiceName, strict: false) is Loader current)
            {
                await current.AwaitAsync().ConfigureAwait(false);
            }

            // 上游 `if (ctx.get('loader') === undefined) return ctx`。
            // 这一问必须发生在 `await()` **之后**：等待期间最后一个条目可能在收尾时把树拆了。
            if (ctx.GetService(Loader.ServiceName, strict: false) is not Loader live)
            {
                return ctx;
            }

            // 审计要认出"承载根配置的那一行"，而它认的是**引用**（id 会撞）。
            // 所以必须从同一个投影器里取——`For` 保证同一个条目给同一个投影，
            // 现造一个包装会让那条判据恒假（原委见 `TreeAuditSource` 的 remarks）。
            var source = live.AsAuditSource();
            await StartupAudit.AuditAsync(
                source,
                options.BinName,
                options.Warn,
                include is null ? null : source.For(include)).ConfigureAwait(false);

            return ctx;
        }
        catch (Exception cause)
        {
            // **先拆，再挂 `Startup`。** 拆树期间插件的异步清理还会写告警与错误。
            //
            // ⚠️ 这个顺序**在本仓不可观测**，别写"先挂就丢日志"——`StartupDiagnostic`
            // 拿的是同一个 `List` 实例（按引用），先挂后挂最后都是同一份内容。
            // 上游也是按引用挂的（`app-boot/src/index.ts:1248` 的 `messages: startupLogs`）。
            // 真正让"清理日志留得住"的是**收集器要活过整棵树**——`removeLogSink()` 在
            // `finally` 里（那是上游 `await diagnostics.fiber.dispose()` 的对应物），
            // 判据是 `StopsCollectingStartupDiagnosticsAfterASuccessfulBoot` 那一条。
            // 顺序照上游写，只因为"拆完再挂"读起来更清楚，不是契约。
            await ctx.Fiber.DisposeAsync().ConfigureAwait(false);

            if (cause is StartupError startup)
            {
                startup.Startup = new StartupDiagnostic(options.AbsoluteConfigPath, startupLogs);
                throw;
            }

            throw Wrap(options.BinName, stage, cause);
        }
        finally
        {
            // 上游 `await diagnostics.fiber.dispose()`。成功启动之后也不再收集：
            // 进程跑到第三个小时时，谁都不想还留着一份"启动期间的告警"在长。
            removeLogSink();
        }
    }

    /// <summary>
    /// 观察 <c>internal/update</c> 里那个被丢弃的重启任务（上游 <c>boot</c> 里那条 <c>ctx.on</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游为什么要挂这一条。</b> 改配置会重启 fiber，重启是个 promise；<c>Fiber.update</c>
    /// 不返回它，于是没人接的 rejection 会变成 unhandled rejection——而 Cordis 的纪律是
    /// "框架内部的失败不能静默消失"。这里把它接过来记进日志，然后<b>不改变瀑布的结果</b>。
    /// </para>
    /// <para>
    /// <b><c>prepend</c> 且返回 <see langword="null"/>。</b> 抢在最前面是为了先拿到那个任务
    /// （后面的钩子可能自己否决掉）；返回 <see langword="null"/> 表示不否决，瀑布继续往下走。
    /// 上游返回 <c>undefined</c>，语义相同。
    /// </para>
    /// <para>
    /// <b>只有 <see cref="TaskContinuationOptions.OnlyOnFaulted"/>。</b> 成功与已取消都不该记日志；
    /// 而"已取消"在 <c>ContinueWith</c> 眼里不算 faulted，于是它天然被排除——
    /// 这比在回调里判 <c>IsCanceled</c> 更不容易写错。
    /// </para>
    /// </remarks>
    private static void ObserveRestarts(Context ctx) =>
        ctx.On(LoaderEvents.InternalUpdate, RestartObserver(ctx.Logger), prepend: true, global: true);

    /// <summary>
    /// 那个接住重启任务的回调本体（抽出来是为了能单独喂它一个失败的任务）。
    /// </summary>
    /// <param name="logger">失败记到哪儿。</param>
    /// <returns>给 <c>internal/update</c> 的监听器。</returns>
    /// <remarks>
    /// <b>抽出来不是为了好看。</b> 这条回调唯一的活是"接住那个没人等的任务"，
    /// 而它要判的东西（faulted 被记、成功与取消不被记）**在整条启动路径上很难造**——
    /// 得先让某次重启真的失败。单独喂它一个 <c>Task.FromException</c> 就够了，
    /// 而那正是"它能被弄红"的前提。
    /// </remarks>
    internal static EventCallback RestartObserver(LoggerService logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        return args =>
        {
            if (args[^1] is Func<object?> next && next() is Task restart)
            {
                _ = restart.ContinueWith(
                    static (task, state) => ((LoggerService)state!).Error(task.Exception!),
                    logger,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted
                        | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            return null;
        };
    }

    /// <summary>
    /// 包一句 <c>{binName}: {stage}: {detail}{stack}</c>，并把原异常留在 cause 上。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>栈取的是最深的那个 cause，不是刚抛的这个。</b> 包装层（比如"必需插件没激活"外面那层）
    /// 的栈指向包装点，指不到出问题的插件；最深那个 cause 的栈才指得到。
    /// </para>
    /// <para>
    /// <b>聚合异常要连每个成员一起展开。</b> 只打聚合自己会得到"聚合失败"一句话，
    /// 而用户要的是"哪一个成员、为什么"。
    /// </para>
    /// </remarks>
    private static Exception Wrap(string binName, string stage, Exception cause)
    {
        var deepest = Deepest(cause);
        var stack = deepest switch
        {
            AggregateException aggregate => AggregateStack(aggregate),
            _ when !ReferenceEquals(deepest, cause) => $"\n{Render(deepest)}",
            _ => string.Empty,
        };

        return new Exception($"{binName}: {stage}: {cause.Message}{stack}", cause);
    }

    /// <summary>沿 cause 链走到最深，遇到聚合异常就停在它身上。</summary>
    /// <remarks>
    /// <para>
    /// <b><see cref="AggregateException"/> 必须特判。</b> 它的 <see cref="Exception.InnerException"/>
    /// 是<b>成员之一</b>（BCL 把它伪装成"唯一的原因"），而上游的 <c>AggregateError</c> 没有
    /// <c>cause</c>——不特判的话，走到聚合上会继续钻进第一个成员，
    /// "展开聚合的每个成员"那条判据就只会看到第一个成员。
    /// </para>
    /// <para>
    /// <b>没有环保护，因为 BCL 造不出环。</b> 上游那里有一个 <c>Set&lt;Error&gt;</c> 兜底，
    /// 因为 JS 的 <c>cause</c> 可以被装成 getter、每次读返回下一个节点，于是能造出自指的链
    /// （上游自己有一条判据专门喂它）。C# 的 <see cref="Exception.InnerException"/> 在构造时
    /// 定格、之后只读，<b>环不可能出现</b>——写一个环保护在这里是**永远跑不到**的代码，
    /// 它会让"我们在防范这个"变成一句没有判据支撑的话。
    /// </para>
    /// </remarks>
    private static Exception Deepest(Exception cause)
    {
        var deepest = cause;

        while (deepest is not AggregateException && deepest.InnerException is { } inner)
        {
            deepest = inner;
        }

        return deepest;
    }

    /// <summary>渲染一个聚合异常：自己一句，然后每个成员各一段。</summary>
    private static string AggregateStack(AggregateException aggregate) =>
        $"\n{Render(aggregate)}\n{string.Join(
            '\n',
            aggregate.InnerExceptions.Select(member => ActivationText.Describe(member)))}";

    /// <summary>渲染一个异常的"栈那一段"：有栈就带栈，没栈退回消息。</summary>
    /// <remarks>
    /// <b>栈被抹掉是真实状态，不是构造出来的。</b> 一个从来没有被 <c>throw</c> 过的异常
    /// 在 C# 里 <see cref="Exception.StackTrace"/> 就是 <see langword="null"/>——
    /// 上游要显式 <c>delete error.stack</c> 才拿得到的状态，这里天生就有
    /// （捕获后又包一层重抛的异常正是这样）。此时退回消息，否则那一段会是空的。
    /// </remarks>
    private static string Render(Exception error) =>
        error.StackTrace is { Length: > 0 } trace ? $"{error.Message}\n{trace}" : error.Message;
}

/// <summary>
/// 把启动期间的告警与错误攒进一个列表（上游 <c>boot</c> 里那个 <c>exporter</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>只要告警与错误。</b> 上游的 exporter 声明了 <c>levels: { default: 2 }</c>（警告及以上），
/// 但真正把它筛窄的是 <c>export</c> 里的 <c>if (type === 'warn' || type === 'error')</c>——
/// 信息级会进 <c>export</c>，只是不被记下。本仓直接在这里筛：<c>LogLevel</c> 只有四个值，
/// 多记一条信息级的启动日志除了把诊断报告撑大之外没有用处。
/// </para>
/// <para>
/// <b>它不改变日志的去向。</b> 这是个旁观者：别的去处照旧收到每一条，
/// 它的存在不应该让任何一条日志消失或换形状。
/// </para>
/// </remarks>
internal sealed class StartupLogSink(List<StartupLogRecord> logs) : ILogSink
{
    private readonly Lock _gate = new();

    /// <inheritdoc />
    public void Write(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var type = entry.Level switch
        {
            LogLevel.Warning => "warn",
            LogLevel.Error => "error",
            _ => null,
        };

        if (type is null)
        {
            return;
        }

        // 上游是单线程事件循环，一个数组 `push` 不需要锁。本仓的拆树是**并发**的
        //（每个 fiber 的清理各自在跑，`RollbackAsync` 之类的还会从别的线程写日志），
        // 而 `List<T>.Add` 不是线程安全的——症状不是崩溃，是**偶尔少一条**
        //（某次失败的启动里少了那句清理告警，判据就成了偶发红）。
        lock (_gate)
        {
            // 上游 `logger.error(error)` 的 args 里就**只有**那个异常；
            // 一句话的告警则是那个字符串。两种形状对应上游的两种调用方式。
            logs.Add(new StartupLogRecord(
                type,
                entry.Error is { } error ? [error] : [entry.Message],
                DateTimeOffset.UtcNow));
        }
    }
}
