using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §396：`ISdkRouteValidator` 真接 `LlmRuntime` 之后，上游
/// `server.spec.ts:1032`／`:1083`／`:1152`／`:1172` 四条判据在
/// SDK 线边界上的等价后果。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ 全部走**帧层真入口** `JsonRpcLineTransport.OnRequest` → `SdkRequestDispatcher`
/// → `SdkServer.CreateHandlers(ctx)` → `SdkInitializeHandler` →
/// `SdkLlmRouteValidator` → `LlmRuntime.ResolveCallConfigAsync` → 适配器
/// `ResolveModelAsync`。§395 的 recording 替身只证明「校验器收到什么」，
/// 本片证明的是**真的接上了运行时**：适配器被调用过、失败消息由
/// `Registration`／`ResolveModelInfoAsync`／`ResolveCallWithInfo` 原样产出。
/// </para>
/// <para>
/// ⚠️ 判重：`SdkInitializeRouteTests` 已判过「失败不写快照／闸门仍挡住／异常原样透传」，
/// 本片只在等价后果里顺带钉一次，不把它们当新格虚增报数；新格是
/// 「真实运行时的三档失败消息」「服务缺席时 hasAdapterFor 为 false」
/// 「`long?` → `int?` 越界 fail-loud」「解析结果真的走到适配器」这四个观察点。
/// 期望值只抄本仓 `LlmRuntime` 与上游 spec 的真实字面量整句，不引用生产常量。
/// </para>
/// <para>
/// ⚠️ 每条否定断言都配**同一条链关掉故障后成功**的正对照，
/// 否则「整条 initialize 被废掉」也会全绿（§198）。
/// </para>
/// </remarks>
public sealed class SdkLlmRouteTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";
    private const string NotInitializedMessage = "SDK server is not initialized";
    private const string MaxTokensRangeMessage =
        "initialize maxTokens exceeds the LlmCallConfig.MaxTokens range";

    /// <summary>上游 `:1172` 用的缺席 provider 名。</summary>
    private const string MissingProvider = "missing-model";

    /// <summary>只回答精确模型解析的适配器；`StreamAsync` 在本片永远不该被调用。</summary>
    private sealed class SdkRouteAdapter : LlmAdapter
    {
        /// <summary>被 `ResolveModelAsync` 收下的 (provider, model) 逐次记录。</summary>
        public List<(string Provider, string Model)> Calls { get; } = [];

        /// <summary>可改写的解析钩子；缺省返回带 low/high 推理档的最小合法元数据。</summary>
        public Func<string, string, LlmResolvedModelInfo>? Resolver { get; set; }

        public override Task<LlmResolvedModelInfo> ResolveModelAsync(
            string provider,
            string model,
            CancellationToken signal = default)
        {
            Calls.Add((provider, model));
            return Task.FromResult(Resolver?.Invoke(provider, model) ?? ResolvedModel(provider, model));
        }

        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("unreachable");

        private static LlmResolvedModelInfo ResolvedModel(string provider, string model) => new()
        {
            Provider = provider,
            Id = model,
            Name = model,
            Reasoning = new LlmModelReasoningInfo(
                [
                    new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low"),
                    new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                ],
                new ReasoningEffortId("low")),
        };
    }

    /// <summary>一个根上下文 + 一台可晚挂载的运行时 + 一对已接好的帧端点。</summary>
    private sealed class RealRouteHarness : IAsyncDisposable
    {
        public RealRouteHarness()
        {
            Ctx = new Context();
            Validator = new SdkLlmRouteValidator(Ctx);
            Pair = Pair.Create();
        }

        public Context Ctx { get; }

        public SdkLlmRouteValidator Validator { get; }

        public Pair Pair { get; }

        public SdkRouteAdapter Adapter { get; } = new();

        public LlmRuntime? Runtime { get; private set; }

        /// <summary>把 `llm` 服务挂到同一个 ctx 上；校验器不缓存服务，能读到后挂载的值。</summary>
        public void Mount()
        {
            Runtime = new LlmRuntime(Ctx);
            Runtime.RegisterAdapter(["private"], Adapter);
        }

        public void Wire()
        {
            var dispatcher = new SdkRequestDispatcher(SdkServer.CreateHandlers(Ctx));
            Pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
            Pair.Start();
        }

        public async ValueTask DisposeAsync()
        {
            Pair.Close();
            await Ctx.Fiber.DisposeAsync();
        }
    }

    private static JsonObject InitializeParams(
        string provider = "private",
        string model = "selected",
        string? reasoningEffort = null,
        long? maxTokens = null)
    {
        var parameters = new JsonObject
        {
            ["cwd"] = "relative/child",
            ["provider"] = provider,
            ["model"] = model,
        };
        if (reasoningEffort is not null) parameters["reasoningEffort"] = reasoningEffort;
        if (maxTokens is not null) parameters["maxTokens"] = maxTokens;
        return parameters;
    }

    private static JsonObject EmptyPrompt() =>
        new()
        {
            ["sessionId"] = "invalid-route",
            ["contentBlocks"] = new JsonArray(),
        };

    private static async Task<string> FailureAsync(Pair pair, string method, JsonObject? parameters)
    {
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync(method, parameters));
        Assert.Equal(-32603, failure.Code);
        return failure.Message;
    }

    private static async Task<string> SuccessAsync(Pair pair, JsonObject parameters) =>
        (await pair.B.RequestAsync("initialize", parameters))?.ToJsonString()
        ?? throw new InvalidOperationException("initialize returned no result");

    [Fact]
    public async Task TheRealValidatorResolvesTheExactModelThroughTheHostEntry()
    {
        await using var harness = new RealRouteHarness();
        harness.Mount();
        harness.Wire();

        // 属性组合两档：显式 effort/maxTokens 与两字段缺省，各自跑完并逐位对比。
        Assert.Equal(
            ServerInfoJson,
            await SuccessAsync(harness.Pair, InitializeParams(reasoningEffort: "high", maxTokens: 128)));
        Assert.Equal(ServerInfoJson, await SuccessAsync(harness.Pair, InitializeParams()));

        // 不是「没报错就算过」：适配器必须真的被 LlmRuntime 问过两次精确模型。
        Assert.Equal(2, harness.Adapter.Calls.Count);
        foreach (var call in harness.Adapter.Calls)
        {
            Assert.Equal("private", call.Provider);
            Assert.Equal("selected", call.Model);
        }

        // 上游 :1009-1012 的 hasAdapterFor 两档。
        Assert.True(harness.Validator.HasAdapterFor("private"));
        Assert.False(harness.Validator.HasAdapterFor("missing-provider"));
    }

    [Fact]
    public async Task AnAbsentLlmServiceReportsNoAdapterAndFailsLoud()
    {
        await using var harness = new RealRouteHarness();
        // 刻意不 Mount：`ctx.get('llm')` 缺席，上游 :1172 只判 hasAdapterFor === false。
        Assert.False(harness.Validator.HasAdapterFor(MissingProvider));
        harness.Wire();

        // 等价后果：握手不能静默成功，且失败后闸门仍挡住 prompt。
        Assert.Equal(
            "no adapter registered for provider \"private\"",
            await FailureAsync(harness.Pair, "initialize", InitializeParams()));
        Assert.Equal(
            NotInitializedMessage,
            await FailureAsync(harness.Pair, "session/prompt", EmptyPrompt()));
        Assert.Empty(harness.Adapter.Calls);

        // 正对照：服务晚挂载到同一个 ctx 后，同一个校验器就能读到它。
        harness.Mount();
        Assert.True(harness.Validator.HasAdapterFor("private"));
        Assert.False(harness.Validator.HasAdapterFor(MissingProvider));
        Assert.Equal(ServerInfoJson, await SuccessAsync(harness.Pair, InitializeParams()));
        var call = Assert.Single(harness.Adapter.Calls);
        Assert.Equal("private", call.Provider);
        Assert.Equal("selected", call.Model);
    }

    [Fact]
    public async Task AnUnregisteredProviderFailsWithTheUpstreamMessage()
    {
        await using var harness = new RealRouteHarness();
        harness.Mount(); // 只注册了 "private"
        harness.Wire();

        Assert.False(harness.Validator.HasAdapterFor("unowned"));
        Assert.Equal(
            "no adapter registered for provider \"unowned\"",
            await FailureAsync(harness.Pair, "initialize", InitializeParams(provider: "unowned")));
        Assert.Equal(
            NotInitializedMessage,
            await FailureAsync(harness.Pair, "session/prompt", EmptyPrompt()));
        Assert.Empty(harness.Adapter.Calls);

        // 正对照：已注册的那条路由仍能被解析，不是「整条 initialize 被废掉」。
        Assert.Equal(ServerInfoJson, await SuccessAsync(harness.Pair, InitializeParams()));
        var call = Assert.Single(harness.Adapter.Calls);
        Assert.Equal("private", call.Provider);
        Assert.Equal("selected", call.Model);
    }

    [Fact]
    public async Task AnUnavailableExactModelIsRejectedVerbatimThroughTheRealRuntime()
    {
        await using var harness = new RealRouteHarness();
        harness.Mount();
        harness.Adapter.Resolver = (provider, model) =>
            throw new InvalidOperationException("model unavailable: " + provider + "/" + model);
        harness.Wire();

        // 上游 :1083：RejectingAdapter 的消息逐字穿过 LlmRuntime 到 wire。
        Assert.Equal(
            "model unavailable: private/missing",
            await FailureAsync(harness.Pair, "initialize", InitializeParams(model: "missing")));
        Assert.Equal(
            NotInitializedMessage,
            await FailureAsync(harness.Pair, "session/prompt", EmptyPrompt()));
        var rejected = Assert.Single(harness.Adapter.Calls);
        Assert.Equal("private", rejected.Provider);
        Assert.Equal("missing", rejected.Model);

        // 正对照：关掉故障后同一条链成功，且适配器被再问一次。
        harness.Adapter.Resolver = null;
        Assert.Equal(
            ServerInfoJson,
            await SuccessAsync(harness.Pair, InitializeParams(model: "missing")));
        Assert.Equal(2, harness.Adapter.Calls.Count);
        Assert.Equal("missing", harness.Adapter.Calls[1].Model);
    }

    [Fact]
    public async Task AnUnsupportedReasoningEffortIsRejectedByTheRealRuntime()
    {
        await using var harness = new RealRouteHarness();
        harness.Mount();
        harness.Wire();

        // 上游 :1152 只断言子串；这里钉本仓 ResolveCallWithInfo 的整句，
        // effort 若没从 string 映射成 ReasoningEffortId，这一格根本不会抛。
        Assert.Equal(
            "provider \"private\" model \"selected\" does not support reasoning effort \"impossible\"",
            await FailureAsync(harness.Pair, "initialize", InitializeParams(reasoningEffort: "impossible")));
        Assert.Equal(
            NotInitializedMessage,
            await FailureAsync(harness.Pair, "session/prompt", EmptyPrompt()));

        // 正对照两档：显式支持的 effort 与不给 effort（由 provider 默认档物化）都成功。
        Assert.Equal(
            ServerInfoJson,
            await SuccessAsync(harness.Pair, InitializeParams(reasoningEffort: "high")));
        Assert.Equal(ServerInfoJson, await SuccessAsync(harness.Pair, InitializeParams()));

        // 失败那次也确实走到了模型解析，故一共三次。
        Assert.Equal(3, harness.Adapter.Calls.Count);
        foreach (var call in harness.Adapter.Calls)
        {
            Assert.Equal("private", call.Provider);
            Assert.Equal("selected", call.Model);
        }
    }

    [Fact]
    public async Task AMaxTokensBeyondTheCallConfigRangeFailsLoudBeforeAnyModelResolution()
    {
        await using var harness = new RealRouteHarness();
        harness.Mount();
        harness.Wire();

        // 线边界按 JS 安全整数收下 2^31，但 LlmCallConfig.MaxTokens 是 int?：
        // 截断／夹逼／悄悄丢掉都会让这一格绿，所以显式拒绝且不许碰适配器。
        Assert.Equal(
            MaxTokensRangeMessage,
            await FailureAsync(harness.Pair, "initialize", InitializeParams(maxTokens: 2147483648L)));
        Assert.Equal(
            NotInitializedMessage,
            await FailureAsync(harness.Pair, "session/prompt", EmptyPrompt()));
        Assert.Empty(harness.Adapter.Calls);

        // 正对照：上界内一个值照样成功，并真的走到模型解析。
        Assert.Equal(
            ServerInfoJson,
            await SuccessAsync(harness.Pair, InitializeParams(maxTokens: 2147483647L)));
        var call = Assert.Single(harness.Adapter.Calls);
        Assert.Equal("private", call.Provider);
        Assert.Equal("selected", call.Model);
    }
}
