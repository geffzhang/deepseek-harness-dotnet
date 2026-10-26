using System.Globalization;
using System.Text.RegularExpressions;

namespace Dsh.Semver;

/// <summary>
/// 上游 `semver@7.8` 的 `Range`：`||` 分隔的若干组「比较子」，版本落在任意一组里就算满足。
/// </summary>
/// <remarks>
/// <para>
/// 这里做的不是「解析一个范围」，而是**照抄上游的脱糖规则**再逐条比较。范围语法里的
/// <c>^</c> / <c>~</c> / 部分版本（<c>1</c>、<c>1.2</c>、<c>1.x</c>、<c>*</c>）/ 连字符区间
/// 都在解析期被摊成 <c>&gt;=</c> 与 <c>&lt;</c> 两类比较子，摊法写在 <c>*Descriptors</c> 一族方法里。
/// </para>
/// <para>
/// 两处容易被当成 bug 的细节，都是上游行为，照抄：
/// ① <c>includePrerelease</c> 为真时**上界带 <c>-0</c>**（<c>^1.2.3</c> ⇒ <c>&gt;=1.2.3-0 &lt;2.0.0-0</c>），
/// 于是 <c>2.0.0-alpha</c> 被排除——不这么写，预发布就会漏到下一个大版本里；
/// ② 同一档里部分版本配 <c>&gt;</c> / <c>&gt;=</c> 也会带 <c>-0</c>（<c>&gt;1.2</c> ⇒ <c>&gt;=1.3.0-0</c>）。
/// </para>
/// </remarks>
public sealed partial class SemVerRange
{
    private static readonly string[] Operators = ["<=", ">=", "<", ">", "="];

    private readonly Comparator[][] _alternatives;
    private readonly bool _includePrereleases;

    private SemVerRange(Comparator[][] alternatives, bool includePrereleases)
    {
        _alternatives = alternatives;
        _includePrereleases = includePrereleases;
    }

    /// <summary>解析一个范围；语法不合法时抛 <see cref="FormatException"/>。</summary>
    /// <param name="text">范围文本，例如 <c>^0.2.0 || ^0.1.0</c>。</param>
    /// <param name="includePrereleases">是否让预发布参与匹配（上游 dsh 一律传 <c>true</c>）。</param>
    /// <returns>解析结果。</returns>
    /// <exception cref="FormatException">语法不合法。</exception>
    public static SemVerRange Parse(string? text, bool includePrereleases = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        var alternatives = new List<Comparator[]>();
        try
        {
            foreach (var alternative in text.Split("||"))
            {
                alternatives.Add(ParseAlternative(alternative, includePrereleases));
            }
        }
        // 边界版本加一时溢出（`^9223372036854775807`）：上游 JS 会给出一个失去精度的 double，
        // 本仓判非法——与「数字段必须落在 Int64 内」是同一条口径（`C182`）。
        catch (OverflowException error)
        {
            throw new FormatException($"Semver range '{text}' exceeds the supported numeric range.", error);
        }

        return new SemVerRange([.. alternatives], includePrereleases);
    }

    /// <summary>这个版本是否落在这个范围里。</summary>
    /// <param name="version">已解析的版本。</param>
    /// <returns>满足为 <c>true</c>。</returns>
    public bool Test(SemVer version)
    {
        ArgumentNullException.ThrowIfNull(version);
        foreach (var alternative in _alternatives)
        {
            if (TestAlternative(alternative, version))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc/>
    public override string ToString() => string.Join(
        " || ",
        _alternatives.Select(alternative => string.Join(' ', alternative.Select(comparator => comparator.ToString()))));

    /// <summary>一组比较子：全部通过才算通过。</summary>
    private bool TestAlternative(Comparator[] alternative, SemVer version)
    {
        foreach (var comparator in alternative)
        {
            if (!comparator.Test(version))
            {
                return false;
            }
        }

        // 不含预发布的模式还有一条：版本自己是预发布时，必须有一个比较子**在同一个 version tuple 上**
        // 也带预发布，否则预发布不能「借助」一条普通范围溜进来（1.0.0-alpha 不满足 ^1.0.0）。
        if (_includePrereleases || !version.IsPrerelease)
        {
            return true;
        }

        foreach (var comparator in alternative)
        {
            if (comparator.Version is not { } bound || !bound.IsPrerelease)
            {
                continue;
            }

            if (bound.Major == version.Major && bound.Minor == version.Minor && bound.Patch == version.Patch)
            {
                return true;
            }
        }

        return false;
    }

    private static Comparator[] ParseAlternative(string alternative, bool includePrereleases)
    {
        var text = alternative.Trim();

        // 连字符区间整段匹配（上游的 HYPHENRANGE 是**整串锚定**的：`>=1.0.0 1.2.3 - 2.0.0` 不算）。
        var hyphen = HyphenPattern().Match(text);
        if (hyphen.Success)
        {
            var descriptors = HyphenDescriptors(
                PartialVersion.Parse(hyphen.Groups["from"].Value),
                PartialVersion.Parse(hyphen.Groups["to"].Value),
                includePrereleases);
            return descriptors.Count == 0 ? [Comparator.Any] : [.. descriptors.Select(ParseComparator)];
        }

        // 操作符与版本之间的空白先并掉：上游用 COMPARATORTRIM / TILDETRIM / CARETTRIM 三趟 replace
        // （`>= 1.2.3`、`~ 1.2.3`、`~> 1.2.3`、`^ 1.2.3` 都要认）。
        // ⚠️ 操作符那一段必须**非空**，否则「两个比较子之间的空格」也会被吃掉（`>=0.1.0 0.2.0`）。
        var tokens = TokenSplit().Split(OperatorSpacePattern().Replace(text, "${op}"));

        var comparators = new List<Comparator>();
        foreach (var token in tokens)
        {
            if (token.Length == 0)
            {
                continue;
            }

            foreach (var descriptor in Descriptors(token, includePrereleases))
            {
                comparators.Add(ParseComparator(descriptor));
            }
        }

        // 空串与全是空白的范围都是 `*`（上游 `''` 给一个空比较子 ⇒ ANY）。
        return comparators.Count == 0 ? [Comparator.Any] : [.. comparators];
    }

    /// <summary>把一个 token 摊成若干条 <c>&gt;=1.2.3</c> 形状的比较子文本；空串表示 ANY。</summary>
    private static List<string> Descriptors(string token, bool includePrereleases)
    {
        var zero = includePrereleases ? "-0" : string.Empty;

        if (token is "*" or "x" or "X")
        {
            return [string.Empty];
        }

        if (token[0] == '^')
        {
            return CaretDescriptors(PartialVersion.Parse(token[1..]), zero);
        }

        if (token.StartsWith("~>", StringComparison.Ordinal))
        {
            return TildeDescriptors(PartialVersion.Parse(token[2..]), zero);
        }

        if (token[0] == '~')
        {
            return TildeDescriptors(PartialVersion.Parse(token[1..]), zero);
        }

        var op = string.Empty;
        foreach (var candidate in Operators)
        {
            if (token.StartsWith(candidate, StringComparison.Ordinal))
            {
                op = candidate;
                break;
            }
        }

        return XRangeDescriptors(op, PartialVersion.Parse(token[op.Length..]), zero);
    }

    private static List<string> XRangeDescriptors(string op, PartialVersion partial, string zero)
    {
        // 上游 `invalidXRangeOrder`：`1.x.3` 这种「X 后面又写实了」的不脱糖，落回比较子解析失败。
        if ((partial.Major is null && partial.Minor is not null)
            || (partial.Minor is null && partial.Patch is not null))
        {
            throw new FormatException($"Version '{partial.Raw}' has an X part in the wrong position.");
        }

        var majorIsX = partial.Major is null;
        var minorIsX = majorIsX || partial.Minor is null;
        var patchIsX = minorIsX || partial.Patch is null;
        if (op == "=" && patchIsX)
        {
            op = string.Empty;
        }

        if (partial.Major is not { } major)
        {
            return op is ">" or "<" ? ["<0.0.0-0"] : [string.Empty];
        }

        if (op.Length != 0 && patchIsX)
        {
            var minor = partial.Minor ?? 0;
            const long patch = 0;
            switch (op)
            {
                case ">":
                    op = ">=";
                    if (minorIsX)
                    {
                        major += 1;
                    }
                    else
                    {
                        minor += 1;
                    }

                    break;
                case "<=":
                    op = "<";
                    if (minorIsX)
                    {
                        major += 1;
                    }
                    else
                    {
                        minor += 1;
                    }

                    break;
            }

            var suffix = op == "<" ? "-0" : zero;
            return [$"{op}{major}.{minor}.{patch}{suffix}"];
        }

        if (minorIsX)
        {
            return [$">={major}.0.0{zero}", $"<{major + 1}.0.0-0"];
        }

        var stableMinor = partial.Minor!.Value;
        if (patchIsX)
        {
            return [$">={major}.{stableMinor}.0{zero}", $"<{major}.{stableMinor + 1}.0-0"];
        }

        // 没有 X：原样交回（保留 `v` / `=` 前缀与预发布、构建元数据）。
        return [op + partial.Raw];
    }

    private static List<string> CaretDescriptors(PartialVersion partial, string zero)
    {
        if (partial.Major is null)
        {
            return [string.Empty];
        }

        var major = partial.Major.Value;
        if (partial.Minor is null)
        {
            return [$">={major}.0.0{zero}", $"<{major + 1}.0.0-0"];
        }

        var minor = partial.Minor.Value;
        if (partial.Patch is null)
        {
            // 0.x 的 `^` 只放到下一个次版本：^0.1 是 >=0.1.0 <0.2.0-0。
            var upperForPartial = major == 0 ? $"<0.{minor + 1}.0-0" : $"<{major + 1}.0.0-0";
            return [$">={major}.{minor}.0{zero}", upperForPartial];
        }

        var patch = partial.Patch.Value;
        // ⚠️ 三段齐全时下界**不带** `-0`（上游 `replaceCaret` 只在两个 X 分支里用 `z`）：
        // 带了的话 `0.2.0-0` 会满足 `^0.2.0`，而实测是不满足。
        var lower = partial.Prerelease is null
            ? $">={major}.{minor}.{patch}"
            : $">={major}.{minor}.{patch}-{partial.Prerelease}";
        var upper = major == 0 && minor == 0
            ? $"<0.0.{patch + 1}-0"
            : major == 0
                ? $"<0.{minor + 1}.0-0"
                : $"<{major + 1}.0.0-0";
        return [lower, upper];
    }

    private static List<string> TildeDescriptors(PartialVersion partial, string zero)
    {
        if (partial.Major is null)
        {
            return [string.Empty];
        }

        var major = partial.Major.Value;
        if (partial.Minor is null)
        {
            return [$">={major}.0.0{zero}", $"<{major + 1}.0.0-0"];
        }

        var minor = partial.Minor.Value;
        var lower = partial.Patch is null
            ? $">={major}.{minor}.0{zero}"
            : partial.Prerelease is null
                ? $">={major}.{minor}.{partial.Patch.Value}"
                : $">={major}.{minor}.{partial.Patch.Value}-{partial.Prerelease}";
        return [lower, $"<{major}.{minor + 1}.0-0"];
    }

    private static List<string> HyphenDescriptors(PartialVersion from, PartialVersion to, bool includePrereleases)
    {
        var zero = includePrereleases ? "-0" : string.Empty;
        var lower = from.Major is null
            ? string.Empty
            : from.Minor is null
                ? $">={from.Major}.0.0{zero}"
                : from.Patch is null
                    ? $">={from.Major}.{from.Minor}.0{zero}"
                    : from.Prerelease is not null
                        ? $">={from.Major}.{from.Minor}.{from.Patch}-{from.Prerelease}"
                        : $">={from.Major}.{from.Minor}.{from.Patch}{zero}";

        var upper = to.Major is null
            ? string.Empty
            : to.Minor is null
                ? $"<{to.Major + 1}.0.0-0"
                : to.Patch is null
                    ? $"<{to.Major}.{to.Minor + 1}.0-0"
                    : to.Prerelease is not null
                        ? $"<={to.Major}.{to.Minor}.{to.Patch}-{to.Prerelease}"
                        : includePrereleases
                            ? $"<{to.Major}.{to.Minor}.{to.Patch + 1}-0"
                            : $"<={to.Major}.{to.Minor}.{to.Patch}";

        return [.. new[] { lower, upper }.Where(descriptor => descriptor.Length > 0)];
    }

    private static Comparator ParseComparator(string descriptor)
    {
        if (descriptor.Length == 0)
        {
            return Comparator.Any;
        }

        var op = string.Empty;
        foreach (var candidate in Operators)
        {
            if (descriptor.StartsWith(candidate, StringComparison.Ordinal))
            {
                op = candidate;
                break;
            }
        }

        var version = SemVer.TryParse(descriptor[op.Length..])
            ?? throw new FormatException($"Invalid comparator '{descriptor}' in a semver range.");
        return new Comparator(op, version);
    }

    /// <summary><c>1</c> / <c>1.2</c> / <c>1.2.3-alpha</c> / <c>1.x</c> 这类「可能缺段」的版本。</summary>
    private readonly record struct PartialVersion(
        string Raw,
        long? Major,
        long? Minor,
        long? Patch,
        string? Prerelease)
    {
        public static PartialVersion Parse(string text)
        {
            var match = PartialPattern().Match(text);
            if (!match.Success)
            {
                throw new FormatException($"Invalid version '{text}' in a semver range.");
            }

            return new PartialVersion(
                text,
                Numeric(match.Groups["major"], text),
                Numeric(match.Groups["minor"], text),
                Numeric(match.Groups["patch"], text),
                match.Groups["prerelease"].Success ? match.Groups["prerelease"].Value : null);
        }

        private static long? Numeric(Group group, string text)
        {
            if (!group.Success || group.Value is "x" or "X" or "*")
            {
                return null;
            }

            return long.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new FormatException($"Version '{text}' has a part that does not fit in a 64-bit integer.");
        }
    }

    /// <summary>一个比较子：操作符加一个边界版本；边界为空表示 ANY（<c>*</c>）。</summary>
    private readonly record struct Comparator(string Operator, SemVer? Version)
    {
        public static readonly Comparator Any = new(string.Empty, null);

        public bool Test(SemVer version)
        {
            if (Version is not { } bound)
            {
                return true;
            }

            var order = version.CompareTo(bound);
            return Operator switch
            {
                ">" => order > 0,
                ">=" => order >= 0,
                "<" => order < 0,
                "<=" => order <= 0,
                _ => order == 0,
            };
        }

        public override string ToString() => Version is { } bound ? Operator + bound.Version : "*";
    }

    [GeneratedRegex(
        "^[v=]?(?<major>0|[1-9][0-9]*|[xX*])"
        + "(?:\\.(?<minor>0|[1-9][0-9]*|[xX*])"
        + "(?:\\.(?<patch>0|[1-9][0-9]*|[xX*])"
        + "(?:-(?<prerelease>[0-9A-Za-z.-]+))?"
        + "(?:\\+(?<build>[0-9A-Za-z.-]+))?"
        + ")?)?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PartialPattern();

    [GeneratedRegex("^\\s*(?<from>\\S+)\\s+-\\s+(?<to>\\S+)\\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex HyphenPattern();

    [GeneratedRegex("(?<op><=|>=|<|>|=|~>|~|\\^)\\s+(?=[0-9vxX*])", RegexOptions.CultureInvariant)]
    private static partial Regex OperatorSpacePattern();

    [GeneratedRegex("\\s+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenSplit();
}
