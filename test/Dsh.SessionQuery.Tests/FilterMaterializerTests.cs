namespace Dsh.SessionQuery.Tests;

using Dsh.Session;
using Dsh.SessionQuery;

/// <summary>
/// 过滤条件拷贝与校验的判据（上游 <c>filters.ts</c> 的 <c>materialize*</c> 与 <c>validateRange</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这两个函数存在的理由是"跨异步边界"。</b> 调用方传进来的数组与其中的 <c>values</c>
/// 都是它的；异步期间它可能改动，而执行时读到的是改动后的内容。
/// </para>
/// <para>
/// <b>⚠️ 那种错的症状很刁：结果与调用时给的参数不符，而日志里全是对的。</b>
/// 因为日志记的是调用时刻的参数，执行时读的却是改过的那份。
/// </para>
/// </remarks>
public sealed class FilterMaterializerTests
{
    [Fact]
    public void CopiesTheSessionIdValues()
    {
        // ⚠️ 拷贝的直接判据：改原数组不影响已拷贝的那份。
        var source = new List<SessionId> { new("a") };
        var materialized = SessionFilterMaterializer.MaterializeSessionResultFilters(
            [new SessionIdFilter(source)]);

        source.Add(new SessionId("b"));

        var copy = Assert.IsType<SessionIdFilter>(materialized[0]);
        Assert.Single(copy.Values);
        Assert.Equal("a", copy.Values[0].Value);
    }

    [Fact]
    public void CopiesTheAvailabilityValues()
    {
        var source = new List<SessionAvailability> { SessionAvailability.Live };
        var materialized = SessionFilterMaterializer.MaterializeSessionResultFilters(
            [new SessionAvailabilityFilter(source)]);

        source.Add(SessionAvailability.Persisted);

        var copy = Assert.IsType<SessionAvailabilityFilter>(materialized[0]);
        Assert.Single(copy.Values);
    }

    [Fact]
    public void CopiesTheEventTypeValues()
    {
        var source = new List<string> { "user/message" };
        var materialized = SessionFilterMaterializer.MaterializeSessionEventResultFilters(
            [new SessionEventTypeFilter(source)]);

        source.Add("tool/result");

        var copy = Assert.IsType<SessionEventTypeFilter>(materialized[0]);
        Assert.Single(copy.Values);
    }

    [Fact]
    public void CopiesTheSurfaceValues()
    {
        var source = new List<SessionEventSurface> { SessionEventSurface.Current };
        var materialized = SessionFilterMaterializer.MaterializeSessionEventResultFilters(
            [new SessionSurfaceFilter(source)]);

        source.Add(SessionEventSurface.Shadowed);

        var copy = Assert.IsType<SessionSurfaceFilter>(materialized[0]);
        Assert.Single(copy.Values);
    }

    [Fact]
    public void CopiesTheText()
    {
        // 文本是字符串（不可变），但换掉引用仍会影响原对象里那份 —— 拷出来就独立了。
        var filter = new SessionTextFilter("needle");

        var materialized = SessionFilterMaterializer.MaterializeSessionEventResultFilters([filter]);

        var copy = Assert.IsType<SessionTextFilter>(materialized[0]);
        Assert.Equal("needle", copy.Text);
    }

    [Fact]
    public void RejectsAnInvertedSessionRange()
    {
        // ⚠️ 本片补的真缺口：`From > To` 必须**抛**，而不是判定时静默返回空。
        //    静默返回空的症状是"零结果"，而零结果与"确实没有数据"长得完全一样。
        Assert.Throws<SessionQueryException>(
            () => SessionFilterMaterializer.MaterializeSessionResultFilters(
                [new SessionCreatedAtFilter(new SessionResultRange(500, 100))]));
    }

    [Fact]
    public void RejectsAnInvertedEventRange()
    {
        Assert.Throws<SessionQueryException>(
            () => SessionFilterMaterializer.MaterializeSessionEventResultFilters(
                [new SessionSeqFilter(new SessionResultRange(500, 100))]));
        Assert.Throws<SessionQueryException>(
            () => SessionFilterMaterializer.MaterializeSessionEventResultFilters(
                [new SessionTimeFilter(new SessionResultRange(500, 100))]));
    }

    [Fact]
    public void AnInvertedRangeIsClassifiedAsAnInvalidFilter()
    {
        // 码要对：把"参数给错了"报成别的码，会让调用方在错的方向上重试。
        var ex = Assert.Throws<SessionQueryException>(
            () => SessionFilterMaterializer.MaterializeSessionResultFilters(
                [new SessionCreatedAtFilter(new SessionResultRange(500, 100))]));

        Assert.Equal(SessionQueryErrorCode.InvalidFilter, ex.Code);
    }

    [Fact]
    public void AcceptsAnEqualRange()
    {
        // 边界：From == To 是合法的一格（含区间，恰好一个值）。
        var materialized = SessionFilterMaterializer.MaterializeSessionResultFilters(
            [new SessionCreatedAtFilter(new SessionResultRange(300, 300))]);

        Assert.Single(materialized);
    }

    [Fact]
    public void AcceptsAnOpenRangeOnEitherSide()
    {
        SessionFilterMaterializer.MaterializeSessionResultFilters(
            [new SessionCreatedAtFilter(new SessionResultRange(From: 100))]);
        SessionFilterMaterializer.MaterializeSessionResultFilters(
            [new SessionCreatedAtFilter(new SessionResultRange(To: 100))]);
        SessionFilterMaterializer.MaterializeSessionResultFilters(
            [new SessionCreatedAtFilter(new SessionResultRange())]);
    }

    [Fact]
    public void RejectsAnUnknownSessionFilterKind()
    {
        Assert.Throws<SessionQueryException>(
            () => SessionFilterMaterializer.MaterializeSessionResultFilters([new UnknownSessionFilter()]));
    }

    [Fact]
    public void RejectsAnUnknownEventFilterKind()
    {
        Assert.Throws<SessionQueryException>(
            () => SessionFilterMaterializer.MaterializeSessionEventResultFilters([new UnknownEventFilter()]));
    }

    [Fact]
    public void AcceptsAnEmptyFilterList()
    {
        Assert.Empty(SessionFilterMaterializer.MaterializeSessionResultFilters([]));
        Assert.Empty(SessionFilterMaterializer.MaterializeSessionEventResultFilters([]));
    }

    [Fact]
    public void AcceptsAnEmptyValuesList()
    {
        // ⚠️ 空的 values 是**合法语义**（"这个条件不接受任何值" ⇒ 零结果），不是参数错误。
        var materialized = SessionFilterMaterializer.MaterializeSessionResultFilters(
            [new SessionIdFilter([])]);

        Assert.Empty(Assert.IsType<SessionIdFilter>(materialized[0]).Values);
    }

    [Fact]
    public void RejectsNullFilters()
    {
        Assert.Throws<ArgumentNullException>(
            () => SessionFilterMaterializer.MaterializeSessionResultFilters(null!));
        Assert.Throws<ArgumentNullException>(
            () => SessionFilterMaterializer.MaterializeSessionEventResultFilters(null!));
    }

    [Fact]
    public void AnInvertedRangeFailsTheFilterRunItselfInsteadOfReturningNothing()
    {
        // ⚠️ 端到端：把倒置区间喂给**过滤入口**，它必须抛而不是返回空列表。
        //    §598 的实现只做了 InRange，会静默返回 0 条——这条判据钉住那个缺口已补上。
        var records = new[]
        {
            new Record(
                new SessionHeader { Id = new SessionId("a"), CreatedAt = 200, IsSeeded = false },
                Live: true,
                Persisted: true),
        };

        Assert.Throws<SessionQueryException>(
            () => SessionFilters.FilterSessionResults(
                records,
                [new SessionCreatedAtFilter(new SessionResultRange(500, 100))]));
    }

    private sealed record Record(SessionHeader Header, bool Live, bool Persisted) : SessionRecord;

    private sealed record UnknownSessionFilter() : SessionResultFilter
    {
        public override string Kind => "nope";
    }

    private sealed record UnknownEventFilter() : SessionEventResultFilter
    {
        public override string Kind => "nope";
    }
}
