using Dsh.Ai;

namespace Dsh.Tools.Tests;

/// <summary>
/// 工具结果裁剪判据（上游 <c>compaction-tool-result-pruner/tests/tool-result-pruner.spec.ts</c>
/// 里不依赖 Session/TokenMeter 的 6 条：2 条配置 ＋ 4 条内容变换）。
/// </summary>
/// <remarks>
/// <b>⚠️ 会话事务那 3 条不在此。</b> 它们要真 Session ＋ TokenMeter 定价 ＋
/// <c>compaction/prune</c> 影子事件，属服务层，留后续。
/// <para>
/// <b>⚠️ 形状差：<c>Object.isFrozen</c> 在 CLR 无对应。</b> 上游
/// <c>deepFreeze(structuredClone(...))</c> 既 detached 又运行时冻结；C# 的
/// <see cref="ToolResultPruneBudgets"/> 是不可变 record（值语义），detached 天然成立，
/// 但「运行时冻结」不伪造。判据只钉「改 raw 不影响 resolved」这一可观察后果。
/// </para>
/// </remarks>
public sealed class ToolResultPruneTests
{
    private static readonly ToolResultPruneBudgets Small = new(50, 4, 3);

    private static IReadOnlyDictionary<string, object?> Raw(
        double? threshold = null, double? head = null, double? tail = null)
    {
        var d = new Dictionary<string, object?>();
        if (threshold is { } t) d["thresholdChars"] = t;
        if (head is { } h) d["headChars"] = h;
        if (tail is { } x) d["tailChars"] = x;
        return d;
    }

    // ── 配置解析 ────────────────────────────────────────────────────

    [Fact]
    public void ResolvesDetachedBudgetsAndPartialOverrides()
    {
        var raw = new Dictionary<string, object?>
        {
            ["thresholdChars"] = 100d,
            ["headChars"] = 20d,
            ["tailChars"] = 10d,
        };
        var resolved = ToolResultPruneConfig.Resolve(raw);

        raw["headChars"] = 1d; // 改 raw 不影响已解析的值（detached）。
        Assert.Equal(new ToolResultPruneBudgets(100, 20, 10), resolved);
        Assert.Equal(new ToolResultPruneBudgets(8192, 4096, 1024), ToolResultPruneConfig.Defaults);

        // 部分覆盖：缺席的字段取默认。
        Assert.Equal(
            new ToolResultPruneBudgets(8192, 7, 1024),
            ToolResultPruneConfig.Resolve(Raw(head: 7)));
    }

    [Fact]
    public void RejectsStaleKeysInvalidScalarsAndAnOutputBudgetAboveThreshold()
    {
        var zero = Assert.Throws<ArgumentException>(
            () => ToolResultPruneConfig.Resolve(Raw(threshold: 0)));
        Assert.Matches(@"thresholdChars .* positive integer", zero.Message);

        var negative = Assert.Throws<ArgumentException>(
            () => ToolResultPruneConfig.Resolve(Raw(head: -1)));
        Assert.Matches(@"headChars .* non-negative integer", negative.Message);

        var fractional = Assert.Throws<ArgumentException>(
            () => ToolResultPruneConfig.Resolve(Raw(tail: 1.5)));
        Assert.Matches(@"tailChars .* non-negative integer", fractional.Message);

        var tooBig = Assert.Throws<ArgumentException>(
            () => ToolResultPruneConfig.Resolve(Raw(threshold: 50, head: 20, tail: 20)));
        Assert.Matches(@"headChars \+ marker \+ tailChars", tooBig.Message);

        var unknown = Assert.Throws<ArgumentException>(
            () => ToolResultPruneConfig.Resolve(new Dictionary<string, object?> { ["threshold"] = 10d }));
        Assert.Contains("unknown key \"threshold\"", unknown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CodePointLengthCountsEmojiAsOne()
    {
        Assert.Equal(3, ToolResultPruneConfig.CodePointLength("a😀b"));
        Assert.Equal(1, ToolResultPruneConfig.CodePointLength("😀"));
        Assert.Equal(1, ToolResultPruneConfig.CodePointLength("\ud800\udfff")); // 合法代理对：一个码点
        Assert.Equal(2, ToolResultPruneConfig.CodePointLength("\ud800x")); // 孤立 high 单独算一个
    }

    // ── 内容变换 ────────────────────────────────────────────────────

    [Fact]
    public void MeasuresTextCodePointsOnlyAndSkipsContentWithinThreshold()
    {
        IReadOnlyList<ContentBlock> blocks =
        [
            new TextBlock("a😀b"),
            new ReasoningBlock("not measured"),
        ];
        Assert.Equal(3, ToolResultPruneTransform.MeasureContent(blocks));
        Assert.Null(ToolResultPruneTransform.PruneContent(blocks, Small));
    }

    [Fact]
    public void KeepsConfiguredHeadAndTailWithoutSplittingSurrogatePairs()
    {
        var result = ToolResultPruneTransform.PruneContent(
            [new TextBlock(string.Concat(Enumerable.Repeat("😀", 60)) + "")],
            Small);

        Assert.NotNull(result);
        var expected = string.Concat(Enumerable.Repeat("😀", 4))
            + ToolResultPruneConfig.PruneMarker
            + string.Concat(Enumerable.Repeat("😀", 3));
        Assert.Equal([new TextBlock(expected)], result);
        Assert.True(ToolResultPruneTransform.MeasureContent(result) <= 50);
        Assert.False(((TextBlock)result[0]).Text.Contains('\uFFFD', StringComparison.Ordinal));
    }

    [Fact]
    public void PreservesNonTextBlocksAndTheirRelativeOrdering()
    {
        var reasoning = new ReasoningBlock("private-rich-block");
        var call = new ToolCallBlock(new ToolCallId("nested"), "nested", "{}");
        IReadOnlyList<ContentBlock> blocks =
        [
            new TextBlock(new string('A', 40)),
            reasoning,
            new TextBlock(new string('B', 30)),
            call,
            new TextBlock(new string('C', 30)),
        ];

        var result = ToolResultPruneTransform.PruneContent(blocks, Small);

        Assert.NotNull(result);
        Assert.Equal(
            [
                new TextBlock("AAAA" + ToolResultPruneConfig.PruneMarker),
                reasoning,
                call,
                new TextBlock("CCC"),
            ],
            result);
        Assert.True(ToolResultPruneTransform.MeasureContent(result) <= 50);
    }

    [Fact]
    public void SupportsZeroSizedHeadAndTailWhileStillShrinking()
    {
        var budgets = ToolResultPruneConfig.Resolve(Raw(
            threshold: (double)ToolResultPruneConfig.CodePointLength(ToolResultPruneConfig.PruneMarker),
            head: 0,
            tail: 0));

        var result = ToolResultPruneTransform.PruneContent([new TextBlock(new string('x', 100))], budgets);

        Assert.NotNull(result);
        Assert.Equal([new TextBlock(ToolResultPruneConfig.PruneMarker)], result);
        Assert.Equal(budgets.ThresholdChars, ToolResultPruneTransform.MeasureContent(result));
    }
}
