namespace Dsh.Rpc;

/// <summary>
/// 一个 Peer 的不透明身份：**被连接层接进来的对端**（上游 <c>PeerId</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ "Peer" 是连接层的词，"Client" 是应用的词。</b> 上游注释写得很直白：
/// *"Peer is a connection-layer word; the browser application keeps the word Client."*
/// 本仓照这个分界——`Peer` 只回答"谁被接进来了"，不问"它在界面上叫什么"。
/// </para>
/// <para>
/// <b>⚠️ 手写 <see langword="struct"/> 而不是位置记录</b>，与 <c>Dsh.Ai.MessageId</c>／
/// <c>Dsh.Compaction.CompactionId</c> 同一纪律：<c>default</c> 不能让 <c>Value</c> 变成
/// <see langword="null"/>。
/// </para>
/// </remarks>
public readonly struct PeerId : IEquatable<PeerId>
{
    private readonly string? _value;

    /// <summary>铸一个 Peer 身份。</summary>
    /// <param name="value">不透明的身份字符串。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public PeerId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>身份字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值（从未赋过值的 id）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(PeerId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is PeerId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <summary>按值比较。</summary>
    /// <param name="left">左操作数。</param>
    /// <param name="right">右操作数。</param>
    /// <returns>两个 id 是否相同。</returns>
    public static bool operator ==(PeerId left, PeerId right) => left.Equals(right);

    /// <summary>按值比较。</summary>
    /// <param name="left">左操作数。</param>
    /// <param name="right">右操作数。</param>
    /// <returns>两个 id 是否不同。</returns>
    public static bool operator !=(PeerId left, PeerId right) => !left.Equals(right);

    /// <summary>返回身份字符串。</summary>
    /// <returns>身份字符串（默认值给空串）。</returns>
    public override string ToString() => Value;
}

/// <summary>
/// 一个 Peer 的**调用方身份**（上游 <c>Principal</c>，来自 merge-extensible 的 <c>PrincipalMap</c>）。
/// </summary>
public enum PrincipalKind
{
    /// <summary>拥有这个 Host 的本地用户（上游 <c>owner</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 它是"唯一不需要过访问控制"的身份</b>：上游在准入流水里写
    /// <c>if (peer.principal.kind !== 'owner')</c> 才去问 <c>remoteAccess</c>——
    /// 本地用户的操作不该被自己的授权层挡住。
    /// </remarks>
    Owner,

    /// <summary>由宿主标识、仍须经过业务访问控制的来宾。</summary>
    Guest,
}

/// <summary>Credential-free guest attribution supplied by the host, never by RPC arguments.</summary>
public sealed record GuestPrincipal
{
    /// <summary>Create a guest with a public identifier suitable for session logs.</summary>
    public GuestPrincipal(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
    }

    /// <summary>Public guest identifier, not a credential or access token.</summary>
    public string Id { get; }
}
