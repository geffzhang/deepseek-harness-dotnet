using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// 上游 `server.ts:155-189` 的 `initialize` **B 半边**
/// （`hasAdapterFor` → `ctx.plugin(LlmDeepSeek)` → `llm.resolveCallConfig(...)`）
/// 与 `server.spec.ts:1083` / `:1152` / `:1172` 三条判据的 SDK 线边界等价物。
///
/// ⚠️ 全部走**帧层真入口** `JsonRpcLineTransport.OnRequest` → `SdkRequestDispatcher`
/// → `SdkInitializeHandler.InitializeAsync` → `ISdkRouteValidator`。
/// 判的是「校验收到了什么、什么时候校验、失败后状态与后续请求怎样」，
/// **不是**重判 `Dsh.Llm.Tests/CallConfigResolutionTests.cs` 已有的 16 条单元判据
/// （§198「单元判据 ≠ 入口判据」）。
///
/// ⚠️ 判重：`SdkInitializationGateTests` 已判过「Route 出厂形状／初始化档逐位」，
/// §391 已判过「线边界校验失败不写快照」⇒ 本片不把这些当新格虚增报数，
/// 只在 T36 里作为「路由校验失败也要回滚」的等价后果顺带钉一次。
/// 期望值只抄本仓 `LlmRuntime` 与上游 spec 的真实字面量整句，不引用生产常量。
/// </summary>
public sealed class SdkInitializeRouteTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";
    private const string NotInitializedMessage = "SDK server is not initialized";

    /// <summary>记录每次校验的入参；可同步抛、可在一次 yield 后抛、也可用闸门挂住。</summary>
    private sealed class RecordingRouteValidator : ISdkRouteValidator
    {
        public List<SdkInitializeRoute> Calls { get; } = [];

        public Exception? Failure { get; set; }

        public bool FailAfterYield { get; set; }

        public TaskCompletionSource<bool>? Gate { get; set; }

        public async Task ValidateAsync(SdkInitializeRoute route)
        {
            Calls.Add(route);
            if (Gate is not null) await Gate.Task;
            if (FailAfterYield) await Task.Yield();
            if (Failure is not null) throw Failure;
        }
    }

    private static void Wire(Pair pair, SdkInitializeHandler handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static JsonObject InitializeParams(
        string provider = "mock",
        string model = "plain-model",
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

    [Fact]
    public async Task TheRouteValidatorReceivesEveryInitializeFieldBeforeTheSnapshot()
    {
        var validator = new RecordingRouteValidator();
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(validator, new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync(
                "initialize", InitializeParams(reasoningEffort: "high", maxTokens: 123)))?.ToJsonString());
        var full = Assert.Single(validator.Calls);
        Assert.Equal(Path.GetFullPath("relative/child"), full.Cwd);
        Assert.Equal("mock", full.Provider);
        Assert.Equal("plain-model", full.Model);
        Assert.Equal("high", full.ReasoningEffort);
        Assert.Equal(123, full.MaxTokens);

        // 属性组合逐档对比：缺省档两字段必须是 null，不能把上一档的值带过来。
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", InitializeParams()))?.ToJsonString());
        Assert.Equal(2, validator.Calls.Count);
        Assert.Null(validator.Calls[1].ReasoningEffort);
        Assert.Null(validator.Calls[1].MaxTokens);
        Assert.Equal(Path.GetFullPath("relative/child"), validator.Calls[1].Cwd);
        Assert.Equal("mock", validator.Calls[1].Provider);
        pair.Close();
    }

    [Fact]
    public async Task AFailedRouteValidationRejectsWithoutWritingTheSnapshot()
    {
        // 三档消息逐字抄本仓 LlmRuntime（Registration / ResolveCallWithInfo）
        // 与上游 server.spec.ts 的 RejectingAdapter；由注入的 validator 抛出。
        (string Text, string Provider, string Model)[] failures =
        [
            ("no adapter registered for provider \"private\"", "private", "any"),
            ("model unavailable: private/missing", "private", "missing"),
            ("provider \"deepseek-official\" model \"deepseek-v4-flash\" "
                + "does not support reasoning effort \"impossible\"",
                "deepseek-official", "deepseek-v4-flash"),
        ];

        foreach (var (text, provider, model) in failures)
        {
            var validator = new RecordingRouteValidator
            {
                Failure = new InvalidOperationException(text),
            };
            var pair = Pair.Create();
            var handler = new SdkInitializeHandler(validator, new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
            Wire(pair, handler);

            Assert.Equal(
                text,
                await FailureAsync(pair, "initialize", InitializeParams(provider, model)));
            Assert.Single(validator.Calls);
            Assert.False(handler.Initialized);
            Assert.Equal(string.Empty, handler.Route.Cwd);
            Assert.Equal(string.Empty, handler.Route.Provider);
            Assert.Equal(string.Empty, handler.Route.Model);
            Assert.Null(handler.Route.ReasoningEffort);
            Assert.Null(handler.Route.MaxTokens);

            // 正对照：关掉故障后同一条链仍能成功，不是「整条 initialize 被废掉」。
            validator.Failure = null;
            Assert.Equal(
                ServerInfoJson,
                (await pair.B.RequestAsync("initialize", InitializeParams()))?.ToJsonString());
            Assert.True(handler.Initialized);
            Assert.Equal(2, validator.Calls.Count);
            pair.Close();
        }
    }

    [Fact]
    public async Task APromptAfterAFailedHandshakeStillHitsTheInitializationGate()
    {
        const string message = "no adapter registered for provider \"private\"";
        var validator = new RecordingRouteValidator
        {
            Failure = new InvalidOperationException(message),
        };
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(validator, new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        Assert.Equal(message, await FailureAsync(pair, "initialize", InitializeParams()));

        // 上游 :1083 第二段：初始化失败后 prompt 仍被闸门挡住（sessions 为空的等价后果）。
        Assert.Equal(NotInitializedMessage, await FailureAsync(pair, "session/prompt", EmptyPrompt()));

        // 正对照：随后成功 initialize，同一条 prompt 方向反转到**通过闸门并真的投递**。
        // ⚠️ 【§609】纯文本 prompt 现在会成功——这条正对照钉的是"闸门放行了"，
        // 所以断言从某条错误文案改成"拿到了 messageId"。
        validator.Failure = null;
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", InitializeParams()))?.ToJsonString());
        var delivered = (await pair.B.RequestAsync("session/prompt", EmptyPrompt()))?.ToJsonString();
        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
        pair.Close();
    }

    [Fact]
    public async Task AValidatorFailureIsPropagatedVerbatimFromBothSyncAndAsyncBoundaries()
    {
        foreach (var asyncBoundary in (bool[])[false, true])
        {
            var error = new InvalidOperationException(
                "route probe failed: " + (asyncBoundary ? "async" : "sync"));
            var validator = new RecordingRouteValidator
            {
                Failure = error,
                FailAfterYield = asyncBoundary,
            };
            var pair = Pair.Create();
            var handler = new SdkInitializeHandler(validator, new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
            Wire(pair, handler);

            // 包装成新异常、吞掉、或改一个字都会让这条逐字断言红。
            Assert.Equal(error.Message, await FailureAsync(pair, "initialize", InitializeParams()));
            Assert.Single(validator.Calls);
            Assert.False(handler.Initialized);
            pair.Close();
        }
    }

    [Fact]
    public async Task TheValidatorRunsExactlyOnceBeforeAnySnapshotIsWritten()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var validator = new RecordingRouteValidator { Gate = gate };
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(validator, new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        var pending = pair.B.RequestAsync("initialize", InitializeParams());
        // 推模式夹具同步推进到 handler 的第一个 await，此刻校验器已进入、闸门未放行。
        Assert.Single(validator.Calls);
        Assert.False(handler.Initialized);
        Assert.Equal(string.Empty, handler.Route.Provider);
        Assert.Equal(string.Empty, handler.Route.Cwd);

        gate.SetResult(true);
        Assert.Equal(ServerInfoJson, (await pending)?.ToJsonString());
        Assert.Single(validator.Calls);
        Assert.True(handler.Initialized);
        Assert.Equal("mock", handler.Route.Provider);
        pair.Close();
    }

    /// <summary>
    /// §1113：上游 <c>server.spec.ts:1114</c>「rejects prompts while exact-route
    /// initialization is pending」——精确路由校验挂住期间，初始化尚未落地，
    /// 任何 <c>session/prompt</c> 都必须被初始化闸门挡下，不能借空档放行。
    /// 本文件头注释把 :1083/:1152/:1172 列为等价物，这一条此前漏记。
    /// </summary>
    [Fact]
    public async Task APromptDuringPendingExactRouteInitializationIsRejected()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var validator = new RecordingRouteValidator { Gate = gate };
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(validator, new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        // 推模式夹具同步推进到校验器的第一个 await：已进入、闸门未放行、Initialized 仍未置位。
        var pending = pair.B.RequestAsync("initialize", InitializeParams());
        Assert.Single(validator.Calls);
        Assert.False(handler.Initialized);

        // 校验挂住期间：prompt 必须被逐字拒绝；不能因为它先于快照就放行。
        Assert.Equal(NotInitializedMessage, await FailureAsync(pair, "session/prompt", EmptyPrompt()));
        Assert.False(handler.Initialized);

        // 放行后初始化落地，同一条 prompt 方向反转到通过闸门并真的投递。
        gate.SetResult(true);
        Assert.Equal(ServerInfoJson, (await pending)?.ToJsonString());
        var delivered = (await pair.B.RequestAsync("session/prompt", EmptyPrompt()))?.ToJsonString();
        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
        pair.Close();
    }
}
