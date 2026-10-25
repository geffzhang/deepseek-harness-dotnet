namespace Dsh.Ai;

using System.Runtime.CompilerServices;

/// <summary>一次调用的具体生成参数；缺省的那几项用所选路由自己的默认值。</summary>
public record LlmCallControls
{
    /// <summary>推理强度。</summary>
    public ReasoningEffortId? ReasoningEffort { get; init; }

    /// <summary>采样温度。</summary>
    public double? Temperature { get; init; }

    /// <summary>输出 token 上限。</summary>
    public int? MaxTokens { get; init; }

    /// <summary>停止序列。</summary>
    public IReadOnlyList<string>? Stop { get; init; }
}

/// <summary>一次会话请求的 provider / 模型 / 推理强度 / 采样标量。</summary>
/// <remarks>
/// <para>
/// 每个字段与 <see cref="GenerateOptions"/> 的同名字段一一对应。loop 从记录下来的
/// 请求头构造请求，而不是逐次接受这些值——它们是**能影响缓存复用的请求头状态**，
/// 请求 waterfall 会替换它们，而 loop 记录变化后的快照，不允许逐次静默漂移。
/// </para>
/// <para>
/// <b><see cref="Equals(LlmCallConfig?)"/> 被显式重写，不要用默认记录相等性。</b>
/// 默认实现会用 <see cref="object.Equals(object?)"/> 比较 <see cref="Stop"/> 这个列表的
/// **引用**，于是"内容相同但列表是另一个实例"被判成配置变了——而配置相等性正是
/// "这条请求要不要重建"的判据，判错会让每条请求都被重建、每轮多分配一份历史，
/// 而且永远不报错。上游为此专门写了一个 <c>callConfigEquals</c> 函数；
/// 本仓把那条规矩落到 <see cref="Equals(LlmCallConfig?)"/> 上，
/// 使 <c>==</c> 与显式比较<b>只有一份实现</b>，不会分叉。
/// </para>
/// </remarks>
public sealed record LlmCallConfig
{
    /// <summary>provider 路由。</summary>
    public required string Provider { get; init; }

    /// <summary>模型 id。</summary>
    public required string Model { get; init; }

    /// <summary>推理强度。</summary>
    public ReasoningEffortId? ReasoningEffort { get; init; }

    /// <summary>采样温度。</summary>
    public double? Temperature { get; init; }

    /// <summary>输出 token 上限。</summary>
    public int? MaxTokens { get; init; }

    /// <summary>停止序列。</summary>
    public IReadOnlyList<string>? Stop { get; init; }

    /// <summary>逐字段比较，<see cref="Stop"/> 按元素比。</summary>
    /// <param name="other">另一份配置。</param>
    /// <returns>每一项（含 <see cref="Stop"/> 的每个元素）都相同。</returns>
    /// <remarks>
    /// <b>两处刻意写成运算符而不是 <see cref="Nullable{T}.Equals(T)"/>：</b>
    /// <list type="number">
    /// <item><description>
    /// <see cref="Temperature"/> 用 <c>!=</c>，于是 NaN 与 NaN **不相等**——
    /// 与上游 <c>a.temperature !== b.temperature</c> 的 IEEE 语义一致；
    /// 若改用 <see cref="Nullable{T}.Equals(T)"/>，.NET 会判它们相等，
    /// 于是一条 NaN 温度的请求在上游算"变了"、在本仓算"没变"。
    /// </description></item>
    /// <item><description>
    /// <see cref="Stop"/> 用"一侧为 <see langword="null"/> 就按引用比"的口径：
    /// <see langword="null"/> 与空列表是**不同**的配置（上游同样是 <c>a.stop === b.stop</c>）。
    /// </description></item>
    /// </list>
    /// </remarks>
    public bool Equals(LlmCallConfig? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (!string.Equals(Provider, other.Provider, StringComparison.Ordinal)
            || !string.Equals(Model, other.Model, StringComparison.Ordinal)
            || ReasoningEffort != other.ReasoningEffort
            || Temperature != other.Temperature
            || MaxTokens != other.MaxTokens)
        {
            return false;
        }

        if (Stop is null || other.Stop is null)
        {
            return ReferenceEquals(Stop, other.Stop);
        }

        if (Stop.Count != other.Stop.Count)
        {
            return false;
        }

        for (var i = 0; i < Stop.Count; i++)
        {
            if (!string.Equals(Stop[i], other.Stop[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Provider, StringComparer.Ordinal);
        hash.Add(Model, StringComparer.Ordinal);
        hash.Add(ReasoningEffort);
        hash.Add(Temperature);
        hash.Add(MaxTokens);
        if (Stop is not null)
        {
            hash.Add(Stop.Count);
            for (var i = 0; i < Stop.Count; i++)
            {
                hash.Add(Stop[i], StringComparer.Ordinal);
            }
        }

        return hash.ToHashCode();
    }

    /// <summary>抽出其中的四项控制参数。</summary>
    /// <returns>控制参数视图（<see cref="Stop"/> 是复制的一份）。</returns>
    /// <remarks>
    /// <b><see cref="Stop"/> 要复制。</b> 这份控制参数会交给
    /// <c>ConfigureCall</c> 回调，而那是**用户代码**——上游给的是
    /// <c>structuredClone</c> 出来的副本，回调改了它也改不到原配置。
    /// 不复制的话，一个在回调里 <c>Stop.Add("x")</c> 的插件会静默改掉调用方的配置，
    /// 而那个配置随后还要与已解析结果做相等比较。
    /// </remarks>
    public LlmCallControls ToControls() => new()
    {
        ReasoningEffort = ReasoningEffort,
        Temperature = Temperature,
        MaxTokens = MaxTokens,
        Stop = Stop is null ? null : [.. Stop],
    };

    /// <summary>把控制参数绑定到一条路由上。</summary>
    /// <param name="controls">控制参数。</param>
    /// <param name="provider">provider 路由。</param>
    /// <param name="model">模型 id。</param>
    /// <returns>完整调用配置。</returns>
    public static LlmCallConfig FromControls(LlmCallControls controls, string provider, string model)
    {
        ArgumentNullException.ThrowIfNull(controls);
        return new LlmCallConfig
        {
            Provider = provider,
            Model = model,
            ReasoningEffort = controls.ReasoningEffort,
            Temperature = controls.Temperature,
            MaxTokens = controls.MaxTokens,
            Stop = controls.Stop,
        };
    }
}

/// <summary>一次调用里由**精确模型解析**给出、而不是调用方提议的生效字段。</summary>
/// <remarks>
/// 上游写成 <c>{ reasoningEffort?: true; maxTokens?: true }</c>——值只能是 <c>true</c>，
/// 存在即表示"这一项被适配器默认物化了"。本仓用两个布尔量表达同一件事：
/// 缺省的 <c>true</c> 与"字段不存在"在这两处没有可观察差别。
/// </remarks>
public sealed record LlmCallConfigAdapterDefaults
{
    /// <summary>推理强度来自适配器默认。</summary>
    public bool ReasoningEffort { get; init; }

    /// <summary>输出上限来自适配器默认。</summary>
    public bool MaxTokens { get; init; }
}

/// <summary>在套默认值与校验之前，对一次调用做的**同步、纯**配置。</summary>
/// <param name="controls">已脱离、已深冻结的提议控制参数（不含默认值）。</param>
/// <param name="model">已脱离、已深冻结、来自被捕获那代适配器的模型元数据。</param>
/// <returns>具体控制参数；缺省字段由路由默认值补齐。</returns>
/// <remarks>
/// 组合顺序由调用方决定，后写的覆盖先写的。返回值**改不了已捕获的路由**。
/// 抛错即否决这次准备（尚未 dispatch）；只有解析后的配置才是可记录的。
/// </remarks>
public delegate LlmCallControls ConfigureCall(
    LlmCallControls controls,
    LlmResolvedModelInfo model);

/// <summary>进程内标记：哪些请求对象是 <c>agent-loop</c> 装配出来的。</summary>
/// <remarks>
/// <para>
/// 上游用 <c>WeakSet&lt;GenerateOptions&gt;</c>。本仓用
/// <see cref="ConditionalWeakTable{TKey,TValue}"/>：它按**引用**判等（记录的值相等性
/// 在这里是错的——两条内容相同的请求对象本来就是两次调用），且不延长键的寿命。
/// </para>
/// <para>
/// <b>它标记的不是"这条请求可信"，而是"这条请求的内容是会话日志的纯函数"</b>
/// （上游的 reconstructability 约定）。所以 waterfall 上的监听器可以读它，
/// 但不该改写它——改了之后重放就对不上了。
/// </para>
/// </remarks>
public static class AgentLoopRequests
{
    private static readonly ConditionalWeakTable<GenerateOptions, object> Marks = new();

    /// <summary>把一条请求标记为由 agent loop 装配。</summary>
    /// <param name="request">loop 持有、即将交给 LLM dispatch 的请求封皮。</param>
    /// <returns>同一个对象（便于链式使用，与上游一致）。</returns>
    public static GenerateOptions Mark(GenerateOptions request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Marks.AddOrUpdate(request, request);
        return request;
    }

    /// <summary>判断这个请求对象是否由 agent loop 装配。</summary>
    /// <param name="request">在 LLM waterfall 上观察到的请求封皮。</param>
    /// <returns>是否被 <see cref="Mark"/> 记录过。</returns>
    public static bool Is(GenerateOptions request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Marks.TryGetValue(request, out _);
    }
}
