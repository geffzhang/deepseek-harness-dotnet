using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Protocol.Tests;

/// <summary>
/// 上游 `transport.spec.ts` 响应帧侧最后一族：`:86` structured error data、
/// `:285` 畸形 error 帧的 fallback、`:298` 未知 id 的响应。
/// 三格共用 `HandleIncomingResponse`，从写出的请求帧取 id 造响应即可，不需要新夹具。
///
/// ⚠️ 本片 `src` 0 改动：三条行为在 §385 一比一实现时已落地，补的是观察点。
/// ⚠️ 上游 `:298` 是**没有任何断言**的 `it`（喂一条未知响应、sleep、close），
/// 按 §198「结构恒真 ≠ 没得判 / 先问裸夹具会不会也绿」改钉等价后果：
/// 未知响应不得认领在途条目，且随后真 id 的响应仍能结算。
/// </summary>
public sealed class JsonRpcResponseFrameTests
{
    private static JsonNode? RequestId(Pair pair) =>
        Frames.Parse(pair.BOutput.Chunks[0])["id"]?.DeepClone();

    private static string ErrorFrame(JsonNode? id, JsonObject error) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = error,
        }.ToJsonString() + "\n";

    [Fact]
    public async Task PreservesStructuredErrorDataFromAnErrorResponseFrame()
    {
        var pair = Pair.Create();
        pair.B.Start();

        var pending = pair.B.RequestAsync("remote-error-data", new JsonObject());
        var id = RequestId(pair);

        pair.BInput.Feed(ErrorFrame(id, new JsonObject
        {
            ["code"] = 7,
            ["message"] = "structured",
            ["data"] = new JsonObject { ["detail"] = "x" },
        }));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(() => pending);
        Assert.Equal(7, failure.Code);
        Assert.Equal("structured", failure.Message);
        // data 是结构化载荷，逐字保留，不被压成消息字符串或丢掉。
        Assert.Equal("{\"detail\":\"x\"}", failure.Data?.ToJsonString());
        Assert.Equal(0, pair.B.PendingRequestCount);

        pair.Close();
    }

    [Fact]
    public async Task UsesAFallbackMessageAndCodeForMalformedJsonRpcErrorResponses()
    {
        var pair = Pair.Create();
        pair.B.Start();

        var pending = pair.B.RequestAsync("remote-error", new JsonObject());
        var id = RequestId(pair);

        // error 对象一个字段都没有：code 缺省为 null、message 走 fallback、data 为 null。
        pair.BInput.Feed(ErrorFrame(id, new JsonObject()));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(() => pending);
        Assert.False(failure.Code.HasValue);
        Assert.Equal("JSON-RPC error", failure.Message);
        Assert.Null(failure.Data);
        Assert.Equal(0, pair.B.PendingRequestCount);

        // 双向正对照：同一个 transport 收到 code/message 齐全的 error 帧时，
        // 必须读出真实值而不是一律 fallback。⚠️ 这里刻意**不**钉 data ——
        // 结构化 data 是 :86 那一格的独立观察点，按 §198 不跨格重复钉，
        // 否则「丢掉 data」这条变异会同时红两格，判别性就不窄了。
        var after = pair.B.RequestAsync("another", new JsonObject());
        var afterId = Frames.Parse(pair.BOutput.Chunks[1])["id"]?.DeepClone();
        pair.BInput.Feed(ErrorFrame(afterId, new JsonObject
        {
            ["code"] = 9,
            ["message"] = "real",
        }));

        var second = await Assert.ThrowsAsync<JsonRpcResponseError>(() => after);
        Assert.Equal(9, second.Code);
        Assert.Equal("real", second.Message);
        Assert.Null(second.Data);
        Assert.Equal(0, pair.B.PendingRequestCount);

        pair.Close();
    }

    [Fact]
    public async Task IgnoresResponsesThatDoNotMatchAPendingRequest()
    {
        var pair = Pair.Create();
        pair.B.Start();

        var pending = pair.B.RequestAsync("waiting", new JsonObject());
        var id = RequestId(pair);

        pair.BInput.Feed(
            "{\"jsonrpc\":\"2.0\",\"id\":\"unknown\",\"result\":{\"ignored\":true}}\n");

        // 未知 id 不得认领在途条目：请求既没完成，也没被从表里删掉。
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, pair.B.PendingRequestCount);

        // 正对照：真 id 的响应随后仍能结算同一条请求，未知响应没有污染分发。
        pair.BInput.Feed(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = "ok",
        }.ToJsonString() + "\n");

        Assert.Equal("ok", (await pending)?.GetValue<string>());
        Assert.Equal(0, pair.B.PendingRequestCount);

        pair.Close();
    }
}
