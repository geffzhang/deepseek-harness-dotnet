namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// ACP 入站帧分派（上游 <c>jsonrpc.ts</c> 的 request/notification 分流）。
/// </summary>
public sealed class AcpJsonRpcDispatcherTests
{
    [Fact]
    public async Task T247ANonObjectLineIsInvalidRequest()
    {
        var output = new RecordingOutput();
        var dispatcher = new AcpJsonRpcDispatcher(new AcpHandlerTable(), output);

        await dispatcher.HandleLineAsync("42");

        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal(-32600, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["id"]);
    }

    [Fact]
    public async Task T248MalformedCallShapedFramesAreInvalidRequest()
    {
        var output = new RecordingOutput();
        var dispatcher = new AcpJsonRpcDispatcher(new AcpHandlerTable(), output);
        string[] malformed =
        [
            "{}",
            """{"jsonrpc":"1.0","id":1,"method":"initialize","params":{}}""",
            """{"jsonrpc":"2.0","id":{},"method":"initialize","params":{}}""",
            """{"jsonrpc":"2.0","id":1,"method":42,"params":{}}""",
        ];

        foreach (var line in malformed) await dispatcher.HandleLineAsync(line);

        Assert.Equal(malformed.Length, output.Frames.Count);
        foreach (var frame in output.Frames)
        {
            var response = JsonNode.Parse(frame)!.AsObject();
            Assert.Equal(-32600, response["error"]!["code"]!.GetValue<int>());
            Assert.Null(response["id"]);
        }
    }

    [Fact]
    public async Task T249AResponseShapedFrameIsNotTreatedAsACall()
    {
        var output = new RecordingOutput();
        var dispatcher = new AcpJsonRpcDispatcher(new AcpHandlerTable(), output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":"resp","result":{}}
            """);

        Assert.Empty(output.Frames);
    }

    [Fact]
    public async Task T250AConnectionStaysOpenAfterAnInvalidRequest()
    {
        var output = new RecordingOutput();
        var table = new AcpHandlerTable();
        table.OnRequest("initialize", (_, _) =>
            Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true }));
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await dispatcher.HandleLineAsync("{}");
        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":"after","method":"initialize","params":{}}
            """);

        Assert.Equal(2, output.Frames.Count);
        var response = JsonNode.Parse(output.Frames[1])!.AsObject();
        Assert.Equal("after", response["id"]!.GetValue<string>());
    }

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        public List<string> Frames { get; } = [];

        public void Write(string chunk, Action<Exception?>? callback = null) => Frames.Add(chunk);
    }

    [Fact]
    public async Task T208ARequestWritesOneResponseWithTheSameId()
    {
        var output = new RecordingOutput();
        var table = new AcpHandlerTable();
        table.OnRequest("initialize", (_, _) =>
            Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true }));
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":"r1","method":"initialize","params":{}}
            """);

        var frame = Assert.Single(output.Frames);
        var response = JsonNode.Parse(frame)!.AsObject();
        Assert.Equal("2.0", response["jsonrpc"]!.GetValue<string>());
        Assert.Equal("r1", response["id"]!.GetValue<string>());
        Assert.True(response["result"]!["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task T209ANotificationRunsTheHandlerAndWritesNoFrame()
    {
        var output = new RecordingOutput();
        var table = new AcpHandlerTable();
        var observed = 0;
        table.OnNotification("session/cancel", _ => observed++);
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","method":"session/cancel","params":{"reason":"user"}}
            """);

        Assert.Equal(1, observed);
        Assert.Empty(output.Frames);
    }

    [Fact]
    public async Task T210AProtocolFailureBecomesAnErrorFrameWithoutResult()
    {
        var output = new RecordingOutput();
        var table = new AcpHandlerTable();
        table.OnRequest("session/prompt", (_, _) =>
            Task.FromException<JsonNode?>(AcpProtocolError.InvalidParams("bad prompt")));
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":7,"method":"session/prompt","params":{}}
            """);

        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal(7, response["id"]!.GetValue<int>());
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("bad prompt", response["error"]!["message"]!.GetValue<string>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public async Task T245AResponseFrameIsOneNewlineTerminatedLine()
    {
        var output = new RecordingOutput();
        var table = new AcpHandlerTable();
        table.OnRequest("initialize", (_, _) => Task.FromResult<JsonNode?>(new JsonObject()));
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":"line","method":"initialize","params":{}}
            """);

        var frame = Assert.Single(output.Frames);
        Assert.EndsWith("\n", frame, StringComparison.Ordinal);
        Assert.Equal(1, frame.Count(value => value == '\n'));
    }

    [Fact]
    public async Task T246NonAsciiDetailIsNotEscapedOnTheWire()
    {
        var output = new RecordingOutput();
        var table = new AcpHandlerTable();
        table.OnRequest("initialize", (_, _) => Task.FromException<JsonNode?>(
            AcpProtocolError.InvalidParams("cwd 必须是绝对路径")));
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":"utf8","method":"initialize","params":{}}
            """);

        var frame = Assert.Single(output.Frames);
        Assert.Contains("cwd 必须是绝对路径", frame);
        Assert.DoesNotContain("\\u", frame, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T211AnUnknownRequestGetsMethodNotFoundWithItsId()
    {
        var output = new RecordingOutput();
        var dispatcher = new AcpJsonRpcDispatcher(new AcpHandlerTable(), output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":"u1","method":"session/fork","params":{}}
            """);

        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal("u1", response["id"]!.GetValue<string>());
        Assert.Equal(-32601, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("method not found: session/fork", response["error"]!["message"]!.GetValue<string>());
    }
}
