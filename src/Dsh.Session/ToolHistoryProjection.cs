namespace Dsh.Session;

using Dsh.Ai;

/// <summary>按日志顺序折叠历史工具声明（上游 <c>ToolHistoryProjection</c>，75 行）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要它。</b> 一次请求的工具列表不是"当前头里写的那份"：模型在会话中途
/// 通过 developer 消息里的 <c>tool-addition</c> 接受过新的工具定义，而这些定义的**正文**
/// 只存在于更早的 <c>request/header</c> 里。要重建"这一步模型当时看到哪些工具"，
/// 必须同时握住头快照与这些更新——只读最新的头会漏掉中途加的工具，
/// 只读 developer 消息会拿不到定义正文。
/// </para>
/// <para>
/// <b>它与模型能力无关。</b> <c>ToolUpdate.InHistory</c> 与 <c>AdditionOnly</c> 是
/// **装配请求时**怎么用这份历史的问题，不是折叠时的问题。折叠只回答"历史里发生过什么"。
/// </para>
/// <para>
/// <b>状态是有意保留的。</b> 上游把它写成一个可变对象、由调用方按日志顺序逐个
/// <c>apply</c>，而不是一个 <c>(events) =&gt; ToolHistory</c> 的纯函数。原因是**恢复**：
/// 恢复一份长日志时，调用方已经按序拿到事件流，重新扫一遍等于把日志读两遍。
/// 本仓照抄这个形状。
/// </para>
/// </remarks>
public sealed class ToolHistoryProjection
{
    /// <summary>按"新增所引用的头序号"索引的历史声明。</summary>
    private readonly Dictionary<SessionSeq, IReadOnlyList<ToolSchema>> _headers = [];

    /// <summary>当前声明系列里保留下来的定义，**包含已被移除的工具**。</summary>
    private Dictionary<string, ToolSchema> _declared = new(StringComparer.Ordinal);

    /// <summary>最新一次请求头里的活动定义。</summary>
    private IReadOnlyList<ToolSchema> _active = [];

    /// <summary>由基线与已记录的更新重建出来的活动工具名。</summary>
    private HashSet<string> _available = new(StringComparer.Ordinal);

    /// <summary>开启当前声明系列的那个头；第一个头之前没有。</summary>
    private SessionSeq? _baselineSeq;

    /// <summary>当前基线与已解析更新的不可变快照。</summary>
    private ToolHistory _history = new([], []);

    /// <summary>消费按日志顺序的下一条已提交事件。</summary>
    /// <param name="entry">一条会话事件；恢复期间它也可能是继承来的事件。</param>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 一条 <c>tool-addition</c> 引用的头里找不到同名工具的定义。
    /// </exception>
    /// <remarks>
    /// 不相关的事件全部忽略——上游用两个 <c>if</c> 而不是 <c>switch</c>，
    /// 因为"其余 12 种事件都不影响工具历史"这件事不需要枚举出来。
    /// </remarks>
    public void Apply(SessionEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        switch (entry)
        {
            case RequestHeaderEvent header:
                ApplyHeader(entry.Seq, header);
                break;
            case DeveloperMessageEvent developer:
                ApplyDeveloperMessage(developer);
                break;
            default:
                break;
        }
    }

    /// <summary>读一个不可变快照；之后的事件不会改动它。</summary>
    /// <returns>当前系列的初始声明与历史上解析出来的新增。</returns>
    /// <remarks>
    /// <para>
    /// <b>形状不一致时退回"只有活动列表"。</b> 判据是
    /// <c>active.Count != available.Count</c> 或有活动工具不在 <c>available</c> 里。
    /// 那种日志来自"还没有 tool-update 发射"的旧版本：头里写着工具，
    /// 但没有任何 developer 消息解释它们是怎么来的。这时把 <c>updates</c> 报成空，
    /// 比报一份对不上的更新列表诚实——后者会让装配方以为"这些工具是中途加的"。
    /// </para>
    /// <para>
    /// 注意这条判据**只单向**：<c>available</c> 比 <c>active</c> 多（说明有工具被移除）
    /// 也算不一致，同样退回。
    /// </para>
    /// </remarks>
    public ToolHistory Snapshot()
    {
        if (_active.Count != _available.Count || _active.Any(tool => !_available.Contains(tool.Name)))
        {
            return new ToolHistory(_active, []);
        }

        return _history;
    }

    private void ApplyHeader(SessionSeq seq, RequestHeaderEvent header)
    {
        var tools = header.Header.Tools ?? [];
        _headers[seq] = tools;

        // 保留下来的名字一旦换了定义，前缀复用就断了：必须开启新系列，否则模型会
        // 在缓存历史里看到"同一个工具有两个定义"。重名的未变工具由它自己那条
        // 已记录的 addition 重新提供，所以这里只判"变了"。
        var redeclared = tools.Any(tool =>
            _declared.TryGetValue(tool.Name, out var before) && !ToolSchemas.Same(before, tool));

        if (_baselineSeq is null
            || header.Reason == RequestHeaderReason.Series
            || header.StartsSeries
            || redeclared)
        {
            _baselineSeq = seq;

            // 上游是 `new Map(tools.map(t => [t.name, t]))`：重名时**后者覆盖前者**。
            // 用 ToDictionary 会在这条路径上抛重复键——上游不抛，所以手写循环。
            _declared = new Dictionary<string, ToolSchema>(StringComparer.Ordinal);
            foreach (var tool in tools)
            {
                _declared[tool.Name] = tool;
            }

            _history = new ToolHistory(tools, []);
            _available = new HashSet<string>(tools.Select(tool => tool.Name), StringComparer.Ordinal);
        }

        _active = tools;
    }

    private void ApplyDeveloperMessage(DeveloperMessageEvent developer)
    {
        var message = developer.Message;
        IReadOnlyList<ToolSchema>? definitions = developer.HeaderSeq is { } headerSeq
            && _headers.TryGetValue(headerSeq, out var found)
            ? found
            : null;

        // 先把全部新增解析出来，再一次性写状态。顺序不影响结果，但"解析可能抛"
        // 这一点决定了不该边解析边改 _declared：半途失败会留下半套定义。
        var additions = new List<ToolSchema>();
        foreach (var block in message.Content)
        {
            if (block is not ToolAdditionBlock addition)
            {
                continue;
            }

            var tool = definitions?.FirstOrDefault(
                candidate => string.Equals(candidate.Name, addition.ToolName, StringComparison.Ordinal));
            if (tool is null)
            {
                throw new InvalidOperationException($"tool history: missing definition for {addition.ToolName}");
            }

            additions.Add(tool);
        }

        foreach (var tool in additions)
        {
            _declared[tool.Name] = tool;
        }

        // 激活与移除按**块的出现顺序**处理：同一条消息里先加后删同一个名字，
        // 结果是"最终不可用"——顺序反了就会得到相反结论。
        foreach (var block in message.Content)
        {
            if (block is ToolAdditionBlock addition)
            {
                _available.Add(addition.ToolName);
            }
            else if (block is ToolRemovalBlock removal)
            {
                _available.Remove(removal.ToolName);
            }
        }

        var updates = new List<ToolHistoryUpdate>(_history.Updates)
        {
            new(message.Id, additions),
        };
        _history = new ToolHistory(_history.Tools, updates);
    }
}
