namespace Dsh.Ai.DeepSeek.Tests;

using System.Net;

/// <summary>适配器的出站形状、错误归一化与流生命周期。</summary>
public sealed class AdapterTests
{
    private const string HappyBody =
        "data: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":3}}}\n\n"
        + "data: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}\n\n"
        + "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"hi\"}}\n\n"
        + "data: {\"type\":\"content_block_stop\",\"index\":0}\n\n"
        + "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":1}}\n\n"
        + "data: {\"type\":\"message_stop\"}\n\n";

    private sealed record Rig(DeepSeekAdapter Adapter, Handler Handler);

    private static Rig Build(
        DeepSeekConnectionOptions? connection = null,
        Func<Captured, int, HttpResponseMessage>? respond = null,
        Func<DeepSeekConnectionOptions, Task<DeepSeekRequestAuth>>? resolveAuth = null,
        Action<DeepSeekConnectionOptions, string>? admit = null,
        Action<string, string, string>? onDegrade = null,
        Func<string, Task<IReadOnlyList<LlmModelInfo>>>? discover = null,
        string? providerName = null,
        Func<CancellationToken, Task<DeepSeekConnectionOptions>>? connect = null,
        Func<string>? resolveUserId = null)
    {
        var options = connection ?? Fixtures.Connection();
        var handler = new Handler(respond ?? ((_, _) => Sse.Stream(HappyBody)));
        var adapter = new DeepSeekAdapter(new DeepSeekAdapterOptions
        {
            Options = () => options,
            ResolveAuth = resolveAuth ?? (_ => Task.FromResult(Fixtures.Auth())),
            ResolveUserId = resolveUserId ?? (() => "user-1"),
            Client = new HttpClient(handler),
            ProviderName = providerName,
            Admit = admit,
            OnReplayDegrade = onDegrade,
            DiscoverModels = discover,
            Connect = connect,
        });
        return new Rig(adapter, handler);
    }

    [Fact]
    public async Task Stream_SendsDocumentedHeaderSet()
    {
        var rig = Build();

        await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options()));

        var headers = Assert.Single(rig.Handler.Requests).Headers;
        Assert.StartsWith("deepseek-harness/", headers["user-agent"], StringComparison.Ordinal);
        Assert.Equal("text/event-stream", headers["accept"]);
        Assert.Equal("application/json", headers["content-type"]);
        Assert.Equal("sk-test", headers["x-api-key"]);
        Assert.Equal("2023-06-01", headers["anthropic-version"]);
        Assert.Equal("user-1", headers["x-deepseek-harness-user-id"]);
        Assert.False(headers.ContainsKey("anthropic-beta"));
        Assert.False(headers.ContainsKey("x-deepseek-harness-session-id"));
        Assert.False(headers.ContainsKey("x-deepseek-harness-compact"));
    }

    [Fact]
    public async Task Stream_PostsToResolvedMessagesEndpoint()
    {
        var rig = Build();

        await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options()));

        var request = Assert.Single(rig.Handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("https://api.example.com/v1/messages", request.Url);
    }

    [Fact]
    public async Task Stream_SendsSessionAndCompactionHeaders()
    {
        var rig = Build();

        await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options(
            sessionId: "session-9",
            purpose: RequestPurpose.Compaction)));

        var headers = Assert.Single(rig.Handler.Requests).Headers;
        Assert.Equal("session-9", headers["x-deepseek-harness-session-id"]);
        Assert.Equal("1", headers["x-deepseek-harness-compact"]);
    }

    [Fact]
    public async Task Stream_SendsBetaOnlyForToolChanges()
    {
        var rig = Build();

        await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options(messages:
        [
            Msg.User("hi"),
            Msg.Developer(new ToolAdditionBlock("get_weather")),
        ])));

        Assert.Equal(
            MessagesApi.ToolChangesBeta,
            Assert.Single(rig.Handler.Requests).Headers["anthropic-beta"]);
    }

    [Fact]
    public async Task Stream_ResolvesCredentialsPerRequest()
    {
        // `N001` 的落点：换了 key，下一次请求立刻用新的。
        var next = 0;
        var rig = Build(resolveAuth: _ => Task.FromResult(
            Fixtures.Auth(Interlocked.Increment(ref next) == 1 ? "first" : "second")));

        await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options()));
        await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options()));

        Assert.Equal("first", rig.Handler.Requests[0].Headers["x-api-key"]);
        Assert.Equal("second", rig.Handler.Requests[1].Headers["x-api-key"]);
    }

    [Fact]
    public async Task Stream_ReturnsTranslatedChunks()
    {
        var rig = Build();

        var chunks = await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options()));

        Assert.Equal(
            ["block-start", "text-delta", "block-end", "usage", "finish"],
            chunks.Select(chunk => chunk.Type));
    }

    [Fact]
    public async Task Stream_MapsNonSuccessStatus()
    {
        var rig = Build(respond: (_, _) => Sse.Failure(HttpStatusCode.NotFound, "{\"error\":{\"message\":\"nope\"}}"));

        var error = await Assert.ThrowsAsync<LlmError>(() => Collect.AllAsync(
            rig.Adapter.StreamAsync(Fixtures.Options())));

        Assert.Equal("HTTP_404", error.Code);
        Assert.Equal("nope", error.Message);
        Assert.Equal(404, error.Failure.Status);
        // HTTP 响应体被保留成 cause，便于排障。
        Assert.Contains("nope", error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stream_ClassifiesNonJsonFailureBodyByStatus()
    {
        var rig = Build(respond: (_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("<html>gateway</html>"),
        });

        var error = await Assert.ThrowsAsync<LlmError>(() => Collect.AllAsync(
            rig.Adapter.StreamAsync(Fixtures.Options())));

        Assert.Equal(DeepSeekErrorCodes.Server, error.Code);
        Assert.Equal("DeepSeek Messages request failed (502)", error.Message);
    }

    [Fact]
    public async Task Stream_ReportsTransportFailureWithoutLeakingExceptionType()
    {
        var rig = Build(respond: (_, _) => throw new HttpRequestException("socket closed"));

        var error = await Assert.ThrowsAsync<LlmError>(() => Collect.AllAsync(
            rig.Adapter.StreamAsync(Fixtures.Options())));

        Assert.Equal(DeepSeekErrorCodes.Transport, error.Code);
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Fact]
    public async Task Stream_ReportsAbortedWhenCallerAlreadyCancelled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var rig = Build();

        var error = await Assert.ThrowsAsync<LlmError>(() => Collect.AllAsync(
            rig.Adapter.StreamAsync(Fixtures.Options(signal: cts.Token))));

        Assert.Equal(LlmErrorCodes.Aborted, error.Code);
        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task Stream_ReportsIdleTimeout()
    {
        var connection = Fixtures.Connection(streamIdleTimeoutMs: 40);
        var rig = Build(
            connection,
            respond: (_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new HangingContent(),
            });

        var error = await Assert.ThrowsAsync<LlmError>(() => Collect.AllAsync(
            rig.Adapter.StreamAsync(Fixtures.Options())));

        Assert.Equal(DeepSeekErrorCodes.Timeout, error.Code);
    }

    [Fact]
    public async Task Stream_AppliesAuthOnRequestErrorRemap()
    {
        var rig = Build(
            respond: (_, _) => Sse.Failure(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"expired\"}}"),
            resolveAuth: _ => Task.FromResult(new DeepSeekRequestAuth(
                new Dictionary<string, string>(StringComparer.Ordinal) { ["x-api-key"] = "old" },
                error => Task.FromResult<Exception>(new LlmError("credential refreshed", "AUTH_REFRESH")))));

        var error = await Assert.ThrowsAsync<LlmError>(() => Collect.AllAsync(
            rig.Adapter.StreamAsync(Fixtures.Options())));

        Assert.Equal("AUTH_REFRESH", error.Code);
    }

    [Fact]
    public async Task Stream_KeepsOriginalErrorWhenRemapCallbackFails()
    {
        var rig = Build(
            respond: (_, _) => Sse.Failure(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"expired\"}}"),
            resolveAuth: _ => Task.FromResult(new DeepSeekRequestAuth(
                new Dictionary<string, string>(StringComparer.Ordinal) { ["x-api-key"] = "old" },
                _ => throw new InvalidOperationException("refresh broke"))));

        var error = await Assert.ThrowsAsync<LlmError>(() => Collect.AllAsync(
            rig.Adapter.StreamAsync(Fixtures.Options())));

        Assert.Equal(DeepSeekErrorCodes.Auth, error.Code);
    }

    [Fact]
    public async Task Stream_ReportsDegradedReplay()
    {
        var reasons = new List<string>();
        var rig = Build(onDegrade: (provider, model, reason) => reasons.Add($"{provider}/{model}: {reason}"));
        var replay = new ReplayEnvelope(
            new DeepSeekReplayResponse("other", 1, Fixtures.Flash),
            [new DeepSeekReplayBlock("text")]);

        await Collect.AllAsync(rig.Adapter.StreamAsync(Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(Fixtures.Flash, replay, new TextBlock("hello")),
        ])));

        Assert.Equal(
            "deepseek/deepseek-flash: DeepSeek Messages replay: unsupported kind or version",
            Assert.Single(reasons));
    }

    [Fact]
    public void Stream_RejectsModelBeforeAnyNetworkCall()
    {
        var rig = Build(admit: (_, model) => throw new LlmError($"no {model}", "ADMIT"));

        var error = Assert.Throws<LlmError>(() => rig.Adapter.StreamAsync(Fixtures.Options()).GetAsyncEnumerator());

        Assert.Equal("ADMIT", error.Code);
        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public void ProviderInfo_DefaultsToProtocolFamilyName()
    {
        Assert.Equal("DeepSeek", Build().Adapter.ProviderInfo("deepseek").Name);
        Assert.Equal("Custom", Build(providerName: "Custom").Adapter.ProviderInfo("deepseek").Name);
    }

    [Fact]
    public void ProviderRetryPolicy_ComesFromCurrentConnection()
    {
        var policy = Build().Adapter.ProviderRetryPolicy("deepseek");

        Assert.IsType<ResolvedNormalRetryPolicy>(policy);
        Assert.Equal(5, ((ResolvedNormalRetryPolicy)policy!).MaxRetries);
    }

    [Fact]
    public async Task ListModels_ReturnsDiscoveryOrEmpty()
    {
        Assert.Empty(await Build().Adapter.ListModelsAsync("deepseek"));

        var discovered = new List<LlmModelInfo>
        {
            new() { Provider = "deepseek", Id = "x", Name = "X" },
        };
        var adapter = Build(discover: _ => Task.FromResult<IReadOnlyList<LlmModelInfo>>(discovered))
            .Adapter;

        Assert.Single(await adapter.ListModelsAsync("deepseek"));
    }

    [Fact]
    public async Task ResolveModelAsync_UsesConnectionSnapshot()
    {
        var rig = Build();

        var info = await rig.Adapter.ResolveModelAsync("deepseek", Fixtures.Pro);

        Assert.Equal(Fixtures.Pro, info.Id);
        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task PrepareCallAsync_BindsOneAdapterGeneration()
    {
        var rig = Build();

        var prepared = await rig.Adapter.PrepareCallAsync("deepseek", Fixtures.Flash);
        var chunks = await Collect.AllAsync(prepared.StreamAsync(Fixtures.Options()));

        Assert.Equal(Fixtures.Flash, prepared.Model.Id);
        Assert.Equal("finish", chunks[^1].Type);
    }

    [Fact]
    public async Task PrepareCallAsync_AdmitsBeforeDispatch()
    {
        var admitted = new List<string>();
        var rig = Build(admit: (_, model) => admitted.Add(model));

        await rig.Adapter.PrepareCallAsync("deepseek", Fixtures.Flash);

        Assert.Equal(Fixtures.Flash, Assert.Single(admitted));
    }

    [Fact]
    public async Task PrepareCallAsync_PrefersConnectHook()
    {
        var connection = Fixtures.Connection(baseUrl: "https://other.example.com");
        var rig = Build(connect: _ => Task.FromResult(connection));

        var prepared = await rig.Adapter.PrepareCallAsync("deepseek", Fixtures.Flash);
        await Collect.AllAsync(prepared.StreamAsync(Fixtures.Options()));

        Assert.Equal("https://other.example.com/v1/messages", Assert.Single(rig.Handler.Requests).Url);
    }

    [Fact]
    public void Constructor_RejectsNullDependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new DeepSeekAdapter(null!));
    }

    [Fact]
    public void Stream_RejectsNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => Build().Adapter.StreamAsync(null!));
    }
}

/// <summary>响应体永远不会产出字节的内容，用来触发空闲超时。</summary>
internal sealed class HangingContent : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
        Task.CompletedTask;

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(new HangingStream());
}

/// <summary>读取永远不完成的流。</summary>
internal sealed class HangingStream : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => 0;

    public override long Position
    {
        get => 0;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        // 刻意不观察取消：真实世界里 undici 会把 abort 落在这类读取上时的异常丢掉，
        // 而上游注释点名了这个情形——看门狗必须自己结束那次索取。
        await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        return 0;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
