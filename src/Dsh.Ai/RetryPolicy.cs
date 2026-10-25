namespace Dsh.Ai;

/// <summary>有界指数退避：每个本地延迟周围做对称抖动。</summary>
public sealed record BackoffConfig
{
    /// <summary>初始本地指数退避延迟（毫秒），默认 500。</summary>
    public double? InitialDelayMs { get; init; }

    /// <summary>本地调度或接受的 provider 延迟上限（毫秒），默认 10000。</summary>
    public double? MaxDelayMs { get; init; }

    /// <summary>围绕 1 的对称随机倍数范围，默认 0.1。</summary>
    public double? JitterRatio { get; init; }
}

/// <summary>一条 provider 路由的模型请求重试策略配置。</summary>
/// <remarks>
/// 上游是 <c>NormalRetryPolicyConfig | AlwaysRetryPolicyConfig</c> 的字符串判别联合。
/// 本仓用抽象记录 + <see cref="Mode"/> 表达，子类就是两个成员——
/// "第三种 mode"在类型层不存在，于是上游那条 <c>default: throw '... must be "normal" or "always"'</c>
/// 的路径在本仓不可达（见 <c>C077</c>）。
/// </remarks>
public abstract record RetryPolicyConfig
{
    /// <summary>判别字段的 wire 拼写。</summary>
    public abstract string Mode { get; }
}

/// <summary>当前的有界瞬时失败重试行为。</summary>
public sealed record NormalRetryPolicyConfig : RetryPolicyConfig
{
    /// <inheritdoc />
    public override string Mode => "normal";

    /// <summary>第一次请求之后最多还能重试几次，默认 5。</summary>
    public long? MaxRetries { get; init; }

    /// <summary>可以重试的稳定失败码集合。</summary>
    public IReadOnlyList<string>? RetryableCodes { get; init; }

    /// <summary>本地指数退避与抖动的配置。</summary>
    public BackoffConfig? Backoff { get; init; }
}

/// <summary>对一条路由上**任何**模型请求失败都无限重试的行为。</summary>
/// <remarks>
/// 分层配置在切到 <c>always</c> 之后可能残留只在 normal 下有意义的字段
/// （<c>maxRetries</c> / <c>retryableCodes</c>）。上游把它们显式放进"允许的键"里，
/// 于是切换模式不会因为残留字段报错、而那些值被忽略。
/// 本仓的类型里根本没有这两个字段，反序列化时会自然丢弃——可观察行为相同（<c>C078</c>）。
/// </remarks>
public sealed record AlwaysRetryPolicyConfig : RetryPolicyConfig
{
    /// <inheritdoc />
    public override string Mode => "always";

    /// <summary>本地指数退避与抖动的配置。</summary>
    public BackoffConfig? Backoff { get; init; }
}

/// <summary>两种模式共用的、已完全解析的退避参数。</summary>
/// <param name="InitialDelayMs">初始延迟（毫秒）。</param>
/// <param name="MaxDelayMs">延迟上限（毫秒）。</param>
/// <param name="JitterRatio">抖动比例。</param>
public sealed record ResolvedRetryBackoff(double InitialDelayMs, double MaxDelayMs, double JitterRatio);

/// <summary>适配器路由注册时被捕获的、不可变的 provider 策略。</summary>
/// <remarks>
/// 上游让两个已解析子类**继承** <c>ResolvedRetryBackoff</c>（扁平字段），
/// 本仓改成组合（<see cref="Backoff"/>）。形状差异，行为相同（<c>C079</c>）：
/// 消费方读 <c>policy.Backoff.InitialDelayMs</c> 而不是 <c>policy.initialDelayMs</c>。
/// </remarks>
public abstract record ResolvedRetryPolicy
{
    /// <summary>判别字段的 wire 拼写。</summary>
    public abstract string Mode { get; }

    /// <summary>已解析的退避参数。</summary>
    public required ResolvedRetryBackoff Backoff { get; init; }
}

/// <summary>已解析的有界瞬时失败重试策略。</summary>
public sealed record ResolvedNormalRetryPolicy : ResolvedRetryPolicy
{
    /// <inheritdoc />
    public override string Mode => "normal";

    /// <summary>第一次请求之后最多还能重试几次。</summary>
    public required long MaxRetries { get; init; }

    /// <summary>可以重试的稳定失败码集合（非空、无重复）。</summary>
    public required IReadOnlyList<string> RetryableCodes { get; init; }
}

/// <summary>已解析的无限重试策略。</summary>
public sealed record ResolvedAlwaysRetryPolicy : ResolvedRetryPolicy
{
    /// <inheritdoc />
    public override string Mode => "always";
}

/// <summary>重试策略的默认值与解析器。</summary>
public static class RetryPolicies
{
    /// <summary>定时器能接受的最大延迟（上游 <c>@deepseek-ai/dsh-timeout</c> 的同名常量）。</summary>
    /// <remarks>
    /// <b>这不是随手的安全值，而是 Node 的定时器上限</b>：超过它的 <c>setTimeout</c>
    /// 会被实现悄悄改成 1ms，于是"退避 30 天"变成"瞬间重试"。
    /// 本仓照抄这个上界，因为 .NET 那边没有同样的截断——两边对同一份配置的行为必须一致。
    /// </remarks>
    public const long MaxTimerDelayMs = 2_147_483_647;

    /// <summary>默认可重试码：空响应、限流、服务端错误、超时、传输失败。</summary>
    /// <remarks>
    /// 上游把这五个写成字面量而不是常量导出。<c>EMPTY_RESPONSE</c> 来自错误分类器（<c>Dsh.Ai</c>
    /// 里已有常量），另外四个由 B1.3 的 DeepSeek 适配器产出——本层只负责"这些码可重试"。
    /// </remarks>
    public static IReadOnlyList<string> DefaultRetryableCodes { get; } =
    [
        LlmErrorCodes.EmptyResponse,
        "RATE_LIMIT",
        "SERVER",
        "TIMEOUT",
        "TRANSPORT",
    ];

    /// <summary>默认最大重试次数。</summary>
    public const long DefaultMaxRetries = 5;

    /// <summary>默认初始延迟（毫秒）。</summary>
    public const double DefaultInitialDelayMs = 500;

    /// <summary>默认延迟上限（毫秒）。</summary>
    public const double DefaultMaxDelayMs = 10_000;

    /// <summary>默认抖动比例。</summary>
    public const double DefaultJitterRatio = 0.1;

    /// <summary>校验、套默认值并脱离一份 provider 自己的重试策略。</summary>
    /// <param name="config">可缺省的 provider 配置；缺省即 normal 默认值。</param>
    /// <param name="path">诊断路径，点名拥有这个值的 provider 配置。</param>
    /// <returns>可以安全捕获进 provider 注册状态的不可变策略。</returns>
    /// <exception cref="ArgumentException">任一校验不通过。</exception>
    /// <remarks>
    /// <para>
    /// <b>校验顺序是契约的一部分</b>：先 maxRetries，再 retryableCodes 的三种错
    /// （空集 / 有空串 / 有重复），最后 backoff。用户改一次配置只会看到第一个错，
    /// 顺序错了会把人指向不对的那一行。
    /// </para>
    /// <para>
    /// <b>本层没有"未知键"校验</b>：上游拿 <c>Object.keys</c> 对着允许集合逐键查，
    /// 因为它的配置是裸 JS 对象。本仓的 <see cref="RetryPolicyConfig"/> 是强类型，
    /// 多出来的键在反序列化时就被丢弃了，表达不了"存在但不认识"。
    /// 那一步上移到 B4 的配置读取边界（<c>C078</c>）。
    /// </para>
    /// </remarks>
    public static ResolvedRetryPolicy Resolve(RetryPolicyConfig? config, string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        switch (config)
        {
            case null:
                return new ResolvedNormalRetryPolicy
                {
                    MaxRetries = DefaultMaxRetries,
                    RetryableCodes = DefaultRetryableCodes,
                    Backoff = ResolveBackoff(null, $"{path}.backoff"),
                };

            case NormalRetryPolicyConfig normal:
            {
                var maxRetries = normal.MaxRetries ?? DefaultMaxRetries;
                var retryableCodes = normal.RetryableCodes ?? [.. DefaultRetryableCodes];

                if (maxRetries < 0 || maxRetries > MaxSafeInteger)
                {
                    throw new ArgumentException($"{path}.maxRetries must be a non-negative safe integer");
                }

                if (retryableCodes.Count == 0)
                {
                    throw new ArgumentException($"{path}.retryableCodes must not be empty");
                }

                for (var i = 0; i < retryableCodes.Count; i++)
                {
                    if (string.IsNullOrEmpty(retryableCodes[i]))
                    {
                        throw new ArgumentException(
                            $"{path}.retryableCodes must contain only non-empty strings");
                    }
                }

                if (new HashSet<string>(retryableCodes, StringComparer.Ordinal).Count != retryableCodes.Count)
                {
                    throw new ArgumentException($"{path}.retryableCodes must not contain duplicates");
                }

                return new ResolvedNormalRetryPolicy
                {
                    MaxRetries = maxRetries,
                    RetryableCodes = [.. retryableCodes],
                    Backoff = ResolveBackoff(normal.Backoff, $"{path}.backoff"),
                };
            }

            case AlwaysRetryPolicyConfig always:
                return new ResolvedAlwaysRetryPolicy
                {
                    Backoff = ResolveBackoff(always.Backoff, $"{path}.backoff"),
                };

            default:
                // 抽象记录在本程序集外可以被继承（B4 若加第三种模式会走到这里）。
                // 上游在 default 分支上抛同一句诊断，这里保持同样的落点。
                throw new ArgumentException($"{path}.mode must be \"normal\" or \"always\"");
        }
    }

    /// <summary>JS 的安全整数上界。</summary>
    private const long MaxSafeInteger = 9_007_199_254_740_991;

    private static ResolvedRetryBackoff ResolveBackoff(BackoffConfig? config, string path)
    {
        var initialDelayMs = config?.InitialDelayMs ?? DefaultInitialDelayMs;
        var maxDelayMs = config?.MaxDelayMs ?? DefaultMaxDelayMs;
        var jitterRatio = config?.JitterRatio ?? DefaultJitterRatio;

        if (!double.IsFinite(initialDelayMs) || initialDelayMs <= 0 || initialDelayMs > MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"{path}.initialDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }

        if (!double.IsFinite(maxDelayMs) || maxDelayMs <= 0 || maxDelayMs > MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"{path}.maxDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }

        if (initialDelayMs > maxDelayMs)
        {
            throw new ArgumentException($"{path}.initialDelayMs must be less than or equal to maxDelayMs");
        }

        if (!double.IsFinite(jitterRatio) || jitterRatio < 0 || jitterRatio > 1)
        {
            throw new ArgumentException($"{path}.jitterRatio must be between 0 and 1");
        }

        return new ResolvedRetryBackoff(initialDelayMs, maxDelayMs, jitterRatio);
    }
}
