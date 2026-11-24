namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;

/// <summary>
/// §407：上游 <c>packages/sdk/server/src/server.ts:270-273</c> 的
/// <c>getWorkingDirectory</c> → <c>{ cwd: await this.ctx.workingDirectory.ensure(agent) }</c>，
/// 判据见 <c>tests/server.spec.ts:191-209</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落「在场档读取」。</b> 上游 <c>ensure</c> 要查目录存在性并恢复
/// （<c>working-directory/src/index.ts:134-152</c>），本仓缺 <c>fs.resolve/stat</c>；
/// 上游对未知 id 会 <c>openSession</c> 创建会话，本仓缺恢复流程。两处形状差写在
/// <c>N026</c>，本片**不冒充整条 handler 已实现**：服务没挂载时照旧 fail-loud，
/// 绝不返回 <c>{}</c>。§401 那句「<c>get</c> 经 <c>openSession</c>，同一缺口」
/// 由此被证伪——在场档根本不需要 <c>openSession</c>。
/// </para>
/// <para>
/// <b>判重（§198，判据单位＝观察点）。</b> §400 的 <c>wait</c> 准入、§401 的
/// <c>resume</c> 准入、§393 的未初始化闸门、§398 的 shuttingDown 门都判过各自那格；
/// 本片不重报，只把「<c>get</c> 这一格现在真的读了目录」钉成可观察后果。
/// 「目录来自投影状态而不是会话头」已由 §405 的
/// <c>WorkingDirectoryContextTests</c> 判过，这里不虚增。
/// </para>
/// <para>
/// <b>期望值全部硬编码、每条否定档配成功档正对照。</b> 只判「抛了／没读到」
/// 时「整个 handler 被废掉」也全绿 ⇒ 在场档必须真的给出逐字 <c>{"cwd":...}</c>。
/// </para>
/// </remarks>
public sealed class SdkGetWorkingDirectoryTests
{
    private const string UnknownSession = "unknown SDK session: s";
    private const string GetNotImplemented = "working-directory get handler is not implemented (N016)";
    private const string SetNotImplemented = "working-directory set handler is not implemented (N016)";
    private const string NotInitialized = "SDK server is not initialized";
    private const string ShuttingDown = "SDK server is shutting down";
    /// <summary>§613 起 `shutdown` 成功返回空对象。</summary>
    private const string ShutdownEmptyResult = "{}";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Get() => new() { ["sessionId"] = "s" };

    private static JsonObject Set() => new() { ["sessionId"] = "s", ["path"] = "/tmp" };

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

    private static async Task<string> ResultAsync(Pair pair, string method, JsonObject parameters) =>
        (await pair.B.RequestAsync(method, parameters))?.ToJsonString()
        ?? throw new InvalidOperationException(method + " returned no result");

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

    /// <summary>一条已接好线、成功握手过、且目录与读取器都可观察的世界。</summary>
    /// <param name="present">会话在不在表里。</param>
    /// <param name="directory">读取器这一档给出的目录；<see langword="null"/> 表示服务没挂载。</param>
    /// <returns>线、目录替身与读取器替身。</returns>
    private static async Task<(Pair Pair, SdkSessionDirectoryStub Sessions, RecordingWorkingDirectoryReader Reader)> ReadyAsync(
        bool present,
        string? directory)
    {
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub { Present = present };
        var reader = new RecordingWorkingDirectoryReader(directory);
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), sessions, reader);
        Wire(pair, handler);
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        return (pair, sessions, reader);
    }

    /// <summary>只让 <c>ResolveCallConfigAsync</c> 有一条可解析路由；不会被真的流调用。</summary>
    private sealed class MinimalAdapter : LlmAdapter
    {
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("unreachable");
    }

    [Fact]
    public async Task AnUnknownSessionIsRejectedBeforeTheReaderIsConsulted()
    {
        var pair = Pair.Create();
        var sessions = new SdkSessionDirectoryStub { Present = false };
        var reader = new RecordingWorkingDirectoryReader("/origin/project");
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), sessions, reader);
        Wire(pair, handler);

        // 两道门先赢，且都不碰目录/读取器。
        Assert.Equal(NotInitialized, await FailureAsync(pair, "session/working-directory/get", Get()));
        Assert.Empty(sessions.Calls);
        Assert.Empty(reader.Calls);

        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));

        Assert.Equal(UnknownSession, await FailureAsync(pair, "session/working-directory/get", Get()));
        Assert.Equal(["s"], sessions.Calls);
        Assert.Empty(reader.Calls);

        // 正对照：同一台 server 把目录翻成「在场」，方向立刻反转到真的读目录。
        sessions.Present = true;
        Assert.Equal("{\"cwd\":\"/origin/project\"}", await ResultAsync(pair, "session/working-directory/get", Get()));
        Assert.Equal(["s"], reader.Calls);
        pair.Close();

        // shutDown 门另起一个世界：shutdown 本身是「先置位再 fail-loud」，
        // 之后 get 必须被门挡下，且两道门都在查目录/读目录之前。
        var closing = Pair.Create();
        var closingSessions = new SdkSessionDirectoryStub();
        var closingReader = new RecordingWorkingDirectoryReader("/origin/project");
        Wire(closing, new SdkInitializeHandler(new NoopRouteValidator(), closingSessions, closingReader));
        Assert.Equal(ServerInfoJson, await SuccessAsync(closing));
        Assert.Equal(ShutdownEmptyResult, await SuccessAsync(closing, "shutdown", new JsonObject()));
        Assert.Equal(ShuttingDown, await FailureAsync(closing, "session/working-directory/get", Get()));
        Assert.Empty(closingSessions.Calls);
        Assert.Empty(closingReader.Calls);
        closing.Close();
    }

    [Fact]
    public async Task AnInSessionReturnsTheUpstreamWireShapeAndStillFailsLoudWithoutAService()
    {
        var (known, sessions, reader) = await ReadyAsync(present: true, "/origin/project");

        // 上游 `SessionWorkingDirectoryResult` 只有 `cwd` 一个键，逐字整行。
        Assert.Equal("{\"cwd\":\"/origin/project\"}", await ResultAsync(known, "session/working-directory/get", Get()));
        Assert.Equal(["s"], sessions.Calls);
        Assert.Equal(["s"], reader.Calls);

        // 服务缺席档：reader 返回 null ⇒ 仍 fail-loud，不返回 {} / 不带 cwd 的结果。
        reader.Directory = null;
        Assert.Equal(GetNotImplemented, await FailureAsync(known, "session/working-directory/get", Get()));
        Assert.Equal(["s", "s"], reader.Calls);
        known.Close();
    }

    [Fact]
    public async Task TheReaderIsConsultedOnEveryCallRatherThanCachedAtHandshake()
    {
        var (pair, _, reader) = await ReadyAsync(present: true, "/first/directory");

        Assert.Equal("{\"cwd\":\"/first/directory\"}", await ResultAsync(pair, "session/working-directory/get", Get()));

        reader.Directory = "/second/directory";
        Assert.Equal("{\"cwd\":\"/second/directory\"}", await ResultAsync(pair, "session/working-directory/get", Get()));

        Assert.Equal(["s", "s"], reader.Calls);
        pair.Close();
    }

    [Fact]
    public async Task OnlyTheGetMethodIsReroutedToTheNewReader()
    {
        var (pair, _, reader) = await ReadyAsync(present: true, "/origin/project");

        // `set` 的业务实现要 `fs.resolve/stat`，仍是 N016 的 gap：不能被新接缝顺手改写。
        Assert.Equal(SetNotImplemented, await FailureAsync(pair, "session/working-directory/set", Set()));
        Assert.Empty(reader.Calls);

        // ⚠️ 【§612】`wait` 现在**成功返回 `{}`**，但它**仍然不读目录**——
        //    这才是本判据真正钉的性质（`wait` 走的是代理，不是工作目录）。
        Assert.Equal("{}", await SuccessAsync(pair, "session/wait", Get()));
        Assert.Empty(reader.Calls);

        // 正对照：这一台 server 的 get 确实能读，否则上面三个「没读到」全是平凡绿。
        Assert.Equal("{\"cwd\":\"/origin/project\"}", await ResultAsync(pair, "session/working-directory/get", Get()));
        Assert.Equal(["s"], reader.Calls);
        pair.Close();
    }

    [Fact]
    public async Task TheHostEntryWiresTheRegistryBackedReader()
    {
        // 宿主装配根：SdkServer.CreateHandlers 必须注入真 reader，而不是跳过 get 的接线。
        var ctx = new Context();
        var llm = new LlmRuntime(ctx);
        llm.RegisterAdapter(["mock"], new MinimalAdapter());
        _ = new AgentRegistry(ctx);

        // 生产 reader 的两档静态实测：服务缺席、服务在场但表为空，都返回 null 而不抛。
        var bare = new Context();
        Assert.Null(new AgentRegistryWorkingDirectoryReader(bare).Read("s"));
        Assert.Null(new AgentRegistryWorkingDirectoryReader(ctx).Read("s"));

        var pair = Pair.Create();
        Wire(pair, SdkServer.CreateHandlers(ctx));
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        Assert.Equal(UnknownSession, await FailureAsync(pair, "session/working-directory/get", Get()));

        // 正对照：直接构造 handler、注入「在场 + 服务在场」替身 ⇒ 真的返回目录，
        // 证明上面那条 `unknown` 来自空表，而不是所有 get 都恒抛同一句。
        var (known, _, _) = await ReadyAsync(present: true, "/origin/project");
        Assert.Equal("{\"cwd\":\"/origin/project\"}", await ResultAsync(known, "session/working-directory/get", Get()));

        pair.Close();
        known.Close();
        await ctx.Fiber.DisposeAsync();
        await bare.Fiber.DisposeAsync();
    }
}
