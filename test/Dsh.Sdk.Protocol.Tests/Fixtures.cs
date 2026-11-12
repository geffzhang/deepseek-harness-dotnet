using System.Text;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Protocol.Tests;

/// <summary>
/// 上游 `PassThrough` 的推模式等价物。故意只给字节：<c>StringDecoder</c> 那一格的落差
/// 全靠「多字节字符被切在两个 chunk 之间」，夹具若一步到位给字符串就没有判据可写了。
/// </summary>
internal sealed class PassThroughInput : IJsonRpcInput
{
    public event Action<ReadOnlyMemory<byte>>? Data;
    public event Action<Exception>? Error;
    public event Action? End;

    /// <summary>当前挂了几个 data 监听器；<c>start</c> 幂等与 <c>close</c> 摘监听都靠它计数。</summary>
    public int Subscriptions => Data?.GetInvocationList().Length ?? 0;

    public void Feed(string text) => Feed(Encoding.UTF8.GetBytes(text));

    public void Feed(byte[] bytes) => Data?.Invoke(bytes);

    public void Fail(Exception error) => Error?.Invoke(error);

    public void Finish() => End?.Invoke();
}

/// <summary>
/// 把一端写出的字节立刻推进对端输入。同步推进是本仓夹具与 Node `PassThrough` 的形状差：
/// 上游要 <c>setTimeout(10)</c> 才收得到通知，这里写完即结算，判据因此可以直接断言到达顺序。
/// </summary>
internal sealed class WireOutput(PassThroughInput peer) : IJsonRpcOutput
{
    /// <summary>逐字记下写出的每一段（含 flush 的空串屏障）。</summary>
    public List<string> Chunks { get; } = [];

    /// <summary>
    /// 给「flush 等前面所有写回调」那一族判据留的钩子。§385 预留时未使用；
    /// ⚠️ 【§387 时效标注】`JsonRpcOutputTests` 首次用它接管写回调，
    /// 逐格判空写屏障的字节、顺序与回调结算；旧注释按 §337 留作历史。
    /// </summary>
    public Action<string, Action<Exception?>?>? OnWrite { get; set; }

    public void Write(string chunk, Action<Exception?>? callback = null)
    {
        Chunks.Add(chunk);
        if (OnWrite is not null)
        {
            OnWrite(chunk, callback);
            return;
        }
        if (chunk.Length > 0) peer.Feed(chunk);
        callback?.Invoke(null);
    }
}

/// <summary>上游 `transportPair()`：两个端点用两条相反的线接起来。</summary>
internal sealed record Pair(
    JsonRpcLineTransport A,
    JsonRpcLineTransport B,
    PassThroughInput AInput,
    PassThroughInput BInput,
    WireOutput AOutput,
    WireOutput BOutput)
{
    public static Pair Create()
    {
        var aInput = new PassThroughInput();
        var bInput = new PassThroughInput();
        var aOutput = new WireOutput(bInput);
        var bOutput = new WireOutput(aInput);
        return new Pair(
            new JsonRpcLineTransport(aInput, aOutput),
            new JsonRpcLineTransport(bInput, bOutput),
            aInput,
            bInput,
            aOutput,
            bOutput);
    }

    public void Start()
    {
        A.Start();
        B.Start();
    }

    public void Close()
    {
        A.Close();
        B.Close();
    }
}

internal static class Frames
{
    /// <summary>把一帧（带换行）解析成对象；不是对象就直接炸，别让 <c>null</c> 变成假绿。</summary>
    public static JsonObject Parse(string chunk) =>
        JsonNode.Parse(chunk.TrimEnd('\n')) as JsonObject
        ?? throw new InvalidOperationException("not an object frame: " + chunk);
}
