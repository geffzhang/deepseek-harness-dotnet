using System.Text.Json.Nodes;

namespace Dsh.Sdk.Protocol;

/// <summary>
/// 上游 `transport.ts:18` 的 `JsonRpcResponseError`：保住线上的 <c>code</c> 与可选 <c>data</c>，
/// 不让它们被压成一句异常消息。
/// </summary>
/// <remarks>
/// <c>Data</c> 隐藏了 <see cref="Exception.Data"/>：上游的字段名就叫 <c>data</c>，且它装的是
/// 对端逐字发来的结构化载荷，不是 .NET 的异常附加字典。这里显式 <c>new</c>，别去读基类的那个。
/// </remarks>
public sealed class JsonRpcResponseError(int? code, string message, JsonNode? data = null)
    : Exception(message)
{
    /// <summary>线上的 <c>error.code</c>；对端没给就是 <c>null</c>（上游是 <c>undefined</c>）。</summary>
    public int? Code { get; } = code;

    /// <summary>线上的 <c>error.data</c>，逐字保留。</summary>
    public new JsonNode? Data { get; } = data;
}

/// <summary>
/// 上游 `abortError()` 在非 Error reason 分支造出的普通异常。单独给一个类型是为了让判据能分辨
/// 「放弃请求」与「对端回错误帧」「写帧失败」这三条不同的拒绝路径。
/// </summary>
public sealed class JsonRpcAbortException(string message) : Exception(message);

/// <summary>
/// Node <c>AbortSignal</c> 的最小等价物。<see cref="RequestAsync"/> 不用
/// <c>CancellationToken</c>：上游的放弃信号带一个任意 <c>reason</c>，非 Error 时要字符串化进
/// 异常消息，<c>CancellationToken</c> 没有这个载荷（见差异账）。
/// </summary>
public sealed class JsonRpcAbortSignal
{
    private readonly List<Action> _listeners = [];

    /// <summary>是否已经放弃。</summary>
    public bool Aborted { get; private set; }

    /// <summary>放弃时给出的 reason，原样保留。</summary>
    public object? Reason { get; private set; }

    /// <summary>触发一次放弃；重复调用是 no-op（对齐 <c>AbortController.abort()</c>）。</summary>
    public void Abort(object? reason = null)
    {
        if (Aborted) return;
        Aborted = true;
        Reason = reason;
        foreach (var listener in _listeners.ToArray()) listener();
        _listeners.Clear();
    }

    /// <summary>登记一次性监听；返回的句柄用于请求结算后解除登记。</summary>
    public IDisposable Subscribe(Action listener)
    {
        _listeners.Add(listener);
        return new Subscription(this, listener);
    }

    private sealed class Subscription(JsonRpcAbortSignal owner, Action listener) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner._listeners.Remove(listener);
        }
    }
}

/// <summary>
/// Node <c>Readable</c> 的三个事件（<c>data</c> / <c>error</c> / <c>end</c>）的推模式等价物。
/// 载体是字节而不是字符串：上游 `StringDecoder` 的要害就是多字节 UTF-8 可能被切在两个 chunk 之间，
/// 如果接口一步到位给 <c>string</c>，那一格判据就没有落差了。
/// </summary>
public interface IJsonRpcInput
{
    /// <summary>来了一段字节；<c>null</c> 监听器集合表示还没 <c>Start</c>。</summary>
    event Action<ReadOnlyMemory<byte>>? Data;

    /// <summary>输入出错。</summary>
    event Action<Exception>? Error;

    /// <summary>输入结束；结束前要把增量解码器的尾巴吐完。</summary>
    event Action? End;
}

/// <summary>
/// Node <c>Writable.write(chunk, callback)</c> 的最小等价物。<c>callback</c> 只为
/// <see cref="JsonRpcLineTransport.FlushAsync"/> 的空写屏障而存在；普通帧不传。
/// </summary>
public interface IJsonRpcOutput
{
    /// <summary>写一段文本；实现可以在这里同步抛出，模拟上游「写帧失败」。</summary>
    void Write(string chunk, Action<Exception?>? callback = null);
}
