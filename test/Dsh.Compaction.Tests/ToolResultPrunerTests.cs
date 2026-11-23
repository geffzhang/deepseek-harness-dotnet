namespace Dsh.Compaction.Tests;

using Dsh.Ai;

/// <summary>
/// 工具结果裁剪的判据（上游 <c>compaction-tool-result-pruner</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组最重要的一条是「码点 vs UTF-16 代码单元」。</b>
/// 若按 <c>string.Length</c>（UTF-16 代码单元）切片，边界可能落在**一个代理对的两半之间**，
/// 切出孤立的高位代理——编码成 UTF-8 时变成替换字符，模型收到"半个字"。
/// </para>
/// <para>
/// <b>⚠️ 这个错误只在中文/emoji 内容上出现，纯英文测试永远发现不了。</b> 所以专门有一条用代理对做判据。
/// </para>
/// </remarks>
public sealed class ToolResultPrunerTests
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

    private static ToolResultPruneBudget Budget(int threshold, int head, int tail) => new()
    {
        ThresholdChars = threshold,
        HeadChars = head,
        TailChars = tail,
    };

    /// <summary>默认预算（8192 / 4096 / 1024）。</summary>
    private static ToolResultPruneBudget Default() => new();

    [Fact]
    public void CountsCodePointsNotUtf16Units()
    {
        // "😀" 是一个码点、两个 UTF-16 代码单元。
        Assert.Equal(1, ToolResultPruner.CodePointLength("😀"));
        Assert.Equal(2, "😀".Length);
        // ⚠️ 这一格就是本片的要害：按 Length 数与按码点数差一倍。
        Assert.Equal(3, ToolResultPruner.CodePointLength("a😀中"));
    }

    [Fact]
    public void MeasuresOnlyTextBlocks()
    {
        // 非文本块计 0，但它仍然会被保留（见 PruneContent 的判据）。
        var blocks = new ContentBlock[] { T("abc"), Img(), T("de") };

        Assert.Equal(5, ToolResultPruner.MeasureContent(blocks));
    }

    [Fact]
    public void ReturnsNullWhenTheTextIsWithinBudget()
    {
        var blocks = new ContentBlock[] { T("short") };

        Assert.Null(ToolResultPruner.PruneContent(blocks, Default()));
    }

    [Fact]
    public void KeepsTheHeadAndTailAndInsertsTheMarker()
    {
        // 100 个字符，预算 10/4/3 ⇒ 保留前 4 与后 3，中间是标记。
        var blocks = new ContentBlock[] { T(new string('x', 100)) };
        // ⚠️ 预算必须自洽：head + 标记(39) + tail <= threshold，且原内容 > threshold。
        var budget = Budget(threshold: 46, head: 4, tail: 3);

        var pruned = ToolResultPruner.PruneContent(blocks, budget);

        Assert.NotNull(pruned);
        var text = Assert.IsType<TextBlock>(Assert.Single(pruned)).Text;
        Assert.StartsWith("xxxx", text, StringComparison.Ordinal);
        Assert.EndsWith("xxx", text, StringComparison.Ordinal);
        Assert.Contains(ToolResultPruner.PruneMarker, text, StringComparison.Ordinal);
    }

    [Fact]
    public void NeverSplitsASurrogatePair()
    {
        // ⚠️ 本片最要紧的一条。内容全是 emoji（每字符 2 个 UTF-16 单元）。
        //    头预算 2、尾预算 2 ⇒ 按码点保留 2+2 个 emoji，共 4 个完整字符。
        //    若按代码单元切，边界会落在代理对中间 ⇒ 切出孤立高位代理。
        // 100 个 emoji = 100 码点、200 个 UTF-16 单元。
        var emoji = string.Concat(Enumerable.Repeat("😀😁😂😃😄😅😆😇😈😉", 10));
        Assert.Equal(100, ToolResultPruner.CodePointLength(emoji));
        var blocks = new ContentBlock[] { T(emoji) };
        var budget = Budget(threshold: 43, head: 2, tail: 2);

        var pruned = ToolResultPruner.PruneContent(blocks, budget);

        Assert.NotNull(pruned);
        var text = Assert.IsType<TextBlock>(Assert.Single(pruned)).Text;

        // ⚠️ 判据一：结果里不能有孤立代理（编码成 UTF-8 会变替换字符）。
        Assert.DoesNotContain('\uFFFD', text);
        // 判据二：整个字符串必须能无损往返（孤立代理过不了这一关）。
        var roundTripped = System.Text.Encoding.UTF8.GetString(
            System.Text.Encoding.UTF8.GetBytes(text));
        Assert.Equal(text, roundTripped);
        // 判据三：头尾各是完整的 emoji。
        Assert.StartsWith("😀😁", text, StringComparison.Ordinal);
        Assert.EndsWith("😈😉", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AccumulatesTheCoordinateSystemAcrossTextBlocks()
    {
        // ⚠️ 头部/尾部预算跨块共享一个坐标轴。
        //    两块各 50 字符，共 100；头 10 尾 10 ⇒ 第一块保留前 10，第二块保留后 10。
        //    若按块独立处理，"保留 10"会变成"每块各保留 10"（共 20），总长偏差。
        var blocks = new ContentBlock[]
        {
            T(new string('a', 50)),
            T(new string('b', 50)),
        };
        var budget = Budget(threshold: 59, head: 10, tail: 10);

        var pruned = ToolResultPruner.PruneContent(blocks, budget);

        Assert.NotNull(pruned);
        // ⚠️ 标记插在**真正跨越被移除区间起点**的那一块上——也就是第一块，
        //    不是"最后一块"。第一块与区间相交（起点 0 < 移除区间的终点 90），所以它带标记。
        var first = Assert.IsType<TextBlock>(pruned[0]).Text;
        var second = Assert.IsType<TextBlock>(pruned[^1]).Text;
        Assert.Equal(new string('a', 10) + ToolResultPruner.PruneMarker, first);
        Assert.Equal(new string('b', 10), second);
    }

    [Fact]
    public void InsertsTheMarkerExactlyOnceAcrossBlocks()
    {
        // 标记只插一次：两块都被切时，只有**真正跨越被移除区间**的那块带标记。
        var blocks = new ContentBlock[]
        {
            T(new string('a', 50)),
            T(new string('b', 50)),
        };
        var budget = Budget(threshold: 59, head: 10, tail: 10);

        var pruned = ToolResultPruner.PruneContent(blocks, budget);
        Assert.NotNull(pruned);
        var joined = string.Join("\n", pruned.OfType<TextBlock>().Select(block => block.Text));

        var occurrences = 0;
        var index = 0;
        while ((index = joined.IndexOf(ToolResultPruner.PruneMarker, index, StringComparison.Ordinal)) >= 0)
        {
            occurrences++;
            index += ToolResultPruner.PruneMarker.Length;
        }

        Assert.Equal(1, occurrences);
    }

    [Fact]
    public void PreservesNonTextBlocksAndTheirOrder()
    {
        // ⚠️ 非文本块原样保留在原位置。把图片挪到标记之后会改变语义——
        //    那段文字可能在说"就是这张图"。
        var image = Img();
        var blocks = new ContentBlock[] { T(new string('a', 100)), image, T(new string('b', 100)) };
        var budget = Budget(threshold: 49, head: 5, tail: 5);

        var pruned = ToolResultPruner.PruneContent(blocks, budget);

        Assert.NotNull(pruned);
        // 图还在，且没有被替换成别的实例。
        Assert.Contains(image, pruned);
        // 顺序：文本… → 图 → 文本…
        var imageIndex = pruned.ToList().IndexOf(image);
        Assert.True(imageIndex > 0, "the image must not come before all text");
        Assert.True(imageIndex < pruned.Count - 1, "the image must not come after all text");
    }

    [Fact]
    public void DropsBlocksThatFallEntirelyInsideTheRemovedSpan()
    {
        // 一个块完全在被移除区间内时，切片结果是空串 ⇒ 该块被丢掉。
        //
        // ⚠️ **这条判据的第一版漏了一层**（§581 变异 M5 不咬）：它只检查"连续的 m 串不存在"，
        //    而空块是**空字符串**，不含 m——所以"空块被留下"这个变异它抓不到。
        //    真正的判据必须是"结果里没有任何空文本块"，与内容无关。
        var blocks = new ContentBlock[]
        {
            T(new string('a', 10)),
            T(new string('m', 80)),
            T(new string('z', 10)),
        };
        var budget = Budget(threshold: 49, head: 5, tail: 5);

        var pruned = ToolResultPruner.PruneContent(blocks, budget);

        Assert.NotNull(pruned);
        // 中间那块（80 个 m）整个落在被移除区间 ⇒ 不出现。
        Assert.DoesNotContain(
            pruned.OfType<TextBlock>(),
            block => block.Text.Contains("mmmm", StringComparison.Ordinal));
        // ⚠️ 而且结果里不能有空文本块——这是"整块被丢掉"的直接判据。
        Assert.DoesNotContain(
            pruned.OfType<TextBlock>(),
            block => block.Text.Length == 0);
    }

    [Fact]
    public void ProducesSomethingStrictlySmaller()
    {
        var blocks = new ContentBlock[] { T(new string('x', 1000)) };
        var budget = Budget(threshold: 109, head: 50, tail: 20);

        var pruned = ToolResultPruner.PruneContent(blocks, budget);

        Assert.NotNull(pruned);
        Assert.True(
            ToolResultPruner.MeasureContent(pruned) < 1000,
            "the replacement must be strictly smaller than the original");
        Assert.True(
            ToolResultPruner.MeasureContent(pruned) <= budget.ThresholdChars,
            "the replacement must be within the threshold");
    }

    [Fact]
    public void WorksWithDefaultBudgets()
    {
        // 默认阈值 8192、头 4096、尾 1024。
        var blocks = new ContentBlock[] { T(new string('x', 10_000)) };

        var pruned = ToolResultPruner.PruneContent(blocks, Default());

        Assert.NotNull(pruned);
        Assert.True(ToolResultPruner.MeasureContent(pruned) <= ToolResultPruner.DefaultThresholdChars);
    }

    [Fact]
    public void RejectsABudgetThatCannotFitItsOwnOutput()
    {
        // ⚠️ 这一条挡住"裁剪之后还是超预算"的自相矛盾配置。
        //    头 100 + 标记 + 尾 100 远超阈值 50 ⇒ 裁剪永远白做，而调用方看到"裁了还是太大"。
        var error = Assert.Throws<CompactionConfigException>(() =>
            ToolResultPruner.ResolveBudget(Budget(threshold: 50, head: 100, tail: 100)));

        Assert.Contains("must be at most", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsABudgetThatExactlyFits()
    {
        // 边界：head + marker + tail 恰好等于阈值 ⇒ 允许（比较是 &lt;= 而不是 &lt;）。
        var markerLength = ToolResultPruner.CodePointLength(ToolResultPruner.PruneMarker);
        var budget = Budget(threshold: 10 + markerLength + 10, head: 10, tail: 10);

        Assert.NotNull(ToolResultPruner.ResolveBudget(budget));
    }

    [Fact]
    public void RejectsANonPositiveThreshold()
    {
        Assert.Throws<CompactionConfigException>(
            () => ToolResultPruner.ResolveBudget(Budget(threshold: 0, head: 0, tail: 0)));
    }

    [Fact]
    public void RejectsNegativeBudgets()
    {
        Assert.Throws<CompactionConfigException>(
            () => ToolResultPruner.ResolveBudget(Budget(threshold: 100, head: -1, tail: 0)));
        Assert.Throws<CompactionConfigException>(
            () => ToolResultPruner.ResolveBudget(Budget(threshold: 100, head: 0, tail: -1)));
    }
}
