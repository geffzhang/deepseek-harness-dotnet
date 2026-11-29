using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是类名，替身的属性类型必须用别名消歧（CS0118，§411/§415 同款）。
using SessionEntity = Dsh.Session.Session;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §416：把 §400 的「生产目录在场档」从**注入 stub** 升级成
/// **真 <see cref="AgentRegistry"/>**，在 <c>SdkServer.CreateHandlers(ctx)</c>
/// 宿主真入口上逐格钉住。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么这一族此前从未落过：</b>§400:45915 与
/// <c>SdkWaitSessionTests.cs</c> 头部都写「<c>AgentRegistry.Register(IAgent)</c>
/// 要完整 <c>IAgent</c> 替身、按 §198 不补夹具」，于是 T50／T51／T53／T54／T57／
/// T62／T63／T67 的「已知会话」档全部由注入的 <c>SdkSessionDirectoryStub</c> 覆盖，
/// 四个宿主真入口只跑过**空表档**。<b>§415 已把这个前提证伪</b>：上游
/// <c>server.spec.ts:465</c> 自己用 <c>Pick&lt;Agent,'id'|'session'&gt; as Agent</c>
/// 部分替身，本仓 <c>test/</c> 已有三份同形轻量 <c>TestAgent : IAgent</c>，
/// 且 <c>Dsh.Sdk.csproj</c> 自 §400 起就引用 <c>Dsh.AgentLoop</c>。
/// ⚠️ §400 禁的是 <c>IAgent</c> 的**生产**替身，那条判据没被推翻；
/// 被推翻的是「因此连真注册表的在场档都不能在真入口判」这个推论。
/// </para>
/// <para>
/// <b>⚠️ 全部走真入口</b> <c>JsonRpcLineTransport.OnRequest</c> →
/// <c>SdkRequestDispatcher</c> → <c>SdkServer.CreateHandlers(ctx)</c> →
/// <c>AgentRegistrySessionDirectory.Has</c> → <c>AgentRegistry.Get</c>。
/// 夹具只负责注册／摘除真条目，不接管任何被判行为、不注入任何 stub。
/// 每条判据先成功 <c>initialize</c>（§393 的闸门），再按
/// 「空表 → 真表在场 → 摘除」三档各自跑完并对比（§198「属性组合 ≠ 固定单点」）。
/// </para>
/// <para>
/// <b>替身形状</b>：与 <c>Dsh.AgentLoop.Tests/AgentStubs.cs</c>／
/// <c>Dsh.Approval.Tests/Harness.cs</c>／
/// <c>Dsh.Session.CheckpointPolicy.Tests/Stubs.cs</c> 三份既有件同形 ——
/// 只有 <c>Id</c>／<c>Session</c> 为真，其余成员一律抛。
/// ⚠️ 与 §415 的 <c>StatusAgent</c> 不同，这里 <c>Id</c> 必须等于
/// <c>Session.Id</c>：<c>AgentRegistry.Enter</c> 逐字校验两者一致
/// （<c>AgentRegistry.cs:437-443</c>），这是注册表自己的约束，不是夹具妥协。
/// </para>
/// <para>
/// <b>形状差</b>：上游 <c>this.sessions</c> 装的是 <c>SessionRecord</c>
/// （含 <c>handle.agent</c>），本仓按 <c>AgentRegistry</c> 的活条目回答
/// 「在不在表里」；<c>whenIdle</c>／<c>subagents.waitForChildren</c> 与
/// 六个 handler 的业务实现仍是 <c>N016</c> 的 <c>gap</c>。
/// 本片 <c>src</c> **行为 0 改动**，只按 §337 追加时效标注。
/// </para>
/// </remarks>
public sealed class SdkRegistryBackedDirectoryTests
{
    private const string UnknownSession = "unknown SDK session: s";
    /// <summary>§612 起 `wait` 在场档返回空对象（退化实现）。</summary>
    private const string WaitEmptyResult = "{}";
    private const string AlreadyOpen = "SDK session is already open or opening: s";
    private const string ResumeNotImplemented = "session/resume handler is not implemented (N016)";
    // 生产工厂接了真 opener 后，空表档到达的是 AgentRegistry 的 fail-loud，而不是"未接线"那句。
    private const string ResumeNoFactory = "no agent factory registered (load an agent-loop plugin)";
    private const string Disposed = "session agent was disposed outside the server: s";
    private const string PromptRequiresAnAttachmentReference =
        "session/prompt content block type \"file\" requires an attachment reference that this host's store cannot return";
    private const string GetNotImplemented = "working-directory get handler is not implemented (N016)";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    /// <summary>上游 <c>server.spec.ts:465</c> 那份部分替身的同形副本（Id 与 Session.Id 同源）。</summary>
    private sealed class RegistryAgent(string id, Context ctx) : IAgent
    {
        public SessionId Id { get; } = new(id);

        public AgentOptions Options =>
            throw new NotSupportedException("the session directory never reads agent options");

        public SessionEntity Session { get; } = SessionEntity.Create(new SessionId(id));

        public IInbox Inbox =>
            throw new NotSupportedException("the session directory never reads the inbox");

        /// <summary>§612 起 `session/wait` 会读它判是否静止。</summary>
        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = ctx;

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("the session directory never cancels an agent");

        /// <summary>§612 起 `session/wait` 会真的调它；这个替身一直"已空闲"。</summary>
        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("the session directory never runs maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("the session directory never sends input");

        /// <summary>被投进来的消息（§609 起 `session/prompt` 会真的调它）。</summary>
        public List<UserMessage> Followed { get; } = [];

        public void Followup(UserMessage message) => Followed.Add(message);

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("the session directory never steers an agent");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("the session directory never injects input");
    }

    /// <summary>只让 <c>ResolveCallConfigAsync</c> 有一条可解析路由；不会被真的流调用。</summary>
    private sealed class MinimalAdapter : LlmAdapter
    {
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("unreachable");
    }

    private static string Unknown(string id) => "unknown SDK session: " + id;

    private static string Already(string id) => "SDK session is already open or opening: " + id;

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Parameters(string id) => new() { ["sessionId"] = id };

    private static JsonObject Prompt(string id) =>
        new() { ["sessionId"] = id, ["contentBlocks"] = new JsonArray() };

    /// <summary>跑一个期望成功的请求。</summary>
    /// <param name="pair">已握手的两端。</param>
    /// <param name="method">方法名。</param>
    /// <param name="parameters">参数。</param>
    /// <returns>结果的 JSON 文本。</returns>
    private static async Task<string> SuccessAsync(Pair pair, string method, JsonObject parameters) =>
        (await pair.B.RequestAsync(method, parameters))?.ToJsonString()
        ?? throw new InvalidOperationException(method + " returned no result");

    private static async Task<string> FailureAsync(Pair pair, string method, JsonObject parameters)
    {
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync(method, parameters));
        Assert.Equal(-32603, failure.Code);
        return failure.Message;
    }

    /// <summary>已接好线、成功握手过的世界；<c>withRegistry: false</c> 供晚挂载格使用。</summary>
    private static async Task<(Context Ctx, AgentRegistry? Registry, Pair Pair)> ReadyAsync(
        bool withRegistry = true)
    {
        var ctx = new Context();
        var llm = new LlmRuntime(ctx);
        llm.RegisterAdapter(["mock"], new MinimalAdapter());
        AgentRegistry? registry = withRegistry ? new AgentRegistry(ctx) : null;

        var pair = Pair.Create();
        var dispatcher = new SdkRequestDispatcher(SdkServer.CreateHandlers(ctx));
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString()
            ?? throw new InvalidOperationException("initialize returned no result"));
        return (ctx, registry, pair);
    }

    [Fact]
    public async Task TheRealRegistryInvertsWaitAndResumeAcrossEmptyPresentAndDetached()
    {
        var (ctx, registry, pair) = await ReadyAsync();
        try
        {
            // 空表档：wait 拒、resume 放行到 fail-loud（同一台 server 上方向相反）。
            Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Parameters("s")));
            Assert.Equal(ResumeNoFactory, await FailureAsync(pair, "session/resume", Parameters("s")));

            // 真注册表在场档：两个 handler 一起反转，逐字各钉自己的消息。
            var handle = registry!.Register(new RegistryAgent("s", ctx));
            Assert.Equal(WaitEmptyResult, await SuccessAsync(pair, "session/wait", Parameters("s")));
            Assert.Equal(AlreadyOpen, await FailureAsync(pair, "session/resume", Parameters("s")));

            // 摘除后两条都回退；只有「目录真的读活表」才可能三档都成立。
            handle.Dispose();
            Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Parameters("s")));
            Assert.Equal(ResumeNoFactory, await FailureAsync(pair, "session/resume", Parameters("s")));
        }
        finally
        {
            pair.Close();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TheDirectoryConsultsTheLiveRegistryOnEveryCallRatherThanCachingItsResult()
    {
        var (ctx, registry, pair) = await ReadyAsync();
        try
        {
            var first = registry!.Register(new RegistryAgent("s", ctx));
            Assert.Equal(WaitEmptyResult, await SuccessAsync(pair, "session/wait", Parameters("s")));

            first.Dispose();
            Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Parameters("s")));

            // 换一个 id 重新注册：旧 id 必须留在缺席档，新 id 才在场。
            var second = registry.Register(new RegistryAgent("t", ctx));
            Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Parameters("s")));
            Assert.Equal(WaitEmptyResult, await SuccessAsync(pair, "session/wait", Parameters("t")));

            second.Dispose();
            Assert.Equal(Unknown("t"), await FailureAsync(pair, "session/wait", Parameters("t")));
        }
        finally
        {
            pair.Close();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TwoRegisteredIdsMapVerbatimAndAnUnregisteredIdStaysAbsent()
    {
        var (ctx, registry, pair) = await ReadyAsync();
        try
        {
            using var first = registry!.Register(new RegistryAgent("s", ctx));
            using var second = registry.Register(new RegistryAgent("t", ctx));

            // 逐位钉三个 id 的后果，避免「恒用第一个 id」或「表非空就恒 true」也全绿。
            //
            // ⚠️ 【§612】`wait` 在场档现在**成功**、缺席档仍拒 ⇒ 两档类型不同，
            //    所以这一档记"成功/失败"的描述，而不是统一取消息。
            var waits = new List<string>();
            foreach (var id in new[] { "s", "t", "u" })
            {
                try
                {
                    waits.Add("ok:" + ((await pair.B.RequestAsync("session/wait", Parameters(id)))
                        ?.ToJsonString() ?? "<null>"));
                }
                catch (JsonRpcResponseError failure)
                {
                    waits.Add("err:" + failure.Message);
                }
            }
            Assert.Equal(
                ["ok:{}", "ok:{}", "err:" + Unknown("u")],
                waits);

            // 换序再跑 resume：already open 消息里带的必须是各自的 id。
            var resumes = new List<string>();
            foreach (var id in new[] { "t", "s", "u" })
            {
                resumes.Add(await FailureAsync(pair, "session/resume", Parameters(id)));
            }
            Assert.Equal(
                [Already("t"), Already("s"), ResumeNoFactory],
                resumes);
        }
        finally
        {
            pair.Close();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TheSameRealRegistryGatesPromptAndGetWithTheirOwnVerbatimConsequences()
    {
        var (ctx, registry, pair) = await ReadyAsync();
        try
        {
            // 空表档：§408 的活代理入场检查与 §407 的 get 准入，各自逐字不同。
            Assert.Equal(Disposed, await FailureAsync(pair, "session/prompt", Prompt("s")));
            Assert.Equal(
                UnknownSession,
                await FailureAsync(pair, "session/working-directory/get", Parameters("s")));

            var handle = registry!.Register(new RegistryAgent("s", ctx));
            // 【§609】纯文本 prompt 现在会真的投递 ⇒ 这一步从 fail-loud 变成成功。
            var delivered = (await pair.B.RequestAsync("session/prompt", Prompt("s")))?.ToJsonString();
            Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
            Assert.Equal(
                GetNotImplemented,
                await FailureAsync(pair, "session/working-directory/get", Parameters("s")));

            handle.Dispose();
            Assert.Equal(Disposed, await FailureAsync(pair, "session/prompt", Prompt("s")));
            Assert.Equal(
                UnknownSession,
                await FailureAsync(pair, "session/working-directory/get", Parameters("s")));
        }
        finally
        {
            pair.Close();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ARegistryServiceMountedAfterHandlerAssemblyIsSeenImmediately()
    {
        // 装配 handler 时 `agents` 服务还没挂：目录不能把「服务引用」缓存下来。
        var (ctx, _, pair) = await ReadyAsync(withRegistry: false);
        try
        {
            Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Parameters("s")));

            var registry = new AgentRegistry(ctx);
            Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Parameters("s")));

            using var handle = registry.Register(new RegistryAgent("s", ctx));
            Assert.Equal(WaitEmptyResult, await SuccessAsync(pair, "session/wait", Parameters("s")));
        }
        finally
        {
            pair.Close();
            await ctx.Fiber.DisposeAsync();
        }
    }
}
