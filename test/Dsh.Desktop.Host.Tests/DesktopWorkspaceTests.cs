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

    [Fact]
    public async Task T2396ASessionWithAPersistenceRootLandsItsLogOnDisk()
    {
        using var fixture = FileSystemFixture.Create("dsh-persist");
        // 持久化根**必须独立于工作区**：日志是应用私有数据，不该混进用户项目。
        var root = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-sessions-{Guid.NewGuid():N}");
        var adapter = new TurnAdapter();

        var state = DesktopBoot.RunWorkspace(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", adapter)],
                PersistenceRoot = root,
            },
            provider: "mock",
            model: "mock");

        Assert.False(state.Status.HasError);
        await state.Workspace!.Current.SendAsync("one");

        // 日志是**应用私有数据**，落在持久化根而不是工作区里。
        // ⚠️ 后端写盘时会先落 `.tmp` 并独占打开；读它会在 Windows 上抛 IOException。
        //    只认**定稿的** `.jsonl`，并对瞬时锁做有界重试。
        static bool HasTurnStart(string file)
        {
            try
            {
                return File.ReadAllText(file).Contains("turn/start", StringComparison.Ordinal);
            }
            catch (IOException)
            {
                return false;
            }
        }

        string[] files = [];
        for (var attempt = 0; attempt < 100; attempt++)
        {
            files = Directory.Exists(root)
                ? Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories)
                : [];
            if (files.Length > 0 && files.Any(HasTurnStart))
            {
                break;
            }

            await Task.Delay(20);
        }

        Assert.NotEmpty(files);
        Assert.Contains(files, HasTurnStart);
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.jsonl", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task T2397ReopeningRestoresTheTimelineWithoutCallingTheModelAgain()
    {
        using var fixture = FileSystemFixture.Create("dsh-restore");
        var workspaceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-restore-{Guid.NewGuid():N}");
        var firstAdapter = new TurnAdapter();

        var first = DesktopBoot.RunWorkspace(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", firstAdapter)],
                PersistenceRoot = workspaceRoot,
            },
            provider: "mock",
            model: "mock");
        Assert.False(first.Status.HasError);
        await first.Workspace!.Current.SendAsync("one");

        // 落盘是有界的异步收尾：等到定稿日志真出现再"关掉进程"。
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var files = Directory.Exists(workspaceRoot)
                ? Directory.GetFiles(workspaceRoot, "*.jsonl", SearchOption.AllDirectories)
                : [];
            if (files.Length > 0 && files.Any(file =>
                    File.ReadAllText(file).Contains("turn/start", StringComparison.Ordinal)))
            {
                break;
            }

            await Task.Delay(20);
        }

        // "关掉进程"：先收掉前一个 fiber 的写句柄，否则恢复会被所有权闸门拒绝。
        await first.Workspace!.DisposeAsync();

        // 第二次启动：假模型会**记账**，重开时一次都不该被调用。
        var secondAdapter = new GuardedAdapter();
        var second = DesktopBoot.RunWorkspace(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", secondAdapter)],
                PersistenceRoot = workspaceRoot,
            },
            provider: "mock",
            model: "mock");
        Assert.False(second.Status.HasError, second.Status.Error);

        var restored = second.Workspace!;
        Assert.Equal(["session-1"], restored.SessionIds());
        var timeline = restored.Current.Events();
        Assert.Contains(timeline, e => e is DesktopTurnEvent.TextDelta { Text: "one" });
        Assert.Contains(timeline, e => e is DesktopTurnEvent.Completed);
        Assert.Empty(secondAdapter.Calls);

        // 恢复出来的会话还能继续发消息（复用同一条核心会话）。
        await restored.Current.SendAsync("two");
        Assert.Single(secondAdapter.Calls);
    }

    /// <summary>记录每次调用的假模型；重开阶段必须零调用。</summary>
    private sealed class GuardedAdapter : LlmAdapter
    {
        /// <summary>已经发生的调用。</summary>
        public List<string> Calls { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            Calls.Add("called");
            yield return new TextDeltaChunk(0, "fresh");
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
