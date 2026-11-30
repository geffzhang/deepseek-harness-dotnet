namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Sdk.Protocol;
using Dsh.Session;

/// <summary>
/// <c>session/prompt</c> 的**投递**判据（§609）：纯文本真的被投进代理。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组补的是一件从来没有被测过的事：消息到底有没有送到。</b>
/// 在此之前 <c>session/prompt</c> 的所有判据都只在"准入"那一侧——图片解码、
/// 错误码、闸门方向——而**准入通过之后一律 <c>NotSupportedException</c>**。
/// 于是"投递"这件事没有任何判据守着。
/// </para>
/// </remarks>
public sealed class SdkPromptDeliveryTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Prompt(params JsonNode?[] blocks)
    {
        var array = new JsonArray();
        foreach (var block in blocks) array.Add(block);
        return new JsonObject { ["sessionId"] = "s", ["contentBlocks"] = array };
    }

    private static JsonObject TextBlock(string text) =>
        new() { ["type"] = "text", ["text"] = text };

    private static void Wire(Pair pair, SdkInitializeHandler handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    /// <summary>一台已握手、目录在场、装了一个可观察代理的世界。</summary>
    private static async Task<(Pair Pair, SdkSessionDirectoryStub Sessions)> ReadyAsync()
    {
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub("r") { Present = true };
        var handler = new SdkInitializeHandler(
            new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        return (pair, sessions);
    }

    [Fact]
    public async Task APlainTextPromptIsActuallyDelivered()
    {
        // ⚠️ 本片的核心：消息必须真的进了那个代理的队列。
        var (pair, sessions) = await ReadyAsync();

        var result = (await pair.B.RequestAsync("session/prompt", Prompt(TextBlock("hello"))))
            ?.ToJsonString();

        var agent = Assert.IsType<SilentAgent>(sessions.Agent);
        var delivered = Assert.Single(agent.Followed);
        Assert.Equal("hello", Assert.IsType<TextBlock>(Assert.Single(delivered.Content)).Text);

        // 返回的 id 必须与投出去的那条消息同一个。
        Assert.Equal("{\"messageId\":\"" + delivered.Id.Value + "\"}", result);
        pair.Close();
    }

    [Fact]
    public async Task MultipleTextBlocksKeepTheirOrder()
    {
        // ⚠️ 顺序是内容的一部分：把两段话调换会让意思变，而"块数对"看不出来。
        var (pair, sessions) = await ReadyAsync();

        await pair.B.RequestAsync("session/prompt", Prompt(TextBlock("first"), TextBlock("second")));

        var agent = Assert.IsType<SilentAgent>(sessions.Agent);
        var delivered = Assert.Single(agent.Followed);
        Assert.Equal(
            ["first", "second"],
            delivered.Content.Select(b => Assert.IsType<TextBlock>(b).Text));
        pair.Close();
    }

    [Fact]
    public async Task TwoPromptsCarryDistinctMessageIds()
    {
        // ⚠️ 同一个会话连投两条：两条消息各有自己的 id。
        var (pair, sessions) = await ReadyAsync();

        var first = (await pair.B.RequestAsync("session/prompt", Prompt(TextBlock("a"))))?.ToJsonString();
        var second = (await pair.B.RequestAsync("session/prompt", Prompt(TextBlock("b"))))?.ToJsonString();

        Assert.NotEqual(first, second);
        var agent = Assert.IsType<SilentAgent>(sessions.Agent);
        Assert.Equal(2, agent.Followed.Count);
        Assert.NotEqual(agent.Followed[0].Id.Value, agent.Followed[1].Id.Value);
        pair.Close();
    }

    [Fact]
    public async Task AnEmptyBlockListIsStillDelivered()
    {
        // ⚠️ "用户发了个空"是一次真实的回合，不是"没有内容"——
        //    丢掉它会让历史里少一个回合，而那看起来只是"对话跳了一下"。
        var (pair, sessions) = await ReadyAsync();

        var result = (await pair.B.RequestAsync("session/prompt", Prompt()))?.ToJsonString();

        Assert.Contains("messageId", result ?? "", StringComparison.Ordinal);
        var agent = Assert.IsType<SilentAgent>(sessions.Agent);
        Assert.Empty(Assert.Single(agent.Followed).Content);
        pair.Close();
    }

    [Fact]
    public async Task AnUnknownSessionIsRejectedBeforeDelivery()
    {
        // ⚠️ 不在目录里的 id 不能投递——`Find` 拿不到代理。
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub("gone") { Present = true };
        Wire(pair, new SdkInitializeHandler(
            new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader()));
        await pair.B.RequestAsync("initialize", Baseline());

        await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/prompt", new JsonObject
            {
                ["sessionId"] = "gone",
                ["contentBlocks"] = new JsonArray(),
            }));
        pair.Close();
    }

    [Fact]
    public async Task ADurableFileBlockIsActuallyDelivered()
    {
        var (pair, sessions) = await ReadyAsync();

        var result = (await pair.B.RequestAsync("session/prompt", Prompt(
            new JsonObject
            {
                ["type"] = "file",
                ["attachment"] = new JsonObject
                {
                    ["attachmentId"] = "f-1",
                    ["name"] = "report.bin",
                    ["bytes"] = 7,
                },
            })))?.ToJsonString();

        var agent = Assert.IsType<SilentAgent>(sessions.Agent);
        var delivered = Assert.Single(agent.Followed);
        var file = Assert.IsType<FileBlock>(Assert.Single(delivered.Content));
        Assert.Equal("f-1", file.Attachment.AttachmentId.Value);
        Assert.Equal("report.bin", file.Attachment.Name);
        Assert.Equal(7, file.Attachment.Bytes);
        Assert.Equal("{\"messageId\":\"" + delivered.Id.Value + "\"}", result);
        pair.Close();
    }

    [Fact]
    public async Task AnUnknownBlockTypeIsRejectedByName()
    {
        // ⚠️ 收不了的类型要明说。悄悄丢掉会让模型少一段上下文，
        //    而那看起来只是"模型变笨了"。
        var (pair, _) = await ReadyAsync();

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/prompt", Prompt(
                new JsonObject { ["type"] = "reasoning", ["text"] = "hidden" })));

        Assert.Contains("reasoning", failure.Message, StringComparison.Ordinal);
        pair.Close();
    }

    [Fact]
    public async Task TheHandlerIsConsultedExactlyTwiceForADelivery()
    {
        // ⚠️ 【§612】**三次**：两次在场检查（入口 + 准入之后）各一次，
        //    第三是投递时取代理的 `Find`。
        //    §609 时 `Find` 不记 `Calls`（那时没有调用方直接用它）；
        //    `session/wait` 出现之后统一成"查一次记一次"——判的是**查了几次**，
        //    不是"用哪种方法查"。
        var (pair, sessions) = await ReadyAsync();
        sessions.Calls.Clear();

        await pair.B.RequestAsync("session/prompt", Prompt(TextBlock("x")));

        Assert.Equal(["s", "s", "s"], sessions.Calls);
        pair.Close();
    }
}
