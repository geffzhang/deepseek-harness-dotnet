using System.Text;

namespace Dsh.Tools;

/// <summary>追加一个输出块时的可选项（上游 <c>JobAppendOptions</c>）。</summary>
/// <param name="Channel">流标签（stdout/stderr）。</param>
/// <param name="GapBefore">这块之前是否发生过裁剪/跳读。</param>
public sealed record JobAppendOptions(string? Channel = null, bool? GapBefore = null);

/// <summary>一个对外交付的块（上游 <c>readFrom</c> 的 wire chunk）。</summary>
/// <param name="At">绝对字节偏移。</param>
/// <param name="Text">块内容。</param>
/// <param name="Channel">流标签；缺席时为 <see langword="null"/>。</param>
/// <param name="GapBefore">之前有跳读；缺席时为 <see langword="null"/>。</param>
public sealed record OutputChunk(long At, string Text, string? Channel = null, bool? GapBefore = null);

/// <summary>一次非消费读取的结果（上游 <c>JobOutputRead</c>）。</summary>
/// <param name="Chunks">与读取区间重叠的保留块。</param>
/// <param name="Next">继续读取的绝对偏移（总是 <see cref="OutputRing.Total"/>）。</param>
/// <param name="Lossy">请求的偏移之前是否已有字节被淘汰。</param>
public sealed record OutputRead(IReadOnlyList<OutputChunk> Chunks, long Next, bool Lossy);

/// <summary>
/// 一个 job 的有界输出环（上游 <c>jobs/jobs-local/src/ring.ts</c> 的 <c>OutputRing</c>）：
/// 块带绝对字节偏移、头部整块淘汰但偏移永不回退、任意偏移非消费读取。
/// </summary>
/// <remarks>
/// <b>⚠️ 淘汰只整块、偏移是绝对的。</b> 被淘汰的块不会把后面的块往前挪——
/// <c>earliest</c> 单调前进、<c>total</c> 是"下一个块从哪开始"。这样客户端拿到的
/// <c>at</c> 始终是日志里的真实位置，裁剪不会让偏移错位。
/// <para>
/// <b>⚠️ 唯一超大块只能保留 UTF-8 安全尾部。</b> 从 <c>len - cap</c> 起跳过 continuation
/// byte（<c>0b10xxxxxx</c>）再切，保证留下的文本不从码点中间开始；并把 <c>at</c> 推进到
/// 尾部起点、打上 <c>gapBefore</c>。
/// </para>
/// <para>
/// <b>⚠️ readFrom 返回整个重叠块，不按偏移切块。</b> 从块中间读时仍返回该块全文与原始
/// <c>at</c>；<c>next</c> 是 total 而非读取区间的末端。<c>lossy</c> 判定的是"请求偏移
/// 之前是否丢过字节"，不是"这次有没有返回块"。
/// </para>
/// </remarks>
public sealed class OutputRing
{
    private sealed class RingChunk
    {
        public long At { get; set; }
        public required string Text { get; set; }
        public int Bytes { get; set; }
        public string? Channel { get; set; }
        public bool? GapBefore { get; set; }
    }

    private readonly List<RingChunk> _chunks = [];

    /// <summary>保留块的字节总和。</summary>
    public int RetainedBytes { get; private set; }

    /// <summary>累计追加的 UTF-8 字节数（下一个块的起始偏移）。</summary>
    public long Total { get; private set; }

    /// <summary>最早保留字节的偏移（无保留块时等于 <see cref="Total"/>）。</summary>
    public long Earliest { get; private set; }

    /// <summary>
    /// 追加一个块并按 <paramref name="cap"/> 裁剪头部。
    /// </summary>
    /// <returns>空块返回 <see langword="false"/>（什么都没变）；否则 <see langword="true"/>。</returns>
    public bool Append(string text, JobAppendOptions? options, int cap)
    {
        if (text.Length == 0) return false;

        var bytes = Encoding.UTF8.GetByteCount(text);
        _chunks.Add(new RingChunk
        {
            At = Total,
            Text = text,
            Bytes = bytes,
            Channel = options?.Channel,
            GapBefore = options?.GapBefore,
        });
        Total += bytes;
        RetainedBytes += bytes;
        Trim(cap);
        return true;
    }

    /// <summary>淘汰头部整块直到适应 <paramref name="cap"/>；单个超大块只留安全尾部。</summary>
    public void Trim(int cap)
    {
        while (RetainedBytes > cap && _chunks.Count > 1)
        {
            var dropped = _chunks[0];
            _chunks.RemoveAt(0);
            RetainedBytes -= dropped.Bytes;
        }

        if (_chunks.Count == 1)
        {
            var single = _chunks[0];
            if (single.Bytes > cap)
            {
                var (tail, tailBytes) = Utf8Tail(single.Text, cap);
                single.At += single.Bytes - tailBytes;
                single.Text = tail;
                single.Bytes = tailBytes;
                single.GapBefore = true;
                RetainedBytes = tailBytes;
            }
        }

        Earliest = _chunks.Count == 0 ? Total : _chunks[0].At;
    }

    /// <summary>读取与 <c>[from, total)</c> 重叠的保留块（非消费）。</summary>
    public OutputRead ReadFrom(long from)
    {
        var chunks = new List<OutputChunk>();
        foreach (var chunk in _chunks)
        {
            if (chunk.At + chunk.Bytes <= from) continue;
            chunks.Add(new OutputChunk(chunk.At, chunk.Text, chunk.Channel, chunk.GapBefore));
        }

        return new OutputRead(chunks, Total, from < Earliest);
    }

    /// <summary><paramref name="text"/> 的 UTF-8 安全尾部，不超过 <paramref name="maxBytes"/>。</summary>
    private static (string Text, int Bytes) Utf8Tail(string text, int maxBytes)
    {
        var raw = Encoding.UTF8.GetBytes(text);
        var start = raw.Length - maxBytes;
        while (start < raw.Length && (raw[start] & 0xC0) == 0x80)
        {
            start += 1;
        }

        var length = raw.Length - start;
        return (Encoding.UTF8.GetString(raw, start, length), length);
    }
}
