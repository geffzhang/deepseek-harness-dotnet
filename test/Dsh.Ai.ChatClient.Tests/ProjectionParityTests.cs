namespace Dsh.Ai.ChatClient.Tests;

using Dsh.TestSupport.Fixtures;
using Dsh.TestSupport.Json;
using Dsh.TestSupport.Llm;
using Microsoft.Extensions.AI;

/// <summary>
/// 两套投影实现的对照：<see cref="DshReplayChatClient"/>（入站，吃录制的 JSON）
/// 与 <see cref="ChatResponseProjection"/>（出站，吃活的 <see cref="StreamChunk"/>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它们不可能共用代码，所以必须共用断言。</b> 回放客户端在 <c>Dsh.TestSupport</c> 里，
/// 而 T 批给那个项目的硬约束是"不得引用任何 <c>Dsh.*</c> 项目"（`C086`）。
/// 两份实现各读各的输入类型，读的是同一套投影纪律；纪律一旦在一边改了、另一边没改，
/// 症状是"回放测试全绿、真实链路不对"——最难查的一类，因为两边各自都自洽。
/// </para>
/// <para>
/// 刻意**不比较** <see cref="ChatResponseUpdate.RawRepresentation"/>：回放侧是录到的 JSON，
/// 出站侧是 chunk 实例。那是两者唯一该不同的地方，也是各自保真的锚点。
/// </para>
/// </remarks>
public sealed class ProjectionParityTests
{
    [Fact]
    public async Task Project_WhenComparedWithTheReplayClient_ShouldAgreeOnEveryChunkShape()
    {
        // (录制的 chunk JSON, 等价的活 chunk)
        var cases = new (string Json, StreamChunk Chunk)[]
        {
            ("""{"type":"text-delta","index":0,"text":"hi"}""", new TextDeltaChunk(0, "hi")),
            ("""{"type":"reasoning-delta","index":1,"text":"think"}""", new ReasoningDeltaChunk(1, "think")),
            ("""{"type":"text-delta","index":0,"text":""}""", new TextDeltaChunk(0, string.Empty)),
            ("""{"type":"block-start","index":2,"blockType":"text"}""", new BlockStartChunk(2, "text")),
            ("""{"type":"block-end","index":2,"block":{"type":"text","text":"hi"}}""",
                new BlockEndChunk(2, new TextBlock("hi"))),
            ("""{"type":"tool-call-delta","index":3,"id":"call-1","name":"get_weather","argumentsDelta":"{\"c"}""",
                new ToolCallDeltaChunk(3, new ToolCallId("call-1"), "get_weather", """{"c""")),
            ("""{"type":"tool-call-delta","index":3,"id":"call-1","argumentsDelta":"ity\":\"sf\"}"}""",
                new ToolCallDeltaChunk(3, new ToolCallId("call-1"), null, """ity":"sf"}""")),
            ("""{"type":"usage","usage":{"inputTokens":10,"outputTokens":5,"cacheReadTokens":3,"cacheWriteTokens":2,"totalTokens":20}}""",
                new UsageChunk(new TokenUsage(10, 5, 20, CacheReadTokens: 3, CacheWriteTokens: 2))),
            ("""{"type":"finish","reason":{"kind":"stop"}}""", new FinishChunk(StopFinish.Instance)),
            ("""{"type":"finish","reason":{"kind":"tool-calls"}}""", new FinishChunk(ToolCallsFinish.Instance)),
            ("""{"type":"finish","reason":{"kind":"max-tokens"}}""", new FinishChunk(MaxTokensFinish.Instance)),
        };

        foreach (var (json, chunk) in cases)
        {
            var replay = await ReplaySingleAsync(json);

            // 每个用例一个新状态：回放客户端那边也是"一次流一个状态"（`ScriptCursor` 每次
            // 新建 `StreamState`）。共用状态会让后一个用例"记住"前一个用例的工具名，
            // 于是这条对照测试测的就不是投影纪律，而是测试自己的泄漏。
            var projection = ChatResponseProjection.Project(chunk, new StreamProjectionState());

            Assert.Equal(replay.AdditionalProperties!["dsh.chunkType"], projection.AdditionalProperties!["dsh.chunkType"]);
            Assert.Equal(replay.FinishReason, projection.FinishReason);
            Assert.Equal(replay.Contents.Count, projection.Contents.Count);

            for (var index = 0; index < replay.Contents.Count; index++)
            {
                AssertSameContent(replay.Contents[index], projection.Contents[index], json);
            }

            // 两侧都必须有保真锚点，只是锚点的形状不同（JSON vs 实例）。
            Assert.NotNull(replay.RawRepresentation);
            Assert.NotNull(projection.RawRepresentation);
        }
    }

    private static void AssertSameContent(AIContent expected, AIContent actual, string json)
    {
        switch (expected)
        {
            case TextContent text:
                Assert.Equal(text.Text, Assert.IsType<TextContent>(actual).Text);
                break;

            case TextReasoningContent reasoning:
                Assert.Equal(reasoning.Text, Assert.IsType<TextReasoningContent>(actual).Text);
                break;

            case FunctionCallContent call:
            {
                var other = Assert.IsType<FunctionCallContent>(actual);
                Assert.Equal(call.CallId, other.CallId);
                Assert.Equal(call.Name, other.Name);
                Assert.Null(call.Arguments);
                Assert.Null(other.Arguments);
                Assert.Equal(
                    call.AdditionalProperties!["dsh.argumentsDelta"],
                    other.AdditionalProperties!["dsh.argumentsDelta"]);
                break;
            }

            case UsageContent usage:
            {
                var other = Assert.IsType<UsageContent>(actual).Details;
                Assert.Equal(usage.Details.InputTokenCount, other.InputTokenCount);
                Assert.Equal(usage.Details.OutputTokenCount, other.OutputTokenCount);
                Assert.Equal(usage.Details.CachedInputTokenCount, other.CachedInputTokenCount);
                Assert.Equal(usage.Details.TotalTokenCount, other.TotalTokenCount);
                break;
            }

            default:
                Assert.Fail($"parity case for '{json}' produced an unhandled content type");
                break;
        }
    }

    /// <summary>用只有一条 chunk 的夹具跑一次回放，只取那一条 update。</summary>
    private static async Task<ChatResponseUpdate> ReplaySingleAsync(string chunkJson)
    {
        var fixture = new DshSessionFixture
        {
            RecordedSessionId = "recorded-session",
            CreatedAt = 0,
            Primary = true,
            SourceFormatVersion = 4,
            Entries = [new DshReplayEntry.Chunks([JsonParser.Parse(chunkJson)])],
        };

        using var client = new DshReplayChatClient(fixture);
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync(
                           [new ChatMessage(ChatRole.User, "unused")]).ConfigureAwait(false))
        {
            updates.Add(update);
        }

        client.AssertConsumed();
        return Assert.Single(updates);
    }
}
