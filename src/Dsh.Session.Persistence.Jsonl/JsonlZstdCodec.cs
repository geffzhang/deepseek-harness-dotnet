namespace Dsh.Session.Persistence.Jsonl;

using System.Buffers;
using System.Text;
using Dsh.Session.Format;
using ZstdSharp;
using ZstdSharp.Unsafe;

/// <summary>JSONL 后端的 Zstandard 编解码原语（上游 <c>zstd.ts</c> 除了扫描器以外的部分）。</summary>
/// <remarks>
/// <para>
/// <b>帧边界不在这里决定。</b> 唯一真源是 <see cref="JsonlZstdFrames.Scan"/>：它先算出
/// "每个完整帧的字节区间 + 撕裂从哪开始"，本类只负责"给我一帧的字节，我给你明文"。
/// 上游是同一个分工，而本仓的第三方向 <c>ZstdSharp</c> 让这个分工变成**必须**：
/// <c>Decompressor.UnwrapStream</c> 会跨帧续解——两帧拼接喂进去，它把两帧都解完、
/// <c>consumed</c> 报整段长度，所以任何"靠解压器自己停在哪"来切帧的写法都会把多帧
/// 悄悄合并成一帧，症状是记录的条数对、帧的条数错（而帧条数正是恢复逻辑的判据）。
/// </para>
/// <para>
/// <b>两条 offset 与 bytesWritten 的口径都已经量过（不是从文档抄的）：</b>
/// 撕裂输入返回 <see cref="OperationStatus.NeedMoreData"/> 且**不抛**，
/// 坏校验返回 <see cref="OperationStatus.InvalidData"/> 且**也不抛**。
/// 前者是崩溃现场、后者是数据损坏，必须在返回值上分开判；靠 <c>catch</c> 抓其中一种
/// 会让另一种静默地变成"解出了零字节"，于是一份校验坏掉的帧被当成空帧读过去。
/// </para>
/// </remarks>
public static class JsonlZstdCodec
{
    /// <summary>一次往解码目标缓冲区里灌多少字节（上游 <c>DECODE_CHUNK_SIZE</c>）。</summary>
    /// <remarks>
    /// 上游这个常量属于"私有句柄解码器"的实现细节（复用一块 1 MiB 输出缓冲）。
    /// 本仓没有那块复用缓冲（见 <see cref="JsonlZstdFrameDecoder"/> 的说明），但这个大小
    /// 仍然是对齐点：它决定"一帧明文跨几个块被取出"，而 <c>UnwrapStream</c> 在目标缓冲区
    /// 装满时返回 <see cref="OperationStatus.DestinationTooSmall"/> 并要求续调，
    /// 所以它同时是那个续调循环的步长。
    /// </remarks>
    public const int DecodeChunkSize = 1024 * 1024;

    /// <summary>把一段 JSONL 字节压成一个独立的、带校验和的 Zstandard 帧。</summary>
    /// <param name="input">一个头行或一批持久化事件的字节。</param>
    /// <returns>完整的一帧。</returns>
    /// <remarks>
    /// <para>
    /// <b><c>ZSTD_c_checksumFlag</c> 必须显式置 1。</b> 不置时帧头 descriptor 是 <c>0x20</c>，
    /// 置了才是 <c>0x24</c>——差的就是 <c>0x04</c> 这一位，而它同时决定"帧尾有没有 4 字节校验和"。
    /// 缺了它，<see cref="JsonlZstdFrames.Scan"/> 算出的帧尾会少 4 字节，整条链从第二帧开始错位。
    /// 上游的 <c>CHECKSUM_OPTIONS</c> 就是为这一位存在的。
    /// </para>
    /// <para>
    /// <b>压缩后的字节不保证与上游逐字节相同。</b> 这是已登记的差异 <c>S001</c>：等价口径是
    /// "解压后一致 + 双向互读"，不做字节级比对。实测发现本仓与 Node 在默认档位下产出的帧
    /// 恰好一致，但那是巧合，不是契约——任何一侧换档位就会漂。
    /// </para>
    /// </remarks>
    public static byte[] CompressFrame(ReadOnlySpan<byte> input)
    {
        using var compressor = new Compressor();
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
        return compressor.Wrap(input).ToArray();
    }

    /// <summary>把一段文本按 UTF-8 编码后压成一帧（上游接受 <c>Buffer | string</c>）。</summary>
    /// <param name="input">头行或事件行的文本。</param>
    /// <returns>完整的一帧。</returns>
    /// <remarks>只做编码转发，压缩规则与 <see cref="CompressFrame(ReadOnlySpan{byte})"/> 同一份。</remarks>
    public static byte[] CompressFrame(string input) => CompressFrame(Encoding.UTF8.GetBytes(input));

    /// <summary>解压**一帧**并校验它的校验和。</summary>
    /// <param name="input">从某一帧起点到它 <c>End</c> 的字节（可以更长，尾随部分会被忽略）。</param>
    /// <returns>该帧的明文。</returns>
    /// <exception cref="SessionFormatException">帧结构非法或校验和不符。</exception>
    /// <remarks>
    /// <para>
    /// <b>只交第一帧的明文，这一点是照上游量的、不是想出来的。</b> 上游用的是 Node 的
    /// 一次性 <c>zstdDecompressSync</c>；实测两帧拼接喂给它，它只返回第一帧的明文、
    /// 停在第一帧边界上。而 <c>ZstdSharp</c> 的 <c>UnwrapStream</c> 是流式的、会继续解第二帧，
    /// 所以这里必须先 <see cref="JsonlZstdFrames.Scan"/> 切出第一帧再交出去——
    /// 少了这一步，"一帧一解"的语义就变成了"一次全解"。
    /// </para>
    /// <para>
    /// <b>撕裂的帧不抛，返回已解出的完整块。</b> 这也是量的：Node 的一次性解压在任意位置
    /// 截断都不抛，只是把已经解完的块交出来（截在第一个块之前就返回空）。
    /// <c>UnwrapStream</c> 报 <see cref="OperationStatus.NeedMoreData"/>，对应动作相同。
    /// 校验收紧到"必须先结构完整才解"会让这些调用方各自补一遍同样的判断。
    /// </para>
    /// </remarks>
    public static byte[] DecompressFrame(ReadOnlySpan<byte> input)
    {
        var scan = JsonlZstdFrames.Scan(input);
        return scan.Frames.Count > 0
            ? Drain(input[..scan.Frames[0].End])
            : Drain(input);
    }

    /// <summary>从一段**已知不完整**的帧里捞出已经能解出来的明文。</summary>
    /// <param name="input">从一个已知撕裂帧的起点到产物末尾的字节。</param>
    /// <returns>已经解完的那些块产生的明文；一个块都没解完时是空数组。</returns>
    /// <exception cref="SessionFormatException">帧校验和不符（此时帧其实完整，但内容坏了）。</exception>
    /// <remarks>
    /// <para>
    /// <b>调用方必须自己先确定撕裂边界</b>——这正是它不接受"整段产物"的原因：喂进来一段
    /// 前面还有完整帧的字节，它会把那些帧一起解掉，而调用方拿到的明文就不再对应"撕裂帧前缀"。
    /// 上游的原话是 "callers must establish the torn frame boundary before using this helper"。
    /// </para>
    /// <para>
    /// <b>它与 <see cref="DecompressFrame"/> 的实现是同一个循环，这是量出来的、不是偷懒。</b>
    /// 上游给了两个不同的 <c>finishFlush</c>（默认 <c>ZSTD_e_end</c> 与 <c>ZSTD_e_flush</c>），
    /// 但实测两者在完整帧、撕裂帧、坏校验帧上**逐字节同结果**——差别只存在于"帧已完整时要不要
    /// 收尾"，而帧完整时两个档位都会收尾。保留两个入口是为了不让调用方的意图消失
    /// （"我在修一份撕裂的日志"与"我在读一帧完整数据"是两件事），而不是因为行为有别。
    /// </para>
    /// </remarks>
    public static byte[] DecompressPrefix(ReadOnlySpan<byte> input) => Drain(input);

    /// <summary>创建一个"一帧一解"的帧解码器（上游 <c>createZstdFrameDecoder</c>）。</summary>
    /// <returns>尚未启动的解码器。</returns>
    public static JsonlZstdFrameDecoder CreateFrameDecoder() => new();

    /// <summary>把一段字节喂给 zstd，取回它能解出的全部明文。</summary>
    /// <param name="input">待解字节。</param>
    /// <returns>明文。</returns>
    /// <exception cref="SessionFormatException">无效数据，或解码器原地打转。</exception>
    /// <remarks>
    /// <para>
    /// <b>三个返回码都要判，尤其是 <see cref="OperationStatus.InvalidData"/> 不抛这件事。</b>
    /// 若只按"抛没抛"分派，坏校验的帧会走进"成功但零字节"的路径，被上层当成一份空日志。
    /// </para>
    /// <para>
    /// <b>续调循环必须有"零进度"出口。</b> 目标缓冲区满时返回
    /// <see cref="OperationStatus.DestinationTooSmall"/>，此时可能 <c>consumed == 0</c>
    /// 却仍有输出要排空（实测：目标 1 字节、明文 7 字节时，连续几次都是
    /// <c>consumed=0, written=1</c>，排完才 <c>Done</c>）。所以既不能"零消费就退出"
    /// （会丢明文），也不能"零进度也继续转"（会死循环）——判据是**两者同时为零**。
    /// </para>
    /// <para>
    /// <b>它是 <c>internal</c> 而不是 <c>private</c>，因为帧解码器要走这一条。</b>
    /// 解码器手上已经有 <see cref="JsonlZstdFrames.Scan"/> 算好的精确区间，
    /// 再调一次 <see cref="DecompressFrame"/> 会**多扫一遍**同一帧；
    /// 而多扫一遍不只是慢——它会把"区间其实是错的"这种内部 bug 变成一次静默的重新切帧，
    /// 掩盖掉真正该炸的地方。
    /// </para>
    /// </remarks>
    internal static byte[] Drain(ReadOnlySpan<byte> input)
    {
        using var decompressor = new Decompressor();
        var buffer = ArrayPool<byte>.Shared.Rent(DecodeChunkSize);
        try
        {
            using var output = new MemoryStream();
            var source = input;
            while (true)
            {
                var status = decompressor.UnwrapStream(
                    source, buffer.AsSpan(0, DecodeChunkSize), out var consumed, out var written);
                if (written > 0)
                {
                    output.Write(buffer, 0, written);
                }

                source = source[consumed..];

                if (status == OperationStatus.Done || status == OperationStatus.NeedMoreData)
                {
                    return output.ToArray();
                }

                if (status != OperationStatus.DestinationTooSmall)
                {
                    throw new SessionFormatException(
                        "corrupt Zstandard session log: frame failed validation (checksum mismatch or corrupted block)");
                }

                if (consumed == 0 && written == 0)
                {
                    throw new SessionFormatException(
                        "corrupt Zstandard session log: frame decoder made no progress");
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

/// <summary>"一帧一解"的 Zstandard 帧解码器（上游 <c>ZstdFrameDecoder</c> 的两个实现合一）。</summary>
/// <remarks>
/// <para>
/// <b>上游有两个实现，本仓只有一个——已登记差异 <c>C159</c>。</b> 上游的
/// <c>NodePrivateZstdFrameDecoder</c> 走的是 Node 的**私有** stream 句柄（<c>_handle.writeSync</c>），
/// 目的是复用原生 zstd 上下文与 1 MiB 输出块，绕开"Node 只公开一次性同步解压"的限制；
/// 探不到那个私有形状时回落到 <c>PublicZstdFrameDecoder</c>。本仓没有"私有形状"这回事：
/// <c>ZstdSharp</c> 的 <c>Decompressor</c> 本身就是可复用的同步对象，一个实现就够。
/// 两个类在行为上本来就是**可互换**的（上游有一条专门的 spec 断言这点），所以合成一个
/// 不改变任何可观察行为，只是消掉了"运行时形状探测"这一层。
/// </para>
/// <para>
/// <b>生命周期是两态，而且第一次 <c>Decode</c> 之后就永久关闭。</b> 这与"顺手做得更宽松"的
/// 直觉相反：解码器持有可能很大的中间状态，上游选择"解完一轮就关"，调用方要解第二批必须重新
/// 建一个。本仓照抄，因为调用方（后端读路径）用一次就是一次，而放宽会掩盖"同一个解码器被
/// 复用于两份产物"这种真正的错误。
/// </para>
/// <para>
/// <b>交出的是独立数组，不是复用缓冲的视图。</b> 上游能只保证"下一帧推进之前有效"是因为它
/// 复用一块 1 MiB 的 scratch；本仓每帧现分配，保证更强。这不构成差异——更强的保证不会让
/// 任何遵守上游契约的调用方出错。
/// </para>
/// <para>
/// <b>惰性是契约的一部分。</b> 构造返回的对象在**第一次枚举**之前不算启动；上游的
/// <c>decode()</c> 是生成器，同样要到 <c>next()</c> 才执行状态检查。所以先建迭代器、
/// 再建第二个迭代器是合法的（第二个也不会立刻抛），只有真正开始枚举才抛。
/// </para>
/// </remarks>
public sealed class JsonlZstdFrameDecoder
{
    private bool _started;
    private bool _closed;

    /// <summary>按顺序解出每一帧的明文。</summary>
    /// <param name="source">拼接帧字节。</param>
    /// <param name="frames">本段字节里结构完整的帧区间，按 <see cref="JsonlZstdFrames.Scan"/> 的结果给。</param>
    /// <returns>一帧一个明文数组，顺序与 <paramref name="frames"/> 相同。</returns>
    /// <exception cref="InvalidOperationException">已经启动过，或已经关闭。</exception>
    /// <exception cref="SessionFormatException">某一帧解不开（消息里带该帧的起始字节号）。</exception>
    /// <remarks>
    /// <b>失败只带帧起点，不带帧序号。</b> 上游的文案是
    /// <c>frame at byte {start} failed validation</c>——字节号是用户拿去 <c>xxd</c> 里定位的坐标，
    /// 而"第 N 帧"在一份被截断或拼接过的产物里根本数不准。
    /// </remarks>
    public IEnumerable<byte[]> Decode(ReadOnlyMemory<byte> source, IEnumerable<JsonlZstdFrameRange> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);

        if (_started)
        {
            throw new InvalidOperationException("Zstandard frame decoder was already started");
        }

        if (_closed)
        {
            throw new InvalidOperationException("cannot start a closed Zstandard frame decoder");
        }

        _started = true;
        try
        {
            var memory = source;
            foreach (var frame in frames)
            {
                byte[] plaintext;
                try
                {
                    plaintext = JsonlZstdCodec.Drain(memory.Span[frame.Start..frame.End]);
                }
                catch (SessionFormatException error)
                {
                    throw new SessionFormatException(
                        $"corrupt Zstandard session log: frame at byte {frame.Start} failed validation", error);
                }

                yield return plaintext;
            }
        }
        finally
        {
            Close();
        }
    }

    /// <summary>释放解码器；重复调用无害。</summary>
    /// <remarks>与上游一致：关闭之后再 <see cref="Decode"/> 会抛，而不是静默重建。</remarks>
    public void Close() => _closed = true;
}
