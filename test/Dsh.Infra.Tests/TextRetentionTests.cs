namespace Dsh.Infra.Tests;

using System.Text;

/// <summary>
/// 按字节裁剪文本流（上游 <c>packages/util/output-retention/src/index.ts</c> 的
/// <c>TextRetainer</c>；判据 <c>output-retention.spec.ts</c> 的
/// <c>describe('TextRetainer — utf8')</c> 一组与 <c>TextRetainer — head/tail</c> 一组）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §451 落了同包三个纯函数；本片落它旁边那个**有状态**的
/// 字节裁剪器（三档策略 ＋ 前缀累加器 ＋ 后缀滚动窗口 ＋ 收尾 UTF-8 边界裁剪）。
/// 全仓 <c>TextRetainer</c>／<c>TrimTrailingPartialUtf8</c>／
/// <c>TrimLeadingContinuationUtf8</c> 零引用；
/// <c>ReleasedV0PayloadValidation</c> 里的 <c>omittedBytes</c> 是**格式 schema 的字段名**，
/// 不是同一个裁剪实现。
/// </para>
/// <para>
/// <b>⚠️ 本片核心断言是「返回的文本不含 U+FFFD」</b>——它钉的是「切口处不留下半个码点」。
/// 上游用 <c>TextDecoder</c> 的非致命解码（畸形字节 → U+FFFD），所以
/// 「不含替换字符」**不是解码器的功劳，而是两处裁剪的功劳**：
/// 少了任何一处，边界上的半个码点就会变成 <c>�</c>。
/// </para>
/// </remarks>
public sealed class TextRetentionTests
{
    private const string ReplacementChar = "\uFFFD";

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>一比一 <c>:206</c>：前缀切口裁掉半个码点，不产出 U+FFFD。</summary>
    [Fact]
    public void TrimsAPartialCodepointAtTheHeadCutInsteadOfEmittingReplacement()
    {
        // '€' 是 3 字节（E2 82 AC）。2 字节前缀上限留下 'a'(61) ＋ '€' 的第一个字节(E2)；
        // 那个残缺的 lead 必须裁掉，而不是解码成替换字符。
        var retainer = new TextRetainer(TextRetentionStrategy.Head(2));
        retainer.Push("a€b"); // bytes: 61 E2 82 AC 62

        var result = retainer.Finish();

        Assert.Equal("a", result.Text);
        Assert.DoesNotContain(ReplacementChar, result.Text, StringComparison.Ordinal);

        // 省略数按**实际返回**的字节算，含被边界裁剪丢掉的 E2：5 − 1 = 4
        // （不是裁剪前的预算 3，那会高估保留的文本）。
        Assert.Equal(OmittedKind.Exact, result.OmittedBytes.Kind);
        Assert.Equal(4, result.OmittedBytes.Count);
    }

    /// <summary>一比一 <c>:221</c>：后缀切口裁掉开头的半个码点。</summary>
    [Fact]
    public void TrimsALeadingPartialCodepointAtTheTailCut()
    {
        // 后缀 2 字节上限保留 AC 62——AC 是延续字节（'€' 的中间），
        // 开头的延续字节要丢掉，让后缀从边界开始。
        var retainer = new TextRetainer(TextRetentionStrategy.Tail(2));
        retainer.Push("a€b");

        var result = retainer.Finish();

        Assert.Equal("b", result.Text);
        Assert.DoesNotContain(ReplacementChar, result.Text, StringComparison.Ordinal);
        Assert.Equal(4, result.OmittedBytes.Count);
    }

    /// <summary>
    /// 一比一 <c>:234</c>：省略数等于**实际缺失**的字节，跨 headTail 边界裁剪也对。
    /// </summary>
    /// <remarks>
    /// 上游注释特别标注这是回归点：确切数必须等于「总数 − 裁剪后保留」，
    /// **绝不是裁剪前的预算**。
    /// </remarks>
    [Fact]
    public void OmittedCountMatchesTheBytesActuallyAbsentAcrossAHeadTailBoundaryTrim()
    {
        // 'a€€b' 共 8 字节。headBytes 2 留 'a'＋残缺 E2 → 裁成 'a'(1)；
        // tailBytes 2 留 残缺 AC＋'b' → 裁成 'b'(1)。保留 2 字节 ⇒ 省略 8−2 = 6。
        var retainer = new TextRetainer(TextRetentionStrategy.HeadTail(2, 2));
        retainer.Push("a€€b");

        var result = retainer.Finish();
        var retainedBytes = Utf8(result.Text).Length;

        Assert.Equal(OmittedKind.Exact, result.OmittedBytes.Kind);
        Assert.Equal(8 - retainedBytes, result.OmittedBytes.Count);
    }

    /// <summary>一比一 <c>:247</c>：恰好放得下的完整多字节码点原样保留。</summary>
    [Fact]
    public void PreservesAWholeMultibyteCodepointThatFitsExactly()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Head(3));
        retainer.Push("€x"); // '€' 恰好 3 字节
        Assert.Equal("€", retainer.Finish().Text);
    }

    /// <summary>一比一 <c>:253</c>：不在省略缺口上重组码点。</summary>
    [Fact]
    public void DoesNotReconstructACodepointAcrossTheOmittedMiddle()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.HeadTail(2, 2));
        retainer.Push("€€€"); // 9 字节

        var result = retainer.Finish();

        Assert.DoesNotContain(ReplacementChar, result.Text, StringComparison.Ordinal);
        Assert.True(result.Truncated);
    }

    /// <summary>一比一 <c>:263</c>：接受裸字节块。</summary>
    [Fact]
    public void AcceptsARawByteArrayChunk()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Head(2));
        retainer.Push(Utf8("xy"));
        retainer.Push(Utf8("z"));
        Assert.Equal("xy", retainer.Finish().Text);
    }

    /// <summary>一比一 <c>:270</c>：前缀切口裁掉残缺的 2 字节码点。</summary>
    [Fact]
    public void TrimsAPartialTwoByteCodepointAtTheHeadCut()
    {
        // 'é' 是 2 字节（C3 A9）。2 字节上限留 'a'(61) ＋ 'é' 的 lead(C3)⇒ 残缺。
        var retainer = new TextRetainer(TextRetentionStrategy.Head(2));
        retainer.Push("aé"); // bytes: 61 C3 A9

        var result = retainer.Finish();
        Assert.Equal("a", result.Text);
        Assert.DoesNotContain(ReplacementChar, result.Text, StringComparison.Ordinal);
    }

    /// <summary>一比一 <c>:280</c>：前缀切口裁掉残缺的 4 字节码点（emoji）。</summary>
    [Fact]
    public void TrimsAPartialFourByteCodepointAtTheHeadCut()
    {
        // '😀' 是 4 字节（F0 9F 98 80）。3 字节上限留 'a' ＋ 前两个字节 ⇒ 残缺 4 字节序列。
        var retainer = new TextRetainer(TextRetentionStrategy.Head(3));
        retainer.Push("a😀"); // bytes: 61 F0 9F 98 80

        var result = retainer.Finish();
        Assert.Equal("a", result.Text);
        Assert.DoesNotContain(ReplacementChar, result.Text, StringComparison.Ordinal);
    }

    /// <summary>一比一 <c>:290</c>：恰好放得下的完整 4 字节码点保留。</summary>
    [Fact]
    public void KeepsAWholeFourByteCodepointThatFitsExactly()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Head(4));
        retainer.Push("😀x");
        Assert.Equal("😀", retainer.Finish().Text);
    }

    /// <summary>
    /// 一比一 <c>:296</c>：切口停在**一整串游离延续字节**上时不动它。
    /// </summary>
    /// <remarks>
    /// 整串都是延续字节、找不到 lead ⇒ 裁剪器放弃（不是可裁的残缺序列），
    /// 留给非致命解码器替换。这里只断言省略数的口径没被这档搞乱。
    /// </remarks>
    [Fact]
    public void LeavesAHeadCutEndingOnAStrayContinuationRunUntouched()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Head(2));
        retainer.Push([0x80, 0x80, 0x7a]);

        var result = retainer.Finish();

        // 裁剪器没有把这两个字节当成残缺序列吃掉；只有尾部的 'z' 被 2 字节上限省略。
        Assert.Equal(OmittedKind.Exact, result.OmittedBytes.Kind);
        Assert.Equal(1, result.OmittedBytes.Count);
    }

    /// <summary>
    /// 一比一 <c>:310</c>：切口停在**非法 lead 字节**上时不动它。
    /// </summary>
    /// <remarks>
    /// <c>0xF8</c> 不是合法的 UTF-8 lead（只有 <c>0x00–0xF7</c> 能当 lead）。
    /// 裁剪器把它认成「不是 lead」（预期长度 0）并原样留下，
    /// 而不是去裁一个幻想的残缺序列。
    /// </remarks>
    [Fact]
    public void LeavesAHeadCutEndingOnAnInvalidLeadByteUntouched()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Head(1));
        retainer.Push([0xf8, 0x61]); // 0xF8 保留，'a' 被 1 字节上限丢弃

        var result = retainer.Finish();
        Assert.Equal(OmittedKind.Exact, result.OmittedBytes.Kind);
        Assert.Equal(1, result.OmittedBytes.Count);
    }

    /// <summary>
    /// 前缀策略的逐档行为（上游 <c>TextRetainer — head/tail</c> 一组）。
    /// </summary>
    [Fact]
    public void HeadKeepsThePrefixAndCountsOmittedBytesExactly()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Head(3));
        Assert.True(retainer.Push(Utf8("abc")).Kept);
        Assert.Equal("abc", retainer.Finish().Text);

        // 推过上限：从这一块起开始省略。
        var over = new TextRetainer(TextRetentionStrategy.Head(3));
        over.Push(Utf8("abc"));
        var decision = over.Push(Utf8("de"));
        Assert.False(decision.Kept);
        Assert.True(decision.Truncated);
        Assert.Equal("abc", over.Finish().Text);
        Assert.Equal(2, over.Finish().OmittedBytes.Count);
    }

    /// <summary>后缀策略：只留最后 N 字节，旧块随窗口滑出被丢。</summary>
    [Fact]
    public void TailKeepsTheFinalBytesAndReportsExactOmission()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Tail(3));
        retainer.Push(Utf8("ab"));
        retainer.Push(Utf8("cd"));
        retainer.Push(Utf8("ef"));

        var result = retainer.Finish();
        Assert.Equal("def", result.Text);
        Assert.Equal(3, result.OmittedBytes.Count);
    }

    /// <summary>流短于上限时全都留下，省略为 none。</summary>
    [Fact]
    public void KeepsEverythingWhenTheStreamIsUnderTheCap()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.Head(100));
        retainer.Push("hello");
        retainer.Push(" world");

        var result = retainer.Finish();
        Assert.Equal("hello world", result.Text);
        Assert.False(result.Truncated);
        Assert.Equal(OmittedKind.None, result.OmittedBytes.Kind);
    }

    /// <summary>
    /// headTail 覆盖整段流时不双计（上游 <c>does not double-count when head+tail cover the whole stream</c>）。
    /// </summary>
    [Fact]
    public void DoesNotDoubleCountWhenHeadAndTailCoverTheWholeStream()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.HeadTail(3, 3));
        retainer.Push(Utf8("abcd")); // 4 字节，head 3 + tail 3 覆盖全部

        var result = retainer.Finish();
        Assert.False(result.Truncated);
        Assert.Equal(OmittedKind.None, result.OmittedBytes.Kind);
        Assert.Equal("abcd", result.Text);
    }

    /// <summary>
    /// 一比一 <c>:149</c>：什么都没有省略、而码点跨在 head|tail 分界上时，
    /// **不许**因为分开裁剪而把它弄坏。
    /// </summary>
    [Fact]
    public void DoesNotDropACodepointSpanningTheHeadTailSplitWhenNothingIsOmitted()
    {
        // 'a€b' = 61 E2 82 AC 62（5 字节）；head 2 + tail 3 恰好覆盖全部。
        // '€' 的 3 字节横跨 head(2) 与 tail(3) 的分界 ⇒ 必须拼起来整体解码。
        var retainer = new TextRetainer(TextRetentionStrategy.HeadTail(2, 3));
        retainer.Push("a€b");

        var result = retainer.Finish();

        Assert.Equal("a€b", result.Text);
        Assert.DoesNotContain(ReplacementChar, result.Text, StringComparison.Ordinal);
        Assert.False(result.Truncated);
    }

    /// <summary>空流什么都不省略。</summary>
    [Fact]
    public void AnEmptyStreamOmitsNothing()
    {
        var retainer = new TextRetainer(TextRetentionStrategy.HeadTail(2, 2));
        var result = retainer.Finish();

        Assert.Equal(string.Empty, result.Text);
        Assert.False(result.Truncated);
        Assert.Equal(OmittedKind.None, result.OmittedBytes.Kind);
    }

    /// <summary>一比一 <c>:193</c>：非整数／负字节预算被拒。</summary>
    [Fact]
    public void RejectsNonIntegerOrNegativeByteBudgets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new TextRetainer(TextRetentionStrategy.Head(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new TextRetainer(TextRetentionStrategy.Tail(-5)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new TextRetainer(TextRetentionStrategy.HeadTail(2, -1)));

        // 正对照：零与正常值都合法。
        Assert.Equal(string.Empty, new TextRetainer(TextRetentionStrategy.Head(0)).Finish().Text);
        Assert.NotNull(new TextRetainer(TextRetentionStrategy.HeadTail(0, 0)));
    }
}
