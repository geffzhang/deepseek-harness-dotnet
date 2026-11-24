namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Json;

/// <summary>
/// 从会话反推回放脚本的判据（§621）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是 keyless 重放的地基：</b>把"当时每轮吐了什么"从会话日志捞出来，
/// 之后就能在没有网络、没有 API key 的情况下反复重放同一个场景。
/// </para>
/// <para>
/// <b>这组判据的重心在两条容易被"优化"掉的规则：</b>
/// ①一条没有 <c>finish</c> 的流**必须拒绝**（静默跳过会让重放得到一条永不结束的流）；
/// ②同一 turn/step 上的多次尝试**必须各占一条**（去重会让重试场景少一条）。
/// </para>
/// </remarks>
public sealed class ReplayScriptDerivationTests
{
    private static AssistantStreamRecord[] Finished(params string[] texts)
    {
        // ⚠️ 间隔数必须恒为**成员数减一**。1 个成员配 0 个间隔；
        //    配错会被展开器的形状校验当场拒（§620 的判据也是这么抓我的）。
        var members = texts.Length == 0 ? ["a"] : texts;
        var intervals = Enumerable.Repeat(1L, members.Length - 1).ToArray();
        return
        [
            new TextChunksRecord(0, 0, intervals, members),
            new RawChunkRecord(members.Length + 1, new FinishChunk(new StopFinish())),
        ];
    }

    private static AssistantMessage Blank() =>
        new(new MessageId("amid"), [], new ModelMessageSource("deepseek", "chat"));

    private static AssistantMessageEvent Message(long seq, long turn, long step)
        => new(turn, step, Blank(), Finished("a"))
        {
            Seq = new SessionSeq(seq),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        };

    private static AssistantAttemptEvent Attempt(long seq, long turn, long step)
        => new(turn, step, Finished("b"))
        {
            Seq = new SessionSeq(seq),
            Time = 0,
        };

    [Fact]
    public void OneMessageBecomesOneScriptEntry()
    {
        var script = ReplayScriptDerivation.Derive([Message(0, 1, 1)]);

        Assert.Single(script);
    }

    [Fact]
    public void BothEventKindsContribute()
    {
        // ⚠️ 两条都要收：已提交的消息与失败/被重试的尝试都带流。
        //    只收一种会让重试场景的脚本少一条。
        var script = ReplayScriptDerivation.Derive([Message(0, 1, 1), Attempt(1, 1, 1)]);

        Assert.Equal(2, script.Count);
    }

    [Fact]
    public void RetriedAttemptsOnTheSameTurnAndStepEachGetAnEntry()
    {
        // ⚠️ **本片最要紧的一条。** 循环重试时同一 turn/step 上会有多次尝试。
        //    按 turn/step 去重会让"重试"这个场景少一条——而那一套测试要的正是那一条。
        var script = ReplayScriptDerivation.Derive(
        [
            Attempt(0, 1, 1),
            Attempt(1, 1, 1),
            Attempt(2, 1, 1),
        ]);

        Assert.Equal(3, script.Count);
    }

    [Fact]
    public void EntriesKeepSourceOrder()
    {
        var script = ReplayScriptDerivation.Derive([Message(0, 1, 1), Attempt(1, 2, 1)]);

        Assert.Equal(2, script.Count);
        // 第一条来自 Message（文本 "a"），第二条来自 Attempt（文本 "b"）。
        Assert.Equal("a", Assert.IsType<TextDeltaChunk>(Assert.IsType<ReplayEntry.ChunksEntry>(script[0]).Chunks[0]).Text);
        Assert.Equal("b", Assert.IsType<TextDeltaChunk>(Assert.IsType<ReplayEntry.ChunksEntry>(script[1]).Chunks[0]).Text);
    }

    [Fact]
    public void AStreamWithoutFinishIsRejected()
    {
        // ⚠️ 没有 finish = 当时那条流**是抛出去的**。重放它会得到一条永不结束的流，
        //    调用方会挂在那里。上游要求这种情况**手工补 override sidecar**，
        //    绝不能静默少一条。
        var broken = new AssistantMessageEvent(1, 1, Blank(), [
            new TextChunksRecord(0, 0, [], ["a"]),
        ])
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        };

        var error = Assert.Throws<InvalidOperationException>(
            () => ReplayScriptDerivation.Derive([broken]));

        Assert.Contains("ended without a finish chunk", error.Message, StringComparison.Ordinal);
        Assert.Contains("override", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRejectionNamesTheOffendingSeq()
    {
        // 诊断要能定位：只说"某条流没结束"在几十轮的会话里没法查。
        var broken = new AssistantAttemptEvent(1, 1, [new TextChunksRecord(0, 0, [], ["a"])])
        {
            Seq = new SessionSeq(7),
            Time = 0,
        };

        var error = Assert.Throws<InvalidOperationException>(
            () => ReplayScriptDerivation.Derive([broken]));

        Assert.Contains("seq 7", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EventsThatCarryNoStreamAreIgnored()
    {
        // ⚠️ **空流不等于"一次内容为空的调用"。** 把它塞进脚本会让后面每条
        //    都喂给错误的调用（整体错位一格）。
        var empty = new AssistantMessageEvent(1, 1, Blank(), [])
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        };
        var turnStart = new TurnStartEvent(1)
        {
            Seq = new SessionSeq(1),
            Time = 0,
        };

        Assert.Empty(ReplayScriptDerivation.Derive([empty, turnStart]));
    }

    [Fact]
    public void AnEmptySessionYieldsAnEmptyScript()
    {
        Assert.Empty(ReplayScriptDerivation.Derive([]));
    }

    [Fact]
    public void NullEventsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ReplayScriptDerivation.Derive(null!));
    }
}
