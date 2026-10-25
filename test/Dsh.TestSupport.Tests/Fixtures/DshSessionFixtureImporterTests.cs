namespace Dsh.TestSupport.Tests.Fixtures;

using Dsh.TestSupport.Fixtures;
using Dsh.TestSupport.Json;
using Dsh.TestSupport.Normalization;

/// <summary>
/// 从 dsh 会话日志派生回放夹具。
/// </summary>
/// <remarks>
/// 这里最有分量的断言是第一个用例：拿<b>上游真实产出的 10 份会话日志</b>各跑一遍派生。
/// 它同时验证了三件事——① 每一份日志的流都以 <c>finish</c> 结尾（否则派生会拒绝）；
/// ② 我们认识的记录类型覆盖了真实日志里出现的全部类型；③ 头部的 id / createdAt / 代次读得对。
/// 用合成样本做不到第 ①② 点：合成样本只会包含"我以为会出现的"东西。
/// </remarks>
public sealed class DshSessionFixtureImporterTests
{
    [Theory]
    [InlineData("acp/goal-wrapup/session.expected.jsonl")]
    [InlineData("headless/headless-profile/session.expected.jsonl")]
    [InlineData("headless/semantic-checkpoint/session.expected.jsonl")]
    [InlineData("headless/subagent-diagnostic/parent.expected.jsonl")]
    [InlineData("headless/subagent-inheritance/child.expected.jsonl")]
    [InlineData("headless/subagent-inheritance/parent.expected.jsonl")]
    [InlineData("headless/subagent-settlement/child.expected.jsonl")]
    [InlineData("headless/workspace-context-resume/offline-edit/session.expected.jsonl")]
    [InlineData("headless/workspace-context-resume/precedence-change/session.expected.jsonl")]
    public void Import_WhenFedRecordedSessionGolden_ShouldDeriveCompleteScript(string relativePath)
    {
        var rawLog = GoldenFixtures.Read(relativePath);

        var fixture = DshSessionFixtureImporter.Import(rawLog);

        Assert.Equal(4, fixture.SourceFormatVersion);
        Assert.NotEmpty(fixture.RecordedSessionId);
        Assert.NotEmpty(fixture.Entries);
        foreach (var entry in fixture.Entries)
        {
            var chunks = Assert.IsType<DshReplayEntry.Chunks>(entry);
            Assert.NotEmpty(chunks.Stream);
            Assert.Equal("finish", ((JsonObject)chunks.Stream[^1]).GetString("type"));
        }
    }

    [Fact]
    public void Import_WhenRecordedTurnWasCutOffMidStream_ShouldRefuseLikeUpstream()
    {
        // 这不是构造出来的样本：acp/goal-round-driver 的 turn 3/1 真的只留下
        // block-start + 一段文本，没有 block-end / usage / finish——目标轮次用尽，流被截断。
        // 真数据第一次就命中了这条拒绝规则，说明它不是在防一个想象中的情况。
        var rawLog = GoldenFixtures.Read("acp/goal-round-driver/session.expected.jsonl");

        var error = Assert.Throws<SessionLogFixtureException>(() => DshSessionFixtureImporter.Import(rawLog));

        Assert.Equal(
            "llm-replay: model call 3/1 ended without a finish chunk (a thrown stream); "
            + "this scenario needs a replay.override.json sidecar",
            error.Message);
    }

    [Fact]
    public void Import_WhenLogIsHeaderOnly_ShouldYieldEmptyScript()
    {
        const string Log = """{"type":"session","version":4,"id":"s","createdAt":7}""" + "\n";

        var fixture = DshSessionFixtureImporter.Import(Log);

        Assert.Empty(fixture.Entries);
        Assert.Equal(7L, fixture.CreatedAt);
    }

    [Fact]
    public void Import_WhenStreamDoesNotEndWithFinish_ShouldRefuseAndPointAtSidecar()
    {
        // 没有 finish 说明那次调用抛了；"抛"的回放需要错误消息与错误码，日志里没有。
        var log = Header()
                  + """{"type":"assistant/message","data":{"turn":2,"step":3,"stream":[{"type":"chunk","time":0,"chunk":{"type":"block-start","index":0,"blockType":"text"}}]}}"""
                  + "\n";

        var error = Assert.Throws<SessionLogFixtureException>(() => DshSessionFixtureImporter.Import(log));

        Assert.Contains("model call 2/3 ended without a finish chunk", error.Message, StringComparison.Ordinal);
        Assert.Contains("replay.override.json sidecar", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_WhenStreamIsEmpty_ShouldNotEmitAnEntry()
    {
        // 空流若产出一条空条目，后续所有调用的索引都会整体偏移一格。
        var log = Header()
                  + """{"type":"assistant/attempt","data":{"turn":1,"step":1,"stream":[]}}""" + "\n"
                  + AssistantMessage();

        var fixture = DshSessionFixtureImporter.Import(log);

        Assert.Single(fixture.Entries);
    }

    [Fact]
    public void Import_WhenCompactionIsMarkedAsLlmCall_ShouldSynthesizeStartEndAndStop()
    {
        var log = Header()
                  + """{"type":"compaction/summary","data":{"llmStreamCall":true,"rawOutput":[{"type":"text","text":"summary"}],"usage":{"inputTokens":3,"outputTokens":2}}}"""
                  + "\n";

        var fixture = DshSessionFixtureImporter.Import(log);

        var entry = Assert.IsType<DshReplayEntry.Chunks>(Assert.Single(fixture.Entries));
        Assert.Equal(
            """[{"type":"block-start","index":0,"blockType":"text"},"""
            + """{"type":"block-end","index":0,"block":{"type":"text","text":"summary"}},"""
            + """{"type":"usage","usage":{"inputTokens":3,"outputTokens":2}},"""
            + """{"type":"finish","reason":{"kind":"stop"}}]""",
            new JsonArray(entry.Stream).ToCompactJson());
    }

    [Fact]
    public void ImportMany_WhenChildWasRecordedEarlier_ShouldOrderByCreatedAt()
    {
        var child = """{"type":"session","version":4,"id":"child","createdAt":10}""" + "\n";
        var parent = """{"type":"session","version":4,"id":"parent","createdAt":20}""" + "\n";

        var fixtures = DshSessionFixtureImporter.ImportMany([parent, child]);

        // 配对靠顺序："第 N 个出现的活会话"绑"第 N 个录制脚本"。排序键必须是录制时间，
        // 不能是调用方随手写的传参顺序——这里故意把 parent 传在前面。
        Assert.Equal(new[] { "child", "parent" }, fixtures.Select(fixture => fixture.RecordedSessionId));

        // Primary 在排序后重新标定给最早的那个：父会话总先发第一次模型调用。
        // 两者冲突时以录制时间为准——时间来自日志，是证据；传参顺序是猜测。
        Assert.True(fixtures[0].Primary);
        Assert.False(fixtures[1].Primary);
    }

    [Fact]
    public void ImportMany_WhenCreatedAtTies_ShouldPutParentFirst()
    {
        var parent = """{"type":"session","version":4,"id":"parent","createdAt":5}""" + "\n";
        var child = """{"type":"session","version":4,"id":"child","createdAt":5}""" + "\n";

        var fixtures = DshSessionFixtureImporter.ImportMany([parent, child]);

        Assert.Equal(new[] { "parent", "child" }, fixtures.Select(fixture => fixture.RecordedSessionId));
    }

    [Fact]
    public void Expand_WhenTextRunIsPacked_ShouldRestoreEveryDeltaBoundary()
    {
        // 丢的是时间，不是边界：三个 delta 必须仍是三个 chunk。
        var stream = JsonValue.Parse(
            """[{"type":"text-chunks","time0":0,"index":2,"dt":[1,2],"texts":["a","b","c"]}]""");

        var chunks = AssistantStreamExpander.Expand(stream);

        Assert.Equal(
            """[{"type":"text-delta","index":2,"text":"a"},"""
            + """{"type":"text-delta","index":2,"text":"b"},"""
            + """{"type":"text-delta","index":2,"text":"c"}]""",
            new JsonArray(chunks).ToCompactJson());
    }

    [Theory]
    [InlineData("""[{"type":"tool-call-chunks","time0":0,"index":0,"dt":[],"id":"call_1","args":["{}"]}]""",
        """[{"type":"tool-call-delta","index":0,"id":"call_1","argumentsDelta":"{}"}]""")]
    [InlineData("""[{"type":"tool-call-chunks","time0":0,"index":0,"dt":[],"id":"call_1","name":"read","args":["{}"]}]""",
        """[{"type":"tool-call-delta","index":0,"id":"call_1","name":"read","argumentsDelta":"{}"}]""")]
    public void Expand_WhenToolCallRunIsPacked_ShouldKeepNamePresenceExactly(string source, string expected)
    {
        // name 的"有无"本身是语义：用 null 补齐会凭空造出一个 "name": "" 的 chunk。
        var chunks = AssistantStreamExpander.Expand(JsonValue.Parse(source));

        Assert.Equal(expected, new JsonArray(chunks).ToCompactJson());
    }

    [Fact]
    public void Expand_WhenDeltaCountDisagreesWithMembers_ShouldRefuseToBuildABrokenTimeline()
    {
        var stream = JsonValue.Parse(
            """[{"type":"text-chunks","time0":0,"index":0,"dt":[1],"texts":["a","b","c"]}]""");

        var error = Assert.Throws<SessionLogFixtureException>(() => AssistantStreamExpander.Expand(stream));

        Assert.Contains("dt must carry one gap per delta after the first", error.Message, StringComparison.Ordinal);
    }

    private static string Header() =>
        """{"type":"session","version":4,"id":"s","createdAt":0}""" + "\n";

    /// <summary>一条以 finish 收尾的最小 Assistant 消息。</summary>
    private static string AssistantMessage() =>
        """{"type":"assistant/message","data":{"turn":1,"step":1,"stream":[{"type":"chunk","time":0,"chunk":{"type":"finish","reason":{"kind":"stop"}}}]}}"""
        + "\n";
}
