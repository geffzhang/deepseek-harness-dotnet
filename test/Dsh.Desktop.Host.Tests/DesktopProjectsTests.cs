namespace Dsh.Desktop.Host.Tests;

using Dsh.Ai;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 项目切换（P3f）：项目是会话的分组；切项目只是换当前工作区，事件绝不合并。
/// </summary>
public sealed class DesktopProjectsTests
{
    [Fact]
    public async Task T2398ProjectsKeepTheirOwnSessionTimelines()
    {
        using var fixture = FileSystemFixture.Create("dsh-projects");
        var adapter = new TurnAdapter();

        var state = DesktopBoot.RunProjects(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] },
            provider: "mock",
            model: "mock");
        Assert.False(state.Status.HasError, state.Status.Error);

        var projects = state.Projects!;
        Assert.Equal(["project-1"], projects.ProjectIds());
        Assert.Equal(["session-1"], projects.Current.Workspace.SessionIds());

        await projects.Current.Workspace.Current.SendAsync("one");
        var second = projects.Create();
        Assert.Equal(["project-1", "project-2"], projects.ProjectIds());
        // ⚠️ 前缀隔离：两个项目都从 session-1 起，但桌面身份不能撞。
        Assert.Equal(["project-2-session-1"], second.Workspace.SessionIds());
        await second.Workspace.Current.SendAsync("two");

        Assert.Contains(
            projects.Switch("project-1").Workspace.Current.Events(),
            e => e is DesktopTurnEvent.TextDelta { Text: "one" });
        Assert.DoesNotContain(
            projects.Current.Workspace.Current.Events(),
            e => e is DesktopTurnEvent.TextDelta { Text: "two" });

        Assert.Same(second, projects.Switch("project-2"));
        Assert.Throws<KeyNotFoundException>(() => projects.Switch("missing"));
    }

    private sealed class TurnAdapter : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            var text = "?";
            foreach (var message in options.Messages)
            {
                foreach (var block in message.Content)
                {
                    if (block is TextBlock candidate && candidate.Text is "one" or "two")
                    {
                        text = candidate.Text;
                    }
                }
            }

            yield return new TextDeltaChunk(0, text);
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
