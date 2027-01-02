namespace Dsh.Desktop.Host.Tests;

using System.Text.Json;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 聊天侧审批明细（§1217，上游 <c>ui-chat</c> 的 <c>ApprovalCommand</c>）：
/// 按关联的工具调用标识找出**运行中**调用，从其原始参数里取 <c>command</c> 字符串。
/// </summary>
public sealed class DesktopApprovalCommandTests
{
    [Fact]
    public void T3345CommandOfAcceptsOnlyAStringCommandFromValidJson()
    {
        // 上游 commandOf 的边界：缺席、坏 JSON、非对象、非字符串字段都返回 undefined；
        // 只有合法 JSON 对象里的字符串 command 才算数（空串仍是字符串）。
        Assert.Null(DesktopApprovalCommand.CommandOf(null));
        Assert.Null(DesktopApprovalCommand.CommandOf(""));
        Assert.Null(DesktopApprovalCommand.CommandOf("{"));
        Assert.Null(DesktopApprovalCommand.CommandOf("null"));
        Assert.Null(DesktopApprovalCommand.CommandOf("[]"));
        Assert.Null(DesktopApprovalCommand.CommandOf("42"));
        Assert.Null(DesktopApprovalCommand.CommandOf("\"pnpm test\""));
        Assert.Null(DesktopApprovalCommand.CommandOf("{}"));
        Assert.Null(DesktopApprovalCommand.CommandOf("""{"command":42}"""));
        Assert.Null(DesktopApprovalCommand.CommandOf("""{"command":["pnpm test"]}"""));
        Assert.Null(DesktopApprovalCommand.CommandOf("""{"command":{"line":"pnpm test"}}"""));
        Assert.Null(DesktopApprovalCommand.CommandOf("""{"command":null}"""));

        Assert.Equal("pnpm test", DesktopApprovalCommand.CommandOf("""{"command":"pnpm test"}"""));
        Assert.Equal("", DesktopApprovalCommand.CommandOf("""{"command":""}"""));
        Assert.Equal(
            "pnpm test",
            DesktopApprovalCommand.CommandOf("""{"file_path":"a.txt","command":"pnpm test","timeout":3}"""));
    }

    [Fact]
    public void T3346DetailForResolvesTheCommandOfTheRunningCorrelatedCall()
    {
        var events = new DesktopTurnEvent[]
        {
            new DesktopTurnEvent.UserText("跑一下测试"),
            new DesktopTurnEvent.ToolCall("bash", """{"command":"wrong"}""", "other-1"),
            new DesktopTurnEvent.ToolCall("read", """{"file_path":"a.txt"}""", "call-read"),
            new DesktopTurnEvent.ToolCall("bash", """{"command":"pnpm test"}""", "call-1"),
        };

        // 只认 callId 对上的那支：两支运行中的调用各给各的命令，绝不串台。
        Assert.Equal("pnpm test", DesktopApprovalCommand.DetailFor(events, "call-1"));
        Assert.Equal("wrong", DesktopApprovalCommand.DetailFor(events, "other-1"));
        Assert.Null(DesktopApprovalCommand.DetailFor(events, "call-read"));
        Assert.Null(DesktopApprovalCommand.DetailFor(events, "missing"));
        Assert.Null(DesktopApprovalCommand.DetailFor(events, null));
        Assert.Null(DesktopApprovalCommand.DetailFor(events, ""));
    }

    [Fact]
    public void T3347SettledOrUncorrelatedCallsYieldNoDetail()
    {
        // 结果到场 = 上游节点根变成 tool-result（不再 phase start）⇒ 明细撤下。
        var settled = new DesktopTurnEvent[]
        {
            new DesktopTurnEvent.ToolCall("bash", """{"command":"pnpm test"}""", "call-1"),
            new DesktopTurnEvent.ToolResult("bash", null, "call-1"),
        };
        Assert.Null(DesktopApprovalCommand.DetailFor(settled, "call-1"));

        // 没有票据身份的工具调用（缺席/空 id）对不上任何 callId；参数里没有命令同样无明细。
        var uncorrelated = new DesktopTurnEvent[]
        {
            new DesktopTurnEvent.ToolCall("bash", """{"command":"pnpm test"}"""),
            new DesktopTurnEvent.ToolCall("bash", """{"command":"pnpm test"}""", ""),
            new DesktopTurnEvent.ToolCall("read", """{"file_path":"a.txt"}""", "call-2"),
            new DesktopTurnEvent.ToolCall("bash", "{", "call-3"),
        };
        Assert.Null(DesktopApprovalCommand.DetailFor(uncorrelated, "call-1"));
        Assert.Null(DesktopApprovalCommand.DetailFor(uncorrelated, "call-2"));
        Assert.Null(DesktopApprovalCommand.DetailFor(uncorrelated, "call-3"));

        // 同一身份再次派发：后一次调用是当前的运行中节点（前一次已被结果结算）。
        var redispatch = new DesktopTurnEvent[]
        {
            new DesktopTurnEvent.ToolCall("bash", """{"command":"first"}""", "call-1"),
            new DesktopTurnEvent.ToolResult("bash", null, "call-1"),
            new DesktopTurnEvent.ToolCall("bash", """{"command":"second"}""", "call-1"),
        };
        Assert.Equal("second", DesktopApprovalCommand.DetailFor(redispatch, "call-1"));
    }

    [Fact]
    public async Task T3350DesktopSessionDetailFollowsTheLiveChatSnapshot()
    {
        using var fixture = FileSystemFixture.Create("dsh-approval-detail-live");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "a.txt"), "hello\n");
        var arguments = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["file_path"] = "a.txt",
            ["command"] = "pnpm test",
        });
        var adapter = new DesktopTurnRunnerTests.TwoTurnAdapter([
            DesktopTurnRunnerTests.ToolCallScript("call-1", "read", arguments),
            _ => DesktopTurnRunnerTests.Yield(
                new Dsh.Ai.BlockStartChunk(0, "text"),
                new Dsh.Ai.TextDeltaChunk(0, "done"),
                new Dsh.Ai.BlockEndChunk(0, new Dsh.Ai.TextBlock("done")),
                new Dsh.Ai.FinishChunk(Dsh.Ai.StopFinish.Instance)),
        ]);
        var boot = await DesktopHost.StartAsync(
            fixture.Root,
            fixture.PathOf("config.json"),
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] });
        var session = new DesktopSession(boot, "mock", "mock");
        var details = Assert.IsAssignableFrom<IDesktopApprovalDetails>(session);

        string? detailWhileRunning = null;
        using var subscription = session.Subscribe(envelope =>
        {
            if (envelope.Event is DesktopTurnEvent.ToolCall call && detailWhileRunning is null)
            {
                // 调用已发进会话流、回执未到：会话就是聊天侧明细的所有者，实时快照里能解析出命令。
                detailWhileRunning = details.DetailFor(call.CallId ?? string.Empty);
            }
        });

        await session.SendAsync("读一下 a.txt");
        Assert.Equal("pnpm test", detailWhileRunning);
        // 回合结束后回执已落进快照：同一 callId 不再运行中，明细撤下。
        Assert.Null(details.DetailFor("call-1"));
        await session.CloseAsync();
    }
}
