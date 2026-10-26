using System.Globalization;
using System.Text.RegularExpressions;

namespace Dsh.Semver;

/// <summary>
/// 上游 `semver@7.8` 的 `SemVer` 值：严格解析、按 SemVer 2.0.0 的优先级比较，构建元数据不参与比较。
/// </summary>
/// <remarks>
/// <para>
/// 严格这一半容易看漏：上游 `new SemVer()` 先 <c>version.trim()</c> 再匹配 <c>FULL</c>，而 <c>FULL</c> 里带 <c>v?</c>。
/// 于是 <c>v1.2.3</c> 与 <c>" 1.2.3 "</c> **都能解析成功**，但 <see cref="Version"/> 只给出 <c>1.2.3</c>——
/// <see cref="Raw"/> 与它不相等。<c>profile-compatibility.ts</c> 的 <c>isExactPluginVersion</c> 正是靠这个差
/// 把 <c>plugin@v1.2.3</c> 判成「不规范」（上游用例里有这一条）。所以两个属性都得留着。
/// </para>
/// <para>
/// 数字段用 <see cref="long"/>：上游 JS 是 double，超出 2^53 会静默失去精度；本仓判非法（`C182`）。
/// </para>
/// </remarks>
public sealed partial class SemVer : IComparable<SemVer>, IComparable, IEquatable<SemVer>
{
    /// <summary>上游的 <c>MAX_LENGTH</c>：判在**原始**串上（不是 trim 之后），超了就不解析。</summary>
    public const int MaxLength = 256;

    /// <summary>
    /// 上游的 <c>MAX_SAFE_INTEGER</c>（2^53-1）：三个数字段任一超过它，<c>new SemVer</c> 就抛
    /// <c>Invalid major version</c>，于是 <c>valid</c> 给 <c>null</c>。这不是「溢出保护」，
    /// 是上游**逐字**的边界——`9007199254740991.0.0` 合法，`9007199254740992.0.0` 不合法（实测，见 golden）。
    /// </summary>
    public const long MaxSafeInteger = 9007199254740991L;

    private readonly string[] _prerelease;
    private readonly string[] _build;

    private SemVer(long major, long minor, long patch, string[] prerelease, string[] build, string raw)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        _prerelease = prerelease;
        _build = build;
        Raw = raw;
        Version = prerelease.Length == 0
            ? $"{major}.{minor}.{patch}"
            : $"{major}.{minor}.{patch}-{string.Join('.', prerelease)}";
    }

    /// <summary>主版本号。</summary>
    public long Major { get; }

    /// <summary>次版本号。</summary>
    public long Minor { get; }

    /// <summary>修订号。</summary>
    public long Patch { get; }

    /// <summary>预发布标识符，逐段原样保留（<c>["alpha", "1"]</c>）。空表示这是正式版。</summary>
    public IReadOnlyList<string> Prerelease => _prerelease;

    /// <summary>构建元数据，逐段原样保留。不参与比较，也不出现在 <see cref="Version"/> 里。</summary>
    public IReadOnlyList<string> Build => _build;

    /// <summary>调用方交进来的原始串（含 <c>v</c> 前缀与两侧空白，如果有的话）。</summary>
    public string Raw { get; }

    /// <summary>规范写法的版本号，**不含**构建元数据：<c>1.2.3</c> / <c>1.2.3-alpha.1</c>。</summary>
    public string Version { get; }

    /// <summary>这个版本是不是预发布。</summary>
    public bool IsPrerelease => _prerelease.Length > 0;

    /// <summary>严格解析；不合法（或超长、或数字段溢出）给 <c>null</c>。</summary>
    /// <param name="text">待解析的版本串。</param>
    /// <returns>解析结果，或 <c>null</c>。</returns>
    public static SemVer? TryParse(string? text)
    {
        if (text is null || text.Length > MaxLength)
        {
            return null;
        }

        var match = VersionPattern().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        if (!long.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !long.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !long.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
            || major > MaxSafeInteger
            || minor > MaxSafeInteger
            || patch > MaxSafeInteger)
        {
            return null;
        }

        var prerelease = match.Groups["prerelease"].Success
            ? match.Groups["prerelease"].Value.Split('.')
            : [];
        var build = match.Groups["build"].Success
            ? match.Groups["build"].Value.Split('.')
            : [];
        return new SemVer(major, minor, patch, prerelease, build, text);
    }

    /// <inheritdoc/>
    public int CompareTo(SemVer? other)
    {
        if (other is null)
        {
            return 1;
        }

        var order = Major.CompareTo(other.Major);
        if (order != 0)
        {
            return order;
        }

        order = Minor.CompareTo(other.Minor);
        if (order != 0)
        {
            return order;
        }

        order = Patch.CompareTo(other.Patch);
        if (order != 0)
        {
            return order;
        }

        // 有预发布的那个**更小**：1.0.0-alpha < 1.0.0。
        if (_prerelease.Length == 0)
        {
            return other._prerelease.Length == 0 ? 0 : 1;
        }

        if (other._prerelease.Length == 0)
        {
            return -1;
        }

        var shared = Math.Min(_prerelease.Length, other._prerelease.Length);
        for (var index = 0; index < shared; index++)
        {
            order = CompareIdentifier(_prerelease[index], other._prerelease[index]);
            if (order != 0)
            {
                return order;
            }
        }

        // 前缀相同则**段数多的更大**：1.0.0-alpha < 1.0.0-alpha.1。
        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    /// <inheritdoc/>
    int IComparable.CompareTo(object? obj) => obj switch
    {
        null => 1,
        SemVer other => CompareTo(other),
        _ => throw new ArgumentException("Object is not a SemVer.", nameof(obj)),
    };

    /// <inheritdoc/>
    public bool Equals(SemVer? other) => other is not null && CompareTo(other) == 0;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is SemVer other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Version);

    /// <inheritdoc/>
    public override string ToString() => Version;

    /// <summary>两个版本的优先级关系。</summary>
    /// <param name="left">左值。</param>
    /// <param name="right">右值。</param>
    /// <returns>负数 / 零 / 正数，同 <see cref="CompareTo(SemVer)"/>。</returns>
    public static int Compare(SemVer left, SemVer right) => left.CompareTo(right);

    /// <summary>上游 <c>semver.valid(x) !== null</c>：是不是一个规范的版本号。</summary>
    /// <param name="text">待判定的串。</param>
    /// <returns>合法为 <c>true</c>。</returns>
    public static bool Valid(string? text) => TryParse(text) is not null;

    /// <summary>上游 <c>semver.satisfies(version, range, options)</c>：版本不合法、范围不合法都给 <c>false</c>。</summary>
    /// <param name="version">版本串。</param>
    /// <param name="range">范围串。</param>
    /// <param name="includePrereleases">是否让预发布参与匹配（上游 dsh 一律传 <c>true</c>）。</param>
    /// <returns>满足为 <c>true</c>。</returns>
    public static bool Satisfies(string? version, string? range, bool includePrereleases = true)
    {
        if (TryParse(version) is not { } parsed || range is null)
        {
            return false;
        }

        try
        {
            return SemVerRange.Parse(range, includePrereleases).Test(parsed);
        }
        // 上游 `satisfies` 把 `new Range(...)` 的 TypeError 吞掉返回 false——非法范围是「不满足」，
        // 不是「抛给调用方」。空串范围**不**在此列：那是合法的 `*`，闸门在调用方（`range.trim() !== ''`）。
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// 预发布标识符的比较：两个数字按数值比、数字**小于**字母数字、两个字母数字按序数比。
    /// </summary>
    private static int CompareIdentifier(string left, string right)
    {
        var leftNumeric = IsNumericIdentifier(left);
        var rightNumeric = IsNumericIdentifier(right);
        if (leftNumeric && rightNumeric)
        {
            // 两边都没有前导零 ⇒ 先比长度再按序数比，与按数值比等价且不怕溢出。
            return left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right);
        }

        if (leftNumeric)
        {
            return -1;
        }

        return rightNumeric ? 1 : string.CompareOrdinal(left, right);
    }

    private static bool IsNumericIdentifier(string text)
    {
        foreach (var character in text)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return text.Length > 0;
    }

    // 上游 `re[t.FULL]`。`\d` 必须写成 [0-9]：.NET 的 `\d` 是 Unicode 十进制数字，而 JS 的只认 ASCII。
    [GeneratedRegex(
        "^v?(?<major>0|[1-9][0-9]*)\\.(?<minor>0|[1-9][0-9]*)\\.(?<patch>0|[1-9][0-9]*)"
        + "(?:-(?<prerelease>(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
        + "(?:\\.(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*))?"
        + "(?:\\+(?<build>[0-9A-Za-z-]+(?:\\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionPattern();
}
