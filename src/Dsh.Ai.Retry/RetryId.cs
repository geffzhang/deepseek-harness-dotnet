namespace Dsh.Ai.Retry;

/// <summary>一条请求-步骤重试链上所有尝试共享的稳定身份（上游 <c>llm-retry/src/brand.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么它是一条"链"的身份而不是一次尝试的身份。</b> 上游把同一个
/// <see cref="RetryId"/> 挂在第 1 次、第 2 次、第 n 次重试的 <c>llm/retry</c> 事件上，
/// 于是"这次失败属于哪一串重试"可以只靠一个字段回答。若每次尝试都换一个新 id，
/// 一条被重试了三次的请求会在日志里看起来像三条互不相关的请求——
/// 而这恰好是排障时最需要区分的那件事。
/// </para>
/// <para>
/// <b>为什么 id 由实现铸造而不是由 provider 给。</b> provider 只知道"这次请求失败了"，
/// 它不知道有没有下一条。链的身份是重试执行器的概念。
/// </para>
/// <para>
/// <b>形状照 <c>Dsh.Ai</c> 的 <c>Ids.cs</c>。</b> 手写而不是 <c>readonly record struct</c>：
/// 位置记录会让 <c>default(X)</c> 的 <c>Value</c> 变成 <see langword="null"/>；
/// 相等性按值而不是按私有字段（<c>new RetryId("")</c> 与 <c>default</c> 表达同一件事）。
/// </para>
/// </remarks>
public readonly struct RetryId : IEquatable<RetryId>
{
    private readonly string? _value;

    /// <summary>构造一个重试链身份。</summary>
    /// <param name="value">不透明的标识字符串。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public RetryId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值（从未赋过值的 id）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <summary>铸造一条新重试链的身份。</summary>
    /// <returns>UUIDv4 形状的 id。</returns>
    /// <remarks>
    /// 与 <c>Messages.NewMessageId()</c> 同一个形状（<c>Guid</c> 的小写带连字符形式），
    /// 因为上游用的是 <c>randomUUID()</c>，而"全仓 id 恒为 UUIDv4"是本仓的形状不变量。
    /// </remarks>
    public static RetryId New() => new(Guid.NewGuid().ToString("D"));

    /// <inheritdoc />
    public bool Equals(RetryId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is RetryId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(RetryId left, RetryId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(RetryId left, RetryId right) => !left.Equals(right);
}
