namespace Dsh.Desktop;

using Avalonia;
using TKCode.Arc;

/// <summary>
/// 桌面宿主入口（`C396` / P1）。
/// </summary>
/// <remarks>
/// <b>P1 只验证一件事：这条路线的依赖链在 AOT 下发布得出去。</b> 界面刻意是空壳——
/// 真正的竖切（挂核心、跑一条会话）在 P2，那时才知道"投影层"要多少工作量。
/// </remarks>
internal static class Program
{
    // Avalonia 要求这个初始化方法保持这个名字与签名：XAML 设计器与 AOT 裁剪都靠它定位。
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    /// <summary>装配 Avalonia 与 Arc 控件/主题。</summary>
    /// <returns>应用构建器。</returns>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseArc(arc => arc
                .UseArcControls()
                .WithTheme(theme => theme
                    .Appearance(ArcAppearance.System)
                    .Accent(ArcAccentPreset.Neutral)));
}
