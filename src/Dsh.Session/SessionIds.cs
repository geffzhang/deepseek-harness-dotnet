namespace Dsh.Session;

using Dsh.Cosmokit;

/// <summary>会话日志里的位置类标识（上游 <c>types.ts</c> 的 `SessionId` / `SessionSeq` / `SessionLogOffset`）。</summary>
/// <remarks>
/// <para>
/// <b>三种位置是三个类型，不是一个 <c>long</c>。</b> 上游给它们打了名义类型，
/// 于是"把事件序号当成日志偏移传进去"在编译期就过不去。这件事在有符号整数上尤其要紧：
/// 事件序号是"某个已存在事件的下标"，偏移是"可以等于事件总数的一个界"——
/// 混用的症状是差一，而差一在日志层会静默切掉一条事件。
/// </para>
/// <para>
/// <b>拒绝 <c>-0</c> 不是洁癖。</b> JS 里 <c>-0 === 0</c> 但 <c>Object.is(-0, 0)</c> 为假，
/// 而 <c>-0</c> 序列化成 JSON 是 <c>0</c>。放它进来会得到一个"内存里不等于自己落盘后"的标识，
/// 于是"这条事件是否已经记录"这种判据在重启前后给出不同答案。上游为此在
/// <see cref="FromJsonNumber(double)"/> 这一层显式拒绝它。
/// </para>
/// <para>
/// <b>"安全整数"上界是 <c>2^53 - 1</c>，不是 <see cref="long.MaxValue"/>。</b>
/// 超出上界的整数在 JS 里已经不是它自己（<c>2^53 + 1 === 2^53</c>），
/// 于是两个不同的位置会变成同一个键。
/// </para>
/// </remarks>
public static class SessionPositions
{
    /// <summary>JS 的安全整数上界 <c>2^53 - 1</c>。</summary>
    public const long MaxSafeInteger = 9_007_199_254_740_991;
}

/// <summary>标识一条会话（以及它的持久化产物）。</summary>
/// <remarks>
/// 形状照 <c>Dsh.Ai</c> 的 <c>Ids.cs</c>：手写而不是位置记录，默认值的
/// <see cref="Value"/> 是空串而不是 <see langword="null"/>，相等按序数比较。
/// </remarks>
public readonly struct SessionId : IEquatable<SessionId>
{
    private readonly string? _value;

    /// <summary>构造一个会话标识。</summary>
    /// <param name="value">不透明的标识字符串。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public SessionId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(SessionId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SessionId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(SessionId left, SessionId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(SessionId left, SessionId right) => !left.Equals(right);
}

/// <summary>一条**已存在**事件在会话日志里的序号。</summary>
public readonly struct SessionSeq : IEquatable<SessionSeq>, IComparable<SessionSeq>
{
    private readonly long _value;

    /// <summary>构造一个事件序号。</summary>
    /// <param name="value">非负安全整数。</param>
    /// <exception cref="ArgumentOutOfRangeException">越界。</exception>
    public SessionSeq(long value)
    {
        RequirePosition(value, "SessionSeq");
        _value = value;
    }

    /// <summary>序号值。</summary>
    public long Value => _value;

    /// <summary>从解析出来的 JSON 数字构造，并施加 JS 的完整判据。</summary>
    /// <param name="value">JSON 里的数字。</param>
    /// <returns>事件序号。</returns>
    /// <exception cref="ArgumentOutOfRangeException">不是非负安全整数，或是 <c>-0</c>。</exception>
    /// <remarks>
    /// <b>这是 JSONL 读取器唯一该用的入口。</b> <c>-0</c> 只有从文本解析这一条路能进来——
    /// <see cref="SessionSeq(long)"/> 的参数类型表达不了它——所以那条判据必须落在这里，
    /// 而不是"反正 <c>long</c> 里没有负零"。
    /// </remarks>
    public static SessionSeq FromJsonNumber(double value)
    {
        if (double.IsNegative(value) && value == 0)
        {
            throw Invalid("SessionSeq", value);
        }

        if (!IsSafeInteger(value) || value < 0)
        {
            throw Invalid("SessionSeq", value);
        }

        return new SessionSeq((long)value);
    }

    internal static void RequirePosition(long value, string type)
    {
        if (value < 0 || value > SessionPositions.MaxSafeInteger)
        {
            throw Invalid(type, value);
        }
    }

    internal static bool IsSafeInteger(double value) =>
        !double.IsNaN(value)
        && !double.IsInfinity(value)
        && Math.Floor(value) == value
        && Math.Abs(value) <= SessionPositions.MaxSafeInteger;

    internal static ArgumentOutOfRangeException Invalid(string type, double value) =>
        new(
            type,
            value,
            type + " must be a non-negative safe integer, got " + JsNumbers.Format(value));

    internal static ArgumentOutOfRangeException Invalid(string type, long value) =>
        new(
            type,
            value,
            type + " must be a non-negative safe integer, got " + JsNumbers.Format(value));

    /// <inheritdoc />
    public bool Equals(SessionSeq other) => _value == other._value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SessionSeq other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _value.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => JsNumbers.Format(_value);

    /// <inheritdoc />
    public int CompareTo(SessionSeq other) => _value.CompareTo(other._value);

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(SessionSeq left, SessionSeq right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(SessionSeq left, SessionSeq right) => !left.Equals(right);

    /// <summary>小于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否小于。</returns>
    public static bool operator <(SessionSeq left, SessionSeq right) => left.CompareTo(right) < 0;

    /// <summary>小于或等于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否小于或等于。</returns>
    public static bool operator <=(SessionSeq left, SessionSeq right) => left.CompareTo(right) <= 0;

    /// <summary>大于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否大于。</returns>
    public static bool operator >(SessionSeq left, SessionSeq right) => left.CompareTo(right) > 0;

    /// <summary>大于或等于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否大于或等于。</returns>
    public static bool operator >=(SessionSeq left, SessionSeq right) => left.CompareTo(right) >= 0;
}

/// <summary>会话日志的一个偏移（间隙、前缀长度或读取位置），**可以等于事件总数**。</summary>
/// <remarks>
/// 与 <see cref="SessionSeq"/> 同样的判据、不同的类型：这条边界是"事件序号必须指向
/// 已存在的事件，而偏移可以指向末尾之后"。上游把两者分开，是因为
/// <c>inheritedEventCount</c> 这类值取到日志长度是合法的，而取成序号会指向不存在的下一条。
/// </remarks>
public readonly struct SessionLogOffset : IEquatable<SessionLogOffset>, IComparable<SessionLogOffset>
{
    private readonly long _value;

    /// <summary>构造一个日志偏移。</summary>
    /// <param name="value">非负安全整数。</param>
    /// <exception cref="ArgumentOutOfRangeException">越界。</exception>
    public SessionLogOffset(long value)
    {
        SessionSeq.RequirePosition(value, "SessionLogOffset");
        _value = value;
    }

    /// <summary>偏移值。</summary>
    public long Value => _value;

    /// <summary>从解析出来的 JSON 数字构造，并施加 JS 的完整判据。</summary>
    /// <param name="value">JSON 里的数字。</param>
    /// <returns>日志偏移。</returns>
    /// <exception cref="ArgumentOutOfRangeException">不是非负安全整数，或是 <c>-0</c>。</exception>
    public static SessionLogOffset FromJsonNumber(double value)
    {
        if (double.IsNegative(value) && value == 0)
        {
            throw SessionSeq.Invalid("SessionLogOffset", value);
        }

        if (!SessionSeq.IsSafeInteger(value) || value < 0)
        {
            throw SessionSeq.Invalid("SessionLogOffset", value);
        }

        return new SessionLogOffset((long)value);
    }

    /// <summary>偏移零。</summary>
    public static SessionLogOffset Zero { get; } = new(0);

    /// <inheritdoc />
    public bool Equals(SessionLogOffset other) => _value == other._value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SessionLogOffset other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _value.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => JsNumbers.Format(_value);

    /// <inheritdoc />
    public int CompareTo(SessionLogOffset other) => _value.CompareTo(other._value);

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(SessionLogOffset left, SessionLogOffset right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(SessionLogOffset left, SessionLogOffset right) => !left.Equals(right);

    /// <summary>小于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否小于。</returns>
    public static bool operator <(SessionLogOffset left, SessionLogOffset right) => left.CompareTo(right) < 0;

    /// <summary>小于或等于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右</param>
    /// <returns>是否小于或等于。</returns>
    public static bool operator <=(SessionLogOffset left, SessionLogOffset right) => left.CompareTo(right) <= 0;

    /// <summary>大于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否大于。</returns>
    public static bool operator >(SessionLogOffset left, SessionLogOffset right) => left.CompareTo(right) > 0;

    /// <summary>大于或等于。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否大于或等于。</returns>
    public static bool operator >=(SessionLogOffset left, SessionLogOffset right) => left.CompareTo(right) >= 0;
}
