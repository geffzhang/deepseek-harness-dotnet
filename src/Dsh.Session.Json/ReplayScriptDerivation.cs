namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 从一份录下来的会话反推出回放脚本（上游 <c>deriveReplayScript</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是 llm-replay 的主干：</b>把"当时每一轮模型调用吐了什么"从会话日志里捞出来，
/// 变成一串可重放的 chunk 序列。有了它，一次录下来的会话可以在**没有网络、没有 API key**
/// 的情况下被反复重放——那是 keyless 测试的全部意义。
/// </para>
/// <para>
/// <b>⚠️ 只从两种事件取流：</b> <see cref="AssistantMessageEvent"/>（已提交成消息的）与
/// <see cref="AssistantAttemptEvent"/>（失败/被重试/被取消的）。**别的都不带流。**
/// </para>
/// <para>
/// <b>⚠️ 一条没有 <c>finish</c> chunk 的流必须拒绝，不能静默跳过。</b>
/// 那意味着当时那条流**是抛出去的**（异常中断，没写到 finish）——重放它会得到一条
/// 永远不结束的流，而调用方会挂在那里。上游的措辞是"这个场景需要显式的 override sidecar"：
/// 也就是说这种情况下**必须有人手工补一份脚本**，不能让推导悄悄少一条。
/// </para>
/// <para>
/// <b>⚠️ 多个调用可以共用一个 turn/step。</b> 循环重试时同一位置上会出现多次尝试——
/// 所以脚本是**按出现顺序追加**的，不是按 turn/step 去重。去重会让重试场景少一条，
/// 而那正是重试测试要的那一条。
/// </para>
/// </remarks>
public static class ReplayScriptDerivation
{
    /// <summary>
    /// 脚本里的一条（上游 <c>ReplayEntry</c>）。
    /// </summary>
    /// <param name="Kind">条目种类；当前只有 <c>chunks</c>。</param>
    /// <param name="Chunks">这条调用的 chunk 序列。</param>
    /// <remarks>
    /// <b>⚠️ 它带 <see cref="Kind"/> 不是冗余。</b> 上游的条目形状是
    /// <c>{ kind: 'chunks', chunks }</c>，<c>kind</c> 是**判别字段**——
    /// 它留着以后加别的条目种类（比如"抛异常"、"挂住"）的位置。
    /// 只返回裸 chunk 数组会让那个扩展点消失，也会让输出与上游对不上。
    /// </remarks>
    public readonly record struct ReplayEntry(string Kind, IReadOnlyList<TimedChunk> Chunks)
    {
        /// <summary>当前唯一的种类。</summary>
        public const string ChunksKind = "chunks";
    }

    /// <summary>从事件序列推出回放脚本。</summary>
    /// <param name="events">录下来的会话事件（按 seq 顺序）。</param>
    /// <returns>每条记录一次模型调用的 chunk 序列，按调用顺序。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">某条流没有以 <c>finish</c> 结尾。</exception>
    public static IReadOnlyList<ReplayEntry> Derive(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        var script = new List<ReplayEntry>();

        foreach (var @event in events)
        {
            IReadOnlyList<AssistantStreamRecord>? stream = @event switch
            {
                AssistantMessageEvent message => message.Stream,
                AssistantAttemptEvent attempt => attempt.Stream,
                _ => null,
            };

            if (stream is null || stream.Count == 0)
            {
                // ⚠️ 空流**不是**"一次内容为空的调用"——那是"这条事件不带流"。
                //    把它塞进脚本会让调用顺序整体错位一格，后续每条都喂给了错误的调用。
                continue;
            }

            var chunks = AssistantStreamExpansion.Expand(stream);
            RequireTerminator(chunks, @event);
            script.Add(new ReplayEntry(ReplayEntry.ChunksKind, chunks));
        }

        return script;
    }

    /// <summary>确认一条流以 <c>finish</c> 结尾。</summary>
    /// <param name="chunks">展开后的 chunk。</param>
    /// <param name="source">来源事件（用于诊断）。</param>
    /// <exception cref="InvalidOperationException">最后一条不是 <c>finish</c>。</exception>
    /// <remarks>
    /// <b>⚠️ 只看最后一条，不管中间有没有 finish。</b> 上游的判据是
    /// <c>chunks[chunks.length - 1]?.type !== 'finish'</c>——一条流里出现两次 finish
    /// 本来就是调用方的问题，但**中间那条不影响"这条流是否完整结束"**。
    /// </remarks>
    private static void RequireTerminator(IReadOnlyList<TimedChunk> chunks, SessionEvent source)
    {
        if (chunks[^1].Chunk.Type == "finish")
        {
            return;
        }

        throw new InvalidOperationException(
            $"replay derivation: model call at seq {source.Seq.Value} ({source.Type}) "
            + "ended without a finish chunk (a thrown stream); "
            + "this scenario needs an explicit replay.override.json sidecar");
    }
}
