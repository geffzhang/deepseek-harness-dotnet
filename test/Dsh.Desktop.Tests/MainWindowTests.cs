namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dsh.Desktop.Host;

/// <summary>
/// 主窗口的两种渲染（`C398`）：成功摊开工作区与工具，失败**只**给原因。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么值得单独判。</b> 失败时若只藏原因、不藏另外两行，一个失败的启动会顶着
/// "工作区: (空)"的残影——那看起来像"启动成功但路径是空的"，排查方向会指向 `fs` 而不是参数。
/// 这类"半藏"用肉眼几乎看不出来，而两行 `IsVisible` 就钉住了。
/// </para>
/// <para>
/// <b>不吃 <c>Context</c>，只吃 <see cref="DesktopStatus"/>。</b> 这条窄口是本片特意留的：
/// 判据不必装核心，于是它只测"值摆得对不对"，不测"核心装得对不对"（后者在
/// `Dsh.Desktop.Host.Tests`）。两件事分开判，红的时候才知道该看哪边。
/// </para>
/// </remarks>
public sealed class MainWindowTests
{
    [AvaloniaFact]
    public void T2377TheSuccessfulBranchShowsTheWorkspaceAndEveryToolName()
    {
        var window = new MainWindow(new DesktopStatus(
            "/tmp/ws",
            ["edit", "read", "write"],
            Error: null));

        var headline = window.FindControl<TextBlock>("Headline")!;
        var workspace = window.FindControl<TextBlock>("WorkspaceText")!;
        var tools = window.FindControl<TextBlock>("ToolsText")!;
        var error = window.FindControl<TextBlock>("ErrorText")!;

        Assert.Contains("/tmp/ws", workspace.Text!, StringComparison.Ordinal);
        Assert.True(workspace.IsVisible);

        // 三个名字都要出现，且带上数目——"数目对而名字错"同样是模型用不了的表。
        foreach (var name in new[] { "edit", "read", "write" })
        {
            Assert.Contains(name, tools.Text!, StringComparison.Ordinal);
        }

        Assert.Contains("3", tools.Text!, StringComparison.Ordinal);
        Assert.True(tools.IsVisible);

        // 成功那一支**不留**错误行。
        Assert.False(error.IsVisible);
        Assert.DoesNotContain("没装起来", headline.Text!, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void T2378TheFailedBranchShowsOnlyTheReasonAndLeavesNoResidue()
    {
        var window = new MainWindow(DesktopStatus.Failed("ArgumentException: workspace must be an absolute path"));

        var headline = window.FindControl<TextBlock>("Headline")!;
        var workspace = window.FindControl<TextBlock>("WorkspaceText")!;
        var tools = window.FindControl<TextBlock>("ToolsText")!;
        var error = window.FindControl<TextBlock>("ErrorText")!;

        // 原因要**原样**显示（含异常类型名）：用户抄得下来才有排查起点。
        Assert.Contains("ArgumentException", error.Text!, StringComparison.Ordinal);
        Assert.True(error.IsVisible);

        // 另外两行**既不显示也不带残字**。只判 `IsVisible` 会放过"藏着但文本还在"的实现，
        // 而那在换主题/换模板时会以另一种方式露出来。
        Assert.False(workspace.IsVisible);
        Assert.Equal(string.Empty, workspace.Text);
        Assert.False(tools.IsVisible);
        Assert.Equal(string.Empty, tools.Text);

        // 标题要说出"核心没装起来"——失败绝不能看起来像成功。
        Assert.Contains("没装起来", headline.Text!, StringComparison.Ordinal);
    }
}
