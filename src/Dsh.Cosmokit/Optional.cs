namespace Dsh.Cosmokit;

/// <summary>
/// 三态值：<b>未设置</b> / <b>显式空</b> / <b>有值</b>。
/// </summary>
/// <typeparam name="T">值的类型。</typeparam>
/// <remarks>
/// <para>
/// <b>它存在的唯一理由是 JS 里 <c>in</c> 与 <c>=== null</c> 是两件事。</b>
/// 上游到处写着这两种判断，而且它们的语义不同：
/// </para>
/// <list type="bullet">
/// <item><description><c>'config' in options</c> —— 这个键在不在（决定写回时要不要写这一行）；</description></item>
/// <item><description><c>options.config === null</c> —— 键在，值是空。</description></item>
/// </list>
/// <para>
/// C# 的 <c>null</c> 只能表达后者，前者需要一个额外的布尔。<c>T?</c> 表达不了，
/// 所以这里用 <see cref="Unset"/> / <see cref="Of"/> 把它们分开。
/// 这就是 <c>C004</c> 承诺过的东西：三态显式化，而不是靠"约定 null 代表缺失"。
/// </para>
/// <para>
/// <b>默认是 <see cref="Unset"/>。</b> 结构体的 <c>default</c> 正好是"没提到这个字段"，
/// 这让 patch 类型的字段可以全部省略不写：<c>new EntryOptionsPatch { Name = ... }</c>
/// 里没提到的字段自然就是"不动它"。
/// </para>
/// </remarks>
public readonly struct Optional<T> : IEquatable<Optional<T>>
{
    private readonly bool _hasValue;
    private readonly T _value;

    private Optional(bool hasValue, T value)
    {
        _hasValue = hasValue;
        _value = value;
    }

    /// <summary>未设置。</summary>
    public static Optional<T> Unset => default;

    /// <summary>设置一个值（值本身可以是 <see langword="null"/>）。</summary>
    /// <param name="value">值。</param>
    /// <returns>已设置的三态。</returns>
    public static Optional<T> Of(T value) => new(true, value);

    /// <summary>是否设置过。</summary>
    public bool HasValue => _hasValue;

    /// <summary>取设置的值。</summary>
    /// <exception cref="InvalidOperationException">未设置。</exception>
    public T Value => _hasValue
        ? _value
        : throw new InvalidOperationException("optional value has not been set");

    /// <summary>设置过就取它，否则取回退值。</summary>
    /// <param name="fallback">回退值。</param>
    /// <returns>值。</returns>
    public T Or(T fallback) => _hasValue ? _value : fallback;

    /// <summary>设置过就取它，否则现算一个。</summary>
    /// <param name="fallback">回退值的生产者（只在需要时调用）。</param>
    /// <returns>值。</returns>
    public T OrElse(Func<T> fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        return _hasValue ? _value : fallback();
    }

    /// <summary>映射一个设置过的值；未设置仍然是未设置。</summary>
    /// <typeparam name="TResult">结果类型。</typeparam>
    /// <param name="map">映射。</param>
    /// <returns>结果。</returns>
    public Optional<TResult> Map<TResult>(Func<T, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return _hasValue ? Optional<TResult>.Of(map(_value)) : Optional<TResult>.Unset;
    }

    /// <inheritdoc />
    public bool Equals(Optional<T> other) =>
        _hasValue == other._hasValue
        && (!_hasValue || EqualityComparer<T>.Default.Equals(_value, other._value));

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Optional<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _hasValue ? HashCode.Combine(true, _value) : 0;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(Optional<T> left, Optional<T> right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(Optional<T> left, Optional<T> right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => _hasValue ? $"Of({_value})" : "Unset";
}
