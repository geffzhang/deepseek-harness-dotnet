namespace Dsh.Infra;

/// <summary>折叠后的 SGR 状态；fg/bg 是原始参数片段，attrs 是仍在生效的属性参数。</summary>
public sealed record SgrState(string Fg, string Bg, IReadOnlyList<string> Attrs)
{
    public static SgrState None { get; } = new(string.Empty, string.Empty, []);
}

/// <summary>一条 ANSI run 解析出的内联样式；全空时返回 null。</summary>
public sealed record AnsiStyle(
    string? Color,
    string? BackgroundColor,
    int? FontWeight,
    double? Opacity,
    string? FontStyle,
    string? TextDecoration,
    string? Visibility);

/// <summary>SGR 状态折叠与 anser 色值的主题映射；不负责终端光标重放。</summary>
public static class AnsiSgrRules
{
    private static readonly Dictionary<string, string> TokenByBasicRgb = new(StringComparer.Ordinal)
    {
        ["0,0,0"] = "var(--dsw-alias-label-primary)",
        ["255,255,255"] = "var(--dsw-alias-label-primary)",
        ["85,85,85"] = "var(--dsw-alias-label-tertiary)",
        ["187,0,0"] = "var(--dsw-alias-state-error-primary)",
        ["255,85,85"] = "var(--dsw-alias-state-error-secondary)",
        ["0,187,0"] = "var(--dsw-alias-state-success-primary)",
        ["0,255,0"] = "var(--dsw-alias-state-success-secondary)",
        ["187,187,0"] = "var(--dsw-alias-state-warn-primary)",
        ["255,255,85"] = "var(--dsw-alias-state-warn-secondary)",
        ["0,0,187"] = "var(--dsw-alias-state-business-primary)",
        ["85,85,255"] = "var(--dsw-static-blue-400)",
        ["0,187,187"] = "var(--dsw-static-blue-600)",
        ["85,255,255"] = "var(--dsw-static-blue-500)",
    };

    private static readonly Dictionary<string, string[]> AttributeClosers = new(StringComparer.Ordinal)
    {
        ["22"] = ["1", "2"],
        ["23"] = ["3"],
        ["24"] = ["4"],
        ["25"] = ["5", "6"],
        ["27"] = ["7"],
        ["28"] = ["8"],
        ["29"] = ["9"],
    };

    /// <summary>把一段 SGR 参数折叠进当前状态；38/48 连同自己的参数整段消费。</summary>
    public static SgrState FoldSgr(SgrState state, string parameters)
    {
        ArgumentNullException.ThrowIfNull(state);
        var codes = parameters.Length == 0 ? ["0"] : parameters.Split(';');
        var next = state;
        for (var index = 0; index < codes.Length; index += 1)
        {
            var code = codes[index];
            if (code.Length == 0 || code == "0")
            {
                next = SgrState.None;
                continue;
            }
            if (code is "38" or "48")
            {
                var kind = index + 1 < codes.Length ? codes[index + 1] : string.Empty;
                var span = kind == "2" ? 4 : kind == "5" ? 2 : 0;
                var value = string.Join(';', codes.Skip(index).Take(span + 1));
                next = code == "38" ? next with { Fg = value } : next with { Bg = value };
                index += span;
                continue;
            }
            if (AttributeClosers.TryGetValue(code, out var closes))
            {
                next = next with { Attrs = next.Attrs.Where(attr => !closes.Contains(attr, StringComparer.Ordinal)).ToArray() };
                continue;
            }
            if (code == "39")
            {
                next = next with { Fg = string.Empty };
                continue;
            }
            if (code == "49")
            {
                next = next with { Bg = string.Empty };
                continue;
            }
            if (!int.TryParse(code, out var numeric)) continue;
            if ((numeric >= 30 && numeric <= 37) || (numeric >= 90 && numeric <= 97))
            {
                next = next with { Fg = code };
                continue;
            }
            if ((numeric >= 40 && numeric <= 47) || (numeric >= 100 && numeric <= 107))
            {
                next = next with { Bg = code };
                continue;
            }
            if (!next.Attrs.Contains(code, StringComparer.Ordinal))
            {
                next = next with { Attrs = [.. next.Attrs, code] };
            }
        }
        return next;
    }

    /// <summary>把状态写成一条从默认态出发的规范序列；默认态返回空串。</summary>
    public static string OpenSgr(SgrState state)
    {
        var codes = new List<string>(state.Attrs);
        if (state.Fg.Length != 0) codes.Add(state.Fg);
        if (state.Bg.Length != 0) codes.Add(state.Bg);
        return codes.Count == 0 ? string.Empty : $"\u001b[{string.Join(';', codes)}m";
    }

    /// <summary>两状态是否完全相同；属性数量也要比。</summary>
    public static bool SameSgr(SgrState left, SgrState right) =>
        left.Fg == right.Fg
        && left.Bg == right.Bg
        && left.Attrs.Count == right.Attrs.Count
        && left.Attrs.SequenceEqual(right.Attrs, StringComparer.Ordinal);

    /// <summary>
    /// 按 anser 给出的 r,g,b 三元组解析 run 样式。只有前景、且色值属于基础色时映射到主题 token；
    /// 自带背景时保留字面前景以维持原作者设定的对比度。
    /// </summary>
    public static AnsiStyle? ResolveStyle(string? fg, string? bg, IReadOnlyList<string>? decorations)
    {
        string? color = null;
        string? background = null;
        int? fontWeight = null;
        double? opacity = null;
        string? fontStyle = null;
        string? textDecoration = null;
        string? visibility = null;

        if (bg is not null) background = $"rgb({bg})";
        if (fg is not null)
        {
            var literal = $"rgb({fg})";
            color = background is null && TokenByBasicRgb.TryGetValue(RemoveWhitespace(fg), out var token)
                ? token
                : literal;
        }
        if (decorations is not null)
        {
            foreach (var decoration in decorations)
            {
                switch (decoration)
                {
                    case "bold": fontWeight = 700; break;
                    case "dim": opacity = 0.7; break;
                    case "italic": fontStyle = "italic"; break;
                    case "underline": textDecoration = "underline"; break;
                    case "strikethrough": textDecoration = "line-through"; break;
                    case "hidden": visibility = "hidden"; break;
                }
            }
        }
        if (color is null && background is null && fontWeight is null && opacity is null
            && fontStyle is null && textDecoration is null && visibility is null) return null;
        return new AnsiStyle(color, background, fontWeight, opacity, fontStyle, textDecoration, visibility);
    }

    private static string RemoveWhitespace(string value)
    {
        var chars = new char[value.Length];
        var count = 0;
        foreach (var character in value)
        {
            if (!char.IsWhiteSpace(character)) chars[count++] = character;
        }
        return new string(chars, 0, count);
    }
}
