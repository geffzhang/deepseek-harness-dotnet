namespace Dsh.Llm.Replay.Tests;

using Dsh.Ai;
using Dsh.Llm.Replay;
using Dsh.Session.Json;

/// <summary>
/// <c>{{session:N}}</c> 令牌替换的判据（§626）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它解决多会话场景里的 id 传递：</b>父会话的工具调用参数里可能写着"子代理的会话 id"
/// （那个 id 录制时是真的、重放时是假的）。令牌让脚本写成
/// <c>started subagent {{session:2}}</c>，重放时换成这一轮真实绑定出来的那个 id。
/// </para>
/// <para>
/// <b>这组判据的重心在三处：</b>①序号**1 基**、数组 0 基；②<code>0</code> 与前导零
/// **不被替换**；③未绑定时**必须抛**。
/// </para>
/// </remarks>
public sealed class ReplaySessionTokensTests
{
    private static ReplayEntry.ChunksEntry Chunks(params StreamChunk[] chunks) => new(chunks);

    private static string TextOf(ReplayEntry entry) =>
        Assert.IsType<TextDeltaChunk>(
            Assert.IsType<ReplayEntry.ChunksEntry>(entry).Chunks[0]).Text;

    [Fact]
    public void OrdinalOneMapsToTheFirstBoundSession()
    {
        // ⚠️ **本片最要紧的一条。** 脚本作者看到的是"第 1 个会话"，而数组是 0 基。
        //    把这两者搞混会让第一个会话永远取不到。
        var entry = Chunks(new TextDeltaChunk(0, "{{session:1}}"));

        var result = ReplaySessionTokens.Materialize(entry, ["live-a", "live-b"]);

        Assert.Equal("live-a", TextOf(result));
    }

    [Fact]
    public void OrdinalTwoMapsToTheSecondBoundSession()
    {
        var entry = Chunks(new TextDeltaChunk(0, "started subagent {{session:2}}"));

        var result = ReplaySessionTokens.Materialize(entry, ["live-a", "live-b"]);

        Assert.Equal("started subagent live-b", TextOf(result));
    }

    [Fact]
    public void OrdinalZeroIsNotAToken()
    {
        // ⚠️ 上游正则是 `[1-9]\d*` —— `{{session:0}}` 不匹配。
        //    0 基序号是脚本作者最可能写错的东西，让它**原样留着**（进而在日志里可见）
        //    比悄悄替换成别的会话安全得多。
        var entry = Chunks(new TextDeltaChunk(0, "{{session:0}}"));

        var result = ReplaySessionTokens.Materialize(entry, ["live-a"]);

        Assert.Equal("{{session:0}}", TextOf(result));
    }

    [Fact]
    public void ALeadingZeroIsNotAToken()
    {
        var entry = Chunks(new TextDeltaChunk(0, "{{session:01}}"));

        var result = ReplaySessionTokens.Materialize(entry, ["live-a"]);

        Assert.Equal("{{session:01}}", TextOf(result));
    }

    [Fact]
    public void AnUnboundOrdinalThrowsInsteadOfLeaking()
    {
        // ⚠️ 静默跳过会让字面量 `{{session:2}}` 进到模型内容里——
        //    而那看起来像一条正常消息，错误会推迟到很久以后。
        var entry = Chunks(new TextDeltaChunk(0, "{{session:2}}"));

        var error = Assert.Throws<InvalidOperationException>(
            () => ReplaySessionTokens.Materialize(entry, ["only-one"]));

        Assert.Contains("before that recorded session bound", error.Message, StringComparison.Ordinal);
        Assert.Contains("{{session:2}}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnIndexBeyondTheListAlsoThrows()
    {
        var entry = Chunks(new TextDeltaChunk(0, "{{session:9}}"));

        Assert.Throws<InvalidOperationException>(
            () => ReplaySessionTokens.Materialize(entry, ["a", "b"]));
    }

    [Fact]
    public void SeveralTokensInOneStringAllResolve()
    {
        var entry = Chunks(new TextDeltaChunk(0, "{{session:1}}/{{session:2}}"));

        var result = ReplaySessionTokens.Materialize(entry, ["a", "b"]);

        Assert.Equal("a/b", TextOf(result));
    }

    [Fact]
    public void TailTextAroundATokenIsKept()
    {
        var entry = Chunks(new TextDeltaChunk(0, "id={{session:1}}!"));

        Assert.Equal("id=a!", TextOf(ReplaySessionTokens.Materialize(entry, ["a"])));
    }

    [Fact]
    public void ToolArgumentsAndNameAreBothReplaced()
    {
        var entry = Chunks(new ToolCallDeltaChunk(
            0, new Dsh.Ai.ToolCallId("c"), "run-{{session:1}}", "{\"id\":\"{{session:2}}\"}"));

        var result = ReplaySessionTokens.Materialize(entry, ["a", "b"]);

        var tool = Assert.IsType<ToolCallDeltaChunk>(
            Assert.IsType<ReplayEntry.ChunksEntry>(result).Chunks[0]);
        Assert.Equal("run-a", tool.Name);
        Assert.Equal("{\"id\":\"b\"}", tool.ArgumentsDelta);
    }

    [Fact]
    public void ReasoningTextIsReplaced()
    {
        var entry = Chunks(new ReasoningDeltaChunk(0, "think {{session:1}}"));

        var result = ReplaySessionTokens.Materialize(entry, ["a"]);

        Assert.Equal("think a", Assert.IsType<ReasoningDeltaChunk>(
            Assert.IsType<ReplayEntry.ChunksEntry>(result).Chunks[0]).Text);
    }

    [Fact]
    public void ABlockInsideBlockEndIsReplaced()
    {
        // ⚠️ `BlockEndChunk` 里装着一个完整的 `ContentBlock` —— 漏掉它会让
        //    "块已经结束了"那条消息带着原始令牌进日志。
        var entry = Chunks(new BlockEndChunk(0, new TextBlock("done {{session:1}}")));

        var result = ReplaySessionTokens.Materialize(entry, ["a"]);

        var block = Assert.IsType<TextBlock>(
            Assert.IsType<BlockEndChunk>(
                Assert.IsType<ReplayEntry.ChunksEntry>(result).Chunks[0]).Block);
        Assert.Equal("done a", block.Text);
    }

    [Fact]
    public void AThrowEntrysChunksAreAlsoReplaced()
    {
        // 抛错前吐出的那些 chunk 同样是脚本内容，令牌一视同仁。
        var entry = new ReplayEntry.ThrowEntry(
            [new TextDeltaChunk(0, "before {{session:1}}")], "boom", "E");

        var result = Assert.IsType<ReplayEntry.ThrowEntry>(
            ReplaySessionTokens.Materialize(entry, ["a"]));

        Assert.Equal("before a", Assert.IsType<TextDeltaChunk>(result.Chunks[0]).Text);
        Assert.Equal("boom", result.Message);
    }

    [Fact]
    public void AHangEntryPassesThroughUntouched()
    {
        var entry = new ReplayEntry.HangEntry("/tmp/r");

        Assert.Same(entry, ReplaySessionTokens.Materialize(entry, ["a"]));
    }

    [Fact]
    public void EntriesWithoutTokensPassThrough()
    {
        var entry = Chunks(new TextDeltaChunk(0, "plain"));

        Assert.Equal("plain", TextOf(ReplaySessionTokens.Materialize(entry, [])));
    }

    [Fact]
    public void ContainsTokenSeesEveryCarrier()
    {
        Assert.True(ReplaySessionTokens.ContainsToken(Chunks(new TextDeltaChunk(0, "{{session:1}}"))));
        Assert.True(ReplaySessionTokens.ContainsToken(Chunks(new ReasoningDeltaChunk(0, "{{session:1}}"))));
        Assert.True(ReplaySessionTokens.ContainsToken(
            Chunks(new ToolCallDeltaChunk(0, new Dsh.Ai.ToolCallId("c"), null, "{{session:1}}"))));
        Assert.True(ReplaySessionTokens.ContainsToken(
            Chunks(new BlockEndChunk(0, new TextBlock("{{session:1}}")))));
        Assert.False(ReplaySessionTokens.ContainsToken(new ReplayEntry.HangEntry()));
        Assert.False(ReplaySessionTokens.ContainsToken(Chunks(new TextDeltaChunk(0, "plain"))));
    }

    [Fact]
    public void AUsageChunkNeedsNoReplacement()
    {
        // ⚠️ `UsageChunk` 与 `FinishChunk` 不带字符串，走"原样返回"那支。
        var usage = new UsageChunk(new TokenUsage(1, 2));
        var entry = Chunks(usage);

        Assert.Same(usage, Assert.IsType<ReplayEntry.ChunksEntry>(
            ReplaySessionTokens.Materialize(entry, [])).Chunks[0]);
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ReplaySessionTokens.ContainsToken(null!));
        Assert.Throws<ArgumentNullException>(() => ReplaySessionTokens.Materialize(null!, []));
        Assert.Throws<ArgumentNullException>(
            () => ReplaySessionTokens.Materialize(Chunks(new TextDeltaChunk(0, "x")), null!));
        Assert.Throws<ArgumentNullException>(() => ReplaySessionTokens.Replace(null!, []));
    }
}
