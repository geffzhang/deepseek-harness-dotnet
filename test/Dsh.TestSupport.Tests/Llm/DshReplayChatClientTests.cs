namespace Dsh.TestSupport.Tests.Llm;

using Dsh.TestSupport.Fixtures;
using Dsh.TestSupport.Json;
using Dsh.TestSupport.Llm;
using Dsh.TestSupport.Normalization;
using Microsoft.Extensions.AI;

/// <summary>
/// 回放客户端：顶替供应商，全程无 API Key。
/// </summary>
/// <remarks>
/// 这一组测试守的是 T 批退出判据③——"回放实现能直接喂给 <see cref="IChatClient"/>"。
/// 第一个用例用的是上游真实录制的会话日志，所以它同时证明"录制 → 夹具 → IChatClient 流"
/// 整条路是通的，而不是"我们自己造的假数据能走通"。
/// </remarks>
public sealed class DshReplayChatClientTests
{
    [Fact]
    public async Task GetStreamingResponseAsync_WhenReplayingRecordedGolden_ShouldEmitEveryChunkInOrder()
    {
        var fixture = DshSessionFixtureImporter.Import(
            GoldenFixtures.Read("headless/headless-profile/session.expected.jsonl"));

        using var client = new DshReplayChatClient(fixture);
        List<ChatResponseUpdate>? firstCallUpdates = null;

        // 整份录制都放一遍：只有这样 AssertConsumed 才有意义（少放一次就该红）。
        for (var call = 0; call < fixture.Entries.Count; call++)
        {
            var entry = Assert.IsType<DshReplayEntry.Chunks>(fixture.Entries[call]);
            var updates = await CollectAsync(client);
            if (call == 0)
            {
                firstCallUpdates = updates;
            }

            Assert.Equal(entry.Stream.Count, updates.Count);

            // 逐条对上：RawRepresentation 必须就是那条 chunk，一个字不差。
            for (var index = 0; index < updates.Count; index++)
            {
                Assert.Equal(
                    entry.Stream[index].ToCompactJson(),
                    ((JsonValue)updates[index].RawRepresentation!).ToCompactJson());
            }

            // 一旦客户端回报 ConversationId，配了 history provider 的 MAF Agent 会直接抛。
            Assert.All(updates, update => Assert.Null(update.ConversationId));
        }

        // 第一次调用以工具调用收尾（不是 stop）——照着记录断言，别照着想象断言。
        var firstStream = ((DshReplayEntry.Chunks)fixture.Entries[0]).Stream;
        var reason = ((JsonObject)((JsonObject)firstStream[^1]).Get("reason")!).GetString("kind");
        Assert.Equal("tool-calls", reason);
        Assert.Equal(ChatFinishReason.ToolCalls, firstCallUpdates![^1].FinishReason);

        Assert.Equal(fixture.Entries.Count, client.ConsumedCalls);
        client.AssertConsumed();
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenRecordingIsExhausted_ShouldAskToReRecord()
    {
        using var client = new DshReplayChatClient(SingleCallFixture());

        await CollectAsync(client);

        var error = await Assert.ThrowsAsync<SessionLogFixtureException>(() => CollectAsync(client));
        Assert.Contains("asked for call 2 but its script has only 1", error.Message, StringComparison.Ordinal);
        Assert.Contains("re-record the scenario", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AssertConsumed_WhenScenarioIssuedFewerCallsThanRecorded_ShouldReportUnderrun()
    {
        // 录制比实际多，就是"测试还是绿的但只验了一半"——运行期看不出来，只能收尾查。
        var fixture = DshSessionFixtureImporter.Import(
            GoldenFixtures.Read("headless/subagent-inheritance/parent.expected.jsonl"));
        Assert.True(fixture.Entries.Count > 1);

        using var client = new DshReplayChatClient(fixture);
        await CollectAsync(client);

        var error = Assert.Throws<SessionLogFixtureException>(() => client.AssertConsumed());
        Assert.Contains(
            $"{fixture.RecordedSessionId} consumed 1/{fixture.Entries.Count} recorded call(s)",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenScriptHasMultipleCalls_ShouldNotAutoBind()
    {
        var fixtures = DshSessionFixtureImporter.ImportMany(
        [
            GoldenFixtures.Read("headless/headless-profile/session.expected.jsonl"),
            GoldenFixtures.Read("headless/subagent-settlement/child.expected.jsonl"),
        ]);

        using var client = new DshReplayChatClient(fixtures);

        // 不猜：绑错会话只会表现为"某条流对不上"，会在离现场很远的地方爆出来。
        var error = await Assert.ThrowsAsync<SessionLogFixtureException>(() => CollectAsync(client));
        Assert.Contains("must call Bind(liveSessionKey) first", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bind_WhenSecondScriptIsBound_ShouldRouteLaterCallsToIt()
    {
        var fixtures = DshSessionFixtureImporter.ImportMany(
        [
            GoldenFixtures.Read("headless/headless-profile/session.expected.jsonl"),
            GoldenFixtures.Read("headless/subagent-settlement/child.expected.jsonl"),
        ]);

        using var client = new DshReplayChatClient(fixtures);
        client.Bind("live-primary");
        var primaryUpdates = await CollectAsync(client);
        client.Bind("live-child");
        var childUpdates = await CollectAsync(client);

        Assert.NotEmpty(primaryUpdates);
        Assert.NotEmpty(childUpdates);
        Assert.Equal(new[] { "live-primary", "live-child" }, client.BoundSessions);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenEntryFails_ShouldYieldPrefixThenThrowWithCode()
    {
        var fixture = Fixture(
            new DshReplayEntry.Fails(
                TextStream("partial "),
                "provider overloaded",
                "rate_limit",
                Accepted: true));

        using var client = new DshReplayChatClient(fixture);

        // 前缀 chunk 先吐出来，然后才抛——上游 "throw may replay prefix chunks before failing"。
        var updates = new List<ChatResponseUpdate>();
        var error = await Assert.ThrowsAsync<DshReplayFailureException>(async () =>
        {
            await foreach (var update in client.GetStreamingResponseAsync([]))
            {
                updates.Add(update);
            }
        });

        Assert.Single(updates);
        Assert.Equal("provider overloaded", error.Message);
        Assert.Equal("rate_limit", error.Code);
        Assert.True(error.Accepted);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenToolCallDeltaArrives_ShouldNotPretendArgumentsAreComplete()
    {
        var fixture = Fixture(new DshReplayEntry.Chunks(Chunks(
            """[{"type":"tool-call-delta","index":0,"id":"call_1","name":"read_file","argumentsDelta":"{\"pa"}]""")));

        using var client = new DshReplayChatClient(fixture);
        var updates = await CollectAsync(client);

        var call = Assert.IsType<FunctionCallContent>(Assert.Single(updates[0].Contents));
        // 半截 JSON 不是参数：解析它等于伪造一个"完整调用"。
        Assert.Null(call.Arguments);
        Assert.Equal("{\"pa", call.AdditionalProperties!["dsh.argumentsDelta"]);
        Assert.Equal("call_1", call.CallId);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenTextDeltasArrive_ShouldKeepEveryBoundary()
    {
        var fixture = Fixture(new DshReplayEntry.Chunks(Chunks(
            """[{"type":"text-delta","index":0,"text":"a"},"""
            + """{"type":"text-delta","index":0,"text":"b"},"""
            + """{"type":"text-delta","index":0,"text":"c"}]""")));

        using var client = new DshReplayChatClient(fixture);
        var updates = await CollectAsync(client);

        // 合并就把"真增量"抹掉了，于是上游"首个 update 早于流结束"的断言会变成永远通过。
        Assert.Equal(3, updates.Count);
        Assert.Equal(["a", "b", "c"], updates.Select(update => Assert.IsType<TextContent>(update.Contents[0]).Text));
    }

    [Fact]
    public async Task GetResponseAsync_WhenStreamCompletes_ShouldAggregateToASingleResponse()
    {
        var fixture = Fixture(new DshReplayEntry.Chunks(Chunks(
            """[{"type":"text-delta","index":0,"text":"he"},"""
            + """{"type":"text-delta","index":0,"text":"llo"},"""
            + """{"type":"finish","reason":{"kind":"stop"}}]""")));

        using var client = new DshReplayChatClient(fixture);
        var response = await client.GetResponseAsync([]);

        Assert.Equal("hello", response.Text);
        Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenUsageCarriesCache_ShouldCountBilledInput()
    {
        // dsh 的计数是互斥的：inputTokens 只含未命中部分，计费输入 = 三项之和。
        var fixture = Fixture(new DshReplayEntry.Chunks(Chunks(
            """[{"type":"usage","usage":{"inputTokens":10,"outputTokens":3,"cacheReadTokens":5,"cacheWriteTokens":2}}]""")));

        using var client = new DshReplayChatClient(fixture);
        var updates = await CollectAsync(client);

        var usage = Assert.IsType<UsageContent>(Assert.Single(updates[0].Contents)).Details;
        Assert.Equal(17L, usage.InputTokenCount);
        Assert.Equal(5L, usage.CachedInputTokenCount);
        Assert.Equal(3L, usage.OutputTokenCount);
        Assert.Equal(20L, usage.TotalTokenCount);

        // UsageDetails 是投影，原始 usage 才是"一分不差"的那份——cacheWriteTokens 只在里面。
        Assert.NotNull(updates[0].Contents[0].AdditionalProperties!["dsh.usage"]);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenFinishReasonIsAborted_ShouldNotClaimStop()
    {
        // aborted/error 在 M.E.AI 没有对应物。硬塞 Stop 会让"中途被取消"看起来像"正常说完"。
        var fixture = Fixture(new DshReplayEntry.Chunks(Chunks(
            """[{"type":"finish","reason":{"kind":"aborted","failure":{"message":"cancelled"}}}]""")));

        using var client = new DshReplayChatClient(fixture);
        var updates = await CollectAsync(client);

        Assert.Null(updates[0].FinishReason);
        // 但原文还在：要区分 aborted 与 error 的人读 RawRepresentation。
        Assert.Contains("aborted", ((JsonValue)updates[0].RawRepresentation!).ToCompactJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void GetService_WhenAskedForChatClient_ShouldReturnItself()
    {
        using var client = new DshReplayChatClient(SingleCallFixture());

        Assert.Same(client, client.GetService(typeof(IChatClient)));
        Assert.Null(client.GetService(typeof(string)));
    }

    private static async Task<List<ChatResponseUpdate>> CollectAsync(IChatClient client)
    {
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync([]))
        {
            updates.Add(update);
        }

        return updates;
    }

    private static DshSessionFixture SingleCallFixture() =>
        Fixture(new DshReplayEntry.Chunks(Chunks("""[{"type":"finish","reason":{"kind":"stop"}}]""")));

    private static DshSessionFixture Fixture(params DshReplayEntry[] entries) => new()
    {
        RecordedSessionId = "recorded",
        CreatedAt = 0,
        Primary = true,
        Entries = entries,
        SourceFormatVersion = 4,
    };

    private static IReadOnlyList<JsonValue> Chunks(string streamJson) =>
        [.. ((JsonArray)JsonValue.Parse(streamJson)).Items];

    private static IReadOnlyList<JsonValue> TextStream(string text) =>
    [
        JsonObject.Create()
            .Set("type", new JsonString("text-delta"))
            .Set("index", JsonNumber.FromInt64(0))
            .Set("text", new JsonString(text)),
    ];
}
