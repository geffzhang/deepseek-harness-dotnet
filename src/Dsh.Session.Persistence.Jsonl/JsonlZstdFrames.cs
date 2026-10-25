namespace Dsh.Session.Persistence.Jsonl;

using System.Buffers.Binary;
using Dsh.Session.Format;

/// <summary>一个**结构完整**的 Zstandard 帧在容器里占的字节区间（上游 <c>ZstdFrameRange</c>）。</summary>
/// <param name="Start">含端起点。</param>
/// <param name="End">不含端终点。</param>
public readonly record struct JsonlZstdFrameRange(int Start, int End);

/// <summary>一段拼接帧流的结构扫描结果（上游 <c>ZstdFrameScan</c>）。</summary>
/// <param name="Frames">按文件顺序排好的完整帧。</param>
/// <param name="TornStart">
/// 最后一个**不完整**帧的起点；没有撕裂尾巴时为空。
/// </param>
/// <remarks>
/// <para>
/// <b><see cref="TornStart"/> 必须是可空整数，不能拿 <c>-1</c> 或 <c>0</c> 当哨兵。</b>
/// 上游返回的是 <c>{ frames }</c> 或 <c>{ frames, tornStart }</c> 两种**键集合不同的对象**，
/// 而 <c>tornStart</c> 的合法值里就有 <c>0</c>（整份产物就是一个撕裂帧，最常见的情形）。
/// 用 <c>0</c> 表示"没有"会让"第一个字节就开始撕裂"和"一切完好"变成同一件事；
/// 用 <c>-1</c> 表示"没有"则要靠注释记住这个约定，而 <c>null</c> 在类型上就说清楚了。
/// </para>
/// <para>
/// <b>"撕裂"与"非法"是两件事，动作相反。</b> 撕裂 = 文件在帧中间结束，是崩溃现场，
/// 读路径要能从中捞出已完成的记录、写路径要把它截掉重写；非法 = 帧头保留位被置、
/// 块类型是保留值、魔数不对——这只能是数据损坏，必须拒。混成一种会让恢复逻辑去"修复"
/// 一份真正损坏的文件，反过来又会让一份只是没写完的日志被报成损坏。
/// </para>
/// </remarks>
public sealed record JsonlZstdFrameScan(IReadOnlyList<JsonlZstdFrameRange> Frames, int? TornStart);

/// <summary>拼接 Zstandard 帧流的结构扫描器（上游 <c>zstd.ts</c> 的 <c>scanZstdFrames</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么手写解析，而不是问 zstd 库要帧长度。</b> 两个现成手段都不能用：
/// <c>Decompressor.UnwrapStream</c> 会**跨帧续解**（两帧拼接喂进去，它把两帧都解完，
/// <c>consumed</c> 报整段长度），<c>ZSTD_findFrameCompressedSize</c> 对撕裂输入只返回一个
/// 错误码、给不出"已找到几帧 + 从哪个字节开始断"（本仓开工时用探针实测过两种）。
/// 上游也是同一个理由：它要的答案是"完整帧到哪、撕裂从哪开始"，而库只能回答"这一帧多长"。
/// </para>
/// <para>
/// <b>它不解压任何块。</b> 只走帧头 4 字节魔数 + 1 字节 descriptor + 变长头 + 3 字节块头 +
/// 载荷长度 + 可选 4 字节校验和。所以它能在**不碰压缩数据**的前提下把一份日志切成帧——
/// 这正是"列表只读头帧、不去解坏掉的事件帧"那种优化的前提。
/// </para>
/// <para>
/// <b>错误文案里的字节号是"出事那个字节"，不是"下一个字节"。</b> 帧头保留位报
/// <c>offset - 1</c>（descriptor 自己的位置）、块类型保留值报 <c>offset - 3</c>
/// （块头三字节的第一个），而魔数不对报的是 <c>offset</c>（帧起点，因为此时还没推进）。
/// 这三个偏移看起来不一致，但都是用户拿去 <c>xxd</c> 里定位的坐标，改写会让用户找到错误的字节。
/// </para>
/// </remarks>
public static class JsonlZstdFrames
{
    /// <summary>Zstandard 帧魔数，按小端读出的值（上游 <c>ZSTD_MAGIC</c>）。</summary>
    /// <remarks>磁盘上的字节序列是 <c>28 B5 2F FD</c>；按小端读成 <c>uint</c> 才是这个常量。</remarks>
    public const uint FrameMagic = 0xFD2FB528;

    /// <summary>扫描一段完整的产物字节，切出结构完整的帧。</summary>
    /// <param name="buffer">当前产物里已有的全部字节。</param>
    /// <param name="maxFrames">
    /// 最多返回几帧，用于"只读头帧"的场景。默认不设限。
    /// </param>
    /// <returns>完整帧区间，外加一个可选的撕裂尾巴起点。</returns>
    /// <exception cref="SessionFormatException">
    /// 帧结构非法：魔数不对、帧头保留位被置、块类型是保留值 <c>0x03</c>。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b><paramref name="maxFrames"/> 的比较发生在 <c>push</c> 之后，所以传 <c>0</c> 不是"一帧都不要"。</b>
    /// 上游写的是 <c>if (frames.length === maxFrames) return</c>，<c>0</c> 这个取值永远不会在
    /// 第一次 push 之后成立（长度已经是 1），于是 <c>0</c> 等价于"不设限"。这个怪癖必须照抄：
    /// 把它"修正"成"<c>0</c> 返回空"会让任何一个用 <c>0</c> 表达"没设限"的调用方静默地读到零帧，
    /// 而零帧在上层是"产物存在但没有帧"，是一条会触发损坏判定的分支。
    /// </para>
    /// <para>
    /// <b>提前返回的那条路上，已经找到的帧要一起交出去。</b> 撕裂不是"整段作废"——
    /// 前面那些完整帧是真数据，恢复逻辑要靠它们重建出破坏点之前的全部记录。
    /// </para>
    /// </remarks>
    public static JsonlZstdFrameScan Scan(ReadOnlySpan<byte> buffer, int maxFrames = int.MaxValue)
    {
        var frames = new List<JsonlZstdFrameRange>();
        var offset = 0;

        while (offset < buffer.Length)
        {
            var start = offset;

            // 连魔数都不齐：整段产物至此结束，这个位置就是撕裂点。
            if (buffer.Length - offset < 4)
            {
                return new JsonlZstdFrameScan(frames, start);
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer[offset..]) != FrameMagic)
            {
                throw new SessionFormatException(
                    $"corrupt Zstandard session log: invalid frame magic at byte {offset}");
            }

            offset += 4;

            // 魔数刚好是最后四个字节：帧从这里开始，但 descriptor 还没来。
            if (offset == buffer.Length)
            {
                return new JsonlZstdFrameScan(frames, start);
            }

            var descriptor = buffer[offset];
            offset += 1;

            // descriptor 的 bit 3/4 是"保留，必须为 0"。非零只可能来自损坏或未来的格式。
            if ((descriptor & 0x18) != 0)
            {
                throw new SessionFormatException(
                    $"corrupt Zstandard session log: reserved frame-header bit at byte {offset - 1}");
            }

            var contentSizeFlag = descriptor >> 6;
            var singleSegment = (descriptor & 0x20) != 0;
            var checksummed = (descriptor & 0x04) != 0;
            var dictionaryFlag = descriptor & 0x03;

            // dictionaryFlag 的 3 是转义值：编码 4 字节的字典 ID（0/1/2 就是字面字节数）。
            var dictionaryBytes = dictionaryFlag == 3 ? 4 : dictionaryFlag;

            // singleSegment 时帧不带 window descriptor，但**必须**带 1 字节内容长度；
            // 换句话说 contentSizeFlag == 0 时，这一位的意义由 singleSegment 决定。
            var contentSizeBytes = contentSizeFlag == 0
                ? (singleSegment ? 1 : 0)
                : 1 << contentSizeFlag;

            var remainingHeaderBytes = (singleSegment ? 0 : 1) + dictionaryBytes + contentSizeBytes;
            if (buffer.Length - offset < remainingHeaderBytes)
            {
                return new JsonlZstdFrameScan(frames, start);
            }

            offset += remainingHeaderBytes;

            // 块序列。至少要读到一个 lastBlock 才算帧完整。
            while (true)
            {
                if (buffer.Length - offset < 3)
                {
                    return new JsonlZstdFrameScan(frames, start);
                }

                // 三字节块头，小端。24 位装的是 lastBlock(1) + blockType(2) + blockSize(21)。
                var blockHeader = buffer[offset]
                    | (buffer[offset + 1] << 8)
                    | (buffer[offset + 2] << 16);
                offset += 3;

                var lastBlock = (blockHeader & 1) != 0;
                var blockType = (blockHeader >> 1) & 0x03;
                var blockSize = blockHeader >> 3;

                // 0x03 是保留块类型；继续按 blockSize 跳过去等于替一份坏文件编造结构。
                if (blockType == 0x03)
                {
                    throw new SessionFormatException(
                        $"corrupt Zstandard session log: reserved block type at byte {offset - 3}");
                }

                // RLE 块（类型 1）的"大小"是被重复字节的个数，**载荷只有 1 字节**。
                // 把 blockSize 当载荷长度会立刻读越界，或者在块边界上漂移。
                var payloadBytes = blockType == 0x01 ? 1 : blockSize;
                if (buffer.Length - offset < payloadBytes)
                {
                    return new JsonlZstdFrameScan(frames, start);
                }

                offset += payloadBytes;

                if (lastBlock)
                {
                    break;
                }
            }

            if (checksummed)
            {
                if (buffer.Length - offset < 4)
                {
                    return new JsonlZstdFrameScan(frames, start);
                }

                offset += 4;
            }

            frames.Add(new JsonlZstdFrameRange(start, offset));

            if (frames.Count == maxFrames)
            {
                return new JsonlZstdFrameScan(frames, null);
            }
        }

        return new JsonlZstdFrameScan(frames, null);
    }
}
