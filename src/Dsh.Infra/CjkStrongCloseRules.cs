namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>
/// 标点收尾的星号强强调在紧邻 CJK 正文时是否闭合。
/// 只剥上游 cjkFriendlyStrong 的纯判定；micromark tokenizer 与渲染由宿主负责。
/// </summary>
public static partial class CjkStrongCloseRules
{
    /// <summary>上游 attentionSequence 至少两个星号才能触发 CJK 特例。</summary>
    public const int MinimumMarkerCount = 2;

    [GeneratedRegex(@"\p{P}|\p{S}", RegexOptions.CultureInvariant)]
    private static partial Regex UnicodePunctuation();

    /// <summary>
    /// CommonMark 已经判闭时不再看这里；本判定只回答额外的 cjkStrongClose 是否为真。
    /// </summary>
    /// <param name="markerCount">attentionSequence 的长度。</param>
    /// <param name="previous">序列前一个字符，上游的 previous code。</param>
    /// <param name="next">序列后一个字符，上游的 code。</param>
    public static bool ShouldClose(int markerCount, char previous, char next)
    {
        return markerCount >= MinimumMarkerCount
            && IsUnicodePunctuation(previous)
            && IsCjkCharacter(next);
    }

    /// <summary>与 micromark 的 unicodePunctuation 一致：Unicode P 或 S 类。</summary>
    public static bool IsUnicodePunctuation(char value) => UnicodePunctuation().IsMatch(value.ToString());

    /// <summary>
    /// 五个 Script_Extensions 的常用区间：Han / Hiragana / Katakana / Hangul / Bopomofo。
    /// 用区间而非 UnicodeCategory，因为「汉字」在 Unicode 类别里是 OtherLetter。
    /// </summary>
    public static bool IsCjkCharacter(char value) => value switch
    {
        >= '\u3400' and <= '\u4DBF' => true,   // CJK 扩展 A
        >= '\u4E00' and <= '\u9FFF' => true,   // CJK 统一汉字
        >= '\uF900' and <= '\uFAFF' => true,   // 兼容汉字
        >= '\u3040' and <= '\u309F' => true,   // 平假名
        >= '\u30A0' and <= '\u30FF' => true,   // 片假名
        >= '\uAC00' and <= '\uD7AF' => true,   // 韩文音节
        >= '\u3100' and <= '\u312F' => true,   // 注音符号
        >= '\u31A0' and <= '\u31BF' => true,   // 注音扩展
        _ => false,
    };
}
