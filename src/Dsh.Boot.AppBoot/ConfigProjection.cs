namespace Dsh.Boot.AppBoot;

/// <summary>一次投影对"字段缺席"的态度（上游 <c>boolean | 'unknown'</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么不用 <c>bool?</c>。</b> <see langword="null"/> 在 C# 里同时是"没有这个值"与
/// "第三态"，而这里的第三态是一个<b>有含义的结论</b>——"静态判不出来，得跑原生校验"。
/// 用 <c>bool?</c> 会让 <c>if (x == false)</c> 读起来像空判，也让"漏赋值"和"判不出来"同形。
/// </para>
/// <para>
/// <b>它决定输出里有没有 <c>required</c>。</b> 字段的 <c>Rejects</c> 会让父对象的 <c>required</c>
/// 加上这个名字；<c>Unknown</c> 则两者都不做，并给该节点挂 <c>omissionValidation: runtime</c>。
/// 判错的代价不对称：把 <c>Unknown</c> 说成 <c>Rejects</c> 会拒掉一份合法配置，
/// 说成 <c>Accepts</c> 会放过一份缺字段的配置。
/// </para>
/// </remarks>
public enum MissingAcceptance
{
    /// <summary>字段缺席是合法的。</summary>
    Accepts,

    /// <summary>字段缺席会被原生校验拒掉。</summary>
    Rejects,

    /// <summary>静态判不出来（要用原生校验才知道）。</summary>
    Unknown,
}

/// <summary>一个原生 schema 的投影结果（上游 <c>ConfigProjection</c>）。</summary>
/// <param name="Schema">根 schema。值位置已经包上"加载器表达式"分支。</param>
/// <param name="Definitions">它引用的 <c>#/$defs/…</c> 定义；调用方必须把它们并进同一份文档。</param>
/// <param name="AcceptsMissing">整份 schema 对"输入缺席"的态度。</param>
/// <param name="Limitations">静态投影覆盖不到的语义，每条形如 <c>&lt;路径&gt;: &lt;原因&gt;</c>。</param>
/// <remarks>
/// <para>
/// <b><paramref name="Definitions"/> 不能丢。</b> 递归 schema 的根值是一个
/// <c>{ $ref: '#/$defs/&lt;prefix&gt;Recursive0' }</c>，脱离这份定义表它就是一条悬空引用——
/// 而"能不能解析"在 JSON Schema 里不是错误，是<b>静默通过</b>。
/// </para>
/// <para>
/// <b><paramref name="Limitations"/> 为空才代表"这份 schema 说了实话"。</b> 非空意味着
/// 有语义只能靠原生校验兜住（<c>transform</c> 回调、UTF-16 长度、字典键归一…），
/// 上层据此把条目标成 <c>partial</c>、把 <c>complete</c> 置 false。
/// </para>
/// </remarks>
public sealed record ConfigProjection(
    JsonMap Schema,
    JsonMap Definitions,
    MissingAcceptance AcceptsMissing,
    IReadOnlyList<string> Limitations);
