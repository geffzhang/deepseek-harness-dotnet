namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>
/// ANSI 文本的转义清洗与序列识别；只处理不依赖终端列模型的部分，
/// 回车/退格的可见重放仍由调用方负责。
/// </summary>
public static partial class AnsiSanitizeRules
{
    [GeneratedRegex("\u001b\\][^\u0007\u001b]*(?:\u0007|\u001b\\\\)?", RegexOptions.CultureInvariant)]
    private static partial Regex OscSequence();

    [GeneratedRegex("\u001b(?!\\[)[\u0020-\u002f]*[\u0030-\u007e]?", RegexOptions.CultureInvariant)]
    private static partial Regex NonCsiEscape();

    [GeneratedRegex("[\u0000-\u0007\u000b-\u001a\u001c-\u001f\u007f]", RegexOptions.CultureInvariant)]
    private static partial Regex InertControl();

    [GeneratedRegex("\r|\u0008|\u001b\\[[\u0030-\u003f]*[\u0020-\u002f]*K", RegexOptions.CultureInvariant)]
    private static partial Regex NeedsReplayPattern();

    [GeneratedRegex("\u001b\\[([\u0030-\u003f]*)[\u0020-\u002f]*m", RegexOptions.CultureInvariant)]
    private static partial Regex SgrSequence();

    /// <summary>去掉 OSC 串，支持 BEL 与 ST 两种终止符。</summary>
    public static string StripOsc(string text) => OscSequence().Replace(text, string.Empty);

    /// <summary>去掉 CSI 之外的转义序列，如字符集选择与复位。</summary>
    public static string StripNonCsiEscapes(string text) => NonCsiEscape().Replace(text, string.Empty);

    /// <summary>去掉无显示意义的 C0 控制；Tab、换行、退格与 ESC 保留。</summary>
    public static string StripInertControls(string text) => InertControl().Replace(text, string.Empty);

    /// <summary>这一行是否含回车、退格或擦除，需要走终端重放而不是直接透传。</summary>
    public static bool NeedsReplay(string text) => NeedsReplayPattern().IsMatch(text);

    /// <summary>抽出所有 SGR 序列的参数串；非 SGR 的 CSI 不返回。</summary>
    public static IReadOnlyList<string> SgrParameterSequences(string text) =>
        SgrSequence().Matches(text).Select(match => match.Groups[1].Value).ToArray();
}
