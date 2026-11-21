namespace Dsh.Tools.Tests;

/// <summary>
/// `/` 菜单排序判据（上游 <c>client/ui-primitives/tests/rank-by-name.client.spec.ts</c>，6 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 期望逐字抄上游。</b> 有序子序列的对齐分是内部权重，判据钉的是**排序后果**（哪个在前），
/// 不是某个分数常量；空 query 用引用相等钉「返回输入本身」。
/// </remarks>
public sealed class SubsequenceRankerTests
{
    private sealed record Named(string Name, string? Label = null) : INamedRankItem;

    private sealed record Payload(string Name, string Description, string? Label = null) : INamedRankItem;

    private static Named[] NamesOf(params string[] names) =>
        names.Select(name => new Named(name)).ToArray();

    private static string[] Names(IReadOnlyList<Named> items) => items.Select(i => i.Name).ToArray();

    [Fact]
    public void ReturnsTheInputListItselfForAnEmptyQuery()
    {
        var items = NamesOf("b", "a");
        Assert.Same(items, SubsequenceRanker.RankByName(items, ""));
    }

    [Fact]
    public void MatchesCaseInsensitiveSubsequencesAndRanksByBoundaryAdjacencyGapsThenSourceOrder()
    {
        var items = NamesOf("q-xylophone", "qx-long", "fabulous", "foo-bar", "zuv", "zu1v", "yu1v", "zu12v");

        Assert.Equal(["qx-long", "q-xylophone"], Names(SubsequenceRanker.RankByName(items, "QX")));
        Assert.Equal(["foo-bar", "fabulous"], Names(SubsequenceRanker.RankByName(items, "fb")));
        Assert.Equal(["zuv", "zu1v", "yu1v", "zu12v"], Names(SubsequenceRanker.RankByName(items, "uv")));
        Assert.Empty(SubsequenceRanker.RankByName(items, "zzz"));
        Assert.Empty(SubsequenceRanker.RankByName(items, "query-longer-than-every-name"));
    }

    [Fact]
    public void APrefixHitOutranksAStrongerNonPrefixAlignment()
    {
        // 'z_a_b' 两字符都落在分隔符边界、分数高于任何非前缀对手；但名字以 query 开头的仍然赢。
        Assert.Equal(["z_a_b", "xabc"], Names(SubsequenceRanker.RankByName(NamesOf("z_a_b", "xabc"), "ab")));
        Assert.Equal(["abc", "z_a_b"], Names(SubsequenceRanker.RankByName(NamesOf("z_a_b", "abc"), "ab")));
    }

    [Fact]
    public void TakesTheStrongerOfAdjacentAndGappedAlignments()
    {
        Assert.Equal(["ab", "aab"], Names(SubsequenceRanker.RankByName(NamesOf("aab", "ab"), "ab")));
    }

    [Fact]
    public void MatchesTheDisplayLabelAsASecondKeyAndKeepsTheStrongerAlignment()
    {
        INamedRankItem[] items =
        [
            new Named("goal", "目标"),
            new Named("plan", "计划"),
            new Named("permission", "权限"),
        ];
        string[] Result(string query) =>
            SubsequenceRanker.RankByName(items, query).Select(i => i.Name).ToArray();

        Assert.Equal(["goal"], Result("目标"));
        Assert.Equal(["goal"], Result("goal"));
        Assert.Equal(["plan", "permission"], Result("p"));
        Assert.Equal(["plan"], Result("划"));

        // label 前缀命中与 name 前缀命中同级。
        Assert.Equal(["xplan", "plant"], SubsequenceRanker.RankByName(
            new INamedRankItem[] { new Named("xplan", "plan"), new Named("plant") }, "pla")
            .Select(i => i.Name));
    }

    [Fact]
    public void ReturnsTheRankedItemsWithTheirPayloadIntact()
    {
        var items = new[]
        {
            new Payload("goal", "g"),
            new Payload("plan", "p"),
        };
        var ranked = SubsequenceRanker.RankByName(items, "pl");

        Assert.Single(ranked);
        Assert.Same(items[1], ranked[0]); // 原对象，不是副本
        Assert.Equal("p", ranked[0].Description);
    }
}
