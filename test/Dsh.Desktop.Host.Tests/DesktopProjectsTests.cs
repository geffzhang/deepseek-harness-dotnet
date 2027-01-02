namespace Dsh.Desktop.Host.Tests;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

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
        var persistenceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-catalog-{Guid.NewGuid():N}");

        var state = DesktopBoot.RunProjects(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", adapter)],
                PersistenceRoot = persistenceRoot,
            },
            provider: "mock",
            model: "mock");
        Assert.False(state.Status.HasError, state.Status.Error);

        var projects = state.Projects!;
        Assert.Equal(["project-1"], projects.ProjectIds());
        Assert.Equal(["project-1-session-1"], projects.Current.Workspace.SessionIds());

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
        await projects.DisposeAsync();
    }

    [Fact]
    public async Task T3348ApprovalDetailsFollowTheCurrentProjectAndSession()
    {
        using var fixture = FileSystemFixture.Create("dsh-project-details");
        var persistenceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-catalog-{Guid.NewGuid():N}");
        var adapter = new TurnAdapter();

        var state = DesktopBoot.RunProjects(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", adapter)],
                PersistenceRoot = persistenceRoot,
            },
            provider: "mock",
            model: "mock");
        Assert.False(state.Status.HasError, state.Status.Error);

        var projects = state.Projects!;
        var firstSession = projects.Current.Workspace.Current;

        // 接缝由聊天侧拥有：当前会话自己实现明细面（§1217 上游 ui-chat ApprovalCommand 的会话作用域）。
        var details = Assert.IsAssignableFrom<IDesktopApprovalDetails>(projects.Details);
        Assert.Same(firstSession, details);
        // 空会话没有聊天快照里的工具调用 ⇒ 没有明细（卡片只显示 headline 与动作行）。
        Assert.Null(details.DetailFor("call-1"));

        // 同一项目里切会话：接缝跟着当前会话换，旧会话的明细不留在窗口上。
        var created = projects.Current.Workspace.Create();
        Assert.Same(created, projects.Details);
        Assert.Same(firstSession, projects.Current.Workspace.Switch(firstSession.Id));
        Assert.Same(firstSession, projects.Details);

        // 切项目：接缝跟着新项目的当前会话走。
        var secondProject = await projects.CreateAsync();
        Assert.Same(secondProject.Workspace.Current, projects.Details);
        Assert.Same(secondProject, projects.Switch(secondProject.Id));
        Assert.Same(secondProject.Workspace.Current, projects.Details);

        await projects.DisposeAsync();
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

    [Fact]
    public async Task T2400EachProjectHasItsOwnWorkspaceRootAndTheCatalogSurvivesReopen()
    {
        using var fixture = FileSystemFixture.Create("dsh-project-roots");
        var persistenceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-catalog-{Guid.NewGuid():N}");
        var adapter = new TurnAdapter();

        DesktopProjectsState Boot() => DesktopBoot.RunProjects(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", adapter)],
                PersistenceRoot = persistenceRoot,
            },
            provider: "mock",
            model: "mock");

        var first = Boot();
        Assert.False(first.Status.HasError, first.Status.Error);
        var projects = first.Projects!;
        var original = projects.Current;
        var created = await projects.CreateAsync();

        // ⚠️ 两个项目必须是**物理上不同的根目录**；只靠 id 前缀过滤不算隔离。
        Assert.NotEqual(original.Root, created.Root);
        Assert.NotEqual(original.Boot.Workspace, created.Boot.Workspace);

        File.WriteAllText(Path.Combine(original.Root, "secret.txt"), "project-one-only");
        Assert.True(await CanReadAsync(original, "secret.txt"));
        Assert.False(await CanReadAsync(created, "secret.txt"));

        // 关掉再开：项目清单按 catalog 回来，两个项目仍是各自的根目录。
        await projects.DisposeAsync();
        var reopened = Boot();
        Assert.False(reopened.Status.HasError, reopened.Status.Error);
        Assert.Equal(["project-1", "project-2"], reopened.Projects!.ProjectIds());
        Assert.Equal(original.Root, reopened.Projects.Switch("project-1").Root);
        Assert.Equal(created.Root, reopened.Projects.Switch("project-2").Root);
        await reopened.Projects.DisposeAsync();
    }

    private static async Task<bool> CanReadAsync(DesktopProject project, string path)
    {
        var tools = project.Boot.Context.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException("tools is not mounted");
        var result = await tools.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId($"probe-{project.Id}"),
            "read",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["file_path"] = path },
            new AbortController().Signal));
        return result is ToolExecutionResult.Success;
    }

    [Fact]
    public async Task T2402RenameAndDeleteSurviveReopenAndIdsAreNotRecycled()
    {
        using var fixture = FileSystemFixture.Create("dsh-project-edit");
        var persistenceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-catalog-{Guid.NewGuid():N}");
        var adapter = new TurnAdapter();

        DesktopProjectsState Boot() => DesktopBoot.RunProjects(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", adapter)],
                PersistenceRoot = persistenceRoot,
            },
            provider: "mock",
            model: "mock");

        var first = Boot();
        Assert.False(first.Status.HasError, first.Status.Error);
        var projects = first.Projects!;

        await projects.RenameAsync("project-1", "颐康项目");
        var doomed = await projects.CreateAsync();
        await projects.DeleteAsync(doomed.Id);

        Assert.Equal(["project-1"], projects.ProjectIds());
        // ⚠️ 墓碑保留：删掉 project-2 后新建必须是 project-3，不能继承它的旧文件。
        Assert.Throws<InvalidOperationException>(
            () => projects.DeleteAsync("project-1").GetAwaiter().GetResult());
        await projects.DisposeAsync();

        var reopened = Boot();
        Assert.False(reopened.Status.HasError, reopened.Status.Error);
        Assert.Equal(["project-1"], reopened.Projects!.ProjectIds());
        Assert.Equal("颐康项目", reopened.Projects.Current.Name);
        var fresh = await reopened.Projects.CreateAsync();
        Assert.Equal("project-3", fresh.Id);
        await reopened.Projects.DisposeAsync();
    }
}
