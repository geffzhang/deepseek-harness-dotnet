namespace Dsh.Tools;

using Dsh.Cordis;
using Dsh.Scope;

/// <summary>模型看到工具的形式（上游 <c>ToolPresentationMode</c>：<c>'native' | 'ptc'</c>）。</summary>
/// <remarks>
/// <b>枚举而不是带标签的联合。</b> 上游写成 <c>{ kind: 'parallel' } | { kind: 'exclusive' }</c>
/// 这种形状是为了让判别式成为运行期可读的一格，而两个事例都不带载荷——本仓对
/// "封闭的一组标量"用枚举（`InboxTarget` / <c>programFormat</c> 的先例），
/// 判别式仍在（<see cref="ToolExecutionMode"/> 本身），只是不再藏在对象里。
/// </remarks>
public enum ToolPresentationMode
{
    /// <summary>模型直接调用工具名。</summary>
    Native,

    /// <summary>模型只调 <c>run_code</c>，其余工具在程序里调到。</summary>
    Ptc,
}

/// <summary>一次调度的并发许可（上游 <c>ToolExecutionMode</c>）。</summary>
/// <remarks>
/// <b>只有"恰好是 true"才并行。</b> 未知工具、被折叠、没声明分类器、分类器抛错、
/// 分类器返回真值但不是布尔——全部落 <see cref="Exclusive"/>。这条"失败即独占"
/// 是调度器的安全边，不是性能旋钮。
/// </remarks>
public enum ToolExecutionMode
{
    /// <summary>可以和其它调用同时跑。</summary>
    Parallel,

    /// <summary>必须自己跑。</summary>
    Exclusive,
}

/// <summary>给某个代理作用域的一份全局工具掩码（上游 <c>ToolRestriction</c>）。</summary>
/// <param name="Allow">保留的全局工具名；其余全局工具被移除。省略表示不按白名单过滤。</param>
/// <param name="Deny">移除的全局工具名。省略表示不按黑名单过滤。</param>
/// <remarks>
/// 两者都给时取交集（先按 <paramref name="Allow"/> 保留、再按 <paramref name="Deny"/> 去掉）。
/// <b>作用域自己的注册永远不被自己的过滤影响</b>——委派运行时把子代理的上报工具注册进
/// 子代理自己的层，一份"只允许这些能力"的白名单不该把它应答用的机制也削掉。
/// </remarks>
public sealed record ToolRestriction(
    IReadOnlyList<string>? Allow = null,
    IReadOnlyList<string>? Deny = null);

/// <summary>一次注册时**编译**过的过滤（上游 <c>CompiledToolRestriction</c>）。</summary>
/// <param name="Allow">保留集合；省略表示这一条没有白名单。</param>
/// <param name="Deny">移除集合；省略表示这一条没有黑名单。</param>
/// <remarks>
/// <b>值在注册那一刻定下来，之后调用方改它自己的列表不影响注册表。</b> 上游那条判据
/// （`compiles the readonly filter values at registration`）判的就是这件事：传进去的
/// <c>deny</c> 之后再 <c>push</c>，名字必须仍然可见。所以这里不是保存引用，而是复制成集合。
/// </remarks>
internal sealed record CompiledToolRestriction(
    IReadOnlySet<string>? Allow,
    IReadOnlySet<string>? Deny);

/// <summary>执行前的单调守卫（上游 <c>ToolGuard</c>）。</summary>
/// <param name="Execution">受身份保护的调用视图。</param>
/// <returns>拒绝理由；<see langword="null"/> 表示不改变结论。</returns>
/// <remarks>
/// <b>没有"允许"这个返回值</b>，所以监听器之间的顺序永远不会把一次拒绝翻回允许。
/// </remarks>
public delegate string? ToolGuard(ToolExecution Execution);

/// <summary>一个作用域对工具注册表的完整贡献（上游 <c>ToolLayer</c>）。</summary>
/// <remarks>
/// <b>四张表一起判空。</b> 只要还有一张非空，这一层就不能从聚合里摘掉——
/// 否则会出现"层没了，别的表里还活着的注册也一起丢了"。
/// </remarks>
internal sealed class ToolLayer : IScopeLayer
{
    /// <summary>按名字索引、保持插入序的工具定义。</summary>
    public NamedEntries<ToolDefinition> Tools { get; }

    /// <summary>这一层声明过的过滤，按注册序。</summary>
    public AnonymousEntries<CompiledToolRestriction> Restrictions { get; } = new();

    /// <summary>这一层声明过的守卫，按注册序。</summary>
    public AnonymousEntries<ToolGuard> Guards { get; } = new();

    /// <summary>
    /// 这一层的代理**自己**声明的呈现形式；省略表示跟随部署默认。
    /// </summary>
    /// <remarks>
    /// <b>一格而不是一张表。</b> "这个代理的模型看到哪种形式"有两个答案不是合并而是矛盾，
    /// 所以第二次声明要抛错（见 <see cref="ToolRuntime.PresentAs"/>）。
    /// </remarks>
    public ToolPresentationMode? Mode { get; internal set; }

    /// <summary>造一层。</summary>
    /// <param name="scope">这一层的作用域键；<see langword="null"/> 表示全局层。</param>
    public ToolLayer(object? scope)
    {
        Tools = new NamedEntries<ToolDefinition>(name => new InvalidOperationException(
            scope is null
                ? $"tool \"{name}\" is already registered (for a per-agent variant, register through that agent's `agent.ctx` instead)"
                : $"tool \"{name}\" is already registered in this scope"));
    }

    /// <inheritdoc />
    public bool IsEmpty() =>
        Tools.IsEmpty && Restrictions.IsEmpty && Guards.IsEmpty && Mode is null;

    /// <summary>这一层的每一条过滤是否都放行某个全局工具名。</summary>
    /// <param name="name">全局工具名。</param>
    /// <returns>所有过滤都放行时为 <see langword="true"/>。</returns>
    /// <remarks><b>过滤之间取交集</b>：任何一条说不放行，就是不放过。</remarks>
    public bool Admits(string name)
    {
        foreach (var filter in Restrictions.Values())
        {
            if ((filter.Allow is { } allow && !allow.Contains(name))
                || (filter.Deny is { } deny && deny.Contains(name)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>这一层第一个说不的守卫。</summary>
    /// <param name="execution">这次调用的执行视图。</param>
    /// <returns>第一个非空的拒绝理由；都不拒绝时为 <see langword="null"/>。</returns>
    public string? GuardReason(ToolExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);

        foreach (var guard in Guards.Values())
        {
            var reason = guard(execution);
            if (reason is not null)
            {
                return reason;
            }
        }

        return null;
    }
}

/// <summary>一个作用域需要的全部注册表事实，一次层遍历算出来（上游 <c>ToolView</c>）。</summary>
/// <param name="Visible">过滤、遮蔽与保留传输之后仍然可见的定义，**按插入序**。</param>
/// <param name="KnownNames">过滤之前的名字全集（提示词顺序校验用）。</param>
/// <param name="RestrictableNames">这一作用域**可以命名**的全局名字（过滤注册校验用）。</param>
/// <remarks>
/// <b>三个集合是同一次遍历的产物，不能分开算。</b> 分开算就有三份"哪个名字在哪儿"的答案，
/// 而它们的分歧只会以"白名单里写了个真实存在的名字却被判未知"这种形态出现。
/// </remarks>
internal sealed record ToolView(
    IReadOnlyDictionary<string, ToolDefinition> Visible,
    IReadOnlySet<string> KnownNames,
    IReadOnlySet<string> RestrictableNames);

/// <summary>模型请求了一个注册表里没有（或对它不可见）的工具（上游 <c>ToolNotFoundError</c>）。</summary>
/// <remarks>
/// 继承 <see cref="Dsh.Ai.HarnessError"/>，因此 <c>UNKNOWN_TOOL</c> 与工具自己抛的错一样可路由：
/// 重试、沙箱与重放都能把它和工具体的失败区分开。
/// </remarks>
public sealed class ToolNotFoundError : Dsh.Ai.HarnessError
{
    /// <summary>稳定的机器可路由码。</summary>
    public const string ErrorCode = "UNKNOWN_TOOL";

    /// <summary>造一个"工具不存在"的失败。</summary>
    /// <param name="toolName">调用方要的那个名字。</param>
    /// <param name="reachableFrom">这个名字**可见**、只是当前呈现形式不让直呼时，该怎么够到它。</param>
    public ToolNotFoundError(string toolName, string? reachableFrom = null)
        : base(
            reachableFrom is null
                ? $"unknown tool \"{toolName}\""
                : $"unknown tool \"{toolName}\": {reachableFrom}",
            ErrorCode)
    {
        ToolName = toolName;
    }

    /// <summary>被请求的名字。</summary>
    public string ToolName { get; }
}

/// <summary>工具层的一张生效表：把全局层与作用域链的影子条目合并成插入序映射。</summary>
/// <remarks>
/// <b>这里只有一件事值得单独成一个类：合并的枚举器要能被"看不见的调用"复用。</b>
/// 三个消费点（<see cref="ToolRuntime.Get"/> / <see cref="ToolRuntime.Schemas"/> /
/// <see cref="ToolRuntime.ExecutionMode"/>）都走 <see cref="ToolRuntime.View"/>，
/// 于是"可见性"只有一份实现。
/// </remarks>
internal static class ToolViewBuilder
{
    /// <summary>算一个作用域的完整视图。</summary>
    /// <param name="layers">层聚合。</param>
    /// <param name="scope">观察作用域；<see langword="null"/> 表示全局视图。</param>
    /// <param name="reserved">
    /// 最后追加的呈现基础设施（<c>run_code</c>）；<see langword="null"/> 表示这一作用域不呈现它。
    /// </param>
    /// <returns>三个集合都填好的视图。</returns>
    /// <remarks>
    /// <b><paramref name="reserved"/> 只进 <see cref="ToolView.Visible"/>。</b> 上游那三行写在
    /// <c>knownNames</c> / <c>restrictableNames</c> 冻结**之后**，于是 <c>run_code</c>
    /// 是"看得见但不可以被 <c>restrict()</c> 命名"的：一份写着 <c>allow: ['run_code']</c> 的
    /// 限制必须响亮失败（它是保留名），而一份没写它的白名单也不该把它削掉。
    /// </remarks>
    public static ToolView Build(ScopeLayers<ToolLayer> layers, object? scope, ToolDefinition? reserved)
    {
        ArgumentNullException.ThrowIfNull(layers);

        var chain = layers.ChainLayers(scope);
        // 链盲：这是**唯一**一层由该作用域自己拥有、而不是继承来的贡献。
        var own = layers.Peek(scope);

        var inherited = new List<KeyValuePair<string, ToolDefinition>>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        Collect(inherited, index, layers.Global.Tools);
        foreach (var layer in chain)
        {
            if (ReferenceEquals(layer, own))
            {
                continue;
            }

            Collect(inherited, index, layer.Tools);
        }

        var visible = new OrderedDictionary<string, ToolDefinition>(StringComparer.Ordinal);
        var knownNames = new HashSet<string>(StringComparer.Ordinal);
        var restrictableNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in inherited)
        {
            knownNames.Add(entry.Key);
            restrictableNames.Add(entry.Key);
            // 过滤沿**整条链**取交集：链上任何一层都可以为它下面的所有作用域遮蔽一个继承来的名字。
            var admitted = true;
            foreach (var layer in chain)
            {
                if (!layer.Admits(entry.Key))
                {
                    admitted = false;
                    break;
                }
            }

            if (admitted)
            {
                visible[entry.Key] = entry.Value;
            }
        }

        // 自己的注册放在最后：它遮蔽继承来的同名条目，而且**在上面那道过滤之外**。
        if (own is not null)
        {
            foreach (var entry in own.Tools.Entries())
            {
                knownNames.Add(entry.Key);
                visible[entry.Key] = entry.Value;
            }
        }

        // 呈现基础设施最后解析，且在能力过滤之外：注册面拒绝这个保留名，所以这一次插入
        // 同时也是一条不变式断言。按作用域判定——一个 native 的代理不该在派发表里找到它。
        if (reserved is not null)
        {
            visible[reserved.Name] = reserved;
        }

        return new ToolView(visible, knownNames, restrictableNames);
    }

    private static void Collect(
        List<KeyValuePair<string, ToolDefinition>> into,
        Dictionary<string, int> index,
        NamedEntries<ToolDefinition> entries)
    {
        foreach (var entry in entries.Entries())
        {
            if (index.TryGetValue(entry.Key, out var at))
            {
                // 同名覆盖：**位置保留首次出现处**（上游 `Map.set` 的语义），
                // 于是"某个作用域覆盖了一个工具"不会改变模型看到的工具顺序。
                into[at] = entry;
            }
            else
            {
                index[entry.Key] = into.Count;
                into.Add(entry);
            }
        }
    }
}
