namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 一个子代理运行如何结束（上游 <c>SubagentStopReasonMap</c> 的五个取值）。
/// </summary>
/// <remarks>
/// <b>⚠️ 上游是 merge-extensible 的映射</b>（后端可以合并进新的变体），所以
/// <c>settlementSummary</c> 有一条 <c>default</c> 分支。本仓用枚举 ＋ 一条
/// <see cref="Unknown"/> 兜底表达同一件事：**认不出的结束方式按「没完成」叙述，
/// 而不是静默当成成功**。
/// </remarks>
public enum SubagentStopReason
{
    /// <summary>子代理正常结束了自己的回合。</summary>
    Completed,

    /// <summary>通过请求信号或释放被取消。</summary>
    Aborted,

    /// <summary>模型或传输失败。</summary>
    Error,

    /// <summary>子代理在完成之前撞到 token 上限。</summary>
    MaxTokens,

    /// <summary>子代理拒绝了任务。</summary>
    Refusal,

    /// <summary>本仓不认识的结束方式（对应上游那条 <c>default</c> 分支）。</summary>
    Unknown,
}

/// <summary>
/// 一次子代理运行的终态（上游 <c>SubagentResult</c>）。
/// </summary>
/// <param name="Output">孩子的最终助手输出；孩子什么都没产出时是空列表。</param>
/// <param name="StopReason">孩子的最后一个普通回合如何结束。</param>
/// <param name="Structured">按请求的 <c>outputSchema</c> 成功满足后的结构化结果。</param>
/// <param name="Diagnostic">provider 写的、非助手内容的失败细节。</param>
/// <remarks>
/// 上游这三个可选字段都存在「请求了 schema 不保证有值」这类不对称（provider 可能在孩子失败
/// 或没有有效捕获时以 <c>error</c> 结束）⇒ 本仓照抄成可空。
/// </remarks>
public sealed record SubagentResult(
    IReadOnlyList<ContentBlock> Output,
    SubagentStopReason StopReason,
    object? Structured = null,
    string? Diagnostic = null);

/// <summary>
/// 可续跑子代理编排自己拥有的、模型可见的消息（上游
/// <c>packages/subagent/subagent/src/continuation-messages.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> 该文件 168 行，其中 <c>createAgentMessage</c> 与
/// <c>withContinuableReturnGuidance</c> 要活 <c>Agent</c> 对象（需要服务栈）⇒ 留后。
/// 本片落**两个纯函数**：<see cref="CreateSettlementMessage"/> 与它的私有辅助
/// <see cref="SettlementSummary"/>——上游 4 条判据全部直呼前者。
/// </para>
/// <para>
/// <b>⚠️ 零新增依赖：</b> <see cref="ContextSummaries.Bound"/> 就是上游 <c>boundContextSummary</c>
/// （§已有，`Messages.cs:683`）；<see cref="Messages.CreateUserMessage"/>、
/// <see cref="NoticeMessageSourceForm"/>、<see cref="RelayMessageSourceForm"/> 都在场。
/// 本片只新造两个**来源子类**——那是上游 merge-extensible 设计的自然延伸
/// （`Messages.cs` 的注释明写「每个生产者在自己模块里声明自己的 kind」）。
/// </para>
/// </remarks>
public static class SubagentSettlementMessage
{
    /// <summary>
    /// 一行告诉父代理：一个后台孩子结束了、以及为什么（上游 <c>settlementSummary</c>）。
    /// </summary>
    /// <param name="childId">父代理按 id 认识的那个孩子。</param>
    /// <param name="stopReason">孩子的最后一个普通回合如何结束。</param>
    /// <param name="continuable">孩子是否接受后续消息。</param>
    /// <returns>结算通知的开场白。</returns>
    /// <remarks>
    /// <b>⚠️ 只有 <see cref="SubagentStopReason.Completed"/> 才分「可续／不可续」两句话。</b>
    /// 其余四种结束方式（被停、超 token、拒绝、失败）都不该让父代理以为任务完成，
    /// 所以它们的文案**不提「完成」**——这是这条判据真正的语义，不只是文案差异。
    /// </remarks>
    public static string SettlementSummary(string childId, SubagentStopReason stopReason, bool continuable)
    {
        ArgumentNullException.ThrowIfNull(childId);

        var subject = $"Background subagent {childId}";
        return stopReason switch
        {
            SubagentStopReason.Completed => continuable
                ? $"{subject} finished and will do no further work unless you send it more."
                : $"{subject} finished. It cannot receive follow-up messages.",
            SubagentStopReason.Aborted => $"{subject} was stopped before it finished.",
            SubagentStopReason.MaxTokens => $"{subject} ran out of room before it finished.",
            SubagentStopReason.Refusal => $"{subject} declined the task.",
            SubagentStopReason.Error => $"{subject} failed before it finished.",
            _ => $"{subject} ended abnormally ({stopReason}) before it finished.",
        };
    }

    /// <summary>
    /// 从孩子的**非空收尾文本**构造运行时拥有的结算通知（上游 <c>createSettlementMessage</c>）。
    /// </summary>
    /// <param name="childId">通知里点名的那个孩子。</param>
    /// <param name="terminal">那个已结算激活的终态记录。</param>
    /// <param name="continuable">孩子是否还能接受另一个任务。</param>
    /// <returns>投递给父代理的、可持久化的用户消息表示。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 只保留 text 块，且顺序与字节不变。</b> 父 provider 把这条通知当用户消息收，
    /// 可能拒收非文本的助手块 ⇒ 这里把推理与工具调用**过滤掉**（上游注释明说）：
    /// <c>Keep this conversion local so SDK/UI consumers retain the complete child output.</c>
    /// </para>
    /// <para>
    /// <b>⚠️ 空文本块不算收尾消息。</b> <c>block.text.length > 0</c> 这个条件不能省——
    /// 孩子产出 <c>[{type:'text',text:''}]</c> 时应当说「It left no closing message.」，
    /// 而不是贴一条空行。
    /// </para>
    /// </remarks>
    public static UserMessage CreateSettlementMessage(
        string childId,
        SubagentResult terminal,
        bool continuable = true)
    {
        ArgumentNullException.ThrowIfNull(childId);
        ArgumentNullException.ThrowIfNull(terminal);

        var summary = SettlementSummary(childId, terminal.StopReason, continuable);

        // 父 provider 把这条当用户消息收，可能拒收非文本助手块 ⇒ 只留非空 text 块。
        // 这个转换保持在本函数里，让 SDK/UI 消费方仍能拿到孩子的完整输出。
        var closingText = new List<ContentBlock>();
        foreach (var block in terminal.Output)
        {
            if (block is TextBlock text && text.Text.Length > 0)
            {
                closingText.Add(text);
            }
        }

        var content = new List<ContentBlock> { new TextBlock(summary) };
        if (closingText.Count == 0)
        {
            content.Add(new TextBlock("It left no closing message."));
        }
        else
        {
            content.Add(new TextBlock("Its closing message:"));
            content.AddRange(closingText);
        }

        if (terminal.Structured is not null)
        {
            // ⚠️ 上游是 `JSON.stringify(terminal.structured)`，对任意值都能序列化。
            // 本仓用 `ContainerJson`（**AOT／裁剪安全**，见该类的说明）：它只认一组封闭
            // CLR 形状，遇到不认识的类型会**明确报告失败**而不是产出 `{}`。
            // 这是本仓的既有取舍——剪裁之后静默产出空对象比一次明确拒绝更糟。
            var rendered = ContainerJson.TryEncode(terminal.Structured, out var json, out var failure)
                ? json
                : $"<unrenderable {failure!.Kind}>";
            content.Add(new TextBlock($"Structured result: {rendered}"));
        }

        if (terminal.Diagnostic is not null)
        {
            content.Add(new TextBlock(terminal.Diagnostic));
        }

        return Messages.CreateUserMessage(
            content,
            new SubagentSettledMessageSource(ContextSummaries.Bound(summary), childId));
    }

    /// <summary>
    /// 给可续跑子代理的初始任务追加返回引导（上游 <c>withContinuableReturnGuidance</c>）。
    /// </summary>
    /// <param name="parentId">引导里点名的父会话 id。</param>
    /// <param name="prompt">初始模型可见任务块。</param>
    /// <returns>任务块后追加一条返回引导文本块。</returns>
    /// <remarks>父 id 按 <c>JSON.stringify</c> 形状加引号转义后嵌入正文。</remarks>
    public static IReadOnlyList<ContentBlock> WithContinuableReturnGuidance(
        SessionId parentId,
        IReadOnlyList<ContentBlock> prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var encodedParentId = QuoteJsonString(parentId.Value);
        var guidance =
            $"Your parent agent id is {encodedParentId}. Before you finish, send your result to that agent with "
            + $"send_message({{ agent_id: {encodedParentId}, message: \"<self-contained result>\" }}). The parent shares "
            + "your workspace but does not automatically receive your transcript, tool output, or reasoning. Send "
            + "earlier messages as well when a finding changes what the parent should do next; sending a message "
            + "does not end your turn.";
        return [.. prompt, new TextBlock(guidance)];
    }

    private static string QuoteJsonString(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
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
                    if (ch < 0x20)
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
