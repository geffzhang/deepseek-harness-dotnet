namespace Dsh.Infra;

using System.Text;

/// <summary>attachment 显示名到本地存储叶子名的纯清洗规则。</summary>
public static class FileLeafNameRules
{
    private const string Fallback = "file";
    private const int MaxBytes = 255;

    /// <summary>把调用方显示名清成在所有支持文件系统上都安全的非空叶子名。</summary>
    public static string Sanitize(string? value)
    {
        if (value is null) return Fallback;
        var separator = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\'));
        var leaf = separator < 0 ? value : value[(separator + 1)..];

        var builder = new StringBuilder(leaf.Length);
        foreach (var character in leaf)
        {
            if (character <= 0x1f || character == 0x7f) continue;
            builder.Append(character is '<' or '>' or ':' or '"' or '|' or '?' or '*' ? '_' : character);
        }

        var clean = builder.ToString().Trim().TrimEnd('.', ' ');
        if (IsWindowsDeviceName(clean)) clean = $"_{clean}";
        clean = Utf8Prefix(clean, MaxBytes).TrimEnd('.', ' ');
        return clean.Length == 0 || clean is "." or ".." ? Fallback : clean;
    }

    private static bool IsWindowsDeviceName(string name)
    {
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd('.', ' ');
        return stem.Length switch
        {
            3 => stem.Equals("con", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("prn", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("aux", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("nul", StringComparison.OrdinalIgnoreCase),
            4 => IsNumbered(stem, "com") || IsNumbered(stem, "lpt"),
            _ => false,
        };
    }

    private static bool IsNumbered(string stem, string prefix) =>
        stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && stem.Length == prefix.Length + 1
        && stem[^1] is >= '1' and <= '9';

    private static string Utf8Prefix(string value, int maxBytes)
    {
        var bytes = 0;
        var prefix = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            var size = Encoding.UTF8.GetByteCount(rune.ToString());
            if (bytes + size > maxBytes) break;
            prefix.Append(rune.ToString());
            bytes += size;
        }
        return prefix.ToString();
    }
}
