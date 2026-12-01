namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// 四格简单 handler 经 JSON-RPC 的可观察行为（上游 <c>bridge.spec.ts:76/98/104/128</c>）。
/// </summary>
public sealed class AcpBridgeHandlersTests
{
    [Fact]
    public async Task T225APromptForAClosedSessionIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "closed" }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"unknown session: {sessionId}", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T226APromptWithoutABlockArrayIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt",
            new JsonObject { ["sessionId"] = sessionId, ["prompt"] = "hello" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session/prompt requires a prompt array", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T227AnAdmittedPromptFailsLoudInsteadOfFakingAStopReason()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public async Task T228CancelForAnUnknownSessionIsANoOpNotification()
    {
        var (dispatcher, output, _) = Make();

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","method":"session/cancel","params":{"sessionId":"missing"}}
            """);

        Assert.Empty(output.Frames);
    }

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        public List<string> Frames { get; } = [];

        public void Write(string chunk, Action<Exception?>? callback = null) => Frames.Add(chunk);
    }

    private static (AcpJsonRpcDispatcher Dispatcher, RecordingOutput Output, AcpSessionRegistry Registry) Make()
    {
        var registry = new AcpSessionRegistry();
        var table = new AcpHandlerTable();
        AcpBridgeHandlers.Register(table, registry);
        var output = new RecordingOutput();
        return (new AcpJsonRpcDispatcher(table, output), output, registry);
    }

    private static async Task<JsonObject> SendAsync(
        AcpJsonRpcDispatcher dispatcher,
        RecordingOutput output,
        string method,
        JsonObject parameters)
    {
        var id = "r" + (output.Frames.Count + 1);
        await dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString());
        return JsonNode.Parse(output.Frames[^1])!.AsObject();
    }

    [Fact]
    public async Task T221SessionNewReturnsAnIdForAnAbsoluteWorkspace()
    {
        var (dispatcher, output, registry) = Make();

        var response = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var sessionId = response["result"]!["sessionId"]!.GetValue<string>();
        Assert.True(registry.Contains(sessionId));
    }

    [Fact]
    public async Task T222ListAndCloseFlowThroughTheWire()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var listed = await SendAsync(dispatcher, output, "session/list", new JsonObject());
        Assert.Empty(listed["result"]!["sessions"]!.AsArray());
        Assert.Null(listed["result"]!["nextCursor"]);
    }

    [Fact]
    public async Task T223ARelativeWorkspaceIsInvalidParamsOnTheWire()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = "relative", ["mcpServers"] = new JsonArray() });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task T224ClosingAnUnknownSessionIsStillAnEmptySuccess()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "session/close",
            new JsonObject { ["sessionId"] = "missing" });

        Assert.Empty(response["result"]!.AsObject());
        Assert.Null(response["error"]);
    }
}
