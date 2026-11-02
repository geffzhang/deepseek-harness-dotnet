namespace Dsh.Ai;

/// <summary>按 JSON 纯值的形状深拷贝参数表（上游 <c>snapshotJsonValue</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么必须拷贝，以及为什么它落在这个层。</b> 两处消费者都在本仓的模型词汇层之上：
/// 注册表把可见定义投影成模型能看的声明时（上游 <c>schemaOf(definition, true)</c>），
/// 提示词装配把提供者的参数表收成快照时。两个消费者分居 <c>Dsh.Tools</c> 与
/// <c>Dsh.SystemPrompt</c>，而这两个工程**共同的唯一**引用是 <c>Dsh.Ai</c>
/// （`ToolSchema` 本身就在这里）——写两份会让"深拷贝到什么深度"有两个答案。
/// </para>
/// <para>
/// <b>只认四类形状，其余原样返回。</b> <c>structuredClone</c> 能克隆函数以外的几乎任何东西；
/// 参数表按协议只该有 JSON 纯值（字典、数组、字符串、数字、布尔、空），所以其余类型
/// 原样带过——**它是共享的还是拷贝的，在这里没有判据**，写成"尽力深拷贝"反而会假装覆盖了它。
/// </para>
/// </remarks>
public static class JsonValues
{
    /// <summary>深拷贝一张参数表。</summary>
    /// <param name="parameters">要拷贝的参数表。</param>
    /// <returns>与输入同形的新表。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> 为 <see langword="null"/>。</exception>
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

    /// <summary>按 JSON 纯值的形状深拷贝一个值；不是纯值时报告失败。</summary>
    /// <param name="value">要拷贝的值。</param>
    /// <param name="snapshot">拷贝结果；失败时为 <see langword="null"/>。</param>
    /// <returns>整棵值都是 JSON 纯值时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>与 <see cref="SnapshotValue"/> 的差别只有一处，但那一处是语义。</b> 后者是"参数表用"
    /// 的宽松版：不认识的形状**原样带过**，因为它面对的是部署自己的 schema，多出来的东西
    /// 不属于它管。这里是"跨无损边界"的那条严格版：工具参数与工具返回值都必须过得了
    /// <c>JSON.stringify</c> 那一关，过不了就要变成一条失败——否则会话日志里存下来的东西
    /// 与真正跑过的东西会分岔。
    /// </para>
    /// <para>
    /// <b>失败是"整棵"的，不是"这一格"的。</b> 上游 <c>snapshotJsonValue</c> 遇到函数会返回
    /// <c>undefined</c>，于是**整棵树**都算失败；把不可序列化的那一格悄悄丢掉会让
    /// "参数里有一个回调"从一条失败变成一次静默的改参。
    /// </para>
    /// <para>
    /// <b>走路是迭代的（`C330`）。</b> 返回值可以深到 5,000 层（上游 1907／1786 就是拿这个深度
    /// 判的），递归版在这里是**栈溢出**——实测这个深度下必炸，炸掉的是整个进程，连汇总行都不留。
    /// 规则与 <see cref="JsonNodes"/> 一样：先造容器，再用显式栈把孩子填进去；一遇到不认识的形状
    /// 就地作废（"整棵失败"的语义不变）。
    /// </para>
    /// </remarks>
    public static bool TrySnapshot(object? value, out object? snapshot)
    {
        if (!Leaf(value, out snapshot))
        {
            return false;
        }

        if (!IsContainer(value))
        {
            return true;
        }

        var pending = new Stack<(object Source, object Target)>();
        pending.Push((value!, snapshot!));
        while (pending.Count > 0)
        {
            var (source, target) = pending.Pop();
            if (source is IReadOnlyDictionary<string, object?> map && target is Dictionary<string, object?> copy)
            {
                foreach (var (key, item) in map)
                {
                    if (!Leaf(item, out var child))
                    {
                        snapshot = null;
                        return false;
                    }

                    copy[key] = child;
                    if (IsContainer(item))
                    {
                        pending.Push((item!, child!));
                    }
                }

                continue;
            }

            var items = (List<object?>)target;
            foreach (var item in (IEnumerable<object?>)source)
            {
                if (!Leaf(item, out var child))
                {
                    snapshot = null;
                    return false;
                }

                items.Add(child);
                if (IsContainer(item))
                {
                    pending.Push((item!, child!));
                }
            }
        }

        return true;
    }

    /// <summary>换一格：标量原样、容器造空的、不认识的形状判失败。</summary>
    /// <param name="value">这一格。</param>
    /// <param name="snapshot">换好的值（容器是**空壳**，孩子由调用方填）。</param>
    /// <returns>这一格的形状过得了无损边界时为 <see langword="true"/>。</returns>
    private static bool Leaf(object? value, out object? snapshot)
    {
        switch (value)
        {
            case null:
                snapshot = null;
                return true;

            case string or bool or int or long or double or decimal:
                snapshot = value;
                return true;

            case System.Text.Json.Nodes.JsonNode node:
                snapshot = node.DeepClone();
                return true;

            case IReadOnlyDictionary<string, object?> map:
                snapshot = new Dictionary<string, object?>(map.Count, StringComparer.Ordinal);
                return true;

            case IEnumerable<object?> list:
                snapshot = new List<object?>(list is ICollection<object?> sized ? sized.Count : 0);
                return true;

            default:
                snapshot = null;
                return false;
        }
    }

    /// <summary>这一格是不是还要往下填。</summary>
    /// <param name="value">这一格。</param>
    /// <returns>是字典或列表时为 <see langword="true"/>。</returns>
    private static bool IsContainer(object? value) =>
        value is IReadOnlyDictionary<string, object?> or IEnumerable<object?>;

    /// <summary>按 JSON 纯值的形状深拷贝一个值（上游 <c>snapshotJsonValue</c> 的本体）。</summary>
    /// <param name="value">要拷贝的值。</param>
    /// <returns>与输入同形的拷贝；不认识的形状原样返回。</returns>
    /// <remarks>
    /// <b>宽松是有意的，与 <see cref="TrySnapshot"/> 分工。</b> 这一条服务"参数表的深拷贝"：
    /// schema 里混进什么形状是部署自己的事，多出来的东西原样带过；它**不**回答"这份值过不过得了
    /// 无损边界"。要那个答案的调用方（工具参数、工具返回值、结论元数据）走严格版。
    /// </remarks>
    public static object? SnapshotValue(object? value) => value switch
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
