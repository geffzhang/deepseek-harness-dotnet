namespace Dsh.SystemPrompt;

using System.Collections.Generic;

using Dsh.Ai;

/// <summary>工具名的规范顺序、配置校验，以及一次装配里的声明快照。</summary>
/// <remarks>
/// <para>
/// <b>"两次失败不在同一时刻"是这一组的要点。</b> 配置本身不合法（重名、缺 rest 标记）
/// 在**装载**时失败——那时插件还没装、工具还没注册，所以"重名"这件事根本判不了；
/// 名字不在册只能在**装配**时失败。把两者都挪到装载会让后者永远判不了，
/// 都挪到装配会让一个写着 `toolOrder: []` 的部署一直到跑第一个回合才发现。
/// </para>
/// <para>
/// <b>比较一律按 code unit（<see cref="StringComparer.Ordinal"/>）。</b> 用文化相关比较
/// 会让同一份部署在 de-DE 与 zh-CN 的机器上排出两种工具顺序，而工具顺序是请求字节的一部分。
/// </para>
/// </remarks>
internal static class ToolOrder
{
    /// <summary>校验重名与必需的 rest 标记，返回原表。</summary>
    /// <param name="toolOrder">配置里的顺序；<see langword="null"/> 表示没配。</param>
    /// <returns>原样的顺序（没配时为 <see langword="null"/>）。</returns>
    /// <exception cref="InvalidOperationException">同一个名字出现两次，或缺少 rest 标记。</exception>
    /// <remarks>
    /// <b>返回原表而不是副本。</b> 上游也是 <c>return toolOrder</c>：这里只做校验，
    /// 没有任何"规范化"的余地——一旦规范化，配置里写下的东西就与实际生效的东西不同，
    /// 而"我在配置里写的是这个"是排障时唯一的坐标。
    /// </remarks>
    public static IReadOnlyList<string>? Validate(IReadOnlyList<string>? toolOrder)
    {
        if (toolOrder is null)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in toolOrder)
        {
            if (!seen.Add(name))
            {
                throw new InvalidOperationException($"toolOrder lists \"{name}\" more than once");
            }
        }

        if (!seen.Contains(PromptOrders.ToolOrderRest))
        {
            throw new InvalidOperationException(
                $"toolOrder must contain the \"{PromptOrders.ToolOrderRest}\" rest entry (where unlisted tools are inserted)");
        }

        return toolOrder;
    }

    /// <summary>按配置排出工具顺序，未列出的工具按字典序插在 rest 标记处。</summary>
    /// <param name="tools">本次装配收集到的声明（已逐个快照过）。</param>
    /// <param name="toolOrder">配置里的顺序；<see langword="null"/> 表示没有配置。</param>
    /// <param name="knownNames">限制**之前**的名字全集，用于校验。</param>
    /// <returns>规范顺序的新列表。</returns>
    /// <exception cref="InvalidOperationException">提供者返回了保留名，或配置里点名了不在册的工具。</exception>
    /// <remarks>
    /// <para>
    /// <b>保留名先判、配置名字后判。</b> 一个提供者返回 <c>&lt;unlisted-tools&gt;</c>
    /// 是**提供者**的 bug（它占了一个协议保留名），说"配置里点名了不在册的工具"会把人指错方向。
    /// 顺带：这条判在 `toolOrder === undefined` 之前——没有配置时同样不许出现保留名。
    /// </para>
    /// <para>
    /// <b>同一个名字的两条声明保留收集顺序。</b> 上游用的 <c>Array.prototype.sort</c> 是稳定排序，
    /// 本仓用 <see cref="List{T}.Sort(Comparison{T})"/>——它**不稳定**，所以比较函数在序相等时
    /// 会再按收集下标排一次。少了这一步，"同名工具谁先谁后"会随排序实现漂移。
    /// </para>
    /// </remarks>
    public static List<ToolSchema> Apply(
        IReadOnlyList<ToolSchema> tools,
        IReadOnlyList<string>? toolOrder,
        IReadOnlySet<string> knownNames)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(knownNames);

        if (tools.Any(tool => string.Equals(tool.Name, PromptOrders.ToolOrderRest, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"tool provider returned reserved tool name \"{PromptOrders.ToolOrderRest}\" (reserved for toolOrder's rest entry)");
        }

        if (toolOrder is null)
        {
            return SortedBy(tools, static tool => tool.Name);
        }

        var unknown = toolOrder
            .Where(name => !string.Equals(name, PromptOrders.ToolOrderRest, StringComparison.Ordinal))
            .Where(name => !knownNames.Contains(name))
            .ToList();
        if (unknown.Count > 0)
        {
            var known = knownNames.Count > 0
                ? string.Join(", ", knownNames.Order(StringComparer.Ordinal))
                : "(none)";
            var plural = unknown.Count > 1 ? "s" : string.Empty;
            throw new InvalidOperationException(
                $"toolOrder lists unregistered tool{plural} {string.Join(", ", unknown.Select(name => $"\"{name}\""))}; known tools: {known}");
        }

        var listed = new HashSet<string>(toolOrder, StringComparer.Ordinal);
        var rest = SortedBy(tools.Where(tool => !listed.Contains(tool.Name)).ToList(), static tool => tool.Name);

        var ordered = new List<ToolSchema>(tools.Count);
        foreach (var name in toolOrder)
        {
            if (string.Equals(name, PromptOrders.ToolOrderRest, StringComparison.Ordinal))
            {
                ordered.AddRange(rest);
                continue;
            }

            ordered.AddRange(tools.Where(tool => string.Equals(tool.Name, name, StringComparison.Ordinal)));
        }

        return ordered;
    }

    /// <summary>按名字的 code-unit 序稳定排序。</summary>
    /// <param name="tools">要排序的声明。</param>
    /// <param name="pick">取排序键。</param>
    /// <returns>新列表。</returns>
    /// <remarks>
    /// <see cref="List{T}.Sort(Comparison{T})"/> 是内省排序、**不稳定**；上游的
    /// <c>Array.prototype.sort</c> 自 ES2019 起保证稳定。于是这里把"原下标"当第二排序键，
    /// 把稳定性补回来——否则同一份注册在两次装配之间就可能换序。
    /// </remarks>
    private static List<ToolSchema> SortedBy(IReadOnlyList<ToolSchema> tools, Func<ToolSchema, string> pick)
    {
        var indexed = tools.Select((tool, index) => (Tool: tool, Index: index)).ToList();
        indexed.Sort((left, right) =>
        {
            var byName = string.CompareOrdinal(pick(left.Tool), pick(right.Tool));
            return byName != 0 ? byName : left.Index.CompareTo(right.Index);
        });

        return indexed.Select(entry => entry.Tool).ToList();
    }
}

/// <summary>把工具声明的参数深拷贝一次（上游 <c>structuredClone(parameters)</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么必须拷贝。</b> 提供者通常把同一份参数表放在自己的模块级常量里；装配结果会被
/// 监听器改写（`system-prompt/assemble` 的监听器拿到的就是可变对象），不拷贝就等于
/// 让一次请求的改动写回提供者，下一次装配跟着变。上游用 <c>structuredClone</c> 断掉这条别名，
/// 本仓没有等价物（AOT 下不许反射克隆），于是按 JSON 纯值的形状手写一遍。
/// </para>
/// <para>
/// <b>只认四类形状，其余原样返回。</b> <c>structuredClone</c> 能克隆函数以外的几乎任何东西；
/// 参数表按协议只该有 JSON 纯值（字典、数组、字符串、数字、布尔、空），所以其余类型
/// 原样带过——**它是共享的还是拷贝的，在这里没有判据**，写成"尽力深拷贝"反而会假装覆盖了它。
/// </para>
/// </remarks>
internal static class ToolParameters
{
    /// <summary>深拷贝一张参数表。</summary>
    /// <param name="parameters">要拷贝的参数表。</param>
    /// <returns>与输入同形的新表。</returns>
    public static IReadOnlyDictionary<string, object?> Snapshot(IReadOnlyDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var copy = new Dictionary<string, object?>(parameters.Count, StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
        {
            copy[key] = SnapshotValue(value);
        }

        return copy;
    }

    private static object? SnapshotValue(object? value) => value switch
    {
        null => null,
        string => value,
        bool or int or long or double or decimal => value,
        IReadOnlyDictionary<string, object?> map => Snapshot(map),
        IEnumerable<object?> list => list.Select(SnapshotValue).ToList(),
        System.Text.Json.Nodes.JsonNode node => node.DeepClone(),
        _ => value,
    };
}

/// <summary>把一段文字包成 JSON 字符串字面量（上游 <c>JSON.stringify(name)</c> 的等价物）。</summary>
/// <remarks>
/// <para>
/// <b>只用于诊断文案。</b> 出现的地方是"多条 complete 分区同时生效"那句：名字要带引号、
/// 而且要能区分 <c>a"b</c> 与 <c>a</c>+<c>b</c> 这类名字。
/// </para>
/// <para>
/// <b>为什么不用 <c>JsonSerializer</c> / <c>JsonEncodedText</c>。</b> 两个都会把非 ASCII
/// 转成 <c>\uXXXX</c>，而 <c>JSON.stringify</c> 不转——那会让诊断文案里的中文分区名变成
/// 一串转义码。这里只转义 <c>"</c>、<c>\\</c> 与 C0 控制符，与 <c>JSON.stringify</c> 逐字一致。
/// </para>
/// </remarks>
internal static class PromptQuote
{
    /// <summary>包成 JSON 字符串字面量。</summary>
    /// <param name="value">要包的文本。</param>
    /// <returns>带引号的文本。</returns>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var builder = new System.Text.StringBuilder(value.Length + 2).Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (ch < ' ')
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.Append('"').ToString();
    }
}
