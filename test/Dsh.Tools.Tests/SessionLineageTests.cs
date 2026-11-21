namespace Dsh.Tools.Tests;

/// <summary>
/// 会话血缘摊平判据（上游 <c>api/session-controller/tests/lineage.client.spec.ts</c> 5 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 三条不变量</b>：输入顺序权威（不按时间戳重排）、孤儿降级为根绝不丢、环 fail-soft
/// （每一条都输出且不死循环）。
/// </remarks>
public sealed class SessionLineageTests
{
    private static TitledSessionSummary S(string id, long updatedAt, string? parent = null) =>
        new(id, updatedAt, ParentSessionId: parent);

    [Fact]
    public void KeepsEstablishedRootAndSiblingOrderWhileExpandingChildrenDfsWithDepth()
    {
        var output = SessionLineage.Flatten(
        [
            S("old-root", 10),
            S("new-root", 30),
            S("kid-old", 11, "new-root"),
            S("kid-new", 12, "new-root"),
            S("grandkid", 5, "kid-new"),
        ]);

        Assert.Equal(
            [("old-root", 0), ("new-root", 0), ("kid-old", 1), ("kid-new", 1), ("grandkid", 2)],
            output.Select(entry => (entry.SessionId, entry.Depth)));
    }

    [Fact]
    public void DegradesAnOrphanToRootLevelWithoutDroppingIt()
    {
        var output = SessionLineage.Flatten([S("orphan", 20, "ghost-parent"), S("root", 10)]);

        Assert.Equal([("orphan", 0), ("root", 0)], output.Select(entry => (entry.SessionId, entry.Depth)));
    }

    [Fact]
    public void FailsSoftOnATwoNodeCycle()
    {
        var warned = new List<string>();
        var output = SessionLineage.Flatten([S("a", 20, "b"), S("b", 10, "a"), S("root", 30)], warned.Add);

        Assert.Equal(["a", "b", "root"], output.Select(entry => entry.SessionId).Order(StringComparer.Ordinal));
        Assert.NotEmpty(warned);
    }

    [Fact]
    public void HandlesASelfReferencingEntryAsACycleMember()
    {
        var warned = new List<string>();
        var output = SessionLineage.Flatten([S("self", 10, "self")], warned.Add);

        Assert.Equal(["self"], output.Select(entry => entry.SessionId));
        Assert.Equal(0, output[0].Depth);
    }

    [Fact]
    public void KeepsLineageRowsFreeOfCompletionPresentationState()
    {
        var output = SessionLineage.Flatten([S("a", 10), S("b", 20)]);

        Assert.Equal(2, output.Count);
        // 行的字段集合里没有 completed 一类完成态（本仓用 record，字段即契约）。
        Assert.All(output, row => Assert.Null(row.GetType().GetProperty("Completed")));
    }
}
