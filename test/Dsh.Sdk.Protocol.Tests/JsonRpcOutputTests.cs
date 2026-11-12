using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Protocol.Tests;

/// <summary>
/// 上游 `transport.spec.ts` 的 output 侧三格：`:192` flush 空写屏障、
/// `:218` flush 回调失败、`:261` 写帧失败。
///
/// ⚠️ 本片 `src` 0 改动：三条行为在 §385 一比一实现时就已经落地，这一片只补判据。
/// ⚠️ `:273`「字符串化非 Error 写失败」在 C# 没有对应物（不能抛非 Exception 的值），
/// 按 `N015` 的形状差留账，不硬造判据。
/// ⚠️ 每条都配成功路径正对照：flush 成功完成、写失败之后下一条请求仍能结算，
/// 避免「整条写循环被废掉」也全绿。
/// </summary>
public sealed class JsonRpcOutputTests
{
    [Fact]
    public async Task FlushUsesAnEmptyWriteBarrierThatSettlesWithTheOutputCallback()
    {
        var output = new WireOutput(new PassThroughInput());
        var writes = new List<(string Chunk, bool HasCallback)>();
        Action<Exception?>? barrier = null;
        output.OnWrite = (chunk, callback) =>
        {
            writes.Add((chunk, callback is not null));
            if (chunk.Length == 0) barrier = callback;
        };
        var transport = new JsonRpcLineTransport(new PassThroughInput(), output);

        // 上游 :192 先 notify 一帧，再 flush；空写屏障必须排在这一帧之后。
        transport.Notify("tick");

        Assert.Single(writes);
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"method\":\"tick\"}\n", writes[0].Chunk);
        Assert.False(writes[0].HasCallback); // 普通帧不带回调

        var flush = transport.FlushAsync();

        Assert.Equal(2, writes.Count);
        Assert.Equal(string.Empty, writes[1].Chunk); // 空写屏障本身不产生字节
        Assert.True(writes[1].HasCallback);
        Assert.NotNull(barrier);
        Assert.False(flush.IsCompleted);             // 回调没结算就不许完成

        barrier!(null);
        await flush;
        Assert.True(flush.IsCompletedSuccessfully);

        transport.Close();
    }

    [Fact]
    public async Task ReportsAnOutputCallbackFailureFromFlush()
    {
        var output = new WireOutput(new PassThroughInput());
        var transport = new JsonRpcLineTransport(new PassThroughInput(), output);

        // 成功路径正对照：回调不带错误时 flush 正常完成。
        output.OnWrite = (_, callback) => callback?.Invoke(null);
        await transport.FlushAsync();

        var boom = new InvalidOperationException("flush failed");
        output.OnWrite = (_, callback) => callback?.Invoke(boom);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.FlushAsync());
        Assert.Same(boom, failure); // 原异常原样透传，不包装、不吞
        Assert.Equal("flush failed", failure.Message);

        transport.Close();
    }

    [Fact]
    public async Task RejectsARequestWhenWritingTheFrameThrowsAndClearsThePendingEntry()
    {
        var input = new PassThroughInput();
        var output = new WireOutput(new PassThroughInput());
        var boom = new InvalidOperationException("write exploded");
        output.OnWrite = (_, _) => throw boom;
        var transport = new JsonRpcLineTransport(input, output);
        transport.Start();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.RequestAsync("write-fails", new JsonObject()));
        Assert.Same(boom, failure);
        Assert.Equal("write exploded", failure.Message);
        Assert.Equal(0, transport.PendingRequestCount); // 写失败不留残余在途条目
        Assert.Single(output.Chunks);                    // 帧确实构造并尝试写出过

        // 正对照：写失败只影响这一条，换回正常输出后下一条请求仍能结算。
        output.OnWrite = null;
        var after = transport.RequestAsync("still-alive", new JsonObject());
        Assert.Equal(1, transport.PendingRequestCount);
        var id = Frames.Parse(output.Chunks[^1])["id"]?.DeepClone();
        input.Feed(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = "ok",
        }.ToJsonString() + "\n");
        Assert.Equal("ok", (await after)?.GetValue<string>());
        Assert.Equal(0, transport.PendingRequestCount);

        transport.Close();
    }
}
