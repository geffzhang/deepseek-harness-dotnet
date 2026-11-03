namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>一次尝试的持久结算挂在哪种事件上（上游 <c>'assistant/message' | 'assistant/attempt'</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两个值，而且都是已有常量。</b> 上游把它写成字面量联合，本仓收成枚举（理由同
/// <c>SandboxMode</c>：一个开关只有两个已知取值、没有载荷），落盘拼法只写一遍
/// （<see cref="AssistantSettlements.ToWire"/> 读 <see cref="SessionEventTypes"/>）。
/// 写成 <see langword="string"/> 会多出一种状态——"类型正确、词表之外的拼法"——
/// 而帧**不进日志**，那种状态没有任何地方能发现它。
/// </para>
/// <para>
/// <b>为什么要区分这两者。</b> 一次尝试可能是"模型说了话"（<c>assistant/message</c>，
/// 进历史）也可能是"这次尝试什么也没留下"（<c>assistant/attempt</c>，只有精确的流）。
/// 结束帧带着它，UI 才知道要不要把这一行收成一条消息。
/// </para>
/// </remarks>
public enum AssistantSettlement
{
    /// <summary>提交了一条模型可见的消息。</summary>
    Message,

    /// <summary>只提交了"这次尝试"的流，没有可见消息。</summary>
    Attempt,
}

/// <summary><see cref="AssistantSettlement"/> 的落盘拼法（上游那两个字符串字面量）。</summary>
public static class AssistantSettlements
{
    /// <summary>取一种结算的事件类型。</summary>
    /// <param name="settlement">结算来源。</param>
    /// <returns><c>assistant/message</c> 或 <c>assistant/attempt</c>。</returns>
    /// <exception cref="ArgumentOutOfRangeException">值不在词表里。</exception>
    public static string ToWire(AssistantSettlement settlement) => settlement switch
    {
        AssistantSettlement.Message => SessionEventTypes.AssistantMessage,
        AssistantSettlement.Attempt => SessionEventTypes.AssistantAttempt,
        _ => throw new ArgumentOutOfRangeException(
            nameof(settlement),
            settlement,
            "not an assistant settlement: the wire spelling would be invented"),
    };
}

/// <summary>一次尝试怎么结束的（上游结束帧上内联的那个两分支 <c>outcome</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两个事例的差别是"有没有一份持久记录"。</b> <see cref="Committed"/> 带着已提交事件的
/// <see cref="Committed.Seq"/>，<see cref="Abandoned"/> 什么也不带——因为那时候**什么都写不进去**：
/// 可能是结算被拒（<c>assistant/message</c> 追加抛错）、也可能是装配失败。把 <c>seq</c> 做成
/// 可空字段就会造出"放弃了、但有一个序号"这种不存在的状态。
/// </para>
/// <para>
/// <b>为什么是联合而不是枚举加字段。</b> 同一族判据（<c>UnionShapeTests</c>）：封闭的两个事例、
/// 载荷不同、消费方按事例分派。枚举加可空字段在 C# 里是"类型正确、语义不可能"的入口。
/// </para>
/// </remarks>
public union AssistantStreamOutcome(AssistantStreamOutcome.Committed, AssistantStreamOutcome.Abandoned)
{
    /// <summary>持久事件已提交（**先提交、后发帧**）。</summary>
    /// <param name="Settlement">提交的是哪一种事件。</param>
    /// <param name="Seq">那条事件的序号。</param>
    public sealed record Committed(AssistantSettlement Settlement, SessionSeq Seq)
    {
        /// <summary>结算事件类型的线上拼法。</summary>
        public string EventType => AssistantSettlements.ToWire(Settlement);
    }

    /// <summary>没能提交任何持久事件。</summary>
    public sealed record Abandoned;
}

/// <summary>一次尝试对外发的实时帧（上游 <c>AssistantStreamFrame</c>，三支）。</summary>
/// <remarks>
/// <para>
/// <b>三支各自缺一不可。</b> <c>start</c> 让 UI 先占一行（模型还没吐第一个字）；
/// <c>chunk</c> 是增量；<c>end</c> 才说"这一行要怎么收"——收成消息、还是丢掉。
/// 少了 <c>start</c>，"第一帧就是 chunk"在 UI 上无法与"上一行还没收"区分；
/// 少了 <c>end</c>，一次被放弃的尝试会永远挂在那里。
/// </para>
/// <para>
/// <b><see cref="Revision"/> 是这一层唯一的顺序凭据。</b> 它由调用方给（一个代理生命周期内
/// 单调、替换后从 1 重新开始），于是"帧丢了/乱序了"可被订阅方查出来。上游注释写死了
/// 这件事，判据也钉它（revision 必须是 1..N 密集）。
/// </para>
/// <para>
/// <b>它是联合，而 <c>AgentEventPayload</c> 不是。</b> 判据不同：前者是"一个值属于封闭的
/// 一组各有内容的事例"，后者要过 <c>object?</c> 边界（瀑布监听器的返回值）。
/// </para>
/// </remarks>
public union AssistantStreamFrame(
    AssistantStreamFrame.Started,
    AssistantStreamFrame.Delta,
    AssistantStreamFrame.Ended)
{
    /// <summary>尝试开始（第一个 chunk 之前）。</summary>
    /// <param name="AttemptId">这次尝试的身份。</param>
    /// <param name="Revision">帧序号。</param>
    /// <param name="Turn">拥有这次请求的持久回合。</param>
    /// <param name="Step">拥有这次请求的步。</param>
    public sealed record Started(LlmAttemptId AttemptId, int Revision, long Turn, long Step);

    /// <summary>一个增量（上游判别词 <c>'chunk'</c>）。</summary>
    /// <param name="AttemptId">这次尝试的身份。</param>
    /// <param name="Revision">帧序号。</param>
    /// <param name="Index">**从 0 起、逐帧加一**的位置。</param>
    /// <param name="Time">与持久流里那份相同的时间戳。</param>
    /// <param name="Chunk">这个增量本身。</param>
    /// <remarks>
    /// <b>事例类型叫 <see cref="Delta"/> 而不是 <c>Chunk</c>，只有一个原因：</b>
    /// 上游的字段名就是 <c>chunk</c>，而 C# 不允许成员与它的封闭类型同名（<c>CS0542</c>）。
    /// 保住**字段名**是对的取舍——判据与消费者读的都是 <c>frame.Chunk</c>；
    /// 事例类型名是 C# 侧的事，判别词仍然只有 <c>'chunk'</c> 这一个来源。
    /// </remarks>
    public sealed record Delta(LlmAttemptId AttemptId, int Revision, int Index, long Time, StreamChunk Chunk);

    /// <summary>尝试结束。</summary>
    /// <param name="AttemptId">这次尝试的身份。</param>
    /// <param name="Revision">帧序号。</param>
    /// <param name="Index">这次尝试一共发过几个 chunk 帧。</param>
    /// <param name="Outcome">怎么结束的。</param>
    public sealed record Ended(LlmAttemptId AttemptId, int Revision, int Index, AssistantStreamOutcome Outcome);
}
