namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Ai;
using Dsh.Desktop.Host;
using Dsh.TestSupport.Fixtures;

/// <summary>项目选择器的两支（P3f）：列出项目、新建项目后会话列表随之整组换掉。</summary>
public sealed class ProjectPickerTests
{
    [AvaloniaFact]
    public void T2399TheProjectPickerSwitchesTheWholeSessionList()
    {
        using var fixture = FileSystemFixture.Create("dsh-ui-projects");
        var persistenceRoot = Path.Combine(
            Path.GetDirectoryName(fixture.Root)!, $"dsh-catalog-{Guid.NewGuid():N}");
        var state = DesktopBoot.RunProjects(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", new NoopAdapter())],
                PersistenceRoot = persistenceRoot,
            },
            provider: "mock",
            model: "mock");
        Assert.False(state.Status.HasError);

        var projects = state.Projects!;
        var window = new MainWindow(state.Status, null, null, projects);
        var projectPicker = window.FindControl<ComboBox>("ProjectPicker")!;
        var sessionPicker = window.FindControl<ComboBox>("SessionPicker")!;

        Assert.Equal(["project-1"], projectPicker.ItemsSource!.Cast<string>().ToArray());
        Assert.Equal(["project-1-session-1"], sessionPicker.ItemsSource!.Cast<string>().ToArray());

        window.FindControl<Button>("NewProjectButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(["project-1", "project-2"], projectPicker.ItemsSource!.Cast<string>().ToArray());
        Assert.Equal("project-2", projectPicker.SelectedItem);
        Assert.Equal("project-2", projects.CurrentId);
        // ⚠️ 整组换掉，而不是把两个项目里同名的 session-1 并排显示。
        Assert.Equal(["project-2-session-1"], sessionPicker.ItemsSource!.Cast<string>().ToArray());

        // 改名与删除走同一条 catalog 写盘路径；界面必须把名字显示出来才算改过。
        var nameText = window.FindControl<Avalonia.Controls.TextBlock>("ProjectNameText")!;
        window.FindControl<TextBox>("ProjectNameInput")!.Text = "珠江项目";
        window.FindControl<Button>("RenameProjectButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("项目：珠江项目", nameText.Text);

        window.FindControl<Button>("DeleteProjectButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["project-1"], projectPicker.ItemsSource!.Cast<string>().ToArray());
        Assert.Equal("项目：默认项目", nameText.Text);
        // ⚠️ Avalonia 的 UI 线程上直接 DisposeAsync fiber 会挂住测试收尾，
        //    挪到后台线程做；宿主侧 T2400 已单独验过拆卸与重开。
        Task.Run(() => projects.DisposeAsync()).GetAwaiter().GetResult();
    }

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
