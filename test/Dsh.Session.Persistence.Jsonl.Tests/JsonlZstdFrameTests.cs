namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Text;
using Dsh.Session.Format;

/// <summary>Zstandard 帧容器 —— 上游 <c>zstd.ts</c> 与两个解码器的对等物。</summary>
/// <remarks>
/// <para>
/// 这一层有两个真源，所以用例分成两组。**帧结构**（<see cref="JsonlZstdFrames.Scan"/>）
/// 的合格标准不是"能解压"——解压器能容忍的坏结构很多；合格标准是"帧尾算得准"，
/// 而它一旦偏一字节，后面每一帧都跟着错位，症状是"事件条数对、帧条数错"。
/// 所以结构组全部用**上游自己手搓的字节**当对照（<c>emptyStructuralFrame</c> 那几个
/// descriptor 变体），加上一份 <b>Node 产出的真实帧</b>——两份都不来自本仓的实现。
/// </para>
/// <para>
/// **解压语义**组的对照是另一个来源：上游用 Node 的一次性 <c>zstdDecompressSync</c>，
/// 而本仓用 <c>ZstdSharp</c> 的流式 <c>UnwrapStream</c>，两者在三个面上**不一样**，
/// 而且三条都是实测出来的（探针跑在 <c>h2d</c> 开工时）：
/// ① Node 对撕裂输入从不抛、只交出已解完的块；<c>UnwrapStream</c> 报 <c>NeedMoreData</c>，
/// 同样不抛——这条一致，但要靠判返回值而不是靠 <c>catch</c>；
/// ② 坏校验时 Node 抛、<c>UnwrapStream</c> 返回 <c>InvalidData</c> 且**不抛**——
/// 这条不一致，必须自己转成异常，否则坏帧会变成"成功但零字节"；
/// ③ 两帧拼接时 Node 只解第一帧就停、<c>UnwrapStream</c> 会继续解第二帧
/// （实测 <c>consumed</c> 报整段长度）——这条不一致，所以帧边界只能靠
/// <see cref="JsonlZstdFrames.Scan"/> 切，绝不能靠 <c>consumed</c>。
/// </para>
/// </remarks>
public sealed class JsonlZstdFrameTests
{
    /// <summary>磁盘上的帧魔数字节序列。</summary>
    private static readonly byte[] Magic = [0x28, 0xB5, 0x2F, 0xFD];

    /// <summary>
    /// 一份 Node 22.22.2 产出的帧，明是 <c>"header\n"</c>。
    /// </summary>
    /// <remarks>
    /// 现场的产出命令：<c>zstdCompressSync(Buffer.from('header\n'),
    /// { params: { [constants.ZSTD_c_checksumFlag]: 1 } })</c>。
    /// 它在这里的作用是**独立来源的字节**：帧尾算得对不对由两组不同的实现同时同意才算数，
    /// 而本仓与上游恰好产出同一个字节序列这件事**不作为断言**（已登记差异 <c>S001</c>）。
    /// </remarks>
    private static readonly byte[] NodeHeaderFrame =
        Convert.FromHexString("28b52ffd24073900006865616465720ace55d13b");

    /// <summary>同一命令产出的 <c>"event\n"</c> 帧。</summary>
    private static readonly byte[] NodeEventFrame =
        Convert.FromHexString("28b52ffd24063100006576656e740a78092fa3");

    /// <summary>同一命令产出的空明文帧。</summary>
    private static readonly byte[] NodeEmptyFrame =
        Convert.FromHexString("28b52ffd240001000099e9d851");

    // ---------------------------------------------------------------- 帧结构

    /// <summary>空产物既没有帧、也没有撕裂尾巴 —— 这两件事在恢复逻辑里是相反的。</summary>
    [Fact]
    public void AnEmptyArtifactHasNoFramesAndNoTornTail()
    {
        var scan = JsonlZstdFrames.Scan([]);

        Assert.Empty(scan.Frames);
        Assert.Null(scan.TornStart);
    }

    /// <summary>拼接帧按文件顺序切出，且第一帧能解回原来的明文。</summary>
    [Fact]
    public void ConcatenatedFramesAreRangedInFileOrder()
    {
        var first = JsonlZstdCodec.CompressFrame("header\n");
        var second = JsonlZstdCodec.CompressFrame("event\n");
        var stream = Concat(first, second);

        var scan = JsonlZstdFrames.Scan(stream);

        Assert.Null(scan.TornStart);
        Assert.Equal(
            [new JsonlZstdFrameRange(0, first.Length), new JsonlZstdFrameRange(first.Length, stream.Length)],
            scan.Frames);
        Assert.Equal("header\n", Encoding.UTF8.GetString(JsonlZstdCodec.DecompressFrame(stream)));
        Assert.Equal("event\n", Encoding.UTF8.GetString(
            JsonlZstdCodec.DecompressFrame(stream[scan.Frames[1].Start..])));
    }

    /// <summary>只读头帧的场景：给了上限就停在那里，且不报撕裂。</summary>
    [Fact]
    public void TheFrameLimitStopsAfterTheGivenCount()
    {
        var first = JsonlZstdCodec.CompressFrame("header\n");
        var stream = Concat(first, JsonlZstdCodec.CompressFrame("event\n"));

        var scan = JsonlZstdFrames.Scan(stream, 1);

        Assert.Equal([new JsonlZstdFrameRange(0, first.Length)], scan.Frames);
        Assert.Null(scan.TornStart);
    }

    /// <summary>
    /// 上限 <c>0</c> 意味着**不设限**，而不是"一帧都不要"。
    /// </summary>
    /// <remarks>
    /// 上游写的是 <c>if (frames.length === maxFrames) return</c>，比较发生在 push 之后，
    /// 于是 <c>0</c> 永远不成立。把它"修正"成返回空会让任何用 <c>0</c> 表达"没设限"的
    /// 调用方静默读到零帧，而零帧在上层是"产物存在但没有帧"——一条会触发损坏判定的分支。
    /// </remarks>
    [Fact]
    public void AZeroFrameLimitMeansNoLimit()
    {
        var stream = Concat(
            JsonlZstdCodec.CompressFrame("header\n"),
            JsonlZstdCodec.CompressFrame("event\n"));

        var scan = JsonlZstdFrames.Scan(stream, 0);

        Assert.Equal(2, scan.Frames.Count);
    }

    /// <summary>五种帧头变体（含字典 ID、内容长度标志、校验位）都要算到帧尾。</summary>
    /// <remarks>
    /// descriptor 的每一段都参与长度计算：<c>0x00</c> 是非单段无内容长度、<c>0x21</c> 是单段加
    /// 1 字节字典 ID、<c>0x42</c> 带 2 字节内容长度、<c>0x83</c> 带 4 字节字典 ID 与 2 字节内容长度、
    /// <c>0xE3</c> 的 contentSizeFlag 是 3（8 字节内容长度）。少算一段就少算 1/2/4/8 字节。
    /// </remarks>
    [Theory]
    [InlineData(0x00)]
    [InlineData(0x21)]
    [InlineData(0x42)]
    [InlineData(0x83)]
    [InlineData(0xE3)]
    public void EveryHeaderVariantIsMeasuredExactly(int descriptor)
    {
        var frame = EmptyStructuralFrame((byte)descriptor);

        var scan = JsonlZstdFrames.Scan(frame);

        Assert.Equal([new JsonlZstdFrameRange(0, frame.Length)], scan.Frames);
        Assert.Null(scan.TornStart);
    }

    /// <summary>RLE 块的载荷只有 1 字节 —— 块头里那个数是被重复的**次数**，不是载荷长度。</summary>
    /// <remarks>
    /// 上游那个夹具的 <c>blockSize</c> 恰好是 <c>1</c>，于是"按类型取 1"和"按 blockSize 取"
    /// 给出同一个答案——它证明不了这条规则。这里补一个 <c>blockSize = 5</c> 的 RLE 块：
    /// 载荷仍然是 1 字节，若实现按 <c>blockSize</c> 跳就立刻读越界。
    /// </remarks>
    [Fact]
    public void AnRleBlockContributesOnePayloadByte()
    {
        // descriptor 0x20：单段、无校验、contentSizeFlag 0 → 1 字节内容长度（0x01）。
        // 块头 (1<<3)|(1<<1)|1 = 0x0B：lastBlock、blockType 1（RLE）、blockSize 1。
        var upstream = Concat(Magic, [0x20, 0x01], [0x0B, 0x00, 0x00], [0x41]);
        // 块头 (5<<3)|(1<<1)|1 = 0x2B：同样的 RLE，但"重复 5 次"；载荷依旧 1 字节。
        var repeatedFive = Concat(Magic, [0x20, 0x05], [0x2B, 0x00, 0x00], [0x41]);

        Assert.Equal(
            [new JsonlZstdFrameRange(0, upstream.Length)],
            JsonlZstdFrames.Scan(upstream).Frames);
        Assert.Equal(
            [new JsonlZstdFrameRange(0, repeatedFive.Length)],
            JsonlZstdFrames.Scan(repeatedFive).Frames);
    }

    /// <summary>一个帧里多个块：只有 <c>lastBlock</c> 置位那一块才是帧尾。</summary>
    [Fact]
    public void TwoBlocksInOneFrameAreWalked()
    {
        var frame = Concat(
            Magic,
            [0x20, 0x00],
            [0x00, 0x00, 0x00],
            [0x01, 0x00, 0x00]);

        var scan = JsonlZstdFrames.Scan(frame);

        Assert.Equal([new JsonlZstdFrameRange(0, frame.Length)], scan.Frames);
    }

    /// <summary>
    /// 缺一个校验字节 = 撕裂，不是损坏。
    /// </summary>
    /// <remarks>
    /// 这是"崩溃现场"的典型形状：最后 4 字节只落了 3 个。它的明文其实完好（实测 Node 与
    /// <c>UnwrapStream</c> 都能解出全文明文），所以恢复逻辑要的是"从第 0 字节开始撕裂"
    /// 这个答案，而不是一句"日志损坏"。
    /// </remarks>
    [Fact]
    public void AMissingChecksumByteLeavesTheFrameTorn()
    {
        var frame = EmptyStructuralFrame(0x24);

        var short_ = JsonlZstdFrames.Scan(frame[..^1]);
        var whole = JsonlZstdFrames.Scan(frame);

        Assert.Empty(short_.Frames);
        Assert.Equal(0, short_.TornStart);
        Assert.Equal([new JsonlZstdFrameRange(0, frame.Length)], whole.Frames);
    }

    /// <summary>
    /// 帧还没读完就结束 —— 六种截断位置全部是撕裂、全部报同一帧的起点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 六个位置对应六个"读到一半"的阶段：魔数不足 4 字节、魔数刚好 4 字节、descriptor 之后
    /// 变长头不足、单段帧的块头只有 2 字节、块头说的载荷比剩下的多。
    /// </para>
    /// <para>
    /// 它们**全部**必须返回"撕裂"而不是抛：文件在帧中间结束是每次崩溃都会留下的东西，
    /// 而抛出去会让一个只是没写完的日志被报成损坏。
    /// </para>
    /// </remarks>
    [Fact]
    public void TruncationBeforeTheFrameIsCompleteIsTornNotCorrupt()
    {
        AssertTorn(Magic[..2]);
        AssertTorn(Magic);

        // 非单段 descriptor（0x00）但没有 window descriptor。
        AssertTorn(Concat(Magic, [0x00]));

        // 单段帧（0x20）加 1 字节内容长度之后，块头只有 2 个字节。
        AssertTorn(Concat(Magic, [0x20, 0x00, 0x01, 0x00]));

        // 块头说载荷 5 字节，实际只剩 2 字节。
        AssertTorn(Concat(Magic, [0x20, 0x00], [(5 << 3) | 1, 0, 0], [0x01, 0x02]));

        static void AssertTorn(byte[] buffer)
        {
            var scan = JsonlZstdFrames.Scan(buffer);
            Assert.Empty(scan.Frames);
            Assert.Equal(0, scan.TornStart);
        }
    }

    /// <summary>
    /// 结构**非法**必须拒，而且三种错报的是"出事那个字节"的偏移。
    /// </summary>
    /// <remarks>
    /// 保留位与保留块类型不是"未来格式"，而是损坏：继续按它们算长度等于替一份坏文件编造结构。
    /// 三个偏移不一致（<c>offset</c> / <c>offset-1</c> / <c>offset-3</c>）是刻意的——
    /// 它们分别是帧起点、descriptor 自己、块头三字节的第一个，都是用户拿去定位的坐标。
    /// </remarks>
    [Fact]
    public void InvalidCompleteStructureIsRefused()
    {
        var magic = Assert.Throws<SessionFormatException>(() => JsonlZstdFrames.Scan(new byte[4]));
        Assert.Contains("invalid frame magic at byte 0", magic.Message, StringComparison.Ordinal);

        var headerBit = Assert.Throws<SessionFormatException>(
            () => JsonlZstdFrames.Scan(Concat(Magic, [0x08])));
        Assert.Contains("reserved frame-header bit at byte 4", headerBit.Message, StringComparison.Ordinal);

        // 块头 0x07：(0x07 >>> 1) & 0x03 == 3，保留块类型。
        var blockType = Assert.Throws<SessionFormatException>(
            () => JsonlZstdFrames.Scan(Concat(Magic, [0x20, 0x00, 0x07, 0x00, 0x00])));
        Assert.Contains("reserved block type at byte 6", blockType.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- 压缩

    /// <summary>压出来的每一帧都带校验和，所以帧头 descriptor 的第 2 位必须是 1。</summary>
    /// <remarks>
    /// 少了这一位不只是"不校验"：它同时决定帧尾有没有 4 字节校验和，于是
    /// <see cref="JsonlZstdFrames.Scan"/> 算出的帧尾会少 4 字节，从第二帧开始整条链错位。
    /// </remarks>
    [Fact]
    public void CompressedFramesAreChecksummedSingleFrames()
    {
        var frame = JsonlZstdCodec.CompressFrame("header\n");

        Assert.Equal(Magic, frame[..4]);
        Assert.Equal(0x24, frame[4]);
        Assert.Equal(0x04, frame[4] & 0x04);

        var scan = JsonlZstdFrames.Scan(frame);
        Assert.Equal([new JsonlZstdFrameRange(0, frame.Length)], scan.Frames);
    }

    /// <summary>空明文也要产出一个完整帧 —— 空会话被显式持久化时走的就是这条。</summary>
    [Fact]
    public void AnEmptyPlaintextStillProducesAFrame()
    {
        var frame = JsonlZstdCodec.CompressFrame([]);

        var scan = JsonlZstdFrames.Scan(frame);

        Assert.Equal([new JsonlZstdFrameRange(0, frame.Length)], scan.Frames);
        Assert.Empty(JsonlZstdCodec.DecompressFrame(frame));
    }

    /// <summary>文本重载与字节重载压同一份东西。</summary>
    [Fact]
    public void TheTextOverloadEncodesUtf8()
    {
        Assert.Equal(
            JsonlZstdCodec.CompressFrame(Encoding.UTF8.GetBytes("会话\n")),
            JsonlZstdCodec.CompressFrame("会话\n"));
    }

    // ---------------------------------------------------------------- 独立对照

    /// <summary>
    /// Node 产出的帧必须被切成同样的区间、解回同样的明文。
    /// </summary>
    /// <remarks>
    /// 期望的区间（<c>[0,20)</c> 与 <c>[20,39)</c>）来自 **Node 的 zstd 加另一份扫描器实现**，
    /// 不是本仓算完再抄回来的。三份实现在同一段字节上同意，才说明帧尾的算术没有被
    /// "本仓自己压出来的帧恰好长这样"给掩盖掉。
    /// </remarks>
    [Fact]
    public void NodeProducedFramesScanAndDecodeIdentically()
    {
        var stream = Concat(NodeHeaderFrame, NodeEventFrame);

        var scan = JsonlZstdFrames.Scan(stream);

        Assert.Null(scan.TornStart);
        Assert.Equal([new JsonlZstdFrameRange(0, 20), new JsonlZstdFrameRange(20, 39)], scan.Frames);
        Assert.Equal("header\n", Encoding.UTF8.GetString(JsonlZstdCodec.DecompressFrame(stream)));
        Assert.Equal("event\n", Encoding.UTF8.GetString(
            JsonlZstdCodec.DecompressFrame(stream[scan.Frames[1].Start..])));

        var empty = JsonlZstdFrames.Scan(NodeEmptyFrame);
        Assert.Equal([new JsonlZstdFrameRange(0, NodeEmptyFrame.Length)], empty.Frames);
        Assert.Empty(JsonlZstdCodec.DecompressFrame(NodeEmptyFrame));
    }

    /// <summary>
    /// 一帧多块：用不可压数据撑出真实的块序列，帧尾仍须算到最后一个字节。
    /// </summary>
    /// <remarks>
    /// 长度算错在单块帧上极难暴露——单块帧只要块头对就结束了。多块帧才会把
    /// "块头 3 字节里的 lastBlock/blockType/blockSize 各占几位"这类错误放大成帧尾偏移。
    /// </remarks>
    [Fact]
    public void ACompressedMultiBlockFrameIsOneFrame()
    {
        var plaintext = DeterministicNoise(600_000);
        var frame = JsonlZstdCodec.CompressFrame(plaintext);

        var scan = JsonlZstdFrames.Scan(frame);

        Assert.Equal([new JsonlZstdFrameRange(0, frame.Length)], scan.Frames);
        Assert.True(frame.Length > 128 * 1024, "夹具必须压出多个块，否则这条用例没有判据");
        Assert.Equal(plaintext, JsonlZstdCodec.DecompressFrame(frame));
    }

    // ---------------------------------------------------------------- 解压语义

    /// <summary>
    /// 一次性解压只交第一帧的明文。
    /// </summary>
    /// <remarks>
    /// 上游用的是 Node 的 <c>zstdDecompressSync</c>，实测两帧拼接喂进去它只解第一帧。
    /// 而 <c>ZstdSharp</c> 的 <c>UnwrapStream</c> 会继续解第二帧（<c>consumed</c> 报整段长度），
    /// 所以这条只能在 <see cref="JsonlZstdCodec.DecompressFrame"/> 里靠先切帧来保证。
    /// </remarks>
    [Fact]
    public void DecompressFrameStopsAtTheFirstFrame()
    {
        var stream = Concat(
            JsonlZstdCodec.CompressFrame("header\n"),
            JsonlZstdCodec.CompressFrame("event\n"));

        Assert.Equal("header\n", Encoding.UTF8.GetString(JsonlZstdCodec.DecompressFrame(stream)));
    }

    /// <summary>
    /// 撕裂帧不抛：交出已经解完的块。
    /// </summary>
    /// <remarks>
    /// 三个断面对应三种"解到哪了"：早于第一个块解完（零字节）、中段（部分明文）、
    /// 只缺校验和（全部明文）。上游 Node 在任意位置截断都不抛，这三个面都得对上。
    /// </remarks>
    [Fact]
    public void ATornFrameYieldsTheBlocksItAlreadyCompleted()
    {
        var plaintext = DeterministicNoise(600_000);
        var frame = JsonlZstdCodec.CompressFrame(plaintext);

        var early = JsonlZstdCodec.DecompressFrame(frame[..6]);
        var middle = JsonlZstdCodec.DecompressFrame(frame[..(frame.Length / 2)]);
        var withoutChecksum = JsonlZstdCodec.DecompressFrame(frame[..^1]);

        Assert.Empty(early);
        Assert.InRange(middle.Length, 1, plaintext.Length - 1);
        Assert.Equal(plaintext[..middle.Length], middle);
        Assert.Equal(plaintext, withoutChecksum);
    }

    /// <summary>
    /// <c>DecompressPrefix</c> 与 <c>DecompressFrame</c> 在每一个截断点上给出同一份明文。
    /// </summary>
    /// <remarks>
    /// 上游给了两个不同的 <c>finishFlush</c>（<c>ZSTD_e_end</c> 与 <c>ZSTD_e_flush</c>），
    /// 本仓保留两个入口是为了让调用方的意图（"修撕裂日志" vs "读完整帧"）留在代码里。
    /// 但两者的**行为**实测逐字节相同，这条用例就是那句话的证据——将来若有人"优化"掉其中一个，
    /// 这条会告诉他还得保留语义。
    /// </remarks>
    [Fact]
    public void PrefixAndWholeFrameAgreeOnEveryCut()
    {
        var plaintext = DeterministicNoise(300_000);
        var frame = JsonlZstdCodec.CompressFrame(plaintext);

        foreach (var cut in new[] { 6, 12, frame.Length / 4, frame.Length / 2, frame.Length - 5, frame.Length - 1, frame.Length })
        {
            var slice = frame[..cut];
            Assert.Equal(
                JsonlZstdCodec.DecompressPrefix(slice),
                JsonlZstdCodec.DecompressFrame(slice));
        }
    }

    /// <summary>
    /// 坏校验两个入口都拒。
    /// </summary>
    /// <remarks>
    /// 这是本层最容易"静默做错"的一条：<c>UnwrapStream</c> 在坏校验上返回
    /// <see cref="System.Buffers.OperationStatus.InvalidData"/> 而**不抛**。
    /// 若实现只判"抛没抛"，坏帧会走进"成功但零字节"的路径，被上层当成一份空日志——
    /// 一份内容坏掉的文件就被当成"这个会话本来什么都没有"。
    /// </remarks>
    [Fact]
    public void ACorruptChecksumIsRefusedByBothEntryPoints()
    {
        var frame = JsonlZstdCodec.CompressFrame("header\n");
        var corrupt = (byte[])frame.Clone();
        corrupt[^1] ^= 0xFF;

        // 结构仍然完整（坏的是校验和的取值，不是它的长度），所以扫描不报撕裂。
        Assert.Equal([new JsonlZstdFrameRange(0, corrupt.Length)], JsonlZstdFrames.Scan(corrupt).Frames);

        Assert.Contains(
            "failed validation",
            Assert.Throws<SessionFormatException>(() => JsonlZstdCodec.DecompressFrame(corrupt)).Message,
            StringComparison.Ordinal);
        Assert.Throws<SessionFormatException>(() => JsonlZstdCodec.DecompressPrefix(corrupt));
    }

    /// <summary>
    /// 明文跨过解码缓冲边界时要全部取出，不能只留第一块。
    /// </summary>
    /// <remarks>
    /// 上游测的是私有解码器那块 1 MiB scratch 的跨界行为（把缓冲改小再解 8/9 字节）。
    /// 本仓没有可改小的 scratch，等价判据是"明文严格大于 <see cref="JsonlZstdCodec.DecodeChunkSize"/>"：
    /// 此时 <c>UnwrapStream</c> 返回 <c>DestinationTooSmall</c>，必须靠续调把剩下的排空。
    /// </remarks>
    [Fact]
    public void PlaintextBeyondOneDecodeChunkIsDrainedInFull()
    {
        var plaintext = DeterministicNoise(JsonlZstdCodec.DecodeChunkSize + 1);

        var decoded = JsonlZstdCodec.DecompressFrame(JsonlZstdCodec.CompressFrame(plaintext));

        Assert.Equal(plaintext.Length, decoded.Length);
        Assert.Equal(plaintext, decoded);
    }

    // ---------------------------------------------------------------- 帧解码器

    /// <summary>一帧一个明文，顺序与扫描结果一致。</summary>
    [Fact]
    public void TheDecoderYieldsOnePlaintextPerFrame()
    {
        var stream = Concat(
            JsonlZstdCodec.CompressFrame("header\n"),
            JsonlZstdCodec.CompressFrame("event\n"));
        var decoder = JsonlZstdCodec.CreateFrameDecoder();

        var plaintexts = decoder
            .Decode(stream, JsonlZstdFrames.Scan(stream).Frames)
            .Select(Encoding.UTF8.GetString)
            .ToList();

        Assert.Equal(["header\n", "event\n"], plaintexts);
    }

    /// <summary>
    /// 惰性：建两个迭代器是合法的，只有真正开始枚举那一个才占用解码器。
    /// </summary>
    /// <remarks>
    /// 上游的 <c>decode()</c> 是生成器，状态检查同样要到 <c>next()</c> 才跑。
    /// 把检查提前到调用瞬间看起来"更严谨"，但会让"先建迭代器再决定要不要用"这种写法炸掉。
    /// </remarks>
    [Fact]
    public void DecodingIsLazyUntilEnumerated()
    {
        var frame = JsonlZstdCodec.CompressFrame("header\n");
        var ranges = JsonlZstdFrames.Scan(frame).Frames;
        var decoder = JsonlZstdCodec.CreateFrameDecoder();

        var first = decoder.Decode(frame, ranges);
        var second = decoder.Decode(frame, ranges);

        Assert.Equal("header\n", Encoding.UTF8.GetString(first.Single()));
        Assert.Contains(
            "already started",
            Assert.Throws<InvalidOperationException>(() => second.ToList()).Message,
            StringComparison.Ordinal);
    }

    /// <summary>一个解码器只能用一次；用完就关，第二次解要重新建。</summary>
    [Fact]
    public void AStartedDecoderRefusesToStartAgain()
    {
        var frame = JsonlZstdCodec.CompressFrame("header\n");
        var ranges = JsonlZstdFrames.Scan(frame).Frames;
        var decoder = JsonlZstdCodec.CreateFrameDecoder();
        _ = decoder.Decode(frame, ranges).ToList();

        Assert.Contains(
            "already started",
            Assert.Throws<InvalidOperationException>(() => decoder.Decode(frame, ranges).ToList()).Message,
            StringComparison.Ordinal);
    }

    /// <summary>关闭是幂等的，但关掉之后的解码必须拒。</summary>
    [Fact]
    public void ClosingIsIdempotentAndRefusesFurtherDecoding()
    {
        var frame = JsonlZstdCodec.CompressFrame("header\n");
        var ranges = JsonlZstdFrames.Scan(frame).Frames;
        var decoder = JsonlZstdCodec.CreateFrameDecoder();

        decoder.Close();
        decoder.Close();

        Assert.Contains(
            "closed",
            Assert.Throws<InvalidOperationException>(() => decoder.Decode(frame, ranges).ToList()).Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// 坏帧只报它的**起始字节号**，而且已经解出来的前一帧照常交付。
    /// </summary>
    /// <remarks>
    /// 报"第 N 帧"在一份被截断或拼接过的产物里数不准；字节号才是用户拿去定位的坐标。
    /// 前一帧先交出来也是契约：恢复逻辑靠"能拿到多少算多少"来决定重写范围。
    /// </remarks>
    [Fact]
    public void AFailingFrameNamesItsStartByteAfterDeliveringEarlierFrames()
    {
        var good = JsonlZstdCodec.CompressFrame("header\n");
        var corrupt = (byte[])JsonlZstdCodec.CompressFrame("event\n").Clone();
        corrupt[^1] ^= 0xFF;
        var stream = Concat(good, corrupt);
        var ranges = JsonlZstdFrames.Scan(stream).Frames;

        var delivered = new List<string>();
        var error = Assert.Throws<SessionFormatException>(() =>
        {
            foreach (var plaintext in JsonlZstdCodec.CreateFrameDecoder().Decode(stream, ranges))
            {
                delivered.Add(Encoding.UTF8.GetString(plaintext));
            }
        });

        Assert.Equal(["header\n"], delivered);
        Assert.Contains(
            $"frame at byte {good.Length} failed validation",
            error.Message,
            StringComparison.Ordinal);
        Assert.IsType<SessionFormatException>(error.InnerException);
    }

    // ---------------------------------------------------------------- 夹具

    /// <summary>
    /// 上游 <c>emptyStructuralFrame</c> 的转写：一个只有"最后一块、空载荷"的合法结构帧，
    /// 明文是零字节，用来单独考 descriptor 的变长头算术。
    /// </summary>
    private static byte[] EmptyStructuralFrame(byte descriptor)
    {
        var contentSizeFlag = descriptor >> 6;
        var singleSegment = (descriptor & 0x20) != 0;
        var dictionaryBytes = new[] { 0, 1, 2, 4 }[descriptor & 0x03];
        var contentSizeBytes = contentSizeFlag == 0 ? (singleSegment ? 1 : 0) : 1 << contentSizeFlag;

        var frame = new List<byte>(Magic)
        {
            descriptor,
        };
        frame.AddRange(new byte[(singleSegment ? 0 : 1) + dictionaryBytes + contentSizeBytes]);
        frame.AddRange([1, 0, 0]);
        if ((descriptor & 0x04) != 0)
        {
            frame.AddRange(new byte[4]);
        }

        return [.. frame];
    }

    /// <summary>确定性的不可压字节：用它把一帧撑成多块，同时让用例每次跑都一样。</summary>
    /// <remarks>
    /// 全同字节会被压成一两个块，那时"块序列走对没有"完全考不出来。
    /// 这里的取值落在 ASCII 可打印区，纯粹是为了失败时能看懂。
    /// </remarks>
    private static byte[] DeterministicNoise(int length)
    {
        var state = 0x12345678u;
        var bytes = new byte[length];
        for (var index = 0; index < length; index++)
        {
            state = unchecked((state * 1_664_525u) + 1_013_904_223u);
            bytes[index] = (byte)(33 + (state % 90));
        }

        return bytes;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var total = 0;
        foreach (var part in parts)
        {
            total += part.Length;
        }

        var result = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }
}
