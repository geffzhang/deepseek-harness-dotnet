using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Protocol.Tests;

/// <summary>
/// 上游 `transport.spec.ts` 余账里最独立的一族：在途请求的**三条拒绝源**
/// （`:230` input end / `:241` input error / `:252` close）＋ **abort 两格**
/// （`:63` 预先放弃 / `:73` 在途放弃）。
///
/// ⚠️ 判据纪律：
/// - 每条拒绝判据都先走一遍 `WarmUpAsync` 成功路径正对照，避免「整条请求链被废掉」也全绿；
/// - `PendingRequestCount` 是「没注册在途状态／放弃后条目被删」的可观察等价物
///   （上游读私有 Map，本仓公开只读属性），不是只判「不报」的死断言；
/// - 三条拒绝源各自钉住**拒绝原因的形状**：只有 input error 原样透传对端异常，
///   另外两条是本仓造的 `JsonRpcAbortException` 且消息逐字不同。
/// </summary>
public sealed class JsonRpcInFlightTests
{
    /// <summary>成功路径正对照：请求真的写出、响应真的认领到在途条目并结算。</summary>
    private static async Task WarmUpAsync(Pair pair)
    {
        var warmup = pair.B.RequestAsync("warmup", new JsonObject());
        Assert.Equal(1, pair.B.PendingRequestCount);
        var id = Frames.Parse(pair.BOutput.Chunks[^1])["id"]?.DeepClone();
        pair.BInput.Feed(ResponseFrame(id, "alive"));
        Assert.Equal("alive", (await warmup)?.GetValue<string>());
        Assert.Equal(0, pair.B.PendingRequestCount);
    }

    private static string ResponseFrame(JsonNode? id, string result) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["result"] = result,
        }.ToJsonString() + "\n";

    [Fact]
    public async Task RejectsPendingRequestsWhenTheInputCloses()
    {
        var pair = Pair.Create();
        pair.B.Start();
        await WarmUpAsync(pair);

        var pending = pair.B.RequestAsync("never-replies", new JsonObject());
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, pair.B.PendingRequestCount);

        pair.BInput.Finish();

        var failure = await Assert.ThrowsAsync<JsonRpcAbortException>(() => pending);
        Assert.Equal("JSON-RPC input closed", failure.Message);
        Assert.Equal(0, pair.B.PendingRequestCount);

        // ⚠️ 不替上游 `onInputEnd` 里的 `decoder.end() + drainLines()` 硬造判据：
        // 实测 `drainLines()` 只按 `\n` 切行，没有换行的尾帧在两端都不会被处理，
        // 上游 19 个 `it` 里也没有这一格 —— 它是没有可观察后果的代码，不是空格。
        pair.Close();
    }

    [Fact]
    public async Task RejectsPendingRequestsWhenTheInputErrorsWithoutWrappingTheException()
    {
        var pair = Pair.Create();
        pair.B.Start();
        await WarmUpAsync(pair);

        var pending = pair.B.RequestAsync("never-replies", new JsonObject());
        Assert.Equal(1, pair.B.PendingRequestCount);
        var boom = new InvalidOperationException("input broke");

        pair.BInput.Fail(boom);

        // 三条拒绝源里只有这一条把对端异常原样透传，不包成 JsonRpcAbortException。
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.Same(boom, failure);
        Assert.Equal("input broke", failure.Message);
        Assert.Equal(0, pair.B.PendingRequestCount);

        pair.Close();
    }

    [Fact]
    public async Task RejectsPendingRequestsWhenTheTransportClosesBeforeStart()
    {
        // 上游 :252 特意不 start：`close` 在 start 之前调用也必须是安全的。
        var pair = Pair.Create();
        var pending = pair.B.RequestAsync("never-replies", new JsonObject());

        Assert.Single(pair.BOutput.Chunks); // 请求帧确实写出，不是整条 request 被废掉
        Assert.Equal(1, pair.B.PendingRequestCount);
        Assert.False(pending.IsCompleted);

        pair.B.Close();

        var failure = await Assert.ThrowsAsync<JsonRpcAbortException>(() => pending);
        Assert.Equal("JSON-RPC transport closed", failure.Message);
        Assert.Equal(0, pair.B.PendingRequestCount);
        Assert.Equal(0, pair.BInput.Subscriptions);
    }

    [Fact]
    public async Task APreAbortedSignalRejectsImmediatelyWithoutWritingOrRegisteringPendingState()
    {
        var pair = Pair.Create();
        pair.B.Start();
        await WarmUpAsync(pair);

        var before = pair.BOutput.Chunks.Count;
        var signal = new JsonRpcAbortSignal();
        var reason = new InvalidOperationException("already gone");
        signal.Abort(reason);

        var pending = pair.B.RequestAsync("never-sent", new JsonObject(), signal);

        Assert.True(pending.IsCompleted);
        Assert.Equal(before, pair.BOutput.Chunks.Count); // 一个字节都没写
        Assert.Equal(0, pair.B.PendingRequestCount);     // 不留在途状态
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.Same(reason, failure);                    // reason 是 Error 时原样透传
        Assert.Equal("already gone", failure.Message);

        pair.Close();
    }

    [Fact]
    public async Task AbortingAPendingRequestRemovesItAndStringifiesANonErrorReason()
    {
        var pair = Pair.Create();
        pair.B.Start();
        await WarmUpAsync(pair);

        var before = pair.BOutput.Chunks.Count;
        var signal = new JsonRpcAbortSignal();
        var pending = pair.B.RequestAsync("never-answered", new JsonObject(), signal);

        Assert.Equal(before + 1, pair.BOutput.Chunks.Count);
        Assert.Equal(1, pair.B.PendingRequestCount);
        Assert.False(pending.IsCompleted);

        signal.Abort("plain-string-reason");

        var failure = await Assert.ThrowsAsync<JsonRpcAbortException>(() => pending);
        Assert.Equal("JSON-RPC request aborted: plain-string-reason", failure.Message);
        // 「放弃移除了在途条目 —— 不为可能永远不来的响应留状态」这一格的可观察后果。
        Assert.Equal(0, pair.B.PendingRequestCount);

        // 正对照：放弃一条请求之后，transport 仍能正常结算下一条请求。
        var after = pair.B.RequestAsync("still-alive", new JsonObject());
        Assert.Equal(1, pair.B.PendingRequestCount);
        var id = Frames.Parse(pair.BOutput.Chunks[^1])["id"]?.DeepClone();
        pair.BInput.Feed(ResponseFrame(id, "ok"));
        Assert.Equal("ok", (await after)?.GetValue<string>());
        Assert.Equal(0, pair.B.PendingRequestCount);

        pair.Close();
    }
}
