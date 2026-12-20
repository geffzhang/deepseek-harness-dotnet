namespace Dsh.Acp.Tests;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Attachment.Local;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;

/// <summary>§1093：宿主真附件存储装配与 ACP 消费点默认接线判据。</summary>
public sealed class AcpAttachmentWiringTests
{
    private const string PngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAACXBIWXMAAAPoAAAD6AG1e1JrAAAADElEQVQImWNgZGIGAAAOAAeCcsnOAAAAAElFTkSuQmCC";

    private sealed class StagedInputStream : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        private byte[]? _current;
        private int _offset;

        public void Feed(string text) => _chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (_current is { } current && _offset < current.Length)
                {
                    var count = Math.Min(buffer.Length, current.Length - _offset);
                    current.AsMemory(_offset, count).CopyTo(buffer);
                    _offset += count;
                    return count;
                }

                if (!await _chunks.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return 0;
                }

                _current = await _chunks.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                _offset = 0;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class VisionAdapter : LlmAdapter
    {
        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
            Task.FromResult<IReadOnlyList<LlmModelInfo>>(
            [
                new LlmModelInfo
                {
                    Provider = provider,
                    Id = "vision",
                    Name = "vision",
                    InputModalities = [ModelModality.Text, ModelModality.Image],
                },
            ]);

        public override Task<LlmResolvedModelInfo> ResolveModelAsync(
            string provider,
            string model,
            CancellationToken signal = default) =>
            Task.FromResult(new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = [ModelModality.Text, ModelModality.Image],
            });

        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield break;
        }
    }

    private static string NewTempRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-acp-attachment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void ForceDelete(string? root)
    {
        if (root is null || !Directory.Exists(root))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
        }

        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static List<JsonObject> Frames(byte[] bytes) =>
        Encoding.UTF8.GetString(bytes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(chunk => JsonNode.Parse(chunk)!.AsObject())
            .ToList();

    private static JsonObject? ById(IEnumerable<JsonObject> frames, string id) =>
        frames.FirstOrDefault(frame => frame["id"]?.GetValue<string>() == id);

    private static async Task<JsonObject> WaitForResponseAsync(MemoryStream output, string id)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var frame = ById(Frames(output.ToArray()), id);
            if (frame is not null)
            {
                return frame;
            }

            await Task.Delay(5);
        }

        throw new TimeoutException($"no response frame for {id}");
    }

    private static string Request(string id, string method, JsonObject parameters) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString() + "\n";

    [Fact]
    public void AttachmentCodesClassifySharedAttachmentExceptionsByStableCode()
    {
        Assert.True(AcpAttachmentCodes.IsImageAdmissionError(
            new AttachmentException("too many", AttachmentErrorCodes.TooManyImages)));
        Assert.True(AcpAttachmentCodes.IsImageAdmissionError(
            new AttachmentException("invalid", AttachmentErrorCodes.InvalidImage)));
        Assert.False(AcpAttachmentCodes.IsImageAdmissionError(
            new AttachmentException("corrupt", AttachmentErrorCodes.AttachmentCorrupt)));
        Assert.False(AcpAttachmentCodes.IsImageAdmissionError(new InvalidOperationException("other")));
    }

    [Fact]
    public async Task CliHostMountsLocalAttachmentStoreServiceForTheProcess()
    {
        var temp = NewTempRoot();
        var ctx = new Context();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(
            Request("init-store", "initialize", new JsonObject { ["protocolVersion"] = 0 })));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(
                ctx,
                input,
                output,
                attachmentConfig: new AttachmentLocalConfig { DshHome = temp })
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, code);

            var store = Assert.IsType<LocalAttachmentStore>(
                ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false));
            Assert.True(store.IsMounted);
            Assert.Equal(Path.Join(temp, "attachments", "v1"), store.Root);

            // 真服务先挂后，LlmRuntime 的构造不再用占位覆盖它。
            _ = new LlmRuntime(ctx);
            Assert.Same(store, ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ProcessHostDerivesImageCapabilityAndPromptAdmissionFromMountedStore()
    {
        var temp = NewTempRoot();
        var ctx = new Context();
        _ = new SessionStore(ctx);
        _ = new AgentRegistry(ctx);
        try
        {
            _ = LocalAttachmentStore.Install(ctx, new AttachmentLocalConfig { DshHome = temp });
            var llm = new LlmRuntime(ctx);
            _ = llm.RegisterAdapter(["p"], new VisionAdapter());

            var profile = AcpProfileConfig.Create(provider: "p", model: "vision");
            var png = Convert.FromBase64String(PngBase64);
            JsonArray? captured = null;
            AcpPromptExecutor executor = (_, prompt, _) =>
            {
                captured = prompt;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            };

            using var input = new StagedInputStream();
            using var output = new MemoryStream();
            var host = new AcpProcessHost(
                ctx,
                input,
                output,
                new AcpProcessHostOptions(ProfileConfig: profile, PromptExecutor: executor));
            try
            {
                input.Feed(Request("init-img", "initialize", new JsonObject { ["protocolVersion"] = 0 }));
                var init = await WaitForResponseAsync(output, "init-img");
                Assert.True(
                    init["result"]!["agentCapabilities"]!["promptCapabilities"]!["image"]!.GetValue<bool>());

                var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
                input.Feed(Request("prompt-img", "session/prompt", new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["prompt"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "image",
                        ["data"] = PngBase64,
                        ["mimeType"] = "image/png",
                    }),
                }));
                var response = await WaitForResponseAsync(output, "prompt-img");
                Assert.Null(response["error"]);
                Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());

                var blocks = Assert.IsType<JsonArray>(captured).OfType<JsonObject>().ToArray();
                var block = Assert.Single(
                    blocks,
                    entry => entry["type"]?.GetValue<string>() == "image");
                Assert.Equal("image/png", block["mediaType"]!.GetValue<string>());
                Assert.Equal(png.LongLength, block["bytes"]!.GetValue<long>());

                var digest = Convert.ToHexStringLower(SHA256.HashData(png));
                var storedPath = Path.Join(temp, "attachments", "v1", "objects", digest[..2], digest);
                Assert.True(File.Exists(storedPath));
                Assert.Equal(png, await File.ReadAllBytesAsync(storedPath));
            }
            finally
            {
                await host.DisposeAsync();
            }
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ProcessHostDefaultDeliveryProjectsStoredAssistantImageThroughRealStore()
    {
        var temp = NewTempRoot();
        var ctx = new Context();
        _ = new SessionStore(ctx);
        _ = new AgentRegistry(ctx);
        try
        {
            var store = LocalAttachmentStore.Install(
                ctx, new AttachmentLocalConfig { DshHome = temp });
            var png = Convert.FromBase64String(PngBase64);
            var reference = await store.SaveImageAsync(
                new SaveImageAttachment(png, ImageMediaType.Png, "pixel.png"));
            Dsh.Session.Session? session = null;
            AcpPromptExecutor executor = (_, _, _) =>
            {
                ctx.Emit(
                    SessionStore.EventEvent,
                    session!,
                    new AssistantMessageEvent(
                        1,
                        1,
                        new AssistantMessage(
                            new MessageId("m-image"),
                            [new ImageBlock(reference)],
                            new ModelMessageSource("mock", "mock")),
                        [],
                        null)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });
                return Task.FromResult(new AcpPromptResult("end_turn"));
            };

            using var input = new StagedInputStream();
            using var output = new MemoryStream();
            var host = new AcpProcessHost(
                ctx,
                input,
                output,
                new AcpProcessHostOptions(PromptExecutor: executor));
            try
            {
                var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
                session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: new SessionId(sessionId));
                input.Feed(Request("prompt-delivery", "session/prompt", new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "go" }),
                }));
                var response = await WaitForResponseAsync(output, "prompt-delivery");
                Assert.Null(response["error"]);

                var update = Frames(output.ToArray()).First(frame =>
                    frame["method"]?.GetValue<string>() == "session/update"
                    && frame["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "agent_message_chunk");
                var content = update["params"]!["update"]!["content"]!;
                Assert.Equal("image", content["type"]!.GetValue<string>());
                Assert.Equal("image/png", content["mimeType"]!.GetValue<string>());
                Assert.Equal(PngBase64, content["data"]!.GetValue<string>());
            }
            finally
            {
                await host.DisposeAsync();
            }
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }
}
