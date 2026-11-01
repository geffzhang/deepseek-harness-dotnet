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
