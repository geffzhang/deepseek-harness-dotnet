namespace Dsh.SessionQuery.Tests;

using Dsh.SessionQuery;

/// <summary>
/// 事件文档过滤的判据（上游 <c>filterSessionEventDocuments</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 事件过滤与会话过滤的组合规则一致</b>（条件 AND、值 OR），
/// 但它多一个 <c>text</c> 条件——那个条件**每次判定都编译一次正则**，
/// 所以正确性依赖 <see cref="TextFilterTests"/> 那一组。
/// </remarks>
public sealed class EventFilterTests
{
    private sealed record Doc(
        long Seq,
        long Timestamp,
        string EventType,
        SessionEventSurface Surface,
        string Text) : SessionEventSearchDocument;

    private static Doc Document(
        long seq,
        string text = "body",
        string type = "assistant/message",
        SessionEventSurface surface = SessionEventSurface.Current,
        long timestamp = 1000) =>
        new(seq, timestamp, type, surface, text);

    [Fact]
    public void NoFiltersKeepsEverything()
    {
        var documents = new[] { Document(1), Document(2) };

        Assert.Equal(2, SessionFilters.FilterSessionEventDocuments(documents).Count);
    }

    [Fact]
    public void SeqRangeIsInclusive()
    {
        var documents = new[] { Document(1), Document(2), Document(3) };
        var filter = new SessionSeqFilter(new SessionResultRange(1, 3));

        Assert.Equal(3, SessionFilters.FilterSessionEventDocuments(documents, [filter]).Count);
    }

    [Fact]
    public void SeqRangeExcludesOutside()
    {
        var documents = new[] { Document(1), Document(5), Document(9) };
        var filter = new SessionSeqFilter(new SessionResultRange(2, 8));

        Assert.Equal("5", SessionFilters.FilterSessionEventDocuments(documents, [filter])
            .Single().Seq.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TimeRangeUsesTimestamps()
    {
        var documents = new[] { Document(1, timestamp: 100), Document(2, timestamp: 500) };
        var filter = new SessionTimeFilter(new SessionResultRange(200, 600));

        var kept = SessionFilters.FilterSessionEventDocuments(documents, [filter]);

        Assert.Equal(2, Assert.Single(kept).Seq);
    }

    [Fact]
    public void TypeFilterIsOredWithinTheClause()
    {
        var documents = new[]
        {
            Document(1, type: "user/message"),
            Document(2, type: "assistant/message"),
            Document(3, type: "tool/result"),
        };
        var filter = new SessionEventTypeFilter(["user/message", "tool/result"]);

        var kept = SessionFilters.FilterSessionEventDocuments(documents, [filter]);

        Assert.Equal([1L, 3L], kept.Select(d => d.Seq));
    }

    [Fact]
    public void SurfaceFilterDistinguishesAllThreeStates()
    {
        var documents = new[]
        {
            Document(1, surface: SessionEventSurface.Current),
            Document(2, surface: SessionEventSurface.Shadowed),
            Document(3, surface: SessionEventSurface.LogOnly),
        };
        var filter = new SessionSurfaceFilter([SessionEventSurface.Shadowed]);

        Assert.Equal(2, Assert.Single(
            SessionFilters.FilterSessionEventDocuments(documents, [filter])).Seq);
    }

    [Fact]
    public void TextFilterMatchesTheDocumentBody()
    {
        var documents = new[]
        {
            Document(1, text: "the quick brown fox"),
            Document(2, text: "lazy dog"),
        };
        // ⚠️ 语义是"空白宽松"，**不是"跨词包含"**：`quick\s+fox` 要求两者相邻。
        //    第一版我用 "quick fox" 搜 "the quick brown fox"，那是错的——
        //    中间隔了 brown 就不该匹配。
        var filter = new SessionTextFilter("quick brown");

        Assert.Equal(1, Assert.Single(
            SessionFilters.FilterSessionEventDocuments(documents, [filter])).Seq);
    }

    [Fact]
    public void TextFilterIsCaseInsensitiveAndWhitespaceFlexible()
    {
        var documents = new[] { Document(1, text: "The  QUICK   brown") };
        var filter = new SessionTextFilter("the quick");

        Assert.Single(SessionFilters.FilterSessionEventDocuments(documents, [filter]));
    }

    [Fact]
    public void TextFilterDoesNotInjectRegex()
    {
        // ⚠️ 与 TextFilterTests 呼应：`.*` 在文档过滤这一层也不能变成"匹配全部"。
        var documents = new[]
        {
            Document(1, text: "has .* literally"),
            Document(2, text: "no metacharacters here"),
        };
        var filter = new SessionTextFilter(".*");

        var kept = SessionFilters.FilterSessionEventDocuments(documents, [filter]);

        Assert.Equal(1, Assert.Single(kept).Seq);
    }

    [Fact]
    public void TextAndMetadataClausesAreAnded()
    {
        // 文本命中的文档若类型不符，也要被排除。
        var documents = new[]
        {
            Document(1, text: "needle", type: "user/message"),
            Document(2, text: "needle", type: "tool/result"),
        };
        var filters = new SessionEventResultFilter[]
        {
            new SessionTextFilter("needle"),
            new SessionEventTypeFilter(["tool/result"]),
        };

        Assert.Equal(2, Assert.Single(
            SessionFilters.FilterSessionEventDocuments(documents, filters)).Seq);
    }

    [Fact]
    public void PreservesInputOrder()
    {
        var documents = new[] { Document(9), Document(3), Document(5) };

        var kept = SessionFilters.FilterSessionEventDocuments(
            documents, [new SessionEventTypeFilter(["assistant/message"])]);

        Assert.Equal([9L, 3L, 5L], kept.Select(d => d.Seq));
    }

    [Fact]
    public void RejectsNullDocuments()
    {
        Assert.Throws<ArgumentNullException>(
            () => SessionFilters.FilterSessionEventDocuments<Doc>(null!));
    }
}
