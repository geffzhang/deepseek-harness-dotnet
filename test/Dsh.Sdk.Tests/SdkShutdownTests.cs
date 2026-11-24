namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// <c>shutdown</c> 的判据（§613）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判的是一个**退化**实现，不是"释放代理"已经实现。</b>
/// 上游 <c>performShutdown</c> 做六件事：等 pending creations → 清 <c>sessions</c> 表 →
/// 排空 <c>disposers</c> → <c>drainDescendants</c> → 逐个 <c>handle.dispose()</c> →
/// 释放 <c>llmFiber</c>。**本仓这一层一样都不拥有**：会话表在 <c>AgentRegistry</c>、
/// 没有"正在创建"状态（§611）、没有 <c>disposers</c>、没有子代理运行时（§612／`N031`）、
/// 代理句柄也不在这里（<c>AgentHandle</c> 的文档：*"句柄只交给创建它的那个消费者"*）。
/// </para>
/// <para>
/// <b>所以这组钉的是"这一层真正拥有的东西"</b>：进入 shutting-down 状态、幂等、
/// 返回空对象，以及**前面那道门的后果**。
/// </para>
/// </remarks>
public sealed class SdkShutdownTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private const string ShuttingDown = "SDK server is shutting down";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static void Wire(Pair pair, SdkInitializeHandler handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static async Task<(Pair Pair, SdkInitializeHandler Handler)> ReadyAsync()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(
            new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        return (pair, handler);
    }

    [Fact]
    public async Task ShutdownReturnsTheUpstreamEmptyShape()
    {
        // ⚠️ 上游 `shutdown(): Promise<Record<string, never>>`——一个空对象。
        var (pair, _) = await ReadyAsync();

        var result = (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString();

        Assert.Equal("{}", result);
        pair.Close();
    }

    [Fact]
    public async Task ShutdownIsIdempotentOnRepeatedCalls()
    {
        // ⚠️ 上游 `shutdownTask ??= this.performShutdown()`：第二次直接返回第一次那个任务。
        //    重算会让"两次 shutdown"各自走一遍状态迁移——在真做拆卸时会变成两次释放。
        var (pair, _) = await ReadyAsync();

        var first = (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString();
        var second = (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString();
        var third = (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString();

        Assert.Equal("{}", first);
        Assert.Equal(first, second);
        Assert.Equal(first, third);
        pair.Close();
    }

    [Fact]
    public async Task ConcurrentShutdownsShareOneTransition()
    {
        // ⚠️ **幂等的真考验是并发**：两个请求同时进来，只该有一次状态迁移。
        //    这条用"两个并发请求都拿到 `{}`、且之后状态只翻转一次"来观察——
        //    **不给 handler 开测试孔**（那会把内部实现钉进判据里）。
        var (pair, _) = await ReadyAsync();

        var first = pair.B.RequestAsync("shutdown", new JsonObject());
        var second = pair.B.RequestAsync("shutdown", new JsonObject());

        var results = await Task.WhenAll(first, second);

        Assert.All(results, r => Assert.Equal("{}", r?.ToJsonString()));
        // ⚠️ 状态确实置位了——**用外部可观察的后果来判**：之后 `resume` 报 `shutting down`。
        //    不给 handler 开测试孔（那会把内部实现钉进判据里）。
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/resume", new JsonObject { ["sessionId"] = "r" }));
        Assert.Equal(ShuttingDown, failure.Message);
        pair.Close();
    }

    [Fact]
    public async Task ShutdownWorksBeforeInitialization()
    {
        // ⚠️ 上游没有给 `shutdown` 闸门（§393 例外）——未握手也能调，且调完之后
        //    其它方法才被 `shutting down` 挡住。给它补一道闸门会让这条红。
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(
            new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        var result = (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString();

        Assert.Equal("{}", result);
        Assert.False(handler.Initialized);
        pair.Close();
    }

    [Fact]
    public async Task ShutdownFlipsTheGuardedMethodsButNotInitialize()
    {
        // ⚠️ 置位的后果：五个有门的方法变成 `shutting down`，而 `initialize` 仍可再握手
        //    （上游没给它门），且**不能**顺手把 `_shuttingDown` 清掉。
        var (pair, handler) = await ReadyAsync();

        await pair.B.RequestAsync("shutdown", new JsonObject());

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/resume", new JsonObject { ["sessionId"] = "r" }));
        Assert.Equal(ShuttingDown, failure.Message);

        // initialize 没有门：再握手一次仍成功。
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        Assert.True(handler.Initialized);

        // 而且它没有把 shuttingDown 清掉——resume 仍是 shutting down。
        var again = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/resume", new JsonObject { ["sessionId"] = "r" }));
        Assert.Equal(ShuttingDown, again.Message);
        pair.Close();
    }

    [Fact]
    public async Task WaitIsStillExemptAfterShutdown()
    {
        // ⚠️ `wait` 从来没有 shuttingDown 门（上游 :241）。§612 之后它成功返回 `{}`——
        //    shutdown 之后仍然是 `{}`，而不是 "shutting down"。
        var (pair, _) = await ReadyAsync();

        await pair.B.RequestAsync("shutdown", new JsonObject());

        var result = (await pair.B.RequestAsync(
            "session/wait", new JsonObject { ["sessionId"] = "s" }))?.ToJsonString();

        Assert.Equal("{}", result);
        pair.Close();
    }
}
