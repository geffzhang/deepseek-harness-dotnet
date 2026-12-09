namespace Dsh.Infra;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>Markdown 链接里可交给本地预览回调的目的地。</summary>
public sealed record LocalFileLink(string Path, long? Line);

/// <summary>解析 Markdown 本地文件链接：路径先解码，片段只接受 GitHub 风格行号。</summary>
public static partial class FileLinkRules
{
    private const long MaxSafeInteger = 9_007_199_254_740_991L;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [GeneratedRegex(@"^L([1-9][0-9]*)(?:-L([1-9][0-9]*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex LineFragment();

    /// <summary>解析链接目标；URL、片段链接、查询、畸形转义与非法行范围都返回 null。</summary>
    public static LocalFileLink? Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var hash = value.IndexOf('#');
        var destination = hash < 0 ? value : value[..hash];
        // 字面 ? 属于查询串；文件名里的 ? 必须百分号编码，解码后再判断。
        if (destination.Contains('?')) return null;
        if (!TryDecode(destination, out var path)) return null;
        if (path.Length == 0 || path.Any(IsControl) || IsSharedPath(path) || HasScheme(path)) return null;
        if (hash < 0) return new LocalFileLink(path, null);
        if (!TryParseLine(value[(hash + 1)..], out var line)) return null;
        return new LocalFileLink(path, line);
    }

    private static bool IsControl(char value) => value <= '\u001f' || value == '\u007f';

    private static bool IsSharedPath(string path) =>
        path.Length >= 2 && path[0] is '/' or '\\' && path[1] is '/' or '\\';

    private static bool HasScheme(string path)
    {
        var colon = path.IndexOf(':');
        if (colon < 0) return false;
        if (!IsAsciiLetter(path[0])) return false;
        if (path[..colon].Any(ch => !IsAsciiLetter(ch) && !char.IsAsciiDigit(ch) && ch is not ('+' or '-' or '.'))) return false;
        // Windows 盘符后紧跟分隔符是路径，不是协议头。
        return !(colon == 1 && colon + 1 < path.Length && path[colon + 1] is '/' or '\\');
    }

    private static bool IsAsciiLetter(char value) => value is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static bool TryParseLine(string fragment, out long line)
    {
        line = 0;
        var match = LineFragment().Match(fragment);
        if (!match.Success) return false;
        if (!TryParseSafeInteger(match.Groups[1].Value, out var first)) return false;
        var end = first;
        if (match.Groups[2].Value.Length != 0 && !TryParseSafeInteger(match.Groups[2].Value, out end)) return false;
        if (end < first) return false;
        line = first;
        return true;
    }

    private static bool TryParseSafeInteger(string value, out long number)
    {
        number = 0;
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && number <= MaxSafeInteger;
    }

    /// <summary>严格按 JS decodeURIComponent 语义解码：坏百分号或坏 UTF-8 整串拒绝。</summary>
    private static bool TryDecode(string value, out string decoded)
    {
        decoded = string.Empty;
        var result = new StringBuilder(value.Length);
        var bytes = new List<byte>(value.Length);
        for (var index = 0; index < value.Length; index += 1)
        {
            var character = value[index];
            if (character == '%')
            {
                if (index + 2 >= value.Length
                    || !TryHex(value[index + 1], out var high)
                    || !TryHex(value[index + 2], out var low)) return false;
                bytes.Add((byte)((high << 4) | low));
                index += 2;
                continue;
            }
            if (!TryFlush(bytes, result)) return false;
            // 孤立代理项不参与 UTF-8 编解码，原样透传。
            if (char.IsSurrogate(character))
            {
                result.Append(character);
                continue;
            }
            try
            {
                result.Append(StrictUtf8.GetString(StrictUtf8.GetBytes(character.ToString())));
            }
            catch (EncoderFallbackException)
            {
                return false;
            }
        }
        if (!TryFlush(bytes, result)) return false;
        decoded = result.ToString();
        return true;
    }

    private static bool TryFlush(List<byte> bytes, StringBuilder result)
    {
        if (bytes.Count == 0) return true;
        try
        {
            result.Append(StrictUtf8.GetString(bytes.ToArray()));
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
        bytes.Clear();
        return true;
    }

    private static bool TryHex(char value, out int digit)
    {
        digit = value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'a' and <= 'f' => value - 'a' + 10,
            >= 'A' and <= 'F' => value - 'A' + 10,
            _ => -1,
        };
        return digit >= 0;
    }
}
