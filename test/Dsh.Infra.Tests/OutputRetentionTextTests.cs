namespace Dsh.Infra.Tests;

/// <summary>
/// 留存量的叙述与截断（上游 <c>packages/util/output-retention/src/index.ts</c>；
/// 判据 <c>output-retention.spec.ts</c> 的
/// <c>describe('describeOmitted — false precision safety')</c> 3 条、
/// <c>describe('formatRetentionNotice')</c> 4 条、
/// <c>describe('truncateWithoutSplittingSurrogatePair')</c> 4 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §450 尾主推荐量 <c>util/output-retention</c>（460 行、41 条判据）。
/// 它有两个类（<c>ItemRetainer</c>／<c>TextRetainer</c>，含按字节推进的状态机与
/// UTF-8 边界裁剪）与三个纯函数。本片只落**最纯的那三个**（输入是字符串／数字／
/// 一个判别联合 ⇒ 零新增依赖、判据全部直呼）；两个 retainer 类
/// **不提供方法、不假装成功**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> <c>DescribeOmitted</c>／<c>FormatRetentionNotice</c>／
/// <c>TruncateWithoutSplittingSurrogatePair</c> 全仓零引用。
/// <c>Dsh.Ai.Tests/ContextSummaryTests</c> 那条「<c>MayCutASurrogatePairInHalf</c>」是
/// **反面**观察点（摘要**允许**切半）；<c>JsText</c>／<c>PatternPortability</c> 里的
/// surrogate 处理是遍历与转义、不做截断 ⇒ 都不是同一族。
/// </para>
/// </remarks>
public sealed class OutputRetentionTextTests
{
    /// <summary>一比一 <c>:322</c>：确切省略打出确切数字。</summary>
    [Fact]
    public void PrintsAnExactCountForExactOmission()
    {
        Assert.Equal("Omitted 3 items.", OutputRetentionText.DescribeOmitted(Omitted.Exact(3), "items"));
        Assert.Equal("Omitted 12 bytes.", OutputRetentionText.DescribeOmitted(Omitted.Exact(12), "bytes"));
    }

    /// <summary>一比一 <c>:327</c>：未知省略**不打数字**（假精确防护的核心）。</summary>
    [Fact]
    public void PrintsNoCountForUnknownOmission()
    {
        Assert.Equal(
            "More lines were omitted.",
            OutputRetentionText.DescribeOmitted(Omitted.Unknown, "lines"));

        // ⚠️ 正对照：这条断言必须真的**不含任何数字**——
        // 否则「编一个 0 出来」也能通过。
        Assert.DoesNotContain('0', OutputRetentionText.DescribeOmitted(Omitted.Unknown, "lines"));
    }

    /// <summary>一比一 <c>:331</c>：什么都没省略时是空串。</summary>
    [Fact]
    public void ReturnsEmptyStringWhenNothingWasOmitted()
    {
        Assert.Equal(string.Empty, OutputRetentionText.DescribeOmitted(Omitted.None, "chars"));
    }

    /// <summary>一比一 <c>:346</c>：标准化省略句与工具恢复指引用**一个空格**连接。</summary>
    [Fact]
    public void JoinsTheStandardizedOmissionClauseWithTheToolRecoveryGuidance()
    {
        var output = OutputRetentionText.FormatRetentionNotice(
            Omitted.Exact(25),
            "items",
            _ => "Results capped at 100. Narrow the pattern, path, or include to see more.");

        Assert.Equal(
            "Omitted 25 items. Results capped at 100. Narrow the pattern, path, or include to see more.",
            output);
    }

    /// <summary>一比一 <c>:354</c>：什么都没省略时，空的那半整个消失。</summary>
    [Fact]
    public void OmitsTheEmptyHalfWhenNothingWasOmitted()
    {
        Assert.Equal(
            "Recovery text.",
            OutputRetentionText.FormatRetentionNotice(Omitted.None, "items", _ => "Recovery text."));

        // ⚠️ 正对照：不能留前导空格。上面那条 `Assert.Equal` 已经钉住首字符，
        // 这里再显式做一次「不以空格开头」。
        Assert.False(
            OutputRetentionText.FormatRetentionNotice(Omitted.None, "items", _ => "Recovery text.")
                .StartsWith(' '));
    }

    /// <summary>一比一 <c>:359</c>：工具不给恢复文本时，省略句自己站住（尾部不带空格）。</summary>
    [Fact]
    public void OmitsTheEmptyHalfWhenTheToolSuppliesNoRecoveryText()
    {
        var output = OutputRetentionText.FormatRetentionNotice(Omitted.Exact(2), "items", _ => string.Empty);

        Assert.Equal("Omitted 2 items.", output);
        Assert.False(output.EndsWith(' '));
    }

    /// <summary>
    /// 一比一 <c>:364</c>：恢复构建器收到的是**整份省略元数据**，能按数量/上限制句。
    /// </summary>
    [Fact]
    public void PassesTheFullNoticeToTheRecoveryBuilder()
    {
        // 上游那条判据用 `notice.limit` 区分 head 与 headTail（`limit` 可能是数字或
        // `{head, tail}` 对）。本仓这一格的可观察后果是：**回调必须真的收到元数据**，
        // 而不只是一句已经拼好的叙述——否则它无法按 count 组句。
        var seen = new List<Omitted>();
        var output = OutputRetentionText.FormatRetentionNotice(
            Omitted.Exact(500),
            "bytes",
            omitted =>
            {
                seen.Add(omitted);
                return "Kept 2000B head + 2000B tail.";
            });

        Assert.Equal("Omitted 500 bytes. Kept 2000B head + 2000B tail.", output);
        Assert.Single(seen);

        // ⚠️ 回调拿到的必须与入参**同值**（含 Count），否则它没法组句。
        Assert.Equal(OmittedKind.Exact, seen[0].Kind);
        Assert.Equal(500, seen[0].Count);
    }

    /// <summary>一比一 <c>:380</c>：按 UTF-16 码元数截断。</summary>
    [Fact]
    public void CapsAtMaxCharsUtf16CodeUnits()
    {
        Assert.Equal("abc", OutputRetentionText.TruncateWithoutSplittingSurrogatePair("abcdef", 3));
        Assert.Equal(string.Empty, OutputRetentionText.TruncateWithoutSplittingSurrogatePair("abcdef", 0));
        Assert.Equal("a", OutputRetentionText.TruncateWithoutSplittingSurrogatePair("abcdef", 1));
    }

    /// <summary>一比一 <c>:386</c>：在上限之内的文本原样返回。</summary>
    [Fact]
    public void ReturnsTextWithinTheCapUnchanged()
    {
        Assert.Equal("abc", OutputRetentionText.TruncateWithoutSplittingSurrogatePair("abc", 3));
        Assert.Equal("abc", OutputRetentionText.TruncateWithoutSplittingSurrogatePair("abc", 9));
        Assert.Equal(string.Empty, OutputRetentionText.TruncateWithoutSplittingSurrogatePair(string.Empty, 0));
    }

    /// <summary>一比一 <c>:392</c>：切口落在代理对内部时，丢掉不配对的那半。</summary>
    [Fact]
    public void DropsTheUnpairedHalfWhenTheCapLandsInsideASurrogatePair()
    {
        // "😀" 是两个码元：cap=3 会只留下它的高代理 ⇒ 必须丢掉。
        Assert.Equal("ab", OutputRetentionText.TruncateWithoutSplittingSurrogatePair("ab😀cd", 3));
        Assert.Equal("ab😀", OutputRetentionText.TruncateWithoutSplittingSurrogatePair("ab😀cd", 4));
        Assert.Equal(string.Empty, OutputRetentionText.TruncateWithoutSplittingSurrogatePair("😀😀", 1));
        Assert.Equal("😀", OutputRetentionText.TruncateWithoutSplittingSurrogatePair("😀😀", 3));
    }

    /// <summary>
    /// 一比一 <c>:400</c>：**任何**上限下都不以孤立高代理结尾（性质式断言）。
    /// </summary>
    [Fact]
    public void NeverEndsInALoneHighSurrogateAtAnyCap()
    {
        const string text = "a😀b😀c";

        for (var maxChars = 0; maxChars <= text.Length; maxChars += 1)
        {
            var capped = OutputRetentionText.TruncateWithoutSplittingSurrogatePair(text, maxChars);

            // ① 不长于上限。
            Assert.True(capped.Length <= maxChars);

            // ② 不以孤立高代理结尾。
            Assert.False(capped.Length > 0 && char.IsHighSurrogate(capped[^1]));

            // ③ 它确实是原文本的前缀（不是重排、不是修复）。
            Assert.Equal(text[..capped.Length], capped);
        }
    }
}
