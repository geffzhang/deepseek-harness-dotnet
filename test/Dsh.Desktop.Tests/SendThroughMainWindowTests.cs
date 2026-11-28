namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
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
            rendered = string.Join("\n", timeline.Children.OfType<Avalonia.Controls.TextBlock>().Select(b => b.Text));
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
