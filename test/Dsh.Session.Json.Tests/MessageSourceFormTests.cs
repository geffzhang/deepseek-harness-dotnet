namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>消息来源的 `form` 面：六个形态的读写往返 + 四条"该在不在"的判据（`C169` 第一半）。</summary>
/// <remarks>
/// <para>
/// <b>`kind` 与 `form` 是两条独立的轴。</b> `kind` 答"谁产出的"，`form` 答"这是哪一类内容"；
/// 多个生产者共用一个 form，一个生产者也可能在一次会话里产多个。上游把这套 mixin
/// （`ContextFormed`）只混进声明了它的来源，所以本仓的 `Form` 也**只出现在那些子类上**。
/// </para>
/// <para>
/// <b>往返按**字节**判，不按字段判。</b> 字段比得再全，也判不出"少写一个键"——
/// 而少写一个键正是这一层最容易犯的错（`sections` 只写 name 忘了 text 之类）。
/// 判据取自磁盘上的真实形状：写出去之后再读回来、再写一遍，两段文本必须相同。
/// </para>
/// </remarks>
public sealed class MessageSourceFormTests
{
    private const string SnapshotRow =
        "{\"kind\":\"runtime-context\",\"form\":\"snapshot\",\"sections\":["
        + "{\"name\":\"time\",\"text\":\"2026-10-26\"},"
        + "{\"name\":\"cwd\",\"text\":\"/repo\"}]}";

    /// <summary>六个形态各来一条真实形状的来源对象。</summary>
    public static TheoryData<string, string> Forms => new()
    {
        { "instructions", "{\"kind\":\"runtime-context\",\"form\":\"instructions\"}" },
        { "catalog", "{\"kind\":\"runtime-context\",\"form\":\"catalog\"}" },
        { "relay", "{\"kind\":\"runtime-context\",\"form\":\"relay\"}" },
        { "recall", "{\"kind\":\"runtime-context\",\"form\":\"recall\"}" },
        { "snapshot", SnapshotRow },
        {
            "notice",
            "{\"kind\":\"runtime-context\",\"form\":\"notice\",\"summary\":\"tool failed twice\"}"
        },
    };

    [Theory]
    [MemberData(nameof(Forms))]
    public void RoundTripsEveryContextFormByteForByte(string form, string row)
    {
        var source = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + row + "}"),
            "test");

        // 判别确实落到了那一个 form 上——只比字节的话，读成"没有 form"再原样写回也会绿。
        Assert.Equal(form, MessageSources.FormOf(source)?.Kind);
        Assert.Equal(row, SessionJsonText.Render(MessageJson.EncodeSource(source)));
    }

    [Fact]
    public void KeepsTheSectionsInOrderAndInFullText()
    {
        var source = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + SnapshotRow + "}"),
            "test");

        var snapshot = Assert.IsType<SnapshotMessageSourceForm>(MessageSources.FormOf(source));
        Assert.Equal(["time", "cwd"], snapshot.Sections.Select(section => section.Name));
        Assert.Equal(["/repo"], snapshot.Sections.Skip(1).Select(section => section.Text));
    }

    /// <summary>`sections` 只属于 `snapshot`——多带一个就是"半懂的形状"。</summary>
    [Fact]
    public void RejectsSectionsOutsideSnapshotForm()
    {
        var failure = Assert.Throws<SessionFormatException>(() => MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse(
                "{\"source\":{\"kind\":\"runtime-context\",\"form\":\"notice\",\"summary\":\"x\","
                + "\"sections\":[{\"name\":\"a\",\"text\":\"b\"}]}}"),
            "test"));

        Assert.Contains("sections require snapshot form", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>`summary` 只属于 `notice`。</summary>
    [Fact]
    public void RejectsSummaryOutsideNoticeForm()
    {
        var failure = Assert.Throws<SessionFormatException>(() => MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse(
                "{\"source\":{\"kind\":\"runtime-context\",\"form\":\"relay\",\"summary\":\"x\"}}"),
            "test"));

        Assert.Contains("summary requires notice form", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>`snapshot` 不给 `sections` 等于"声明了快照却丢了快照"。</summary>
    [Fact]
    public void RequiresSectionsForSnapshotForm()
    {
        var failure = Assert.Throws<SessionFormatException>(() => MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse(
                "{\"source\":{\"kind\":\"runtime-context\",\"form\":\"snapshot\"}}"),
            "test"));

        Assert.Contains("sections", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>`form` 的词汇表是闭的（上游 `Literal(form, [...])` 就是这六个）。</summary>
    [Fact]
    public void RejectsAnUnknownForm()
    {
        var failure = Assert.Throws<SessionFormatException>(() => MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse(
                "{\"source\":{\"kind\":\"runtime-context\",\"form\":\"banner\"}}"),
            "test"));

        Assert.Contains("is not a known context form", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>基础映射表里的四种来源**不带** form，带上就是错的。</summary>
    /// <remarks>
    /// 这条不是"顺手加的"：`UserMessageSource` 是**无字段单例**，它装不下 form，
    /// 而"装不下却收下了"会让值静默丢掉——所以必须在读的时候就拒。
    /// </remarks>
    [Fact]
    public void RejectsAFormOnASourceThatCannotCarryOne()
    {
        var failure = Assert.Throws<SessionFormatException>(() => MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse(
                "{\"source\":{\"kind\":\"user\",\"form\":\"relay\"}}"),
            "test"));

        Assert.Contains("cannot carry a form", failure.Message, StringComparison.Ordinal);
    }
}
