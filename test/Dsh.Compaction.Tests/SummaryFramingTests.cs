namespace Dsh.Compaction.Tests;

using Dsh.Ai;

/// <summary>
/// 摘要准入与包装的判据（上游 <c>compaction-basic/summarizer.ts</c> 的三个纯函数）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 三条轴：</b>
/// ① 含图必须**抛**而不是过滤；② 框架必须让摘要成对可切；③ <c>max-tokens</c> 必须算失败。
/// </para>
/// </remarks>
public sealed class SummaryFramingTests
{
    private static TextBlock T(string text) => new(text);

    private static ImageBlock Img() =>
        new(
            new ImageAttachmentRef(
                AttachmentId: new AttachmentId("att-1"),
                MediaType: ImageMediaType.Png,
                Bytes: 1,
                Width: 1,
                Height: 1),
            Offloaded: false);

    [Fact]
    public void KeepsOnlyTextBlocks()
    {
        var blocks = new ContentBlock[] { T("a"), T("b") };

        var text = SummaryFraming.SummaryText(blocks);

        Assert.Equal(["a", "b"], text.Select(block => block.Text));
    }

    [Fact]
    public void RejectsAnImageInsteadOfFilteringItOut()
    {
        // ⚠️ 上游注释是 "Reject visual output and keep only text"——**先拒再留**，
        //    不是"把图片挑掉继续"。悄悄丢图会让摘要缺一块而不自知。
        var blocks = new ContentBlock[] { T("a"), Img(), T("b") };

        var error = Assert.Throws<CompactionSummaryException>(() => SummaryFraming.SummaryText(blocks));

        Assert.Equal("UNSUPPORTED_CONTENT", error.Code);
    }

    [Fact]
    public void RejectsAnImageEvenWhenImageIsTheOnlyBlock()
    {
        // 只有图、没有文本时同样是"含图 ⇒ 抛"，不是"文本为空 ⇒ 抛"。
        var error = Assert.Throws<CompactionSummaryException>(
            () => SummaryFraming.SummaryText([Img()]));

        Assert.Equal("UNSUPPORTED_CONTENT", error.Code);
    }

    [Fact]
    public void AllowsAnEmptySummary()
    {
        // 空输入不抛——"没有内容"由调用方判（上游在 summarizeWithLlm 里判"没有非空文本"）。
        // ⚠️ 两件事分开判，诊断才能说清是"含图"还是"输出没用"。
        Assert.Empty(SummaryFraming.SummaryText([]));
    }

    [Fact]
    public void FramesTheSummaryBetweenATagPair()
    {
        var framed = SummaryFraming.FrameSummary([T("body")]);

        Assert.Equal(3, framed.Count);
        Assert.Contains(SummaryFraming.SummaryOpenTag, Assert.IsType<TextBlock>(framed[0]).Text, StringComparison.Ordinal);
        Assert.Equal("body", Assert.IsType<TextBlock>(framed[1]).Text);
        Assert.Equal(SummaryFraming.SummaryCloseTag, Assert.IsType<TextBlock>(framed[2]).Text);
    }

    [Fact]
    public void PutsThePreambleInTheFirstBlockOnly()
    {
        // 框架文字只在第一块——把它重复到每块会让摘要在请求里显得啰嗦且浪费 token。
        var framed = SummaryFraming.FrameSummary([T("a"), T("b")]);

        Assert.Contains(SummaryFraming.CheckpointPreamble, Assert.IsType<TextBlock>(framed[0]).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(SummaryFraming.CheckpointPreamble, Assert.IsType<TextBlock>(framed[1]).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(SummaryFraming.CheckpointPreamble, Assert.IsType<TextBlock>(framed[3]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitsTheOpenTagExactlyOnceAcrossTheWholeMessage()
    {
        // ⚠️ 这一条钉"成对且唯一"：后续按标签切摘要的消费者依赖它。
        //    若摘要本体里恰好也含开标签，那是摘要自己的内容——这里只判**框架**加了恰好一次。
        var framed = SummaryFraming.FrameSummary([T("a"), T("b")]);
        var joined = string.Join(
            "\n",
            framed.OfType<TextBlock>().Select(block => block.Text));

        Assert.Equal(1, CountOccurrences(joined, SummaryFraming.SummaryOpenTag));
        Assert.Equal(1, CountOccurrences(joined, SummaryFraming.SummaryCloseTag));
        // 开标签必须在闭标签之前。
        Assert.True(
            joined.IndexOf(SummaryFraming.SummaryOpenTag, StringComparison.Ordinal)
            < joined.IndexOf(SummaryFraming.SummaryCloseTag, StringComparison.Ordinal));
    }

    [Fact]
    public void PreservesSummaryBlockBoundaries()
    {
        // ⚠️ 不把多个摘要块拼成一个大字符串：拼掉会丢失"若干独立条目"这个结构。
        var framed = SummaryFraming.FrameSummary([T("one"), T("two"), T("three")]);

        Assert.Equal(5, framed.Count);
        Assert.Equal("one", Assert.IsType<TextBlock>(framed[1]).Text);
        Assert.Equal("two", Assert.IsType<TextBlock>(framed[2]).Text);
        Assert.Equal("three", Assert.IsType<TextBlock>(framed[3]).Text);
    }

    [Fact]
    public void TreatsMaxTokensAsAFailure()
    {
        // ⚠️ 截断的 checkpoint 会静默丢失对话的尾巴——而压缩的目的正是"让后来的模型知道之前发生过什么"。
        //    丢掉尾巴的摘要比不压缩更糟：它看起来完整、实际缺一段。
        var error = SummaryFraming.FinishError(MaxTokensFinish.Instance);

        Assert.NotNull(error);
        Assert.Equal("MAX_TOKENS", error.Code);
        Assert.Contains("incomplete checkpoint", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TreatsAnErrorFinishAsAFailureCarryingItsCode()
    {
        var error = SummaryFraming.FinishError(new ErrorFinish(new LlmFailure("boom", "rate-limited")));

        Assert.NotNull(error);
        Assert.Equal("rate-limited", error.Code);
        Assert.Equal("boom", error.Message);
    }

    [Fact]
    public void TreatsAnAbortedFinishAsAFailure()
    {
        var error = SummaryFraming.FinishError(new AbortedFinish(new LlmFailure("cancelled", "aborted")));

        Assert.NotNull(error);
        Assert.Equal("aborted", error.Code);
    }

    [Fact]
    public void TreatsStopAsSuccess()
    {
        Assert.Null(SummaryFraming.FinishError(StopFinish.Instance));
    }

    [Fact]
    public void TreatsToolCallsAsSuccess()
    {
        // 工具调用出现在摘要输出里虽然意外，但那不是"摘要不可用"的证据——
        // 内容由 SummaryText 判（它会发现"没有文本"）。两件事分开判。
        Assert.Null(SummaryFraming.FinishError(ToolCallsFinish.Instance));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
