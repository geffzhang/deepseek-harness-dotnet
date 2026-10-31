namespace Dsh.Tools;

/// <summary>受支持子集里的七种单一标量/容器类型名。</summary>
/// <remarks>
/// <para>
/// <b>为什么是常量而不是 enum。</b> 上游这七个字面量既是 schema 里的值（来自 wire），
/// 又出现在违规文案里（<c>schema.type must be one of object/array/string/…</c>）。
/// 换成 enum 就得在两个方向各写一次映射，而映射表是"改了一处忘另一处"的经典位置；
/// 更关键的是：校验器要对**伪造节点**里的 <c>type: "tuple"</c> 抛错（上游的
/// <c>assertNever</c> 兜底），那要求读出来的东西**不是**一个闭合集合的成员——
/// 用 enum 会让"认不出的类型"在反序列化时就变成异常，判不到那一条。
/// </para>
/// <para>
/// <b><see cref="All"/> 的顺序有判据。</b> 它逐字出现在
/// <c>schema.type must be one of …</c> 里，顺序与上游的 <c>SCHEMA_TYPES</c> 一致。
/// </para>
/// </remarks>
public static class JsonSchemaTypes
{
    /// <summary><c>object</c>。</summary>
    public const string Object = "object";

    /// <summary><c>array</c>。</summary>
    public const string Array = "array";

    /// <summary><c>string</c>。</summary>
    public const string String = "string";

    /// <summary><c>number</c>。</summary>
    public const string Number = "number";

    /// <summary><c>integer</c>。</summary>
    public const string Integer = "integer";

    /// <summary><c>boolean</c>。</summary>
    public const string Boolean = "boolean";

    /// <summary><c>null</c>。</summary>
    public const string Null = "null";

    /// <summary>受支持类型的全集，顺序即文案里的顺序。</summary>
    public static IReadOnlyList<string> All { get; } =
        [Object, Array, String, Number, Integer, Boolean, Null];

    /// <summary>接受字面量约束（<c>enum</c> / <c>const</c>）的标量类型，顺序同上游 <c>allowedFor</c>。</summary>
    internal static IReadOnlyList<string> Scalars { get; } =
        [String, Number, Integer, Boolean, Null];
}

/// <summary>一棵**已被断言**的原始 JSON Schema 的具名句柄。</summary>
/// <remarks>
/// <para>
/// <b>它不是校验结果，也不复制任何东西。</b> 上游的 <c>assertSupportedJsonSchema</c> 是
/// TypeScript 的 <c>asserts schema is JsonSchemaNode</c>：运行期什么都不返回，只是让
/// <c>schema</c> 这个名字从此有了类型。C# 没有断言函数，于是这条关系落成"入口把句柄给你"——
/// 拿不到句柄就说明没断言过，与上游"没有类型就无法当节点用"是同一个约束。
/// </para>
/// <para>
/// <b><see cref="FromRaw"/> 是给"伪造节点"留的通道，故意不设防。</b> 上游靠
/// <c>{ type: 'tuple' } as unknown as JsonSchemaNode</c> 绕过断言去判校验器的兜底分支
/// （<c>keeps assertNever as a forged-schema backstop</c>），这在 C# 里没有对应的语法。
/// 把这条路留成显式方法，比让调用方去反射构造更诚实：搜得到、读得懂、也没有假装安全。
/// </para>
/// </remarks>
public sealed class JsonSchemaNode
{
    private JsonSchemaNode(object? raw) => Raw = raw;

    /// <summary>断言之前的原始树（可能不是一个容器，伪造节点就是这种情况）。</summary>
    public object? Raw { get; }

    /// <summary>把一棵原始树包成节点，**不做任何断言**。</summary>
    /// <param name="raw">原始树。</param>
    /// <returns>节点句柄。</returns>
    /// <remarks>只给"判校验器兜底分支"这类判据用；业务路径上一律走
    /// <see cref="JsonSchemaGuard.AssertSupportedJsonSchema"/>。</remarks>
    public static JsonSchemaNode FromRaw(object? raw) => new(raw);

    /// <summary>这棵树里有没有这个关键字（<b>在场</b>，不判值）。</summary>
    /// <param name="keyword">关键字名。</param>
    /// <returns>在场为真。</returns>
    /// <remarks>
    /// 上游到处是 <c>Object.hasOwn(node, 'type')</c>：<c>{ type: undefined }</c> 与 <c>{}</c>
    /// 是两件事。C# 的字典里没有"有键但值为 null"以外的第三种状态，所以这条判断就是
    /// <c>ContainsKey</c>——与 <c>!= null</c> **不等价**，这是本仓最容易写错的一格。
    /// </remarks>
    public bool Has(string keyword) => TryRead(keyword, out _);

    /// <summary>读一个关键字的原始值；**在场**为真，缺席为假（值本身可以是 <see langword="null"/>）。</summary>
    /// <param name="keyword">关键字名。</param>
    /// <param name="value">在场的原始值；缺席时为 <see langword="null"/>。</param>
    /// <returns>在场为真。</returns>
    /// <remarks>
    /// <para>
    /// <b>"在场"与"有值"是两件事，所以返回的是一个布尔、值走 <c>out</c>。</b>
    /// 上游一个表达式就能表达（<c>Object.hasOwn(n,'k') ? n.k : undefined</c>），C# 若只给
    /// "读出来是 null 就当缺席"的入口，那么 <c>{ additionalProperties: false }</c> 与
    /// <c>{ additionalProperties: null }</c> 会被读成同一件事——而值校验里前者打开封闭检查、
    /// 后者不打开，差一条违规。
    /// </para>
    /// <para>
    /// <b>缺席 ⇒ <see langword="false"/> ＋ <c>null</c>。</b> 这是 <c>C004</c> 那条
    /// "JS 的 <c>undefined</c> 与 <c>null</c> 在本仓同形"的直接后果：调用方读到的
    /// <c>null</c> 既可能是"没有这个键"，也可能是"键在那儿、值是 null"，要靠返回值分辨。
    /// </para>
    /// </remarks>
    public bool TryRead(string keyword, out object? value)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        if (Raw is IReadOnlyDictionary<string, object?> record && record.ContainsKey(keyword))
        {
            value = record[keyword];
            return true;
        }

        value = null;
        return false;
    }
}
