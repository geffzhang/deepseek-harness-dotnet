namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>schema 层的稳定失败码。</summary>
public static class JsonSchemaErrorCodes
{
    /// <summary>原始 schema 落在这个模块强制的子集之外。</summary>
    public const string UnsupportedSchema = "UNSUPPORTED_SCHEMA";

    /// <summary>一个**伪造的**节点里出现了七种之外的类型（正常路径走不到）。</summary>
    /// <remarks>
    /// <b>它与 <see cref="UnsupportedSchema"/> 是两个方向。</b> 前者是"调用方给的 schema 不合规"
    /// ——要上报、要能让作者改；后者是"本仓的断言层被绕过了"（<c>JsonSchemaNode.FromRaw</c>）
    /// ——那是程序错误，吞掉它会让兜底判据失去落点。
    /// </remarks>
    public const string UnreachableVariant = "UNREACHABLE_VARIANT";
}

/// <summary>一棵原始 JSON Schema 落在受支持子集之外。</summary>
/// <remarks>
/// <para>
/// <b>为什么把全部违规一次性列出来，而不是遇到第一条就停。</b> 上游这么定的理由写在注释里：
/// 作者一次改一处、来回跑十遍，比一次拿到十条要贵得多。所以本类把 <see cref="Violations"/>
/// 保留成**一趟走法的产出**，消息只是它们的拼接。
/// </para>
/// <para>
/// <b>消息格式是 <c>unsupported JSON schema: </c> 加 <c>"; "</c> 拼接。</b> 分隔符不是
/// <c>", "</c>：违规条目自己带引号与括号（<c>schema.required names "x" …</c>），用逗号会让
/// "一条里有两个名字"与"两条"看起来一样。判据钉的是整句。
/// </para>
/// <para>
/// <b>路由只能看 <see cref="JsonSchemaErrorCodes.UnsupportedSchema"/>。</b> 违规文案属于
/// schema 作者的诊断信息（会随子集变化），任何按文案分岔的代码都会在子集扩张时静默走错分支。
/// </para>
/// </remarks>
public sealed class JsonSchemaError : HarnessError
{
    /// <summary>构造一次子集拒绝。</summary>
    /// <param name="violations">按走法顺序排列的违规条目，至少一条。</param>
    public JsonSchemaError(IReadOnlyList<string> violations)
        : base(BuildMessage(violations), JsonSchemaErrorCodes.UnsupportedSchema)
    {
        Violations = [.. violations];
    }

    /// <summary>按走法顺序排列的违规条目。</summary>
    /// <remarks>
    /// 顺序是判据的一部分（同一棵树上"先报 properties、再报 required"与反过来是两种实现），
    /// 所以这里复制一份、不给调用方改写入口的机会——上游把这个数组直接挂出去，
    /// 它自己不动，但本仓的 `record` 都按不可变暴露，照抄会在两处语义之间制造差别。
    /// </remarks>
    public IReadOnlyList<string> Violations { get; }

    private static string BuildMessage(IReadOnlyList<string> violations)
    {
        ArgumentNullException.ThrowIfNull(violations);
        return $"unsupported JSON schema: {string.Join("; ", violations)}";
    }
}
