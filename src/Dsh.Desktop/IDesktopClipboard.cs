namespace Dsh.Desktop;

using Avalonia.Controls;
using Avalonia.Input.Platform;

/// <summary>桌面视图用的剪贴板接缝；测试可注入假实现，不依赖真实系统剪贴板。</summary>
public interface IDesktopClipboard
{
    /// <summary>写入文本；返回宿主是否接受。</summary>
    Task<bool> WriteTextAsync(string text);
}

/// <summary>从所属窗口取 Avalonia 12 的 TopLevel 剪贴板；没有剪贴板或写入被拒时返回 false。</summary>
public sealed class AvaloniaDesktopClipboard(Control owner) : IDesktopClipboard
{
    public async Task<bool> WriteTextAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard;
        if (clipboard is null) return false;
        try
        {
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
