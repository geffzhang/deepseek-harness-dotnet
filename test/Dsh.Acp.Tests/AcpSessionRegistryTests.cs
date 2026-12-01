namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// 最小会话注册表的对外可见行为（上游 <c>bridge.spec.ts:76/98/104/128</c>）。
/// </summary>
public sealed class AcpSessionRegistryTests
{
    [Fact]
    public void T216ClosingOneSessionDoesNotAffectItsNeighbor()
    {
        var registry = new AcpSessionRegistry();
        var first = registry.Create(Path.Combine(Path.GetTempPath(), "a"));
        var second = registry.Create(Path.Combine(Path.GetTempPath(), "b"));

        Assert.True(registry.Close(first));
        Assert.False(registry.Close(first));
        Assert.False(registry.Contains(first));
        Assert.True(registry.IsPersisted(first));
        Assert.True(registry.Contains(second));
        Assert.False(registry.IsPersisted(second));

        var listed = registry.List().Page;
        Assert.Equal([first], listed.Select(entry => entry.SessionId));
    }

    [Fact]
    public void T217ListOrdersByCreatedAtDescending()
    {
        var registry = new AcpSessionRegistry();
        var first = registry.Create(Path.Combine(Path.GetTempPath(), "first"));
        var second = registry.Create(Path.Combine(Path.GetTempPath(), "second"));
        registry.Close(first);
        registry.Close(second);

        var listed = registry.List().Page;

        Assert.Equal([second, first], listed.Select(entry => entry.SessionId));
    }

    [Fact]
    public void T218ARelativeWorkspaceIsRejected()
    {
        var registry = new AcpSessionRegistry();

        Assert.Throws<ArgumentException>(() => registry.Create("relative"));
        Assert.Throws<ArgumentException>(() => registry.List(cwd: "relative"));
    }

    [Fact]
    public void T219AnInvalidCursorIsRejected()
    {
        var registry = new AcpSessionRegistry();

        Assert.Throws<FormatException>(() => registry.List(cursor: "not-a-cursor"));
    }

    [Fact]
    public async Task T220AuthenticationIsARequiredNoOp()
    {
        var table = new AcpHandlerTable();
        table.OnRequest("authenticate", AcpSimpleHandlers.Authenticate);
        var output = new RecordingOutput();
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","id":"a1","method":"authenticate","params":{"methodId":"unused"}}
            """);

        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal("a1", response["id"]!.GetValue<string>());
        Assert.Empty(response["result"]!.AsObject());
    }

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        public List<string> Frames { get; } = [];

        public void Write(string chunk, Action<Exception?>? callback = null) => Frames.Add(chunk);
    }
}
