namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>编辑器光标处激活的 @ 路径 token。</summary>
public sealed record ActiveAtToken(string Prefix, string Query, bool Quoted);

/// <summary>补全候选。</summary>
public sealed record FileReferenceCandidate(string Path, string Kind);

/// <summary>file-reference 的 token 语法、渲染、配置与排序纯规则。</summary>
public static class FileReferenceRules
{
    private static readonly Regex QuotedToken = new(@"(?:^|\s)(@""([^""]*))$", RegexOptions.CultureInvariant);
    private static readonly Regex PlainToken = new(@"(?:^|\s)(@([^\s]*))$", RegexOptions.CultureInvariant);
    private static readonly Regex UnsafeMention = new(@"[\u0000-\u001f\u007f-\u009f""]", RegexOptions.CultureInvariant);

    /// <summary>取光标前最近的 @ 路径 token；邮件地址里的 @ 不算。</summary>
    public static ActiveAtToken? ActiveAtToken(string line, int cursorCol)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (cursorCol < 0 || cursorCol > line.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(cursorCol));
        }
        var beforeCursor = line[..cursorCol];
        var quoted = QuotedToken.Match(beforeCursor);
        if (quoted.Success)
        {
            return new ActiveAtToken(quoted.Groups[1].Value, quoted.Groups[2].Value, true);
        }
        var plain = PlainToken.Match(beforeCursor);
        return plain.Success
            ? new ActiveAtToken(plain.Groups[1].Value, plain.Groups[2].Value, false)
            : null;
    }

    /// <summary>把候选格式化成 prompt 文本；编辑器语法无法安全表示时返回 null。</summary>
    public static string? FormatFileMention(FileReferenceCandidate candidate, bool preserveQuote)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var isDirectory = candidate.Kind == "directory";
        var path = isDirectory ? $"{candidate.Path}/" : candidate.Path;
        if (UnsafeMention.IsMatch(path)) return null;
        var quoted = preserveQuote || path.Any(char.IsWhiteSpace);
        if (!quoted) return $"@{path}";
        return isDirectory ? $"@\"{path}" : $"@\"{path}\"";
    }

    /// <summary>搜索配置必须是正数安全整数加非空目录基名。</summary>
    public static void ValidateFileSearchConfig(
        long maxResults,
        long maxEntries,
        IEnumerable<string> excludedDirectories)
    {
        ArgumentNullException.ThrowIfNull(excludedDirectories);
        if (maxResults <= 0 || maxResults > 9_007_199_254_740_807)
        {
            throw new ArgumentException("file search maxResults must be a positive safe integer");
        }
        if (maxEntries <= 0 || maxEntries > 9_007_199_254_740_807)
        {
            throw new ArgumentException("file search maxEntries must be a positive safe integer");
        }
        if (excludedDirectories.Any(name => name.Length == 0 || name.Contains('/') || name.Contains('\\')))
        {
            throw new ArgumentException("file search excludedDirectories entries must be non-empty directory basenames");
        }
    }

    /// <summary>全局模糊查询默认隐藏以点开头的路径段。</summary>
    public static bool VisibleForGlobalQuery(string path, string query)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(query);
        if (query.StartsWith('.', StringComparison.Ordinal) || query.Contains("/." , StringComparison.Ordinal)) return true;
        return !path.Split('/').Any(segment => segment.StartsWith('.', StringComparison.Ordinal));
    }

    /// <summary>按分数、目录优先、短路径优先、字典序排列并截断。</summary>
    public static IReadOnlyList<FileReferenceCandidate> RankCandidates(
        IEnumerable<FileReferenceCandidate> candidates,
        string query,
        int limit)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(query);
        if (limit <= 0) return [];

        var ranked = new List<(FileReferenceCandidate Candidate, int Score)>();
        foreach (var candidate in candidates)
        {
            var score = ScoreCandidate(candidate, query);
            if (score is int value) ranked.Add((candidate, value));
        }
        ranked.Sort((left, right) =>
        {
            var byScore = right.Score.CompareTo(left.Score);
            if (byScore != 0) return byScore;
            var byKind = KindRank(left.Candidate.Kind).CompareTo(KindRank(right.Candidate.Kind));
            if (byKind != 0) return byKind;
            if (query.Length != 0)
            {
                var byLength = left.Candidate.Path.Length.CompareTo(right.Candidate.Path.Length);
                if (byLength != 0) return byLength;
            }
            return string.CompareOrdinal(left.Candidate.Path, right.Candidate.Path);
        });
        return ranked.Take(limit).Select(entry => entry.Candidate).ToArray();
    }

    private static int? ScoreCandidate(FileReferenceCandidate candidate, string query)
    {
        if (query.Length == 0) return 0;
        var path = candidate.Path.ToLowerInvariant();
        var name = path[(path.LastIndexOf('/') + 1)..];
        var needle = query.ToLowerInvariant();
        var bonus = candidate.Kind == "directory" ? 25 : 0;
        if (name == needle) return 1000 + bonus;
        if (name.StartsWith(needle, StringComparison.Ordinal)) return 900 + bonus;
        if (name.Contains(needle, StringComparison.Ordinal)) return 700 + bonus;
        if (path.Contains(needle, StringComparison.Ordinal)) return 500 + bonus;
        return subsequenceScore(path, needle) is int gap ? 300 + gap + bonus : null;
    }

    private static int? subsequenceScore(string target, string query)
    {
        var targetIndex = 0;
        var gap = 0;
        foreach (var character in query)
        {
            var found = target.IndexOf(character, targetIndex, StringComparison.Ordinal);
            if (found < 0) return null;
            gap += found - targetIndex;
            targetIndex = found + 1;
        }
        return Math.Max(0, 100 - gap);
    }

    private static int KindRank(string kind) => kind == "directory" ? 0 : 1;
}
