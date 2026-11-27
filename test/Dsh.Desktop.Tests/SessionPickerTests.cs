namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Ai;
using Dsh.Desktop.Host;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 会话选择器的两支（P3a）：列出会话、新建并切过去。
/// </summary>
/// <remarks>
/// 这里**不发消息**（那由宿主侧 T2394 判），只判"值摆得对不对"：
/// 选择器里的身份与工作区的 `CurrentId` 必须一致——否则界面显示 A、消息发给 B。
/// </remarks>
public sealed class SessionPickerTests
{
    [AvaloniaFact]
    public void T2395ThePickerListsSessionsAndNewSessionSwitchesToIt()
    {
        using var fixture = FileSystemFixture.Create("dsh-ui-workspace");
        var state = DesktopBoot.RunWorkspace(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", new NoopAdapter())],
            },
            provider: "mock",
            model: "mock");
        Assert.False(state.Status.HasError);

        var workspace = state.Workspace!;
        var window = new MainWindow(state.Status, null, workspace);
        var picker = window.FindControl<ComboBox>("SessionPicker")!;

        Assert.True(picker.IsVisible);
        Assert.Equal(["session-1"], picker.ItemsSource!.Cast<string>().ToArray());
        Assert.Equal("session-1", picker.SelectedItem);

        window.FindControl<Button>("NewSessionButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(["session-1", "session-2"], picker.ItemsSource!.Cast<string>().ToArray());
        Assert.Equal("session-2", picker.SelectedItem);
        Assert.Equal("session-2", workspace.CurrentId);
    }

    /// <summary>判据不发消息，给一个永不被调用的假模型。</summary>
    private sealed class NoopAdapter : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield return new TextDeltaChunk(0, "unused");
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
