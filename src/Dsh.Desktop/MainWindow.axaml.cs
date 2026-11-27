namespace Dsh.Desktop;

using Avalonia.Controls;
using Dsh.Desktop.Host;

/// <summary>主窗口：把核心的启动状态摊开给人看。</summary>
/// <remarks>
/// <para>
/// <b>它只认识 <see cref="DesktopStatus"/>，不认识 <c>Context</c>。</b> 界面显示什么因此
/// 能在"不起核心"的情况下被判据钉住——这条窄口是 P2.2 上视图模型之前唯一的结构约束。
/// </para>
/// <para>
/// <b>两个构造器都在用。</b> 无参那个是 Avalonia 的 XAML 预览器与 `new MainWindow()` 这类
/// 反序列化路径要的；给它一支明确的"未启动"失败态，而不是伪造一个成功的样子。
/// </para>
/// </remarks>
public sealed partial class MainWindow : Window
{
    /// <summary>建一个未启动状态的主窗口（XAML 预览器用）。</summary>
    public MainWindow()
        : this(DesktopStatus.Failed("preview: the core is not booted"))
    {
    }

    /// <summary>按一份启动状态建主窗口。</summary>
    /// <param name="status">核心的启动状态。</param>
    public MainWindow(DesktopStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        InitializeComponent();
        Apply(status);
    }

    /// <summary>把一份启动状态渲染到界面上。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <remarks>
    /// <b>两支分开写，不用"字段非空则显示"。</b> 失败那一支必须**同时**把成功那两行藏起来——
    /// 否则一个失败的启动会顶着"工作区: (空)"的残影，看起来像启动成功但路径是空的。
    /// </remarks>
    public void Apply(DesktopStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        WorkspaceText.Text = status.HasError ? string.Empty : $"工作区：{status.Workspace}";
        ToolsText.Text = status.HasError
            ? string.Empty
            : $"工具（{status.Tools.Count}）：{string.Join(" · ", status.Tools)}";

        WorkspaceText.IsVisible = !status.HasError;
        ToolsText.IsVisible = !status.HasError;

        ErrorText.Text = status.Error ?? string.Empty;
        ErrorText.IsVisible = status.HasError;
        Headline.Text = status.HasError ? "dsh desktop — 核心没装起来" : "dsh desktop";
    }
}
