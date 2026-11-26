namespace Dsh.Fs.Local.Tests;

using Dsh.Fs;

/// <summary>
/// 字面量编辑与行尾规范化（上游 <c>packages/fs/fs-local/src/fsio.ts</c>；
/// 判据 <c>tests/fsio.spec.ts</c> 的 <c>describe('applyLiteralEdit')</c> 6 条 ＋ 行尾往返 1 条）。
/// </summary>
/// <remarks>
/// <b>⚠️ 本片只落纯字符串那一块。</b> <c>fs-local</c> 其余判据（<c>probe</c>／<c>listDirectory</c>／
/// <c>writeFileAtomic</c>／<c>watch</c>／<c>readForEdit</c>）都要真实文件系统，留后、
/// 本片**不声明它们的后果**。
/// </remarks>
public sealed class LiteralEditTests
{
    private const string AnyPath = "f";

    /// <summary>一比一：替换唯一匹配。</summary>
    [Fact]
    public void ReplacesAUniqueMatch()
    {
        Assert.Equal(
            new LiteralEditResult("a X c", 1),
            LiteralEdit.Apply("a b c", "b", "X", replaceAll: false, AnyPath));
    }

    /// <summary>一比一：零匹配被拒（<c>FS_EDIT_NOT_FOUND</c>）。</summary>
    [Fact]
    public void RejectsZeroMatches()
    {
        var error = Assert.Throws<FsError>(
            () => LiteralEdit.Apply("a b c", "z", "X", replaceAll: false, AnyPath));

        Assert.Equal("FS_EDIT_NOT_FOUND", error.Code);
    }

    /// <summary>
    /// 一比一：空查找串被拒，**且不会死循环**。
    /// </summary>
    /// <remarks>
    /// 上游那条判据的标题是 <c>rejects an empty oldString without scanning forever</c>——
    /// 「不死循环」才是重点。如果实现漏了这道前置检查，<c>IndexOf("")</c> 永远返回 0、
    /// 计数循环永不前进，**测试会挂住而不是变红**。所以这里显式加超时，
    /// 让「挂住」变成一条失败断言。
    /// </remarks>
    [Fact]
    public async Task RejectsAnEmptyOldStringWithoutScanningForever()
    {
        var hunt = Task.Run(() =>
        {
            try
            {
                _ = LiteralEdit.Apply("a b c", string.Empty, "X", replaceAll: false, AnyPath);
                return (FsError?)null;
            }
            catch (FsError caught)
            {
                return caught;
            }
        });

        // 有界等待：挂住要变成一条失败断言，而不是等到 xunit 整轮超时。
        var winner = await Task.WhenAny(hunt, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(hunt, winner);
        // ↑ 挂了就说明「空查找串」那道前置检查漏了，IndexOf("") 永远返回 0、循环不前进。

        var error = Assert.IsType<FsError>(await hunt);
        Assert.Equal("FS_EDIT_NOT_FOUND", error.Code);
    }

    /// <summary>一比一：未要求全替换时，多处匹配被拒（<c>FS_AMBIGUOUS_EDIT</c>）。</summary>
    [Fact]
    public void RejectsMultipleMatchesWithoutReplaceAll()
    {
        var error = Assert.Throws<FsError>(
            () => LiteralEdit.Apply("a a a", "a", "X", replaceAll: false, AnyPath));

        Assert.Equal("FS_AMBIGUOUS_EDIT", error.Code);
    }

    /// <summary>一比一：要求全替换时替换每一处。</summary>
    [Fact]
    public void ReplacesAllMatchesWithReplaceAll()
    {
        Assert.Equal(
            new LiteralEditResult("X X X", 3),
            LiteralEdit.Apply("a a a", "a", "X", replaceAll: true, AnyPath));
    }

    /// <summary>一比一：跨规范化后的行尾也能匹配。</summary>
    [Fact]
    public void MatchesAcrossNormalizedLineEndings()
    {
        Assert.Equal(1, LiteralEdit.Apply("one\ntwo", "one\ntwo", "x", replaceAll: false, AnyPath).Replacements);
    }

    /// <summary>一比一：CRLF 文件往返——按 LF 匹配、写回 CRLF。</summary>
    [Fact]
    public void RoundTripsCrlfMatchingOnLfAndWritingBackCrlf()
    {
        var original = LiteralEdit.NormalizeLineEndings("one\r\ntwo\r\n");
        Assert.Equal("one\ntwo\n", original);

        var edited = LiteralEdit.Apply(original, "two", "TWO", replaceAll: false, AnyPath);

        Assert.Equal("one\r\nTWO\r\n", LiteralEdit.RestoreLineEndings(edited.Content, LineEndings.Crlf));
    }

    /// <summary>
    /// 甲：CRLF 的 <c>old_string</c> 也能匹配 LF 内容（查找串先规范化）。
    /// </summary>
    /// <remarks>
    /// <b>这是上游注释写明、判据没直接钉的一条。</b> 文件在读取时已被规整成 LF，
    /// 而调用方从别处复制的片段可能带 CRLF——不规范化就会「明明看得见却匹配不上」，
    /// 而那是最容易被误判成「文件变了」的失败。
    /// </remarks>
    [Fact]
    public void MatchesACrlfSearchStringAgainstLfContent()
    {
        var content = LiteralEdit.NormalizeLineEndings("one\r\ntwo\r\n");

        var edited = LiteralEdit.Apply(content, "one\r\ntwo", "x", replaceAll: false, AnyPath);

        Assert.Equal("x\n", edited.Content);
        Assert.Equal(1, edited.Replacements);
    }

    /// <summary>
    /// 乙：计数**不重叠**——<c>"aa"</c> 在 <c>"aaa"</c> 里算一次，与替换语义一致。
    /// </summary>
    /// <remarks>
    /// 若计数重叠（从 <c>found + 1</c> 继续）会数出 2，而 <c>Replace</c> 实际只替换 1 处——
    /// 「计数」与「替换」分岔，对外的 <c>replacements</c> 字段就是假的。
    /// </remarks>
    [Fact]
    public void CountsNonOverlappingOccurrencesLikeReplaceDoes()
    {
        Assert.Equal(1, LiteralEdit.CountOccurrences("aaa", "aa"));
        Assert.Equal(2, LiteralEdit.CountOccurrences("aaaa", "aa"));

        var edited = LiteralEdit.Apply("aaa", "aa", "X", replaceAll: true, AnyPath);
        Assert.Equal("Xa", edited.Content);
        Assert.Equal(1, edited.Replacements);
    }

    /// <summary>丙：<c>RestoreLineEndings</c> 在 LF 档上是恒等，且不改多余的空行。</summary>
    [Fact]
    public void RestoreLineEndingsIsIdentityForLfAndKeepsBlankLines()
    {
        Assert.Equal("a\n\nb", LiteralEdit.RestoreLineEndings("a\n\nb", LineEndings.Lf));
        Assert.Equal("a\r\n\r\nb", LiteralEdit.RestoreLineEndings("a\n\nb", LineEndings.Crlf));

        // 已经含 CRLF 的内容再做一次 CRLF 还原，不会变成 \r\r\n。
        Assert.Equal("a\r\nb", LiteralEdit.RestoreLineEndings("a\r\nb", LineEndings.Crlf));
    }
}
