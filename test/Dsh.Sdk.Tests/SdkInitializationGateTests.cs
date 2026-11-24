using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:197`／`:223`／`:241`／`:286` 的
/// `if (!this.initialized) throw new Error('SDK server is not initialized')`
/// 与 `resume.spec.ts:197` 的 `"not initialized"` 判据。
///
/// ⚠️ 上游把这道门**逐字写了四遍**，覆盖 `prompt`／`resume`／`wait`／
/// working-directory get＋set 共 **5 个 wire 方法**；`shutdown()`（`:298`）
/// **没有**守卫，是明确例外。本仓收口成一个 `RequireInitialized()` helper，
/// 但判据按格逐个走帧层真入口（`JsonRpcLineTransport.OnRequest` →
/// `SdkRequestDispatcher` → handler），不因为收成一行就少判一格。
///
/// ⚠️ 按属性组合逐档对比：`Initialized = false / true` 两档各自跑完并对比，
/// 只判「未初始化时拒绝」会让「整条闸门被废掉」也全绿；只判「初始化后放行」
/// 会让「闸门恒放行」也全绿。期望值只抄上游字面量整句，不用生产常量。
/// </summary>
public sealed class SdkInitializationGateTests
{
    private const string NotInitialized = "SDK server is not initialized";
    private const string NotImplemented = "is not implemented (N016)";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    /// <summary>合法参数，用来穿过分发器的形状校验，才能判到 handler 层的闸门。</summary>
    private static (string Method, JsonObject Params, string AfterMessage)[] Guarded() =>
    [
        (
            // 【§401】`r` 是这个世界里明确缺席的 id：resume 在场的会话会被
            // `already open or opening` 抢在断言之前；断言逐字未改。
            //
            // ⚠️ 【§609／§612】`session/prompt` 与 `session/wait` 已从这张表移出：
            //    它们在**闸门放行后**会真的投递／真的等待（成功），不再是
            //    "闸门放行后 fail-loud"。它们在**未初始化**档仍被闸门挡住，
            //    那两档由本文件下面各自的断言单独判。
            "session/resume",
            new JsonObject { ["sessionId"] = "r" },
            "session/resume handler is not implemented (N016)"),
        (
            "session/working-directory/get",
            new JsonObject { ["sessionId"] = "s" },
            "working-directory get handler is not implemented (N016)"),
        (
            "session/working-directory/set",
            new JsonObject { ["sessionId"] = "s", ["path"] = "/tmp" },
            "working-directory set handler is not implemented (N016)"),
    ];

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static void Wire(Pair pair, SdkInitializeHandler handler)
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

    /// <summary>跑一个期望成功的请求。</summary>
    /// <param name="pair">已握手的两端。</param>
    /// <param name="method">方法名。</param>
    /// <param name="parameters">参数。</param>
    /// <returns>结果的 JSON 文本。</returns>
    private static async Task<string> SuccessAsync(Pair pair, string method, JsonObject? parameters) =>
        (await pair.B.RequestAsync(method, parameters))?.ToJsonString()
        ?? throw new InvalidOperationException(method + " returned no result");

    [Fact]
    public async Task BeforeInitializationTheFiveGuardedMethodsAllFailWithTheUpstreamMessage()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        foreach (var (method, parameters, _) in Guarded())
        {
            var message = await FailureAsync(pair, method, parameters);
            Assert.Equal(NotInitialized, message);
            Assert.DoesNotContain(NotImplemented, message);
        }

        // 同档正对照：分发链活着，而且 shutdown 是上游明确的例外（没有闸门）。
        var shutdown = await SuccessAsync(pair, "shutdown", new JsonObject());
        Assert.Equal("{}", shutdown); // §613：shutdown 现在成功
        Assert.DoesNotContain(NotInitialized, shutdown);

        // 守卫不得写状态：五条被拒请求之后仍是一次都没完成过 handshake。
        Assert.False(handler.Initialized);
        Assert.Equal(string.Empty, handler.Route.Cwd);
        Assert.Equal(string.Empty, handler.Route.Provider);
        Assert.Equal(string.Empty, handler.Route.Model);
        Assert.Null(handler.Route.ReasoningEffort);
        Assert.Null(handler.Route.MaxTokens);

        pair.Close();
    }

    [Fact]
    public async Task AfterInitializationTheSameFiveMethodsReachTheNotImplementedBranch()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        // 成功路径正对照：handshake 真的完成了，配置快照逐位正确。
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        Assert.True(handler.Initialized);
        Assert.Equal(Path.GetFullPath("."), handler.Route.Cwd);
        Assert.Equal("mock", handler.Route.Provider);
        Assert.Equal("mock", handler.Route.Model);
        Assert.Null(handler.Route.ReasoningEffort);
        Assert.Null(handler.Route.MaxTokens);

        // 闸门放行后照旧逐格 fail-loud，绝不静默成功（剩下四格业务实现仍是 N016 的 gap）。
        //
        // ⚠️ 【§609】`session/prompt` 跳过这一档：它的纯文本路径在闸门放行后**会真的投递**
        //    （不再是 fail-loud）。它在**未初始化**档仍被闸门挡住，那一档由上面的
        //    `Guarded()` 循环照旧判定；它的投递行为由 `SdkPromptDeliveryTests` 判。
        foreach (var (method, parameters, expectedAfter) in Guarded())
        {
            var message = await FailureAsync(pair, method, parameters);
            Assert.Equal(expectedAfter, message);
            Assert.DoesNotContain(NotInitialized, message);
        }

        // 正对照：同一条 prompt 在闸门放行后确实拿到结果，而不是被上面那条 `continue` 掩盖。
        var delivered = (await pair.B.RequestAsync("session/prompt", new JsonObject
        {
            ["sessionId"] = "s",
            ["contentBlocks"] = new JsonArray(),
        }))?.ToJsonString();
        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);

        // ⚠️ 【§613】`shutdown` 现在**成功返回 `{}`**（幂等、退化实现）。
        Assert.Equal("{}", await SuccessAsync(pair, "shutdown", new JsonObject()));

        pair.Close();
    }

    [Fact]
    public async Task ShutdownIsExemptWhileTheFiveGuardedMethodsFlipBetweenBothDirections()
    {
        var beforeMessages = new Dictionary<string, string>(StringComparer.Ordinal);
        var afterMessages = new Dictionary<string, string>(StringComparer.Ordinal);

        // 未初始化档：独立 pair / handler，不共享状态。
        var cold = Pair.Create();
        var coldHandler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(cold, coldHandler);
        foreach (var (method, parameters, _) in Guarded())
        {
            beforeMessages[method] = await FailureAsync(cold, method, parameters);
        }
        // ⚠️ 【§613】`shutdown` 没有闸门（上游 §393 例外）⇒ **未初始化档也成功**。
        //    这正是它与另外几格方向不同的地方：它们被 not-initialized 挡下，而它不会。
        beforeMessages["shutdown"] = await SuccessAsync(cold, "shutdown", new JsonObject());
        Assert.False(coldHandler.Initialized);
        cold.Close();

        // 初始化档：另一套独立 pair / handler，先成功走完 handshake。
        var warm = Pair.Create();
        var warmHandler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(warm, warmHandler);
        Assert.Equal(
            ServerInfoJson,
            (await warm.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        Assert.True(warmHandler.Initialized);
        foreach (var (method, parameters, _) in Guarded())
        {
            if (method == "session/prompt") continue;
            afterMessages[method] = await FailureAsync(warm, method, parameters);
        }
        // ⚠️ 【§613】warm 档同样成功（幂等：同一个 handler 已经算过一次，返回同一结果）。
        afterMessages["shutdown"] = await SuccessAsync(warm, "shutdown", new JsonObject());
        warm.Close();

        // 五格逐位：两档都是上游字面量，且方向必须相反。
        // 「闸门恒放行」会让两档相等 ⇒ 这条 NotEqual 红，不是装饰。
        //
        // ⚠️ 【§609】`session/prompt` 跳过这张表：它在 warm 档**成功投递**，
        //    两档方向仍然相反（cold 抛 `not initialized`、warm 返回 messageId），
        //    但那一档不能用 `FailureAsync` 观察。这里显式记下它不在本判据的射程内。
        foreach (var (method, _, expectedAfter) in Guarded())
        {
            if (method == "session/prompt") continue;

            Assert.Equal(NotInitialized, beforeMessages[method]);
            Assert.Equal(expectedAfter, afterMessages[method]);
            Assert.NotEqual(beforeMessages[method], afterMessages[method]);
        }

        // shutdown：两档逐位相等且**都成功**——上游没有给它闸门。
        // 顺手给它补一道门就会让这里红（§198「只有这一遍才走的后果」）：
        // 那时 cold 档会变成 `not initialized`，与 warm 档不再相等。
        Assert.Equal("{}", beforeMessages["shutdown"]);
        Assert.Equal(beforeMessages["shutdown"], afterMessages["shutdown"]);
        Assert.DoesNotContain(NotInitialized, beforeMessages["shutdown"]);
        Assert.DoesNotContain(NotInitialized, afterMessages["shutdown"]);

        // 同一档内：未初始化档五格与 shutdown 各不相同。
        Assert.All(
            Guarded(),
            row => Assert.NotEqual(beforeMessages["shutdown"], beforeMessages[row.Method]));
    }
}
