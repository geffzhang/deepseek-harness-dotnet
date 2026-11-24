namespace Dsh.Infra;

using System.Text;

/// <summary>
/// 流首 UTF-8 BOM 的剥离器（<c>E001</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它为什么必须存在：</b>WHATWG 的 <c>TextDecoder</c> 在**流开始时**自动剥掉 UTF-8 BOM，
/// 而 .NET 的 <see cref="Decoder"/> **不剥**。于是同一份带 BOM 的输入，上游读到的首个字段名
/// 正常，本仓的首个字段名会带一个不可见的 <c>U+FEFF</c> 前缀——JSON 解析失败，
/// 或者参数里多出一个隐形字符。外部表现是"工具偶尔抽风"，极难定位。
/// </para>
/// <para>
/// <b>⚠️ BOM 会被拆在两个 chunk 里。</b> 一个 3 字节的 BOM 完全可能只有第一个字节
/// （<c>0xEF</c>）落在首 chunk，此时解码器解出**零个字符**。把它当"首个结果非空"
/// 去判就会错过剥离时机。所以本类的判据是"**首个非空解码结果**"，
/// 而不是"首个 chunk"。
/// </para>
/// <para>
/// <b>⚠️ 从不 <c>flush</c>。</b> <see cref="Decoder"/> 的 <c>flush</c> 会把不完整的
/// 多字节序列强行解成替换字符；流式通道不该在流中途做这件事。
/// </para>
/// <para>
/// <b>⚠️ 禁止用 chunk 长度之类的启发式。</b> "首 chunk 只有 1 字节 ⇒ 那一定是 BOM 的
/// 第一个字节"听起来成立，但同样成立的是"对面发了一个 1 字节的 ASCII 帧"。
/// 本类只认 <c>U+FEFF</c> 这个字符本身，不猜字节。
/// </para>
/// </remarks>
public sealed class LeadingBomStripper
{
    /// <summary>UTF-8 BOM 解码后的字符。</summary>
    public const char Bom = '\uFEFF';

    private readonly Decoder _decoder;
    private bool _seenNonEmpty;

    /// <summary>造一个剥离器。</summary>
    /// <param name="encoding">要用的编码；<see langword="null"/> 时用 UTF-8。</param>
    public LeadingBomStripper(Encoding? encoding = null) =>
        _decoder = (encoding ?? Encoding.UTF8).GetDecoder();

    /// <summary>是否已经见过首个非空解码结果。</summary>
    /// <remarks>
    /// <b>⚠️ 它只为可观察性存在</b>（判据要能分辨"还没剥"与"已经剥过"），
    /// 不参与任何逻辑判断——用两个布尔表达一个三态是 bug 的温床。
    /// </remarks>
    public bool HasSeenText => _seenNonEmpty;

    /// <summary>
    /// 解一段字节，并按需剥掉流首的 BOM。
    /// </summary>
    /// <param name="bytes">这一段字节（可以是 BOM 的一部分）。</param>
    /// <returns>解出的文本；可能为空串（字节不足以构成一个字符）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> 为 <see langword="null"/>。</exception>
    public string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        // ⚠️ **不能用 `GetCharCount` 判"有没有解出字符"。**
        //    `GetCharCount(bytes, flush: false)` 对**不完整**的多字节序列会**预留**一个替换字符的位置
        //    ⇒ 一个孤立的 `0xEF` 它会返回 1，而不是 0。照它判就会把一个还没凑齐的 BOM
        //    当成"已经解出了一个字符"，于是剥 BOM 的时机被白白消耗掉
        //    （§616 首轮就是这么错的，两条跨 chunk 判据当场红）。
        //
        //    正确的观察面是 **`Convert` 的 `bytesUsed`**：它说"这一段到底吃掉了多少字节"。
        //    零意味着这一段一个完整字符都没凑出来（典型：BOM 的第一个字节）。
        // UTF-8 解出的字符数**不超过**字节数（最坏是全 ASCII 的 1:1），所以这是安全上界。
        var chars = new char[bytes.Length];
        _decoder.Convert(bytes, chars, flush: false, out var bytesUsed, out var written, out _);

        if (bytesUsed == 0 || written == 0)
        {
            // 这一段只凑出了半个字符。**状态不动**——下一个 chunk 续上后，
            // 那才可能是"首个非空结果"。
            return string.Empty;
        }

        var span = chars.AsSpan(0, written);

        if (!_seenNonEmpty)
        {
            _seenNonEmpty = true;
            if (span.Length > 0 && span[0] == Bom)
            {
                return span[1..].ToString();
            }
        }

        return span.ToString();
    }

    /// <summary>
    /// 只剥流首那一次：把一个**完整**文本的 BOM 去掉。
    /// </summary>
    /// <param name="text">已解码的文本。</param>
    /// <returns>去掉首个 <see cref="Bom"/> 之后的文本。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 它只剥**第一个**字符，不是 <c>TrimStart</c>。</b> 一个合法的正文完全可能
    /// 以 <c>U+FEFF</c> 开头（那是零宽不换行空格，JSON 里可以出现在字符串内）——
    /// 只在"流首"剥，才不会被误伤。这与 <c>E001</c> 的措辞一致：
    /// 剥的是**流首**那一个 BOM，不是文本里所有 BOM。
    /// </remarks>
    public static string Strip(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length > 0 && text[0] == Bom ? text[1..] : text;
    }
}
