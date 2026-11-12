using System.Text;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Protocol.Tests;

/// <summary>
/// 上游 `transport.spec.ts` 的一比一落点（本片 6 格）。判据写在**动作后果**上：
/// 不只判「收到了」，还钉住写出帧的键位、错误码、到达顺序与监听器计数 ——
/// 裸夹具（把分发整条废掉）在这些断言下不会全绿。
/// </summary>
public sealed class JsonRpcLineTransportTests
{
    [Fact]
    public async Task SupportsBidirectionalRequestsAndNotificationsOverNewlineDelimitedJsonRpc()
    {
        var pair = Pair.Create();
        var methods = new List<string>();
        var notifications = new List<(string Method, JsonObject Params)>();

        pair.A.OnRequest((method, parameters) =>
        {
            methods.Add(method);
            return Task.FromResult<JsonNode?>(
                new JsonObject { ["echoed"] = parameters.DeepClone() });
        });
        pair.B.OnNotification((method, parameters) => notifications.Add((method, parameters)));
        pair.Start();

        var response = await pair.B.RequestAsync("echo", new JsonObject { ["value"] = 42 });

        // 成功路径正对照：请求真的被对端执行，结果逐字往返。
        Assert.Equal(new[] { "echo" }, methods);
        Assert.Equal("{\"echoed\":{\"value\":42}}", response?.ToJsonString());

        // 位置也是判据：请求帧的四个键与 id 形状，缺一项都说明帧层没照上游写。
        var sent = Frames.Parse(pair.BOutput.Chunks[0]);
        Assert.Equal("2.0", sent["jsonrpc"]?.GetValue<string>());
        Assert.Equal("echo", sent["method"]?.GetValue<string>());
        Assert.StartsWith("req_", sent["id"]?.GetValue<string>());
        Assert.Equal("{\"value\":42}", sent["params"]?.ToJsonString());
        Assert.EndsWith("\n", pair.BOutput.Chunks[0]);

        pair.A.Notify("session.status", new JsonObject { ["sessionId"] = "main", ["status"] = "idle" });
        pair.A.Notify("heartbeat");

        Assert.Equal(2, notifications.Count);
        Assert.Equal("session.status", notifications[0].Method);
        Assert.Equal(
            "{\"sessionId\":\"main\",\"status\":\"idle\"}",
            notifications[0].Params.ToJsonString());
        Assert.Equal("heartbeat", notifications[1].Method);
        Assert.Equal("{}", notifications[1].Params.ToJsonString());
        // a 写出三帧：echo 的响应、带 params 的通知、不带 params 的通知。
        Assert.Equal(3, pair.AOutput.Chunks.Count);
        Assert.True(Frames.Parse(pair.AOutput.Chunks[1]).ContainsKey("params"));
        Assert.False(Frames.Parse(pair.AOutput.Chunks[2]).ContainsKey("params"));

        pair.Close();
    }

    [Fact]
    public async Task ReportsJsonRpcRequestErrorsFromTheRemotePeerWithTheirWireCode()
    {
        var pair = Pair.Create();
        pair.A.OnRequest((_, _) => Task.FromException<JsonNode?>(new Exception("handler boom")));
        pair.Start();

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("explode", new JsonObject()));

        Assert.Equal(-32603, failure.Code);
        Assert.Equal("handler boom", failure.Message);
        Assert.Null(failure.Data);

        // 拒绝不能只发生在本地：对端写出的错误帧本身要带 -32603 与原消息。
        var frame = Frames.Parse(pair.AOutput.Chunks[0]);
        Assert.Equal(-32603, frame["error"]?["code"]?.GetValue<int>());
        Assert.Equal("handler boom", frame["error"]?["message"]?.GetValue<string>());
        Assert.False(frame.ContainsKey("result"));

        pair.Close();
    }

    [Fact]
    public async Task ReportsMethodNotFoundWhenNoRequestHandlerIsInstalled()
    {
        var pair = Pair.Create();
        pair.Start();

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("missing", new JsonObject()));

        Assert.Equal(-32601, failure.Code);
        Assert.Equal("method not found: missing", failure.Message);
        Assert.Equal(
            "method not found: missing",
            Frames.Parse(pair.AOutput.Chunks[0])["error"]?["message"]?.GetValue<string>());

        pair.Close();
    }

    [Fact]
    public void IgnoresMalformedFramesAndStartIsIdempotentAndCloseDetaches()
    {
        var pair = Pair.Create();
        var notifications = new List<(string Method, JsonObject Params)>();
        pair.B.OnNotification((method, parameters) => notifications.Add((method, parameters)));
        pair.B.Start();
        pair.B.Start(); // 上游 :154 连调两次 start，重复挂监听会让下面这条通知收到两遍。

        pair.BInput.Feed("not json\n");
        pair.BInput.Feed("\n");
        pair.BInput.Feed("null\n");
        pair.BInput.Feed("{\"jsonrpc\":\"2.0\",\"params\":{}}\n");
        pair.BInput.Feed("{\"jsonrpc\":\"2.0\",\"method\":\"tick\"}\n");

        // 只有 tick 落地；畸形行、空行、非对象行、无 method 行全被丢掉。
        Assert.Single(notifications);
        Assert.Equal("tick", notifications[0].Method);
        Assert.Equal("{}", notifications[0].Params.ToJsonString());
        Assert.Equal(1, pair.BInput.Subscriptions);

        pair.B.Close();
        Assert.Equal(0, pair.BInput.Subscriptions);
        pair.BInput.Feed("{\"jsonrpc\":\"2.0\",\"method\":\"after-close\"}\n");
        Assert.Single(notifications);
    }

    [Fact]
    public void NormalizesNonObjectRequestParamsAndDropsNotificationsWithoutARequestHandler()
    {
        var pair = Pair.Create();
        var seen = new List<(string Method, JsonObject Params)>();
        pair.B.OnRequest((method, parameters) =>
        {
            seen.Add((method, parameters));
            return Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true });
        });
        pair.B.Start();

        // 无 handler 的通知被丢；数组 params 塌成 {}，数值 id 原样回写。
        pair.BInput.Feed("{\"jsonrpc\":\"2.0\",\"method\":\"ignored\"}\n");
        pair.BInput.Feed("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"array-params\",\"params\":[]}\n");

        Assert.Single(seen);
        Assert.Equal("array-params", seen[0].Method);
        Assert.Equal("{}", seen[0].Params.ToJsonString());
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":7,\"result\":{\"ok\":true}}",
            pair.BOutput.Chunks[0].TrimEnd('\n'));

        pair.Close();
    }

    [Fact]
    public void PreservesMultibyteUtf8CharactersSplitAcrossBufferChunks()
    {
        var input = new PassThroughInput();
        var transport = new JsonRpcLineTransport(input, new WireOutput(new PassThroughInput()));
        var notifications = new List<(string Method, JsonObject Params)>();
        transport.OnNotification((method, parameters) => notifications.Add((method, parameters)));
        transport.Start();

        var frame = Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"method\":\"message\",\"params\":{\"text\":\"\u4f60\u597d\"}}\n");
        var needle = Encoding.UTF8.GetBytes("\u4f60");
        var cut = IndexOf(frame, needle);
        Assert.True(cut >= 0);
        input.Feed(frame[..(cut + 1)]); // 只给「你」的第一个字节
        input.Feed(frame[(cut + 1)..]);

        Assert.Single(notifications);
        Assert.Equal("message", notifications[0].Method);
        Assert.Equal("\u4f60\u597d", notifications[0].Params["text"]?.GetValue<string>());

        transport.Close();
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        }
        return -1;
    }
}
