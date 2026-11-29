namespace Dsh.Tools;

using System.Runtime.CompilerServices;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Scope;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>注册表的部署配置（上游 <c>ToolRuntime.static Config</c>）。</summary>
/// <param name="Mode">部署默认的呈现形式；省略等于 <see cref="ToolPresentationMode.Native"/>。</param>
/// <param name="MaxParallelSubCalls">一次派发里允许同时跑的嵌套子调用上限；省略等于 10。</param>
public sealed record ToolRuntimeConfig(
    ToolPresentationMode Mode = ToolPresentationMode.Native,
    int MaxParallelSubCalls = 10);

/// <summary>
/// 工具注册表与执行器（上游 <c>ToolRuntime</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片落的是一半：注册表视图 ＋ 执行的第一步。</b> 上游 <c>index.ts</c> 1,993 行里，
/// 注册表（<c>ToolLayer</c> / <c>view()</c> / <c>register</c> / <c>restrict</c> / <c>guard</c> /
/// <c>get</c> / <c>schemas</c> / <c>executionMode</c> / <c>presentAs</c>）约 700 行，
/// 执行管线（pre/guard/around/post/finalize/result 六段 ＋ 六种规范化）约 600 行，
/// PTC 传输与 SDK 投影约 400 行，其余是类型与注释。
/// </para>
/// <para>
/// <b>为什么先落注册表而不是管线。</b> 管线的每一条判据都要"策略 ＋ 审批 ＋ 沙箱 ＋ 调度器"
/// 四样同时在场；注册表的判据只要一个真的 <see cref="Context"/> 加一个提示词服务——
/// 上游 <c>scoped.spec.ts</c> 与 <c>execution-mode.spec.ts</c> 的夹具就是这两样。
/// 于是"可见性"这半边能先被钉住，而 <see cref="ExecuteAsync"/> 这一步只走到
/// "查表 → 调体 → 渲染内容"，**策略链与调度器整段缺席**（`C304`）。
/// </para>
/// <para>
/// <b><c>systemPrompt</c> 是硬依赖，不是可选接缝。</b> 上游写 <c>static inject = ['systemPrompt']</c>，
/// 于是没有提示词服务的进程里这个插件根本不会激活；本仓把同一条写进 <see cref="Plugin"/>
/// 的依赖表，并在构造函数里严格取一次。
/// </para>
/// </remarks>
public sealed class ToolRuntime
{
    /// <summary>服务名（<c>ctx.get('tools')</c>）。</summary>
    public const string ServiceName = "tools";

    /// <summary>PTC 模式保留的传输工具名（上游 <c>RUN_CODE_NAME</c>）。</summary>
    public const string RunCodeName = "run_code";

    /// <summary>审批服务的服务名（上游 <c>ctx.get('approval')</c> 那个名字）。</summary>
    public const string ApprovalServiceName = "approval";

    /// <summary>工作目录服务的服务名（上游 <c>ctx.get('workingDirectory')</c> 那个名字）。</summary>
    public const string WorkingDirectoryServiceName = "workingDirectory";

    /// <summary>
    /// 接缝的独立名字（工具层不认识上层类型，故用字面量）。
    /// 与 <see cref="WorkingDirectoryServiceName"/> 分开：后者是强类型目录服务的名字。
    /// </summary>
    public const string WorkingDirectorySeamName = "workingDirectory.seam";

    /// <summary>沙箱策略服务的服务名（上游 <c>ctx.get('sandboxPolicy')</c> 那个名字）。</summary>
    public const string SandboxPolicyServiceName = "sandboxPolicy";

    /// <summary>主体会话接缝的服务名（上游那一格是 <c>agent.session</c> 属性，见 `C323`）。</summary>
    public const string AgentSessionServiceName = "agentSession";

    /// <summary>主体作用域回收接缝的服务名（上游那一格是 <c>agent.ctx</c> 属性，见 `C338`）。</summary>
    public const string StateOwnerServiceName = "ptcStateOwner";

    /// <summary>调度器那一扇门的服务名（上游 <c>TOOL_RUNTIME_SCHEDULER</c> 这个 symbol 键，`C340`）。</summary>
    public const string SchedulerServiceName = "tools:scheduler";

    /// <summary>作为 cordis 插件加载。</summary>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new ToolRuntime(ctx, ToolRuntimeConfigOf(config));
            return Effect.None.Instance;
        },
        "tools",
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [PromptService.ServiceName] = null,
        });

    private readonly Context _ctx;
    private readonly ScopeLayers<ToolLayer> _layers;
    private readonly ToolPresentationMode _defaultMode;
    private readonly int _maxParallelSubCalls;

    /// <summary>提示词服务（两段贡献都注册在它上面）。</summary>
    /// <remarks>
    /// <b>存一份而不是每次 <c>Get</c>。</b> 构造器已经因为"没有 systemPrompt 就抛"而拿到了它；
    /// 两段分区的正文按调用作用域求值，走的时候还要读 <c>GetSectionOrder</c>（顺序表在同一个
    /// 服务上），于是一个字段比四处 <c>Get</c> 更能表达"这是同一次装配的身份"。
    /// </remarks>
    private readonly PromptService _prompts;

    /// <summary>
    /// 保留的 <c>run_code</c> 传输，第一次要用时才造（上游 <c>ptcTransport</c>）。
    /// </summary>
    /// <remarks>
    /// <b>为什么不进层、也不在构造器里造。</b> 逐代理的限制不许削掉它、作用域注册不许遮蔽它，
    /// 所以它不进任何一层；而"哪些代理会跑 ptc"在构造服务时还不知道，于是它跟着首次
    /// <see cref="View"/> 出现。它是**一份**：同一个进程里所有 ptc 作用域共享同一条桥的记账。
    /// </remarks>
    private ToolDefinition? _ptcTransport;

    /// <summary>哪些结论是注册表自己校验过的，以及它们属于哪一次派发。</summary>
    /// <remarks>
    /// <b>用引用键的弱表，不用值相等。</b> 本仓的结论是记录：两条内容相同的结论会是
    /// <c>Equals</c> 相等的不同实例，而这里要回答的是"**这一条**是不是我造的"。
    /// 弱表同时保证这张账不会把结论留到进程结束。
    /// </remarks>
    private readonly ConditionalWeakTable<object, object> _canonicalResults = new();

    /// <summary>这台注册表的取消登记表（上游 <c>ptc.ts:333</c> 的 <c>const calls = new PtcCalls(ctx)</c>）。</summary>
    /// <remarks>
    /// <b>一台注册表一个，不是每次调用一个。</b> 它按会话记着"谁在飞、谁被取消了还没结算"，
    /// 而"等前驱"这件事只有在**跨调用**时才成立——每次调用新造一个，那张表永远是空的。
    /// </remarks>
    private readonly PtcCalls _calls;

    /// <summary>每个主体已经登记过"环境回收"的运行时（上游 <c>stateOwners</c> 的 <c>WeakMap</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>按"主体 × 提供者"去重，不按主体。</b> 上游是
    /// <c>WeakMap&lt;Agent, WeakSet&lt;PtcRuntime&gt;&gt;</c>：同一个主体装了两个运行时的时候，
    /// 两个运行时的环境各自要被回收一次——按主体去重会让第二个永久留着。
    /// </para>
    /// <para>
    /// <b>弱表是因为寿命由主体决定。</b> 这张表只回答"登记过没有"，不延长任何东西的寿命：
    /// 主体被回收之后这一格自然消失，与它已经销毁的作用域一致。
    /// </para>
    /// </remarks>
    private readonly ConditionalWeakTable<object, HashSet<PtcRuntime>> _stateOwners = new();

    /// <summary>造注册表、把自己提供成服务，并挂上工具声明提供者。</summary>
    /// <param name="ctx">挂载上下文。</param>
    /// <param name="config">已规范化的部署配置。</param>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// <c>maxParallelSubCalls</c> 不是正整数，或提示词服务没装。
    /// </exception>
    /// <remarks>
    /// <b>顺序有讲究：先校验配置，再提供自己，最后挂提供者。</b> 一次坏的
    /// <c>maxParallelSubCalls</c> 必须在"服务已经能被别人取到"之前失败——
    /// 否则会留下一个取到了、但构造没跑完的服务。
    /// </remarks>
    public ToolRuntime(Context ctx, ToolRuntimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);

        if (config.MaxParallelSubCalls < 1)
        {
            throw new InvalidOperationException("maxParallelSubCalls must be a positive integer");
        }

        _ctx = ctx;
        _defaultMode = config.Mode;
        _maxParallelSubCalls = config.MaxParallelSubCalls;
        _layers = new ScopeLayers<ToolLayer>(
            scope => new ToolLayer(scope),
            () => ctx.Emit(ToolEvents.Change));

        // 上游同址（`ptc.ts:333`）：注册表一建就建它，跟着本插件 fiber 生灭。
        // **在 `Provide` 之前**：服务一旦能被取到，它就必须是完整的。
        _calls = new PtcCalls(ctx);

        ctx.Provide(ServiceName, this);

        // 调度器那扇门（上游 `TOOL_RUNTIME_SCHEDULER` 这个 symbol 键）。**在 `Provide` 之后**：
        // 它只是同一组能力的另一种视图，取到它就等于取到运行时。
        ctx.Provide(SchedulerServiceName, new ToolSchedulerSeam(this));

        _prompts = ctx.Get<PromptService>(PromptService.ServiceName)
            ?? throw new InvalidOperationException(
                "tools requires the systemPrompt service; load SystemPrompt first");

        // caller: ctx —— 这条注册跟着本插件的 fiber 走，卸载时一起消失。
        _ = _prompts.Tools(context => WireSchemas(context.Scope), ctx);

        // 提示词贡献的两段（上游构造器末尾那三行）。**只在部署默认不是 native 时全局注册**：
        // 一个在 native 部署下自选 ptc 的作用域由 `PresentAs` 自己再注册一份（§229）——那时
        // 它看到的是**自己的**那一份，而全局这两段的正文按调用作用域求值、对 native 返回空串。
        if (_defaultMode != ToolPresentationMode.Native)
        {
            _ = _prompts.Section(CollapseSection(), ctx);
            _ = _prompts.Section(SdkSection(), ctx);
        }
    }

    /// <summary>部署默认的呈现形式（作用域覆盖之下的那一层）。</summary>
    public ToolPresentationMode DefaultMode => _defaultMode;

    /// <summary>一次派发里允许同时跑的嵌套子调用上限。</summary>
    public int MaxParallelSubCalls => _maxParallelSubCalls;

    /// <summary>把注册表绑定到某个调用方上下文上，得到上游 <c>ctx.tools</c> 的替身。</summary>
    /// <param name="caller">调用方的上下文（通常就是当前插件的 <c>ctx</c>）。</param>
    /// <returns>四个写入口都预先绑好 <paramref name="caller"/> 的视图。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="caller"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么需要这一层。</b> 上游 <c>ToolRuntime extends Service</c>，而 cordis 的服务是
    /// **一层按访问上下文换 <c>this.ctx</c> 的代理**：<c>Service</c> 构造器装的那个 tracker 声明的
    /// 就是"<c>ctx</c> 这个属性按访问者替换"。于是 <c>scope.ctx.tools.register(...)</c> 里那句
    /// <c>this.ctx</c> 自动是**作用域的** ctx，注册就落进了那个代理的层。
    /// </para>
    /// <para>
    /// <b>本仓没有这个替身，替身只能是一个显式参数。</b> 服务是单实例（状态得共享，
    /// 否则作用域的注册谁也看不见），CLR 上也没有"按访问者换属性"这回事 ⇒
    /// "落哪一层"必须由调用方点名。这个视图把点名这一步收成一次，让调用点读起来仍是
    /// <c>ctx.tools.register(...)</c> 的形状。
    /// </para>
    /// <para>
    /// <b>不传的后果是静默落进全局层</b>，所以四个写入口**都不给默认值**——
    /// 一个"忘了传就落全局"的默认参数，正好是这个接缝上最容易犯、也最难发现的错
    /// （`C303`）。
    /// </para>
    /// </remarks>
    public ToolScope At(Context caller)
    {
        ArgumentNullException.ThrowIfNull(caller);

        return new ToolScope(this, caller);
    }

    /// <summary>注册一个工具（全局，或调用方所在的代理作用域）。</summary>
    /// <param name="definition">工具声明、执行与可选的收尾 / 呈现回调。</param>
    /// <param name="caller">
    /// 调用方的上下文——**这条注册落进哪一层由它决定**，不是由注册表自己所在的 ctx 决定。
    /// </param>
    /// <returns>撤销这一次注册的精确句柄。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 名字是保留的 <c>run_code</c>，或 <c>timeoutMs</c> 不是正数。
    /// </exception>
    /// <remarks>
    /// <b>三种拒绝各有理由。</b> 保留名**无条件**拒（任何代理都可能给自己选 code 模式，
    /// 部署默认下还空着的名字会在挂上预设的那一刻变成撞车）；<c>timeoutMs</c> 拒在注册时
    /// （等到派发才拒，预算就已经被用掉了）；重名由层自己的
    /// <see cref="NamedEntries{T}"/> 拒，而且**两种场景文案不同**——全局那句要指向
    /// <c>agent.ctx</c>，因为它几乎总是"想注册一个逐代理变体"的手误。
    /// </remarks>
    public Action Register(ToolDefinition definition, Context caller)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(caller);

        var name = definition.Name;
        if (definition.TimeoutMs is { } timeoutMs && timeoutMs <= 0)
        {
            throw new InvalidOperationException(
                $"tool \"{name}\" timeoutMs must be a positive finite number");
        }

        if (string.Equals(name, RunCodeName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"tool name \"{RunCodeName}\" is reserved for the PTC mode presentation transport and cannot be registered or shadowed");
        }

        return Layered(layer => layer.Tools.Insert(name, definition), "tools.register()", caller);
    }

    /// <summary>为调用方所在的代理作用域限制全局工具。</summary>
    /// <param name="filter">全局工具掩码：<see cref="ToolRestriction.Allow"/>（只留）与/或
    /// <see cref="ToolRestriction.Deny"/>（去掉）。</param>
    /// <param name="caller">调用方的上下文；**必须在某个代理作用域里**，否则整段拒绝。</param>
    /// <returns>撤销这一次限制的精确句柄。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 调用方不在作用域里、过滤是空的、点了保留名、或点了这一作用域不继承的名字。
    /// </exception>
    /// <remarks>
    /// <b>五种拒绝。</b> 全局限制会遮蔽每一个代理（上游原话：把它拒给目标代理，别拒给所有人）；
    /// 空过滤几乎总是"配置被物化成空"的 bug；保留名由传输自己管；而"命名了自己作用域里的
    /// 注册"是**调用方的错**而不是静默无操作——那个名字本来就不受自己的过滤影响。
    /// </remarks>
    public Action Restrict(ToolRestriction filter, Context caller)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(caller);

        var scope = ScopeGraph.Of(caller);
        if (scope is null)
        {
            throw new InvalidOperationException(
                "tools.restrict() requires a scoped context (agent.ctx): "
                + "a context-global restriction would mask every agent — deny the tool for the intended agent instead");
        }

        if (filter.Allow is null && filter.Deny is null)
        {
            throw new InvalidOperationException(
                "tools.restrict({}) is a no-op: pass `allow` and/or `deny` "
                + "(an empty filter is almost always a materialized-empty-config bug)");
        }

        if (Named(filter, RunCodeName))
        {
            throw new InvalidOperationException(
                $"tools.restrict() cannot name reserved PTC mode presentation transport \"{RunCodeName}\"; "
                + "restrict end-capability tools instead");
        }

        var known = View(scope).RestrictableNames;
        var unknown = new List<string>();
        foreach (var name in filter.Allow ?? [])
        {
            if (!known.Contains(name))
            {
                unknown.Add(name);
            }
        }

        foreach (var name in filter.Deny ?? [])
        {
            if (!known.Contains(name))
            {
                unknown.Add(name);
            }
        }

        if (unknown.Count > 0)
        {
            var quoted = string.Join(", ", unknown.Select(name => $"\"{name}\""));
            var sorted = string.Concat(known.OrderBy(name => name, StringComparer.Ordinal)
                .Select(name => name + ", ")).TrimEnd(' ', ',');
            throw new InvalidOperationException(
                $"tools.restrict() names unknown global tool{(unknown.Count > 1 ? "s" : string.Empty)} {quoted}; "
                + $"known global tools: {(sorted.Length == 0 ? "(none)" : sorted)}");
        }

        var compiled = new CompiledToolRestriction(
            filter.Allow is { } allow ? new HashSet<string>(allow, StringComparer.Ordinal) : null,
            filter.Deny is { } deny ? new HashSet<string>(deny, StringComparer.Ordinal) : null);

        return Layered(layer => layer.Restrictions.Append(compiled), "tools.restrict()", caller);
    }

    /// <summary>注册一个单调守卫：在 <c>tools/pre-execute</c> 之后、工具体之前跑。</summary>
    /// <param name="guard">同步检查；返回字符串即拒绝这次执行。</param>
    /// <param name="caller">调用方的上下文（决定这条守卫挂在哪一层）。</param>
    /// <returns>撤销这一次注册的精确句柄。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>不发 <c>tools/change</c>。</b> 守卫不改变"哪些工具存在"，只改变"能不能跑"，
    /// 于是它不该触发声明重投影（上游 <c>notify: false</c>）。
    /// </remarks>
    public Action Guard(ToolGuard guard, Context caller)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(caller);

        return Layered(layer => layer.Guards.Append(guard), "tools.guard()", caller, notify: false);
    }

    /// <summary>把调用方的作用域声明成某种呈现形式。</summary>
    /// <param name="mode">该作用域里的模型看到的形式。</param>
    /// <param name="caller">调用方的上下文；**必须在某个代理作用域里**，否则整段拒绝。</param>
    /// <returns>恢复部署默认的精确句柄。</returns>
    /// <exception cref="InvalidOperationException">
    /// 调用方不在作用域里，或这个作用域已经声明过另一种形式。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>只能按作用域声明。</b> 进程级的另一种形式是配置字段（<see cref="ToolRuntimeConfig.Mode"/>）——
    /// 一个全局改写会让"并排跑两种模式"这件事没有落点。
    /// </para>
    /// <para>
    /// <b>一个作用域只有一个答案。</b> 第二次声明（哪怕同值）都抛：两个答案不是合并，是矛盾。
    /// </para>
    /// <para>
    /// <b>非 native 还要挂两段提示词（§229）。</b> 上游 <c>presentAs</c> 里除了写 <c>layer.mode</c>
    /// 还 <c>ctx.systemPrompt.section(collapseSection())</c> 与 <c>sdkSection()</c>；本仓的构造器只在
    /// **部署默认不是 native** 时全局注册这两段，所以一个"部署是 native、某个作用域自选 ptc"的组合
    /// 必须由这里补上它自己那两份——否则那个代理的提示词里会出现 <c>run_code</c> 却没有任何 SDK，
    /// 模型拿到一个无法调用的工具。正文本身按**调用作用域**求值（对 native 返回空串），
    /// 于是"部署已是 ptc 时再注册一份"不会分岔，与上游那句注释一致。
    /// </para>
    /// </remarks>
    public Action PresentAs(ToolPresentationMode mode, Context caller)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var scope = ScopeGraph.Of(caller);
        if (scope is null)
        {
            throw new InvalidOperationException(
                "tools.presentAs() requires a scoped context (agent.ctx): "
                + "a context-global presentation is the `mode` config field on the tools row");
        }

        var restoreMode = Layered(
            layer =>
            {
                if (layer.Mode is { } declared)
                {
                    throw new InvalidOperationException(
                        $"tools.presentAs(\"{Render(mode)}\") conflicts with \"{Render(declared)}\" already declared "
                        + "for this scope; one composition selects one presentation");
                }

                layer.Mode = mode;
                return () => layer.Mode = null;
            },
            "tools.presentAs()",
            caller);

        if (mode == ToolPresentationMode.Native)
        {
            return restoreMode;
        }

        var collapse = _prompts.Section(CollapseSection(), caller);
        var sdk = _prompts.Section(SdkSection(), caller);

        return () =>
        {
            // 与注册顺序相反地拆（上游 `ctx.effect` 的清理也是后进先出）。
            sdk.Dispose();
            collapse.Dispose();
            restoreMode();
        };
    }

    /// <summary>按一个作用域读工具定义（作用域遮蔽全局；被过滤掉的全局读成不存在）。</summary>
    /// <param name="name">注册时的名字。</param>
    /// <param name="scope">观察作用域（代理）；省略表示全局视图。</param>
    /// <returns>这个作用域能解析到的定义；没有时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>呈现层与执行层共用这一个入口。</b> 渲染卡片的那个调用方要拿它当时真正执行的那份定义，
    /// 所以它必须和派发走同一张可见表——两份表迟早会在一张卡片上分岔。
    /// </remarks>
    public ToolDefinition? Get(string name, object? scope = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        return View(scope).Visible.TryGetValue(name, out var definition) ? definition : null;
    }

    /// <summary>把可见定义投影成模型能看的 schema 列表（**按插入序**）。</summary>
    /// <param name="scope">观察作用域；省略表示全局视图。</param>
    /// <returns>每个可见工具一份深拷贝了参数的声明。</returns>
    /// <remarks>
    /// <b>白名单式投影。</b> 可见定义里装着执行、收尾、呈现回调与 <c>timeoutMs</c>；
    /// 这里只取名字、描述、参数与"是否延迟装载"四样。写成"从定义复制再删"会把
    /// 新加的回调默认带进模型输入，而模型输入是请求字节的一部分。
    /// </remarks>
    public IReadOnlyList<ToolSchema> Schemas(object? scope = null)
    {
        var visible = View(scope).Visible;
        var schemas = new List<ToolSchema>(visible.Count);
        foreach (var definition in visible.Values)
        {
            schemas.Add(SchemaOf(definition, detach: true));
        }

        return schemas;
    }

    /// <summary>判一次待跑调用的调度模式。</summary>
    /// <param name="exec">调用名、已解析参数与可选代理作用域。</param>
    /// <returns>失败即独占的调度许可。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exec"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>只有恰好 <see langword="true"/> 才是并行。</b> 未知、被遮蔽、没声明、分类器抛错、
    /// 分类器返回真值但不是布尔——全部独占。这条不是性能旋钮：放宽它等于让一个自己都
    /// 说不清能不能并发跑的工具体进并发区。
    /// </remarks>
    public ToolExecutionMode ExecutionMode(ToolExecutionInput exec)
    {
        ArgumentNullException.ThrowIfNull(exec);

        var definition = ResolveExecution(exec.Name, exec.Agent, exec.Parent is not null);
        if (definition?.IsConcurrencySafe is not { } classify)
        {
            return ToolExecutionMode.Exclusive;
        }

        try
        {
            return classify(exec.Arguments) ? ToolExecutionMode.Parallel : ToolExecutionMode.Exclusive;
        }
        catch (Exception)
        {
            return ToolExecutionMode.Exclusive;
        }
    }

    /// <summary>跑一次调用：走完 pre → guard → around → post → 收尾 → 通知六段。</summary>
    /// <param name="exec">已定型的调用输入；注册表在策略开始之前给它分配相关性令牌。</param>
    /// <returns>物化之后的最终结论；工具与监听器的失败都变成失败结果，不往上抛。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exec"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>六段的顺序是语义，不是实现。</b> <c>pre-execute</c> 瀑布（可扩展）→ 单调守卫（不可绕过）→
    /// <c>execute</c> 瀑布与工具体 → <c>post-execute</c> 瀑布 → 定义自己的内容收尾 → <c>result</c> 通知。
    /// 两条边界值得单独记住：守卫排在瀑布**之后**（一个后注册、prepend 到最前的监听器能改
    /// 可扩展决定，但改不动守卫）；内容收尾排在 post-execute **之后**且**不可被替换**
    /// （策略替换仍然权威，收尾只在它之上做最后一程）。
    /// </para>
    /// <para>
    /// <b>取消可能发生在任何一段之间，而"开始跑了没有"决定取消结局。</b> 已经调体之后被取消，
    /// 成功结局被换成 <c>ABORTED</c>；还没调体就被取消，是 <c>ABORTED_BEFORE_DISPATCH</c>。
    /// 后者**不会**跳过 <c>post-execute</c>（策略仍看得见这次调用），前者也一样——
    /// 但两者都不会把一整条管线失败递给策略。
    /// </para>
    /// <para>
    /// <b>失败分成两种，走的路不同。</b> 工具自己抛、未知工具、输出违约 ⇒ 一条**派发结论**，
    /// 仍要经过 <c>post-execute</c>（策略有权把它改成别的）；策略瀑布自己抛 ⇒ 管线失败，
    /// 直接物化成失败，跳过 <c>post-execute</c> 也跳过内容收尾。
    /// </para>
    /// </remarks>
    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionInput exec)
    {
        ArgumentNullException.ThrowIfNull(exec);

        var prepared = await PrepareExecutionAsync(exec).ConfigureAwait(false);
        switch (prepared.Kind)
        {
            case StepKind.Dispatch:
            {
                var dispatched = await DispatchExecutionAsync(prepared.Run).ConfigureAwait(false);
                return dispatched.NeedsPostExecute
                    ? await FinalizeExecutionAsync(prepared.Run, dispatched.Result).ConfigureAwait(false)
                    : FinishExecution(prepared.Run, dispatched.Result);
            }

            case StepKind.PostResult:
                return await FinalizeExecutionAsync(prepared.Run, prepared.Result ?? throw MissingResult()).ConfigureAwait(false);

            default:
                return FinishExecution(prepared.Run, prepared.Result ?? throw MissingResult());
        }
    }

    /// <summary>
    /// staged 接口第 1 步：造执行身份、过闸门（取消 → <c>pre-execute</c> → 审批 → 守卫 → 取消）。
    /// </summary>
    /// <param name="input">调用方给的输入。</param>
    /// <returns>下一步该走哪一段；<see cref="ToolStage.Dispatch"/> 时结论为空。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>这是上游 <c>TOOL_RUNTIME_SCHEDULER.prepare</c> 的等价物，经
    /// <see cref="IToolSchedulerSeam"/> 开给两个消费者：`run_code` 桥与代理循环的工具调度器。</b>
    /// 上游用 <c>unique symbol</c> 把同一组能力只交给同包的那两个文件；本仓的 <c>private</c> 是
    /// per-class 不是 per-assembly（§208），所以只能显式 <c>internal</c>（跨程序集那一步由接缝补上，
    /// 见 <c>C340</c>）。四个门面的签名与语义与上游那四个一一对应，**能力面不多不少**。
    /// </para>
    /// <para>
    /// <b>为什么桥不能直接调 <see cref="ExecuteAsync"/>。</b> 一次 <c>run_code</c> 里可能并发几十个子
    /// 调用，而它们的**有序阶段**（记 start、pre-execute、post-execute、落盘）必须串行、只有
    /// "环绕派发 ＋ 工具体"那一段可以重叠。整条管线一次跑完就没有"只跑前半段、把结论先交回去、
    /// 再按提交序收尾"的落点——而"程序拿到值"与"日志写进去"必须是两个时刻（慢速落盘的后端
    /// 不该占着派发槽位跑不动）。
    /// </para>
    /// </remarks>
    internal async Task<StagedStep> PrepareStagedAsync(ToolExecutionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var prepared = await PrepareExecutionAsync(input).ConfigureAwait(false);
        return prepared.Kind switch
        {
            StepKind.Dispatch => new StagedStep(ToolStage.Dispatch, prepared.Run),
            StepKind.PostResult => new StagedStep(ToolStage.PostResult, prepared.Run, prepared.Result ?? throw MissingResult()),
            StepKind.FinalResult => new StagedStep(ToolStage.FinalResult, prepared.Run, prepared.Result ?? throw MissingResult()),

            // `Ready` 是管线内部的中间态（"闸门还没过完"），它逃出 `PrepareExecutionAsync`
            // 只可能是有人改坏了那台状态机——与 `MissingResult` 同一族的不变量。
            _ => throw MissingResult(),
        };
    }

    /// <summary>staged 接口第 2 步：环绕派发 ＋ 工具体，然后把结论归一化。</summary>
    /// <param name="run">第 1 步交出来的运行上下文。</param>
    /// <returns>下一步该走哪一段：策略还看得见就是 <see cref="ToolStage.PostResult"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="run"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>这一步的分支不是"成功/失败"，而是"策略还看不看得见"。</b> 工具自己抛、未知工具、
    /// 输出违约都是**派发结论**，仍要过 <c>post-execute</c>；而瀑布里抛出的（一个坏包装器）是
    /// 管线失败，直接终局。上游那个 <c>{kind:'post-result'|'final-result'}</c> 表达的就是这件事，
    /// 本仓的 <c>NeedsPostExecute</c> 布尔是它的等价物。
    /// </remarks>
    internal async Task<StagedStep> DispatchStagedAsync(ToolRunContext run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var dispatched = await DispatchExecutionAsync(run).ConfigureAwait(false);
        return dispatched.NeedsPostExecute
            ? new StagedStep(ToolStage.PostResult, run, dispatched.Result)
            : new StagedStep(ToolStage.FinalResult, run, dispatched.Result);
    }

    /// <summary>staged 接口第 3 步（<see cref="ToolStage.PostResult"/> 那一支）：给策略看，然后收尾。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">派发段定下的结论。</param>
    /// <returns>物化之后的最终结论。</returns>
    /// <remarks>
    /// <b>提交序由调用方保证，不由这里保证。</b> 桥的驱动道按**提交顺序**逐个调它，于是
    /// <c>post-execute</c> 的顺序与"程序提交的顺序"一致，而不是"谁先跑完"。把顺序做进这一层
    /// 是没有意义的：这里只看得见一次调用。
    /// </remarks>
    internal Task<ToolExecutionResult> FinalizeStagedAsync(ToolRunContext run, ToolExecutionResult result) =>
        FinalizeExecutionAsync(run, result);

    /// <summary>staged 接口第 3 步（<see cref="ToolStage.FinalResult"/> 那一支）：直接收尾，不惊动策略。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">已定的终局结论。</param>
    /// <returns>物化之后的最终结论。</returns>
    /// <remarks>
    /// <b>与上一条的差别只有"要不要跑 <c>post-execute</c>"，但它必须是一个独立入口。</b> 合成
    /// 一个带布尔的 <c>Commit(run, result, postExecute: false)</c> 看起来更省，代价是"这条结论
    /// 是管线失败"变成一个**参数**而不是一个类型——调用点可以把 <see langword="false"/> 传成
    /// <see langword="true"/>，而症状是"坏监听器的异常被递给了下一圈策略"（§204 的老坑）。
    /// </remarks>
    internal ToolExecutionResult FinishStaged(ToolRunContext run, ToolExecutionResult result) =>
        FinishExecution(run, result);

    /// <summary>
    /// 把一条已落定的子派发过一遍 <c>tools/ptc-dispatch-log</c> 瀑布，交回该写进日志的内容。
    /// </summary>
    /// <param name="dispatch">外层执行、子调用身份，以及要落盘的那份内容。</param>
    /// <returns>监听器改写之后的落盘内容；没有监听器时就是原内容。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="dispatch"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>收敛是这一格的语义，不是容错。</b> 上游在事件声明里写死了："A throwing listener is
    /// contained: the bridge falls back to logging the original settled content." 一个坏监听器
    /// 若让整条路径抛，症状是**这次子派发干脆不落盘**——日志里少一条记录，而它在几周后才显形。
    /// </para>
    /// <para>
    /// <b>作用域路由键是**外层调用**的主体</b>（<see cref="PtcDispatchLog.Agent"/>）。子调用没有
    /// 自己的代理：它由外层程序派发，归属者就是外层那一次调用的主体。打标的监听器只在"它就是
    /// 这次派发的键或其祖先"时收得到（同 <see cref="NotifyResult"/> 的 <c>ScopedCarrier</c>）。
    /// </para>
    /// <para>
    /// <b>私有能力的形态：这里开放的是"跑一次瀑布"，不是"加一个扩展点"。</b> 扩展点是那条瀑布
    /// 本身；这个门面只可能被 `run_code` 桥调用，所以它是 <c>internal</c> 而不是 public——上游把
    /// 同一件事写成 <c>private</c>，并注明它的唯一消费者就是注册表自己构造的那个桥。
    /// </para>
    /// </remarks>
    internal async Task<IReadOnlyList<ContentBlock>> ShapeDispatchLogAsync(PtcDispatchLog dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);

        var carrier = ScopedCarrier.Target(this, dispatch.Agent);
        try
        {
            var value = _ctx.Filtered(carrier.Admits).Waterfall(
                ToolEvents.PtcDispatchLog,
                [dispatch],
                () => Task.FromResult<object?>(dispatch.Content));

            return await SettleAsync<IReadOnlyList<ContentBlock>>(value).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _ctx.Logger.Error(new InvalidOperationException(
                $"tool \"{dispatch.Name}\" ({dispatch.SubCallId}): tools/ptc-dispatch-log listener failed: {error.Message}; logging the original settled content",
                error));

            return dispatch.Content;
        }
    }

    /// <summary>
    /// 算出一次 `run_code` 该在哪个目录里跑（上游 <c>requirePtcTransport</c> 交下来的
    /// <c>resolveWorkingDirectory</c> 闭包）。
    /// </summary>
    /// <param name="run">外层那次 <c>run_code</c> 的运行上下文。</param>
    /// <param name="signal">本次程序运行自己的信号（上游用 <c>callSignal</c> 覆盖外层那条）。</param>
    /// <returns>目录；没有主体时为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">有主体但部署里没有工作目录服务。</exception>
    /// <remarks>
    /// <para>
    /// <b>三条分支，一条都不能省——它们是上游 <c>index.ts</c> 第 949–956 行的原文。</b>
    /// 没有主体的调用（原生部署、或一次没人认领的程序）**不需要**目录状态，于是这一格是
    /// 空的；有主体就必须问服务要一个"确保存在的"目录，问不到就**响亮失败**而不是退回
    /// 进程 cwd——退回 cwd 会让一次 `run_code` 在它没被允许的目录里读写，而且失败现场
    /// 看起来完全正常。
    /// </para>
    /// <para>
    /// <b>这一格是 §208 要求"在 B3.9f 定下来"的那个决策，落法如下。</b> 上游那个
    /// <c>workingDirectory</c> 服务（<c>defaultDirectory</c> / <c>get(session)</c> /
    /// <c>ensure(agent, signal)</c> 三格）**在本仓还没有对应的包**，而 <c>run_code</c> 只消费
    /// 其中一格 ⇒ 接缝按"被消费的那一格"开（<see cref="IWorkingDirectorySeam"/>），
    /// 名字沿用上游的服务名，服务缺席时走上面那条响亮失败。**不另造一个目录服务**：
    /// 那个包的另外两格（默认目录与会话 header 的 cwd）在本仓的等价物是
    /// <c>PtcRunRequest.Cwd</c> 与会话 header，等它被移植时再接。
    /// </para>
    /// <para>
    /// <b>为什么它现在还只被判据调用。</b> 唯一的生产消费者是 `run_code` 桥（B3.9h），
    /// 而桥要等定义面（B3.9g）落地。这一格先落在这里，是因为它是**桥的入参**：
    /// 桥写出来的时候不应该再回头决定"cwd 从哪儿来"。
    /// </para>
    /// </remarks>
    internal async Task<string?> ResolveWorkingDirectoryAsync(ToolRunContext run, AbortSignal signal)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(signal);

        if (run.Execution.Agent is not { } agent)
        {
            return null;
        }

        var directories = _ctx.Get<IWorkingDirectorySeam>(WorkingDirectorySeamName, strict: false)
            ?? _ctx.Get<IWorkingDirectorySeam>(WorkingDirectoryServiceName)
            ?? throw new InvalidOperationException(
                "dsh-tools: run_code with an Agent requires workingDirectory");

        return await directories.EnsureAsync(agent, signal).ConfigureAwait(false);
    }

    /// <summary>管线接下来该走哪一段（上游 <c>ScheduledToolPreparation</c> 的判别式）。</summary>
    /// <remarks>
    /// <b>这是一台状态机的一步，不是"一个值属于封闭的一组事例"</b>——所以这里是枚举而不是联合
    /// （同一个判断在本仓已经做过两次：<c>SchemaRenderFrame</c> 与 <c>CompileTask</c> 的分野）。
    /// 上游写成 <c>{kind: 'ready' | 'dispatch' | 'post-result' | 'final-result'}</c> 的联合，
    /// 但四支共用同一份"执行 + 可选结论"，没有一支需要不同类型的载荷。
    /// </remarks>
    private enum StepKind
    {
        /// <summary>派发前的闸门全过了，可以派发。</summary>
        Ready,

        /// <summary>走 around 派发与工具体。</summary>
        Dispatch,

        /// <summary>结论已定，但仍要给 <c>post-execute</c> 看。</summary>
        PostResult,

        /// <summary>结论已定且是终局（管线失败）。</summary>
        FinalResult,
    }

    /// <summary>一次准备好的执行，以及它接下来要走的那一段。</summary>
    /// <param name="Kind">接下来那一段。</param>
    /// <param name="Run">这次执行的运行上下文。</param>
    /// <param name="Result">已定的结论；<see cref="StepKind.Ready"/> / <see cref="StepKind.Dispatch"/> 时为空。</param>
    private sealed record ScheduledStep(StepKind Kind, ToolRunContext Run, ToolExecutionResult? Result = null);

    /// <summary>派发段的结果，以及它还需不需要 <c>post-execute</c>。</summary>
    /// <param name="NeedsPostExecute">要不要进收尾段；管线失败时是 <see langword="false"/>。</param>
    /// <param name="Result">派发产出的结论。</param>
    private sealed record DispatchOutcome(bool NeedsPostExecute, ToolExecutionResult Result);

    /// <summary>造执行身份、物化参数、并决定"要不要让策略看见这次调用"。</summary>
    /// <param name="input">调用方给的输入。</param>
    /// <returns>准备好的那一步。</returns>
    /// <remarks>
    /// <para>
    /// <b>折叠的调用在策略之前就终止。</b> 一个 <c>ptc</c> 作用域里模型直呼了 <c>run_code</c>
    /// 以外的工具：它确实可见，但注定跑不了。让它进 <c>pre-execute</c> 等于给监听器一次
    /// "批准一件不可能发生的事"的机会，而批准之后唯一的结果还是失败。未知工具则相反——
    /// 它照旧走派发段的 <c>UNKNOWN_TOOL</c>，于是策略监听器仍能看见每一个到过注册表的名字。
    /// </para>
    /// <para>
    /// <b>收尾回调在参数物化**之前**取。</b> 上游为这件事写了整整一段注释（参数访问器能在
    /// 物化期间换掉注册表里的回调）。本仓的参数是记录上的一格只读属性，没有访问器，
    /// 于是这个危险**构造不出来**（`C311`）——先取后取在结果上不可分辨，这里仍然照上游的顺序写，
    /// 因为"顺序契约"不该依赖"本仓恰好没有访问器"这件事。
    /// </para>
    /// </remarks>
    private ScheduledStep CreateExecution(ToolExecutionInput input)
    {
        var visible = Get(input.Name, input.Agent);
        var collapsed = visible is not null && Collapses(input.Name, input.Agent, input.Parent is not null);
        var capturedFinalizer = visible?.FinalizeContent;
        var capturedProjector = visible?.ProjectContent;

        // 折叠的调用只在**已经取消**时保留收尾回调：取消结局要经过它（上游的取消契约），
        // 而"注定跑不了"的拒绝不该给它机会改写内容。
        var finalizer = collapsed && !input.Signal.IsAborted ? null : capturedFinalizer;

        object? detached;
        try
        {
            if (!JsonValues.TrySnapshot(input.Arguments, out detached))
            {
                throw new ArgumentException("tool execution arguments must be losslessly JSON-serializable");
            }
        }
        catch (Exception error)
        {
            var failed = RunOf(input, arguments: null, finalizer, projector: null);
            return new ScheduledStep(StepKind.FinalResult, failed, ToolOutcomes.Failure(error));
        }

        var run = RunOf(input, detached, finalizer, collapsed ? null : capturedProjector);
        if (!collapsed)
        {
            return new ScheduledStep(StepKind.Ready, run);
        }

        return new ScheduledStep(
            StepKind.FinalResult,
            run,
            input.Signal.IsAborted
                ? ToolOutcomes.AbortedBeforeDispatch()
                : ToolOutcomes.Failure(new ToolNotFoundError(
                    input.Name,
                    $"only `{RunCodeName}` is callable directly — call `{input.Name}` from inside a `{RunCodeName}` program instead")));
    }

    private static ToolRunContext RunOf(
        ToolExecutionInput input,
        object? arguments,
        Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? finalizer,
        Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? projector)
    {
        var execution = new ToolExecution(
            input.CallId,
            input.RootCallId ?? input.CallId,
            input.Name,
            arguments,
            input.Signal,
            input.Agent,
            input.Parent,
            input.Schema,
            input.AgentSession);

        return new ToolRunContext(execution)
        {
            CallerSignal = input.Signal,
            FinalizeContent = finalizer,
            ProjectContent = projector,
        };
    }

    /// <summary>派发前的闸门：取消 → <c>pre-execute</c> → 审批 → 守卫 → 取消。</summary>
    /// <param name="input">调用方给的输入。</param>
    /// <returns>准备好的那一步。</returns>
    /// <remarks>
    /// <para>
    /// <b>取消检查出现了三次，每次的位置都有理由。</b> 进闸门之前（工具体从没跑过，必须是
    /// <c>ABORTED_BEFORE_DISPATCH</c>）、审批回来之后（审批被撤回等于这次调用被撤回）、
    /// 守卫之后（策略跑得久，期间调用方可能已经放弃）。
    /// </para>
    /// <para>
    /// <b>瀑布自己抛 ⇒ 管线失败，跳过 <c>post-execute</c>。</b> 这条例外不能省：一个坏监听器
    /// 让策略看不见这次调用是可惜的，但把它递给"下一圈策略"会让同一个坏监听器被再问一遍。
    /// </para>
    /// </remarks>
    private async Task<ScheduledStep> PrepareExecutionAsync(ToolExecutionInput input)
    {
        var created = CreateExecution(input);
        if (created.Kind != StepKind.Ready)
        {
            return created;
        }

        var run = created.Run;
        if (CallerCancelled(run))
        {
            return new ScheduledStep(StepKind.FinalResult, run, ToolOutcomes.AbortedBeforeDispatch());
        }

        try
        {
            var gate = await SettleAsync<PreToolDecision>(DispatchTo(ToolEvents.PreExecute, run, [run.Execution], static () => Task.FromResult<object?>(PreToolDecisions.Allow)))
                .ConfigureAwait(false);
            var (decision, approvalCancelled) = gate is PreToolDecision.Ask ask
                ? await AskAsync(run, ask).ConfigureAwait(false)
                : (gate, false);

            if (CallerCancelled(run) && approvalCancelled)
            {
                return new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.AbortedBeforeDispatch());
            }

            switch (decision)
            {
                case PreToolDecision.Cancel:
                    return new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.AbortedBeforeDispatch());

                case PreToolDecision.Deny deny:
                    return new ScheduledStep(
                        StepKind.PostResult,
                        run,
                        ToolOutcomes.Materialize(ToolOutcomes.Failure(deny.Reason, deny.Info)));

                case PreToolDecision.Allow:
                    if (GuardReason(run.Execution) is { } reason)
                    {
                        return new ScheduledStep(
                            StepKind.PostResult,
                            run,
                            ToolOutcomes.Materialize(ToolOutcomes.Failure(reason)));
                    }

                    break;

                default:
                    throw new InvalidOperationException("unknown pre-execute decision case");
            }

            return CallerCancelled(run)
                ? new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.AbortedBeforeDispatch())
                : new ScheduledStep(StepKind.Dispatch, run);
        }
        catch (Exception error)
        {
            return new ScheduledStep(StepKind.FinalResult, run, ToolOutcomes.Failure(error));
        }
    }

    /// <summary>环绕派发 ＋ 工具体，然后把结论归一化。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <returns>派发产物，以及它还要不要进 <c>post-execute</c>。</returns>
    /// <remarks>
    /// <b>这里有两种失败，区别是"策略还看不看得见"。</b> 瀑布里抛出的（一个坏包装器）是管线失败；
    /// 工具体抛出的、未知工具的、输出违约的，都是**派发结论**，仍要过 <c>post-execute</c>。
    /// </remarks>
    private async Task<DispatchOutcome> DispatchExecutionAsync(ToolRunContext run)
    {
        try
        {
            var result = await ToolOutcomes.SettleResultAsync(
                DispatchTo(ToolEvents.Execute, run, [run.Execution], () => DispatchBodyAsync(run))).ConfigureAwait(false);

            var normalized = NormalizeDispatchResult(run, result);
            var withContexts = run.DeferredContexts.Count == 0
                ? normalized
                : MarkCanonical(run, ToolOutcomes.WithContexts(normalized, MergeContexts(run.DeferredContexts, ToolOutcomes.ContextsOf(normalized))));

            return new DispatchOutcome(
                true,
                CallerCancelled(run) && !ToolOutcomes.IsError(withContexts)
                    ? CancellationResult(run, withContexts)
                    : withContexts);
        }
        catch (Exception error)
        {
            return new DispatchOutcome(false, ToolOutcomes.Failure(error));
        }
    }

    /// <summary>调工具体，并把调用方那条信号融回包装器替换后的信号。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <returns>派发结论。</returns>
    /// <remarks>
    /// <b>取消不会放弃工具体。</b> 已经开始的 promise 要跑到静默再让结论变成 <c>ABORTED</c>；
    /// <c>finally</c> 里既摘注册、又把包装器给的那条信号换回去——后者是因为环绕包装器在
    /// <c>next()</c> 之后可能还要读自己的信号（它会以为那个字段还是它写的）。
    /// </remarks>
    private async Task<ToolExecutionResult> DispatchBodyAsync(ToolRunContext run)
    {
        var execution = run.Execution;
        var wrapperSignal = execution.Signal;
        var (signal, dispose) = FuseSignals(run.CallerSignal, wrapperSignal);
        try
        {
            if (signal.IsAborted)
            {
                return ToolOutcomes.AbortedBeforeDispatch();
            }

            execution.Signal = signal;
            var tool = ResolveExecution(execution.Name, execution.Agent, execution.Parent is not null)
                ?? throw new ToolNotFoundError(execution.Name);

            run.BodyInvoked = true;
            var returned = await tool.Execute(execution.Arguments, run).ConfigureAwait(false);
            var result = CreateSuccessResult(run, tool, returned);
            return signal.IsAborted
                ? ToolOutcomes.Aborted(ToolOutcomes.ContextsOf(result))
                : result;
        }
        catch (Exception error)
        {
            return ToolOutcomes.Failure(error);
        }
        finally
        {
            dispose();
            execution.Signal = wrapperSignal;
        }
    }

    /// <summary>把包装器自造的成功结论过一遍工具自己的输出契约。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">环绕包装器交回来的结论。</param>
    /// <returns>归一化之后的结论。</returns>
    /// <remarks>
    /// <b>"已经是注册表自己造的那一份"要能认出来。</b> 上游用一个 <c>WeakMap&lt;result, token&gt;</c>
    /// 记住"这条结论是哪次派发校验过的"。少了它，一个把 <c>next()</c> 的返回值原样交回来的
    /// 包装器会让同一份值被**再校验、再渲染一次**——渲染器是纯函数，所以结果一样，但
    /// "一次调用渲染一次"这条契约就不再成立了。
    /// </remarks>
    private ToolExecutionResult NormalizeDispatchResult(ToolRunContext run, ToolExecutionResult result)
    {
        if (IsCanonical(run, result))
        {
            return result;
        }

        if (ToolOutcomes.IsError(result))
        {
            return MarkCanonical(run, ToolOutcomes.Materialize(result));
        }

        var tool = ResolveExecution(run.Execution.Name, run.Execution.Agent, run.Execution.Parent is not null)
            ?? throw new ToolNotFoundError(run.Execution.Name);

        var normalized = CreateSuccessResult(run, tool, ToolOutcomes.ValueOf(result));
        return MarkCanonical(run, ToolOutcomes.WithContexts(normalized, ToolOutcomes.ContextsOf(result)));
    }

    /// <summary>把一个成功值快照、校验、渲染、可选投影成一条成功结论。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="tool">真正跑的那个定义。</param>
    /// <param name="candidate">工具体交回来的候选值。</param>
    /// <returns>已物化的成功结论。</returns>
    /// <remarks>
    /// <b>三个投影器各有各的失败类型，但都归一成 <c>INVALID_TOOL_OUTPUT</c>。</b> 上游把
    /// 渲染与元数据投影的异常包成同一条输出违约，因为对模型来说"这个工具的输出不合声明"是
    /// 同一件事——而三个不同的错误类只会让路由多出三种没人处理的分支。
    /// </remarks>
    private ToolExecutionResult CreateSuccessResult(ToolRunContext run, ToolDefinition tool, object? candidate)
    {
        if (!JsonValues.TrySnapshot(candidate, out var detached))
        {
            throw new ToolOutputError(tool.Name, ["value is not lossless JSON"]);
        }

        var violations = JsonSchemaValueValidation.Validate(tool.Output.Schema, detached, "value");
        if (violations.Count > 0)
        {
            throw new ToolOutputError(tool.Name, violations);
        }

        IReadOnlyList<ContentBlock> rendered;
        try
        {
            rendered = tool.Output.Render(run.Execution.Arguments, detached);
        }
        catch (Exception error)
        {
            throw ToolOutputError.Projection(tool.Name, "render", error);
        }

        object? meta = null;
        if (tool.Output.PresentationMeta is { } projector)
        {
            object? projected;
            try
            {
                projected = projector(run.Execution.Arguments, detached);
            }
            catch (Exception error)
            {
                throw ToolOutputError.Projection(tool.Name, "presentationMeta", error);
            }

            if (!JsonValues.TrySnapshot(projected, out var snapshot))
            {
                throw new ToolOutputError(tool.Name, ["output.presentationMeta returned non-lossless JSON"]);
            }

            meta = snapshot;
        }

        return MarkCanonical(run, new ToolExecutionResult.Success(
            detached,
            [.. rendered],
            meta,
            ConcludesTurn: run.ConcludesTurn));
    }

    /// <summary>派发之后：先让工具收尾一次内容，再走 <c>post-execute</c>，最后物化并通知。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">还要过策略的那条结论。</param>
    /// <returns>最终结论。</returns>
    /// <remarks>
    /// <b>内容投影排在 <c>post-execute</c> 之前，且用一次就丢。</b> 上游原话是"执行期准备好的内容
    /// 装在策略之前"，于是策略看到的是装好之后的那一份；而"用一次"是它的语义本身——
    /// 同一个回调在一条调用的管线上只会跑一次。
    /// </remarks>
    private async Task<ToolExecutionResult> FinalizeExecutionAsync(ToolRunContext run, ToolExecutionResult result)
    {
        try
        {
            var project = run.ProjectContent;
            run.ProjectContent = null;
            var content = project?.Invoke(run.Execution, result);
            var projected = content is null
                ? result
                : MarkCanonical(run, ToolOutcomes.Materialize(ToolOutcomes.WithContent(result, content)));

            var post = await PostExecuteAsync(run, projected).ConfigureAwait(false);
            return FinishExecution(
                run,
                CallerCancelled(run) && !ToolOutcomes.IsError(post) ? CancellationResult(run, post) : post);
        }
        catch (Exception error)
        {
            return FinishExecution(run, ToolOutcomes.Failure(error));
        }
    }

    /// <summary>跑 <c>post-execute</c> 瀑布，并把它的决定应用到结论上。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">派发产物。</param>
    /// <returns>策略之后的那条结论。</returns>
    /// <remarks>
    /// <para>
    /// <b>三支各改一处，谁都不许改判别式的另一半。</b> <see cref="PostToolDecision.AcceptContent"/>
    /// 只换模型读到的那几块；<see cref="PostToolDecision.AcceptValue"/> 换值之后**重新走一遍**
    /// 输出契约；<see cref="PostToolDecision.Block"/> 把纠错反馈变成失败，并且**丢掉**工具体
    /// 攒下的上下文（只留拦截决定自己带的那几条）。
    /// </para>
    /// <para>
    /// <b>被拦下的结论不带原来的上下文，这不是疏忽。</b> 工具体攒的上下文是"这次成功看见了什么"，
    /// 而这次调用被策略判成了失败——把上下文递给下一圈模型，等于让它按一次没发生过的观测行动。
    /// </para>
    /// </remarks>
    private async Task<ToolExecutionResult> PostExecuteAsync(ToolRunContext run, ToolExecutionResult result)
    {
        var decision = await SettleAsync<PostToolDecision>(
            DispatchTo(ToolEvents.PostExecute, run, [run.Execution, result], static () => Task.FromResult<object?>(PostToolDecisions.Accept())))
            .ConfigureAwait(false);

        switch (decision)
        {
            case PostToolDecision.Block block:
                return MarkCanonical(run, new ToolExecutionResult.Failure(
                    new ToolFailure(ToolOutcomes.FailureMessage(block.Feedback)),
                    [.. block.Feedback],
                    AdditionalContexts: block.AdditionalContexts is { Count: > 0 } ? [.. block.AdditionalContexts] : null));

            case PostToolDecision.AcceptValue accept:
            {
                if (ToolOutcomes.IsError(result))
                {
                    throw new InvalidOperationException("tools/post-execute cannot replace the value of a failed result");
                }

                var tool = ResolveExecution(run.Execution.Name, run.Execution.Agent, run.Execution.Parent is not null)
                    ?? throw new ToolNotFoundError(run.Execution.Name);

                var replaced = CreateSuccessResult(run, tool, accept.Value);
                return MarkCanonical(run, ToolOutcomes.WithContexts(
                    replaced,
                    MergeContexts(ToolOutcomes.ContextsOf(result), accept.AdditionalContexts)));
            }

            case PostToolDecision.AcceptContent accept:
            {
                var content = accept.Content ?? ToolOutcomes.ContentOf(result);
                return MarkCanonical(
                    run,
                    ToolOutcomes.WithContexts(
                        ToolOutcomes.WithContent(result, content),
                        MergeContexts(ToolOutcomes.ContextsOf(result), accept.AdditionalContexts)));
            }

            default:
                throw new InvalidOperationException("unknown post-execute decision case");
        }
    }

    /// <summary>把 <c>ask</c> 交给人：审批服务在场就问，不在场就按"要审批的一律拒绝"降级。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="ask">那条要问人的决定。</param>
    /// <returns>归一化之后的决定，以及"这次是审批被撤回"这个事实。</returns>
    /// <remarks>
    /// <para>
    /// <b>四种批复一对一映射，没有默认分支。</b> <c>allowed-once</c> 放行；其余三种都拒绝，
    /// 但**理由各不相同**——模型要靠这三句话分清"人说了不"、"事儿被撤回了"、"这里根本没有
    /// 审批通道"。压成一句"需要审批"会让模型在第三种情况下反复重试一件永远不可能成功的事。
    /// </para>
    /// <para>
    /// <b>接缝是机会式消费的。</b> 上游 <c>ctx.get('approval')</c>：这个部署没装审批服务就用
    /// 降级路径，装了一半（没有 agent 可路由）同样降级。本仓把那一格提成一个接口（`C309`）——
    /// 依赖方向因此仍是"审批 → 工具"。
    /// </para>
    /// </remarks>
    private async Task<(PreToolDecision Decision, bool ApprovalCancelled)> AskAsync(
        ToolRunContext run,
        PreToolDecision.Ask ask)
    {
        var execution = run.Execution;
        if (_ctx.Get<IToolApprovalSeam>(ApprovalServiceName, strict: false) is not { } approval)
        {
            return (new PreToolDecision.Deny(
                ask.Reason ?? $"tool \"{execution.Name}\" requires approval (not yet supported)"), false);
        }

        if (execution.Agent is null)
        {
            return (new PreToolDecision.Deny(
                $"tool \"{execution.Name}\" requires approval, but the call has no agent to route it through"), false);
        }

        var outcome = await approval
            .RequestToolApprovalAsync(execution.Agent, execution.Name, execution.CallId, ask.Reason, execution.Signal)
            .ConfigureAwait(false);

        return outcome switch
        {
            ApprovalOutcome.AllowedOnce => (new PreToolDecision.Allow(), false),
            ApprovalOutcome.Rejected => (new PreToolDecision.Deny($"the user rejected tool \"{execution.Name}\""), false),
            ApprovalOutcome.Cancelled => (new PreToolDecision.Deny($"approval for tool \"{execution.Name}\" was cancelled"), true),
            ApprovalOutcome.Unavailable => (new PreToolDecision.Deny(
                $"tool \"{execution.Name}\" requires approval, but no approval channel is available"), false),
            _ => throw new InvalidOperationException("unknown approval outcome"),
        };
    }

    /// <summary>物化候选结论 → 应用工具自己的内容收尾 → 再物化 → 通知观察者。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">候选结论。</param>
    /// <returns>权威结论。</returns>
    /// <remarks>
    /// <b>两次物化之间夹着收尾回调，而收尾自己也可能抛。</b> 上游为此写了两层 <c>try</c>：
    /// 物化失败要用"失败结论再物化一次"兜住（否则连失败都交不出去），收尾失败同样。
    /// 收尾是"必须是全函数且不许抛"的回调——但"必须是"不等于"一定是"，所以兜底仍在。
    /// </remarks>
    private ToolExecutionResult FinishExecution(ToolRunContext run, ToolExecutionResult result)
    {
        ToolExecutionResult materialized;
        try
        {
            materialized = ToolOutcomes.Materialize(result);
        }
        catch (Exception error)
        {
            materialized = ToolOutcomes.Materialize(ToolOutcomes.Failure(error));
        }

        ToolExecutionResult final;
        try
        {
            final = ToolOutcomes.Materialize(ApplyFinalContent(run, materialized));
        }
        catch (Exception error)
        {
            final = ToolOutcomes.Materialize(ToolOutcomes.Failure(error));
        }

        NotifyResult(run.Execution, final);
        return final;
    }

    /// <summary>应用快照下来的内容收尾回调；它返回 <see langword="null"/> 表示不改。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="result">已物化的结论。</param>
    /// <returns>换过内容的结论。</returns>
    private static ToolExecutionResult ApplyFinalContent(ToolRunContext run, ToolExecutionResult result) =>
        run.FinalizeContent is { } finalize && finalize(run.Execution, result) is { } content
            ? ToolOutcomes.WithContent(result, content)
            : result;

    /// <summary>通知 <c>tools/result</c> 的观察者；观察者失败只进日志。</summary>
    /// <param name="execution">走过整条管线的那次执行。</param>
    /// <param name="result">权威结论。</param>
    /// <remarks>
    /// <para>
    /// <b>观察者没有回传通道。</b> 上游用一条同步 <c>emit</c> 拿到回调数组自己逐个调，
    /// 每个失败都只 <c>logger.warn</c>：一条通知不允许改写权威结论，也不允许拖停后面的观察者。
    /// 本仓 <see cref="Context.EmitContained"/> 就是为这件事补的（它同时兜住同步抛与异步拒绝）。
    /// </para>
    /// <para>
    /// <b>上游在这里 <c>Object.freeze(exec)</c>，本仓没有对应物</b>（`C310`）：冻结的是那只
    /// 可写信号的执行对象，而观察者拿到的类型本来就没有写入口。
    /// </para>
    /// </remarks>
    private void NotifyResult(ToolExecution execution, ToolExecutionResult result)
    {
        var name = execution.Name;
        var callId = execution.CallId;
        var carrier = ScopedCarrier.Target(this, execution.Agent);

        // 过滤挂在**分发上下文**上（`Dispatch` 读的是 `dispatchContext.EventFilter`），
        // 所以这里必须把那个带过滤器的子上下文交进去，而不是 `null`。
        var scoped = _ctx.Filtered(carrier.Admits);
        scoped.Events.EmitContained(
            scoped,
            ToolEvents.Result,
            error => _ctx.Logger.Error(new InvalidOperationException(
                $"tool \"{name}\" ({callId}): tools/result observer failed: {error.Message}", error)),
            execution,
            result);
    }

    /// <summary>调度器不变量被破坏：该有结论的那一步没有结论。</summary>
    /// <returns>永远不会返回。</returns>
    /// <remarks>
    /// <b>上游用 <c>assertNever</c> 表达"这一支不可达"。</b> 本仓的形状是枚举加一个可空结论，
    /// 于是"不可达"要写成一条抛出：它只在有人改坏了 <see cref="StepKind"/> 与结论的搭配时才会响。
    /// </remarks>
    private static InvalidOperationException MissingResult() =>
        new("tool registry scheduler invariant violated: the step carries no result");

    /// <summary>取消结局由"工具体跑起来了没有"选一支。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <param name="prior">被取代的结论；它的附加上下文会被保留。</param>
    /// <returns>规范取消失败。</returns>
    private static ToolExecutionResult CancellationResult(ToolRunContext run, ToolExecutionResult prior) =>
        run.BodyInvoked
            ? ToolOutcomes.Aborted(ToolOutcomes.ContextsOf(prior))
            : ToolOutcomes.AbortedBeforeDispatch(ToolOutcomes.ContextsOf(prior));

    /// <summary>调用方那条信号是不是已经中止。</summary>
    /// <param name="run">这次执行的运行上下文。</param>
    /// <returns>已中止为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>读的是调用方那条，不是派发期间被替换的那条。</b> 包装器换信号是为了给自己的委派期
    /// 加一个截止时间；它换进来的那条被中止**不**代表调用方放弃了这次调用。
    /// </remarks>
    private static bool CallerCancelled(ToolRunContext run) => run.CallerSignal.IsAborted;

    /// <summary>把调用方信号与包装器信号融合成一条。</summary>
    /// <param name="caller">调用方那条。</param>
    /// <param name="wrapper">当前环绕包装器给的那条。</param>
    /// <returns>融合后的信号与一次性的撤销动作。</returns>
    /// <remarks>
    /// <b>同一条信号就不包一层。</b> 上游同一句：包装器多半原样把 <c>next()</c> 交回来的那条
    /// 传下去，这时再 <c>AbortSignal.any</c> 会白造一个控制器并且多两个注册。
    /// </remarks>
    private static (AbortSignal Signal, Action Dispose) FuseSignals(AbortSignal caller, AbortSignal wrapper)
    {
        if (ReferenceEquals(caller, wrapper))
        {
            return (caller, static () => { });
        }

        var link = AbortSignal.Any(caller, wrapper);
        return (link.Signal, link.Dispose);
    }

    /// <summary>把两条上下文列表按"先内后外"接起来。</summary>
    /// <param name="first">先到的那一批。</param>
    /// <param name="second">后到的那一批；可为 <see langword="null"/>。</param>
    /// <returns>接起来的列表；两批都空时为 <see langword="null"/>。</returns>
    private static IReadOnlyList<UserMessage>? MergeContexts(
        IReadOnlyList<UserMessage>? first,
        IReadOnlyList<UserMessage>? second)
    {
        var total = (first?.Count ?? 0) + (second?.Count ?? 0);
        if (total == 0)
        {
            return null;
        }

        var merged = new List<UserMessage>(total);
        if (first is not null)
        {
            merged.AddRange(first);
        }

        if (second is not null)
        {
            merged.AddRange(second);
        }

        return merged;
    }

    /// <summary>从这次执行的观察作用域上派发一条瀑布。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="run">这次执行的运行上下文（作用域键取自它的 <c>Agent</c>）。</param>
    /// <param name="args">参数。</param>
    /// <param name="next">最内层行为。</param>
    /// <returns>最外层监听器的返回值（可能是任务）。</returns>
    /// <remarks>
    /// <b>作用域过滤靠载体，而载体是一次性的。</b> 上游把 <c>scopeTarget(this, exec.agent)</c>
    /// 塞进参数数组最前面；本仓没有"接收者在参数里"这一层，于是把它的准入判定挂到
    /// <see cref="Context.Filtered"/> 上——语义一样：未打标的监听器都收得到，打标的只在
    /// "它就是这次派发的键或其祖先"时收得到（`C300` 的同族）。
    /// </remarks>
    private object? DispatchTo(string name, ToolRunContext run, object?[] args, Func<object?> next)
    {
        var carrier = ScopedCarrier.Target(this, run.Execution.Agent);
        return _ctx.Filtered(carrier.Admits).Waterfall(name, args, next);
    }

    /// <summary>把一条瀑布的返回值摊成强类型决定。</summary>
    /// <typeparam name="T">决定类型。</typeparam>
    /// <param name="value">最外层监听器的返回值。</param>
    /// <returns>摊平之后的结果。</returns>
    /// <remarks>
    /// <b>三种形状都要认。</b> 异步监听器在 C# 里落地成 <c>Task&lt;object&gt;</c>，最内层返回
    /// <c>Task&lt;T&gt;</c>，而同步监听器直接返回 <c>T</c>；<c>Task&lt;T&gt;</c> 与 <c>Task&lt;object&gt;</c>
    /// **不协变**，只写一种会在"这条瀑布上恰好有一个异步监听器"时炸掉。与
    /// <c>AgentEvents.SettleAsync</c> 同一族理由，但这里是**工具事件**的错，所以不复用
    /// （复用会让一条工具事件上的类型错报成 agent 事件的错）。
    /// </remarks>
    private static async Task<T> SettleAsync<T>(object? value)
    {
        switch (value)
        {
            case Task<T> typed:
                return await typed.ConfigureAwait(false);
            case Task<object> boxed:
                return (T)(await boxed.ConfigureAwait(false))!;
            case T direct:
                return direct;
            case Task other:
                await other.ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"a tools/ listener for {typeof(T).Name} returned a task without a value");
            default:
                throw new InvalidOperationException(
                    $"a tools/ listener for {typeof(T).Name} returned {value?.GetType().Name ?? "null"}");
        }
    }

    /// <summary>记下"这条结论是这次派发校验过的"。</summary>
    /// <param name="run">这次执行的运行上下文（令牌来源）。</param>
    /// <param name="result">要记住的结论。</param>
    /// <returns>原样返回那个结论。</returns>
    /// <remarks>
    /// <b>不做成泛型。</b> 联合是值类型，不能当约束用（<c>CS0701</c>）；而调用方要的
    /// 从来不是"记住之后还是那个事例"，只是"这条结论算注册表造的"。
    /// </remarks>
    private ToolExecutionResult MarkCanonical(ToolRunContext run, ToolExecutionResult result)
    {
        _canonicalResults.AddOrUpdate(result, run.Execution.Token);
        return result;
    }

    private bool IsCanonical(ToolRunContext run, ToolExecutionResult result) =>
        _canonicalResults.TryGetValue(result, out var token) && ReferenceEquals(token, run.Execution.Token);

    /// <summary>第一个单调拒绝：全局层优先，再沿执行主体的作用域链（远祖先在前）。</summary>
    /// <param name="execution">这次调用的执行视图。</param>
    /// <returns>第一个非空的拒绝理由；都不拒绝时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>全局先于作用域，作用域从远到近。</b> 顺序本身是语义：一个更近的作用域能"更早说不"，
    /// 但没有谁能把远的那句"不"翻回来（守卫没有允许这一支）。
    /// </remarks>
    public string? GuardReason(ToolExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);

        var globalReason = _layers.Global.GuardReason(execution);
        if (globalReason is not null)
        {
            return globalReason;
        }

        if (execution.Agent is not { } agent)
        {
            return null;
        }

        foreach (var layer in _layers.ChainLayers(agent))
        {
            var reason = layer.GuardReason(execution);
            if (reason is not null)
            {
                return reason;
            }
        }

        return null;
    }

    /// <summary>一个作用域的有效呈现形式（链上最近的声明赢）。</summary>
    /// <param name="scope">观察作用域；省略表示全局视图。</param>
    /// <returns>这一作用域的呈现形式，没有声明时是部署默认。</returns>
    public ToolPresentationMode ModeFor(object? scope = null)
    {
        var chain = _layers.ChainLayers(scope);
        for (var index = chain.Count - 1; index >= 0; index -= 1)
        {
            if (chain[index].Mode is { } mode)
            {
                return mode;
            }
        }

        return _defaultMode;
    }

    /// <summary>把一项注册解析成它**能不能跑**（在可见性之上再加呈现折叠）。</summary>
    /// <param name="name">调用里的工具名。</param>
    /// <param name="scope">调用方的作用域。</param>
    /// <param name="nested">这次调用是不是传输工具发起的嵌套派发。</param>
    /// <returns>可以执行的声明；被折叠或不可见时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>折叠只对"模型直呼"成立。</b> 一个 <c>ptc</c> 模式的作用域里，模型能直接点名的只有
    /// <c>run_code</c>；而 <c>run_code</c> 自己发起的子派发（带 parent）可以点任何可见工具。
    /// 判别式读**这个作用域**的形式而不是部署默认——否则预设给某个代理 <c>ptc</c> 时，
    /// 恰好是那个代理没有折叠，于是提示词宣布一种表面、执行另一种（`C304` 的另一半）。
    /// </remarks>
    public ToolDefinition? ResolveExecution(string name, object? scope, bool nested)
    {
        ArgumentNullException.ThrowIfNull(name);

        var definition = Get(name, scope);
        if (definition is null || Collapses(name, scope, nested))
        {
            return null;
        }

        return definition;
    }

    private bool Collapses(string name, object? scope, bool nested) =>
        !nested
        && ModeFor(scope) == ToolPresentationMode.Ptc
        && !string.Equals(name, RunCodeName, StringComparison.Ordinal);

    private ToolView View(object? scope) =>
        ToolViewBuilder.Build(
            _layers,
            scope,
            // 呈现基础设施最后解析，且落在能力过滤**之外**（上游 `view()` 末尾那三行）。
            // 按作用域判定：一个 native 的代理不该因为别的代理呈现 ptc 而在自己的派发表里
            // 找到 `run_code`。
            ModeFor(scope) == ToolPresentationMode.Native ? null : RequirePtcTransport());

    private ToolProviderResult WireSchemas(object? scope)
    {
        var view = View(scope);
        var mode = ModeFor(scope);
        if (mode == ToolPresentationMode.Native)
        {
            var every = new List<ToolSchema>(view.Visible.Count);
            foreach (var definition in view.Visible.Values)
            {
                every.Add(SchemaOf(definition, detach: false));
            }

            return new ToolProviderResult(every, [.. view.KnownNames]);
        }

        // **先校验运行时语言，再投影 schema。** 投影会读 `run_code` 的语言相关描述，而那条路径
        // 自己有一个 flavor 表守卫；先跑这一句，认不出语言时的**权威**错误才是渲染器表那条
        // （上游注释：keeps the renderer-table rejection the canonical assembly-time error）。
        _ = RequirePtcRuntime(mode);

        var ptc = new List<ToolSchema>(1);
        foreach (var definition in view.Visible.Values)
        {
            var schema = SchemaOf(definition, detach: false);
            if (string.Equals(schema.Name, RunCodeName, StringComparison.Ordinal))
            {
                ptc.Add(schema);
            }
        }

        // 折叠之后**只有** `run_code` 是模型能直呼的名字，于是 `knownNames` 也只有它——
        // `toolOrder` 的校验读这一格，一条"ptc 模式下 toolOrder 写着 echo"的部署必须失败。
        return new ToolProviderResult(ptc, [RunCodeName]);
    }

    /// <summary>读 <c>ctx.ptcRuntime</c> 而不抛（上游 <c>peekRuntime</c>）。</summary>
    /// <returns>挂着的运行时；没有时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>它与 <see cref="RequirePtcRuntime"/> 是两个问题。</b> 这一格回答"有没有运行时"，
    /// 于是没挂时 schema 能降级成 TypeScript（判据 551）；那一格回答"这次装配能不能成立"，
    /// 没挂就是一次配置错误。把两者合成一个，症状是"目录生成器读 schema 时崩"。
    /// </remarks>
    private PtcRuntime? PeekRuntime() => _ctx.Get<PtcRuntime>(PtcRuntime.ServiceName, strict: false);

    /// <summary>这次装配必须有的运行时（上游 <c>requirePtcRuntime</c>）。</summary>
    /// <param name="mode">要读的是哪种呈现（只进错误文案）。</param>
    /// <returns>挂着的运行时。</returns>
    /// <exception cref="InvalidOperationException">没有运行时，或它的语言没有渲染器。</exception>
    /// <remarks>
    /// <para>
    /// <b>用读的时间点，不用静态 <c>inject</c>。</b> 上游注释：一个 inject 条目会让
    /// <c>ctx.tools</c> 连同它背后每一个工具插件都被"必须存在一个 PTC 运行时"绑架，
    /// 哪怕部署是 <c>native</c>。
    /// </para>
    /// <para>
    /// <b>两条错误各自指名一种修法。</b> 没有运行时 → 装一个 provider 或把模式改成 native；
    /// 语言没有渲染器 → 列出已知语言。第二条与 <see cref="RunCode.ResolveFlavor"/> 那条
    /// （flavor 表）文案不同、判据也不同：这一条是**装配**的权威错误，那一条是**读定义**的路。
    /// </para>
    /// </remarks>
    private PtcRuntime RequirePtcRuntime(ToolPresentationMode mode)
    {
        var runtime = PeekRuntime()
            ?? throw new InvalidOperationException(
                $"dsh-tools: mode \"{Render(mode)}\" requires a PTC runtime — load a ctx.ptcRuntime "
                + "implementation (e.g. @deepseek-ai/dsh-ptc-runtime-node) or set tools mode to \"native\"");

        if (!SdkRenderers.ContainsKey(runtime.Language))
        {
            throw new InvalidOperationException(
                $"dsh-tools: no SDK renderer registered for runtime language "
                + $"{JsText.Quote(runtime.Language)} (known: {KnownSdkLanguages})");
        }

        return runtime;
    }

    /// <summary>本仓发布 SDK 渲染的两种语言（上游 <c>SDK_RENDERERS</c>）。</summary>
    /// <remarks>
    /// <b>两张表必须步调一致：这张（渲染器）与 <see cref="RunCode.Flavors"/>（flavor）。</b>
    /// 上游用 <c>satisfies Record&lt;PtcSdkLanguage, …&gt;</c> 让编译器守；本仓两张表都是字典，
    /// 守它的是一对响亮失败——一个语言只在一张表里时，要么装配抛（这里），
    /// 要么提示词里出现"声明了工具但渲染不出 SDK"（那张）。
    /// </remarks>
    private static IReadOnlyDictionary<string, Func<IReadOnlyList<ToolSdkSchema>, SdkProgramFormat, string>> SdkRenderers { get; } =
        new Dictionary<string, Func<IReadOnlyList<ToolSdkSchema>, SdkProgramFormat, string>>(StringComparer.Ordinal)
        {
            ["typescript"] = TsTypes.RenderToolsSdk,
            ["python"] = static (schemas, _) => PyTypes.RenderToolsSdkPy(schemas),
        };

    /// <summary>已知语言（渲染器那张表的），供两处困难错误共用。</summary>
    private static string KnownSdkLanguages => string.Join(", ", SdkRenderers.Keys.Select(JsText.Quote));

    /// <summary>可见工具里除 <c>run_code</c> 之外的那些，投影成 SDK 声明（上游 <c>sdkSchemas</c>）。</summary>
    /// <param name="scope">观察作用域。</param>
    /// <returns>每个可调用工具一份，含它的规范输出类型。</returns>
    /// <remarks>
    /// <b>排除的是 <c>run_code</c> 自己。</b> 一个程序不能递归地调 <c>run_code</c>（判据 410 的两半：
    /// 绑定表里没有它、SDK 里也不声明它），排除必须**两处都做**——只在一处排除，模型会看到一条
    /// 它调不通的声明。
    /// </remarks>
    private IReadOnlyList<ToolSdkSchema> SdkSchemas(object? scope)
    {
        var view = View(scope);
        var schemas = new List<ToolSdkSchema>(view.Visible.Count);
        foreach (var definition in view.Visible.Values)
        {
            if (string.Equals(definition.Name, RunCodeName, StringComparison.Ordinal))
            {
                continue;
            }

            var shape = SchemaOf(definition, detach: true);
            schemas.Add(new ToolSdkSchema(
                shape.Name,
                shape.Description,
                JsonSchemaGuard.AssertSupportedJsonSchema(shape.Parameters),
                // 输出那棵 schema 在注册时已经断言过、且是规范 JSON（`C279` 的 `.Raw` 通道）。
                JsonSchemaNode.FromRaw(definition.Output.Schema.Raw)));
        }

        return schemas;
    }

    /// <summary>「只能直呼 <c>run_code</c>」那条规则（上游 <c>PTC_ONLY_INSTRUCTION</c>）。</summary>
    /// <remarks>
    /// <b>它与执行侧的折叠读同一个判定。</b> 上游注释：同一句用来宣布、也用来拒绝，
    /// 于是提示词不可能声明一条注册表不执行的规则。
    /// </remarks>
    private const string PtcOnlyInstruction =
        "`run_code` is the only tool you can call directly — a tool call naming any other tool fails. "
        + "Reach every tool the SDK declares below from inside the program.";

    /// <summary>折叠那一段（上游 <c>collapseSection</c>）。</summary>
    /// <returns>分区声明。</returns>
    /// <remarks>
    /// <b>顺序 800 排在每个工具的引导段（1000 起）之前。</b> 上游注释解释了为什么：
    /// 每个工具都贡献一段"用它做某事"，而那段话没有一个字提到"怎么够到它"；规则如果排在这些
    /// 引导之后，模型读完一整页"用 bash 做 X"就发出一次直呼，收到 <c>UNKNOWN_TOOL</c>，
    /// 然后判定这个部署自相矛盾。
    /// </remarks>
    private PromptSection CollapseSection() => new()
    {
        Name = "tools:ptc-only",
        Order = _prompts.GetSectionOrder("PTC_ONLY"),
        Text = PromptText.Dynamic(
            context => ModeFor(context.Scope) == ToolPresentationMode.Ptc ? PtcOnlyInstruction : string.Empty),
    };

    /// <summary>生成的 SDK 那一段（上游 <c>sdkSection</c>）。</summary>
    /// <returns>分区声明。</returns>
    /// <remarks>
    /// <para>
    /// <b><c>Interpolate = false</c> 是契约。</b> SDK 正文里满是 <c>{{…}}</c> 形状的字面量
    /// （类型字面量、模板占位），插值会把它们当变量替换掉——判据 180 钉的就是这件事
    /// （"preserves literal braces"）。
    /// </para>
    /// <para>
    /// <b>正文按**调用作用域**重新生成。</b> 一个在 ptc 部署下自选 native 的代理仍看得见全局这段
    /// 注册，所以它对 native 返回空串（空分区从渲染里被丢掉），而不是让谁去撤销注册。
    /// </para>
    /// </remarks>
    private PromptSection SdkSection() => new()
    {
        Name = "tools:sdk",
        Order = _prompts.GetSectionOrder("TOOLS_SDK"),
        Interpolate = false,
        Text = PromptText.Dynamic(context =>
        {
            var mode = ModeFor(context.Scope);
            if (mode == ToolPresentationMode.Native)
            {
                return string.Empty;
            }

            var runtime = RequirePtcRuntime(mode);
            var render = SdkRenderers[runtime.Language];
            return render(SdkSchemas(context.Scope), SdkProgramFormatOf(runtime.ProgramFormat));
        }),
    };

    /// <summary>把运行时报的求值形态映射成渲染器的两值枚举。</summary>
    /// <param name="programFormat">运行时报的形态。</param>
    /// <returns>渲染器用的形态。</returns>
    /// <remarks>
    /// <b>认不出来的形态按 REPL 处理，而不是抛。</b> 上游的类型是两值联合，报不出第三种；
    /// 本仓这里收的是无约束字符串，于是"报了个拼错的形态"只会让 SDK 少一段 <c>return</c> 说明——
    /// 而它会**同时**在 <see cref="RunCode.ResolveFlavor"/> 那边被 flavor 表拦住（那里只认两种
    /// 语言、一种 function-body）。两条路都不会静默给出错的语言。
    /// </remarks>
    private static SdkProgramFormat SdkProgramFormatOf(string programFormat) =>
        string.Equals(programFormat, PtcRuntime.FunctionBodyProgramFormat, StringComparison.Ordinal)
            ? SdkProgramFormat.FunctionBody
            : SdkProgramFormat.Repl;

    /// <summary>保留的 <c>run_code</c> 传输（上游 <c>requirePtcTransport</c>）。</summary>
    /// <returns>共享的那一份定义。</returns>
    /// <remarks>
    /// <para>
    /// <b>它永不进入全局层。</b> 逐代理的限制不许削掉它、作用域注册不许遮蔽它——上游靠"不进层、
    /// 由 <see cref="View"/> 最后追加"做到，而注册面那三条守卫（保留名 / 限制 / 折叠）是另一半。
    /// </para>
    /// <para>
    /// <b>第一次要用时才造。</b> 构造服务时还不知道哪些代理会跑 ptc，而这份定义持有桥的记账。
    /// 本片交给它的 <c>execute</c> 走到**上游 <c>run()</c> 的前六步**（校验 → 预算 → 常驻策略 →
    /// 升级审批 → 工作目录 → 取消检查），步骤的顺序本身是契约；调度与派发那一段归 B3.9h 余下。
    /// </para>
    /// </remarks>
    private ToolDefinition RequirePtcTransport() =>
        _ptcTransport ??= RunCode.Create(RunCodeExecuteAsync, PeekRuntime);

    /// <summary><c>run_code</c> 的一次执行：上游 <c>execute</c> 的全部（前六步 ＋ 派发桥）。</summary>
    /// <param name="arguments">已通过静态校验的参数。</param>
    /// <param name="run">这次执行的视图。</param>
    /// <returns>程序打印的行、返回值与文件约束结论。</returns>
    /// <exception cref="InvalidOperationException">
    /// 描述为空、没有运行时、升级参数配对不合法、预算不受支持或不合法、要升级但没有沙箱策略、
    /// 有代理但没有工作目录服务、或审批没通过。
    /// </exception>
    /// <exception cref="CodeRunFailedError">程序自己失败了（分类 ＋ 消息 ＋ 捕获输出）。</exception>
    /// <exception cref="OperationCanceledException">调用已经取消。</exception>
    /// <remarks>
    /// <para>
    /// <b>顺序是契约，不是风格。</b> 上游 <c>execute</c> 先在 <c>run()</c> **外面**判描述与运行时，
    /// 再在 <c>run()</c> 里按 `validateEscalationArgs` → 预算两条 → 常驻策略 → 升级 → 工作目录 →
    /// <c>throwIfAborted</c> 走。B3.9g 那一版把预算两条提到了升级校验之前——**那是错的**：
    /// 一次同时写坏 <c>sandbox_permissions</c> 与 <c>timeoutMs</c> 的调用，上游报的是升级参数那条
    /// （它先跑），我们报的是预算那条。§215 按上游改了回来，并补了一条判据钉住这一格。
    /// </para>
    /// <para>
    /// <b>两个服务是机会式消费的，两个是硬依赖。</b> 沙箱策略只在"运行时声明了
    /// <see cref="PtcRuntime.SandboxMode"/> 且这次真的要升级"时才读；工作目录只在"有代理"时读
    /// ----两者读不到时上游都是**响亮失败**（各自的字面量文案），不是静默降级。审批通道读不到
    /// 则相反：升级面自己会以"没有审批服务"失败关闭（§212 的五步里的第三步）。
    /// </para>
    /// <para>
    /// <b>整段 <c>run</c> 都被 <c>calls.run</c> 包着（§217）。</b> 上游从第 383 行到第 750 行的
    /// 全部内容都在那个闭包里，所以"换策略"取消的是**包括升级审批与工作目录在内**的整段，
    /// 不只是程序本体；门禁是 <c>runtime.sandboxMode === undefined || exec.agent === undefined</c>
    /// ——没有沙箱模式就没有"模式变了"这回事，没有主体就没有会话可登记。
    /// </para>
    /// </remarks>
    private async Task<object?> RunCodeExecuteAsync(object? arguments, ToolRunContext run)
    {
        var args = arguments as IReadOnlyDictionary<string, object?>
            ?? throw new InvalidOperationException("run_code arguments must be a lossless JSON object");

        // ① 描述：与运行时无关，任何部署上都该同样地失败。
        var description = args.TryGetValue("description", out var rawDescription) ? rawDescription as string : null;
        if (description is null || description.Trim().Length == 0)
        {
            throw new InvalidOperationException("invalid description: expected a non-empty string");
        }

        // ② 运行时：`requireRuntime()` 在 run() 外面（它读的是默认模式，不是这次调用的）。
        var runtime = RequirePtcRuntime(_defaultMode);
        var execution = run.Execution;

        // ③ 取消登记的门禁（上游 751 行）：没有沙箱模式的运行时、或没有主体的程序，
        // 直接跑；否则整段 `run` 都要在 `calls.run` 里——**包括升级审批与工作目录**，
        // 因为换策略时它们也必须被一起取消。
        return runtime.SandboxMode is null || execution.Agent is not { } owner
            ? await RunProgramAsync(args, run, execution, runtime, CallSignal(execution)).ConfigureAwait(false)
            : await _calls.RunAsync(
                SessionOf(owner).Id,
                CallSignal(execution),
                // 上游 `() => options.resolveSandboxPolicy(exec).mode`：**准入那一刻**才读。
                () => ResolveSandboxPolicy(owner).Mode,
                signal => RunProgramAsync(args, run, execution, runtime, signal)).ConfigureAwait(false);
    }

    /// <summary>上游那个 <c>run</c> 闭包：校验 → 预算 → 策略 → 审批 → 目录 → 派发桥。</summary>
    /// <param name="args">这次调用的参数表。</param>
    /// <param name="run">外层那次 <c>run_code</c> 的运行上下文（桥要用它记事件、延迟上下文）。</param>
    /// <param name="execution">这次执行。</param>
    /// <param name="runtime">挂着的运行时。</param>
    /// <param name="callSignal">交给这段运行的信号（直接调用时是外层那条，否则是 `calls.run` 合成的）。</param>
    /// <returns>输出契约要求的那棵树。</returns>
    /// <remarks>
    /// <b>审批与目录读的是 <paramref name="callSignal"/>，不是外层信号。</b> 上游那两个闭包都收
    /// <c>callSignal</c>；用外层那条会让"审批中"与"换策略"两条取消互不相干——一次
    /// <c>sandbox/mode</c> 会放过一个正在等审批的程序。
    /// </remarks>
    private async Task<object?> RunProgramAsync(
        IReadOnlyDictionary<string, object?> args,
        ToolRunContext run,
        ToolExecution execution,
        PtcRuntime runtime,
        AbortSignal callSignal)
    {
        // ④ 升级参数配对：**先于预算**（上游 run() 的第一句）。
        var sandboxPermissions = ArgText(args, "sandbox_permissions");
        var justification = ArgText(args, "justification");
        EscalationRules.ValidateArguments(sandboxPermissions, justification);

        // ⑤ 预算两条：先"这个运行时没有预算选项"，再"你给的预算不合法"——两件事两句话。
        var timeout = default(Optional<double?>);
        if (args.ContainsKey("timeoutMs"))
        {
            if (runtime.Timeout is null)
            {
                throw new InvalidOperationException("timeoutMs is not available for this PTC runtime");
            }

            if (!IsPositiveFinite(args["timeoutMs"]))
            {
                throw new InvalidOperationException("invalid timeoutMs: expected a positive finite number");
            }

            timeout = Optional<double?>.Of(TimeoutOf(args["timeoutMs"]));
        }

        // ⑥ 常驻策略：运行时没声明沙箱模式就没有"这一次的常驻策略"，也就没有可升级的地板。
        var standingPolicy = runtime.SandboxMode is null ? null : ResolveSandboxPolicy(execution.Agent);
        var policy = standingPolicy;

        // ⑦ 升级审批：两个参数都在才走；地板缺失是**这个运行时**不支持，不是用户写错了。
        if (sandboxPermissions is not null && justification is not null)
        {
            if (standingPolicy is null)
            {
                throw new InvalidOperationException("sandbox_permissions is not available for this PTC runtime");
            }

            // 审批的等待挂在 `callSignal` 上：走 `calls.run` 时那是**合成**信号，
            // 于是"换策略"也能把一次等着的审批取消掉（上游传的就是这个参数）。
            var approvedMode = await EscalationRules.ApproveAsync(
                new EscalationRequest
                {
                    RequestedMode = sandboxPermissions,
                    Justification = justification,
                    EffectiveMode = standingPolicy.Mode,
                    Subject = "program",
                },
                new EscalationApproval
                {
                    Approver = SeamEscalationApprover.Peek(_ctx),
                    Agent = execution.Agent,
                    CallId = execution.CallId,
                    ToolName = RunCodeName,
                    Signal = callSignal,
                }).ConfigureAwait(false);

            // 上游 `{ ...standingPolicy, mode: approvedMode }`：只换模式，根与会话身份照带。
            policy = standingPolicy with { Mode = approvedMode };
        }

        // ⑧ 工作目录：**只在有代理时**要这个服务（无代理的程序没有目录状态）。
        var cwd = execution.Agent is { } agent
            ? await ResolveWorkingDirectory(agent, callSignal).ConfigureAwait(false)
            : null;

        // ⑨ 取消检查：上游在派发之前只查这一处。
        callSignal.ThrowIfAborted();

        // ⑩ 派发桥：程序跑起来、子派发按调度规则走、结论映射成规范输出。
        var code = args.TryGetValue("code", out var rawCode) ? rawCode as string : null;
        if (code is null)
        {
            throw new InvalidOperationException("run_code requires a code string");
        }

        var output = await new PtcRunBridge(
            this,
            _ctx,
            run,
            runtime,
            policy,
            standingPolicy,
            cwd,
            code,
            timeout).RunAsync(callSignal).ConfigureAwait(false);

        // 交出去的是输出契约要求的那棵树，不是记录本身（`C325`）。
        return output.ToJson();
    }

    /// <summary>这次调用自己的信号；没有就发一条永不中止的。</summary>
    /// <param name="execution">这次执行。</param>
    /// <returns>一条可安全解引用的信号。</returns>
    /// <remarks>
    /// <b>上游没有这一格。</b> 它的 <c>calls.run(session, signal, …)</c> 总会给一条信号；
    /// 本仓的 <see cref="ToolExecution.Signal"/> 仍是可空的（上游的 <c>exec.signal</c> 必有），
    /// 所以这里补一条永不中止的兜底。发一条空信号的代价是一个分配，换来的是调用点不必写
    /// <c>?.</c>——那会让"取消"在几处之间悄悄分岔（一处传 null、一处传实信号）。
    /// </remarks>
    private static AbortSignal CallSignal(ToolExecution execution) =>
        execution.Signal ?? QuietSignal;

    /// <summary>永不中止的那一条（<see cref="CallSignal"/> 的兜底）。</summary>
    private static readonly AbortSignal QuietSignal = new AbortController().Signal;

    /// <summary>读沙箱策略服务；没装就响亮失败（上游 <c>dsh-tools: confined PTC runtime requires sandboxPolicy</c>）。</summary>
    /// <param name="agent">发起这次调用的代理；无代理时 <see langword="null"/>。</param>
    /// <returns>这一次的常驻策略。</returns>
    private SandboxExecutionPolicy ResolveSandboxPolicy(object? agent) =>
        _ctx.Get<ISandboxPolicySeam>(SandboxPolicyServiceName, strict: false) is { } policy
            ? policy.Resolve(agent)
            : throw new InvalidOperationException("dsh-tools: confined PTC runtime requires sandboxPolicy");

    /// <summary>取这个代理的工作目录；有代理而没有服务时响亮失败。</summary>
    /// <param name="agent">发起这次调用的代理。</param>
    /// <param name="signal">这次运行的信号（`calls.run` 之后是合成的那条）。</param>
    /// <returns>一个已存在的绝对目录。</returns>
    private async Task<string> ResolveWorkingDirectory(object agent, AbortSignal signal) =>
        await (_ctx.Get<IWorkingDirectorySeam>(WorkingDirectorySeamName, strict: false)
            ?? _ctx.Get<IWorkingDirectorySeam>(WorkingDirectoryServiceName, strict: false)
            ?? throw new InvalidOperationException("dsh-tools: run_code with an Agent requires workingDirectory"))
            .EnsureAsync(agent, signal).ConfigureAwait(false);

    /// <summary>取这个代理的会话；有代理而没有接缝时响亮失败。</summary>
    /// <param name="agent">发起这次调用的代理（作用域键，`C309`）。</param>
    /// <returns>这个代理的会话。</returns>
    /// <remarks>
    /// <b>与桥里那一份是同一个文案、同一个理由</b>：会话只有装配层知道（`C323`），
    /// 而"取不到会话"在登记这一步不能降级成"不登记"——那会让一次策略变更放过一个正在写盘的程序。
    /// </remarks>
    private Session SessionOf(object agent) =>
        _ctx.Get<IAgentSessionSeam>(AgentSessionServiceName, strict: false) is { } seam
            ? seam.SessionOf(agent)
            : throw new InvalidOperationException("dsh-tools: run_code with an Agent requires agentSession");

    /// <summary>给这个主体登记一次"保留环境的回收"（上游 <c>agent.ctx.effect(…, 'PTC retained environment')</c>）。</summary>
    /// <param name="agent">发起这次调用的代理（作用域键）。</param>
    /// <param name="runtime">这次要跑的那个运行时。</param>
    /// <remarks>
    /// <para>
    /// <b>一个"主体 × 提供者"只登记一次。</b> 同一条代理连着跑十个程序，只需要一次回收：
    /// 十次登记会让销毁时回收十遍，而每次回收都对着同一份环境。
    /// </para>
    /// <para>
    /// <b>先登记、后记入表。</b> 顺序反过来时，一次抛异常会让"记着登记过、实际没登记"——
    /// 那种状态下环境永远没人回收，而且**再也不会重试**（表里已经有它了）。
    /// </para>
    /// <para>
    /// <b>缺接缝时什么都不做。</b> 理由见 <see cref="IPtcStateOwnerSeam"/>：回收是"将来"的事，
    /// 本仓今天还没有代理循环的生产实现，做成硬依赖会让每一条既有判据都得先装一个假实现（`C338`）。
    /// </para>
    /// </remarks>
    internal void RetainEnvironment(object agent, PtcRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(runtime);

        if (_ctx.Get<IPtcStateOwnerSeam>(StateOwnerServiceName, strict: false) is not { } seam)
        {
            return;
        }

        var retained = _stateOwners.GetValue(agent, static _ => []);
        lock (retained)
        {
            if (retained.Contains(runtime))
            {
                return;
            }

            seam.Retain(agent, () => runtime.ReleaseAsync(agent));
            _ = retained.Add(runtime);
        }
    }

    /// <summary>读一格字符串参数；缺失或不是字符串都算 <see langword="null"/>。</summary>
    /// <param name="args">参数表。</param>
    /// <param name="name">参数名。</param>
    /// <returns>字符串值或 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>"不是字符串"与"没给"在升级参数上是同一件事。</b> 上游 <c>validateEscalationArgs</c>
    /// 收的是 <c>string | undefined</c>，类型检查在它之前（静态参数 schema 已经在注册表那层做过
    /// 一次 <c>type: string</c>）；到这里还出现非字符串，只可能是调用方绕过了 schema，
    /// 而那时"当成没给"会让升级被静默跳过——所以这里保留"非字符串 = 没给"，由升级面自己的
    /// 词表检查（目标必须在 <see cref="EscalationRules.Targets"/> 里）兜住。
    /// </remarks>
    private static string? ArgText(IReadOnlyDictionary<string, object?> args, string name) =>
        args.TryGetValue(name, out var value) ? value as string : null;

    /// <summary>一个 JSON 数字是否为正的有限值。</summary>
    /// <param name="value">参数里那一格。</param>
    /// <returns>正且有限时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>非数字一律是"不合法"，不是"没给"。</b> 上游 <c>typeof '1000'</c> 是字符串、
    /// <c>Number.isFinite('1000')</c> 为假 ⇒ 报"不合法"。判据 2346 的语料里就有它。
    /// </remarks>
    private static bool IsPositiveFinite(object? value) => value switch
    {
        double real => double.IsFinite(real) && real > 0,
        long integer => integer > 0,
        int integer => integer > 0,
        _ => false,
    };

    /// <summary>取一个已校验过的预算值（毫秒）。</summary>
    /// <param name="value">参数里那一格。</param>
    /// <returns>双精度毫秒数。</returns>
    /// <exception cref="InvalidOperationException">不是数字。</exception>
    /// <remarks>
    /// <b>它只可能收 <see cref="IsPositiveFinite"/> 放行过的值。</b> 走到这里的非数字只可能来自
    /// 一处漏改（把校验与取值分成两处读），所以这里响亮失败而不是落回 0——0 毫秒会让一次程序
    /// 立刻被判超时，而症状是"这个工具今天就是不工作"。
    /// </remarks>
    private static double TimeoutOf(object? value) => value switch
    {
        double real => real,
        long integer => integer,
        int integer => integer,
        _ => throw new InvalidOperationException("invalid timeoutMs: expected a positive finite number"),
    };

    /// <summary>把一份定义投影成模型能看的声明。</summary>
    /// <param name="definition">可见的工具定义。</param>
    /// <param name="detach">
    /// 要不要**当场**深拷贝参数表。上游两个消费者给的答案不同：
    /// <c>schemas()</c> / <c>sdkSchemas()</c> 传 <see langword="true"/>（这份声明要直接进请求字节，
    /// 拿到它的人改一笔就是改注册表），提示词提供者传 <see langword="false"/>
    /// （装配那一侧自己会再拷一次）。
    /// </param>
    /// <returns>只含名字、描述、参数与延迟装载标记的声明。</returns>
    /// <remarks>
    /// <b>白名单是类型本身，不是这里的一次复制。</b> 上游 <c>schemaOf</c> 要挑字段，是因为
    /// <c>ToolDefinition extends ToolSchema</c>——回调和方法都挂在那**同一个对象**上。
    /// 本仓的 <see cref="ToolDefinition"/> 是组合（持有 <see cref="ToolSchema"/> 一份），
    /// 于是"执行/收尾/呈现回调进不了模型输入"由类型保证；这一层只剩"要不要深拷贝参数"
    /// 一件事——而它**不是**可省的：`defineTool` 会快照（`C305`），**裸注册不会**
    /// （上游 <c>it('requires every raw registration to declare its canonical output')</c>
    /// 说明裸注册是一等路径）。
    /// </remarks>
    private static ToolSchema SchemaOf(ToolDefinition definition, bool detach)
    {
        // 挂了这个委托的工具**每次投影都重算**（`C317`）：上游那两个 `Object.defineProperty`
        // getter 只在被读时求值，而本仓的 `Schema` 是值快照。今天只有 `run_code` 挂它。
        var schema = definition.EmitSchema?.Invoke() ?? definition.Schema;
        return detach
            ? schema with { Parameters = JsonValues.Snapshot(schema.Parameters) }
            : schema;
    }

    private Action Layered(
        Func<ToolLayer, Action> action,
        string label,
        Context caller,
        bool notify = true)
    {
        var handle = _layers.Effect(caller, action, label, notify);
        return handle.Dispose;
    }

    private static bool Named(ToolRestriction filter, string name) =>
        (filter.Allow?.Contains(name, StringComparer.Ordinal) ?? false)
        || (filter.Deny?.Contains(name, StringComparer.Ordinal) ?? false);

    private static string Render(ToolPresentationMode mode) =>
        mode == ToolPresentationMode.Native ? "native" : "ptc";

    private static ToolRuntimeConfig ToolRuntimeConfigOf(object? raw)
    {
        if (raw is not IReadOnlyDictionary<string, object?> config)
        {
            return new ToolRuntimeConfig();
        }

        var mode = ToolPresentationMode.Native;
        if (config.TryGetValue("mode", out var declared) && declared is string text)
        {
            mode = text switch
            {
                "native" => ToolPresentationMode.Native,
                "ptc" => ToolPresentationMode.Ptc,
                _ => throw new InvalidOperationException(
                    $"tools mode must be one of \"native\" or \"ptc\", got \"{text}\""),
            };
        }

        var maxParallel = config.TryGetValue("maxParallelSubCalls", out var declaredMax) && declaredMax is int value ? value : 10;
        return new ToolRuntimeConfig(mode, maxParallel);
    }
}
