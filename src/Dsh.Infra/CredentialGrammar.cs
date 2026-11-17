namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>
/// 凭据引用与凭据键的语法（上游
/// <c>packages/credentials/credentials/src/index.ts</c> 的 <c>credentialRef</c>／
/// <c>isCredentialRefName</c>／<c>isCredentialKeySegment</c>／<c>credentialKey</c>／
/// <c>credentialKeyScope</c>／<c>credentialKeyId</c>，与 <c>types.ts</c> 的两个品牌类型）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>credentials.spec.ts</c> 有 8 条判据，其中**前 3 条是纯函数直呼**
/// （<c>credentialRef</c> 两条、<c>isCredentialKeySegment</c> 一条）⇒ 本片落它们；
/// 后 4 条依赖 <c>Context</c> ＋ <c>Credentials</c> 服务本体（<c>resolve</c>／<c>describe</c>／
/// <c>set</c>／<c>unset</c>／fiber 释放）⇒ **随服务本体留后，本片不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>CredentialRef</c>／<c>CredentialKey</c>／<c>CredentialGrammar</c>
/// 零引用（`Dsh.Ai` 的 <c>AttachmentId</c> 是另一个品牌，不是同一格）。
/// </para>
/// <para>
/// <b>⚠️ 为什么要两个不同语法的品牌。</b> 这两个语法是**故意不相交**的（上游注释：
/// <c>keeps this grammar disjoint from CredentialRef</c>）：引用是 POSIX shell 标识符
/// （允许大写与下划线），键段是小写 slug（允许连字符）。于是「一个字符串能不能当引用」
/// 与「能不能当键段」是两个不同的问题，各自有各自的探测函数——消费者拿到**别处来的**
/// 名字时先问一句，而不是从抛错里学。
/// </para>
/// <para>
/// <b>⚠️ 两个正则必须用 <c>\A</c>／<c>\z</c> 而不是 <c>^</c>／<c>$</c>。</b> 上游写的是
/// <c>/^[A-Za-z_][A-Za-z0-9_]*$/</c> 与 <c>/^[a-z][a-z0-9-]*$/</c>：在 JS（无 <c>m</c> 标志）里
/// <c>$</c> 只匹配真正的末尾；而 **.NET 的 <c>$</c> 还会匹配「末尾换行之前」** ⇒
/// 带尾随换行的名字会被静默放过。这是 §461 已经吃过一次的坑，此处直接按对的写。
/// </para>
/// </remarks>
public static class CredentialGrammar
{
    /// <summary>引用名语法：POSIX shell 标识符（上游 <c>REF_PATTERN</c>）。</summary>
    private static readonly Regex ReferencePattern =
        new(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant);

    /// <summary>键段语法：小写字母开头，其后小写字母／数字／连字符（上游 <c>KEY_SEGMENT_PATTERN</c>）。</summary>
    private static readonly Regex KeySegmentPattern =
        new(@"\A[a-z][a-z0-9-]*\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// 把原始字符串标成一个凭据引用（上游 <c>credentialRef</c>）。
    /// </summary>
    /// <param name="value">候选引用，例如 <c>DEEPSEEK_API_KEY</c>。</param>
    /// <returns>带品牌的引用。</returns>
    /// <exception cref="ArgumentException">不满足引用语法。</exception>
    /// <remarks>
    /// 上游抛 <c>TypeError</c>；本仓抛 <see cref="ArgumentException"/>——判据断言「抛」这个后果，
    /// 异常类型跟着 C# 的惯例走（§198）。
    /// </remarks>
    public static CredentialRef Ref(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (!ReferencePattern.IsMatch(value))
        {
            throw new ArgumentException(
                $"credential ref \"{value}\" must match {ReferencePattern}",
                nameof(value));
        }

        return new CredentialRef(value);
    }

    /// <summary>
    /// 一个原始字符串**能不能**当引用（上游 <c>isCredentialRefName</c>）。
    /// </summary>
    /// <param name="value">候选引用。</param>
    /// <returns><see cref="Ref"/> 会不会接受它。</returns>
    /// <remarks>
    /// 消费者从别处拿到环境变量名时先问这一句：**语法之外的名字没有「未设置」可言，
    /// 应当读作「没设置」而不是抛错**。
    /// </remarks>
    public static bool IsReferenceName(string value) =>
        value is not null && ReferencePattern.IsMatch(value);

    /// <summary>
    /// 一个原始字符串**能不能**当凭据键的一段（上游 <c>isCredentialKeySegment</c>）。
    /// </summary>
    /// <param name="value">候选键段。</param>
    /// <returns><see cref="Key"/> 会不会把它当任一合法段接受。</returns>
    /// <remarks>
    /// 消费者拿到的是设置字典的键、某个库自己的 provider id 时先问这一句：
    /// **语法之外的段永远不可能存过记录，应当读作「什么都没存」而不是抛错**。
    /// </remarks>
    public static bool IsKeySegment(string value) =>
        value is not null && KeySegmentPattern.IsMatch(value);

    /// <summary>
    /// 从两段构造一个凭据键（上游 <c>credentialKey</c>）。
    /// </summary>
    /// <param name="scope">作用域段。</param>
    /// <param name="id">标识段。</param>
    /// <returns>形如 <c>scope/id</c> 的键。</returns>
    /// <exception cref="ArgumentException">任一段不满足键段语法。</exception>
    public static CredentialKey Key(string scope, string id)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(id);

        foreach (var segment in new[] { scope, id })
        {
            if (!KeySegmentPattern.IsMatch(segment))
            {
                throw new ArgumentException(
                    $"credential key segment \"{segment}\" must match {KeySegmentPattern}",
                    nameof(scope));
            }
        }

        return new CredentialKey($"{scope}/{id}");
    }

    /// <summary>
    /// 一个已存盘 <c>scope/id</c> 字符串的作用域段（上游 <c>credentialKeyScope</c>）。
    /// </summary>
    /// <param name="key">键。</param>
    /// <returns>斜杠之前的那一段。</returns>
    /// <remarks>品牌的构造器都校验过两段，所以这里的切分不可能切短（上游注释）。</remarks>
    public static string KeyScope(CredentialKey key) => key.Value[..key.Value.IndexOf('/', StringComparison.Ordinal)];

    /// <summary>一个凭据键的标识段（上游 <c>credentialKeyId</c>）。</summary>
    /// <param name="key">键。</param>
    /// <returns>斜杠之后的那一段。</returns>
    public static string KeyId(CredentialKey key) => key.Value[(key.Value.IndexOf('/', StringComparison.Ordinal) + 1)..];
}

/// <summary>
/// 一个凭据**引用**：指向秘密的环境变量名（上游品牌 <c>CredentialRef</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 品牌只是编译期约束。</b> 上游用 <c>Branded&lt;'CredentialRef'&gt;</c> 让
/// 「字符串」与「引用」在类型上不同；C# 里用一个只由 <see cref="CredentialGrammar.Ref"/>
/// 构造的 <c>readonly struct</c> 表达同一件事——判据的观察点是**语法是否被接受**，
/// 而不是品牌的运行时表示。
/// </remarks>
public readonly struct CredentialRef : IEquatable<CredentialRef>
{
    private readonly string? _value;

    /// <summary>构造一个引用（**请经 <see cref="CredentialGrammar.Ref"/> 校验后使用**）。</summary>
    /// <param name="value">引用字符串。</param>
    public CredentialRef(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>引用字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <inheritdoc/>
    public bool Equals(CredentialRef other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is CredentialRef other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc/>
    public override string ToString() => Value;
}

/// <summary>
/// 一个凭据**键**：存储里的 <c>scope/id</c> 地址（上游品牌 <c>CredentialKey</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 与 <see cref="CredentialRef"/> 的语法故意不相交</b>（上游注释）：键段是小写 slug，
/// 引用允许大写与下划线。这就是为什么 <c>/</c> 能把两者分开。
/// </remarks>
public readonly struct CredentialKey : IEquatable<CredentialKey>
{
    private readonly string? _value;

    /// <summary>构造一个键（**请经 <see cref="CredentialGrammar.Key"/> 校验后使用**）。</summary>
    /// <param name="value">形如 <c>scope/id</c> 的键字符串。</param>
    public CredentialKey(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>键字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <inheritdoc/>
    public bool Equals(CredentialKey other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is CredentialKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc/>
    public override string ToString() => Value;
}
