namespace Dsh.Desktop.Host.Tests;

using Dsh.Ai;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 桌面会话（`C399` / P2.3）：第一句话才建代理，多轮之间时间线不重不漏。
/// </summary>
/// <remarks>
/// <para>
/// **判的是哪一类错。** `DesktopTurnRunner.Events()` 返回的是"这一轮起至今"的全部事件，
/// 而不是增量；若会话把它整份并进时间线，第二句之后第一句会再出现一次——
/// 用户看到的是"我问一句它答了两遍"，而级联看起来完全正常。
/// </para>
/// </remarks>
public sealed class DesktopSessionTests
{
    [Fact]
    public async Task T2383TwoTurnsAccumulateWithoutReplayingTheFirstOne()
    {
        using var fixture = FileSystemFixture.Create("dsh-session");
        var adapter = new EchoAdapter();

        var state = DesktopBoot.RunSession(
            [DesktopBoot.WorkspaceArgument, fixture.Root, DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] },
            provider: "mock",
            model: "mock");

        Assert.False(state.Status.HasError);
        var session = state.Session ?? throw new InvalidOperationException("successful boot has no session");
        Assert.Empty(session.Events()); // 启动时不建代理 ⇒ 时间线没有开机噪声

        await session.SendAsync("one");
        var first = session.Events();
        Assert.Contains(first, e => e is DesktopTurnEvent.TextDelta { Text: "one" });
        Assert.Contains(first, e => e is DesktopTurnEvent.Completed);
        var firstTexts = first.OfType<DesktopTurnEvent>().Count(e => e is DesktopTurnEvent.TextDelta);

        await session.SendAsync("two");
        var both = session.Events();

        // 第二轮只追加新增的：第一轮的文本恰好出现一次。
        Assert.Equal(2 * firstTexts, both.OfType<DesktopTurnEvent>().Count(e => e is DesktopTurnEvent.TextDelta));
        Assert.Single(both, e => e is DesktopTurnEvent.TextDelta { Text: "one" });
        Assert.Single(both, e => e is DesktopTurnEvent.TextDelta { Text: "two" });
        Assert.Equal(2, both.Count(e => e is DesktopTurnEvent.StreamStarted));

        // 同一个会话复用同一个代理：模型调用次数为两轮 × 一趟。
        Assert.Equal(2, adapter.Calls);
    }

    /// <summary>每趟吐一段固定文本的假模型（第二轮按序号换字）。</summary>
    private sealed class EchoAdapter : LlmAdapter
    {
        private int _calls;

        /// <summary>调用次数。</summary>
        public int Calls => _calls;

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            var text = _calls++ == 0 ? "one" : "two";
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, text);
            yield return new BlockEndChunk(0, new TextBlock(text));
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
