namespace Dsh.Infra;

using System.Globalization;

/// <summary>一次字段草稿在保存时执行的写入。</summary>
public enum SettingsFieldWriteKind
{
    /// <summary>写入具体值。</summary>
    Set,
    /// <summary>清除用户层，让字段重新继承组合层。</summary>
    Clear,
}

/// <summary>字段草稿解析结果。</summary>
public sealed record SettingsFieldWrite(SettingsFieldWriteKind Kind, object? Value = null);

/// <summary>存储值与草稿文本之间的转换规则。</summary>
public sealed record SettingsFieldSpec(
    string Field,
    Func<object?, string> Format,
    Func<string, SettingsFieldWrite?> Parse);

/// <summary>设置表单的数字与自由文本字段。</summary>
public static class SettingsFieldSpecs
{
    /// <summary>数字字段：空草稿清字段，非有限数阻断保存。</summary>
    public static SettingsFieldSpec NumberField(string field) => new(
        field,
        value => value is double number ? number.ToString(CultureInfo.InvariantCulture) : string.Empty,
        text =>
        {
            var trimmed = text.Trim();
            if (trimmed.Length == 0) return new SettingsFieldWrite(SettingsFieldWriteKind.Clear);
            var parsed = ParseNumber(trimmed);
            return parsed is null || !double.IsFinite(parsed.Value)
                ? null
                : new SettingsFieldWrite(SettingsFieldWriteKind.Set, parsed.Value);
        });

    /// <summary>自由文本字段：空草稿清字段，其余去首尾空白后写入。</summary>
    public static SettingsFieldSpec TextField(string field) => new(
        field,
        value => value is string text ? text : string.Empty,
        text =>
        {
            var trimmed = text.Trim();
            return trimmed.Length == 0
                ? new SettingsFieldWrite(SettingsFieldWriteKind.Clear)
                : new SettingsFieldWrite(SettingsFieldWriteKind.Set, trimmed);
        });

    private static double? ParseNumber(string text)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
            return hex;
        if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase)
            && TryParseRadix(text.AsSpan(2), 2, out var binary)) return binary;
        if (text.StartsWith("0o", StringComparison.OrdinalIgnoreCase)
            && TryParseRadix(text.AsSpan(2), 8, out var octal)) return octal;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static bool TryParseRadix(ReadOnlySpan<char> text, int radix, out double value)
    {
        value = 0;
        if (text.Length == 0) return false;
        foreach (var digit in text)
        {
            var next = digit is >= '0' and <= '9' ? digit - '0'
                : digit is >= 'a' and <= 'f' ? digit - 'a' + 10
                : digit is >= 'A' and <= 'F' ? digit - 'A' + 10
                : -1;
            if (next < 0 || next >= radix) return false;
            value = value * radix + next;
        }
        return true;
    }
}
