namespace Dsh.TestSupport.Tests.Scenarios;

using Dsh.TestSupport.Fixtures;
using Dsh.TestSupport.Json;
using Dsh.TestSupport.Llm;
using Dsh.TestSupport.Scenarios;

/// <summary>
/// 回放 → 报告：守判据④的"可回归"那一半，以及"偏离必须定位到具体事件序号"。
/// </summary>
/// <remarks>
/// <para>
/// 这一组的做法是**故意让客户端的录制与期望不一致**：<see cref="ReplayScenario.RunAsync"/>
/// 分别接收夹具（期望）和客户端（实际），两个来源指向不同录制时就能稳定造出各种偏离。
/// 否则回放客户端太忠实了——它永远吐得跟录制一模一样，偏离路径根本走不到。
/// </para>
/// <para>
/// 第一个用例用的是上游真实 golden，所以它同时证明"真实录制 → 报告"整条路是通的，
/// 而不是"自己造的假数据能走通自己写的报告"。
/// </para>
/// </remarks>
public sealed class ReplayScenarioTests
{
    private const string RealGolden = "headless/headless-profile/session.expected.jsonl";

    [Fact]
    public async Task RunAsync_WhenReplayingRealGolden_ShouldReportNothingFailed()
    {
        var fixture = DshSessionFixtureImporter.Import(GoldenFixtures.Read(RealGolden));
        using var client = new DshReplayChatClient(fixture);

        var report = await ReplayScenario.RunAsync("headless-profile", RealGolden, fixture, client);

        Assert.Equal(0, report.FailedCount);
        Assert.Equal(ScenarioCheckStatus.Passed, report.Status);
        Assert.Equal("headless-profile", report.Id);
        Assert.Equal(RealGolden, report.Source);
        Assert.Equal(fixture.Entries.Count, client.ConsumedCalls);

        // 每次调用至少要有"内容 + 收尾原因"两条，最后再加一条收尾检查。
        Assert.True(
            report.Checks.Count >= fixture.Entries.Count + 1,
            $"expected at least {fixture.Entries.Count + 1} checks, got {report.Checks.Count}");
        Assert.Contains(report.Checks, check => check.Name == "recording fully consumed");
    }

    [Fact]
    public async Task RunAsync_WhenRunTwice_ShouldProduceByteIdenticalReports()
    {
        var fixture = DshSessionFixtureImporter.Import(GoldenFixtures.Read(RealGolden));

        async Task<string> RunOnce()
        {
            using var client = new DshReplayChatClient(fixture);
            return (await ReplayScenario.RunAsync("headless-profile", RealGolden, fixture, client)).ToJsonl();
        }

        var first = await RunOnce();
        var second = await RunOnce();

        // 这才是"可回归"：报告里不能有任何会变的东西（时钟、耗时、GUID、枚举顺序）。
        Assert.Equal(first, second, StringComparer.Ordinal);
        Assert.True(ScenarioReportComparer.Compare(first, second).IsMatch);
    }

    [Fact]
    public async Task RunAsync_WhenReplayedContentDiffers_ShouldPointAtTheFirstDivergingChunk()
    {
        var expected = FixtureOf(Stream(TextDelta("a"), Finish("stop")));
        var actual = FixtureOf(Stream(TextDelta("b"), Finish("stop")));
        using var client = new DshReplayChatClient(actual);

        var report = await ReplayScenario.RunAsync("diverge", "synthetic", expected, client);

        var check = Assert.Single(report.Checks, item => item.Name == "call 1 chunk contents");
        Assert.Equal(ScenarioCheckStatus.Failed, check.Status);

        // 条数一样、第 1 条不同 → 落点是 chunk 1，而不是笼统的 "call 1"。
        Assert.Equal(ScenarioLocation.Chunk(1), check.Location);
        Assert.Contains("a", check.Expected, StringComparison.Ordinal);
        Assert.Contains("b", check.Actual, StringComparison.Ordinal);
        Assert.Equal(ScenarioCheckStatus.Failed, report.Status);
    }

    [Fact]
    public async Task RunAsync_WhenReplayedStreamIsShorter_ShouldPointAtTheCallAndSkipContents()
    {
        var expected = FixtureOf(Stream(TextDelta("a"), TextDelta("b"), Finish("stop")));
        var actual = FixtureOf(Stream(TextDelta("a"), Finish("stop")));
        using var client = new DshReplayChatClient(actual);

        var report = await ReplayScenario.RunAsync("shorter", "synthetic", expected, client);

        var count = Assert.Single(report.Checks, item => item.Name == "call 1 chunk count");
        Assert.Equal(ScenarioCheckStatus.Failed, count.Status);
        Assert.Equal(ScenarioLocation.Call(1), count.Location);
        Assert.Equal("3", count.Expected);
        Assert.Equal("2", count.Actual);

        // 条数都不对，逐条比只会把同一个事实再说一遍——但**不能删**，必须显式标跳过，
        // 否则读报告的人会以为"内容这一项验过了"。
        var contents = Assert.Single(report.Checks, item => item.Name == "call 1 chunk contents");
        Assert.Equal(ScenarioCheckStatus.Skipped, contents.Status);
        Assert.False(string.IsNullOrEmpty(contents.Message));

        // 条数不对就不判收尾原因：那条流根本不是同一段对话的结尾。
        Assert.DoesNotContain(report.Checks, item => item.Name == "call 1 finish reason");
    }

    [Fact]
    public async Task RunAsync_WhenRecordingWasNotFullyConsumed_ShouldFailTheClosureCheck()
    {
        // 第二次录到的调用是"挂住"：场景跳过了它，于是录制只被消费了 1/2。
        // 这是上游最在意的那种"静默欠跑"，必须在收尾时明说。
        var fixture = FixtureOf(Stream(TextDelta("a"), Finish("stop")), new DshReplayEntry.Hang());
        using var client = new DshReplayChatClient(fixture);

        var report = await ReplayScenario.RunAsync("hang", "synthetic", fixture, client);

        var hang = Assert.Single(report.Checks, item => item.Name == "call 2 chunks");
        Assert.Equal(ScenarioCheckStatus.Skipped, hang.Status);

        var closure = Assert.Single(report.Checks, item => item.Name == "recording fully consumed");
        Assert.Equal(ScenarioCheckStatus.Failed, closure.Status);
        Assert.Equal(ScenarioLocation.Call(2), closure.Location);
        Assert.Contains("1/2", closure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenScriptedFailureMatchesTheRecording_ShouldPass()
    {
        var fixture = FixtureOf(new DshReplayEntry.Fails([], "boom", "overloaded", Accepted: true));
        using var client = new DshReplayChatClient(fixture);

        var report = await ReplayScenario.RunAsync("fails", "synthetic", fixture, client);

        var check = Assert.Single(report.Checks, item => item.Name == "call 1 failure");
        Assert.Equal(ScenarioCheckStatus.Passed, check.Status);
        Assert.Equal(ScenarioCheckStatus.Passed, report.Status);
    }

    [Fact]
    public async Task RunAsync_WhenScriptedFailureDiffersFromTheRecording_ShouldReportBothSides()
    {
        var expected = FixtureOf(new DshReplayEntry.Fails([], "boom", "overloaded", Accepted: true));
        var actual = FixtureOf(new DshReplayEntry.Fails([], "boom", "rate-limited", Accepted: false));
        using var client = new DshReplayChatClient(actual);

        var report = await ReplayScenario.RunAsync("fails-mismatch", "synthetic", expected, client);

        var check = Assert.Single(report.Checks, item => item.Name == "call 1 failure");
        Assert.Equal(ScenarioCheckStatus.Failed, check.Status);

        // 只判"抛了"是不够的：任何一处无关的炸裂都会算通过。必须比 Code 与 Accepted。
        Assert.Equal("overloaded/accepted=True", check.Expected);
        Assert.Equal("rate-limited/accepted=False", check.Actual);
    }

    [Fact]
    public async Task RunAsync_WhenReplayThrowsUnexpectedly_ShouldRecordItInsteadOfEscaping()
    {
        // 期望两次调用，但客户端只有一份录制：第二次调用会撞上"录制已耗尽"。
        // 让这个异常逃出去就等于整份报告不存在——而"报告不存在"在 CI 里很像"没跑这个场景"。
        var expected = FixtureOf(
            Stream(TextDelta("a"), Finish("stop")),
            Stream(TextDelta("b"), Finish("stop")));
        var actual = FixtureOf(Stream(TextDelta("a"), Finish("stop")));
        using var client = new DshReplayChatClient(actual);

        var report = await ReplayScenario.RunAsync("exhausted", "synthetic", expected, client);

        var check = Assert.Single(report.Checks, item => item.Name == "call 2 replayed");
        Assert.Equal(ScenarioCheckStatus.Failed, check.Status);
        Assert.Equal(ScenarioLocation.Call(2), check.Location);
        Assert.Contains("SessionLogFixtureException", check.Message, StringComparison.Ordinal);

        // 一旦有一次调用崩了，后面的期望都不再可信，所以不再往下堆噪声检查。
        Assert.DoesNotContain(report.Checks, item => item.Name.StartsWith("call 3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_WhenReplayingEveryDerivableGolden_ShouldBeStableAcrossTwoRuns()
    {
        // 判据④的原话是"同一**批**场景重跑结果稳定"。只验一份 golden 只能证明"这一份稳定"，
        // 所以这里把全部可派生的上游录制跑一遍，再跑一遍，全批输出逐字节比。
        string[] goldens =
        [
            "acp/goal-wrapup/session.expected.jsonl",
            "headless/headless-profile/session.expected.jsonl",
            "headless/semantic-checkpoint/session.expected.jsonl",
            "headless/subagent-diagnostic/parent.expected.jsonl",
            "headless/subagent-inheritance/child.expected.jsonl",
            "headless/subagent-inheritance/parent.expected.jsonl",
            "headless/subagent-settlement/child.expected.jsonl",
            "headless/workspace-context-resume/offline-edit/session.expected.jsonl",
            "headless/workspace-context-resume/precedence-change/session.expected.jsonl",
        ];

        async Task<(string Batch, List<ScenarioReport> Reports)> RunBatchAsync()
        {
            var batch = new System.Text.StringBuilder();
            var reports = new List<ScenarioReport>(goldens.Length);
            foreach (var path in goldens)
            {
                var fixture = DshSessionFixtureImporter.Import(GoldenFixtures.Read(path));
                using var client = new DshReplayChatClient(fixture);
                var report = await ReplayScenario.RunAsync(path, path, fixture, client);
                reports.Add(report);
                batch.Append(report.ToJsonl());
            }

            return (batch.ToString(), reports);
        }

        var (firstBatch, firstReports) = await RunBatchAsync();
        var (secondBatch, _) = await RunBatchAsync();

        Assert.Equal(goldens.Length, firstReports.Count);
        foreach (var report in firstReports)
        {
            Assert.True(
                report.FailedCount == 0,
                $"{report.Id} reported {report.FailedCount} failed check(s): "
                + string.Join("; ", report.Checks
                    .Where(check => check.Status == ScenarioCheckStatus.Failed)
                    .Select(check => check.Name)));
            Assert.NotEqual(ScenarioCheckStatus.Skipped, report.Status);
        }

        // 全批拼起来也是逐字节稳定的：单份稳定不等于批次稳定（比如某份报告漏了 id 冲突以外的东西）。
        Assert.Equal(firstBatch, secondBatch, StringComparer.Ordinal);
    }

    private static DshSessionFixture FixtureOf(params DshReplayEntry[] entries) => new()
    {
        RecordedSessionId = "recorded-session",
        CreatedAt = 0,
        Primary = true,
        Entries = entries,
        SourceFormatVersion = 4,
    };

    private static DshReplayEntry.Chunks Stream(params string[] chunks) =>
        new([.. chunks.Select(JsonValue.Parse)]);

    private static string TextDelta(string text) =>
        "{\"type\":\"text-delta\",\"text\":\"" + text + "\"}";

    private static string Finish(string kind) =>
        "{\"type\":\"finish\",\"reason\":{\"kind\":\"" + kind
        + "\"},\"usage\":{\"inputTokens\":1,\"outputTokens\":1}}";
}
