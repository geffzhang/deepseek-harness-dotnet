namespace Dsh.Desktop;

using Avalonia;
using Dsh.Desktop.Host;
using TKCode.Arc;

/// <summary>
/// 桌面宿主入口（`C396` / P2.1）。
/// </summary>
/// <remarks>
/// <para>
/// <b>核心在 Avalonia 起来之前装好。</b> 顺序不能反：boot 是同步阻塞的（`GetAwaiter().GetResult()`），
/// 而它跑在 UI 线程的同步上下文建立**之前**，所以不会有死锁风险；反过来把 boot 塞进
/// `OnFrameworkInitializationCompleted` 才是那个经典的死锁形状。
/// </para>
/// <para>
/// <b>启动失败也要起界面。</b> "双击没反应"是最难查的形态——失败会被渲染成窗口里的一条原因。
/// </para>
/// </remarks>
internal static class Program
{
    // Avalonia 要求这个初始化方法保持这个名字与签名：XAML 设计器与 AOT 裁剪都靠它定位。
    [STAThread]
    public static int Main(string[] args)
    {
        // 自检模式（`--boot-check <file>`）：装一次核心、写结果、退出，不起界面。
        // 这是 AOT 车道唯一能证明的事——"编译得过"不等于"产物装得起来"。
        if (DesktopBoot.BootCheckPath(args) is { } probe)
        {
            return DesktopBoot.Check(args, probe);
        }

        // 工具自检（`--tool-check <file>`）：在 AOT 产物上真跑 read/write/edit。
        // `--boot-check` 只证明核心装得起来，裁剪掉的成员可能要到工具执行时才炸。
        if (DesktopBoot.ToolCheckPath(args) is { } toolProbe)
        {
            return DesktopBoot.ToolCheck(args, toolProbe);
        }

        if (DesktopBoot.LlmCheckPath(args) is { } llmProbe)
        {
            return DesktopBoot.LlmCheck(args, llmProbe);
        }

        var boot = DesktopBoot.RunProjects(args);
        BuildAvaloniaApp(boot, DesktopBoot.ConfigOf(args)).StartWithClassicDesktopLifetime(args);
        return 0;
    }

    /// <summary>装配 Avalonia 与 Arc 控件/主题（XAML 设计器与 AOT 都按这个名字找它）。</summary>
    /// <returns>应用构建器。</returns>
    /// <remarks>设计器里没有核心状态可显示，给一支"未启动"的失败态——比伪造成功更不容易误导。</remarks>
    public static AppBuilder BuildAvaloniaApp() =>
        BuildAvaloniaApp(new DesktopBootState(
            DesktopStatus.Failed("designer preview: the core is not booted"), Session: null));

    /// <summary>把一份多会话工作区交给应用（P3a）。</summary>
    /// <param name="boot">启动状态＋工作区。</param>
    /// <returns>应用构建器。</returns>
    public static AppBuilder BuildAvaloniaApp(DesktopWorkspaceState boot) =>
        AppBuilder.Configure(() => new App
        {
            Status = boot.Status,
            Workspace = boot.Workspace,
        })
        .UsePlatformDetect()
        .UseArc(arc => arc
            .UseArcControls()
            .WithTheme(theme => theme
                .Appearance(ArcAppearance.System)
                .Accent(ArcAccentPreset.Neutral)));

    /// <summary>把一份带项目集合的启动交给应用（P3f）。</summary>
    /// <param name="boot">启动状态＋项目集合。</param>
    /// <returns>应用构建器。</returns>
    public static AppBuilder BuildAvaloniaApp(DesktopProjectsState boot, string? configPath = null) =>
        AppBuilder.Configure(() => new App
        {
            Status = boot.Status,
            Projects = boot.Projects,
            ConfigPath = configPath ?? DesktopBoot.DefaultConfigPath(),
        })
        .UsePlatformDetect()
        .UseArc(arc => arc
            .UseArcControls()
            .WithTheme(theme => theme
                .Appearance(ArcAppearance.System)
                .Accent(ArcAccentPreset.Neutral)));

    /// <summary>装配 Avalonia，并把这一份启动状态与会话交给应用。</summary>
    /// <param name="boot">启动状态＋会话。</param>
    /// <returns>应用构建器。</returns>
    /// <remarks>
    /// <b>用工厂重载而不是 <c>Configure&lt;App&gt;()</c>：</b> 后者要求无参构造，而状态得从
    /// <see cref="Main"/> 传进来。走工厂等于把"这一次启动的状态"变成应用对象的构造输入，
    /// 而不是一个可写的静态字段——静态字段在 AOT 与多实例下都更难推理。
    /// </remarks>
    public static AppBuilder BuildAvaloniaApp(DesktopBootState boot) =>
        AppBuilder.Configure(() => new App { Status = boot.Status, Session = boot.Session })
            .UsePlatformDetect()
            .UseArc(arc => arc
                .UseArcControls()
                .WithTheme(theme => theme
                    .Appearance(ArcAppearance.System)
                    .Accent(ArcAccentPreset.Neutral)));
}
