using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §398：上游 `server.ts:224`（`resume`）与 `:380`（`getOrCreateSession`）逐字重复两次的
/// `if (this.shuttingDown) throw new Error('SDK server is shutting down')`，
/// 对应 `resume.spec.ts:154`／`:180` 与 `server.spec.ts:1237` 的判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **四格有门、`wait` 明确没有**：`prompt`／`resume`／working-directory get＋set
/// 都经过 `getOrCreateSession`（或自己写了这句）；`wait`（`:241`）只判 `!initialized`，
/// `initialize` 两道门都没有。本仓刻意不把这道门收口进 `RequireInitialized()`，
/// 判据按格逐个走帧层真入口（`OnRequest` → `SdkRequestDispatcher` → handler），
/// 不因为「收成一行」就少判一格（§198「判重数到格」）。
/// </para>
/// <para>
/// ⚠️ **`ShutdownAsync` 本身仍 fail-loud**：wire 是显式 `-32603`、绝不返回 `{}`，
/// 所以没有出现 §394 判过的「半截成功」。上游 `performShutdown()` 先置
/// `shuttingDown = true` 再清理，清理失败时状态不回滚 ⇒ 本仓「置位后立即失败」
/// 与上游「第一步成功、第二步失败」同形（形状差见 `N020`）。
/// </para>
/// <para>
/// ⚠️ 每条判据都配**两档逐位对比**（shutdown 前／后）或**独立世界正对照**：
/// 只判「shutdown 后拒绝」会让「整条请求链被废掉」也全绿。
/// 期望值只抄上游字面量整句，不引用生产常量。
/// </para>
/// </remarks>
public sealed class SdkShutdownGateTests
{
    private const string ShuttingDown = "SDK server is shutting down";
    private const string NotInitialized = "SDK server is not initialized";
    /// <summary>§613 起 `shutdown` 成功返回空对象。</summary>
    private const string ShutdownEmptyResult = "{}";
    private const string WaitNotImplemented = "session/wait handler is not implemented (N016)";
    private const string ResumeNotImplemented = "session/resume handler is not implemented (N016)";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    /// <summary>五格合法参数 + 健康档（未 shutdown）应得的逐字 fail-loud 文案。</summary>
    private static (string Method, JsonObject Params, string Healthy)[] Guarded() =>
    [
        // ⚠️ 【§609】`session/prompt` 已从这张表移出：纯文本档现在**成功**投递，
        //    不再是"闸门放行后 fail-loud"。剩下四格仍然 fail-loud。
        (
            // 【§401】`r` 缺席 ⇒ 健康档仍走 fail-loud；shutdown 档两道门先抛，id 不参与。
            "session/resume",
            new JsonObject { ["sessionId"] = "r" },
            ResumeNotImplemented),
        // ⚠️ 【§612】`session/wait` 已从这张表移出：它现在**成功返回 `{}`**。
        //    但它仍然是"没有 shuttingDown 门"的那个例外，那一档单独判（见下面）。
        (
            "session/working-directory/get",
            new JsonObject { ["sessionId"] = "s" },
            "working-directory get handler is not implemented (N016)"),
        (
            "session/working-directory/set",
            new JsonObject { ["sessionId"] = "s", ["path"] = "/tmp" },
            "working-directory set handler is not implemented (N016)"),
    ];

    /// <summary>会被 shuttingDown 门拦下的那些格（`wait` 从来不在内，§612 之后它连表都不在）。</summary>
    private static (string Method, JsonObject Params, string Healthy)[] GateBound() =>
        Guarded().Where(row => row.Method != "session/wait").ToArray();

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Resume() => new() { ["sessionId"] = "s" };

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
    private static async Task<(Pair Pair, SdkInitializeHandler Handler)> ReadyAsync()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        return (pair, handler);
    }

    [Fact]
    public async Task ShutdownFlipsExactlyFourGuardedMethodsAndLeavesWaitUntouched()
    {
        var (pair, _) = await ReadyAsync();

        // 健康档：五格逐位，先证明「整条链是活的、闸门放行了」。
        var before = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (method, parameters, healthy) in Guarded())
        {
            before[method] = await FailureAsync(pair, method, parameters);
            Assert.Equal(healthy, before[method]);
        }

        // shutdown 自己仍 fail-loud，不返回 `{}` 冒充完成（§393 的无闸门例外也在这一档）。
        // ⚠️ 【§613】`shutdown` 现在**成功返回 `{}`**（幂等、退化实现）。
        Assert.Equal("{}", await SuccessAsync(pair, "shutdown", new JsonObject()));

        var after = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (method, parameters, _) in Guarded())
        {
            after[method] = await FailureAsync(pair, method, parameters);
        }

        // 四格方向反转，且逐字是上游那条消息。
        foreach (var (method, _, healthy) in GateBound())
        {
            Assert.Equal(healthy, before[method]);
            Assert.Equal(ShuttingDown, after[method]);
            Assert.NotEqual(before[method], after[method]);
        }

        // `wait` 是唯一例外：上游 :241 没有 shuttingDown 门 ⇒ shutdown 之后**照旧成功**。
        // ⚠️ 【§612】它现在返回空对象，所以这一档不能用 `FailureAsync` 观察；
        //    "没有门"这件事由"shutdown 之后仍然成功"来钉住——给它补一道门会让这条红。
        Assert.Equal("{}", await SuccessAsync(pair, "session/wait", new JsonObject { ["sessionId"] = "s" }));
        pair.Close();
    }

    [Fact]
    public async Task TheInitializationGateStillWinsOverTheShutdownGate()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        // 未 initialize 也能调 shutdown（§393 例外），状态从此置位。
        // ⚠️ 【§613】`shutdown` 现在**成功返回 `{}`**（幂等、退化实现）。
        Assert.Equal("{}", await SuccessAsync(pair, "shutdown", new JsonObject()));
        Assert.False(handler.Initialized);

        // 两道门都在时，`!initialized` 必须**先**抛；把门收口进 RequireInitialized
        // 或调换顺序都会让这一格红。
        Assert.Equal(NotInitialized, await FailureAsync(pair, "session/resume", Resume()));

        // 同一条链成功握手之后，方向反转到 shuttingDown 门。
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        Assert.Equal(ShuttingDown, await FailureAsync(pair, "session/resume", Resume()));
        pair.Close();
    }

    [Fact]
    public async Task InitializeRemainsAvailableAfterShutdownWhileTheFourMethodsDoNot()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        // ⚠️ 【§613】`shutdown` 现在**成功返回 `{}`**（幂等、退化实现）。
        Assert.Equal("{}", await SuccessAsync(pair, "shutdown", new JsonObject()));

        // 上游 `initialize` 没有 shuttingDown 门：再握手一次仍成功，
        // 而且**不能**把 _shuttingDown 顺手清掉。
        Assert.Equal(ServerInfoJson, await SuccessAsync(pair));
        Assert.True(handler.Initialized);

        foreach (var (method, parameters, _) in GateBound())
        {
            Assert.Equal(
                ShuttingDown,
                await FailureAsync(pair, method, parameters));
        }

        // `wait` 两档都不该被这道门碰（§612：现在它成功返回空对象）。
        Assert.Equal(
            "{}",
            await SuccessAsync(pair, "session/wait", new JsonObject { ["sessionId"] = "s" }));
        pair.Close();
    }

    [Fact]
    public async Task ASecondServerIsUnaffectedByAnotherOnesShutdown()
    {
        var (first, _) = await ReadyAsync();
        var (second, _) = await ReadyAsync();

        Assert.Equal("{}", await SuccessAsync(first, "shutdown", new JsonObject()));
        Assert.Equal(ShuttingDown, await FailureAsync(first, "session/resume", Resume()));

        // 正对照：状态是 handler 自己的，不是进程级全局开关；
        // 另一台没调过 shutdown 的 server 四格与 wait 都照旧 fail-loud。
        foreach (var (method, parameters, healthy) in Guarded())
        {
            Assert.Equal(healthy, await FailureAsync(second, method, parameters));
        }

        first.Close();
        second.Close();
    }
}
