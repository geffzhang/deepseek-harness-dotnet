namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;

/// <summary>
/// §408：上游 <c>packages/sdk/server/src/server.ts:197-212</c> 的 <c>prompt</c> 在
/// <c>durablePromptContent</c> 这个异步边界的**前后各写一遍** <c>assertLiveAgent</c>
/// （<c>:202</c> / <c>:206</c>），逐字消息见 <c>:259-262</c>；判据是
/// <c>tests/server.spec.ts:421</c>（入场时活代理已被摘掉）与 <c>:385</c>
/// （图片准入的异步边界期间被摘掉）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 判重（§198，判据单位＝观察点）。</b> §394 的 <c>SdkPromptContentTests</c>
/// 只判「图片准入」那一族（store 批次、canonical base64、故障透传），
/// 从不看会话目录；§400／§401／§407 分别判 <c>wait</c>／<c>resume</c>／<c>get</c>
/// 各自的准入观察点；§393／§398 判两道门。本片不重报，只把
/// 「<c>prompt</c> 现在真的在准入前后各查一次活代理」钉成可观察后果。
/// </para>
/// <para>
/// <b>形状差见 <c>N027</c></b>：上游 <c>assertLiveAgent</c> 比的是
/// 「记录里 retain 的 agent 引用 === 注册表当前 agent」，本仓
/// <c>ISdkSessionDirectory.Has</c> 只回答「这条 id 的活代理还在不在」；
/// 上游对未知 id 会 <c>getOrCreateSession</c> 创建会话，本仓没有会话表。
/// 准入之后**照旧 fail-loud**，不返回 <c>messageId</c>。
/// </para>
/// <para>
/// <b>期望值全部硬编码、每条否定档配成功档正对照。</b> 只判「抛了」时
/// 「整个 handler 被废掉」也全绿 ⇒ 在场档必须真的走到 <c>not implemented (N016)</c>，
/// 且复检那格必须证明图片批次已经提交过。
/// </para>
/// </remarks>
public sealed class SdkPromptLiveAgentTests
{
    private const string Disposed = "session agent was disposed outside the server: s";
    /// <summary>带内联图片的 <c>session/prompt</c> 仍 fail-loud，但**文案换成了更准确的那一句**。</summary>
    /// <remarks>
    /// <b>⚠️ 【§609】这句话换过。</b> 实现纯文本投递之后，"图片路径走不通"有了一个
    /// **具体理由**（存储只返回 <c>Task</c>、拿不到引用），不再笼统地说"handler 未实现"。
    /// 判据逐字跟着换，断言仍然钉的是"明确失败、不冒充成功"。
    /// </remarks>
    private const string ImagePromptUnsupported =
        "session/prompt with inline images is not implemented: the image store returns no attachment reference (N016)";
    private const string NotInitialized = "SDK server is not initialized";
    private const string ShuttingDown = "SDK server is shutting down";
    /// <summary>§613 起 `shutdown` 成功返回空对象。</summary>
    private const string ShutdownEmptyResult = "{}";
    private const string MissingSessionId = "session/prompt requires a string sessionId";
    private const string AlreadyOpen = "SDK session is already open or opening: s";
    private const string WaitNotImplemented = "session/wait handler is not implemented (N016)";
    private const string GetNotImplemented = "working-directory get handler is not implemented (N016)";
    private const string SetNotImplemented = "working-directory set handler is not implemented (N016)";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    /// <summary>
    /// §394 的 recording store 同款，多一个「在批次提交的那一刻把活代理摘掉」的开关：
    /// 上游 <c>server.spec.ts:385</c> 正是先 <c>await vi.waitFor(saveImages)</c>
    /// 再 <c>live = false</c>，然后才 resolve 准入的 Promise。
    /// </summary>
    private sealed class DetachingImageStore(SdkSessionDirectoryStub sessions) : ISdkImageStore
    {
        public List<IReadOnlyList<SdkImageSaveInput>> Batches { get; } = [];

        public bool Detach { get; set; }

        public Task SaveImagesAsync(IReadOnlyList<SdkImageSaveInput> inputs)
        {
            Batches.Add(inputs);
            if (Detach) sessions.Present = false;
            return Task.CompletedTask;
        }
    }

    /// <summary>只让 <c>ResolveCallConfigAsync</c> 有一条可解析路由；不会被真的流调用。</summary>
    private sealed class MinimalAdapter : LlmAdapter
    {
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("unreachable");
    }

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Prompt(params JsonNode?[] blocks)
    {
        var array = new JsonArray();
        foreach (var block in blocks) array.Add(block);
        return new JsonObject { ["sessionId"] = "s", ["contentBlocks"] = array };
    }

    private static JsonObject InlineImage() =>
        new() { ["type"] = "image", ["data"] = "AQ==", ["mimeType"] = "image/png" };

    private static JsonObject SessionOnly(string method) => method switch
    {
        "session/resume" => new JsonObject { ["sessionId"] = "s" },
        "session/wait" => new JsonObject { ["sessionId"] = "s" },
        "session/working-directory/get" => new JsonObject { ["sessionId"] = "s" },
        _ => new JsonObject { ["sessionId"] = "s", ["path"] = "/tmp" },
    };

    private static void Wire(Pair pair, ISdkRequestHandlers handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static async Task<string> FailureAsync(Pair pair, string method, JsonObject parameters)
    {
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync(method, parameters));
        Assert.Equal(-32603, failure.Code);
        return failure.Message;
    }

    private static async Task<string> SuccessAsync(Pair pair) =>
        (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString()
        ?? throw new InvalidOperationException("initialize returned no result");

    /// <summary>跑一个期望成功的请求。</summary>
    /// <param name="pair">已握手的两端。</param>
    /// <param name="method">方法名。</param>
    /// <param name="parameters">参数。</param>
    /// <returns>结果的 JSON 文本。</returns>
    /// <exception cref="InvalidOperationException">请求没有返回结果。</exception>
    private static async Task<string> SuccessAsync(Pair pair, string method, JsonObject parameters) =>
        (await pair.B.RequestAsync(method, parameters))?.ToJsonString()
        ?? throw new InvalidOperationException(method + " returned no result");

    /// <summary>一条已接好线、成功握手过、目录与图片批次都可观察的世界。</summary>
    private static async Task<(Pair Pair, SdkSessionDirectoryStub Sessions, DetachingImageStore Store)> ReadyAsync(
        bool present)
    {
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub { Present = present };
        var store = new DetachingImageStore(sessions);
        Wire(pair, new SdkInitializeHandler(
            new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader(), store));
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        return (pair, sessions, store);
    }

    private static SdkInitializeHandler ColdHandler(
        SdkSessionDirectoryStub sessions, DetachingImageStore store) =>
        new(new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader(), store);

    [Fact]
    public async Task TheEntranceCheckRejectsADetachedAgentBeforeAnyImageAdmission()
    {
        var cold = Pair.Create();
        var sessions = new SdkSessionDirectoryStub { Present = false };
        var store = new DetachingImageStore(sessions);
        Wire(cold, ColdHandler(sessions, store));

        // 未初始化门先赢，连目录都不查（§393 契约不能被本片顶掉）。
        Assert.Equal(NotInitialized, await FailureAsync(cold, "session/prompt", Prompt(InlineImage())));
        Assert.Empty(sessions.Calls);
        Assert.Empty(store.Batches);

        Assert.Equal(ServerInfoJson, await SuccessAsync(cold));

        // 入场检查：只查一次就拒绝，图片准入根本没发生。
        Assert.Equal(Disposed, await FailureAsync(cold, "session/prompt", Prompt(InlineImage())));
        Assert.Equal(["s"], sessions.Calls);
        Assert.Empty(store.Batches);

        // 正对照：同一台 server 把目录翻成「在场」，方向立刻反转，
        // 两道检查都跑过、图片批次也真的提交了一次。
        sessions.Present = true;
        Assert.Equal(ImagePromptUnsupported, await FailureAsync(cold, "session/prompt", Prompt(InlineImage())));
        Assert.Equal(["s", "s", "s"], sessions.Calls);
        Assert.Single(store.Batches);
        cold.Close();

        // shuttingDown 门另起一个世界：shutdown 先置位再 fail-loud，
        // 之后 prompt 必须被门挡下，且门在查目录之前。
        var closing = Pair.Create();
        var closingSessions = new SdkSessionDirectoryStub { Present = false };
        var closingStore = new DetachingImageStore(closingSessions);
        Wire(closing, ColdHandler(closingSessions, closingStore));
        Assert.Equal(ServerInfoJson, await SuccessAsync(closing));
        Assert.Equal(ShutdownEmptyResult, await SuccessAsync(closing, "shutdown", new JsonObject()));
        Assert.Equal(ShuttingDown, await FailureAsync(closing, "session/prompt", Prompt(InlineImage())));
        Assert.Empty(closingSessions.Calls);
        Assert.Empty(closingStore.Batches);
        closing.Close();
    }

    [Fact]
    public async Task ThePostAdmissionRecheckCatchesADetachAcrossTheAsyncBoundary()
    {
        var (pair, sessions, store) = await ReadyAsync(present: true);

        // 入场时仍在场；批次提交的那一刻代理被摘掉 ⇒ 第二道检查必须把它抓住。
        store.Detach = true;
        Assert.Equal(Disposed, await FailureAsync(pair, "session/prompt", Prompt(InlineImage())));
        Assert.Single(store.Batches);
        Assert.Equal(["s", "s"], sessions.Calls);

        // 正对照：关掉翻转，同一批次照常走到 fail-loud，不是「整条链被废掉」。
        store.Detach = false;
        sessions.Present = true;
        Assert.Equal(ImagePromptUnsupported, await FailureAsync(pair, "session/prompt", Prompt(InlineImage())));
        Assert.Equal(2, store.Batches.Count);
        Assert.Equal(["s", "s", "s", "s"], sessions.Calls);
        pair.Close();
    }

    [Fact]
    public async Task EveryPromptConsultsTheDirectoryOnEveryCallRatherThanCachingAtHandshake()
    {
        var (pair, sessions, store) = await ReadyAsync(present: true);

        // ⚠️ 【§609】两次在场检查各查一次（与上游一致）；投递那次取代理不计入
        //    ——它走 `Find`，而判据观察的是在场判断查了几次。
        Assert.NotNull(await SuccessAsync(pair, "session/prompt", Prompt()));
        // ⚠️ 【§612】三次：两次在场检查 + 取代理的 `Find`（详见 `SdkPromptDeliveryTests`）。
        Assert.Equal(["s", "s", "s"], sessions.Calls);
        Assert.Empty(store.Batches);

        // 翻成缺席再翻回来：每次都当场查，不是握手时把结果缓存下来。
        sessions.Present = false;
        Assert.Equal(Disposed, await FailureAsync(pair, "session/prompt", Prompt()));
        // ⚠️ 【§612】缺席档只多记 1 次：入口 `RequireLiveAgent` 先抛，
        //    准入后的第二次检查与取代理的 `Find` 都没走到。
        Assert.Equal(["s", "s", "s", "s"], sessions.Calls);

        sessions.Present = true;
        // 【§609】纯文本 prompt 现在会真的投递 ⇒ 这一步从"fail-loud"变成"成功"。
        Assert.NotNull(await SuccessAsync(pair, "session/prompt", Prompt()));
        // ⚠️ 【§612】第三次成功投递再记 3 次 ⇒ 累计 7。
        Assert.Equal(["s", "s", "s", "s", "s", "s", "s"], sessions.Calls);
        Assert.Empty(store.Batches);
        pair.Close();
    }

    [Fact]
    public async Task OnlyThePromptMethodIsReroutedToTheLiveAgentChecks()
    {
        var (pair, sessions, _) = await ReadyAsync(present: true);

        // 同一张目录的既有消费者方向都不变：set 根本不查目录（§407）。
        // ⚠️ 【§612】`wait` 在场档现在**成功**（退化实现），但它仍然不读目录。
        Assert.Equal("{}", await SuccessAsync(pair, "session/wait", SessionOnly("session/wait")));
        Assert.Equal(AlreadyOpen,
            await FailureAsync(pair, "session/resume", SessionOnly("session/resume")));
        Assert.Equal(GetNotImplemented,
            await FailureAsync(pair, "session/working-directory/get",
                SessionOnly("session/working-directory/get")));
        Assert.Equal(SetNotImplemented,
            await FailureAsync(pair, "session/working-directory/set",
                SessionOnly("session/working-directory/set")));
        // ⚠️ 【§612】按实测：`wait` 成功记 2 次（入口 `Find` + 结尾 `RequireLiveAgent`），
        //    `resume`／`get`／`set` 各 1 次 ⇒ 5。**四格各走不同分支，没有平凡绿。**
        Assert.Equal(["s", "s", "s", "s", "s"], sessions.Calls);

        // 正对照：这一台 server 的 prompt 确实查了两次，否则上面全是平凡绿。
        // 【§609】纯文本 prompt 现在会真的投递 ⇒ 这一步从"fail-loud"变成"成功"。
        Assert.NotNull(await SuccessAsync(pair, "session/prompt", Prompt()));
        // ⚠️ 【§612】再加一次成功投递的 3 次 ⇒ 8。
        Assert.Equal(["s", "s", "s", "s", "s", "s", "s", "s"], sessions.Calls);
        pair.Close();
    }

    [Fact]
    public async Task TheHostEntryWiresTheRegistryBackedDirectoryForPrompt()
    {
        // 宿主装配根：CreateHandlers 必须注入读 AgentRegistry 的真目录，而不是跳过接线。
        var ctx = new Context();
        var llm = new LlmRuntime(ctx);
        llm.RegisterAdapter(["mock"], new MinimalAdapter());
        _ = new AgentRegistry(ctx);

        var pair = Pair.Create();
        Wire(pair, SdkServer.CreateHandlers(ctx));
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));

        // 空表 ⇒ 入场检查缺席 ⇒ 逐字上游消息。
        Assert.Equal(Disposed, await FailureAsync(pair, "session/prompt", Prompt()));

        // sessionId 是必填的：畸形帧 fail-loud，不允许「缺省跳过校验」。
        Assert.Equal(MissingSessionId, await FailureAsync(
            pair, "session/prompt", new JsonObject { ["contentBlocks"] = new JsonArray() }));

        // 正对照：直接构造 handler、注入「在场」替身 ⇒ 真的走到 not implemented，
        // 证明上面那句 disposed 来自空表，而不是所有 prompt 都恒抛同一句。
        var (known, _, _) = await ReadyAsync(present: true);
        Assert.NotNull(await SuccessAsync(known, "session/prompt", Prompt()));

        pair.Close();
        known.Close();
        await ctx.Fiber.DisposeAsync();
    }
}
