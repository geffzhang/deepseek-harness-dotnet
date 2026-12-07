namespace Dsh.Infra;

using System.Text.Encodings.Web;
using System.Text.Json;

/// <summary>从 tmux 查询读回的一个位置。</summary>
public sealed record TmuxLocation(
    string SessionName,
    string WindowIndex,
    string WindowName,
    string PaneIndex,
    string PaneId,
    string WindowActive,
    string PaneActive,
    string WindowLayout);

/// <summary>已落盘的 tmux 位置状态。</summary>
public sealed record TmuxContextState(string State, long Time);

/// <summary>tmux 读取解析、渲染、刷新调度与投影的纯规则。</summary>
public static class TmuxContextRules
{
    /// <summary>tmux format 字段之间的字面两字符分隔符。</summary>
    public const string FieldSeparator = "\\t";

    /// <summary>易变的回合前缀。</summary>
    public const string ReadingPrefix = "tmux location (turn ";

    /// <summary>插件名，也是 user/message 的 source.kind。</summary>
    public const string SourceKind = "tmux-context";

    /// <summary>解析 stdout 首行；字段数不对或 pane id 为空都视为不在 tmux。</summary>
    public static TmuxLocation? ParseReading(string stdout)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        var newline = stdout.IndexOf('\n');
        var line = newline < 0 ? stdout : stdout[..newline];
        var parts = line.Split(FieldSeparator, StringSplitOptions.None);
        if (parts.Length != 8 || parts[4].Length == 0) return null;
        return new TmuxLocation(parts[0], parts[1], parts[2], parts[3], parts[4], parts[5], parts[6], parts[7]);
    }

    /// <summary>用于变更抑制的稳定状态块，不含回合前缀。</summary>
    public static string RenderState(TmuxLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return $"session {location.SessionName}, "
            + $"window {location.WindowIndex} {Quote(location.WindowName)}, "
            + $"pane {location.PaneIndex} {location.PaneId}\n"
            + $"window active={location.WindowActive}, pane active={location.PaneActive}, "
            + $"layout {location.WindowLayout}";
    }

    /// <summary>完整读取文本，含易变的回合前缀。</summary>
    public static string RenderReading(TmuxLocation location, int turn) =>
        $"{ReadingPrefix}{turn}):\n{RenderState(location)}";

    /// <summary>刷新间隔必须是非负安全整数。</summary>
    public static void ValidateRefreshInterval(long? refreshIntervalMs)
    {
        if (refreshIntervalMs is long value && (value < 0 || value > 9_007_199_254_740_807))
        {
            throw new ArgumentOutOfRangeException(nameof(refreshIntervalMs),
                $"tmux-context: refreshIntervalMs must be a non-negative safe integer, got {refreshIntervalMs}");
        }
    }

    /// <summary>刷新间隔内且状态已注入过就跳过查询；时钟回拨仍然查询。</summary>
    public static bool ShouldQuery(long? refreshIntervalMs, TmuxContextState? previous, long now)
    {
        if (refreshIntervalMs is null || refreshIntervalMs <= 0 || previous is null) return true;
        return !(now >= previous.Time && now - previous.Time < refreshIntervalMs.Value);
    }

    /// <summary>投影只认本插件的 user/message 文本；单行读取视为空状态。</summary>
    public static TmuxContextState? Apply(
        TmuxContextState? state,
        string eventType,
        string sourceKind,
        string? text,
        long time)
    {
        if (eventType != "user/message" || sourceKind != SourceKind || text is null) return state;
        var newline = text.IndexOf('\n');
        var stableState = newline < 0 ? "" : text[(newline + 1)..];
        return new TmuxContextState(stableState, time);
    }

    private static string Quote(string value) =>
        "\"" + JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";
}
