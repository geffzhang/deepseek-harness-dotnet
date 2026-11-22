namespace Dsh.Tools.Tests;

/// <summary>
/// 反馈条目规范化与命令校验判据（上游 <c>feedback/command-feedback</c> 的
/// <c>recordFeedback</c>／<c>executeFeedbackCommand</c> 纯逻辑部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本组判据的核心是"键缺席"与"空值"的区别。</b> 上游用条件展开
/// <c>...(text.length === 0 ? {} : { text })</c>，空文本**不放这个键**。
/// 所以判据查的是 <see cref="IReadOnlyDictionary{TKey,TValue}.ContainsKey"/>，
/// 不是"值是否为空串"——后者在两种实现下都成立，区分不出。
/// </para>
/// <para>
/// <b>⚠️ 空白容忍与空白拒绝是两条不同的路径，不能合并。</b>
/// 命令输入全空白 ⇒ 拒绝且不留事件；直接规范化空文本 ⇒ 可以记录（只是不放 text 键）。
/// </para>
/// </remarks>
public sealed class FeedbackRecordShapeTests
{
    [Fact]
    public void TrimsSurroundingWhitespaceFromTheText()
    {
        var payload = FeedbackRecordShape.Normalize("  页面卡了  ", null);

        Assert.Equal("页面卡了", payload["text"]);
    }

    [Fact]
    public void OmitsTheTextFieldWhenTheTextIsBlankRatherThanStoringAnEmptyString()
    {
        // ⚠️ 这里查的是"键在不在"，不是"值是不是空串"——后者在两种实现下都成立。
        Assert.False(FeedbackRecordShape.Normalize(null, null).ContainsKey("text"));
        Assert.False(FeedbackRecordShape.Normalize("", null).ContainsKey("text"));
        Assert.False(FeedbackRecordShape.Normalize("   \t \n ", null).ContainsKey("text"));
    }

    [Fact]
    public void OmitsTheCategoryFieldWhenNoCategoryWasSupplied()
    {
        Assert.False(FeedbackRecordShape.Normalize("有文字", null).ContainsKey("category"));
        Assert.False(FeedbackRecordShape.Normalize("有文字", "").ContainsKey("category"));

        // 给了分类就带上。
        Assert.Equal("task-result", FeedbackRecordShape.Normalize("有文字", "task-result")["category"]);
    }

    [Fact]
    public void KeepsAnEntryThatHasNeitherTextNorCategory()
    {
        // ⚠️ 上游明确要求：两者都没有**仍然记录**。产品界面可能只让用户点一个"不满意"，
        //    那条空条目本身就是反馈信号。所以这里必须是空字典而不是 null/抛异常。
        var payload = FeedbackRecordShape.Normalize(null, null);

        Assert.Empty(payload);
    }

    [Fact]
    public void KeepsACategoryOnlyEntry()
    {
        // 只有分类的条目：分类在、text 不在。
        var payload = FeedbackRecordShape.Normalize(null, "service-stability");

        Assert.False(payload.ContainsKey("text"));
        Assert.Equal("service-stability", payload["category"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n ")]
    public void RejectsABlankCommandInput(string rawInput)
    {
        Assert.False(FeedbackRecordShape.IsRecordableCommandInput(rawInput));

        // 拒绝时必须给出 usage 文本——那是用户能照着改的唯一线索。
        var refusal = FeedbackRecordShape.RefusalFor(rawInput);
        Assert.NotNull(refusal);
        Assert.Contains("Feedback text is required.", refusal, StringComparison.Ordinal);
        Assert.Contains(FeedbackRecordShape.Usage, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsANonBlankCommandInput()
    {
        Assert.True(FeedbackRecordShape.IsRecordableCommandInput("有点慢"));
        Assert.Null(FeedbackRecordShape.RefusalFor("有点慢"));
    }

    [Fact]
    public void NullCommandInputIsRejected()
    {
        Assert.False(FeedbackRecordShape.IsRecordableCommandInput(null));
        Assert.NotNull(FeedbackRecordShape.RefusalFor(null));
    }

    [Fact]
    public void PublishesTheFixedCategoryOrder()
    {
        // 顺序是这份清单的一部分：产品界面按它陈列，改顺序会改变用户看到的排列。
        Assert.Equal(
            [
                "task-result",
                "instruction-following",
                "product-interaction",
                "service-stability",
                "resource-cost",
                "security-privacy-permission",
                "other",
            ],
            FeedbackRecordShape.Categories);
    }
}
