namespace Dsh.SessionQuery.Tests;

using Dsh.Session;
using Dsh.SessionQuery;

/// <summary>
/// 会话过滤判据（上游 <c>session-query/src/filters.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组的重点在两条组合规则，它们方向相反：</b>
/// 条件之间 AND，条件内部的值 OR。写反一个方向，结果就多一批或少一批。
/// </para>
/// </remarks>
public sealed class SessionFilterTests
{
    private sealed record Record(SessionHeader Header, bool Live, bool Persisted) : SessionRecord;

    private static Record Session(
        string id,
        string? cwd = null,
        long createdAt = 1000,
        string? parent = null,
        bool live = true,
        bool persisted = true) =>
        new(
            new SessionHeader
            {
                Id = new SessionId(id),
                CreatedAt = createdAt,
                Cwd = cwd,
                ParentSession = parent is null ? null : new SessionId(parent),
                IsSeeded = false,
            },
            live,
            persisted);

    [Fact]
    public void NoFiltersKeepsEverythingInOrder()
    {
        var records = new[] { Session("a"), Session("b"), Session("c") };

        var kept = SessionFilters.FilterSessionResults(records);

        Assert.Equal(3, kept.Count);
        Assert.Equal(["a", "b", "c"], kept.Select(r => r.Header.Id.Value));
    }

    [Fact]
    public void ValuesWithinOneClauseAreOred()
    {
        // ⚠️ 一个条件里的多个值 = OR。
        var records = new[] { Session("a"), Session("b"), Session("c") };
        var filter = new SessionIdFilter([new SessionId("a"), new SessionId("c")]);

        var kept = SessionFilters.FilterSessionResults(records, [filter]);

        Assert.Equal(["a", "c"], kept.Select(r => r.Header.Id.Value));
    }

    [Fact]
    public void ClausesAreAnded()
    {
        // ⚠️ 多个条件之间 = AND（两个都要满足）。
        var records = new[]
        {
            Session("a", cwd: "/w1"),
            Session("b", cwd: "/w2"),
        };
        var filters = new SessionResultFilter[]
        {
            new SessionIdFilter([new SessionId("a"), new SessionId("b")]),
            new SessionCwdFilter(["/w1"]),
        };

        var kept = SessionFilters.FilterSessionResults(records, filters);

        // id 条件是 OR（a 或 b 都行），cwd 条件只要 /w1 ⇒ 只剩 a。
        var only = Assert.Single(kept);
        Assert.Equal("a", only.Header.Id.Value);
    }

    [Fact]
    public void AnImpossibleConjunctionReturnsNothing()
    {
        // 正对照的反面：两个条件互相排斥时必须有零条。
        var records = new[] { Session("a", cwd: "/w1") };
        var filters = new SessionResultFilter[]
        {
            new SessionIdFilter([new SessionId("a")]),
            new SessionCwdFilter(["/w2"]),
        };

        Assert.Empty(SessionFilters.FilterSessionResults(records, filters));
    }

    [Fact]
    public void PreservesInputOrder()
    {
        // ⚠️ 顺序必须保持：调用方排好序传进来，重排会让分页游标失效。
        var records = new[] { Session("c"), Session("a"), Session("b") };

        var kept = SessionFilters.FilterSessionResults(
            records,
            [new SessionIdFilter([new SessionId("a"), new SessionId("b"), new SessionId("c")])]);

        Assert.Equal(["c", "a", "b"], kept.Select(r => r.Header.Id.Value));
    }

    [Fact]
    public void CreatedAtRangeIsInclusiveOnBothEnds()
    {
        // ⚠️ 两端都含：写成开区间会让"恰好是上界"的那条（通常是最新的一条）查不到。
        var records = new[]
        {
            Session("a", createdAt: 100),
            Session("b", createdAt: 200),
            Session("c", createdAt: 300),
        };
        var filter = new SessionCreatedAtFilter(new SessionResultRange(100, 300));

        var kept = SessionFilters.FilterSessionResults(records, [filter]);

        Assert.Equal(3, kept.Count);
    }

    [Fact]
    public void AnOpenRangeOnlyBoundsTheGivenSide()
    {
        var records = new[]
        {
            Session("a", createdAt: 100),
            Session("b", createdAt: 500),
        };

        var fromOnly = SessionFilters.FilterSessionResults(
            records, [new SessionCreatedAtFilter(new SessionResultRange(From: 400))]);
        var toOnly = SessionFilters.FilterSessionResults(
            records, [new SessionCreatedAtFilter(new SessionResultRange(To: 200))]);

        Assert.Equal("b", Assert.Single(fromOnly).Header.Id.Value);
        Assert.Equal("a", Assert.Single(toOnly).Header.Id.Value);
    }

    [Fact]
    public void CwdFilterMatchesTheAbsentWorkingDirectory()
    {
        // ⚠️ `null` 是一个**可被显式匹配的值**（表示"没有工作目录"），
        //    不是"这个条件被省略"。混为一谈会让"没有 cwd 的会话"永远查不到。
        var records = new[] { Session("a", cwd: null), Session("b", cwd: "/w") };
        var filter = new SessionCwdFilter([null]);

        var kept = SessionFilters.FilterSessionResults(records, [filter]);

        Assert.Equal("a", Assert.Single(kept).Header.Id.Value);
    }

    [Fact]
    public void ParentFilterMatchesTheRootSession()
    {
        // 同理：没有父会话（null）是可被显式匹配的。
        var records = new[] { Session("root", parent: null), Session("child", parent: "root") };
        var filter = new SessionParentFilter([null]);

        var kept = SessionFilters.FilterSessionResults(records, [filter]);

        Assert.Equal("root", Assert.Single(kept).Header.Id.Value);
    }

    [Fact]
    public void AvailabilityDistinguishesLiveFromPersisted()
    {
        var records = new[]
        {
            Session("live-only", live: true, persisted: false),
            Session("disk-only", live: false, persisted: true),
        };

        var live = SessionFilters.FilterSessionResults(
            records, [new SessionAvailabilityFilter([SessionAvailability.Live])]);
        var persisted = SessionFilters.FilterSessionResults(
            records, [new SessionAvailabilityFilter([SessionAvailability.Persisted])]);

        Assert.Equal("live-only", Assert.Single(live).Header.Id.Value);
        Assert.Equal("disk-only", Assert.Single(persisted).Header.Id.Value);
    }

    [Fact]
    public void AnUnknownFilterKindThrowsInsteadOfBeingSkipped()
    {
        // ⚠️ 静默跳过等于"这个条件不生效" ⇒ 返回比用户要求更多的记录，
        //    而调用方会以为过滤已经生效。
        var records = new[] { Session("a") };

        Assert.Throws<SessionQueryException>(
            () => SessionFilters.FilterSessionResults(records, [new UnknownFilter()]));
    }

    [Fact]
    public void RejectsNullRecords()
    {
        Assert.Throws<ArgumentNullException>(
            () => SessionFilters.FilterSessionResults<Record>(null!));
    }

    [Fact]
    public void HandlesAnEmptyRecordList()
    {
        Assert.Empty(SessionFilters.FilterSessionResults(
            Array.Empty<Record>(), [new SessionIdFilter([new SessionId("a")])]));
    }

    /// <summary>一个本仓不认识的过滤条件（用来验"未知类别要抛"）。</summary>
    private sealed record UnknownFilter() : SessionResultFilter
    {
        /// <inheritdoc />
        public override string Kind => "totally-unknown";
    }
}
