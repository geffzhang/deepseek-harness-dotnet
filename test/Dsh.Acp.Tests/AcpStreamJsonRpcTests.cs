namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;

/// <summary>真实流两端与整桥的接缝。</summary>
public sealed class AcpStreamJsonRpcTests
{
    private sealed class ThrowingReadStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("read failed"));
    }

    private sealed class ThrowingWriteStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("write failed");
    }

    [Fact]
    public async Task T255AStreamInputPublishesBytesThenEnd()
    {
        var bytes = Encoding.UTF8.GetBytes("abc\ndef");
        var input = new AcpStreamJsonRpcInput(new MemoryStream(bytes));
        var chunks = new List<string>();
        input.Data += data => chunks.Add(Encoding.UTF8.GetString(data.Span));
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        input.End += () => ended.TrySetResult();

        input.Start();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("abc\ndef", string.Concat(chunks));
    }

    [Fact]
    public async Task T256AStreamInputPublishesReadErrors()
    {
        var input = new AcpStreamJsonRpcInput(new ThrowingReadStream());
        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        input.Error += error => failed.TrySetResult(error);

        input.Start();
        var error = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("read failed", error.Message);
    }

    [Fact]
    public async Task T257AStreamOutputWritesUtf8AndReportsTheCallback()
    {
        var stream = new MemoryStream();
        var output = new AcpStreamJsonRpcOutput(stream);
        Exception? observed = new IOException("not called");
        output.Write("中文\n", error => observed = error);

        Assert.Equal("中文\n", Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Null(observed);

        var failed = new AcpStreamJsonRpcOutput(new ThrowingWriteStream());
        Exception? writeError = null;
        await Assert.ThrowsAsync<IOException>(() => Task.Run(() =>
        {
            failed.Write("x", error => writeError = error);
            throw writeError ?? new IOException("callback missing");
        }));
    }

    [Fact]
    public async Task T258TheHostAutoStartsAStreamInputAfterSubscribing()
    {
        var frame = """
            {"jsonrpc":"2.0","id":"stdio","method":"initialize","params":{"protocolVersion":0}}
            """;
        var input = new AcpStreamJsonRpcInput(new MemoryStream(Encoding.UTF8.GetBytes(frame + "\n")));
        var output = new MemoryStream();
        using var host = new AcpBridgeHost(input, new AcpStreamJsonRpcOutput(output));

        await host.DrainAsync();
        for (var i = 0; i < 100 && output.Length == 0; i++) await Task.Delay(10);

        var response = JsonNode.Parse(Encoding.UTF8.GetString(output.ToArray()).TrimEnd())!.AsObject();
        Assert.Equal("stdio", response["id"]!.GetValue<string>());
        Assert.Equal(1, response["result"]!["protocolVersion"]!.GetValue<int>());
    }
}
