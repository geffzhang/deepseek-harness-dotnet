namespace Dsh.Tools;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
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
            () => ctx.Emit("tools/change"));

        ctx.Provide(ServiceName, this);

        var prompts = ctx.Get<PromptService>(PromptService.ServiceName)
            ?? throw new InvalidOperationException(
                "tools requires the systemPrompt service; load SystemPrompt first");

        // caller: ctx —— 这条注册跟着本插件的 fiber 走，卸载时一起消失。
        _ = prompts.Tools(context => WireSchemas(context.Scope), ctx);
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
    /// <b>本片只落 <see cref="ToolPresentationMode.Native"/> 这一支的登记语义。</b>
    /// 非 native 还要挂 SDK 与折叠两段提示词，而它们读 <c>ctx.ptcRuntime</c>；
    /// PTC 传输整体不在本片（`C304`）⇒ 非 native 在这里显式拒，而不是登记一个模型看不见的声明。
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

        if (mode != ToolPresentationMode.Native)
        {
            throw new NotSupportedException(
                $"tools.presentAs({mode}): the PTC presentation transport is not ported yet (C304)");
        }

        return Layered(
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

    /// <summary>跑一次调用：查表 → 调体 → 渲染内容。</summary>
    /// <param name="exec">已定型的一次调用。</param>
    /// <returns>物化的最终结局；工具与监听器的失败都变成失败结果，不往上抛。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exec"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这是"第一步"，不是管线。</b> 上游 <c>execute</c> 有六段：<c>tools/pre-execute</c>
    /// 瀑布、单调守卫、around 派发（含审批与沙箱）、<c>tools/post-execute</c>、定义自己的内容收尾、
    /// 最终通知。本片只落**查表 ＋ 调体 ＋ 投影内容**——够钉住"可见即可执行 / 不可见即
    /// 与不存在同形"这条判据，但**没有任何策略、审批、沙箱、超时与调度**。
    /// 登记在 `C304`：谁把它当完成的执行器用，谁的失败面就是错的。
    /// </para>
    /// <para>
    /// <b>失败一律物化成结果，不往上抛。</b> 未知工具是 <c>UNKNOWN_TOOL</c> 的可路由失败，
    /// 工具体抛错是它自己的失败——两条都带着模型能读的内容与机器能路由的 <see cref="ToolErrorInfo"/>。
    /// </para>
    /// </remarks>
    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionInput exec)
    {
        ArgumentNullException.ThrowIfNull(exec);

        var execution = exec.ToExecution();
        var definition = ResolveExecution(exec.Name, exec.Agent, exec.Parent is not null);
        if (definition is null)
        {
            var missing = new ToolNotFoundError(exec.Name);
            return Fail(missing.Message, new ToolErrorInfo(missing.Name, missing.Code));
        }

        object? value;
        try
        {
            value = await definition.Execute(exec.Arguments, new ToolRunContext(execution)).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return Fail(MessageOf(error), InfoOf(error));
        }

        IReadOnlyList<ContentBlock> content;
        try
        {
            content = definition.Output.Render(exec.Arguments, value);
        }
        catch (Exception error)
        {
            return Fail(MessageOf(error), InfoOf(error));
        }

        return new ToolExecutionResult.Success(value, content);
    }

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

    private ToolView View(object? scope) => ToolViewBuilder.Build(_layers, scope);

    private ToolProviderResult WireSchemas(object? scope)
    {
        var view = View(scope);
        var schemas = new List<ToolSchema>(view.Visible.Count);
        foreach (var definition in view.Visible.Values)
        {
            schemas.Add(SchemaOf(definition, detach: false));
        }

        return new ToolProviderResult(schemas, [.. view.KnownNames]);
    }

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
    private static ToolSchema SchemaOf(ToolDefinition definition, bool detach) =>
        detach
            ? definition.Schema with { Parameters = JsonValues.Snapshot(definition.Schema.Parameters) }
            : definition.Schema;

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

    private static ToolExecutionResult Fail(string message, ToolErrorInfo? info) =>
        new ToolExecutionResult.Failure(
            new ToolFailure(message, info),
            [new TextBlock($"Error: {message}")]);

    private static string MessageOf(Exception error) => error.Message;

    private static ToolErrorInfo? InfoOf(Exception error) => error switch
    {
        HarnessError harness => new ToolErrorInfo(harness.Name, harness.Code),
        _ => null,
    };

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
