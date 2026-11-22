namespace Dsh.Rpc;

using System.Text.Json;

/// <summary>
/// 远端调用的**参数准入**（上游 <c>assertExactArguments</c> 与 <c>validateArguments</c>，准入流水第 4–5 步）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一步在访问控制之前。</b> 上游 <c>prepareInvocation</c> 的顺序是
/// endpoint → peer live → descriptor → **exact args** → **validate** → access → receiver…
/// 参数先挡住，是为了让"根本不成形的调用"连一次访问判定都不触发——
/// 否则一个乱填参数的请求会让授权层去算一堆无意义的资源集合。
/// </para>
/// <para>
/// <b>⚠️ 两步分工不同，不能合并：</b>
/// <see cref="AssertExactArguments"/> 只看**键集**（多了、少了）；
/// <see cref="ValidateArguments"/> 才看**值的形状**（无损 JSON）。
/// 上游分开写的理由很实际：键集错了给出的诊断（"缺了 settingsNs"）比
/// 值错了（"第 2 个字段不是 JSON-safe"）有用得多，混在一起会把前者埋掉。
/// </para>
/// </remarks>
public static class RemoteArgumentGuard
{
    /// <summary>
    /// 校验线上 <c>args</c> 的键集与 descriptor 完全一致（上游 <c>assertExactArguments</c>）。
    /// </summary>
    /// <param name="args">线上 <c>args</c> 对象。</param>
    /// <param name="descriptor">调用契约。</param>
    /// <param name="endpoint">端点名，用于诊断。</param>
    /// <exception cref="RemoteArgumentsException">键集不匹配。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 缺席规则有三档，来自上游 <c>acceptsMissing</c> 的那段注释：</b>
    /// </para>
    /// <list type="number">
    /// <item><b>显式声明可缺</b>（<see cref="RemoteParameterDescriptor.AcceptsUndefined"/>）⇒ 允许缺席。</item>
    /// <item><b>弱描述符</b>（codec 是 <c>src-json</c>）⇒ 一律允许缺席。
    /// 上游的理由：弱描述符从 JavaScript 签名读参数名，**看不见哪些是可选的**，
    /// 所以"缺席是不是错"只能留到实现里去发现。</item>
    /// <item><b>lookup id 永不可缺</b>——缺了就没有东西可查，不是"用默认值"。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 本仓的 <c>src-json</c> 恒成立。</b> 没有 <c>strict</c> codec（<c>N029</c>），
    /// 所以第 2 档对所有 JSON 参数都生效——这意味着**本仓的必填校验比上游弱**：
    /// 上游能用 <c>strict</c> codec 判定"这个参数必填"，本仓判不了，只能靠
    /// <see cref="RemoteParameterDescriptor.AcceptsUndefined"/> 显式声明可缺，
    /// 其余按"可缺"处理。这条差异已在差异账登记方向（<c>N030</c> 的延伸）。
    /// </para>
    /// </remarks>
    public static void AssertExactArguments(
        IReadOnlyDictionary<string, JsonElement> args,
        RemoteMethodDescriptor descriptor,
        string endpoint)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(endpoint);

        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in descriptor.Parameters)
        {
            expected.Add(parameter.WireName);
        }

        var extra = new List<string>();
        foreach (var key in args.Keys)
        {
            if (!expected.Contains(key)) extra.Add(key);
        }

        var missing = new List<string>();
        foreach (var parameter in descriptor.Parameters)
        {
            // ⚠️ lookup id 永不可缺：它的值不是"可以不传"，而是"没有就无从解析"。
            if (parameter.Source == RemoteParameterSource.Lookup)
            {
                if (!args.ContainsKey(parameter.WireName)) missing.Add(parameter.WireName);
                continue;
            }

            // JSON 参数：声明了可缺、或弱描述符（本仓恒成立）⇒ 缺席合法。
            if (parameter.AcceptsUndefined) continue;
            if (!args.ContainsKey(parameter.WireName)) missing.Add(parameter.WireName);
        }

        if (extra.Count == 0 && missing.Count == 0) return;

        var clauses = new List<string>(2);
        if (missing.Count > 0) clauses.Add($"missing {Join(missing)}");
        if (extra.Count > 0) clauses.Add($"unexpected {Join(extra)}");

        throw new RemoteArgumentsException(
            endpoint,
            $"args fields do not match the descriptor: {string.Join("; ", clauses)}");
    }

    /// <summary>
    /// 校验每个已出现的 JSON 参数值是无损 JSON，并原样返回（上游 <c>validateArguments</c>）。
    /// </summary>
    /// <param name="args">线上 <c>args</c> 对象。</param>
    /// <param name="descriptor">调用契约。</param>
    /// <param name="endpoint">端点名，用于诊断。</param>
    /// <returns>按 descriptor 参数顺序排列的已校验值（缺席的参数不出现在结果里）。</returns>
    /// <exception cref="RemoteArgumentsException">某个值不是无损 JSON。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这里不反序列化成具体类型。</b> 上游 <c>decode</c> 只在 <c>strict</c> codec 上做
    /// 类型解析；<c>src-json</c> 那条路只有 <c>assertJsonValue</c>——检查"是不是无损 JSON"，
    /// 不检查"是不是 settingsNs 该有的形状"。本仓没有 <c>strict</c>，所以只有这一半。
    /// </para>
    /// <para>
    /// <b>⚠️ lookup 参数不进这个循环。</b> 它的值由 Host 侧查找器按 id 解析（准入流水第 9 步），
    /// 不来自线上 JSON——把它塞进 JSON 校验会得出"lookup id 必须是 JSON-safe"这种无意义结论。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<(string Wire, JsonElement Value)> ValidateArguments(
        IReadOnlyDictionary<string, JsonElement> args,
        RemoteMethodDescriptor descriptor,
        string endpoint)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(endpoint);

        var validated = new List<(string Wire, JsonElement Value)>(descriptor.Parameters.Count);
        foreach (var parameter in descriptor.Parameters)
        {
            if (parameter.Source == RemoteParameterSource.Lookup) continue;
            if (!args.TryGetValue(parameter.WireName, out var value)) continue;

            // ⚠️ JsonElement 本身就已经是"解析过的 JSON"，所以"无损"这件事由解析器保证了。
            //    真正要挡的是**结构上的不可能**：`JsonElement` 不会出现 NaN、循环引用、
            //    稀疏数组——这些在 JSON 文本里根本写不出来。所以这一步在本仓退化为
            //    "确认它不是未定义值的占位符"，而不是上游那棵手工遍历。
            if (value.ValueKind == JsonValueKind.Undefined)
            {
                throw new RemoteArgumentsException(
                    endpoint,
                    $"field {Quote(parameter.WireName)} is not JSON-safe: undefined has no JSON representation");
            }

            validated.Add((parameter.WireName, value));
        }

        return validated;
    }

    private static string Join(IEnumerable<string> names) =>
        string.Join(", ", names.Select(Quote));

    private static string Quote(string value) => $"\"{value}\"";
}

/// <summary>参数准入失败（上游 <c>gateway/arguments-invalid</c>）。</summary>
public sealed class RemoteArgumentsException(string endpoint, string problem)
    : Exception($"Remote invocation \"{endpoint}\" has invalid arguments: {problem}")
{
    /// <summary>端点名。</summary>
    public string Endpoint { get; } = endpoint;

    /// <summary>具体问题（可直接进诊断）。</summary>
    public string Problem { get; } = problem;
}
