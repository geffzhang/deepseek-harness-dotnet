namespace Dsh.Compaction;

/// <summary>
/// 按模型路由解析压缩策略，并把它换算成具体的 token 预算
/// （上游 <c>compaction-basic/config.ts</c> 的 <c>resolveTargetPolicy</c> ＋ <c>resolveCompactSpec</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么这两步是纯逻辑。</b> 它们的输入只有"配置 + 模型身份 + 上下文窗口 + 预留输出"，
/// 输出是一份算好的预算；不读环境、不调模型、不碰会话。**所以判据能自立。**
/// </para>
/// <para>
/// <b>⚠️ 一个错误的预算配置在运行期是看不出因果的。</b> 它表现为"压缩没触发"或"压缩后还是超"，
/// 而这两种现象都可能来自别的原因。所以这里把五道约束都做成**加载期**失败，
/// 且每一条的诊断都说清"该改哪个数"。见 <see cref="ResolveCompactSpec"/>。
/// </para>
/// </remarks>
public static class CompactionPolicyResolver
{
    /// <summary>默认的压力阈值比例（上游 <c>DEFAULT_THRESHOLD_RATIO</c>）。</summary>
    public const double DefaultThresholdRatio = 0.8;

    /// <summary>默认的逐字保留比例（上游 <c>DEFAULT_RETAIN_RATIO</c>）。</summary>
    public const double DefaultRetainRatio = 0.16;

    /// <summary>默认的压缩留白（上游 <c>resolveConfig</c> 里的 <c>65_536</c>）。</summary>
    public const long DefaultHeadroomTokens = 65_536;

    /// <summary>默认的压缩重试次数。</summary>
    public const int DefaultCompactionRetries = 1;

    /// <summary>默认的溢出重试次数。</summary>
    public const int DefaultMaxOverflowRetries = 1;

    /// <summary>
    /// 合并顶层默认值与某个 exact-target 覆盖，得到该路由的合并策略。
    /// </summary>
    /// <param name="config">已校验的顶层默认值。</param>
    /// <param name="provider">路由的 provider。</param>
    /// <param name="model">路由的 model。</param>
    /// <returns>合并后的策略（尚未按容量换算）。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 匹配是"provider 与 model 都相等"的精确匹配，不是模式匹配。</b> 上游用
    /// <c>policy.provider === target.provider &amp;&amp; policy.model === target.model</c>。
    /// 不做成前缀/通配是因为**覆盖的后果太重**——一个通配规则会悄悄改变所有模型的预算，
    /// 而"为什么这个模型不压缩了"要查很久。
    /// </para>
    /// <para>
    /// <b>⚠️ 保留预算的继承有两层。</b> 上游先用顶层自己的 <c>retainTokens</c>/<c>retainRatio</c>
    /// 定一个"已解析的回退值"，再用覆盖项去替换它。所以覆盖项只写 `retainRatio` 时，
    /// 顶层显式给的 `retainTokens` **会被丢掉**——这是刻意的：两种形式互斥，混写无意义。
    /// </para>
    /// </remarks>
    public static ResolvedTargetPolicy ResolveTargetPolicy(
        ResolvedCompactionConfig config,
        string provider,
        string model)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(model);

        var target = new CompactionTarget(provider, model);
        var @override = config.ModelPolicies
            .FirstOrDefault(policy =>
                string.Equals(policy.Provider, provider, StringComparison.Ordinal)
                && string.Equals(policy.Model, model, StringComparison.Ordinal));

        // 顶层自己解析出的保留回退值：显式 token 数优先于比例。
        var inherited = config.RetainTokens is not null
            ? Retention.ByTokens(config.RetainTokens.Value)
            : Retention.ByRatio(config.RetainRatio ?? DefaultRetainRatio);

        return new ResolvedTargetPolicy
        {
            Target = target,
            ThresholdRatio = @override?.ThresholdRatio ?? config.ThresholdRatio ?? DefaultThresholdRatio,
            HeadroomTokens = @override?.HeadroomTokens ?? config.HeadroomTokens ?? DefaultHeadroomTokens,
            Retention = MergeRetention(@override, inherited),
            SummarizationProvider = @override?.SummarizationProvider ?? config.SummarizationProvider ?? string.Empty,
            SummarizationModel = @override?.SummarizationModel ?? config.SummarizationModel ?? string.Empty,
            MaxTokens = @override?.MaxTokens ?? config.MaxTokens ?? DefaultHeadroomTokens,
            CompactionRetries = @override?.CompactionRetries ?? config.CompactionRetries ?? DefaultCompactionRetries,
            MaxOverflowRetries = @override?.MaxOverflowRetries ?? config.MaxOverflowRetries ?? DefaultMaxOverflowRetries,
        };
    }

    /// <summary>
    /// 把一份合并策略按模型容量换算成具体的 token 预算。
    /// </summary>
    /// <param name="policy">该路由的合并策略。</param>
    /// <param name="contextWindow">该模型的上下文窗口（正整数）。</param>
    /// <param name="reservedCompletionTokens">一次路由请求预留的输出 token（非负整数）。</param>
    /// <returns>算好的压力与保留预算。</returns>
    /// <exception cref="CompactionConfigException">五道约束之一不满足。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 五道约束，每一条都必须在加载期就失败：</b>
    /// </para>
    /// <list type="number">
    /// <item><c>contextWindow</c> 必须是正整数；</item>
    /// <item><c>reservedCompletionTokens</c> 必须是非负整数；</item>
    /// <item>消息预算（窗口减预留输出）必须 &gt; 0——否则这个模型连一条消息都放不下；</item>
    /// <item>压力预算（消息预算减留白）必须 &gt; 0——否则压缩永远不会触发；</item>
    /// <item><b>保留预算必须小于阈值</b>——否则"该压缩了"与"要保留这么多"自相矛盾。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 为什么第 4、5 条特别重要。</b> 它们不自相矛盾地失败，而是**表现为"压缩从不触发"**：
    /// 压力阈值算出来比保留量还小，于是每次判定都是"还没到阈值"，而实际上下文一直在涨。
    /// 那种现象在运行期看起来像是"压缩策略太保守"，很难追到配置上。
    /// </para>
    /// </remarks>
    public static ResolvedCompactSpec ResolveCompactSpec(
        ResolvedTargetPolicy policy,
        long contextWindow,
        long reservedCompletionTokens)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var targetKey = $"{policy.Target.Provider}/{policy.Target.Model}";

        // ① 窗口必须是正整数。
        if (contextWindow <= 0)
        {
            throw new CompactionConfigException(
                targetKey,
                $"contextWindow ({contextWindow}) must be a positive integer");
        }

        // ② 预留输出必须是非负整数。
        if (reservedCompletionTokens < 0)
        {
            throw new CompactionConfigException(
                targetKey,
                $"reservedCompletionTokens ({reservedCompletionTokens}) must be a non-negative integer");
        }

        // ③ 消息预算必须为正。
        var messageBudgetTokens = contextWindow - reservedCompletionTokens;
        if (messageBudgetTokens <= 0)
        {
            throw new CompactionConfigException(
                targetKey,
                $"{targetKey} reserves {reservedCompletionTokens} completion tokens of its "
                + $"{contextWindow}-token context window, leaving no message budget; configure "
                + "the adapter model's contextWindow above the effective request maxTokens");
        }

        // ④ 压力预算必须为正。
        var pressureBudgetTokens = messageBudgetTokens - policy.HeadroomTokens;
        if (pressureBudgetTokens <= 0)
        {
            throw new CompactionConfigException(
                targetKey,
                $"{targetKey} reserves {reservedCompletionTokens} completion tokens and "
                + $"{policy.HeadroomTokens} headroom tokens of its {contextWindow}-token context "
                + "window, leaving no pressure budget; reduce the effective request maxTokens or "
                + "compaction headroomTokens, or configure a larger adapter model contextWindow");
        }

        // ⚠️ 阈值取「窗口比例」与「压力预算」的较小者：两者都可能成为瓶颈，
        //    取小的才保证压缩在真正撑爆之前触发。
        var thresholdTokens = (long)Math.Floor(
            Math.Min(contextWindow * policy.ThresholdRatio, pressureBudgetTokens));

        var retainTokens = policy.Retention.Tokens
            ?? (long)Math.Floor(messageBudgetTokens * (policy.Retention.Ratio ?? DefaultRetainRatio));

        // ⑤ 保留必须小于阈值。
        if (retainTokens >= thresholdTokens)
        {
            throw new CompactionConfigException(
                targetKey,
                $"{targetKey} retainTokens ({retainTokens}) must be less than threshold tokens {thresholdTokens}");
        }

        return new ResolvedCompactSpec
        {
            Target = policy.Target,
            ContextWindow = contextWindow,
            ThresholdRatio = policy.ThresholdRatio,
            ThresholdTokens = thresholdTokens,
            RetainTokens = retainTokens,
            SummarizationProvider = policy.SummarizationProvider,
            SummarizationModel = policy.SummarizationModel,
            MaxTokens = policy.MaxTokens,
            CompactionRetries = policy.CompactionRetries,
            MaxOverflowRetries = policy.MaxOverflowRetries,
        };
    }

    /// <summary>覆盖项的保留形式优先于继承的回退值。</summary>
    /// <param name="override">覆盖项；可能为 <see langword="null"/>。</param>
    /// <param name="fallback">继承的回退值。</param>
    /// <returns>最终采用的保留形式。</returns>
    private static Retention MergeRetention(ModelCompactPolicy? @override, Retention fallback)
    {
        if (@override?.RetainTokens is not null) return Retention.ByTokens(@override.RetainTokens.Value);
        if (@override?.RetainRatio is not null) return Retention.ByRatio(@override.RetainRatio.Value);
        return fallback;
    }
}

/// <summary>一次模型路由的身份。</summary>
/// <param name="Provider">provider 名。</param>
/// <param name="Model">model 名。</param>
public sealed record CompactionTarget(string Provider, string Model);

/// <summary>保留预算的两种互斥形式（上游 <c>ResolvedRetention</c>）。</summary>
/// <remarks>
/// <b>⚠️ 两种形式互斥，不能同时有值。</b> 上游用联合类型表达（<c>{retainTokens}</c> 或 <c>{retainRatio}</c>）。
/// 同时给两个会让"到底以哪个为准"变成一个隐式约定——所以这里用「二选一」而不是「两个可空字段」。
/// </remarks>
public sealed class Retention
{
    private Retention(long? tokens, double? ratio)
    {
        Tokens = tokens;
        Ratio = ratio;
    }

    /// <summary>以绝对 token 数保留。</summary>
    public long? Tokens { get; }

    /// <summary>以消息预算的比例保留。</summary>
    public double? Ratio { get; }

    /// <summary>按绝对 token 数。</summary>
    /// <param name="tokens">token 数。</param>
    /// <returns>保留形式。</returns>
    public static Retention ByTokens(long tokens) => new(tokens, null);

    /// <summary>按比例。</summary>
    /// <param name="ratio">比例。</param>
    /// <returns>保留形式。</returns>
    public static Retention ByRatio(double ratio) => new(null, ratio);
}

/// <summary>一个 exact-target 的策略覆盖（上游 <c>ModelCompactPolicyConfig</c>）。</summary>
/// <remarks>
/// <b>⚠️ 全部字段可空，因为覆盖是"稀疏"的。</b> 只写想改的那几个，其余继承顶层——
/// 这也是为什么 <see cref="CompactionPolicyResolver.ResolveTargetPolicy"/> 里每一步都是
/// `override?.X ?? config.X ?? default` 的三级回退。
/// </remarks>
public sealed record ModelCompactPolicy
{
    /// <summary>这个覆盖针对的 provider。</summary>
    public required string Provider { get; init; }

    /// <summary>这个覆盖针对的 model。</summary>
    public required string Model { get; init; }

    /// <summary>压力阈值比例覆盖。</summary>
    public double? ThresholdRatio { get; init; }

    /// <summary>压缩留白覆盖。</summary>
    public long? HeadroomTokens { get; init; }

    /// <summary>保留 token 数覆盖。</summary>
    public long? RetainTokens { get; init; }

    /// <summary>保留比例覆盖。</summary>
    public double? RetainRatio { get; init; }

    /// <summary>摘要 provider 覆盖。</summary>
    public string? SummarizationProvider { get; init; }

    /// <summary>摘要 model 覆盖。</summary>
    public string? SummarizationModel { get; init; }

    /// <summary>摘要输出上限覆盖。</summary>
    public long? MaxTokens { get; init; }

    /// <summary>压缩重试次数覆盖。</summary>
    public int? CompactionRetries { get; init; }

    /// <summary>溢出重试次数覆盖。</summary>
    public int? MaxOverflowRetries { get; init; }
}

/// <summary>已解析的顶层配置（上游 <c>ResolvedConfig</c> 的本仓投影）。</summary>
public sealed record ResolvedCompactionConfig
{
    /// <summary>压力阈值比例。</summary>
    public double? ThresholdRatio { get; init; }

    /// <summary>压缩留白。</summary>
    public long? HeadroomTokens { get; init; }

    /// <summary>保留 token 数。</summary>
    public long? RetainTokens { get; init; }

    /// <summary>保留比例。</summary>
    public double? RetainRatio { get; init; }

    /// <summary>摘要 provider。</summary>
    public string? SummarizationProvider { get; init; }

    /// <summary>摘要 model。</summary>
    public string? SummarizationModel { get; init; }

    /// <summary>摘要输出上限。</summary>
    public long? MaxTokens { get; init; }

    /// <summary>压缩重试次数。</summary>
    public int? CompactionRetries { get; init; }

    /// <summary>溢出重试次数。</summary>
    public int? MaxOverflowRetries { get; init; }

    /// <summary>exact-target 覆盖表。</summary>
    public IReadOnlyList<ModelCompactPolicy> ModelPolicies { get; init; } = [];
}

/// <summary>合并后、未按容量换算的路由策略（上游 <c>ResolvedTargetPolicy</c>）。</summary>
public sealed record ResolvedTargetPolicy
{
    /// <summary>这份策略针对的路由。</summary>
    public required CompactionTarget Target { get; init; }

    /// <summary>压力阈值比例。</summary>
    public required double ThresholdRatio { get; init; }

    /// <summary>压缩留白。</summary>
    public required long HeadroomTokens { get; init; }

    /// <summary>保留形式。</summary>
    public required Retention Retention { get; init; }

    /// <summary>摘要 provider。</summary>
    public required string SummarizationProvider { get; init; }

    /// <summary>摘要 model。</summary>
    public required string SummarizationModel { get; init; }

    /// <summary>摘要输出上限。</summary>
    public required long MaxTokens { get; init; }

    /// <summary>压缩重试次数。</summary>
    public required int CompactionRetries { get; init; }

    /// <summary>溢出重试次数。</summary>
    public required int MaxOverflowRetries { get; init; }
}

/// <summary>按容量算好的预算（上游 <c>ResolvedCompactSpec</c>）。</summary>
public sealed record ResolvedCompactSpec
{
    /// <summary>这份预算针对的路由。</summary>
    public required CompactionTarget Target { get; init; }

    /// <summary>该模型的上下文窗口。</summary>
    public required long ContextWindow { get; init; }

    /// <summary>压力阈值比例。</summary>
    public required double ThresholdRatio { get; init; }

    /// <summary>触发压缩的 token 阈值。</summary>
    public required long ThresholdTokens { get; init; }

    /// <summary>逐字保留的近期尾巴 token 数。</summary>
    public required long RetainTokens { get; init; }

    /// <summary>摘要 provider。</summary>
    public required string SummarizationProvider { get; init; }

    /// <summary>摘要 model。</summary>
    public required string SummarizationModel { get; init; }

    /// <summary>摘要输出上限。</summary>
    public required long MaxTokens { get; init; }

    /// <summary>压缩重试次数。</summary>
    public required int CompactionRetries { get; init; }

    /// <summary>溢出重试次数。</summary>
    public required int MaxOverflowRetries { get; init; }
}

/// <summary>压缩配置在加载期就被判为不可用（上游 <c>TargetPressureConfigError</c>）。</summary>
public sealed class CompactionConfigException : Exception
{
    /// <summary>建一个配置失败。</summary>
    /// <param name="target">出问题的路由键。</param>
    /// <param name="problem">具体问题（含"该改哪个数"）。</param>
    public CompactionConfigException(string target, string problem)
        : base($"{target}: {problem}")
    {
        Target = target;
        Problem = problem;
    }

    /// <summary>出问题的路由键。</summary>
    public string Target { get; }

    /// <summary>具体问题。</summary>
    public string Problem { get; }
}
