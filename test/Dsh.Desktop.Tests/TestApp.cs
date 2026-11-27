using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Dsh.Desktop.Host;
using Xunit;

// 每个测试在自己的 UI 线程上跑，串行（Avalonia 只有一个 UI 线程）。
[assembly: AvaloniaTestApplication(typeof(Dsh.Desktop.Tests.TestApp))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Dsh.Desktop.Tests;

/// <summary>
/// headless 平台的宿主（`C398`）：真的 Avalonia 应用，但不弹窗、不画到屏幕。
/// </summary>
/// <remarks>
/// <para>
/// <b>它跑的是 `Program.BuildAvaloniaApp`，不是另搭一个构建器。</b> 判据要是走另一条装配，
/// 测的就是"测试自己的那份配置"，而不是"应用启动时的那份"——那条缝里能藏住所有的接线错误
/// （少挂主题、少装控件库）。
/// </para>
/// <para>
/// <b>状态给一支失败态。</b> 判据自己构造 <see cref="DesktopStatus"/> 交给窗口，
/// 不在这里装核心——headless 线程上跑真装配会把"界面渲染"和"核心装配"两件事搅在一起，
/// 而后者已经由 `Dsh.Desktop.Host.Tests` 判过了。
/// </para>
/// </remarks>
public static class TestApp
{
    /// <summary>构建 headless 应用（签名由 `AvaloniaTestApplication` 约定）。</summary>
    /// <returns>应用构建器。</returns>
    public static AppBuilder BuildAvaloniaApp() =>
        Program.BuildAvaloniaApp(new DesktopBootState(
            DesktopStatus.Failed("headless tests build their own status"), Session: null))
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
}
