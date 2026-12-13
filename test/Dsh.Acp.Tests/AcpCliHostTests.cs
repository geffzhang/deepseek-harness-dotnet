namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// ACP 薄入口判据：<c>dsh --profile acp</c> 接受档装好必需服务后走真流，
/// EOF 后排空响应；调用方拥有的上下文不被入口顺手拆掉。
/// </summary>
public sealed class AcpCliHostTests
{
    private sealed class FailingInputStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("stdin failed"));

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static List<JsonObject> Frames(byte[] bytes) =>
        Encoding.UTF8.GetString(bytes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(chunk => JsonNode.Parse(chunk)!.AsObject())
            .ToList();

    [Fact]
    public async Task CliHostInstallsRequiredServicesAndAnswersInitializeOnEof()
    {
        var ctx = new Context();
        var request = "{\"jsonrpc\":\"2.0\",\"id\":\"init-cli\","
            + "\"method\":\"initialize\",\"params\":{\"protocolVersion\":0}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(ctx, input, output)
                .WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, code);
            Assert.NotNull(ctx.Get<SessionStore>(SessionStore.ServiceName, strict: false));
            Assert.NotNull(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false));
            Assert.Equal(FiberState.Active, ctx.Fiber.State);

            var response = Frames(output.ToArray()).FirstOrDefault(frame =>
                frame["id"]?.GetValue<string>() == "init-cli");
            Assert.NotNull(response);
            Assert.Equal(1, response!["result"]!["protocolVersion"]!.GetValue<int>());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task CliHostPropagatesInputFailureToTheCaller()
    {
        var ctx = new Context();
        using var input = new FailingInputStream();
        using var output = new MemoryStream();
        try
        {
            var error = await Assert.ThrowsAsync<IOException>(
                () => AcpCliHost.RunAsync(ctx, input, output));
            Assert.Equal("stdin failed", error.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
