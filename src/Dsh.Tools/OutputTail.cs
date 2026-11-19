namespace Dsh.Tools;

/// <summary>
/// 一个有界的内存尾窗口：只保留流末尾最多 <c>maxBytes</c> 字节，并按整流的字节坐标
/// 支持增量读（上游 <c>subprocess-local/src/output.ts</c> 的 <c>OutputCollector</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落<strong>纯内存</strong>那一半。</b> 上游的 <c>OutputCollector</c> 还有一个「落盘」
/// 半边（<c>spillAll</c>／<c>discardSpill</c>／<c>seal</c>），它要真文件系统、<c>O_EXCL</c> 独占创建、
/// <c>0600</c> 权限位、随机文件名与 <c>symlink</c> 防御，且上游判据靠 <c>vi.spyOn(fs)</c> 替换模块导出
/// （**C# 没有对应面**）⇒ 如实留后（记 <c>C373</c>）。本片落的是**尾窗口与增量读**：
/// 那是这个类真正的语义核心，spill 只是「丢了之后还能捞回来」的恢复手段。
/// </para>
/// <para>
/// <b>⚠️ 为什么 tail 必须<strong>按字节精确</strong>而不是按整块丢。</b> 一条诊断尾（比如语言服务器的
/// stderr）要求「恰好最后 <c>maxBytes</c> 字节」，与上游流怎么分块无关。只按整块丢会让保留的窗口
/// <strong>短于</strong>上限——调用方拿到的诊断信息比该有的少。所以溢出的第一块要**按字节裁**。
/// </para>
/// </remarks>
public sealed class OutputTail
{
    private readonly int _maxBytes;
    private readonly List<byte[]> _chunks = [];

    private int _bytes;
    private bool _dropped;
    private long _total;

    /// <summary>建一个尾窗口。</summary>
    /// <param name="maxBytes">内存里最多留多少字节。</param>
    /// <exception cref="ArgumentOutOfRangeException">上限为负。</exception>
    public OutputTail(int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        _maxBytes = maxBytes;
    }

    /// <summary>内存窗口的字节上限。</summary>
    public int MaxBytes => _maxBytes;

    /// <summary>整流累计推入的字节数（不只是留住的那部分）。</summary>
    public long TotalBytes => _total;

    /// <summary>窗口是否因为上限丢过字节。</summary>
    public bool Dropped => _dropped;

    /// <summary>
    /// 推入一块。计数进整流总量；溢出窗口时把第一块按字节裁到刚好装下。
    /// </summary>
    /// <param name="chunk">一块原始字节。</param>
    /// <exception cref="ArgumentNullException"><paramref name="chunk"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 裁剪要 byte-exact。</b> 溢出量小于第一块长度时，那一块被 <c>subarray</c> 掉多余的前缀，
    /// 而不是整块丢弃；只有整块都不够装时才整块丢。两种情形都会置 <see cref="Dropped"/>。
    /// </remarks>
    public void Push(ReadOnlySpan<byte> chunk)
    {
        _total += chunk.Length;
        _chunks.Add(chunk.ToArray());
        _bytes += chunk.Length;

        while (_bytes > _maxBytes)
        {
            var head = _chunks[0];
            var excess = _bytes - _maxBytes;
            if (head.Length <= excess)
            {
                // 整块丢掉：剩下的窗口仍超上限，下一轮继续。
                _chunks.RemoveAt(0);
                _bytes -= head.Length;
            }
            else
            {
                // 按字节裁掉这块的前缀，让窗口**恰好**等于上限。
                _chunks[0] = head[excess..];
                _bytes -= excess;
            }

            _dropped = true;
        }
    }

    /// <summary>
    /// 按整流的字节坐标做一次增量读：返回自 <paramref name="fromByte"/> 起推入的全部内容。
    /// </summary>
    /// <param name="fromByte">从整流第几个字节开始（上一次读的 <see cref="OutputTailRead.NextOffset"/>；首次读传 0）。</param>
    /// <returns>增量文本、下一次读的偏移、是否 lossy。</returns>
    /// <remarks>
    /// <b>⚠️ <c>fromByte</c> 已经滑出窗口时，这次读是 <c>lossy</c> 的。</b> 窗口起点是
    /// <c>TotalBytes - 窗口字节数</c>；比它更早的位置已经在内存里不存在了。此时返回**整个**保留窗口，
    /// 缺口只能靠落盘文件捞回来（那半边留后）。把这种情况报成非 lossy 会让调用方以为没漏。
    /// </remarks>
    public OutputTailRead ReadFrom(long fromByte)
    {
        var windowStart = _total - _bytes;
        var (buffer, _) = Snapshot();
        var lossy = fromByte < windowStart;

        // ⚠️ lossy 时返回整个窗口；否则从 `fromByte - windowStart` 处切。
        //    下标必须是 int 且非负：窗口字节数就是 _bytes，不会越界。
        var offset = lossy ? 0 : (int)(fromByte - windowStart);
        var slice = offset >= buffer.Length ? [] : buffer[offset..];
        var text = System.Text.Encoding.UTF8.GetString(slice);

        return new OutputTailRead(text, _total, lossy);
    }

    /// <summary>
    /// 把留住的原始尾字节拷一份出来，连同它前面被截掉的整流字节数。
    /// </summary>
    /// <returns>独立的尾字节与截断前的总字节数。</returns>
    public (byte[] Bytes, long TotalBytes) Snapshot()
    {
        var result = new byte[_bytes];
        var offset = 0;
        foreach (var chunk in _chunks)
        {
            chunk.CopyTo(result.AsSpan(offset));
            offset += chunk.Length;
        }

        return (result, _total);
    }

    /// <summary>
    /// 收尾并给出最终输出：尾文本与「有没有被截断」。
    /// </summary>
    /// <returns>最终收集到的输出。</returns>
    public CollectedOutput Finalize()
    {
        var (bytes, _) = Snapshot();
        return new CollectedOutput(System.Text.Encoding.UTF8.GetString(bytes), _dropped);
    }
}

/// <summary>
/// 一次增量读的结果（上游 <c>readFrom</c> 的返回对象）。
/// </summary>
/// <param name="Delta">自上次读以来产生的文本。</param>
/// <param name="NextOffset">下一次读该传的整流偏移。</param>
/// <param name="Lossy">有未读字节已经滑出内存窗口，这次 delta 不完整。</param>
/// <remarks>
/// <b>⚠️ 上游这个对象还有一个可选的 <c>spillPath</c>。</b> 本片不落落盘那半边（见
/// <see cref="OutputTail"/> 的说明与 <c>C373</c>），所以这里**没有**那个字段——
/// 加一个恒 <see langword="null"/> 的字段会让「有落盘」与「没落盘」在类型上分不开。
/// </remarks>
public sealed record OutputTailRead(string Delta, long NextOffset, bool Lossy);
