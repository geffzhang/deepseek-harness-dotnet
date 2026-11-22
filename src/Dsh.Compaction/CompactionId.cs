namespace Dsh.Compaction;

/// <summary>
/// 一次压缩事务的稳定身份（上游 <c>compaction/src/brand.ts</c>，12 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它的作用是把"开始 / 摘要 / checkpoint / 结束"这四条记录绑成一次事务。</b>
/// 上游 <c>Branded&lt;'CompactionId'&gt;</c> 只做名义类型；本仓照
/// <c>Dsh.Ai</c> 里 <c>MessageId</c> 那套手写 <see langword="struct"/> 的写法，
/// 理由完全相同：位置记录会生成一个非空 <c>Value</c> 属性，而 <c>default(CompactionId)</c>
/// 绕过构造函数把值填成 <see langword="null"/>，一旦流到 <c>Value.Length</c> 上就是空引用。
/// </para>
/// <para>
/// <b>⚠️ 构造时不校验。</b> 上游注释原文：*"the same string, branded; no validation is performed"*。
/// 这里刻意保持同样宽松——校验格式会让"实现方铸一个 id"变成可能失败的操作，
/// 而那件事本身不该失败（id 的不透明性正是它的价值）。
/// </para>
/// </remarks>
public readonly struct CompactionId : IEquatable<CompactionId>
{
    private readonly string? _value;

    /// <summary>铸一个压缩事务身份。</summary>
    /// <param name="value">不透明的事务标识字符串，不做校验。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public CompactionId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值（从未赋过值的 id）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ 比的是 <see cref="Value"/> 而不是内部字段。</b> <see langword="default"/> 的字段是
    /// <see langword="null"/>，而 <c>new CompactionId("")</c> 的字段是空串——两者表达的是
    /// 同一件事（"没有 id"）。比字段会让它们不等，于是同一个"没有 id"在两条路径上判出两种结果。
    /// 这与 <c>Dsh.Ai</c> 的 <c>MessageId</c> 是同一纪律。
    /// </remarks>
    public bool Equals(CompactionId other) =>
        string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is CompactionId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <summary>按值比较。</summary>
    /// <param name="left">左操作数。</param>
    /// <param name="right">右操作数。</param>
    /// <returns>两个 id 是否相同。</returns>
    public static bool operator ==(CompactionId left, CompactionId right) => left.Equals(right);

    /// <summary>按值比较。</summary>
    /// <param name="left">左操作数。</param>
    /// <param name="right">右操作数。</param>
    /// <returns>两个 id 是否不同。</returns>
    public static bool operator !=(CompactionId left, CompactionId right) => !left.Equals(right);

    /// <summary>返回标识字符串。</summary>
    /// <returns>标识字符串（默认值给空串）。</returns>
    public override string ToString() => Value;
}

/// <summary>
/// 发起一次手动压缩的命令身份（上游 <c>dsh-commands/brand</c> 的 <c>CommandId</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 只作为 checkpoint 上的可缺字段存在，没有别的消费者。</b> 上游的
/// <c>CommandId</c> 属于 <c>dsh-commands</c>；本仓在那一层落地之前先在这里给一个最小形状，
/// 是因为 checkpoint 的可缺字段需要一个类型。**它不会因为"以后可能有用"而获得更多成员**——
/// 真到 <c>dsh-commands</c> 落地时，这个类型要搬过去或被那边替代，届时是删这个而不是扩它。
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
