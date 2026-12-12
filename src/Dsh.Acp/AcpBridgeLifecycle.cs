namespace Dsh.Acp;

/// <summary>
/// ACP 桥的卸载门：一旦进入卸载，后续入站帧不得再占住会话或启动 prompt。
/// </summary>
/// <remarks>
/// 上游 <c>acpFiber.dispose()</c> 之后 <c>newSession</c> 必须以 disposed 失败，
/// 不能先建一个无人拥有的孤儿代理。这里只承载这个可观察的门，不含输入桥与会话清理。
/// </remarks>
public sealed class AcpBridgeLifecycle
{
    /// <summary>卸载后拒绝新请求时给出的消息。</summary>
    public const string DisposedMessage = "ACP bridge is disposed";

    private int _disposed;

    /// <summary>桥是否已经进入卸载。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>把桥推进卸载态；重复调用是 no-op。</summary>
    internal void MarkDisposed() => Interlocked.Exchange(ref _disposed, 1);
}
