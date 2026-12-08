namespace Dsh.Infra;

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>persistent bash 的命令包装、标记提取与模型可见呈现纯规则。</summary>
public static partial class PersistentBashTextRules
{
    private const string TruncatedMessage =
        "<response clipped><NOTE>To save on context only part of this file has been shown to you. "
        + "You should retry this tool after you have searched inside the file with `grep -n` in order "
        + "to find the line numbers of what you are looking for.</NOTE>";

    private const string LostPrefixMessage =
        "<response clipped><NOTE>The beginning of this command output was dropped by the terminal "
        + "scrollback limit. The following text is the earliest retained output.</NOTE>\n";

    [GeneratedRegex(@"^(\d+)\r?\n", RegexOptions.CultureInvariant)]
    private static partial Regex ExitStatus();

    /// <summary>Bash ANSI-C 引用：反斜杠、单引号、CR/LF 都转义，且保持一行。</summary>
    public static string QuoteForBash(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
        return "$'" + escaped + "'";
    }

    /// <summary>包装成单物理行；换行会在执行前引出 PS2 提示符并污染模型输出。</summary>
    public static string WrapCommand(string command, CommandMarkers markers)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(markers);
        return $"printf '%s\\n' {QuoteForBash(markers.Start)}; "
            + $"eval -- {QuoteForBash(command)}; "
            + "__dsh_persistent_bash_status=$?; "
            + $"printf '%s%s\\n' {QuoteForBash(markers.End)} \"$__dsh_persistent_bash_status\"";
    }

    /// <summary>从完整快照里切出最近一条命令正文和退出码；缺 start 标记时标 incomplete。</summary>
    public static CapturedBashOutput? CommandOutput(RetainedBashOutput snapshot, CommandMarkers markers)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(markers);
        var text = snapshot.Text;
        var end = text.LastIndexOf(markers.End, StringComparison.Ordinal);
        if (end < 0) return null;
        var match = ExitStatus().Match(text[(end + markers.End.Length)..]);
        if (!match.Success) return null;

        var startMarker = text.LastIndexOf(markers.Start, end, StringComparison.Ordinal);
        var start = startMarker < 0 ? 0 : startMarker + markers.Start.Length;
        var body = text[start..end];
        if (body.StartsWith("\r\n", StringComparison.Ordinal)) body = body[2..];
        else if (body.StartsWith('\n')) body = body[1..];
        return new CapturedBashOutput(
            TrimTrailingNewline(body),
            startMarker < 0,
            long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>未收到结束标记时用快照加 fallback 切出尽可能早的正文。</summary>
    public static CapturedBashOutput PartialOutput(
        RetainedBashOutput snapshot,
        CommandMarkers markers,
        string fallback,
        bool fallbackTruncated = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(fallback);
        var startMarker = snapshot.Text.LastIndexOf(markers.Start, StringComparison.Ordinal);
        if (startMarker >= 0)
        {
            var text = TrimLeadingNewline(snapshot.Text[(startMarker + markers.Start.Length)..]);
            return new CapturedBashOutput(TrimTrailingNewline(text), false, null);
        }

        var fallbackStart = fallback.LastIndexOf(markers.Start, StringComparison.Ordinal);
        var afterStart = fallbackStart < 0
            ? fallback
            : fallback[(fallbackStart + markers.Start.Length)..];
        afterStart = TrimLeadingNewline(afterStart);
        var fallbackEnd = afterStart.LastIndexOf(markers.End, StringComparison.Ordinal);
        var beforeEnd = fallbackEnd < 0 ? afterStart : afterStart[..fallbackEnd];
        return new CapturedBashOutput(
            TrimTrailingNewline(beforeEnd),
            fallbackTruncated || fallbackStart < 0,
            null);
    }

    /// <summary>截断、丢前缀提示与退出码尾注都按完整输出计算。</summary>
    public static string RenderCaptured(CapturedBashOutput output, int maxOutputChars)
    {
        ArgumentNullException.ThrowIfNull(output);
        var rendered = MaybeTruncate(output.Text, maxOutputChars, output.Incomplete);
        var withPrefix = output.Incomplete && output.Text.Length > 0
            ? LostPrefixMessage + rendered
            : rendered;
        var marker = output.ExitCode is long code
            ? $"[Command finished with exit code {code}]"
            : null;
        return AppendStatus(withPrefix, marker);
    }

    /// <summary>shell 自身退出：信号优先，其次退出码，最后无理由。</summary>
    public static string RenderShellExitStatus(string content, long? exitCode, string? signal)
    {
        ArgumentNullException.ThrowIfNull(content);
        var marker = signal is not null
            ? $"[shell killed by signal: {signal}]"
            : exitCode is long code
                ? $"[shell exited: code {code}]"
                : "[shell exited]";
        return AppendStatus(content, marker);
    }

    private static string MaybeTruncate(string content, int maxChars, bool incomplete)
    {
        if (content.Length <= maxChars && !incomplete) return content;
        return content.Length <= maxChars
            ? content + TruncatedMessage
            : OutputRetentionText.TruncateWithoutSplittingSurrogatePair(content, maxChars) + TruncatedMessage;
    }

    private static string AppendStatus(string content, string? marker)
    {
        if (marker is null) return content;
        return content.Length == 0 ? marker : content + "\n" + marker;
    }

    private static string TrimLeadingNewline(string text)
    {
        if (text.StartsWith("\r\n", StringComparison.Ordinal)) return text[2..];
        return text.StartsWith('\n') ? text[1..] : text;
    }

    private static string TrimTrailingNewline(string text) =>
        Regex.Replace(text, @"(?:\r?\n)+$", string.Empty);
}

/// <summary>一对单命令标记。</summary>
public sealed record CommandMarkers(string Start, string End);

/// <summary>终端保留的快照。</summary>
public sealed record RetainedBashOutput(string Text, bool Truncated);

/// <summary>切出的命令输出。</summary>
public sealed record CapturedBashOutput(string Text, bool Incomplete, long? ExitCode);
