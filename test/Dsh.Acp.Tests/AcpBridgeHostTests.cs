namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// 整桥装配后的线上行为（上游 <c>index.ts:383-394</c> 的注册顺序）。
/// </summary>
public sealed class AcpBridgeHostTests
{
    private sealed class FakeInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data;
        public event Action<Exception>? Error;
        public event Action? End;

        public void Feed(string line) => Data?.Invoke(Encoding.UTF8.GetBytes(line + "\n"));

        public void Fail(Exception error) => Error?.Invoke(error);

        public void Finish() => End?.Invoke();
    }

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        public List<string> Frames { get; } = [];

        public void Write(string chunk, Action<Exception?>? callback = null) => Frames.Add(chunk);
    }

    private static (AcpBridgeHost Host, RecordingOutput Output, FakeInput Input) Make() =>
        Make(imagePromptEnabled: false);

    private static (AcpBridgeHost Host, RecordingOutput Output, FakeInput Input) Make(bool imagePromptEnabled)
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var host = new AcpBridgeHost(input, output, imagePromptEnabled);
        return (host, output, input);
    }

    [Fact]
    public async Task T233AnAssembledBridgeHandlesInitializeAndAuthenticate()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"i1","method":"initialize","params":{"protocolVersion":0}}
            """);
        input.Feed("""
            {"jsonrpc":"2.0","id":"a1","method":"authenticate","params":{"methodId":"unused"}}
            """);
        await host.DrainAsync();

        Assert.Equal(2, output.Frames.Count);
        Assert.Equal(1, JsonNode.Parse(output.Frames[0])!["result"]!["protocolVersion"]!.GetValue<int>());
        Assert.Empty(JsonNode.Parse(output.Frames[1])!["result"]!.AsObject());
    }

    [Fact]
    public async Task T234AnAssembledBridgeRunsNewListCloseFlow()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"n1","method":"session/new","params":{"cwd":"/tmp","mcpServers":[]}}
            """);
        await host.DrainAsync();
        var created = JsonNode.Parse(output.Frames[^1])!.AsObject();
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        Assert.True(host.Sessions.Contains(sessionId));

        input.Feed("""
            {"jsonrpc":"2.0","id":"c1","method":"session/close","params":{"sessionId":"PLACEHOLDER"}}
            """.Replace("PLACEHOLDER", sessionId));
        await host.DrainAsync();
        Assert.False(host.Sessions.Contains(sessionId));
    }

    [Fact]
    public async Task T235AnAssembledBridgeRejectsUnknownSessionPromptAndIgnoresUnknownCancel()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"p1","method":"session/prompt","params":{"sessionId":"gone","prompt":[{"type":"text","text":"hi"}]}}
            """);
        await host.DrainAsync();
        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());

        input.Feed("""
            {"jsonrpc":"2.0","method":"session/cancel","params":{"sessionId":"gone"}}
            """);
        await host.DrainAsync();
        Assert.Single(output.Frames);
    }

    [Fact]
    public async Task T236AnAssembledBridgeAnswersUnknownMethods()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"u1","method":"session/fork","params":{}}
            """);
        await host.DrainAsync();

        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal(-32601, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("u1", response["id"]!.GetValue<string>());
    }
}
