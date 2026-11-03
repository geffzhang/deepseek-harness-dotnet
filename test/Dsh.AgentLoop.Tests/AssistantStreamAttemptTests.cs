namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// `assistant-stream.ts` 的判据（§231）：一次尝试折成一条紧凑流 ＋ 有序的实时帧。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有这个文件的专属 spec。</b> 那 140 行的行为全部经 `loop.spec.ts` 与
/// `cancel.spec.ts` 的整条循环观察（`loop.spec.ts:78／130／163／196`、
/// `cancel.spec.ts:608／660`）。本仓先落这个类、循环还没有，于是这些判据**直接喂这个类**，
/// 每条头注写明它对应上游哪一条、以及哪一部分要等循环落地才判得了。
/// 先例是 §180 的归档准入：上游经注册表铺场景，本仓改成直接喂一个查询委托。
/// </para>
/// <para>
/// <b>为什么"帧的序号必须密集"值得判。</b> 订阅方靠 `revision` 判断"帧丢了没有"，
/// 靠 `index` 把增量摆回原位。上游那条判据（`frames.map(f =&gt; f.revision)` 等于
/// `[1..N]`、chunk 的 `index` 等于 `[0..N-1]`）就是这两件事——一旦序号从 `nextRevision`
/// 里漏掉一次（比如结算时忘记要号），症状是"最后那一行永远收不掉"，而没有任何异常。
/// </para>
/// <para>
/// <b>时钟是注入的。</b> 上游用 `Date.now()`，判据只能比较"同一个 chunk 在两处的 `time` 相等"；
/// 本仓传一个固定时钟，于是时间戳本身也能逐字判（并且证明它是**同一份**快照）。
/// </para>
/// </remarks>
public sealed class AssistantStreamAttemptTests
{
    private static readonly DateTimeOffset FixedNow = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123);

    /// <summary>上游 `loop.spec.ts:78`：一条尝试发一组密集的帧，并在已提交的序号上收尾。</summary>
    /// <remarks>
    /// <b>三件事一起判，缺一件就有一条静默的错法。</b> ① 首帧 `start`、末帧 `end`；
    /// ② `revision` 是 1..N 密集（漏一次号就是"末帧永远收不掉"）；③ `end.index` 等于
    /// chunk 帧的**个数**，而 chunk 帧的 `index` 是 0..N-1 密集。
    /// 另外两件是上游在同一个 `it` 里断言的：结局带着**已提交**的序号与事件类型
    /// （"先提交、后发帧"），以及持久流展开回来**逐字等于**那些 chunk。
    /// </remarks>
    [Fact]
    public void PublishesOneDenseAttemptAndSettlesItOnTheCommittedSequence()
    {
        var setup = new Harness(turn: 2, step: 3);
        var attempt = setup.Attempt("live-assistant-attempt", attempt: 1);

        attempt.Start();
        attempt.Push(new TextDeltaChunk(0, "li"));
        attempt.Push(new TextDeltaChunk(0, "ve"));
        attempt.Push(new FinishChunk(StopFinish.Instance));
        attempt.Settle(AssistantSettlement.Message, () => new SessionSeq(7));

        Assert.IsType<AssistantStreamFrame.Started>(setup.Frames[0].Value);
        Assert.Equal(1, Revision(setup.Frames[0]));
        Assert.Equal(2, Assert.IsType<AssistantStreamFrame.Started>(setup.Frames[0].Value).Turn);
        Assert.Equal(3, Assert.IsType<AssistantStreamFrame.Started>(setup.Frames[0].Value).Step);

        // revision 必须是 1..N 密集，而且末帧就是 end。
        var expectedRevisions = Enumerable.Range(1, setup.Frames.Count).ToList();
        Assert.Equal(expectedRevisions, setup.Frames.Select(Revision).ToList());
        var end = Assert.IsType<AssistantStreamFrame.Ended>(setup.Frames[^1].Value);

        // chunk 帧的 index 必须是 0..N-1 密集，end 的 index 等于 N。
        var deltas = setup.Frames
            .Where(static frame => frame.Value is AssistantStreamFrame.Delta)
            .Select(static frame => (AssistantStreamFrame.Delta)frame.Value)
            .ToArray();
        Assert.Equal([0, 1, 2], [.. deltas.Select(static delta => delta.Index)]);
        Assert.Equal(3, end.Index);

        // 每一条 delta 都带**同一份快照**的时间戳（注入的固定时钟）。
        Assert.All(deltas, delta => Assert.Equal(FixedNow.ToUnixTimeMilliseconds(), delta.Time));

        var outcome = Assert.IsType<AssistantStreamOutcome.Committed>(end.Outcome.Value);
        Assert.Equal("assistant/message", outcome.EventType);
        Assert.Equal(new SessionSeq(7), outcome.Seq);
        Assert.True(attempt.Ended);

        // 持久流展开回来逐字等于帧里那些 chunk。
        Assert.Equal(
            [.. deltas.Select(static delta => delta.Chunk)],
            [.. AssistantStreams.Expand(attempt.Stream).Select(static timed => timed.Chunk)]);
        Assert.Equal([new TextBlock("live")], attempt.Blocks());
    }

    /// <summary>上游 `loop.spec.ts:130`：持久结算被拒时，发"放弃"帧并让异常继续抛。</summary>
    /// <remarks>
    /// <b>两个动作缺一不可。</b> 不发帧，订阅方那一行永远停在"进行中"；不抛，驱动器会以为
    /// 已经落盘、于是又写一遍 <c>turn/end</c>。判据同时钉住 <see cref="AssistantStreamOutcome.Abandoned"/>
    /// **不带序号**——"放弃了但有一个序号"这种状态构造不出来，这也是它写成联合的理由。
    /// </remarks>
    [Fact]
    public void AbandonsTheAttemptWhenTheDurableAppendIsRejected()
    {
        var setup = new Harness(turn: 1, step: 1);
        var attempt = setup.Attempt("abandoned-assistant-attempt", attempt: 1);

        attempt.Start();
        attempt.Push(new TextDeltaChunk(0, "cannot commit"));

        var thrown = Assert.Throws<InvalidOperationException>(
            () => attempt.Settle(AssistantSettlement.Message, () => throw new InvalidOperationException("settlement rejected")));

        Assert.Equal("settlement rejected", thrown.Message);
        Assert.True(attempt.Ended);

        var end = Assert.IsType<AssistantStreamFrame.Ended>(setup.Frames[^1].Value);
        Assert.IsType<AssistantStreamOutcome.Abandoned>(end.Outcome.Value);

        // 结算被拒之后**没有**提交任何消息：流还在，但它不再有持久落点。
        Assert.Equal(1, end.Index);
        Assert.Single(AssistantStreams.Expand(attempt.Stream));
    }

    /// <summary>上游 `loop.spec.ts:163`：装配失败时，已经开始的尝试被放弃（帧仍然密集）。</summary>
    /// <remarks>
    /// <b>判的是"两个 chunk ⇒ 四帧"。</b> 上游那条用 `blockType: 'external-block'` 造出一个
    /// 拼不完整的块，断言 `revision` 等于 `[1,2,3,4]`、末帧 `index` 为 2、结局是放弃，
    /// 而且日志里既没有 `assistant/message` 也没有 `assistant/attempt`。
    /// 后两条要驱动器才判得了；本片判前三条 ＋ 装配**确实抛**（放弃的理由得是真的）。
    /// </remarks>
    [Fact]
    public void AbandonsAStartedAttemptAfterFinalBlockAssemblyFails()
    {
        var setup = new Harness(turn: 1, step: 1);
        var attempt = setup.Attempt("assistant-assembly-failure", attempt: 1);

        attempt.Start();
        attempt.Push(new BlockStartChunk(0, "external-block"));
        attempt.Push(new FinishChunk(StopFinish.Instance));

        var thrown = Assert.Throws<InvalidOperationException>(() => attempt.Blocks());
        Assert.Contains("cannot assemble incomplete block", thrown.Message, StringComparison.Ordinal);

        attempt.Abandon();

        Assert.Equal([1, 2, 3, 4], [.. setup.Frames.Select(Revision)]);
        var end = Assert.IsType<AssistantStreamFrame.Ended>(setup.Frames[^1].Value);
        Assert.Equal(2, end.Index);
        Assert.IsType<AssistantStreamOutcome.Abandoned>(end.Outcome.Value);
    }

    /// <summary>上游 `loop.spec.ts:196`：重试要先把上一次结算掉，序号跨尝试连续。</summary>
    /// <remarks>
    /// <b>"密集"是跨尝试的，不是每次尝试内部各数一遍。</b> 上游断言 `revision` 等于
    /// `[1..N]` 且两个 `end` 的结局顺序是 <c>assistant/attempt</c>、<c>assistant/message</c>——
    /// 第一次尝试失败了，但它**留下了自己的流**（所以结算到 <c>assistant/attempt</c> 上），
    /// 第二次才是可见消息。帧序号由调用方那条计数器给，两个尝试共用它；各算各的会让
    /// 订阅方看到两条都从 1 开始的序列，而那时它已经在显示第二行了。
    /// </remarks>
    [Fact]
    public void SettlesEachAttemptDenselyAcrossARetry()
    {
        var setup = new Harness(turn: 1, step: 1);
        var first = setup.Attempt("assistant-retry-attempt", attempt: 1);
        first.Start();
        first.Push(new UsageChunk(new TokenUsage(1, 0)));
        first.Settle(AssistantSettlement.Attempt, () => new SessionSeq(4));

        var second = setup.Attempt("assistant-retry-attempt", attempt: 2);
        second.Start();
        second.Push(new TextDeltaChunk(0, "recovered"));
        second.Settle(AssistantSettlement.Message, () => new SessionSeq(5));

        Assert.Equal([1, 2, 3, 4, 5, 6], [.. setup.Frames.Select(Revision)]);
        Assert.Equal(
            [new LlmAttemptId("assistant-retry-attempt:1"), new LlmAttemptId("assistant-retry-attempt:2")],
            setup.Frames
                .Where(static frame => frame.Value is AssistantStreamFrame.Started)
                .Select(static frame => ((AssistantStreamFrame.Started)frame.Value).AttemptId));
        Assert.Equal(
            ["assistant/attempt", "assistant/message"],
            setup.Frames
                .Where(static frame => frame.Value is AssistantStreamFrame.Ended)
                .Select(static frame => Assert.IsType<AssistantStreamOutcome.Committed>(
                    Assert.IsType<AssistantStreamFrame.Ended>(frame.Value).Outcome.Value).EventType)
                .ToList());
    }

    /// <summary>上游 `cancel.spec.ts:608／660`：被打断的尝试保留可见前缀、用量与终态重放状态。</summary>
    /// <remarks>
    /// <para>
    /// <b>三件事各自钉一条错法。</b> ① 前缀：已经收到的文本必须能交出去（上游断言
    /// `message.content` 是那段半截文本、`interrupted: true`）；② 用量：`usage` 帧在取消**之前**
    /// 到过，它必须跟着前缀一起结算；③ 重放状态：终态 `finish` 带的信封要原样留下
    /// （上游那条判据的名字就是 "retains terminal replay state when cancellation races the final chunk"）。
    /// </para>
    /// <para>
    /// <b>结束原因的默认值是 <c>stop</c>，这条也在这里判。</b> 上游 `get finish()` 是
    /// <c>assembler.finish</c>，而装配器在流里没报原因时给 <c>{kind: 'stop'}</c>——
    /// 不是"未知"。一个提前被打断、连 `finish` 帧都没收到的尝试，报出去的原因仍是 `stop`。
    /// </para>
    /// </remarks>
    [Fact]
    public void KeepsTheVisiblePrefixUsageAndTerminalReplayStateOfAnInterruptedAttempt()
    {
        var setup = new Harness(turn: 1, step: 1);
        var interrupted = setup.Attempt("terminal-cancel-replay", attempt: 1);

        interrupted.Start();
        interrupted.Push(new BlockStartChunk(0, ContentBlockTypes.Text));
        interrupted.Push(new TextDeltaChunk(0, "par"));
        interrupted.Push(new TextDeltaChunk(0, "tial"));

        // 只有空白的块不许出现在前缀里（上游那句话是 `block.text.trim() !== ''`）。
        interrupted.Push(new BlockStartChunk(1, ContentBlockTypes.Text));
        interrupted.Push(new TextDeltaChunk(1, "   "));

        // 工具调用也不许：中断**早于派发**，留下一条调用等于伪造一个不会有结果的结果。
        interrupted.Push(new BlockStartChunk(2, ContentBlockTypes.ToolCall));
        interrupted.Push(new ToolCallDeltaChunk(2, new ToolCallId("call-2"), "echo", "{\"value\":\"x\"}"));

        interrupted.Push(new UsageChunk(new TokenUsage(7, 4)));

        // 前缀只有那段非空文本；正对照是**最终装配**——它带全部三块，两个出口不是同一个。
        Assert.Equal([new TextBlock("partial")], interrupted.InterruptedBlocks());
        Assert.Equal(3, interrupted.Blocks().Count);
        Assert.Equal(new TokenUsage(7, 4), interrupted.Usage);
        Assert.Equal(FinishKinds.Stop, interrupted.Finish.Kind);
        Assert.Null(interrupted.ReplayState);

        var replayState = new ReplayEnvelope(new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "response" });
        var settled = setup.Attempt("terminal-cancel-replay", attempt: 2);
        settled.Push(new FinishChunk(StopFinish.Instance, replayState));

        Assert.Same(replayState, settled.ReplayState);
    }

    private static int Revision(AssistantStreamFrame frame) => frame.Value switch
    {
        AssistantStreamFrame.Started started => started.Revision,
        AssistantStreamFrame.Delta delta => delta.Revision,
        AssistantStreamFrame.Ended ended => ended.Revision,
        _ => throw new InvalidOperationException("unexpected frame shape"),
    };

    /// <summary>一次装配：一个共享的帧序号计数器 ＋ 一条帧日志 ＋ 固定时钟。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <remarks>
    /// <b>计数器是共享的、日志是共享的</b>：这正是"一个代理的两条尝试"在真实驱动器里的样子
    /// ——帧序号属于代理生命周期，不属于某一次尝试。
    /// </remarks>
    private sealed class Harness(long turn, long step)
    {
        private int _revision;

        /// <summary>按发射顺序记下的帧。</summary>
        public List<AssistantStreamFrame> Frames { get; } = [];

        /// <summary>造一次尝试（序号计数器由这个夹具统一发号）。</summary>
        /// <param name="sessionId">会话身份（只进 attemptId）。</param>
        /// <param name="attempt">第几次尝试。</param>
        /// <returns>新尝试。</returns>
        public AssistantStreamAttempt Attempt(string sessionId, long attempt) =>
            new(
                new SessionId(sessionId),
                attempt,
                () => ++_revision,
                turn,
                step,
                frame =>
                {
                    lock (Frames)
                    {
                        Frames.Add(frame);
                    }
                },
                new FixedClock());

        /// <summary>固定时钟：时间戳可逐字判，而且能证明两处用的是**同一份**快照。</summary>
        /// <remarks>这个类只读时间，不等时间——<see cref="DelayAsync"/> 直接完成，
        /// 于是"某条路径偷偷 sleep 了"会立刻暴露成判据变快而不是变慢。</remarks>
        private sealed class FixedClock : IClock
        {
            /// <inheritdoc />
            public DateTimeOffset UtcNow => FixedNow;

            /// <inheritdoc />
            public TimeSpan MonotonicNow => TimeSpan.Zero;

            /// <inheritdoc />
            public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellation = default) =>
                ValueTask.CompletedTask;
        }
    }
}
