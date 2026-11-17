namespace Dsh.Infra.Tests;

/// <summary>
/// spill 策略通知的格式化与识别（上游
/// <c>packages/spill/spill-policy/src/notice.ts</c>；判据
/// <c>tests/notice.spec.ts</c> 6 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：</b> §459 探针先否掉两条路（`subagent/catalog.ts` 3 条集成、插件三候选依赖的
/// <c>FsWriteIntent</c>／<c>CommandRuntime</c>／<c>GoalService</c> 在本仓 <c>src/</c> 零命中），
/// 改量同仓 <c>spill-policy</c> 的纯函数文件。本片落 <c>notice.ts</c>（59 行、6 条判据），
/// 同包 <c>retention.ts</c>（104 行／8 条）留作下一片。
/// </para>
/// <para>
/// <b>零新增依赖</b>：只用到 §451 已落的 <see cref="OutputRetentionText.DescribeOmitted"/>。
/// </para>
/// </remarks>
public sealed class SpillNoticeTests
{
    private static readonly SpillNoticeRef Reference = new("/spill/output.txt", "Read the file.");

    /// <summary>一比一 <c>:10</c>：保留历史拼写，与格式化器独立互证。</summary>
    [Fact]
    public void PreservesTheHistoricalSpellingIndependentlyOfTheFormatter()
    {
        const string Historical =
            "(Omitted 50000 bytes. Full formatted result stored at: /spill/output.txt. Read the file.)";

        Assert.Equal(Historical, SpillNotice.FormatSpillNotice(Omitted.Exact(50000), Reference));
        Assert.True(SpillNotice.HasSpillNotice(Historical));
        Assert.True(SpillNotice.HasSpillNotice("failed\n[exit code: 7]\n\n" + Historical));
    }

    /// <summary>一比一 <c>:17</c>：认出产出方能格式化出的每一种省略形态。</summary>
    [Fact]
    public void RecognizesEveryOmissionFormTheProducerCanFormat()
    {
        foreach (var omitted in new[] { Omitted.None, Omitted.Unknown, Omitted.Exact(0) })
        {
            var notice = SpillNotice.FormatSpillNotice(omitted, Reference);
            Assert.True(SpillNotice.HasSpillNotice(notice), $"notice={notice}");
            Assert.True(SpillNotice.HasSpillNotice("preview\n\n" + notice), $"prefixed={notice}");
        }
    }

    /// <summary>一比一 <c>:25</c>：报告整图省略，同时仍认出历史纯文本通知。</summary>
    [Fact]
    public void ReportsWholeImageOmissionsWhileRecognizingHistoricalTextOnlyNotices()
    {
        var notice = SpillNotice.FormatSpillNotice(Omitted.Exact(12), Reference, images: 2);

        Assert.Contains("Omitted 12 bytes. Omitted 2 images.", notice, StringComparison.Ordinal);
        Assert.True(SpillNotice.HasSpillNotice(notice));

        // ⚠️ 前导零不是产出方的写法（上游正则 `[1-9][0-9]*`）。
        Assert.False(SpillNotice.HasSpillNotice(notice.Replace("2 images", "02 images", StringComparison.Ordinal)));

        // ⚠️ 超出 JS 安全整数范围的数字必须被拒。
        Assert.False(SpillNotice.HasSpillNotice(
            notice.Replace("2 images", "9007199254740992 images", StringComparison.Ordinal)));
    }

    /// <summary>一比一 <c>:34</c>：定位符与检索文本保持不透明，含括号与换行。</summary>
    [Fact]
    public void KeepsLocatorAndRetrievalTextOpaqueIncludingParenthesesAndNewlines()
    {
        var notice = SpillNotice.FormatSpillNotice(
            Omitted.Exact(42),
            new SpillNoticeRef("/spill/报告 (1).txt", "Read it.\n\n(additional guidance)"));

        Assert.True(SpillNotice.HasSpillNotice(notice));
        Assert.True(SpillNotice.HasSpillNotice("preview\n\n" + notice));
    }

    /// <summary>一比一 <c>:42</c>：扫描大量非通知前缀后仍能认出末尾的那条通知。</summary>
    [Fact]
    public void ScansRepeatedNonNoticePrefixesWithoutLosingTheFinalNotice()
    {
        var prefix = string.Concat(Enumerable.Repeat("\n\n(ordinary output", 20000));

        Assert.False(SpillNotice.HasSpillNotice(prefix + ")"));

        var notice = SpillNotice.FormatSpillNotice(Omitted.Exact(42), Reference);
        Assert.True(SpillNotice.HasSpillNotice(prefix + "\n\n" + notice));
    }

    /// <summary>一比一 <c>:48</c>：拒绝普通、残缺、非末尾与畸形的通知文本。</summary>
    [Fact]
    public void RejectsOrdinaryPartialNonFinalAndMalformedNoticeText()
    {
        var notice = SpillNotice.FormatSpillNotice(Omitted.Exact(42), Reference);

        string[] rejected =
        [
            string.Empty,
            "ordinary output)",
            "(ordinary output)",
            "\n\n(ordinary output)",
            "prefix" + notice,
            notice[..^1],
            notice + "\nother output",
            notice.Replace("42", "-1", StringComparison.Ordinal),
            notice.Replace("42", "1.5", StringComparison.Ordinal),
            notice.Replace("42", "0042", StringComparison.Ordinal),
            notice.Replace("Omitted", "Ignored", StringComparison.Ordinal),
            notice.Replace(". Read the file.", string.Empty, StringComparison.Ordinal),
        ];

        foreach (var text in rejected)
        {
            Assert.False(SpillNotice.HasSpillNotice(text), $"should reject: {text}");
        }
    }
}
