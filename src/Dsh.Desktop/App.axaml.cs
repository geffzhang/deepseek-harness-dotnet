namespace Dsh.Desktop;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Dsh.Desktop.Host;

/// <summary>应用对象：把这一份启动状态挂到主窗口上。</summary>
public sealed partial class App : Application
{
    /// <summary>这一次启动的状态（由 <see cref="Program.BuildAvaloniaApp(DesktopStatus)"/> 传入）。</summary>
    /// <remarks>
    /// <b>只有一支来源。</b> 写成"可空 + 窗口自己再判一次"会让"没设置"变成第三种状态，
    /// 而那种状态没有任何判据会覆盖它——缺省值给成一支明确的失败态，界面至少说得出原因。
    /// </remarks>
    public DesktopStatus Status { get; init; } =
        DesktopStatus.Failed("the desktop app was started without a core boot");

    /// <summary>这一次启动的会话；失败启动时为 <see langword="null"/>。</summary>
    public DesktopSession? Session { get; init; }

    /// <summary>这一次启动的多会话工作区；给了它窗口就显示会话切换。</summary>
    public DesktopWorkspace? Workspace { get; init; }

    /// <summary>这一次启动的项目集合；给了它窗口就显示项目切换。</summary>
    public DesktopProjects? Projects { get; init; }

    /// <summary>这一次启动使用的桌面配置文件路径（设置 UI 的读写目标）。</summary>
    public string ConfigPath { get; init; } = DesktopBoot.DefaultConfigPath();

    /// <inheritdoc />
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(Status, Session, Workspace, Projects);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
