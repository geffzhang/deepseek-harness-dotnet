namespace Dsh.Session;

using System.Text;
using System.Text.RegularExpressions;

/// <summary>会话标题的终端安全规范化与 UTF-8 字节预算（上游 <c>session/session-title/normalize.ts</c>）。</summary>
public static partial class SessionTitleText
{
    [GeneratedRegex(@"(?:\x1B\]|\x9D)(?:(?!\x07|\x1B\\)[\s\S])*(?:\x07|\x1B\\|$)")]
    private static partial Regex OscSequence();

    [GeneratedRegex(@"(?:\x1B\[|\x9B)[0-?]*[ -/]*[@-~]")]
    private static partial Regex CsiSequence();

    [GeneratedRegex(@"\x1B[@-_]")]
    private static partial Regex EscSequence();

    [GeneratedRegex(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F-\u009F]")]
    private static partial Regex ControlCharacter();

    [GeneratedRegex(@"[\u200B\u200E\u200F\u202A-\u202E\u2060-\u2064\u2066-\u206F\uFEFF]")]
    private static partial Regex DirectionalControl();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();

    /// <summary>去掉终端控制与不可见方向控制，折叠为一行；按 UTF-8 字节预算截在码点边界。</summary>
    public static string Normalize(string input, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(input);
        AssertPositive(maxBytes, nameof(maxBytes));
        var text = OscSequence().Replace(input, "");
        text = CsiSequence().Replace(text, "");
        text = EscSequence().Replace(text, "");
        text = ControlCharacter().Replace(text, "");
        text = DirectionalControl().Replace(text, "");
        var clean = WhitespaceRun().Replace(text, " ").Trim();
        return TruncateUtf8(clean, maxBytes).TrimEnd();
    }

    /// <summary>从首条人类消息取前若干个词，同时受词数与 UTF-8 字节双重限制。</summary>
    public static string Fallback(string input, int maxWords, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(input);
        AssertPositive(maxWords, nameof(maxWords));
        var words = Normalize(input, int.MaxValue)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(maxWords);
        return TruncateUtf8(string.Join(' ', words), maxBytes).TrimEnd();
    }

    /// <summary>最长的不超过预算的 Unicode 码点前缀；永不切在代理对中间。</summary>
    public static string TruncateUtf8(string input, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(input);
        AssertPositive(maxBytes, nameof(maxBytes));
        if (Encoding.UTF8.GetByteCount(input) <= maxBytes) return input;

        var output = new StringBuilder();
        var used = 0;
        foreach (var rune in input.EnumerateRunes())
        {
            if (used + rune.Utf8SequenceLength > maxBytes) break;
            output.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }
        return output.ToString();
    }

    private static void AssertPositive(int value, string name)
    {
        if (value <= 0) throw new ArgumentOutOfRangeException(name, value, "limit must be a positive integer");
    }
}
