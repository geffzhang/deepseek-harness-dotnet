namespace Dsh.Session;

using Dsh.Ai;

/// <summary>判断一条事件是不是"表面事件"（上游 <c>surface.ts</c> 的四个类型守卫）。</summary>
/// <remarks>
/// <para>
/// 上游的四个守卫在运行期检查两件事：<c>type</c> 在五种消息类事件里，以及事件上有没有
/// <c>surfaceOp</c> 标记。本仓这两件事一件在类型系统里、一件在运行期：
/// 标记由 <see cref="SurfaceSessionEvent"/> 承载，所以"带标记"等价于"是这个基类的实例"；
/// <b>类型在不在五种里仍然要在运行期判</b>，因为 <see cref="SurfaceSessionEvent"/> 是公开的抽象类，
/// 谁都能派生一个 <c>type</c> 不在这五种里的子类出来。
/// </para>
/// <para>
/// <b>为什么守卫必须两者都查，不能只查基类。</b> 上游那句注释说得很清楚：
/// 一个"类型看着是消息事件、却没有标记"的原始事件如果被当成表面事件，
/// 它会**静默地掉出表面**——日志里有这条消息，模型却看不到它。反过来，
/// 一个"不是消息事件、却带着标记"的记录若被放行，<c>replace</c> 的区间就会指向
/// 一个根本不在表面上的序号。
/// </para>
/// </remarks>
public static class SessionSurfaceGuards
{
    /// <summary>这个类型名是不是五种"产生模型消息"的事件之一。</summary>
    /// <param name="type">要判的事件类型名。</param>
    /// <returns>是否是消息类事件。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> 为 <see langword="null"/>。</exception>
    public static bool IsEligible(string type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return type is
            SurfaceEventTypes.SystemMessage or
            SurfaceEventTypes.DeveloperMessage or
            SurfaceEventTypes.UserMessage or
            SurfaceEventTypes.AssistantMessage or
            SurfaceEventTypes.ToolResult;
    }

    /// <summary>这条事件是不是一条表面事件（类型在集合里**且**带标记）。</summary>
    /// <param name="evt">要判的事件。</param>
    /// <returns>是否是表面事件。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    public static bool IsSurfaceEvent(SessionEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        return evt is SurfaceSessionEvent && IsEligible(evt.Type);
    }

    /// <summary>这条表面事件是不是"追加在表尾"进来的（而不是替换副本）。</summary>
    /// <param name="evt">要判的事件。</param>
    /// <returns>是否是追加来源的表面事件。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>人类可见的转录只能用这个守卫，不能用 <see cref="IsSurfaceEvent"/>。</b>
    /// 模型可见的表面**刻意**遮住被替换掉的区间，所以拿它去拼转录，
    /// 会让一次已经落地的压缩把用户早就看过的对话擦掉。追加来源的事件才是转录的耐久素材，
    /// 替换副本只属于模型。
    /// </remarks>
    public static bool IsAppendSurfaceEvent(SessionEvent evt) =>
        evt is SurfaceSessionEvent { SurfaceOp.IsReplace: false } && IsEligible(evt.Type);

    /// <summary>这条表面事件是不是一次替换（遮住了既有区间，而不是追加）。</summary>
    /// <param name="evt">要判的事件。</param>
    /// <returns>是否是替换来源的表面事件。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    public static bool IsReplacementSurfaceEvent(SessionEvent evt) =>
        evt is SurfaceSessionEvent { SurfaceOp.IsReplace: true } && IsEligible(evt.Type);

    /// <summary>把一条事件投影成它派生的 LLM 消息；不产生消息时返回 <see langword="null"/>。</summary>
    /// <param name="evt">要投影的事件。</param>
    /// <param name="projectedMessages">
    /// 同一段日志前缀的表面折叠产物。给了就用它（插件改写过的那一版权威）；
    /// 不给就直接读事件自带的内容。
    /// </param>
    /// <returns>派生出的消息，或 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>刻意不穷举事件联合。</b> 只有消息类事件派生历史；回合/步的边界、失败的尝试、
    /// 错误记录都只是轨迹与重放数据。上游在这里明确写了"merge-extensible union:
    /// no assertNever here"——本仓的封闭联合虽然能穷举，但穷举了反而会把"以后加一种
    /// 不产生消息的事件"变成一次编译错误。
    /// </para>
    /// <para>
    /// <b>空内容的系统/developer/助手节点返回 <see langword="null"/>，但仍在表面上。</b>
    /// 空助手事件承载的是一次 max-tokens 步骤的用量，不能往 provider 转录里塞一条没有内容的回合；
    /// 而它的**位置**要保留，因为表面是一张有序表，抽掉一个节点会让后续 <c>replace</c>
    /// 的区间指向错误的邻居。
    /// </para>
    /// <para>
    /// <b>用户消息原样返回。</b> 普通提示与注入上下文都投影自己的 <c>content</c>，
    /// 两者靠 <c>source</c> 区分——所以这里**不能**按 source 过滤，否则注入的上下文
    /// 会从历史里消失。
    /// </para>
    /// </remarks>
    public static Message? DeriveEventMessage(
        SessionEvent evt,
        IReadOnlyDictionary<SessionSeq, Message>? projectedMessages = null)
    {
        ArgumentNullException.ThrowIfNull(evt);

        if (projectedMessages is not null && projectedMessages.TryGetValue(evt.Seq, out var projected))
        {
            return projected;
        }

        return evt switch
        {
            UserMessageEvent user => user.Message,
            SystemMessageEvent system => NonEmptyOrNull(system.Message),
            DeveloperMessageEvent developer => NonEmptyOrNull(developer.Message),
            AssistantMessageEvent assistant => NonEmptyOrNull(assistant.Message),
            ToolResultEvent tool => tool.Message,
            _ => null,
        };
    }

    private static Message? NonEmptyOrNull(Message message) => message.Content.Count == 0 ? null : message;
}
