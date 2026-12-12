namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Ai;
using Dsh.Desktop.Host;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 真机走查的等价判据（§704）：走**真实窗口的真实输入框与发送按钮事件**，
/// 而不是直接调 `DesktopSession.SendAsync`——后者绕过了 UI 这一层。
/// </summary>
public sealed class SendThroughMainWindowTests
{
    [AvaloniaFact]
    public async Task T2404TypingAndClickingSendRendersBothSidesOfTheTimeline()
    {
        using var fixture = FileSystemFixture.Create("dsh-ui-send");
        var persistenceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-catalog-{Guid.NewGuid():N}");
        var state = DesktopBoot.RunProjects(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", new EchoAdapter())],
                PersistenceRoot = persistenceRoot,
            },
            provider: "mock",
            model: "mock");
        Assert.False(state.Status.HasError, state.Status.Error);

        var window = new MainWindow(state.Status, null, null, state.Projects);
        var input = window.FindControl<TextBox>("Input")!;
        var send = window.FindControl<Button>("SendButton")!;
        var timeline = window.FindControl<StackPanel>("Timeline")!;

        // 等价于人在输入框敲字后点发送：赋值 + 触发同一个 Click 事件。
        input.Text = "你好，仿真服务";
        send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // OnSend 是 async void：轮询真实渲染结果，而不是猜一个固定时延。
        var deadline = DateTime.UtcNow.AddSeconds(15);
        string rendered;
        do
        {
            rendered = string.Join("\n", timeline.Children.OfType<Avalonia.Controls.TextBlock>().Select(TextOf));
            if (rendered.Contains("hello from mock", StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(50);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Contains("你好，仿真服务", rendered, StringComparison.Ordinal);
        Assert.Contains("hello from mock", rendered, StringComparison.Ordinal);
        Assert.Equal(string.Empty, input.Text);
        Task.Run(() => state.Projects!.DisposeAsync()).GetAwaiter().GetResult();
    }

    [AvaloniaFact]
    public async Task T2501TimelineAppendsStreamingDeltaBeforeTheTurnEnds()
    {
        using var fixture = FileSystemFixture.Create("dsh-ui-streaming");
        var persistenceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-catalog-{Guid.NewGuid():N}");
        var adapter = new GatedAdapter();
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

        var window = new MainWindow(state.Status, null, null, state.Projects);
        var input = window.FindControl<TextBox>("Input")!;
        var send = window.FindControl<Button>("SendButton")!;
        var timeline = window.FindControl<StackPanel>("Timeline")!;

        input.Text = "逐步显示";
        send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        await WaitForTextAsync(timeline, "模型：early");
        var streamRow = timeline.Children.OfType<Avalonia.Controls.TextBlock>()
            .Single(block => TextOf(block).Contains("early", StringComparison.Ordinal));
        Assert.Contains("stream", streamRow.Name, StringComparison.Ordinal);
        Assert.DoesNotContain("完成", Rendered(timeline), StringComparison.Ordinal);

        adapter.Release();
        await WaitForTextAsync(timeline, "完成");

        // 增量更新保留同一个 TextBlock，而不是回合结束后整表重建。
        Assert.Same(
            streamRow,
            timeline.Children.OfType<Avalonia.Controls.TextBlock>()
                .Single(block => TextOf(block).Contains("early", StringComparison.Ordinal)));
        Task.Run(() => state.Projects!.DisposeAsync()).GetAwaiter().GetResult();
    }

    private static string Rendered(StackPanel timeline) =>
        string.Join("\n", timeline.Children.OfType<Avalonia.Controls.TextBlock>().Select(TextOf));

    private static string TextOf(Avalonia.Controls.TextBlock block)
    {
        var runs = block.Inlines?.OfType<Run>().ToArray();
        return runs is { Length: > 0 }
            ? string.Concat(runs.Select(run => run.Text))
            : block.Text ?? string.Empty;
    }

    private static async Task WaitForTextAsync(StackPanel timeline, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        string rendered;
        do
        {
            rendered = Rendered(timeline);
            if (rendered.Contains(expected, StringComparison.Ordinal)) return;
            await Task.Delay(50);
        }
        while (DateTime.UtcNow < deadline);

        throw new TimeoutException($"timeline did not contain {expected}: {rendered}");
    }

    private sealed class GatedAdapter : LlmAdapter
    {
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.TrySetResult();

        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, "early");
            await _release.Task;
            yield return new BlockEndChunk(0, new Dsh.Ai.TextBlock("early"));
            yield return new FinishChunk(StopFinish.Instance);
        }
    }

    private sealed class EchoAdapter : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield return new TextDeltaChunk(0, "hello from mock");
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
