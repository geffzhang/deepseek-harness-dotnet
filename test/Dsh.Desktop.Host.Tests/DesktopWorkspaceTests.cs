namespace Dsh.Desktop.Host.Tests;

using Dsh.Ai;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 多会话工作区（P3a）：切换只是"选哪个"，**事件绝不合并、绝不串台**。
/// </summary>
/// <remarks>
/// 每个会话有自己的代理与 runner，实时帧按 agent 引用相等过滤。
/// 若少了一层过滤，A 发出的文本会出现在 B 的时间线里——那比空白更难查，
/// 因为两边看起来都"有回复"。
/// </remarks>
public sealed class DesktopWorkspaceTests
{
    [Fact]
    public async Task T2394TwoSessionsKeepTheirOwnTimelinesAndSwitchBack()
    {
        using var fixture = FileSystemFixture.Create("dsh-workspace");
        var adapter = new TurnAdapter();

        var boot = DesktopBoot.RunWorkspace(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] },
            provider: "mock",
            model: "mock");

        Assert.False(boot.Status.HasError);
        var workspace = boot.Workspace
            ?? throw new InvalidOperationException("successful boot has no workspace");

        Assert.Equal(["session-1"], workspace.SessionIds());
        var first = workspace.Current;

        await first.SendAsync("one");
        var second = workspace.Create();
        Assert.Equal(["session-1", "session-2"], workspace.SessionIds());
        Assert.Equal("session-2", workspace.CurrentId);

        await second.SendAsync("two");

        // 两条时间线各自只有自己那一句（串台的典型症状是两边都出现两句）。
        Assert.Single(first.Events(), e => e is DesktopTurnEvent.TextDelta { Text: "one" });
        Assert.DoesNotContain(first.Events(), e => e is DesktopTurnEvent.TextDelta { Text: "two" });
        Assert.Single(second.Events(), e => e is DesktopTurnEvent.TextDelta { Text: "two" });
        Assert.DoesNotContain(second.Events(), e => e is DesktopTurnEvent.TextDelta { Text: "one" });

        Assert.Same(first, workspace.Switch("session-1"));
        Assert.Equal("session-1", workspace.CurrentId);
        Assert.Throws<KeyNotFoundException>(() => workspace.Switch("missing"));
    }

    /// <summary>每趟吐一段文本的假模型（文本取自参数里的第一条消息）。</summary>
    private sealed class TurnAdapter : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            var text = ExtractText(options);
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, text);
            yield return new BlockEndChunk(0, new TextBlock(text));
            yield return new FinishChunk(StopFinish.Instance);
        }

        private static string ExtractText(GenerateOptions options)
        {
            foreach (var message in options.Messages)
            {
                foreach (var block in message.Content)
                {
                    if (block is TextBlock text && text.Text is "one" or "two")
                    {
                        return text.Text;
                    }
                }
            }

            return "?";
        }
    }
}
