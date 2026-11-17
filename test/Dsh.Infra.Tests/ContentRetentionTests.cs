namespace Dsh.Infra.Tests;

using System.Text;

/// <summary>
/// 文本与不可分割图片的有序头尾留存（上游
/// <c>packages/spill/spill-policy/src/retention.ts</c>；判据
/// <c>tests/retention.spec.ts</c> 8 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据全部直呼 <c>retainContent</c></b>，price 是传入回调 ⇒ 估价完全可控，
/// 不需要文件系统或服务栈。
/// </para>
/// <para>
/// <b>⚠️ 形状差（§198）：</b> 上游 <c>Buffer.byteLength(t,'utf8')</c> →
/// <see cref="Encoding.UTF8"/> 的 <c>GetByteCount</c>；上游按 UTF-16 码元切、
/// C# <see cref="string"/> 索引同为码元 ⇒ 逐字对应。
/// 图片引用用本片自带的 <see cref="RetainableImage"/>（`Dsh.Infra` 不引用 `Dsh.Ai`）。
/// </para>
/// </remarks>
public sealed class ContentRetentionTests
{
    private static RetainableBlock T(string value) => new RetainableBlock.TextBlock(value);

    private static RetainableBlock Img(string name) =>
        new RetainableBlock.ImageBlock(new RetainableImage($"sha256:{new string(name[0], 64)}", "image/png", 1, 1, 1));

    private static int Price(RetainableBlock block) => block switch
    {
        RetainableBlock.TextBlock text => text.Content.Length,
        _ => 2,
    };

    /// <summary>一比一 <c>:17</c>：两张图留在原位，中间文本被截断。</summary>
    [Fact]
    public void KeepsBothImagesInTheirOriginalPositionsAroundATruncatedMiddleText()
    {
        var first = Img("a");
        var last = Img("b");

        var result = ContentRetention.RetainContent(
            [T("AA"), first, T("B1B2B3B4B5"), last, T("CC")], 12, Price);

        Assert.Equal([T("AA"), first, T("B1")], result.Head);
        Assert.Equal([T("B5"), last, T("CC")], result.Tail);
        Assert.Equal(6, result.OmittedBytes);
        Assert.Equal(0, result.OmittedImages);
    }

    /// <summary>一比一 <c>:26</c>：中间那张图与其两侧的中间文本一起被省略。</summary>
    [Fact]
    public void OmitsAMiddleImageTogetherWithTheSurroundingMiddleText()
    {
        var result = ContentRetention.RetainContent(
            [T(new string('A', 20)), Img("a"), T(new string('C', 20))], 10, Price);

        Assert.Equal([T("AAAAA")], result.Head);
        Assert.Equal([T("CCCCC")], result.Tail);
        Assert.Equal(30, result.OmittedBytes);
        Assert.Equal(1, result.OmittedImages);
    }

    /// <summary>一比一 <c>:34</c>：不跨越一张在留存边界上放不下的图。</summary>
    [Fact]
    public void DoesNotCrossAnImageThatCannotFitWhollyAtARetainedBoundary()
    {
        var result = ContentRetention.RetainContent(
            [T("A"), Img("a"), T("B")], 6,
            block => block is RetainableBlock.ImageBlock ? 5 : Price(block));

        Assert.Equal([T("A")], result.Head);
        Assert.Equal([T("B")], result.Tail);
        Assert.Equal(0, result.OmittedBytes);
        Assert.Equal(1, result.OmittedImages);
    }

    /// <summary>
    /// 一比一 <c>:41</c>：开头与结尾重叠的内容绝不重复。
    /// </summary>
    /// <remarks>
    /// 这条钉的是「中间那块共用文本按已吃掉的字符数续切」——
    /// 少了它同一段文本会在 head 与 tail 里各出现一次。
    /// </remarks>
    [Fact]
    public void NeverDuplicatesOverlappingHeadAndTailContent()
    {
        var result = ContentRetention.RetainContent([T("AB"), Img("a"), T("CD")], 100, Price);

        Assert.Equal([T("AB"), Img("a"), T("CD")], result.Head.Concat(result.Tail));
        Assert.Equal(0, result.OmittedBytes);
        Assert.Equal(0, result.OmittedImages);

        // ⚠️ 上面那档预算足够大、head 循环一次吃掉全部，**tail 循环根本不进入**——
        // 它钉不到「共用文本按已吃掉的字符数续切」这条路径。
        // 补一档只有单块文本、预算只够两端的场景：head 吃 AB、tail 必须从 E 之后接着切。
        var shared = ContentRetention.RetainContent([T("ABCDEFGH")], 4, Price);
        Assert.Equal([T("AB")], shared.Head);
        Assert.Equal([T("GH")], shared.Tail);
        Assert.Equal(4, shared.OmittedBytes);
    }

    /// <summary>一比一 <c>:48</c>：通知把预算吃光时全都省略。</summary>
    [Fact]
    public void OmitsEverythingWhenTheNoticesConsumeTheBudget()
    {
        var result = ContentRetention.RetainContent([T("雪"), Img("a")], 0, Price);

        Assert.Empty(result.Head);
        Assert.Empty(result.Tail);
        Assert.Equal(3, result.OmittedBytes);
        Assert.Equal(1, result.OmittedImages);
    }

    /// <summary>一比一 <c>:56</c>：文本的最小框架开销超过剩余预算时，连后缀也省略。</summary>
    [Fact]
    public void OmitsATextSuffixWhenItsMinimumFramingCostExceedsTheRemainingBudget()
    {
        var result = ContentRetention.RetainContent(
            [T("ABC")], 4,
            block => block is RetainableBlock.TextBlock text ? text.Content.Length + 4 : Price(block));

        Assert.Empty(result.Head);
        Assert.Empty(result.Tail);
        Assert.Equal(3, result.OmittedBytes);
        Assert.Equal(0, result.OmittedImages);
    }

    /// <summary>一比一 <c>:64</c>：丢掉留存前缀处不完整的代理对。</summary>
    [Fact]
    public void DropsAnIncompleteSurrogatePairAtTheRetainedPrefix()
    {
        var result = ContentRetention.RetainContent([T("A😀middleZ")], 4, Price);

        Assert.Equal([T("A")], result.Head);
        Assert.Equal([T("eZ")], result.Tail);
        Assert.Equal(Encoding.UTF8.GetByteCount("😀middl"), result.OmittedBytes);
    }

    /// <summary>一比一 <c>:74</c>：两端都不切开代理对。</summary>
    [Fact]
    public void DoesNotSplitASurrogatePairAtEitherRetainedEnd()
    {
        var result = ContentRetention.RetainContent([T("A😀middle😀Z")], 5, Price);

        Assert.Equal([T("A😀")], result.Head);
        Assert.Equal([T("Z")], result.Tail);
        Assert.Equal(Encoding.UTF8.GetByteCount("middle😀"), result.OmittedBytes);
    }
}
