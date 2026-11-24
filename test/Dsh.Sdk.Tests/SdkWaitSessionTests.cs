using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §400：上游 `packages/sdk/server/src/server.ts:242-243` 的
/// `const rec = this.sessions.get(params.sessionId)` →
/// `if (rec === undefined) throw new Error('unknown SDK session: ' + params.sessionId)`，
/// 判据见 `server.spec.ts:154`／`:174`。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **结构恒真的破法**：表恒空时只判「找不到」会让裸夹具也绿。所以本片用
/// <see cref="SdkSessionDirectoryStub"/> 把**未知／已知两档各自跑完并对比**，
/// 再配独立世界正对照；`unknown SDK session` 与 `is not implemented (N016)` 方向必须相反。
/// </para>
/// <para>
/// ⚠️ **不造完整 `IAgent` 替身**（§198「换落点不补夹具」）：`AgentRegistry.Register`
/// 会走 `AnnounceAsync`，需要一整套 `IAgent` 成员。生产目录的「已知会话」档改由
/// 注入的 stub 覆盖；生产实现 <see cref="AgentRegistrySessionDirectory"/> 由
/// <see cref="SdkServer.CreateHandlers(Dsh.Cordis.Context, ISdkImageStore?)"/> 装配，
/// T53 走那个真入口钉住它没被跳过。
/// </para>
/// <para>
/// ⚠️ **【§416 时效标注】** 按 §337 保留上一段作历史：本片的断言逐字未改，
/// 但「生产目录的已知会话档只能由 stub 覆盖」这句已由 §416 补上另一半 ——
/// `SdkRegistryBackedDirectoryTests` 五条判据用同形轻量 `IAgent` 替身
/// 真注册进 `AgentRegistry`，在同一个 `SdkServer.CreateHandlers` 真入口上
/// 钉住空表／在场／摘除三档与多个 id 的逐位映射。
/// §400 禁的是 **`IAgent` 的生产替身**，不是测试侧替身；
/// §415 证伪后本片按「旧判断被证伪后回头重判它压住的其它族」回头落这一族。
/// </para>
/// <para>
/// ⚠️ **绝不返回 `{}` 冒充 `wait` 完成**：上游随后还要 `agent.whenIdle()` 与
/// `subagents.waitForChildren`，那些仍是 `N016` 的 `gap`；在场档照旧 fail-loud。
/// 期望值只抄上游字面量整句，不引用生产常量。
/// </para>
/// </remarks>
public sealed class SdkWaitSessionTests
{
    private const string UnknownSession = "unknown SDK session: s";
    /// <summary>§612 起 `wait` 在场档**成功返回空对象**（退化实现），不再是"未实现"。</summary>
    /// <remarks>
    /// <b>⚠️ 这个常量换过。</b> 上游的 `wait` 循环里有 `subagents.waitForChildren` 那一步，
    /// 本仓没有子代理运行时 ⇒ 那一步按"空集"处理、立即返回"没有孩子"。
    /// 所以"在场 + 空闲"现在是一个**成功的结果**，不是一条 fail-loud。
    /// </remarks>
    private const string WaitEmptyResult = "{}";
    private const string NotInitialized = "SDK server is not initialized";
    private const string ShuttingDown = "SDK server is shutting down";
    private const string ShutdownNotImplemented = "shutdown handler is not implemented (N016)";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Wait() => new() { ["sessionId"] = "s" };

    private static void Wire(Pair pair, ISdkRequestHandlers handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static async Task<string> FailureAsync(Pair pair, string method, JsonObject? parameters)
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
    private static async Task<string> SuccessAsync(Pair pair, string method, JsonObject parameters) =>
        (await pair.B.RequestAsync(method, parameters))?.ToJsonString()
        ?? throw new InvalidOperationException(method + " returned no result");

    /// <summary>一条已接好线、且成功握手过的世界。</summary>
    private static async Task<(Pair Pair, SdkSessionDirectoryStub Sessions)> ReadyAsync(bool present)
    {
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub { Present = present };
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader());
        Wire(pair, handler);
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        return (pair, sessions);
    }

    /// <summary>只让 `ResolveCallConfigAsync` 有一条可解析路由；不会被真的流调用。</summary>
    private sealed class MinimalAdapter : LlmAdapter
    {
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("unreachable");
    }

    [Fact]
    public async Task AnUnknownSessionIsRejectedWithTheUpstreamMessage()
    {
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub { Present = false };
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        // 闸门必须先赢：未 initialize 时不会去查目录。
        Assert.Equal(NotInitialized, await FailureAsync(pair, "session/wait", Wait()));
        Assert.Empty(sessions.Calls);

        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Wait()));
        Assert.Equal(["s"], sessions.Calls);

        // 正对照：把同一台 server 的目录翻成「在场」，方向立刻反转到**成功**，
        // 而不是「整条 wait 被废掉」（§612：在场 + 空闲 ⇒ 返回空对象）。
        sessions.Present = true;
        Assert.Equal(WaitEmptyResult, await SuccessAsync(pair, "session/wait", Wait()));
        // ⚠️ 【§612】一次成功的 wait 查 **3** 次目录：入口 `Find` 取代理、
        //    两次 `RequireLiveAgent`（`whenIdle` 之前与之后各一次，与上游同形）。
        Assert.Equal(["s", "s", "s", "s"], sessions.Calls);
        pair.Close();
    }

    [Fact]
    public async Task AKnownIdleSessionReturnsTheEmptyResult()
    {
        var (known, sessions) = await ReadyAsync(present: true);

        // ⚠️ 【§612】在场 + 空闲 ⇒ **成功返回 `{}`**（上游 `wait` 的返回值形状）。
        //    这不是"静默返回"：上游在四个条件同时成立时返回的正是空对象。
        //    与下面那个"缺席档仍走上游逐字消息"的正对照一起，钉住"两端方向相反"。
        Assert.Equal(WaitEmptyResult, await SuccessAsync(known, "session/wait", Wait()));
        // ⚠️ 【§612】3 次：入口 `Find` + 两次 `RequireLiveAgent`。
        Assert.Equal(["s", "s", "s"], sessions.Calls);

        // 独立世界正对照：另一台目录里没有这条会话的 server 仍走上游逐字消息。
        var (unknown, _) = await ReadyAsync(present: false);
        Assert.Equal(UnknownSession, await FailureAsync(unknown, "session/wait", Wait()));

        known.Close();
        unknown.Close();
    }

    [Fact]
    public async Task WaitIsStillExemptFromTheShutdownGateButTheLookupStillRuns()
    {
        // §398 的例外：wait 没有 shuttingDown 门；本片新增的准入也不能被它抢先。
        var (absent, _) = await ReadyAsync(present: false);
        Assert.Equal(
            ShutdownNotImplemented,
            await FailureAsync(absent, "shutdown", new JsonObject()));
        Assert.Equal(UnknownSession, await FailureAsync(absent, "session/wait", Wait()));

        var (present, _) = await ReadyAsync(present: true);
        Assert.Equal(
            ShutdownNotImplemented,
            await FailureAsync(present, "shutdown", new JsonObject()));
        // ⚠️ 【§612】`wait` 仍然**没有** shuttingDown 门：shutdown 之后照旧能等到空结果。
        //    这正是 §398 那个例外的后果——给它补一道门会让这条红。
        Assert.Equal(WaitEmptyResult, await SuccessAsync(present, "session/wait", Wait()));

        // 对照：§398 那四个有门的方法在 shutdown 之后仍走 `shutting down`。
        Assert.Equal(
            ShuttingDown,
            await FailureAsync(present, "session/resume", new JsonObject { ["sessionId"] = "s" }));

        absent.Close();
        present.Close();
    }

    [Fact]
    public async Task TheHostEntryWiresTheRegistryBackedDirectory()
    {
        // 宿主装配根：SdkServer.CreateHandlers 必须注入真目录，而不是跳过 wait 的准入。
        var ctx = new Context();
        var llm = new LlmRuntime(ctx);
        llm.RegisterAdapter(["mock"], new MinimalAdapter());
        _ = new AgentRegistry(ctx);

        var bare = new Context();
        var bareDirectory = new AgentRegistrySessionDirectory(bare);
        Assert.False(bareDirectory.Has("s")); // 服务缺席时返回 false、不抛
        Assert.False(new AgentRegistrySessionDirectory(ctx).Has("s")); // 服务在场但表为空

        var pair = Pair.Create();
        Wire(pair, SdkServer.CreateHandlers(ctx));
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Wait()));

        // 正对照：直接构造 handler、注入「在场」替身 ⇒ **成功返回空对象**，
        // 证明上面那条 `unknown` 是宿主目录真的接上了，不是所有 wait 都恒抛同一句。
        var (known, _) = await ReadyAsync(present: true);
        Assert.Equal(WaitEmptyResult, await SuccessAsync(known, "session/wait", Wait()));

        pair.Close();
        known.Close();
        await ctx.Fiber.DisposeAsync();
        await bare.Fiber.DisposeAsync();
    }
}
