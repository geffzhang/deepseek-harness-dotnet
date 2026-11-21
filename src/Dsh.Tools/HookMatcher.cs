using System.Text;
using System.Text.RegularExpressions;

namespace Dsh.Tools;

/// <summary>hook matcher 的方言（上游 <c>MatcherMode</c>）。</summary>
public enum MatcherMode
{
    /// <summary>Claude：纯词字符+竖线是字面量，其余走正则。</summary>
    ClaudeCode,

    /// <summary>Codex：一切非空模式都是非锚定正则。</summary>
    Codex,
}

/// <summary>一个 hook 组（上游 <c>MatcherGroup</c> 的匹配相关字段）。</summary>
/// <param name="Matcher">配置的匹配模式；缺任用 <see langword="null"/>。</param>
/// <param name="Hooks">该组的 hook 列表；空组不参与选择。</param>
public sealed record MatcherGroup(string? Matcher, IReadOnlyList<string> Hooks);

/// <summary>
/// 两种 hook 方言共享的匹配与命令组选择（上游
/// <c>experimental/hook-protocol/src/matcher.ts</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 两种方言对同一模式的解释不同。</b> Claude 把纯 <c>[A-Za-z0-9_|]+</c> 当**字面量**：
/// <c>Bash</c> 精确匹配 <c>Bash</c>、不匹配 <c>BashOutput</c>；<c>Edit|Write</c> 是精确择一。
/// Codex 没有字面量快路径，一切模式都是**非锚定正则**：<c>Bash</c> 能匹配 <c>BashOutput</c> 的子串。
/// 拿一种方言的规则套另一种会让 hook 在该触发时没触发（或反之）。
/// <para>
/// <b>⚠️ 缺省/空/<c>*</c> 是 match-all 哨兵。</b> 两者都返回 <see langword="true"/>，不进正则路径。
/// </para>
/// <para>
/// <b>⚠️ 运行期匹配遇非法正则不抛、返回 false。</b> 配置校验用
/// <see cref="Diagnostic"/> 在加载期把非法模式挡住；运行期宁可不匹配也不让一次坏正则炸掉整条桥。
/// </para>
/// </remarks>
public static class HookMatcher
{
    private static readonly Regex ClaudeLiteral = new("^[A-Za-z0-9_|]+$", RegexOptions.CultureInvariant);

    /// <summary>缺失/空/<c>*</c> 的 match-all 判定。</summary>
    private static bool IsMatchAll(string? matcher) =>
        matcher is null or "" or "*";

    /// <summary>编译一个非锚定正则；非法模式返回 <see langword="null"/>。</summary>
    private static Regex? CompileRegex(string pattern)
    {
        try
        {
            return new Regex(pattern, RegexOptions.CultureInvariant);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>校验一个 matcher；合法返回 <see langword="null"/>，否则返回稳定诊断串。</summary>
    public static string? Diagnostic(string? matcher, MatcherMode mode)
    {
        if (IsMatchAll(matcher)) return null;
        var pattern = matcher!;
        if (mode == MatcherMode.ClaudeCode && ClaudeLiteral.IsMatch(pattern)) return null;
        return CompileRegex(pattern) is null
            ? $"invalid {ModeName(mode)} regex matcher {ToJsonString(pattern)}"
            : null;
    }

    /// <summary><paramref name="matcher"/> 在给定方言下是否选中 <paramref name="query"/>。</summary>
    public static bool Matches(string? matcher, string query, MatcherMode mode)
    {
        if (IsMatchAll(matcher)) return true;
        var pattern = matcher!;
        if (mode == MatcherMode.ClaudeCode && ClaudeLiteral.IsMatch(pattern))
        {
            return pattern.Split('|').Contains(query, StringComparer.Ordinal);
        }

        return CompileRegex(pattern)?.IsMatch(query) ?? false;
    }

    /// <summary>
    /// 选出有 hook 且匹配 event subject 的组，按配置顺序、**保留原对象引用**。
    /// </summary>
    public static IReadOnlyList<MatcherGroup> SelectHookGroups(
        IReadOnlyList<MatcherGroup>? groups,
        string query,
        MatcherMode mode)
    {
        if (groups is null) return [];
        return groups
            .Where(group => group.Hooks.Count > 0 && Matches(group.Matcher, query, mode))
            .ToArray();
    }

    private static string ModeName(MatcherMode mode) => mode switch
    {
        MatcherMode.ClaudeCode => "claude-code",
        MatcherMode.Codex => "codex",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>
    /// JS <c>JSON.stringify</c> 对字符串的等价（上游诊断串用 <c>${JSON.stringify(pattern)}</c>）。
    /// 不用 <c>JsonSerializer.Serialize</c>：本仓 AOT+Trim，泛型重载会触发 IL2026/IL3050；
    /// 这里只需要字符串转义，手写即可，且对引号/反斜杠/控制字符都与 JS 一致。
    /// </summary>
    private static string ToJsonString(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
