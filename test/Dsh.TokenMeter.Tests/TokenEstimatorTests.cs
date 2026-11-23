namespace Dsh.TokenMeter.Tests;

using Dsh.Ai;

/// <summary>
/// 固定密度启发式计价的判据（上游 <c>token-meter/src/estimate.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 三条轴：</b>
/// ① 所有取整向上（低估最危险）；② 系统消息**不加块级开销**；③ 图片的卸载标记不影响计价。
/// </para>
/// <para>
/// <b>⚠️ 为什么"同一个内容永远同一个数"值得判。</b> 压缩决策（§577 选区间、§580 算预算）
/// 全读这个数；两处算出不同的数，就会出现"按 A 的账决定压缩、按 B 的账判断是否超限"，
/// 从而压缩在错误的时刻触发。**那种错很难归因。**
/// </para>
/// </remarks>
public sealed class TokenEstimatorTests
{
    private static SystemMessage System(params ContentBlock[] blocks) =>
        new(new MessageId("s"), blocks);

    private static UserMessage User(params ContentBlock[] blocks) =>
        new(new MessageId("u"), blocks, UserMessageSource.Instance);

    [Fact]
    public void RoundsUpNeverDown()
    {
        // ⚠️ 1 个字符 / 4 = 0.25 ⇒ 必须向上取整成 1，不是 0。
        //    低估 token 会让预算算得比实际宽——请求可能在"看起来没超"的时候被 provider 拒掉。
        var one = TokenEstimator.EstimateContent([new TextBlock("a")]);
        var four = TokenEstimator.EstimateContent([new TextBlock("abcd")]);
        var five = TokenEstimator.EstimateContent([new TextBlock("abcde")]);

        // 1 字符：ceil(1/4)=1 + 块开销 4 = 5
        Assert.Equal(5, one);
        // 4 字符：ceil(4/4)=1 + 4 = 5
        Assert.Equal(5, four);
        // 5 字符：ceil(5/4)=2 + 4 = 6
        Assert.Equal(6, five);
    }

    [Fact]
    public void AddsPerBlockOverheadForText()
    {
        // 两个文本块各自加 4 的块开销——不是"整体加一次"。
        var two = TokenEstimator.EstimateContent([new TextBlock("abcd"), new TextBlock("abcd")]);

        Assert.Equal(10, two);
    }

    [Fact]
    public void PricesToolCallsByNameAndArgumentsSeparately()
    {
        // ⚠️ 名字与参数**分别**向上取整再相加。合成一次取整会少算。
        //    name "ab" ⇒ ceil(2/4)=1；arguments 5 字符 ⇒ ceil(5/4)=2；块开销 4 ⇒ 7。
        var block = new ToolCallBlock(new ToolCallId("c1"), "ab", "abcde");

        Assert.Equal(7, TokenEstimator.EstimateContent([block]));
    }

    [Fact]
    public void PricesReasoningBlocksLikeText()
    {
        // 推理块与文本块同一算法（都是"文本内容 + 块开销"）。
        var reasoning = TokenEstimator.EstimateContent([new ReasoningBlock("abcd")]);
        var text = TokenEstimator.EstimateContent([new TextBlock("abcd")]);

        Assert.Equal(text, reasoning);
    }

    [Fact]
    public void PricesAnImageByItsReferenceNotByItsBytes()
    {
        // ⚠️ 图片按**引用结构**计价，不是按字节数多少去换算内容量。
        //    一张 10MB 的图不会因此值 250 万 token——请求里发的是引用。
        //
        // ⚠️ 这条判据的第一版写的是"两个价格完全相等"，它错了：引用结构里**含 `bytes` 字段**，
        //    而那个数字本身有长度（"10" 两字符 vs "10000000" 八字符），所以价格会差几个 token。
        //    上游的 `JSON.stringify(reference)` 同样如此。**正确的不变式是"数量级不变"**：
        //    字节数涨 100 万倍，价格只差几个 token。
        var small = Image("att-1", bytes: 10);
        var huge = Image("att-1", bytes: 10_000_000);

        var smallPrice = TokenEstimator.EstimateContent([small]);
        var hugePrice = TokenEstimator.EstimateContent([huge]);

        Assert.True(
            hugePrice - smallPrice <= 4,
            $"a 10MB image must not cost meaningfully more than a 10-byte one "
            + $"(got {smallPrice} vs {hugePrice})");
    }

    [Fact]
    public void IgnoresTheOffloadMarkWhenPricingAnImage()
    {
        // ⚠️ 卸载标记是**本地状态**，不影响请求里那张图的价格。
        //    把它算进结构价，会让"刚卸载完"的图片凭空变贵或变便宜。
        //
        // ⚠️ **这条判据的第一版只比较 live 与 offloaded 的价格相等**，而它抓不到"标记被算进去"
        //    这个变异：两个价格会**同时**多出同样长度的字段（`"offloaded":"0"` 与 `"offloaded":"1"`
        //    长度相同），所以它们仍然相等。**判"两个东西相等"防不住"两者都错"。**
        //
        // 正确做法：钉住**绝对价格**，并且与一个不含该字段的参照系对齐——
        // 图片的引用结构是 type + 附件 id + 媒体类型 + 字节数，把它拼出来算一遍。
        var live = Image("att-1", offloaded: false);
        var offloaded = Image("att-1", offloaded: true);

        var livePrice = TokenEstimator.EstimateContent([live]);
        Assert.Equal(livePrice, TokenEstimator.EstimateContent([offloaded]));

        // 绝对价格：结构 JSON 里只有 type/attachment/mediaType/bytes 四项，不含 offloaded。
        var reference = "{\"type\":\"image\",\"attachment\":\"att-1\","
            + "\"mediaType\":\"image/png\",\"bytes\":1}";
        var expected = TokenEstimator.BlockOverhead
            + (int)Math.Ceiling((double)reference.Length / TokenEstimator.CharsPerToken);
        Assert.Equal(expected, livePrice);
    }

    [Fact]
    public void AddsRoleOverheadToANonSystemMessage()
    {
        // 普通消息 = 内容 + 角色框架 4。
        var message = User(new TextBlock("abcd"));

        // 内容 = 1 + 4 = 5；角色 = 4 ⇒ 9
        Assert.Equal(9, TokenEstimator.EstimateMessage(message));
    }

    [Fact]
    public void DoesNotAddBlockOverheadToASystemMessage()
    {
        // ⚠️ 本片最容易写错的一格：系统提示序列化成纯字符串，**没有块级开销**。
        //    同一个文本块放进系统消息与放进普通消息，价格必须不同（差 4）。
        var system = TokenEstimator.EstimateMessage(System(new TextBlock("abcd")));
        var user = TokenEstimator.EstimateMessage(User(new TextBlock("abcd")));

        // 系统：ceil(4/4)=1 + 角色 4 = 5（无块开销）
        Assert.Equal(5, system);
        // 普通：1 + 块开销 4 + 角色 4 = 9
        Assert.Equal(9, user);
        Assert.Equal(user - 4, system);
    }

    [Fact]
    public void PricesAnEmptySystemPromptAsZero()
    {
        // ⚠️ 空系统提示 = "没有系统提示"，价格 0。
        //    只算角色开销 4 会让"没有系统提示"和"有一个极短的提示"看起来一样贵。
        Assert.Equal(0, TokenEstimator.EstimateSystemMessage(System()));
    }

    [Fact]
    public void PricesANonEmptySystemPromptWithRoleOverhead()
    {
        Assert.Equal(5, TokenEstimator.EstimateSystemMessage(System(new TextBlock("abcd"))));
    }

    [Fact]
    public void ReturnsZeroForNoTools()
    {
        Assert.Equal(0, TokenEstimator.EstimateToolsTokens(null));
        Assert.Equal(0, TokenEstimator.EstimateToolsTokens(string.Empty));
    }

    [Fact]
    public void PricesToolSchemasByTheirJsonLength()
    {
        // 8 字符 ⇒ ceil(8/4)=2 + 块开销 4 = 6
        Assert.Equal(6, TokenEstimator.EstimateToolsTokens("abcdefgh"));
    }

    [Fact]
    public void IsDeterministicForTheSameContent()
    {
        // ⚠️ 同一个内容永远同一个数——上游模块注释的承诺。
        //    压缩决策与预算换算都读这个数；不一致会让压缩在错误的时刻触发。
        var blocks = new ContentBlock[] { new TextBlock("hello"), new TextBlock("世界") };

        Assert.Equal(
            TokenEstimator.EstimateContent(blocks),
            TokenEstimator.EstimateContent(blocks));
    }

    [Fact]
    public void PricesAnImageOnlyOnceAcrossCalls()
    {
        // 纯函数：不应有隐藏状态。两次调用结果相同（与排序、调用次序无关）。
        var block = Image("att-9");
        var first = TokenEstimator.EstimateContent([block]);
        var second = TokenEstimator.EstimateContent([block]);

        Assert.Equal(first, second);
    }

    [Fact]
    public void PricesAnEmptyContentAsZero()
    {
        Assert.Equal(0, TokenEstimator.EstimateContent([]));
    }

    private static ImageBlock Image(string id, long bytes = 1, bool offloaded = false) =>
        new(
            new ImageAttachmentRef(
                AttachmentId: new AttachmentId(id),
                MediaType: ImageMediaType.Png,
                Bytes: bytes,
                Width: 1,
                Height: 1),
            Offloaded: offloaded);
}
