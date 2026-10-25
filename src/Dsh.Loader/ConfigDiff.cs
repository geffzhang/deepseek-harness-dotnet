namespace Dsh.Loader;

using System.Collections;
using System.Globalization;
using Dsh.Cosmokit;
using Dsh.Schema;

/// <summary>
/// 配置差异判定：<b>两份原始配置是否"只差 volatile 字段"</b>。
/// </summary>
/// <remarks>
/// <para>
/// <b>它与 <see cref="CosmoValues.DeepEqual"/> 是两个层次的东西，不能互相代替。</b>
/// <c>DeepEqual</c> 比的是<b>值</b>，它遇到稳定引用就短路（`C043`/`C044`）；
/// 而这里比的是<b>原始配置</b>——磁盘上写着的那份 YAML/JSON。原始配置里根本没有
/// <see cref="VolatileRef"/> 这种东西，因为 volatile 字段此刻还是普通对象，
/// 它变成稳定引用要等到校验器跑完。所以这一层只能靠 <b>schema 上的标记</b>认出来。
/// </para>
/// <para>
/// 本仓有两层 volatile 判定，缺一不可：
/// </para>
/// <list type="number">
/// <item><description>这一层（原始配置）：决定"要不要走 volatile-only 更新"，还是走普通重载；</description></item>
/// <item><description><c>Entry.CommitVolatile</c>（运行配置）：决定"哪些引用的快照要换"。</description></item>
/// </list>
/// <para>
/// 只看第二层会得到"每次都普通重载"，于是 volatile 字段的整个意义（不重挂、不中断）就没了。
/// </para>
/// </remarks>
public static class ConfigDiff
{
    /// <summary>
    /// 比较两份原始配置，把 schema 声明为 volatile 的字段视为相等。
    /// </summary>
    /// <param name="previous">旧配置。</param>
    /// <param name="next">新配置。</param>
    /// <param name="schema">插件的配置 schema；为空或不认识时整份严格比较。</param>
    /// <returns>是否"最多只差 volatile 字段"。</returns>
    /// <remarks>
    /// <b>不做表达式求值、不做校验、不改入参。</b> 这三条都是刻意的：本方法在
    /// <see cref="Entry.Update"/> 里被调用，而那里还没决定要不要重载——
    /// 此时若求值或校验，就会为一个"可能不生效"的配置付出全部代价，
    /// 而且会把副作用漏进写回路径。
    /// </remarks>
    public static bool EqualExceptVolatile(object? previous, object? next, IConfigSchema? schema) =>
        schema is SchemaNode node
            ? Equal(previous, next, node, new HashSet<SchemaNode>(ReferenceEqualityComparer.Instance))
            : CosmoValues.DeepEqual(previous, next, strict: true);

    private static bool Equal(
        object? previous,
        object? next,
        SchemaNode? schema,
        HashSet<SchemaNode> ancestors)
    {
        // volatile 字段：值是什么都不管。
        if (schema is not null && schema.Meta.Volatile)
        {
            return true;
        }

        // 不是对象 schema（或没有字段表）时退回严格 raw 比较。
        // `ancestors` 防的是 schema 自引用（Schema.lazy 指回自己），不是值的环——
        // 值的环由 DeepEqual 自己挡。
        if (schema is null || schema.Type != SchemaTypes.Object || schema.Fields is null)
        {
            return CosmoValues.DeepEqual(previous, next, strict: true);
        }

        // **缺配置时用 schema 的默认值。** 少了这一步，"删掉一个等于默认值的字段"
        // 会被判成"变了"，于是配置里删一行、加回来，就要重载两次。
        var left = previous ?? schema.Meta.Default;
        var right = next ?? schema.Meta.Default;

        if (left is not IDictionary leftMap || right is not IDictionary rightMap)
        {
            return CosmoValues.DeepEqual(left, right, strict: true);
        }

        var fields = schema.Fields;
        ancestors.Add(schema);
        try
        {
            foreach (var key in UnionKeys(leftMap, rightMap))
            {
                // schema 里没声明的键 → 没有 schema → 严格比较。
                // 这与"未知字段不参与 volatile 判定"是同一条纪律：不认识它就不要假设它可忽略。
                var inner = fields.TryGetValue(key, out var fieldSchema) ? fieldSchema : null;

                if (!Equal(Read(leftMap, key), Read(rightMap, key), inner, ancestors))
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            ancestors.Remove(schema);
        }
    }

    private static object? Read(IDictionary map, string key) =>
        map.Contains(key) ? map[key] : null;

    private static List<string> UnionKeys(IDictionary left, IDictionary right)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();

        foreach (var map in new[] { left, right })
        {
            foreach (DictionaryEntry entry in map)
            {
                var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty;
                if (seen.Add(key))
                {
                    ordered.Add(key);
                }
            }
        }

        return ordered;
    }
}
