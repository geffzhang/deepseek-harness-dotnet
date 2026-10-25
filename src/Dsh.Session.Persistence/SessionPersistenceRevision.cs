namespace Dsh.Session.Persistence;

/// <summary>后端自有的、标识"一个存储源 + 一次修订"的不透明令牌（上游 <c>SessionPersistenceRevision</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它只在同一个服务实例、同一个会话 id 之间可比。</b> 相等可以当作"日志没变"；
/// 不等不承诺任何事。写所有权的换手**不**改变修订——否则一个纯读的缓存会被
/// 无关的写开合反复打掉。
/// </para>
/// <para>
/// <b>为什么是一个独立的 struct 而不是 <see cref="string"/>。</b> 上游给它打了名义类型
/// （<c>Branded&lt;'SessionPersistenceRevision'&gt;</c>），本仓照做：修订令牌与
/// 会话 id、文件路径都是"不透明字符串"，混用的症状是缓存命中率莫名其妙地掉，
/// 而那种 bug 不会崩、只会慢。
/// </para>
/// </remarks>
public readonly struct SessionPersistenceRevision : IEquatable<SessionPersistenceRevision>
{
    private readonly string? _value;

    /// <summary>构造。</summary>
    /// <param name="value">后端自有的不透明表示。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public SessionPersistenceRevision(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>令牌文本；默认值为空串。</summary>
    public string Value => _value ?? string.Empty;

    /// <inheritdoc />
    public bool Equals(SessionPersistenceRevision other) =>
        string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SessionPersistenceRevision other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(SessionPersistenceRevision left, SessionPersistenceRevision right) =>
        left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(SessionPersistenceRevision left, SessionPersistenceRevision right) =>
        !left.Equals(right);
}
