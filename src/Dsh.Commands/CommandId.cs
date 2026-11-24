namespace Dsh.Commands;

/// <summary>
/// 一次命令执行的身份（上游 <c>dsh-commands/brand</c> 的 <c>CommandId</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是 §583 从压缩域搬过来的，不是新造的。</b> 那时它只为"checkpoint 上的可缺字段"
/// 存在，注释里写了"真到 <c>dsh-commands</c> 落地时要搬过去"。§608 落了命令注册表，
/// 所以搬到这里——**同一个类型不能有两份，否则两个 id 之间没法比较**。
/// </para>
/// <para>
/// <b>⚠️ 构造不校验格式。</b> 上游注释：*"the same string, branded; no validation is performed"*。
/// id 的不透明性正是它的价值——让"铸一个 id"变成可能失败的操作没有好处。
/// </para>
/// </remarks>
public readonly struct CommandId : IEquatable<CommandId>
{
    private readonly string? _value;

    /// <summary>铸一个命令身份。</summary>
    /// <param name="value">不透明的命令标识字符串，不做校验。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public CommandId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值（从未赋过值的 id）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    /// <remarks>同 <see cref="CompactionId.Equals(CompactionId)"/>：比 <see cref="Value"/> 而不是内部字段。</remarks>
    public bool Equals(CommandId other) =>
        string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is CommandId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <summary>按值比较。</summary>
    /// <param name="left">左操作数。</param>
    /// <param name="right">右操作数。</param>
    /// <returns>两个 id 是否相同。</returns>
    public static bool operator ==(CommandId left, CommandId right) => left.Equals(right);

    /// <summary>按值比较。</summary>
    /// <param name="left">左操作数。</param>
    /// <param name="right">右操作数。</param>
    /// <returns>两个 id 是否不同。</returns>
    public static bool operator !=(CommandId left, CommandId right) => !left.Equals(right);

    /// <summary>返回标识字符串。</summary>
    /// <returns>标识字符串（默认值给空串）。</returns>
    public override string ToString() => Value;
}
