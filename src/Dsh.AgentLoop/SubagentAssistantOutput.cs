namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 子代理最终助手输出的规范化选择（上游
/// <c>packages/subagent/subagent/src/assistant-output.ts</c>，75 行 1 个类 ＋ 1 个函数；
/// 判据 <c>tests/assistant-output.spec.ts</c> 7 条 <c>it</c>，全部直呼、零 <c>Context</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>subagent/subagent</c> 本体 5143 行、约 340 条判据，其中
/// **绝大多数要起服务栈**（<c>manager</c>／<c>lifecycle</c>／<c>activation</c>／
/// <c>out-of-process</c> 等）。唯一**完全不需要 Context** 的一格就是本文件——
/// 判据的输入是「会话事件数组」，输出是「内容块或 undefined」。
/// §462 收尾之后按「核心运行时可交付」的目标选它。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>AssistantOutputFold</c>／<c>FinalAssistantOutput</c> 零引用。
/// 它依赖的两件东西**都已在场**，所以本片零新增依赖：
/// ① <see cref="Dsh.Ai.AssistantStream.JoinText"/> 就是上游 <c>joinAssistantStreamText</c>
/// （语义逐条相同：只取 <c>TextChunksRecord</c> 与 <c>TextDeltaChunk</c>，推理与工具参数不参与）；
/// ② <see cref="ContentBlock"/> 与两个助手事件类型（<see cref="AssistantMessageEvent"/>／
/// <see cref="AssistantAttemptEvent"/>）都已落地。
/// </para>
/// <para>
/// <b>⚠️ 为什么落在 <c>Dsh.AgentLoop</c> 而不是 <c>Dsh.Infra</c>：</b> 本片要 <c>ContentBlock</c>
/// （<c>Dsh.Ai</c>）与 <c>SessionEvent</c>（<c>Dsh.Session</c>），而 `Dsh.Infra` 是最底层、
/// 两者都不能引（§460 已经撞过这个方向约束）。`Dsh.AgentLoop` 同时引用二者，且已承载
/// <c>SubagentDepth</c>／<c>SubagentDescriptors</c> 两个同族文件。
/// </para>
/// <para>
/// <b>选择规则（上游模块文档，逐条落地）：</b>
/// </para>
/// <list type="number">
/// <item>取**最后一条非空**助手消息。</item>
/// <item>空内容的消息**不替换**先前输出——它只在循环于 max-tokens 步之后追加、
/// 且没有任何可执行块时记录用量，因此它不是「新答案」。</item>
/// <item>没有非空消息时，取**累积的流式助手文本**。</item>
/// <item>**选择与运行的停止原因无关**（上游明写：<c>independent of the run's stop reason</c>）。</item>
/// </list>
/// </remarks>
public sealed class AssistantOutputFold
{
    private IReadOnlyList<ContentBlock>? _message;
    private readonly List<string> _partial = [];

    /// <summary>
    /// 折叠一条会话事件：非空助手消息成为候选最终答案，同时它的内嵌流与
    /// 任何只进日志的尝试都延长流式回退；其余事件什么都不贡献。
    /// </summary>
    /// <param name="sessionEvent">下一个被观察到的事件。</param>
    /// <remarks>
    /// <b>⚠️ 两种事件都要把流喂进回退。</b> 上游对 <c>assistant/message</c> 与
    /// <c>assistant/attempt</c> **都用 <c>joinAssistantStreamText(event.data.stream)</c>**——
    /// 后者是「到结算但没产生可见历史」的尝试，它的流里仍有模型真正吐出来的文本。
    /// 只喂前者会让「只有 attempt、没有 message 的一次运行」丢掉全部流式文本。
    /// </remarks>
    public void Push(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);

        switch (sessionEvent)
        {
            case AssistantMessageEvent messageEvent:
                if (messageEvent.Message.Content.Count > 0)
                {
                    _message = messageEvent.Message.Content;
                }

                PushText(AssistantStreams.JoinText(messageEvent.Stream));
                break;

            case AssistantAttemptEvent attemptEvent:
                PushText(AssistantStreams.JoinText(attemptEvent.Stream));
                break;

            default:
                break;
        }
    }

    /// <summary>用**会话事件之外**观察到的文本延长流式回退。</summary>
    /// <param name="text">下一段流式文本（空串是空操作）。</param>
    /// <remarks>
    /// 这条存在是因为有的传输**没有会话事件**（上游举的例子是 ACP 的内容块），
    /// 它们把原始文本直接推进同一个回退流。
    /// </remarks>
    public void PushText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length > 0)
        {
            _partial.Add(text);
        }
    }

    /// <summary>选出到目前为止折叠出的最终输出。</summary>
    /// <returns>最后一条非空助手消息；否则累积的流式文本；两者都没有时 <see langword="null"/>。</returns>
    public IReadOnlyList<ContentBlock>? Collect()
    {
        if (_message is not null)
        {
            return _message;
        }

        var text = string.Concat(_partial);
        if (text.Length == 0)
        {
            return null;
        }

        return new ContentBlock[] { new TextBlock(text) };
    }
}

/// <summary>
/// 把选择规则应用到一个完整的、属于孩子的**事件后缀**上（上游 <c>finalAssistantOutput</c>）。
/// </summary>
/// <param name="events">孩子自有的事件（任何种子或纪元边界之后的那一段）。</param>
/// <returns>选出的输出；孩子什么都没产出时为 <see langword="null"/>。</returns>
/// <remarks>
/// 上游在这里留了一条 TODO（「一次结算折一遍完整后缀；若长纪元将来在此热点，
/// 再改成倒序早退」）——本仓照原样保留这个取舍，**不提前优化**。
/// </remarks>
public static class SubagentAssistantOutput
{
    /// <summary>
    /// 把选择规则应用到一个完整的事件后缀上（上游 <c>finalAssistantOutput</c>）。
    /// </summary>
    /// <param name="events">孩子自有的事件。</param>
    /// <returns>选出的输出；孩子什么都没产出时为 <see langword="null"/>。</returns>
    public static IReadOnlyList<ContentBlock>? Final(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        var fold = new AssistantOutputFold();
        foreach (var sessionEvent in events)
        {
            fold.Push(sessionEvent);
        }

        return fold.Collect();
    }
}
