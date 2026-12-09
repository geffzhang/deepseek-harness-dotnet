namespace Dsh.Infra;

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>浮层离视口顶边的距离；由桌面窗框预留的 clearance 推出。</summary>
public static partial class OverlayTopMarginRules
{
    private const double Gap = 20d;

    [GeneratedRegex(@"^\s*[+-]?(?:(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?|Infinity)", RegexOptions.CultureInvariant)]
    private static partial Regex CssNumber();

    /// <summary>clearance 不可解析时用调用方自己的 margin；否则取 margin 与 clearance+20 的大者，全屏只留 20。</summary>
    public static double Resolve(double min, string? clearanceCss, bool fullscreen)
    {
        var clearance = ParseCssNumber(clearanceCss);
        if (double.IsNaN(clearance)) return min;
        return Math.Max(min, (fullscreen ? 0d : clearance) + Gap);
    }

    /// <summary>按 JS Number.parseFloat 的前缀语义读 CSS 数值，读不到返回 NaN。</summary>
    private static double ParseCssNumber(string? value)
    {
        if (value is null) return double.NaN;
        var match = CssNumber().Match(value);
        if (!match.Success) return double.NaN;
        var text = match.Value.Trim();
        if (text.EndsWith("Infinity", StringComparison.Ordinal))
        {
            return text.StartsWith('-', StringComparison.Ordinal) ? double.NegativeInfinity : double.PositiveInfinity;
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
            ? result
            : double.NaN;
    }
}
