namespace Dsh.Acp;

/// <summary>
/// 一个 ACP 会话的 prompt 准入槽（上游 <c>AcpSession.inflight !== undefined</c> 那道门）。
/// </summary>
/// <remarks>
/// <b>先到的 prompt 占住整段运行期，后到的拿 <c>invalidParams</c> 原样拒。</b>
/// 上游在 <c>session.ts:252</c> 用“有没有 inflight”判重，在
/// <c>turns.spec.ts:317/369</c> 与 <c>multi-session.spec.ts:65</c> 三处直接判据里都要求
/// 同一会话的第二个 prompt 报 <c>already in flight</c>。这里把那道门做成一个原子槽：
/// 会话之间互不影响，槽的释放由拿到的租约负责，重复释放不会把别人的租约放掉。
/// </remarks>
public sealed class AcpPromptSlot
{
    private int _occupied;

    /// <summary>现在有没有一个 prompt 在飞。</summary>
    public bool IsOccupied => Volatile.Read(ref _occupied) != 0;

    /// <summary>
    /// 尝试占住这一格。
    /// </summary>
    /// <returns>用完后必须释放的租约。</returns>
    /// <exception cref="AcpRequestException">
    /// 已经有 prompt 在飞：<c>-32602</c> /
    /// <c>a prompt is already in flight for this session</c>。
    /// </exception>
    public Lease Enter()
    {
        if (Interlocked.CompareExchange(ref _occupied, 1, 0) != 0)
        {
            throw AcpProtocolError.InvalidParams("a prompt is already in flight for this session");
        }

        return new Lease(this);
    }

    /// <summary>一次成功准入对应的释放权。</summary>
    public sealed class Lease : IDisposable
    {
        private AcpPromptSlot? _owner;

        internal Lease(AcpPromptSlot owner) => _owner = owner;

        /// <summary>释放这一格；重复释放是空的。</summary>
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }

    private void Release() => Interlocked.Exchange(ref _occupied, 0);
}
