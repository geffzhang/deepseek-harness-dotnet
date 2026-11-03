namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Infra.Host;
using Dsh.Session;

/// <summary>把一次模型尝试折成**一条**紧凑流，外加有序的实时帧（上游 <c>assistant-stream.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它做三件互不替代的事。</b> ① 持久：把 chunk 折成压缩记录（<see cref="AssistantStreamAccumulator"/>），
/// 结算时整条交给 <c>assistant/attempt</c>；② 装配：把同一批 chunk 拼成完整的
/// <see cref="ContentBlock"/> 列表（<see cref="BlockAssembler"/>）；③ 实时：每来一个 chunk
/// 发一帧，让 UI 在模型还没说完时就能显示。
/// </para>
/// <para>
/// <b>同一个 chunk 只被快照一次。</b> 累加器返回的是**脱离的副本**，装配器与帧拿到的是
/// 同一份——上游那句 <c>const timed = this.accumulator.push({ time, chunk })</c> 就是这个意思，
/// 本仓照抄（<see cref="TimedStreamChunk"/> 是不可变记录，所以"同一份"是安全的）。
/// </para>
/// <para>
/// <b>结算的顺序是死契约：先提交、后发帧。</b> 上游注释写的是 "Publish terminal settlement
/// after the matching durable event commits"——反过来的话，订阅方收到"已提交"却查不到那条事件，
/// 而且这时候反悔（订阅方回读）会读到上一轮的日志。判据（<c>loop.spec.ts:105</c>）正是在帧的
/// 回调里回读 <c>snapshotEvents().at(-1)</c>。
/// </para>
/// <para>
/// <b>提交失败要发"放弃"帧，然后把异常原样抛出。</b> 这是<b>两个动作</b>：不发帧，
/// 订阅方那一行永远停在"进行中"；不抛，调用方会以为这次尝试已经落盘。
/// </para>
/// </remarks>
public sealed class AssistantStreamAttempt
{
    private readonly AssistantStreamAccumulator _accumulator = new();
    private readonly BlockAssembler _assembler = new();
    private readonly Func<int> _nextRevision;
    private readonly Action<AssistantStreamFrame> _emit;
    private readonly IClock _clock;
    private int _index;
    private bool _terminal;

    /// <summary>开一次尝试。</summary>
    /// <param name="sessionId">只用来拼 <c>attemptId</c> 的会话身份。</param>
    /// <param name="attempt">这条会话里的第几次尝试（从 1 起）。</param>
    /// <param name="nextRevision">发下一个帧序号。</param>
    /// <param name="turn">拥有这次请求的持久回合。</param>
    /// <param name="step">拥有这次请求的步。</param>
    /// <param name="emit">发帧的出口（代理级通知）。</param>
    /// <param name="clock">取时间戳的时钟；省略用系统时钟。</param>
    /// <exception cref="ArgumentNullException"><paramref name="nextRevision"/> 或 <paramref name="emit"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b><c>attemptId</c> 的拼法是 <c>{sessionId}:{attempt}</c>，一个字都不能改。</b>
    /// 它是订阅方把帧对回会话日志的唯一线索，而且这条拼法**只在代理生命周期内唯一**——
    /// 重新附加会话之后同一个字符串会再出现一次，那不是缺陷。
    /// </remarks>
    public AssistantStreamAttempt(
        SessionId sessionId,
        long attempt,
        Func<int> nextRevision,
        long turn,
        long step,
        Action<AssistantStreamFrame> emit,
        IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(nextRevision);
        ArgumentNullException.ThrowIfNull(emit);

        _nextRevision = nextRevision;
        _emit = emit;
        _clock = clock ?? SystemClock.Instance;
        Turn = turn;
        Step = step;
        AttemptId = new LlmAttemptId($"{sessionId.Value}:{attempt}");
    }

    /// <summary>这次尝试的身份。</summary>
    public LlmAttemptId AttemptId { get; }

    /// <summary>拥有这次请求的回合。</summary>
    public long Turn { get; }

    /// <summary>拥有这次请求的步。</summary>
    public long Step { get; }

    /// <summary>这次尝试是不是已经发过结束帧。</summary>
    public bool Ended => _terminal;

    /// <summary>在第一个 chunk 之前发开始帧。</summary>
    /// <remarks>
    /// <b>只有这一支没有 <see cref="AssistantStreamFrame.Chunk.Index"/>。</b> 开始帧表达的是
    /// "这一行已经开了"，此刻还没有任何 chunk，所以"发过几个"这件事还不存在。
    /// </remarks>
    public void Start() =>
        _emit(new AssistantStreamFrame.Started(AttemptId, _nextRevision(), Turn, Step));

    /// <summary>把一个 chunk 快照一次，再喂持久压缩、装配与实时发布。</summary>
    /// <param name="chunk">模型吐出来的增量。</param>
    /// <exception cref="ArgumentNullException"><paramref name="chunk"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>三个消费者的顺序不能换。</b> 先入累加器（它给出脱离副本与时间戳），再喂装配器，
    /// 最后才发帧：发帧本身可能同步触发订阅方（判据里就是）去取消代理，那时"这一条已经
    /// 进了流"必须成立，否则回读日志会少一个 chunk。**序号在发帧之前占位**，同理——
    /// 订阅方若在回调里查 <c>index</c>，它看到的必须已经是这一条的号。
    /// </remarks>
    public void Push(StreamChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        var timed = _accumulator.Push(new TimedStreamChunk(_clock.UtcNow.ToUnixTimeMilliseconds(), chunk));
        _assembler.Push(timed.Chunk);

        var revision = _nextRevision();
        var index = _index;
        _index += 1;
        _emit(new AssistantStreamFrame.Delta(AttemptId, revision, index, timed.Time, timed.Chunk));
    }

    /// <summary>在对应持久事件提交之后发结束帧。</summary>
    /// <param name="settlement">提交的是哪一种事件。</param>
    /// <param name="append">同步追加并返回它落定的序号。</param>
    /// <exception cref="ArgumentNullException"><paramref name="append"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>追加抛错时先发"放弃"帧，再把异常抛出去</b>（上游 <c>abandon(); throw error</c>）。
    /// 用裸 <see langword="throw"/> 而不是 <c>throw error</c>：两个动作的**后果**一样，
    /// 但 C# 里前者保留栈、后者把栈换成这里——而这条异常要交给驱动器去记日志。
    /// </remarks>
    public void Settle(AssistantSettlement settlement, Func<SessionSeq> append)
    {
        ArgumentNullException.ThrowIfNull(append);

        SessionSeq seq;
        try
        {
            seq = append();
        }
        catch
        {
            Abandon();
            throw;
        }

        _terminal = true;
        _emit(new AssistantStreamFrame.Ended(
            AttemptId,
            _nextRevision(),
            _index,
            new AssistantStreamOutcome.Committed(settlement, seq)));
    }

    /// <summary>没有任何持久事件能提交时发结束帧。</summary>
    /// <remarks>
    /// <b>它是幂等之外的唯一出口，所以它可以被重复调用而不报错。</b> 上游没有守卫：
    /// 被拒的结算里 <see cref="Settle"/> 已经放弃过一次，驱动器随后再放弃一次就会发两帧
    /// "放弃"。这是上游的行为，本仓照抄（<see cref="Ended"/> 只反映最后一次写下的值）——
    /// 与其在这里加一条上游没有的心跳，不如让判据钉住"谁在什么时候调它"。
    /// </remarks>
    public void Abandon()
    {
        _terminal = true;
        _emit(new AssistantStreamFrame.Ended(
            AttemptId,
            _nextRevision(),
            _index,
            new AssistantStreamOutcome.Abandoned()));
    }

    /// <summary>这次尝试的精确紧凑流（交给最终的持久事件）。</summary>
    /// <remarks>
    /// <b>每次读都现拍快照。</b> 上游写的是 <c>[...this.accumulator.snapshot()]</c>，
    /// 于是"结算之后再喂 chunk"不会改到已经交出去的那一份。
    /// </remarks>
    public IReadOnlyList<AssistantStreamRecord> Stream => _accumulator.Snapshot();

    /// <summary>同一批 chunk 拼出的、完整的消息块。</summary>
    /// <returns>规范块列表。</returns>
    /// <exception cref="InvalidOperationException">有块拼不完整（未知块类型、工具调用缺名字等）。</exception>
    /// <remarks>
    /// <b>它会抛，而抛是这个方法唯一的失败形态。</b> 上游那条判据
    /// （<c>abandons a started live attempt when final block assembly fails</c>）用
    /// <c>blockType: 'external-block'</c> 造出这个失败，然后断言驱动器发了"放弃"帧、
    /// 而且日志里没有 <c>assistant/message</c>。装配本身没有"部分成功"这种东西。
    /// </remarks>
    public IReadOnlyList<ContentBlock> Blocks() => _assembler.Blocks();

    /// <summary>取消打断这次尝试时，安全可见的那一段前缀。</summary>
    /// <returns>已经成形的块（文本/推理取已收到的部分，工具调用只取到参数为止）。</returns>
    public IReadOnlyList<ContentBlock> InterruptedBlocks() => _assembler.InterruptedBlocks();

    /// <summary>适配器最近一次自报的用量。</summary>
    public TokenUsage? Usage => _assembler.Usage;

    /// <summary>结束原因；流里没报时**默认 <c>stop</c>**。</summary>
    public FinishReason Finish => _assembler.Finish;

    /// <summary>结束记录携带的重放状态。</summary>
    public ReplayEnvelope? ReplayState => _assembler.ReplayState;
}
