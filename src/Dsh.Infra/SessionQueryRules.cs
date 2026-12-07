namespace Dsh.Infra;

using System.Text;

/// <summary>session-search 请求越界（上游 SessionQueryError 的 code/message）。</summary>
public sealed class SessionQueryException(string code, string message) : Exception(message)
{
    /// <summary>机器可读错误码。</summary>
    public string Code { get; } = code;
}

/// <summary>SQLite session-search 的绑定预算、MATCH 引用与摘要纯规则。</summary>
public static class SessionQueryRules
{
    /// <summary>FTS5 highlight() 在匹配前插入的标记。</summary>
    public const string HighlightStart = "\uFDD0";
    /// <summary>FTS5 highlight() 在匹配后插入的标记。</summary>
    public const string HighlightEnd = "\uFDD1";
    /// <summary>可移植宿主参数上限。</summary>
    public const int PortableVariableLimit = 32_766;
    /// <summary>支持的 FTS5 外层谓词预算。</summary>
    public const int OuterPredicateLimit = 14;

    /// <summary>绑定数超过可移植上限时拒绝。</summary>
    public static void AssertPortableBindingCount(int count)
    {
        if (count > PortableVariableLimit)
        {
            throw new SessionQueryException(
                "SESSION_QUERY_INVALID_FILTER",
                $"session-search request exceeds SQLite's portable {PortableVariableLimit}-variable limit; reduce filter values");
        }
    }

    /// <summary>编译后的外层谓词超过 FTS5 预算时拒绝。</summary>
    public static void AssertFts5OuterPredicateCount(int count)
    {
        if (count > OuterPredicateLimit)
        {
            throw new SessionQueryException(
                "SESSION_QUERY_INVALID_FILTER",
                $"session-search request exceeds the supported SQLite FTS5 outer-predicate budget of {OuterPredicateLimit}; reduce filters");
        }
    }

    /// <summary>把调用方文本引用为单个 FTS5 短语，让查询语法退化为数据。</summary>
    public static string QuoteFtsData(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return $"\"{query.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    /// <summary>把与 highlight() 标记冲突的保留字符映射成替换字符。</summary>
    public static string SanitizeFtsText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text
            .Replace("\0", "\uFFFD", StringComparison.Ordinal)
            .Replace(HighlightStart, "\uFFFD", StringComparison.Ordinal)
            .Replace(HighlightEnd, "\uFFFD", StringComparison.Ordinal);
    }

    /// <summary>把带 highlight() 标记的全文压成有界、空白规范的纯文本摘要。</summary>
    public static string MakeSnippet(string markedText, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(markedText);
        if (maxChars < 1) throw new ArgumentOutOfRangeException(nameof(maxChars));

        var (clean, matchStart) = NormalizeMarkedText(markedText);
        var characters = clean.EnumerateRunes().ToArray();
        if (characters.Length <= maxChars) return clean;
        if (maxChars == 1) return "…";

        var matchedIndex = Math.Min(matchStart, characters.Length - 1);
        var start = Math.Max(0, matchedIndex - maxChars / 3);
        var prefix = start > 0 ? "…" : "";
        var suffix = "…";
        var contentLength = maxChars - prefix.Length - suffix.Length;
        if (contentLength < 1)
        {
            start = matchedIndex;
            suffix = "";
            contentLength = maxChars - prefix.Length - suffix.Length;
        }
        else if (matchedIndex >= start + contentLength)
        {
            start = matchedIndex - contentLength + 1;
        }

        var end = Math.Min(characters.Length, start + contentLength);
        if (end == characters.Length)
        {
            suffix = "";
            contentLength = maxChars - prefix.Length;
            start = Math.Max(0, end - contentLength);
        }
        end = Math.Min(characters.Length, start + contentLength);
        var body = string.Concat(characters.Skip(start).Take(end - start).Select(rune => rune.ToString()));
        return $"{prefix}{body}{suffix}";
    }

    private static (string Text, int MatchStart) NormalizeMarkedText(string markedText)
    {
        var characters = new List<Rune>();
        int? matchStart = null;
        foreach (var rune in markedText.EnumerateRunes())
        {
            if (rune.ToString() == HighlightStart)
            {
                matchStart ??= characters.Count;
                continue;
            }
            if (rune.ToString() == HighlightEnd) continue;
            if (Rune.IsWhiteSpace(rune))
            {
                if (characters.Count > 0 && characters[^1].Value != ' ') characters.Add(new Rune(' '));
            }
            else
            {
                characters.Add(rune);
            }
        }
        if (characters.Count > 0 && characters[^1].Value == ' ') characters.RemoveAt(characters.Count - 1);
        return (string.Concat(characters.Select(rune => rune.ToString())), matchStart ?? 0);
    }
}
