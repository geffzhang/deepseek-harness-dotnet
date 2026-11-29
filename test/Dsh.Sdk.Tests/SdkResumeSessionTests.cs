using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §401：上游 `packages/sdk/server/src/server.ts:226-227` 的
/// `if (this.sessions.has(sessionId) || this.sessionCreations.has(sessionId))
/// throw new Error('SDK session is already open or opening: ' + sessionId)` 的
/// **第一半**（`sessions.has`）。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **第二半刻意不落**：`sessionCreations` 由上游 `openSession` 填充，而本仓
/// `openSession`／`getOrCreateSession`／`createSession` 仍是 `N016` 的 `gap`，
/// `src` 里没有任何「正在创建会话」的写入点。硬加一张必填接缝只会得到
/// 「宿主注入恒空表、非空档全靠夹具」的类型面孤岛（§389／§356）。
/// 上游唯一判据 `resume.spec.ts:144` 命中的正是那一半（把
/// `sessionPersistence.open` 卡在 gate 上），所以本片改钉第一半的等价后果；
/// 形状差见 `N022`。
/// </para>
/// <para>
/// ⚠️ **方向相反是这一格的牙齿**：§400 的 `wait` 查到**缺席**就拒绝、在场才继续；
/// `resume` 查到**在场**就拒绝、缺席才继续。两张表其实是同一张，
/// 只用一档判据会让「两个方法共用同一个恒真分支」也全绿 ⇒ 本片把
/// 在场／缺席两档各自跑完，并在**同一台 server** 上逐位对比四个后果。
/// </para>
/// <para>
/// ⚠️ 期望值只抄上游字面量整句，不引用生产常量；每条都走帧层真入口
/// （`JsonRpcLineTransport.OnRequest` → `SdkRequestDispatcher` → handler）。
/// 在场档**照旧** `NotSupportedException` fail-loud（缺席档才走到），
/// 绝不返回 `{}` 冒充恢复完成；不造完整 `IAgent` 替身（§198）。
/// </para>
/// </remarks>
public sealed class SdkResumeSessionTests
{
    private const string AlreadyOpen = "SDK session is already open or opening: s";
    private const string ResumeNotImplemented = "session/resume handler is not implemented (N016)";
    private const string ResumeNoFactory = "no agent factory registered (load an agent-loop plugin)";
    private const string UnknownSession = "unknown SDK session: s";
    private const string NotInitialized = "SDK server is not initialized";
    private const string ShuttingDown = "SDK server is shutting down";
    /// <summary>§613 起 `shutdown` 成功返回空对象。</summary>
    private const string ShutdownEmptyResult = "{}";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Resume() => new() { ["sessionId"] = "s" };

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

    /// <summary>一条已接好线、成功握手过、目录按 <paramref name="present"/> 分档的世界。</summary>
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
    public async Task AKnownSessionIsRejectedWithTheUpstreamAlreadyOpenMessage()
    {
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub { Present = true };
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        // 闸门必须先赢：未 initialize 时不会去查目录（§393 的既有断言逐字不改）。
        Assert.Equal(NotInitialized, await FailureAsync(pair, "session/resume", Resume()));
        Assert.Empty(sessions.Calls);

        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        Assert.Equal(AlreadyOpen, await FailureAsync(pair, "session/resume", Resume()));
        Assert.Equal(["s"], sessions.Calls);

        // 正对照：把同一台 server 的目录翻成「缺席」，方向立刻反转到 fail-loud，
        // 而不是「整条 resume 被废掉」或「所有 resume 恒抛同一句」。
        sessions.Present = false;
        Assert.Equal(ResumeNotImplemented, await FailureAsync(pair, "session/resume", Resume()));
        Assert.Equal(["s", "s"], sessions.Calls);
        pair.Close();
    }

    [Fact]
    public async Task AnAbsentSessionReachesTheNotImplementedBranchWithoutReturningAnEmptyResult()
    {
        var (absent, sessions) = await ReadyAsync(present: false);

        // 不是 `already open or opening`，也不是静默返回 `{}` 冒充恢复完成。
        Assert.Equal(ResumeNotImplemented, await FailureAsync(absent, "session/resume", Resume()));
        Assert.Equal(["s"], sessions.Calls);

        // 独立世界正对照：另一台目录里确实有这条会话的 server 走上游逐字消息。
        var (known, _) = await ReadyAsync(present: true);
        Assert.Equal(AlreadyOpen, await FailureAsync(known, "session/resume", Resume()));

        absent.Close();
        known.Close();
    }

    [Fact]
    public async Task ResumeAndWaitReadTheSameDirectoryInOppositeDirections()
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);

        // 在场档：同一台 server 上 resume 拒绝、wait **成功**（§612 退化实现返回空对象）。
        var (present, presentSessions) = await ReadyAsync(present: true);
        rows["present:resume"] = await FailureAsync(present, "session/resume", Resume());
        rows["present:wait"] = await SuccessAsync(present, "session/wait", Wait());
        // ⚠️ 【§612】wait 成功记 3 次（入口 `Find` + 两次 `RequireLiveAgent`）。
        Assert.Equal(["s", "s", "s", "s"], presentSessions.Calls);

        // 缺席档：方向同时反转 —— resume 放行到 fail-loud、wait 拒绝。
        var (absent, absentSessions) = await ReadyAsync(present: false);
        rows["absent:resume"] = await FailureAsync(absent, "session/resume", Resume());
        rows["absent:wait"] = await FailureAsync(absent, "session/wait", Wait());
        Assert.Equal(["s", "s"], absentSessions.Calls);

        // 逐位钉四个后果：两条方法各自跨档相反，同一档内两条方法也彼此不同。
        // 「把 wait 的准入方向搬给 resume」或「两个方法共用一个恒真分支」都会红。
        Assert.Equal(AlreadyOpen, rows["present:resume"]);
        // ⚠️ 【§612】`present:wait` 现在是**成功结果**（`{}`），不再是"未实现"。
        //    它与 `absent:wait` 仍然彼此不同（后者是 `unknown SDK session`）。
        Assert.Equal("{}", rows["present:wait"]);
        Assert.Equal(ResumeNotImplemented, rows["absent:resume"]);
        Assert.Equal(UnknownSession, rows["absent:wait"]);
        Assert.NotEqual(rows["present:resume"], rows["absent:resume"]);
        Assert.NotEqual(rows["present:wait"], rows["absent:wait"]);
        Assert.NotEqual(rows["present:resume"], rows["present:wait"]);
        Assert.NotEqual(rows["absent:resume"], rows["absent:wait"]);

        // 「只有这一遍才走的后果」跨片保持：§398 的 shuttingDown 门仍在准入之前，
        // §400 的 wait 例外仍成立，且被门挡下的 resume 不会去查目录。
        Assert.Equal(ShutdownEmptyResult, await SuccessAsync(present, "shutdown", new JsonObject()));
        Assert.Equal(ShuttingDown, await FailureAsync(present, "session/resume", Resume()));
        // 累计 4：`present:resume` 1 次、`present:wait` 3 次（§612 成功档）。
        // 被门挡下的那次 `resume` **一次都没查目录**——这才是这条断言的用意。
        Assert.Equal(["s", "s", "s", "s"], presentSessions.Calls);
        // ⚠️ 【§612】`wait` 仍不受 shuttingDown 门影响：shutdown 之后照旧成功（再记 3 次）。
        Assert.Equal("{}", await SuccessAsync(present, "session/wait", Wait()));
        Assert.Equal(["s", "s", "s", "s", "s", "s", "s"], presentSessions.Calls);

        present.Close();
        absent.Close();
    }

    [Fact]
    public async Task TheHostEntryWiresTheRegistryBackedDirectoryForResume()
    {
        // 宿主装配根：SdkServer.CreateHandlers 必须把 §400 那张生产目录也接到 resume 上。
        var ctx = new Context();
        var llm = new LlmRuntime(ctx);
        llm.RegisterAdapter(["mock"], new MinimalAdapter());
        _ = new AgentRegistry(ctx);

        var pair = Pair.Create();
        Wire(pair, SdkServer.CreateHandlers(ctx));
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));

        // 空表档：resume 缺席 ⇒ fail-loud，不是 `already open`；
        // 同一台 server 的 wait 仍走 §400 的 unknown（方向相反，真入口不被顶掉）。
        Assert.Equal(ResumeNoFactory, await FailureAsync(pair, "session/resume", Resume()));
        Assert.Equal(UnknownSession, await FailureAsync(pair, "session/wait", Wait()));

        // 正对照：直接构造 handler、注入「在场」替身 ⇒ resume 走 already open。
        // 证明上面的 fail-loud 是宿主目录真的接上了，不是「所有 resume 恒抛同一句」。
        var (known, _) = await ReadyAsync(present: true);
        Assert.Equal(AlreadyOpen, await FailureAsync(known, "session/resume", Resume()));

        pair.Close();
        known.Close();
    }
}
