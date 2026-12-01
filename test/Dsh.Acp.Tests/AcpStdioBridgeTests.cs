namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// NDJSON 输入流的增量解码与逐行分派（上游 <c>jsonrpc.ts</c> 的 StringDecoder）。
/// </summary>
public sealed class AcpStdioBridgeTests
{
    private sealed class FakeInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data;
        public event Action<Exception>? Error;
        public event Action? End;

        public void Emit(byte[] bytes) => Data?.Invoke(bytes);

        public void Fail(Exception error) => Error?.Invoke(error);

        public void Finish() => End?.Invoke();
    }

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        public List<string> Frames { get; } = [];

        public void Write(string chunk, Action<Exception?>? callback = null) => Frames.Add(chunk);
    }

    private static (AcpStdioBridge Bridge, RecordingOutput Output, FakeInput Input) MakeBridge()
    {
        var table = new AcpHandlerTable();
        table.OnRequest("initialize", (parameters, _) =>
            Task.FromResult<JsonNode?>(new JsonObject { ["text"] = parameters["text"]?.DeepClone() }));
        var output = new RecordingOutput();
        var dispatcher = new AcpJsonRpcDispatcher(table, output);
        var input = new FakeInput();
        var bridge = new AcpStdioBridge(input, dispatcher);
        bridge.Start();
        return (bridge, output, input);
    }

    [Fact]
    public async Task T212AMultibyteCharacterSplitAcrossChunksIsDecodedOnce()
    {
        var (bridge, output, input) = MakeBridge();
        var bytes = Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"id\":\"m1\",\"method\":\"initialize\",\"params\":{\"text\":\"汉\"}}\n");
        var split = Array.FindIndex(bytes, value => value >= 0x80) + 1;

        input.Emit(bytes[..split]);
        await bridge.DrainAsync();
        Assert.Empty(output.Frames);

        input.Emit(bytes[split..]);
        await bridge.DrainAsync();
        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal("汉", response["result"]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task T213TwoLinesInOneChunkDispatchIndependently()
    {
        var (bridge, output, input) = MakeBridge();

        input.Emit(Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"text\":\"a\"}}\n"
            + "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"initialize\",\"params\":{\"text\":\"b\"}}\n"));
        await bridge.DrainAsync();

        Assert.Equal(2, output.Frames.Count);
        Assert.Equal(1, JsonNode.Parse(output.Frames[0])!["id"]!.GetValue<int>());
        Assert.Equal(2, JsonNode.Parse(output.Frames[1])!["id"]!.GetValue<int>());
    }

    [Fact]
    public async Task T214ABadLineDoesNotPoisonTheNextOne()
    {
        var (bridge, output, input) = MakeBridge();

        input.Emit(Encoding.UTF8.GetBytes(
            "not json\n"
            + "{\"jsonrpc\":\"2.0\",\"id\":\"ok\",\"method\":\"initialize\",\"params\":{\"text\":\"after\"}}\n"));
        await bridge.DrainAsync();

        Assert.Equal(2, output.Frames.Count);
        var rejection = JsonNode.Parse(output.Frames[0])!.AsObject();
        Assert.Equal(-32600, rejection["error"]!["code"]!.GetValue<int>());
        var response = JsonNode.Parse(output.Frames[1])!.AsObject();
        Assert.Equal("ok", response["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task T215EndFlushesATrailingLineWithoutNewline()
    {
        var (bridge, output, input) = MakeBridge();

        input.Emit(Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"id\":\"tail\",\"method\":\"initialize\",\"params\":{\"text\":\"last\"}}"));
        input.Finish();
        await bridge.DrainAsync();

        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal("tail", response["id"]!.GetValue<string>());
    }
}
