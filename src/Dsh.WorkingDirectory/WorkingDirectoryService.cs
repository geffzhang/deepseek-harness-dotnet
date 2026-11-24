namespace Dsh.WorkingDirectory;

using Dsh.Infra;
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
/// <b>⚠️ 【§405】本类又接上第四格：构造期把 <c>working-directory:current</c> 贡献成一条
/// <c>required</c>、<c>interpolate: false</c> 的运行时上下文。</b> 它是纯
/// <see cref="Get"/> 的投影，不碰 <c>fs</c> 也不碰消息源，所以能独立于业务半边落地；
/// 上游 <c>:97-110</c> 那条「装配期 <c>ensure</c> 后覆写正文」的前置钩子仍缺，见 <c>N025</c>。
/// </para>
/// <para>
/// <b>§404 只落服务骨架，不落业务操作。</b> 上游 <c>WorkingDirectoryService</c> 的
/// <c>ensure</c>／<c>set</c>／<c>system-prompt/assemble</c>／切换通知都要
/// <c>ctx.fs.resolve/stat/processPath</c>、<c>working-directory</c> 消息源与逐会话串行器
/// （<c>index.ts:97-222</c>），本仓一个都没有（<c>N024</c>）。这里开口子的只有两格：
/// <see cref="DefaultDirectory"/> 与 <see cref="Get"/>，加上构造期那次 <c>Register</c>。
/// </para>
/// <para>
/// <b>⚠️ 刻意不实现 <c>IWorkingDirectorySeam</c>。</b> 那个接缝的签名是
/// <c>EnsureAsync(object agent, AbortSignal signal)</c>，<c>agent</c> 在工具层只被当作
/// <b>作用域键</b>，服务拿不到它对应的 <c>Session</c>；而 <c>ensure</c> 的全部内容就是
/// "查目录存在、必要时恢复到原始项目并提交一条耐久变更"。现在硬接，只能返回一个
/// 没被检查过的默认目录 —— 那会让 <c>run_code</c> 的响亮失败（§208 三分支）
/// 静默变成一个看似正常的路径。迁移条件写在 <c>N024</c>。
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

    private readonly SessionProjectionRegistry _projections;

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
        Action<string>? notify = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(fileSystem);

        // ① 空路径。
        if (path.Length == 0)
        {
            throw new ArgumentException("working-directory: cd must not be empty", nameof(path));
        }

        var previous = Get(session);

        // ② 解析成绝对路径（相对路径按**当前**目录解析，不是按默认目录）。
        var resolved = WorkspacePath.ResolveWorkspacePath(previous, path);

        // ③ 必须是一个已存在的目录。
        if (!fileSystem.DirectoryExists(resolved))
        {
            throw new InvalidOperationException(
                "working-directory: directory does not exist: " + SessionJsonText.Render(new SessionJsonString(path)));
        }

        // ④ 改到原地 ⇒ 不是一次变更。
        if (string.Equals(previous, resolved, StringComparison.Ordinal))
        {
            return previous;
        }

        // ⑤ 先落事件，再投通知。
        session.Append(new WorkingDirectoryChangeEvent(resolved));

        notify?.Invoke(
            $"The working directory changed from {SessionJsonText.Render(new SessionJsonString(previous))} "
            + $"to {SessionJsonText.Render(new SessionJsonString(resolved))}.");

        return resolved;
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
