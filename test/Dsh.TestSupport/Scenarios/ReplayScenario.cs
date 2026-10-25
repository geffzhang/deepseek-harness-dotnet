namespace Dsh.TestSupport.Scenarios;

using Dsh.TestSupport.Fixtures;
using Dsh.TestSupport.Json;
using Dsh.TestSupport.Llm;

/// <summary>
/// 把"回放一份录制"这件事跑成一份报告。
/// </summary>
/// <remarks>
/// <para>
/// 判据④要的不是"能打印点东西"，而是"偏离项必须定位到具体事件序号"。
/// 所以这里的每一条失败都带落点，且落点尽量细：
/// </para>
/// <list type="bullet">
/// <item><description>chunk 条数不对 → 落点是 <c>call n</c>（整条流都不对，指到 chunk 没有意义）；</description></item>
/// <item><description>条数对但第 k 条不一样 → 落点是 <c>chunk k</c>（这才是真正需要人去看的那一条）；</description></item>
/// <item><description>录制没放完 → 落点是 <c>call n+1</c>（差的那一次调用）。</description></item>
/// </list>
/// <para>
/// <b>为什么这里自己遍历 chunk 而不用 <c>GetResponseAsync</c>：</b>非流式是聚合的，delta 边界会消失。
/// 而"回放是否忠实"必须验到 delta 边界——那正是 <c>C029</c> 的立足点。
/// </para>
/// </remarks>
public static class ReplayScenario
{
    /// <summary>报告里长文本的截断长度。</summary>
    /// <remarks>
    /// 截断长度固定为常量，不按行宽自动调整：报告要能逐字节比较，任何"自适应"都会引入不稳定。
    /// </remarks>
    private const int SummaryLength = 160;

    /// <summary>回放一份录制并生成报告。</summary>
    /// <param name="id">场景标识。</param>
    /// <param name="source">来源标签（相对路径）。</param>
    /// <param name="fixture">录制夹具。</param>
    /// <param name="client">回放客户端（必须已绑定到该夹具）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>报告。</returns>
    public static async Task<ScenarioReport> RunAsync(
        string id,
        string source,
        DshSessionFixture fixture,
        DshReplayChatClient client,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(client);

        var report = new ScenarioReport(id, source);

        for (var call = 0; call < fixture.Entries.Count; call++)
        {
            var number = call + 1;
            try
            {
                switch (fixture.Entries[call])
                {
                    case DshReplayEntry.Hang:
                        // 挂起条目没有可判定的期望值：它记录的是"当时没回来"，不是一个结果。
                        // 拿它当通过就是假绿，所以显式跳过并说明理由。
                        report.Add(ScenarioCheck.Skipped(
                            $"call {number} chunks",
                            "recorded call never returned; there is no expected stream to compare"));
                        continue;

                    case DshReplayEntry.Fails fails:
                        await ReportFailingCallAsync(report, number, fails, client, cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    case DshReplayEntry.Chunks chunks:
                        await ReportStreamingCallAsync(report, number, chunks.Stream, client, cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    default:
                        report.Add(ScenarioCheck.Skipped(
                            $"call {number} chunks",
                            $"unknown replay entry type {fixture.Entries[call].GetType().Name}"));
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                // 调用方取消不是场景失败：场景没有跑完，报告里也不该伪造一条结论。
                throw;
            }
            catch (Exception error)
            {
                // 非剧本异常（录制提前耗尽、客户端装配错等）也必须落进报告：
                // 让它逃出去就等于整份报告不存在，而"报告不存在"在 CI 里看起来很像"没跑这个场景"。
                report.Add(ScenarioCheck.Failed(
                    $"call {number} replayed",
                    ScenarioLocation.Call(number),
                    message: $"{error.GetType().Name}: {error.Message}"));
                break;
            }
        }

        try
        {
            client.AssertConsumed();
            report.Add(ScenarioCheck.Passed("recording fully consumed"));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            report.Add(ScenarioCheck.Failed(
                "recording fully consumed",
                ScenarioLocation.Call(client.ConsumedCalls + 1),
                message: error.Message));
        }

        return report;
    }

    /// <summary>回放一条以正常流结束的调用。</summary>
    private static async Task ReportStreamingCallAsync(
        ScenarioReport report,
        int number,
        IReadOnlyList<JsonValue> recorded,
        DshReplayChatClient client,
        CancellationToken cancellationToken)
    {
        var replayed = new List<JsonValue>();
        await foreach (var update in client.GetStreamingResponseAsync([], null, cancellationToken)
                           .ConfigureAwait(false))
        {
            replayed.Add((JsonValue)update.RawRepresentation!);
        }

        if (recorded.Count != replayed.Count)
        {
            report.Add(ScenarioCheck.Failed(
                $"call {number} chunk count",
                ScenarioLocation.Call(number),
                recorded.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                replayed.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "replayed stream length differs from the recording"));
            report.Add(ScenarioCheck.Skipped(
                $"call {number} chunk contents",
                "stream length already differs; per-chunk comparison would only repeat it"));
            return;
        }

        ReportFirstChunkDifference(report, number, recorded, replayed);

        if (recorded.Count > 0)
        {
            var recordedFinish = FinishKind(recorded[^1]);
            var replayedFinish = FinishKind(replayed[^1]);
            report.Add(string.Equals(recordedFinish, replayedFinish, StringComparison.Ordinal)
                ? ScenarioCheck.Passed($"call {number} finish reason")
                : ScenarioCheck.Failed(
                    $"call {number} finish reason",
                    ScenarioLocation.Chunk(recorded.Count),
                    recordedFinish,
                    replayedFinish));
        }
    }

    /// <summary>回放一条按剧本失败的调用。</summary>
    /// <remarks>
    /// 这里判的不是"抛了"，而是"抛出的 <c>Code</c> 与 <c>Accepted</c> 与录制一致"。
    /// 只判抛异常会让任何一处无关的炸裂都算通过。
    /// </remarks>
    private static async Task ReportFailingCallAsync(
        ScenarioReport report,
        int number,
        DshReplayEntry.Fails fails,
        DshReplayChatClient client,
        CancellationToken cancellationToken)
    {
        var name = $"call {number} failure";
        try
        {
            await foreach (var _ in client.GetStreamingResponseAsync([], null, cancellationToken)
                               .ConfigureAwait(false))
            {
                // 剧本说这次要失败，收到任何 update 都说明剧本没生效。
            }
        }
        catch (DshReplayFailureException error)
        {
            var codeMatches = string.Equals(error.Code, fails.Code, StringComparison.Ordinal);
            var acceptedMatches = error.Accepted == fails.Accepted;
            report.Add(codeMatches && acceptedMatches
                ? ScenarioCheck.Passed(name)
                : ScenarioCheck.Failed(
                    name,
                    ScenarioLocation.Call(number),
                    $"{fails.Code}/accepted={fails.Accepted}",
                    $"{error.Code}/accepted={error.Accepted}"));
            return;
        }

        report.Add(ScenarioCheck.Failed(
            name,
            ScenarioLocation.Call(number),
            $"{fails.Code}/accepted={fails.Accepted}",
            "no exception",
            "the recording scripts a failure for this call"));
    }

    private static void ReportFirstChunkDifference(
        ScenarioReport report,
        int call,
        IReadOnlyList<JsonValue> recorded,
        IReadOnlyList<JsonValue> replayed)
    {
        var name = $"call {call} chunk contents";
        for (var index = 0; index < recorded.Count; index++)
        {
            var expected = recorded[index].ToCompactJson();
            var actual = replayed[index].ToCompactJson();
            if (string.Equals(expected, actual, StringComparison.Ordinal))
            {
                continue;
            }

            report.Add(ScenarioCheck.Failed(
                name,
                ScenarioLocation.Chunk(index + 1),
                Summarize(expected),
                Summarize(actual),
                "first diverging chunk in this call"));
            return;
        }

        report.Add(ScenarioCheck.Passed(name));
    }

    /// <summary>取一条 chunk 的 <c>type</c>；<c>finish</c> 则附上 <c>reason.kind</c>。</summary>
    private static string FinishKind(JsonValue chunk) =>
        chunk is JsonObject record
            ? record.GetString("type") switch
            {
                "finish" => "finish:" + (record.GetObject("reason")?.GetString("kind") ?? "?"),
                var type => type ?? "?",
            }
            : "?";

    /// <summary>
    /// 把长 JSON 截断成可放进报告摘要的一行。
    /// </summary>
    /// <remarks>
    /// 截断点固定，且**保留前缀**而不是头尾各半：偏离通常从第一个不同的字符开始，
    /// 头尾各半会把那个位置切成两段，反而更难对。
    /// </remarks>
    private static string Summarize(string value) =>
        value.Length <= SummaryLength ? value : value[..SummaryLength] + "…";
}
