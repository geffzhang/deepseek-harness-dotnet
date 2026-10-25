namespace Dsh.Session;

using System.Collections.Frozen;
using Dsh.Ai;
/// <summary>把一条事件与调用方共享的可变容器脱钩——上游 <c>Session.append</c> 里 <c>snapshotJsonValue</c> 的等价物。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要它。</b> 上游的事件是 <c>{ type, seq, time, data }</c>，<c>data</c> 是任意 JSON；
/// <c>append</c> 在入日志之前对它做一次无损 JSON 往返（<c>snapshotJsonValue</c>），于是
/// "调用方事后改自己那个对象"与日志无关。本仓的载荷是具名 record——**值语义是浅的**：
/// 记录自己的字段确实复制，但字段里的 <c>IReadOnlyList</c> 指向调用方的列表实例。
/// 一条消息进日志之后，调用方再往自己那个列表里 <c>Add</c> 一个块，日志跟着变；
/// 而日志是要**落盘并被别人读回来**的，所以这不是"防御性拷贝"，是正确性。
/// </para>
/// <para>
/// <b>判据面是一张清单，不是一个反射遍历。</b> 本仓 AOT + trim + 警告即错误，
/// 反射遍历会给裁剪分析器制造无法消解的告警，也会把"哪些字段可变"藏进运行时。
/// 这里显式列出四类可变面：
/// <list type="number">
/// <item><description>消息的 <see cref="Message.Content"/> 列表（五种消息事件都带）；</description></item>
/// <item><description><see cref="CitingSurfaceSessionEvent.SourceEventSeqs"/> 与
/// <see cref="AssistantMessageEvent.Stream"/> / <see cref="AssistantAttemptEvent.Stream"/> 这类直接挂着的列表；</description></item>
/// <item><description><see cref="EpochHeader.Tools"/> 与 <see cref="LlmCallConfig.Stop"/>（请求头事件）；</description></item>
/// <item><description>两个无类型出口 <see cref="ToolResultEvent.Meta"/> 与
/// <see cref="UnknownSessionEvent.Data"/>，它们是 JSON 树，走 <see cref="JsonSerializable.Capture"/>。</description></item>
/// </list>
/// </para>
/// <para>
/// <b>默认分支抛，不返回原对象。</b> 新增一种事件时若它带来新的可变面而这里静默放过，
/// 脱钩就悄悄失效且**没有任何用例会红**——那是本仓最贵的一类缺陷。所以"没有可变面"的事件
/// 必须显式登记在 <see cref="ImmutableSurfaceTypes"/> 里，否则构造期就报错。
/// </para>
/// <para>
/// <b>仍然共享的三处（如实登记在 <c>C115</c>）：</b>
/// <see cref="ReplayEnvelope.Response"/> / <see cref="ReplayEnvelope.Blocks"/> 的元素、
/// <see cref="ToolSchema"/> 内部（其 <c>parameters</c> 是 <c>IReadOnlyDictionary</c>）、
/// 以及 <see cref="AssistantStreamRecord"/> 里的 <see cref="StreamChunk"/>。它们要么静态类型是
/// <see cref="object"/>、要么由生产者独占构造；逐层复制需要"这是不是一棵 JSON 树"的判据，
/// 而那层判据在 <c>Dsh.Session.Json</c>（依赖方向不允许本包引用它）。
/// </para>
/// </remarks>
internal static class SessionEventSnapshot
{
    /// <summary>有脱钩规则的事件类型：<see cref="Capture"/> 的 switch 分支的机器可读形式。</summary>
    /// <remarks>
    /// <b>为什么这份清单与 switch 并存。</b> switch 是行为，清单是判据：守卫用例要能回答
    /// "新增的那种事件有人判断过吗"，而 switch 分支在运行时不可枚举。两份都在
    /// 同一次修改里改，守卫用例抓的是"两边都没改"，这正是唯一靠人记住会漏的那一步。
    /// </remarks>
    internal static readonly FrozenSet<Type> DetachedTypes = new[]
    {
        typeof(UserMessageEvent),
        typeof(DeveloperMessageEvent),
        typeof(SystemMessageEvent),
        typeof(ToolResultEvent),
        typeof(AssistantMessageEvent),
        typeof(AssistantAttemptEvent),
        typeof(RequestHeaderEvent),
        typeof(UnknownSessionEvent),
    }.ToFrozenSet();

    /// <summary>没有可变面的事件类型：它们的全部字段都是标量或不可变记录。</summary>
    internal static readonly FrozenSet<Type> ImmutableSurfaceTypes = new[]
    {
        typeof(TurnStartEvent),
        typeof(TurnEndEvent),
        typeof(StepStartEvent),
        typeof(StepEndEvent),
        typeof(ToolCallEvent),
        typeof(RequestContextEvent),
        typeof(SessionEndSeedEvent),
    }.ToFrozenSet();

    /// <summary>复制一条事件，使它与调用方不共享任何可变容器。</summary>
    /// <param name="evt">候选事件。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <returns>值相等、可变容器全是新实例的事件。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 某个无类型出口不是 JSON 树，或出现没有脱钩规则的事件子类。
    /// </exception>
    public static SessionEvent Capture(SessionEvent evt, string subject)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(subject);

        return evt switch
        {
            UserMessageEvent user => user with
            {
                Message = (UserMessage)user.Message.Detach(),
                SourceEventSeqs = CopySeqList(user.SourceEventSeqs),
            },
            DeveloperMessageEvent developer => developer with
            {
                Message = (DeveloperMessage)developer.Message.Detach(),
                SourceEventSeqs = CopySeqList(developer.SourceEventSeqs),
            },
            SystemMessageEvent system => system with
            {
                Message = (SystemMessage)system.Message.Detach(),
                SourceEventSeqs = CopySeqList(system.SourceEventSeqs),
            },
            ToolResultEvent result => result with
            {
                Message = (ToolResultMessage)result.Message.Detach(),
                SourceEventSeqs = CopySeqList(result.SourceEventSeqs),
                // `meta` 是 JSON 树：判据与复制同一趟（同上游 `snapshotJsonValue`）。
                Meta = JsonSerializable.Capture(result.Meta, subject, "data.meta"),
            },
            AssistantMessageEvent assistant => assistant with
            {
                Message = (AssistantMessage)assistant.Message.Detach(),
                Stream = [.. assistant.Stream],
            },
            AssistantAttemptEvent attempt => attempt with
            {
                Stream = [.. attempt.Stream],
            },
            RequestHeaderEvent header => header with
            {
                Header = CopyHeader(header.Header),
            },
            UnknownSessionEvent unknown => unknown with
            {
                Data = JsonSerializable.Capture(unknown.Data, subject, "data"),
            },
            _ when ImmutableSurfaceTypes.Contains(evt.GetType()) => evt,
            _ => throw new InvalidOperationException(
                $"{subject}: event type \"{evt.GetType().Name}\" has no snapshot rule; "
                + "either detach its mutable fields or register it as having none"),
        };
    }

    private static SessionSeq[]? CopySeqList(IReadOnlyList<SessionSeq>? seqs) =>
        seqs is null ? null : [.. seqs];

    /// <summary>复制请求头的两个列表（工具 schema 与停止序列）。</summary>
    /// <param name="header">原请求头。</param>
    /// <returns>列表都是新实例的请求头。</returns>
    /// <remarks>
    /// <b>元素本身不复制。</b> <see cref="ToolSchema"/> 的 <c>parameters</c> 是
    /// <c>IReadOnlyDictionary</c>，逐层复制同样需要 JSON 树的判据；这条剩余面登记在 <c>C115</c>。
    /// <see cref="LlmCallConfig"/> 的相等性按 <c>Stop</c> 的**元素**比较（见其
    /// <c>Equals</c>），所以换一份列表不影响"配置变没变"的判定。
    /// </remarks>
    private static EpochHeader CopyHeader(EpochHeader header) => header with
    {
        Config = header.Config with
        {
            Stop = header.Config.Stop is null ? null : [.. header.Config.Stop],
        },
        Tools = header.Tools is null ? null : [.. header.Tools],
    };
}
