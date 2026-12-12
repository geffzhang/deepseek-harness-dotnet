namespace Dsh.Infra;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>一行终端输出里的一段可见文本及其解析后的样式。</summary>
public sealed record AnsiTextSpan(string Text, AnsiStyle? Style);

/// <summary>一行重放后的文本与扫描结束时仍在生效的 SGR 状态。</summary>
public sealed record AnsiReplayResult(string Text, SgrState State);

/// <summary>
/// ANSI 行的终端重放与 run 投影：先按终端方式重放回车/退格/擦除，再把规范 SGR
/// 序列切成带样式的 run。不调用 anser，不产出 DOM/CSS，也不实现全部 Unicode 宽度表。
/// </summary>
public static partial class AnsiLineRules
{
    private const int TabWidth = 8;

    // 30-37、90-97 与对应背景色共用的 xterm 基础色；带空格，便于字面色回退。
    private static readonly string[] BasicRgb =
    [
        "0, 0, 0", "187, 0, 0", "0, 187, 0", "187, 187, 0",
        "0, 0, 187", "187, 0, 187", "0, 187, 187", "255, 255, 255",
        "85, 85, 85", "255, 85, 85", "0, 255, 0", "255, 255, 85",
        "85, 85, 255", "255, 85, 255", "85, 255, 255", "255, 255, 255",
    ];

    private static readonly int[] CubeLevels = [0, 95, 135, 175, 215, 255];

    [GeneratedRegex("\u001b\\[([0-?]*)([ -/]*)([@-~])", RegexOptions.CultureInvariant)]
    private static partial Regex CsiSequence();

    /// <summary>按终端画图方式重放一行的光标移动；列里记住写入当时的 SGR 状态。</summary>
    public static AnsiReplayResult ReplayLine(string line, SgrState entry)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(entry);

        var columns = new List<Cell?>();
        var cursor = 0;
        var sgr = entry;
        var at = 0;

        void Ensure(int index)
        {
            while (columns.Count <= index) columns.Add(null);
        }

        void Clear(int index, string fill)
        {
            Ensure(index);
            var cell = columns[index];
            if (cell is { Spacer: true } && index > 0) columns[index - 1] = new Cell(sgr, fill);
            else if (cell is not null && IsWide(cell.Char))
            {
                Ensure(index + 1);
                if (columns[index + 1] is { Spacer: true}) columns[index + 1] = new Cell(sgr, fill);
            }
            columns[index] = new Cell(sgr, fill);
        }

        void Consume(string chunk)
        {
            foreach (var rune in chunk.EnumerateRunes())
            {
                var text = rune.ToString();
                if (text == "\r")
                {
                    cursor = 0;
                    continue;
                }
                if (text == "\b")
                {
                    cursor = Math.Max(0, cursor - 1);
                    continue;
                }
                if (text == "\t")
                {
                    var stop = cursor + TabWidth - (cursor % TabWidth);
                    for (; cursor < stop; cursor += 1)
                    {
                        Ensure(cursor);
                        columns[cursor] ??= new Cell(sgr, " ");
                    }
                    continue;
                }
                if (IsZeroWidth(rune))
                {
                    if (cursor > 0 && columns[cursor - 1] is { } baseCell)
                    {
                        baseCell.Char += text;
                    }
                    continue;
                }

                Clear(cursor, " ");
                columns[cursor] = new Cell(sgr, text);
                cursor += 1;
                if (IsWide(rune))
                {
                    Ensure(cursor);
                    columns[cursor] = new Cell(sgr, string.Empty, spacer: true);
                    cursor += 1;
                }
            }
        }

        foreach (Match match in CsiSequence().Matches(line))
        {
            Consume(line[at..match.Index]);
            at = match.Index + match.Length;
            var parameters = match.Groups[1].Value;
            var final = match.Groups[3].Value;
            if (final == "K")
            {
                var mode = parameters.Split(';')[0];
                if (mode == "1")
                {
                    for (var index = 0; index <= cursor; index += 1) Clear(index, " ");
                }
                else if (mode == "2")
                {
                    columns.Clear();
                }
                else if (columns.Count > cursor)
                {
                    columns.RemoveRange(cursor, columns.Count - cursor);
                }
                continue;
            }
            if (final != "m") continue;
            sgr = AnsiSgrRules.FoldSgr(sgr, parameters);
        }
        Consume(line[at..]);

        var emitted = new StringBuilder();
        var active = entry;
        for (var index = 0; index < columns.Count; index += 1)
        {
            var column = columns[index] ?? new Cell(SgrState.None, " ");
            if (!AnsiSgrRules.SameSgr(column.Sgr, active))
            {
                if (!AnsiSgrRules.SameSgr(active, SgrState.None)) emitted.Append("\u001b[0m");
                emitted.Append(AnsiSgrRules.OpenSgr(column.Sgr));
                active = column.Sgr;
            }
            var leadIntact = index > 0 && columns[index - 1] is { } lead && IsWide(lead.Char);
            emitted.Append(column.Spacer && !leadIntact ? " " : column.Char);
        }
        if (!AnsiSgrRules.SameSgr(active, sgr))
        {
            if (!AnsiSgrRules.SameSgr(active, SgrState.None)) emitted.Append("\u001b[0m");
            emitted.Append(AnsiSgrRules.OpenSgr(sgr));
        }
        return new AnsiReplayResult(emitted.ToString(), sgr);
    }

    /// <summary>逐行重放光标移动；不需要重放的行只折叠自己的 SGR 以传给下一行。</summary>
    public static string ApplyCursorMovements(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var replayed = new List<string>();
        var sgr = SgrState.None;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (AnsiSanitizeRules.NeedsReplay(line))
            {
                var result = ReplayLine(line, sgr);
                replayed.Add(result.Text);
                sgr = result.State;
                continue;
            }
            replayed.Add(line);
            foreach (var parameters in AnsiSanitizeRules.SgrParameterSequences(line))
            {
                sgr = AnsiSgrRules.FoldSgr(sgr, parameters);
            }
        }
        return string.Join('\n', replayed);
    }

    /// <summary>去掉不承载颜色的转义与控制字符，再按终端方式重放行。</summary>
    public static string Sanitize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var escaped = AnsiSanitizeRules.StripNonCsiEscapes(AnsiSanitizeRules.StripOsc(text));
        return AnsiSanitizeRules.StripInertControls(ApplyCursorMovements(escaped));
    }

    /// <summary>把原始输出切成一行行带样式的 run；空输入仍得到一行空 run。</summary>
    public static IReadOnlyList<IReadOnlyList<AnsiTextSpan>> ParseLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sanitized = Sanitize(text);
        var lines = new List<IReadOnlyList<AnsiTextSpan>>();
        var state = SgrState.None;
        foreach (var line in sanitized.Split('\n'))
        {
            lines.Add(ParseLine(line, ref state));
        }
        return lines.ToArray();
    }

    private static IReadOnlyList<AnsiTextSpan> ParseLine(string line, ref SgrState state)
    {
        var spans = new List<AnsiTextSpan>();
        var at = 0;
        foreach (Match match in CsiSequence().Matches(line))
        {
            Append(spans, line[at..match.Index], Resolve(state));
            at = match.Index + match.Length;
            if (match.Groups[3].Value == "m")
            {
                state = AnsiSgrRules.FoldSgr(state, match.Groups[1].Value);
            }
        }
        Append(spans, line[at..], Resolve(state));
        return spans.ToArray();
    }

    private static void Append(List<AnsiTextSpan> spans, string text, AnsiStyle? style)
    {
        if (text.Length == 0) return;
        if (spans.Count > 0 && Equals(spans[^1].Style, style))
        {
            spans[^1] = spans[^1] with { Text = spans[^1].Text + text };
            return;
        }
        spans.Add(new AnsiTextSpan(text, style));
    }

    private static AnsiStyle? Resolve(SgrState state)
    {
        var originalForeground = ToRgb(state.Fg, foreground: true);
        var originalBackground = ToRgb(state.Bg, foreground: false);
        var foreground = originalForeground;
        var background = originalBackground;
        if (state.Attrs.Contains("7", StringComparer.Ordinal))
        {
            // anser 会消费 reverse：把前景换到背景，缺省一侧补成不透明的黑。
            foreground = originalBackground ?? BasicRgb[0];
            background = originalForeground ?? BasicRgb[0];
        }

        var decorations = state.Attrs
            .Select(DecorationOf)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToArray();
        return AnsiSgrRules.ResolveStyle(foreground, background, decorations);
    }

    private static string? DecorationOf(string code) => code switch
    {
        "1" => "bold",
        "2" => "dim",
        "3" => "italic",
        "4" => "underline",
        "8" => "hidden",
        "9" => "strikethrough",
        _ => null,
    };

    private static string? ToRgb(string sgrValue, bool foreground)
    {
        if (sgrValue.Length == 0) return null;
        if (sgrValue.StartsWith("38;", StringComparison.Ordinal)
            || sgrValue.StartsWith("48;", StringComparison.Ordinal))
        {
            return ExtendedRgb(sgrValue[3..]);
        }
        if (!int.TryParse(sgrValue, NumberStyles.None, CultureInfo.InvariantCulture, out var code)) return null;

        if (foreground)
        {
            if (code is >= 30 and <= 37) return BasicRgb[code - 30];
            if (code is >= 90 and <= 97) return BasicRgb[code - 90 + 8];
        }
        else
        {
            if (code is >= 40 and <= 47) return BasicRgb[code - 40];
            if (code is >= 100 and <= 107) return BasicRgb[code - 100 + 8];
        }
        return null;
    }

    private static string? ExtendedRgb(string payload)
    {
        var parts = payload.Split(';');
        if (parts.Length == 0) return null;
        if (parts[0] == "2" && parts.Length >= 4
            && byte.TryParse(parts[1], out var red)
            && byte.TryParse(parts[2], out var green)
            && byte.TryParse(parts[3], out var blue))
        {
            return $"{red}, {green}, {blue}";
        }
        if (parts[0] == "5" && parts.Length >= 2
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && index is >= 0 and <= 255)
        {
            return PaletteRgb(index);
        }
        return null;
    }

    private static string PaletteRgb(int index)
    {
        if (index < 16) return BasicRgb[index];
        if (index <= 231)
        {
            var cube = index - 16;
            var red = CubeLevels[cube / 36];
            var green = CubeLevels[cube / 6 % 6];
            var blue = CubeLevels[cube % 6];
            return $"{red}, {green}, {blue}";
        }
        var gray = 8 + (index - 232) * 10;
        return $"{gray}, {gray}, {gray}";
    }

    private static bool IsZeroWidth(Rune rune)
    {
        var value = rune.Value;
        return value is >= 0x0300 and <= 0x036F
            or >= 0x0483 and <= 0x0489
            or >= 0x200B and <= 0x200F
            or 0x2060;
    }

    private static bool IsWide(Rune rune) => IsWide(rune.ToString());

    private static bool IsWide(string text)
    {
        if (text.Length == 0) return false;
        var value = text.EnumerateRunes().First().Value;
        if (value < 0x1100) return false;
        return value switch
        {
            >= 0x1100 and <= 0x11FF => true,       // Hangul Jamo
            >= 0x2E80 and <= 0x303E => true,       // CJK radicals / punctuation
            >= 0x3040 and <= 0x30FF => true,       // Hiragana / Katakana
            >= 0x3400 and <= 0x4DBF => true,       // CJK Extension A
            >= 0x4E00 and <= 0x9FFF => true,       // CJK Unified
            >= 0xAC00 and <= 0xD7AF => true,       // Hangul syllables
            >= 0xF900 and <= 0xFAFF => true,       // CJK compatibility
            >= 0xFF01 and <= 0xFF60 => true,       // Fullwidth forms
            >= 0x1F300 and <= 0x1FAFF => true,     // Emoji presentation
            >= 0x20000 and <= 0x2FA1F => true,     // CJK Extension B+
            _ => false,
        };
    }

    private sealed class Cell(SgrState sgr, string characters, bool spacer = false)
    {
        public SgrState Sgr { get; set; } = sgr;
        public string Char { get; set; } = characters;
        public bool Spacer { get; set; } = spacer;
    }
}
