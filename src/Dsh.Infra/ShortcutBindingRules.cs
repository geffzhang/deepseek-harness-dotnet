namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>接收输入的操作系统。</summary>
public enum ShortcutPlatform
{
    /// <summary>macOS。</summary>
    Macos,
    /// <summary>Windows。</summary>
    Windows,
    /// <summary>Linux。</summary>
    Linux,
}

/// <summary>声明绑定时允许的逻辑修饰键。</summary>
public enum ShortcutModifier
{
    /// <summary>主修饰键，macOS 为 Meta，其它平台为 Control。</summary>
    Primary,
    /// <summary>Control。</summary>
    Control,
    /// <summary>Alt / Option。</summary>
    Alt,
    /// <summary>Shift。</summary>
    Shift,
    /// <summary>Meta / Command。</summary>
    Meta,
}

/// <summary>一条一到两个物理键的声明绑定。</summary>
public sealed record ShortcutBinding(
    string Code,
    string? SecondCode,
    IReadOnlyList<ShortcutModifier> Modifiers);

/// <summary>已展开逻辑修饰键并排序的绑定。</summary>
public sealed record NormalizedShortcutBinding(
    string Code,
    string? SecondCode,
    IReadOnlyList<string> Modifiers);

/// <summary>可见键帽与 ARIA 文本。</summary>
public sealed record PresentedShortcut(IReadOnlyList<string> Keys, string? Aria);

/// <summary>浏览器与桌面共用的物理键协议；不依赖 DOM 或运行时状态。</summary>
public static partial class ShortcutBindingRules
{
    private static readonly string[] ModifierOrder = ["control", "alt", "shift", "meta"];

    private static readonly IReadOnlyDictionary<string, string> KeyNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Slash"] = "/", ["Comma"] = ",", ["Period"] = ".", ["Backslash"] = "\\",
            ["Backquote"] = "`", ["Minus"] = "-", ["Equal"] = "=", ["BracketLeft"] = "[",
            ["BracketRight"] = "]", ["Semicolon"] = ";", ["Quote"] = "'", ["Enter"] = "Enter",
            ["Escape"] = "Esc", ["Space"] = "Space", ["Tab"] = "Tab", ["Backspace"] = "Backspace",
            ["Delete"] = "Delete", ["ArrowUp"] = "↑", ["ArrowDown"] = "↓",
            ["ArrowLeft"] = "←", ["ArrowRight"] = "→",
        };

    [GeneratedRegex(@"^(Key[A-Z]|Digit[0-9]|F([1-9]|1[0-9]|2[0-4]))$", RegexOptions.CultureInvariant)]
    private static partial Regex PhysicalCode();

    /// <summary>展开 primary、去重修饰键、排序物理键，并拒绝不支持的 code。</summary>
    public static NormalizedShortcutBinding Normalize(ShortcutBinding binding, ShortcutPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var codes = new List<string> { binding.Code };
        if (binding.SecondCode is not null) codes.Add(binding.SecondCode);
        codes.Sort(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            if (!PhysicalCode().IsMatch(code) && !KeyNames.ContainsKey(code))
                throw new InvalidDataException($"Unsupported shortcut code: {code}");
        }
        if (codes.Count == 2 && codes[0] == codes[1])
            throw new InvalidDataException("Shortcut keys must be distinct");

        var primary = platform == ShortcutPlatform.Macos ? "meta" : "control";
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var modifier in binding.Modifiers)
            set.Add(modifier == ShortcutModifier.Primary ? primary : Name(modifier));
        var modifiers = ModifierOrder.Where(set.Contains).ToArray();
        return new NormalizedShortcutBinding(codes[0], codes.Count == 2 ? codes[1] : null, modifiers);
    }

    /// <summary>修饰键在前、物理键在后的精确匹配索引。</summary>
    public static string BindingKey(NormalizedShortcutBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var codes = new List<string> { binding.Code };
        if (binding.SecondCode is not null) codes.Add(binding.SecondCode);
        codes.Sort(StringComparer.Ordinal);
        return string.Join('+', binding.Modifiers.Concat(codes));
    }

    /// <summary>按平台生成可见键帽；二键 chord 不生成 ARIA 快捷键。</summary>
    public static PresentedShortcut Present(NormalizedShortcutBinding? binding, ShortcutPlatform platform)
    {
        if (binding is null) return new PresentedShortcut([], null);
        var key = Label(binding.Code);
        var symbols = platform == ShortcutPlatform.Macos
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["control"] = "⌃", ["alt"] = "⌥", ["shift"] = "⇧", ["meta"] = "⌘",
            }
            : new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["control"] = "Ctrl", ["alt"] = "Alt", ["shift"] = "Shift", ["meta"] = "Meta",
            };
        var ariaNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["control"] = "Control", ["alt"] = "Alt", ["shift"] = "Shift", ["meta"] = "Meta",
        };
        var ariaKey = binding.Code == "Space" ? "Space"
            : binding.Code == "Escape" ? "Escape"
            : binding.Code.StartsWith("Arrow", StringComparison.Ordinal) ? binding.Code
            : key;
        var keys = binding.Modifiers.Select(value => symbols[value]).Append(key).ToArray();
        var displayed = platform == ShortcutPlatform.Windows
            ? keys.SelectMany((label, index) =>
                (IEnumerable<string>)(index == 0 ? new[] { label } : new[] { "+", label })).ToArray()
            : keys;
        if (binding.SecondCode is not null) displayed = [.. displayed, Label(binding.SecondCode)];
        var aria = binding.SecondCode is null
            ? string.Join('+', binding.Modifiers.Select(value => ariaNames[value]).Append(ariaKey))
            : null;
        return new PresentedShortcut(displayed, aria);
    }

    /// <summary>Web 组合准入；macOS/Windows 更宽，Linux 只放行三个既有组合。</summary>
    public static bool IsWebBindingAllowed(NormalizedShortcutBinding binding, ShortcutPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (binding.SecondCode is not null) return false;
        if (platform is ShortcutPlatform.Windows or ShortcutPlatform.Macos)
        {
            if (binding.Modifiers.Count >= 3) return true;
            var primary = platform == ShortcutPlatform.Macos ? "meta" : "control";
            if (binding.Modifiers.Count == 1)
            {
                var only = binding.Modifiers[0];
                if ((binding.Code is "Comma" or "Backslash") && only == primary) return true;
                if (binding.Code == "Backquote" && only == "control") return true;
            }
            if (binding.Modifiers.Count == 2
                && binding.Modifiers.Contains(primary)
                && (binding.Modifiers.Contains("alt") || binding.Modifiers.Contains("shift"))) return true;
        }
        return new[]
        {
            new ShortcutBinding("Slash", null, [ShortcutModifier.Primary]),
            new ShortcutBinding("Comma", null, [ShortcutModifier.Primary, ShortcutModifier.Shift]),
            new ShortcutBinding("Period", null, [ShortcutModifier.Primary, ShortcutModifier.Shift]),
        }.Any(candidate => BindingKey(binding) == BindingKey(Normalize(candidate, platform)));
    }

    private static string Name(ShortcutModifier modifier) => modifier switch
    {
        ShortcutModifier.Primary => "primary",
        ShortcutModifier.Control => "control",
        ShortcutModifier.Alt => "alt",
        ShortcutModifier.Shift => "shift",
        ShortcutModifier.Meta => "meta",
        _ => throw new ArgumentOutOfRangeException(nameof(modifier)),
    };

    private static string Label(string code)
    {
        if (KeyNames.TryGetValue(code, out var name)) return name;
        if (code.StartsWith("Key", StringComparison.Ordinal)) return code[3..];
        if (code.StartsWith("Digit", StringComparison.Ordinal)) return code[5..];
        return code;
    }
}
