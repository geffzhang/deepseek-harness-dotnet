namespace Dsh.WorkingDirectory;

using Dsh.Infra;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 会话工作目录的家（上游 <c>ctx.workingDirectory</c>）：部署级后备目录 ＋
/// 在构造期把 <c>workingDirectory</c> 投影单元真正注册进 <c>sessionProjections</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 【§725】业务半边已落齐：</b> <see cref="Ensure"/>／<see cref="Set"/>／构造期上下文贡献
/// 与装配期前置钩子共用同一份投影状态；存在性校验用同步 <see cref="IFileSystem"/> 表达上游
/// <c>fs.resolve/stat/processPath</c> 的可观察后果，逐会话串行用会话对象上的弱键门。
/// </para>
/// <para>
/// <b>⚠️ 接缝仍由适配层提供。</b> 工具层只交一个 <c>object</c> 作用域键，服务本体刻意不认识代理类型；
/// <c>Dsh.AgentLoop</c> 的 <c>AgentWorkingDirectorySeam</c> 负责还原代理／会话后调用这里，
/// 并把通知投进代理 inbox。依赖方向因此始终是「上层 → 本服务」，不产生反向边。
/// </para>
/// <para>
/// <b>注册是一次 effect，而且 <c>caller</c> 必须是插件自己的上下文。</b> 漏掉 <c>ctx</c>
/// 这一格，卸载工作目录插件之后 <c>workingDirectory</c> 这个键还会留在快照里，客户端会
/// 继续读到一个"能力已经不存在"的值（<c>C233</c> 的同款理由）。
/// </para>
/// </remarks>
public sealed class WorkingDirectoryService
{
    /// <summary>服务名（<c>ctx.get('workingDirectory')</c>），沿用上游字面量。</summary>
    public const string ServiceName = "workingDirectory";

    /// <summary>配置键（上游 <c>Config.defaultDirectory</c>）。</summary>
    public const string DefaultDirectoryKey = "defaultDirectory";

    /// <summary>相对部署默认的加载期拒绝文案（上游 <c>index.ts:78</c> 逐字）。</summary>
    public const string RelativeDefaultMessage =
        "working-directory: defaultDirectory must be absolute";

    /// <summary>配置里这一格不是字符串时的拒绝文案。</summary>
    public const string NonStringDefaultMessage =
        "working-directory: defaultDirectory must be a string";

    /// <summary>投影状态形状坏掉时的拒绝文案（schema 之外的一层保险）。</summary>
    public const string BadStateMessage =
        "working-directory projection state must be an absolute path string or null";

    /// <summary>投影注册表缺席时的加载期拒绝文案。</summary>
    public const string MissingProjectionsMessage =
        "working-directory requires the sessionProjections service; load SessionProjectionRegistry first";

    /// <summary>运行时上下文的名字（上游 <c>name: 'working-directory:current'</c>）。</summary>
    public const string ContextName = "working-directory:current";

    /// <summary>同步文件系统服务的注册名（上游 <c>ctx.fs</c> 的可观察半边）。</summary>
    public const string FileSystemServiceName = "files";

    /// <summary>插件卸载时中止在做的事，与上游 <c>working-directory service disposed</c> 逐字一致。</summary>
    public const string DisposedReason = "working-directory service disposed";

    /// <summary>普通变更通知的模板（上游 <c>index.ts:197-200</c>，路径走 JSON.stringify 形状）。</summary>
    public static string ChangedNotice(string previous, string directory) =>
        $"The working directory changed from {Quote(previous)} to {Quote(directory)}.";

    /// <summary>目录消失后恢复的通知模板（上游 <c>index.ts:194-196</c>）。</summary>
    public static string UnavailableNotice(string previous, string directory) =>
        $"The working directory {Quote(previous)} is unavailable. The working directory is now {Quote(directory)}.";

    private static string Quote(string value) => SessionJsonText.Render(new SessionJsonString(value));

    /// <summary>
    /// 作为 cordis 插件加载（上游 <c>static inject = ['fs', 'sessionProjections', 'systemPrompt']</c>
    /// 里本片只用到第二格）。
    /// </summary>
    /// <remarks>
    /// <b>配置校验整趟放在构造里，不挂 <c>Plugin.Config</c>。</b> §369 的实测教训：把
    /// <c>Node</c> 挂给内核会与 <c>Fiber.ResolveConfig</c> 的规范化撞上；这里配置只有一格
    /// 可选字符串，先由 <see cref="ParseDefaultDirectory"/> 读出来再进构造，坏值一样是在
    /// <c>AwaitAsync()</c> 的装载期抛出，而不是等到第一次读。
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new WorkingDirectoryService(ctx, ParseDefaultDirectory(config));
            return Effect.None.Instance;
        },
        "working-directory",
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SessionProjectionRegistry.ServiceName] = null,
        });

    private readonly Context _ctx;
    private readonly SessionProjectionRegistry _projections;
    private readonly AbortController _lifecycle = new();

    // `AbortSignal.Any` 需要一个永不中止的第二侧；这个控制器不挂在任何外部源上。
    private readonly AbortController _never = new();

    // 上游 `WeakMap<Session, Promise>`：按会话串行，**弱持有**，会话走了锁也跟着走。
    // 本仓 ensure/set 是同步的，于是用同一把 per-session 门代替 Promise 队列——
    // 并发进来的第二次调用会排在第一次之后，相对路径按第一次提交后的目录解析。
    private readonly ConditionalWeakTable<Session, object> _gates = new();

    /// <summary>构造服务、提供成 <c>workingDirectory</c>，并注册本域的投影单元。</summary>
    /// <param name="ctx">挂载上下文；服务与这次注册的生命周期都跟着它的 fiber。</param>
    /// <param name="defaultDirectory">部署级后备目录；缺省用进程当前目录。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">后备目录不是绝对路径，或投影注册表没装。</exception>
    /// <remarks>
    /// <b>顺序照抄上游 <c>constructor</c>：先落定默认目录，再 <c>Provide</c>、注册单元，最后贡献上下文。</b>
    /// 把注册挪到校验前面，一次坏配置会留下一个已经注册好的单元，撤销它就得靠 fiber 回滚，
    /// 而那条路径没有判据（<c>SandboxPolicyService</c> 的同款取舍）。
    /// </remarks>
    public WorkingDirectoryService(Context ctx, string? defaultDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;

        var directory = defaultDirectory ?? Environment.CurrentDirectory;
        if (!SessionFormatPaths.IsAbsolute(directory))
        {
            throw new InvalidOperationException(RelativeDefaultMessage);
        }

        DefaultDirectory = directory;

        // 服务自身跟着本插件的 fiber 卸载，句柄不需要留：cordis 的 Provide 已经把它登记成 effect。
        ctx.Provide(ServiceName, this);

        _projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException(MissingProjectionsMessage);

        _ = _projections.Register(WorkingDirectoryProjectionUnit.Instance, ctx);

        // 上游 constructor 的第三格：`ctx.systemPrompt.context({ name, order, required, interpolate, text })`。
        // ⚠️ 只落这一格；`:97-110` 那条 `system-prompt/assemble` 前置钩子要在装配期 `ensure`
        // （`fs.resolve/stat`）并覆写正文，本仓那层服务还缺（见 `N024`／`N025`），不硬接。
        Contribute(ctx);

        // 上游 `:111-114` 的销毁 effect：先中止生命周期信号。
        // 本仓操作是同步的，没有 Promise 队列可 drain，中止之后新的调用一律 fail-loud。
        _ = ctx.Effect(
            () => new Effect.Disposer(() =>
            {
                _lifecycle.Abort(DisposedReason);
                return default;
            }),
            "working-directory/lifecycle");

        // 上游 `:97-110` 的 `system-prompt/assemble` 前置钩子（prepend: true）。
        // ⚠️ 只有装了文件系统的部署才挂：上游 inject 里 fs 是必填，本仓为了不破坏
        //    「只读投影」的装配形状，选择「有 fs 才挂真钩子」。缺 fs 时保持 §405 的贡献半边。
        if (ctx.Get<IFileSystem>(FileSystemServiceName, strict: false) is { } fileSystem)
        {
            _ = ctx.On(PromptService.AssembleEvent, args => OnAssemble(args, fileSystem), prepend: true);
        }
    }

    /// <summary>没有会话原始项目目录时用的绝对后备根（上游 <c>readonly defaultDirectory</c>）。</summary>
    public string DefaultDirectory { get; }

    /// <summary>造那条运行时上下文的正文（上游 <c>contextText(session)</c>）。</summary>
    /// <param name="directory">这次装配读到的有效绝对目录。</param>
    /// <returns>逐字的上游句子，含 <c>JSON.stringify</c> 形状的双引号与句点。</returns>
    /// <remarks>
    /// <b>引号走 <c>SessionJsonText.Render</c>，不用 <c>JsonSerializer.Serialize</c>。</b>
    /// §199／`C295` 的实测：后者当场两条 AOT 诊断，且默认编码器把非 ASCII 转成
    /// <c>\uXXXX</c>、宽松编码器把孤立代理项换成 U+FFFD，都与 <c>JSON.stringify</c> 的
    /// ES2019 well-formed 规则不同。这里复用仓内手写的线格式渲染器，零新增依赖。
    /// </remarks>
    public static string ContextText(string directory) =>
        "Current working directory: " + SessionJsonText.Render(new SessionJsonString(directory)) + ".";

    /// <summary>读这个会话的有效目录，不做文件系统 I/O（上游 <c>get(session)</c>）。</summary>
    /// <param name="session">要读的会话。</param>
    /// <returns>最后一条已记录的目录；没有记录时用 <see cref="DefaultDirectory"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">投影状态不是绝对路径字符串。</exception>
    /// <remarks>
    /// <b><c>??</c> 在这一层，不在单元里。</b> 上游 <c>stateOf(...) ?? defaultDirectory</c>：
    /// 单元只回答"这个会话有没有被显式记录过"，部署默认是服务的层。键被卸载后
    /// <c>TryGetState</c> 返回 <see langword="false"/>，与"没记录"同样落回后备值 ——
    /// 上游 <c>stateOf</c> 在那里返回 <c>undefined</c>，后果一致。
    /// </remarks>
    public string Get(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (!_projections.TryGetState(session, WorkingDirectoryProjectionUnit.ProjectionKey, out var state))
        {
            return DefaultDirectory;
        }

        if (state is null)
        {
            return DefaultDirectory;
        }

        if (state.GetValueKind() != JsonValueKind.String)
        {
            throw new InvalidOperationException(BadStateMessage);
        }

        return state.GetValue<string>();
    }

    /// <summary>
    /// 确认会话的当前目录真的存在；不存在时恢复到原始项目并提交一条耐久变更（上游 <c>ensure</c>）。
    /// </summary>
    /// <param name="session">要确认的会话。</param>
    /// <param name="fileSystem">用来判目录是否存在的文件系统。</param>
    /// <param name="signal">调用方的中止信号；<see langword="null"/> 表示只有生命周期信号。</param>
    /// <param name="notify">真的发生恢复时投出去的通知；<see langword="null"/> 表示不投。</param>
    /// <returns>确认过（或恢复后）的绝对目录。</returns>
    /// <remarks>
    /// <b>不另造目录状态。</b> 这里的每一步都读写 <see cref="Get"/> 那份投影；目录消失时
    /// 恢复的目标是会话头里的原始项目（没有头则用部署后备），不是凭空造一个新目录。
    /// 会话还没有显式记录且当前目录在场时，上游会补一条 change 事件把默认值落进日志；
    /// 这一格也照做，于是「没有 header 的会话」在重放后拿到同一个目录。
    /// </remarks>
    public string Ensure(
        Session session,
        IFileSystem fileSystem,
        AbortSignal? signal = null,
        Action<string>? notify = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(fileSystem);

        return Serialize(session, signal, control =>
        {
            var current = Get(session);
            if (DirectoryExists(current, fileSystem, control))
            {
                if (IsUnrecorded(session))
                {
                    // 没有显式记录时把默认值落进日志；**不投通知**——这不是一次用户发起的切换。
                    session.Append(new WorkingDirectoryChangeEvent(current));
                }

                return current;
            }

            var original = session.Header.Cwd ?? DefaultDirectory;
            var restored = RequireDirectory(original, original, fileSystem, control);
            Commit(session, restored, recovered: true, control, notify);
            return restored;
        });
    }

    /// <summary>
    /// 改这个会话的工作目录（上游 <c>set(agent, path)</c> 的路径与提交两半）。
    /// </summary>
    /// <param name="session">要改的会话。</param>
    /// <param name="path">绝对路径，或相对于它当前目录的路径。</param>
    /// <param name="fileSystem">用来判"这个路径是不是一个已存在的目录"。</param>
    /// <param name="notify">目录真的变了时，把那条给用户看的通知投出去；<see langword="null"/> 表示不投。</param>
    /// <returns>提交之后的绝对目录。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> 为空。</exception>
    /// <exception cref="InvalidOperationException">目标不是一个已存在的目录。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 四道门，顺序照抄上游 <c>set</c>：</b>
    /// </para>
    /// <list type="number">
    /// <item><b>空路径直接拒</b>（上游：<c>cd must not be empty</c>）。一个空串会解析成
    /// 当前目录——于是"改到当前目录"看起来成功，而用户以为自己输了东西。</item>
    /// <item><b>必须是一个已存在的目录</b>（上游 <c>directory does not exist</c>）。
    /// 接受一个不存在的路径会让后续每一步都在一个不存在的地方工作。</item>
    /// <item><b>与当前目录相同 ⇒ 什么都不做</b>（上游：<c>if (previous === directory) return</c>）。
    /// **不写事件、不投通知**——一次"改到原地"不是一次变更，记下来只会让日志里多一条
    /// 没有信息量的记录，并让模型以为环境变了。</item>
    /// <item><b>先写事件、再投通知</b>。顺序不能反：通知说"目录变成了 X"，
    /// 而如果事件没落盘，重启后的投影仍是旧值、通知却已经在历史里了。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ <paramref name="fileSystem"/> 是参数，不是从上下文取的。</b> 本服务现有的构造函数
    /// 不依赖文件系统（<see cref="Get"/> 只读投影），把 <c>IFileSystem</c> 塞进构造函数会让
    /// 每一个只用 <c>Get</c> 的装配点都被迫提供它。显式传参让"只有真的改目录的人才需要给文件系统"
    /// 这件事写在签名上。
    /// </para>
    /// <para>
    /// <b>⚠️ <paramref name="notify"/> 是委托而不是 <c>IAgent</c>。</b> 上游的 <c>commit</c> 里
    /// 用 <c>createUserMessage</c> + <c>agent.followup</c> 投一条消息；本仓会话与代理是分开的
    /// （<see cref="Session"/> 在这里、代理在 <c>AgentRegistry</c>），而这一层不认识代理。
    /// 于是把"怎么投"交给调用方——**本服务只负责"要不要投"和"投什么"**。
    /// </para>
    /// </remarks>
    public string Set(
        Session session,
        string path,
        IFileSystem fileSystem,
        Action<string>? notify = null,
        AbortSignal? signal = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(fileSystem);

        // ① 空路径。
        if (path.Length == 0)
        {
            throw new ArgumentException("working-directory: cd must not be empty", nameof(path));
        }

        return Serialize(session, signal, control =>
        {
            var previous = Get(session);

            // ②③ 相对路径按**当前**目录解析，而且必须是一个已存在的目录。
            var resolved = RequireDirectory(path, previous, fileSystem, control);

            // ④⑤ 改到原地什么也不写；真变更先落事件、再投通知。
            Commit(session, resolved, recovered: false, control, notify);
            return resolved;
        });
    }

    /// <summary>按会话串行一次操作；两道中止检查分别在进门前与拿到门之后。</summary>
    /// <remarks>
    /// <b>上游的 <c>pending</c> 存的是吞掉 rejection 的 Promise</b>，于是前一次失败不会毒化队列；
    /// 本仓锁的 <c>finally</c> 天然做到同一件事。用的是会话对象上的弱键，不延长会话生命。
    /// </remarks>
    private T Serialize<T>(Session session, AbortSignal? caller, Func<AbortSignal, T> action)
    {
        using var link = AbortSignal.Any(_lifecycle.Signal, caller ?? _never.Signal);
        link.Signal.ThrowIfAborted();

        var gate = _gates.GetValue(session, static _ => new object());
        lock (gate)
        {
            // 排队期间也可能被中止：上游在 action 之前再查一次，这里照做。
            link.Signal.ThrowIfAborted();
            return action(link.Signal);
        }
    }

    private static bool DirectoryExists(string path, IFileSystem fileSystem, AbortSignal signal)
    {
        signal.ThrowIfAborted();
        return fileSystem.DirectoryExists(path);
    }

    /// <summary>解析一个请求路径并要求它已经是目录；错误消息用的是**原请求**字符串。</summary>
    private static string RequireDirectory(
        string request, string cwd, IFileSystem fileSystem, AbortSignal signal)
    {
        signal.ThrowIfAborted();
        var resolved = WorkspacePath.ResolveWorkspacePath(cwd, request);
        if (!fileSystem.DirectoryExists(resolved))
        {
            throw new InvalidOperationException(
                "working-directory: directory does not exist: " + Quote(request));
        }

        signal.ThrowIfAborted();
        return resolved;
    }

    /// <summary>这个会话有没有显式提交过目录（<c>null</c> 态＝没有 header 也没有 change）。</summary>
    private bool IsUnrecorded(Session session) =>
        _projections.TryGetState(session, WorkingDirectoryProjectionUnit.ProjectionKey, out var state)
        && state is null;

    /// <summary>先写耐久事件，再投通知；同目录两者都跳过；通知失败只记日志、不回滚。</summary>
    private void Commit(
        Session session,
        string directory,
        bool recovered,
        AbortSignal signal,
        Action<string>? notify)
    {
        signal.ThrowIfAborted();
        var previous = Get(session);
        if (string.Equals(previous, directory, StringComparison.Ordinal))
        {
            return;
        }

        session.Append(new WorkingDirectoryChangeEvent(directory));

        var text = recovered ? UnavailableNotice(previous, directory) : ChangedNotice(previous, directory);
        try
        {
            notify?.Invoke(text);
        }
        catch (Exception error)
        {
            _ctx.Logger.Log(
                LogLevel.Warning,
                $"working-directory: committed {Quote(directory)}, but could not queue its notice: {error}");
        }
    }

    /// <summary>
    /// 同步版的 <c>system-prompt/assemble</c> 前置钩子：先 ensure，再让下游跑，
    /// 最后按当前投影刷新（或补回）那条 required 上下文。
    /// </summary>
    private object? OnAssemble(object?[] args, IFileSystem fileSystem)
    {
        var next = args.Length > 0 ? args[^1] as Func<object?> : null;
        var assembly = args.Length > 0 ? args[0] as PromptAssembly : null;
        if (assembly is null
            || args.Length < 2
            || args[1] is not AssembleContext context
            || context.Agent is not { } subject)
        {
            return next?.Invoke() ?? assembly;
        }

        var controller = new AbortController();
        using var registration = context.Signal is { CanBeCanceled: true } token
            ? token.Register(() => controller.Abort(new OperationCanceledException(token)))
            : default;
        Ensure(subject.Session, fileSystem, controller.Signal);

        var transformed = next?.Invoke() is PromptAssembly result ? result : assembly;
        var refreshed = new AssembledContext
        {
            Name = ContextName,
            Text = ContextText(Get(subject.Session)),
            Interpolate = false,
        };
        var index = transformed.Contexts.FindIndex(
            entry => string.Equals(entry.Name, ContextName, StringComparison.Ordinal));
        if (index < 0)
        {
            transformed.Contexts.Insert(0, refreshed);
        }
        else
        {
            transformed.Contexts[index] = refreshed;
        }

        return transformed;
    }

    /// <summary>把本域的运行时上下文贡献给 <c>systemPrompt</c>。</summary>
    /// <param name="ctx">装载本插件的上下文。</param>
    /// <remarks>
    /// <para>
    /// <b>两条触发路径、一个动作（<c>C294</c> 的同款取舍）。</b> 本仓
    /// <c>await ctx.Plugin(...).AwaitAsync()</c> 只等自己那个 fiber，不等 <c>ctx.Inject</c>
    /// 派生出的子 fiber；只挂延迟注入时，「装载完立刻装配」会有一段时间看不到这条上下文
    /// （冷构建首跑 <c>Actual: null</c>、第二跑又绿）。依赖在场就同步贡献，正好是上游
    /// <c>ctx.inject</c> 在依赖已满足时的行为。
    /// </para>
    /// <para>
    /// <b><c>caller</c> 不能省。</b> 这条注册要跟着插件自己的 fiber 卸载；用默认全局层的话，
    /// 卸载工作目录插件之后模型还会继续收到一条「能力已经不存在」的当前目录。
    /// </para>
    /// </remarks>
    private void Contribute(Context ctx)
    {
        if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is not null)
        {
            ContributeToPrompt(ctx);
            return;
        }

        _ = ctx.Inject(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [PromptService.ServiceName] = null,
            },
            (scope, _) =>
            {
                ContributeToPrompt(scope);
                return Effect.None.Instance;
            },
            "working-directory/system-prompt");
    }

    private void ContributeToPrompt(Context caller)
    {
        if (caller.Get<PromptService>(PromptService.ServiceName, strict: false) is not { } prompt)
        {
            return;
        }

        _ = prompt.Context(
            new PromptContext
            {
                Name = ContextName,
                Order = prompt.GetContextOrder("WORKING_DIRECTORY"),
                Required = true,
                Interpolate = false,
                // 上游 `text: context => context.agent === undefined ? '' : this.contextText(context.agent.session)`。
                // 没有装配主体时是**空正文**，不是「这条上下文不存在」——`PromptContext` 的契约。
                Text = PromptText.Dynamic(context =>
                    context.Agent is { } subject
                        ? ContextText(Get(subject.Session))
                        : string.Empty),
            },
            caller);
    }

    /// <summary>把装载配置里那一格可选字符串读出来；键的"在不在"与值分开处理。</summary>
    /// <param name="config">原始配置。</param>
    /// <returns>写出来的后备目录；键缺席时是 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">配置不是字典，或这一格不是字符串。</exception>
    private static string? ParseDefaultDirectory(object? config)
    {
        if (config is null)
        {
            return null;
        }

        if (config is not IReadOnlyDictionary<string, object?> fields)
        {
            throw new InvalidOperationException(NonStringDefaultMessage);
        }

        if (!fields.TryGetValue(DefaultDirectoryKey, out var value))
        {
            return null;
        }

        return value is string text
            ? text
            : throw new InvalidOperationException(NonStringDefaultMessage);
    }
}
