namespace Dsh.Corpus;

using System.Text;
using System.Text.Json;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.Cosmokit;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;
using Dsh.Ai;
using Dsh.Cli;
using Dsh.Infra;
using Dsh.Llm.Replay;

// ⚠️  与  各有一个 ，用途不同：
//    这里要的是**会话存储**那一份（校验整份日志）。
using SessionStorageContract = Dsh.Session.Persistence.StorageContract;
using Dsh.Session.Persistence;
using Dsh.Session.Persistence.Jsonl;

/// <summary>
/// 语料的被测方：读 stdin 的 JSONL，逐条解码并校验，按稳定格式写 stdout。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这里只做胶水，不含任何业务规则。</b> 解码是 <see cref="SessionEventReader.Decode"/>、
/// 校验是 <see cref="SessionEventValidation.ValidateEventData"/>。任何一条规则出现在本文件里
/// 都说明它在库里缺席——那要回库补，不能在这里凑。
/// </para>
/// <para>
/// <b>输出格式是语料契约的一部分。</b> <c>corpus/*.expected.json</c> 存的是本程序 stdout 的
/// 逐字节内容，所以这个格式一旦录进语料就**不能随便改**——改了要重录全部相关语料。
/// 它刻意做成"每行都能独立读懂、没有时间戳、没有绝对路径"的形态，理由是可复现。
/// </para>
/// </remarks>
public static class Program
{
    /// <summary>已知模式：逐条校验会话事件。</summary>
    public const string SessionEventMode = "session-event";

    /// <summary>已知模式：按字节流剥离流首 UTF-8 BOM（<c>E001</c>）。</summary>
    public const string BomMode = "leading-bom";

    /// <summary>已知模式：尾部半条记录 → 丢弃尾部并报告安全截断偏移。</summary>
    public const string TailMode = "tail-corruption";

    /// <summary>已知模式：事件写入→读出，报告往返是否逐字节一致。</summary>
    public const string RoundTripMode = "roundtrip";

    /// <summary>已知模式：在给定边界上分叉，输出子会话种子。</summary>
    public const string ForkMode = "fork";

    /// <summary>已知模式：把紧凑流记录展开成带时间戳的 chunk 序列（回放用）。</summary>
    public const string StreamExpandMode = "stream-expand";

    /// <summary>已知模式：从一份会话反推回放脚本（上游 <c>deriveReplayScript</c>）。</summary>
    public const string DeriveMode = "derive";

    /// <summary>已知模式：解析脚本条目里的 <c>{{fromRequest:…}}</c> 占位符。</summary>
    public const string PlaceholderMode = "placeholder";

    /// <summary>已知模式：解析回放脚本的 override sidecar。</summary>
    public const string OverrideMode = "override";

    /// <summary>已知模式：替换 <c>{{session:N}}</c> 令牌。</summary>
    public const string TokenMode = "token";

    /// <summary>已知模式：收集 <c>--dump-config</c> 的补丁层。</summary>
    public const string ConfigDumpLayersMode = "config-dump-layers";

    /// <summary>已知模式：跑完整的 <c>--dump-config</c> 入口（装载 → 收层 → 渲染）。</summary>
    public const string RunDumpConfigMode = "run-dump-config";

    /// <summary>进程入口。</summary>
    /// <param name="args">第一个参数是模式名。</param>
    /// <returns>0 表示程序跑完了（判定看 stdout）；2 表示用法错。</returns>
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(
                $"usage: Dsh.Corpus <mode> [--boundary N]\n  modes: {SessionEventMode}, {BomMode}, {TailMode}, {RoundTripMode}, {ForkMode}, {StreamExpandMode}, {DeriveMode}, {PlaceholderMode}, {OverrideMode}, {TokenMode}, {ConfigDumpLayersMode}, {RunDumpConfigMode}");
            return 2;
        }

        var mode = args[0];
        if (mode is not (SessionEventMode or BomMode or TailMode or RoundTripMode or ForkMode
            or StreamExpandMode or DeriveMode or PlaceholderMode or OverrideMode or TokenMode
            or ConfigDumpLayersMode or RunDumpConfigMode))
        {
            Console.Error.WriteLine($"unknown mode: {mode}");
            return 2;
        }

        // ⚠️ **先关掉 UTF-8 BOM 再写任何东西。** 本仓的 `ConsoleEncoding` 就是产品用的那一套
        //    （`UTF8Encoding(encoderShouldEmitUTF8Identifier: false)`）。
        ConsoleEncoding.Apply();

        ApplyChunkOption(args);
        var output = mode switch
        {
            BomMode => StripLeadingBomFromStdin(),
            TailMode => ScanTornTail(),
            RoundTripMode => RoundTripEvents(),
            ForkMode => ForkAtBoundary(args),
            StreamExpandMode => ExpandStream(),
            DeriveMode => DeriveScript(),
            PlaceholderMode => ResolvePlaceholders(),
            OverrideMode => ParseOverride(),
            TokenMode => ReplaceTokens(),
            ConfigDumpLayersMode => CollectConfigDumpLayers(),
            RunDumpConfigMode => RunDumpConfigEntry(),
            _ => RunSessionEvents(),
        };

        // ⚠️ **重定向时必须自己包一层 UTF-8。**
        //    `ConsoleEncoding.Apply()` 在 `IsOutputRedirected` 时**故意早退**——那对产品是对的
        //    （不该在管道场景改动宿主全局状态），但语料**永远是重定向**（`diff_corpus.py` 抓 stdout），
        //    于是那个早退让 `Console.Out` 落到平台默认编码（Windows 上是 GBK 系），
        //    把 `—` 这类字符吐成别的字节序列 ⇒ 语料逐字节比对必失败。
        //
        //    这里显式用一个无 BOM 的 UTF-8 writer，并且**不 dispose**（stdout 由运行时拥有）。
        var utf8 = ConsoleEncoding.CreateEncoding();
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8, 4096, leaveOpen: true);
        stdout.Write(output);
        stdout.Flush();
        // ⚠️ **判定全部在 stdout，退出码恒 0。**
        //
        //    这是因为 `diff_corpus.py` 的契约：它比的是 **stdout 的字节**，
        //    而 `record` 在**参照实现退出码非零时直接判 FAIL 并拒绝录制**。
        //    本片有一条语料的正解就是"拒绝整份日志"——如果那时返回非零，
        //    那条语料**永远录不进**来。
        //
        //    "拒绝"这件事由 stdout 的 `reject` 行表达，那是可被逐字节比对的内容；
        //    退出码只用来报"我用法错了"（模式名不认识）。
        return 0;
    }

    /// <summary>
    /// 校验一份 JSONL 会话日志。
    /// </summary>
    /// <param name="input">整份输入（每行一条事件记录）。</param>
    /// <returns>结果报告；末尾多一行汇总。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 两段式：先解码全部、再一次性交给 <see cref="StorageContract.ValidateStoredEvents"/>。</b>
    /// 不能逐行判——"未知必需事件"是**整份日志**的判定。上游同样先扫完全部类型再统一 adopt，
    /// 而且顺序是契约：**"读不懂"比"坏了"更要紧**，所以一份"第 0 条载荷坏了 + 第 1 条类型不认识"
    /// 的日志报的是**类型不认识**（那需要用户去升级，而不是去修数据）。
    /// </para>
    /// <para>
    /// <b>⚠️ 解码失败时不做整份判定。</b> 连一行都解不出来就没有"整份日志"可说，
    /// 那时报的是解码失败本身——**不能把半份日志当整份去判"未知事件"**。
    /// </para>
    /// <para>
    /// <b>⚠️ 空行跳过而不是报错。</b> JSONL 末尾换行会造出一个空行；
    /// 把它当错误会让"每份合法日志都失败"。只跳长度为零的行。
    /// </para>
    /// </remarks>
    public static string ValidateSessionEvents(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var builder = new StringBuilder();
        var events = new List<SessionEvent>();
        var lines = input.Split('\n');
        var index = 0;

        foreach (var raw in lines)
        {
            index += 1;
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.Length == 0)
            {
                continue;
            }

            try
            {
                var value = SessionJsonText.Parse(line);
                var row = SessionFormatEvent.Snapshot(value, $"line {index}");
                var evt = SessionEventReader.Decode(row, CorpusSession);
                SessionEventValidation.ValidateEventData(evt, $"line {index}");
                events.Add(evt);
                builder.Append("ok ").Append(evt.Seq).Append(' ').Append(evt.Type).Append('\n');
            }
            catch (Exception error) when (error is SessionFormatException
                or ArgumentException
                or InvalidOperationException)
            {
                // ⚠️ 只捕获**这几类**：它们都是"这条记录本身不合法"。
                //    其余异常是程序坏了，要原样冒出去——折成 "fail" 会让一次崩溃
                //    看起来像一次正常的拒绝。
                builder.Append("fail ").Append(index).Append(' ')
                    .Append(OneLine(error.Message)).Append('\n');
                builder.Append("total ").Append(events.Count + 1)
                    .Append(" accepted ").Append(events.Count)
                    .Append(" rejected 1\n");
                return builder.ToString();
            }
        }

        // 第二段：整份判定。
        try
        {
            SessionStorageContract.ValidateStoredEvents(CorpusHeader, events);
        }
        catch (Exception error) when (error is SessionFormatUnsupportedException
            or SessionFormatException
            or InvalidOperationException)
        {
            builder.Append("reject ").Append(OneLine(error.Message)).Append('\n');
            builder.Append("total ").Append(events.Count)
                .Append(" accepted 0 rejected ").Append(events.Count).Append('\n');
            return builder.ToString();
        }

        builder.Append("total ").Append(events.Count)
            .Append(" accepted ").Append(events.Count)
            .Append(" rejected 0\n");
        return builder.ToString();
    }

    /// <summary>
    /// 读 stdin 的**原始字节**，按 <c>E001</c> 剥离流首 BOM，报告结果。
    /// </summary>
    /// <returns>结果报告。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 必须读原始字节，不能走 <c>Console.In</c>。</b> <c>StreamReader</c> 默认会
    /// **自己**检测并吞掉 BOM——那样测的就不是本仓的 <see cref="LeadingBomStripper"/>，
    /// 而是 .NET 的 `StreamReader`。<c>E001</c> 要守的是"我们这一侧做了什么"，
    /// 所以入口必须是 <c>OpenStandardInput()</c> 的字节流。
    /// </para>
    /// <para>
    /// <b>⚠️ 分块喂、逐块报。</b> 语料要能看见"跨 chunk 的 BOM"这件事，
    /// 所以报告里逐块列出"这一块解出了几个字符、首字符是不是 BOM"。
    /// </para>
    /// </remarks>
    private static string StripLeadingBomFromStdin()
    {
        // ⚠️ **先整份读进来、解包、再按 ChunkSize 分块喂。**
        //
        //    两个理由：
        //    ① `diff_corpus.py` 送来的 `payload` 是 `json.dumps` 的结果，字符串形态下
        //       **一定会多一对引号**（`"<BOM>body"`）。那对引号把 BOM 隔在第二位，
        //       测不到"流首 BOM"。所以要先解包——**这与 §615 定下的
        //       "被测方接受工具送来的带引号形态"是同一条约定**，不是新特例。
        //    ② 分块必须发生在解包**之后**：`--chunk` 要测的是
        //       `LeadingBomStripper` 的分块行为，不是"JSON 解包的分块行为"。
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);
        var (bytes, chunkFromInput) = UnwrapBytes(raw.ToArray());
        var blockSize = chunkFromInput > 0 ? chunkFromInput : ChunkSize;

        var stripper = new LeadingBomStripper();
        var builder = new StringBuilder();

        // ⚠️ BOM 可能跨块，所以不能只看首块——要累计**流首三字节**。
        var head = new List<byte>(3);
        var total = new StringBuilder();
        var chunk = 0;

        for (var offset = 0; offset < bytes.Length; offset += blockSize)
        {
            chunk += 1;
            var size = Math.Min(blockSize, bytes.Length - offset);
            for (var index = 0; index < size && head.Count < 3; index++)
            {
                head.Add(bytes[offset + index]);
            }

            var text = stripper.Decode(bytes.AsSpan(offset, size));
            total.Append(text);
            builder.Append("chunk ").Append(chunk)
                .Append(" bytes ").Append(size)
                .Append(" chars ").Append(text.Length)
                .Append(" firstBom ").Append(text.Length > 0 && text[0] == LeadingBomStripper.Bom ? "yes" : "no")
                .Append('\n');
        }

        if (bytes.Length == 0)
        {
            builder.Append("chunk 0 bytes 0 chars 0 firstBom no\n");
        }

        // ⚠️ `stripped` 必须由**原始字节**判，不能由"剥前/剥后是否相等"判——
        //    已经剥过之后两次都是干净文本，那样判永远是 `no`（§616 首版就这么错的）。
        var startsWithBom = head.Count == 3
            && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
        builder.Append("stripped ").Append(startsWithBom ? "yes" : "no").Append('\n');
        builder.Append("text ").Append(total).Append('\n');
        return builder.ToString();
    }

    /// <summary>
    /// 把 stdin 的原始字节还原成"逻辑流 + 块大小"。
    /// </summary>
    /// <param name="bytes">读到的原始字节。</param>
    /// <returns>逻辑流字节与分块大小（0 表示用命令行给的 <see cref="ChunkSize"/>）。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 为什么块大小可以写在输入里。</b> `diff_corpus.py` 的 `--program` 是
    /// **整个语料目录共用一个**，而"BOM 不跨块"与"BOM 跨块"是两条语料、两份不同的期望输出。
    /// 让块大小跟着**输入**走，就不必为语料分派不同程序——那是本片唯一没做的事。
    /// </para>
    /// <para>
    /// <b>接受三种形态：</b>
    /// </para>
    /// <list type="number">
    /// <item>裸字节流（首字节不是 <c>"</c>）：原样，块大小用命令行。</item>
    /// <item>JSON 字符串（§615 的工具约定，`json.dumps(payload)` 的产物）：解包，块大小用命令行。</item>
    /// <item>JSON 对象 <c>{"chunk": N, "text": "…"}</c>：解包并采用里面的块大小。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 形态 2 与 3 都必须先解包再看 BOM。</b> `json.dumps` 会给字符串加一对引号，
    /// 那对引号把 BOM 隔在第二位——不解包就测不到"流首"。
    /// </para>
    /// </remarks>
    private static (byte[] Bytes, int Chunk) UnwrapBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length == 0 || bytes[0] is not ((byte)'"') and not ((byte)'{'))
        {
            return (bytes, 0);
        }

        SessionJsonValue parsed;
        try
        {
            parsed = SessionJsonText.Parse(Encoding.UTF8.GetString(bytes));
        }
        catch (SessionFormatException)
        {
            return (bytes, 0);
        }

        if (parsed is SessionJsonString literal)
        {
            return (Encoding.UTF8.GetBytes(literal.Value), 0);
        }

        if (parsed is not SessionJsonObject @object
            || @object.Get("text") is not SessionJsonString textValue)
        {
            return (bytes, 0);
        }

        var chunk = @object.Get("chunk") is SessionJsonValue chunkValue
            && chunkValue is not null
            && int.TryParse(chunkValue.ToString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var size)
            && size > 0
                ? size
                : 0;

        return (Encoding.UTF8.GetBytes(textValue.Value), chunk);
    }

    /// <summary>
    /// 扫一份可能是"尾部半条"的 JSONL 会话日志，报告保留的前缀与安全截断偏移。
    /// </summary>
    /// <returns>结果报告。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它测的是"能不能安全截断"，不是"能不能读"。</b> 上游把两个游标分开：
    /// <c>inputBytes</c> 每来一块就前进，<c>committedBytes</c> 只在**整行解码成功**之后前进。
    /// 差出来的那段尾巴正是崩溃时会被截掉的部分——用 <c>inputBytes</c> 去截
    /// 会把一条刚到一半的行当成下一条的开头。
    /// </para>
    /// <para>
    /// <b>⚠️ 报告里的 <c>committed</c> 与 <c>input</c> 必须分别给出。</b> 只报一个
    /// 数字的话，"尾部被丢掉了"与"整份都读进来了"看起来一模一样。
    /// </para>
    /// </remarks>
    private static string ScanTornTail()
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);

        // ⚠️ **必须解包。** `diff_corpus.py` 送的是 `json.dumps(payload)` 的产物，
        //    字符串形态下会多一对引号、`\n` 会被转义成 `\\n`。
        //    不解包的话第一行永远不是会话头（§616 的 `leading-bom` 踩过同一个坑）。
        var (bytes, _) = UnwrapBytes(raw.ToArray());

        var builder = new StringBuilder();
        builder.Append("input ").Append(bytes.Length).Append('\n');

        JsonlLogScan scan;
        try
        {
            scan = JsonlLogScanner.Scan(bytes);
        }
        catch (Exception error) when (error is SessionFormatException
            or ArgumentException
            or InvalidOperationException)
        {
            // 连头都不完整：这不是"尾部损坏"，是"整份不可读"。两者必须分开报，
            // 否则用户会以为"截掉尾巴就能用"。
            builder.Append("unreadable ").Append(OneLine(error.Message)).Append('\n');
            return builder.ToString();
        }

        builder.Append("events ").Append(scan.Events.Count).Append('\n');
        builder.Append("inherited ").Append(scan.InheritedEventCount.Value).Append('\n');
        builder.Append("committed ").Append(scan.CommittedBytes).Append('\n');
        builder.Append("torn ").Append(scan.CommittedBytes < bytes.Length ? "yes" : "no").Append('\n');
        builder.Append("drop ").Append(bytes.Length - scan.CommittedBytes).Append('\n');
        return builder.ToString();
    }

    /// <summary>
    /// 把一份 JSONL 会话**读进来再写回去**，逐条报告往返是否逐字节一致。
    /// </summary>
    /// <returns>结果报告。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它测的是「写出来的字节与读进来的一样」，不是「语义等价」。</b> 上游对会话日志
    /// 只保证**键集**互操作，逐字节一致是更强的要求——本仓选择了**一套固定的键序**
    /// （见 `SessionEventJson`），所以这里能测逐字节。
    /// </para>
    /// <para>
    /// <b>⚠️ 头那一行不参与往返</b>（它不是事件），但它的行数要算进报告，
    /// 否则"读进来 3 行、写出去 2 行"这种账会看不懂。
    /// </para>
    /// <para>
    /// <b>⚠️ 每差一条就报一条，不提前退出。</b> 提前退出会让"后面还有几处不一样"消失，
    /// 而往返不一致往往成串出现（一个键序错了，同类事件全错）。
    /// </para>
    /// </remarks>
    private static string RoundTripEvents()
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);
        var (bytes, _) = UnwrapBytes(raw.ToArray());

        var builder = new StringBuilder();
        var lines = Encoding.UTF8.GetString(bytes).Split('\n');
        var index = 0;
        var same = 0;
        var differ = 0;
        var unreadable = 0;

        foreach (var line in lines)
        {
            index += 1;
            // ⚠️ **行尾 \r 不是内容。** 磁盘上的 JSONL 可能用 CRLF，
            //    而本仓写出的一律是 \n——那是**平台行尾差异**，不是往返不一致。
            //    不剥掉它，每一条在 Windows 上都会被判成 differ（§618 首版就是这么错的）。
            var text = line.EndsWith('\r') ? line[..^1] : line;
            if (text.Length == 0)
            {
                continue;
            }

            if (index == 1)
            {
                builder.Append("header ").Append(text.Length).Append('\n');
                continue;
            }

            try
            {
                var row = SessionFormatEvent.Snapshot(SessionJsonText.Parse(text), $"line {index}");
                var evt = SessionEventReader.Decode(row, CorpusSession);
                var again = SessionJsonText.Render(SessionEventJson.Encode(evt));

                if (string.Equals(again, text, StringComparison.Ordinal))
                {
                    same += 1;
                }
                else
                {
                    differ += 1;
                    builder.Append("differ ").Append(index).Append('\n')
                        .Append("  in  ").Append(text).Append('\n')
                        .Append("  out ").Append(again).Append('\n');
                }
            }
            catch (Exception error) when (error is SessionFormatException
                or ArgumentException
                or InvalidOperationException)
            {
                unreadable += 1;
                builder.Append("unreadable ").Append(index).Append(' ')
                    .Append(OneLine(error.Message)).Append('\n');
            }
        }

        builder.Append("same ").Append(same)
            .Append(" differ ").Append(differ)
            .Append(" unreadable ").Append(unreadable).Append('\n');
        return builder.ToString();
    }

    /// <summary>
    /// 在一份会话日志的给定边界上分叉，输出子会话的种子事件序列。
    /// </summary>
    /// <param name="args">命令行（用来取 <c>--boundary</c>）。</param>
    /// <returns>分叉后的整份事件序列（逐行 JSON），或一条拒绝。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它输出的是「种子」而不是「一个新会话」。</b> 上游 `SessionForkSeed` 只做三件事：
    /// 复制含端点的前缀、标出继承切点（`session/end-seed { inherited: true }`）、
    /// 用 fork 原因关掉未闭合的尾部。**合成的那几条不计入 <c>inheritedEventCount</c>** ——
    /// 这个区分是判据要守的东西，所以报告里把两类行分开数。
    /// </para>
    /// <para>
    /// <b>⚠️ 边界非法与"边界不存在"要看得出区别。</b> 上游把边界校验留给调用方
    /// （`The caller validates that the boundary is an existing contiguous event seq`），
    /// 这一层只用越界异常表达；报告里如实转述它的 message，不自己编文案。
    /// </para>
    /// </remarks>
    private static string ForkAtBoundary(string[] args)
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);
        var (bytes, _) = UnwrapBytes(raw.ToArray());

        var builder = new StringBuilder();
        var events = new List<SessionEvent>();
        var index = 0;

        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            index += 1;
            var text = line.EndsWith('\r') ? line[..^1] : line;
            if (text.Length == 0 || index == 1)
            {
                // 头行不是事件。分叉作用在事件序列上，所以它不参与。
                continue;
            }

            try
            {
                var row = SessionFormatEvent.Snapshot(SessionJsonText.Parse(text), $"line {index}");
                events.Add(SessionEventReader.Decode(row, CorpusSession));
            }
            catch (Exception error) when (error is SessionFormatException
                or ArgumentException
                or InvalidOperationException)
            {
                builder.Append("unreadable ").Append(index).Append(' ')
                    .Append(OneLine(error.Message)).Append('\n');
                return builder.ToString();
            }
        }

        // ⚠️ **边界先看命令行，再看输入本身。**
        //    `diff_corpus.py` 的 `--program` 是整目录共用一个，**带不了额外参数**；
        //    而"切在第 0 条"与"切在已闭合回合之后"是两条不同的语料。
        //    所以让边界也能写在 `<mode>` 之后的那份输入里——与 §616 把块大小
        //    写进 payload 是同一个理由。
        var boundary = BoundaryOf(args);
        if (boundary == 0)
        {
            boundary = PayloadBoundary(raw.ToArray());
        }
        builder.Append("source ").Append(events.Count).Append('\n');
        builder.Append("boundary ").Append(boundary).Append('\n');

        IReadOnlyList<SessionEvent> seed;
        try
        {
            seed = SessionForkSeed.Build(events, new SessionSeq(boundary));
        }
        catch (ArgumentOutOfRangeException error)
        {
            // ⚠️ 不自己编文案：上游把边界校验的措辞留给 `SessionStore.fork`，
            //    这一层只用越界异常表达。转述它，别改。
            builder.Append("reject ").Append(OneLine(error.Message)).Append('\n');
            return builder.ToString();
        }

        // ⚠️ **只按 `session/end-seed` 切，不能按 `turn/end` 切。**
        //    源日志自己就可能以 `turn/end` 结尾——用它当分界会把真继承的回合结束
        //    漏掉（§619 首版就是这么错的：已闭合档报 `inherited 1`，实际是 2）。
        //    真继承 = `end-seed` 之前的全部（含端点）；合成关闭在 `end-seed` **之后**。
        var inherited = 0;
        foreach (var evt in seed)
        {
            if (evt is SessionEndSeedEvent)
            {
                break;
            }

            inherited += 1;
        }

        builder.Append("seed ").Append(seed.Count).Append('\n');
        builder.Append("inherited ").Append(inherited).Append('\n');
        foreach (var evt in seed)
        {
            builder.Append("evt ").Append(evt.Seq.Value).Append(' ').Append(evt.Type);
            if (evt is SessionEndSeedEvent seedEvent)
            {
                builder.Append(" inherited=").Append(seedEvent.Inherited ? "true" : "false");
            }

            if (evt is TurnEndEvent end && end.Reason is TurnEndReason reason)
            {
                builder.Append(" reason=").Append(reason.Kind);
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>从输入（若它是 JSON 对象）里取 <c>boundary</c>。</summary>
    /// <param name="bytes">stdin 的原始字节。</param>
    /// <returns>边界序号；没有或非法时为 0。</returns>
    /// <remarks>
    /// <b>⚠️ 只认 JSON 对象形态。</b> 裸 JSONL 与 JSON 字符串都不带字段，
    /// 返回 0 让调用方退回命令行——**不猜**。
    /// </remarks>
    private static int PayloadBoundary(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes[0] != (byte)'{')
        {
            return 0;
        }

        try
        {
            if (SessionJsonText.Parse(Encoding.UTF8.GetString(bytes)) is not SessionJsonObject @object
                || @object.Get("boundary") is not SessionJsonValue value
                || value is null)
            {
                return 0;
            }

            return int.TryParse(
                value.ToString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
                ? parsed
                : 0;
        }
        catch (SessionFormatException)
        {
            return 0;
        }
    }

    /// <summary>从命令行取 <c>--boundary N</c>。</summary>
    /// <param name="args">整个参数表。</param>
    /// <returns>边界序号；缺省或非法时为 0。</returns>
    /// <remarks>
    /// <b>⚠️ 缺省取 0 而不是报错。</b> 0 是合法的边界（第一条件），
    /// 而"没有给"与"给了 0"在语义上都是"从开头切"——为此让命令退出，
    /// 会把"语料录不成"和"参数没写"混成同一件事。
    /// </remarks>
    private static int BoundaryOf(string[] args)
    {
        for (var index = 1; index < args.Length - 1; index++)
        {
            if (args[index] == "--boundary"
                && int.TryParse(args[index + 1], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var value)
                && value >= 0)
            {
                return value;
            }
        }

        return 0;
    }

    /// <summary>
    /// 把一份紧凑流记录（JSON）展开成带时间戳的 chunk 序列，输出 JSON 数组。
    /// </summary>
    /// <returns>展开结果；输入不合法时是一条 <c>error</c> 行。</returns>
    /// <remarks>
    /// <para>
    /// <b>输出用 JSON 而不是逐行文本</b>，因为它的用途是**与上游对拍**：
    /// 上游 `expandAssistantStream` 返回的就是对象数组，两边直接比结构，
    /// 不必为"怎么把这个形状打印成行"再造一层约定。
    /// </para>
    /// <para>
    /// <b>⚠️ 输入形态与其它模式一致</b>：裸 JSON 或 JSON 字符串（§615 的工具约定）都接受。
    /// 但这里**不用** <see cref="UnwrapBytes"/>——它的 `{chunk,text}` 形态是给 BOM 语料的，
    /// 流记录对象里也有 `chunk` 字段，套用会误判。所以单独判形态。
    /// </para>
    /// </remarks>
    private static string ExpandStream()
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);
        var bytes = raw.ToArray();

        SessionJsonValue parsed;
        try
        {
            var text = Encoding.UTF8.GetString(bytes).Trim();
            if (text.Length == 0)
            {
                return "[]";
            }

            parsed = SessionJsonText.Parse(text);
        }
        catch (SessionFormatException error)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        // 工具约定下 payload 会被包成 JSON 字符串，这里也一样要解包。
        if (parsed is SessionJsonString literal)
        {
            try
            {
                parsed = SessionJsonText.Parse(literal.Value);
            }
            catch (SessionFormatException error)
            {
                return "{\"error\":\"" + OneLine(error.Message) + "\"}";
            }
        }

        if (parsed is not SessionJsonObject @object
            || @object.Get("stream") is not SessionJsonValue streamValue
            || streamValue is null)
        {
            return "{\"error\":\"input must be an object with a stream member\"}";
        }

        IReadOnlyList<Dsh.Ai.TimedChunk> expanded;
        try
        {
            expanded = AssistantStreamBridge.Expand(streamValue, "stream");
        }
        catch (Exception error) when (error is SessionFormatException
            or ArgumentException
            or InvalidOperationException)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        var items = new List<SessionJsonValue>(expanded.Count);
        foreach (var timed in expanded)
        {
            items.Add(SessionJson.Object(
                ("time", SessionJsonNumber.Of(timed.Time)),
                ("chunk", AssistantStreamBridge.EncodeChunk(timed.Chunk))));
        }

        return SessionJsonText.Render(new SessionJsonArray(items));
    }

    /// <summary>
    /// 从一份会话 JSONL 反推回放脚本，输出每条调用的 chunk 数组（JSON）。
    /// </summary>
    /// <returns>脚本；推导不出来时是一条 <c>error</c> 行。</returns>
    /// <remarks>
    /// <para>
    /// <b>输出形状与上游 <c>deriveReplayScript</c> 一致</b>（数组的数组），
    /// 因为它主要用途是**与上游对拍**——两边比结构比"打印成什么样"可靠。
    /// </para>
    /// <para>
    /// <b>⚠️ 头行跳过</b>：它不是事件。事件按出现顺序解码，**不排序**——
    /// 顺序本身就是数据（重试场景里同一 turn/step 会出现多次）。
    /// </para>
    /// </remarks>
    private static string DeriveScript()
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);
        var (bytes, _) = UnwrapBytes(raw.ToArray());

        var events = new List<SessionEvent>();
        var index = 0;
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            index += 1;
            var text = line.EndsWith('\r') ? line[..^1] : line;
            if (text.Length == 0 || index == 1)
            {
                continue;
            }

            try
            {
                var row = SessionFormatEvent.Snapshot(SessionJsonText.Parse(text), $"line {index}");
                events.Add(SessionEventReader.Decode(row, CorpusSession));
            }
            catch (Exception error) when (error is SessionFormatException
                or ArgumentException
                or InvalidOperationException)
            {
                return "{\"error\":\"" + OneLine(error.Message) + "\"}";
            }
        }

        IReadOnlyList<ReplayEntry> script;
        try
        {
            script = ReplayScriptDerivation.Derive(events);
        }
        catch (InvalidOperationException error)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        var entries = new List<SessionJsonValue>(script.Count);
        foreach (var entry in script)
        {
            // ⚠️ 上游 `ReplayEntry.chunks` 是**裸 chunk 数组**，不带 `time`。
            //    时间戳只在"重放时按节奏发"那一步用，而脚本本身存的是内容。
            //    `stream-expand` 那个模式才输出 `{time, chunk}`——两者用途不同，别混。
            //
            //    ⚠️ `Derive` 只产出 `chunks` 条目（`throw`／`hang` 来自 override sidecar），
            //    所以这里只解这一种。将来若 `Derive` 也会产出别的种类，这里要一起改。
            if (entry is not ReplayEntry.ChunksEntry chunksEntry)
            {
                return "{\"error\":\"derived entry kind '" + entry.Kind + "' is not supported by this mode\"}";
            }

            var items = new List<SessionJsonValue>(chunksEntry.Chunks.Count);
            foreach (var chunk in chunksEntry.Chunks)
            {
                items.Add(AssistantStreamBridge.EncodeChunk(chunk));
            }

            entries.Add(SessionJson.Object(
                ("kind", new SessionJsonString(chunksEntry.Kind)),
                ("chunks", new SessionJsonArray(items))));
        }

        return SessionJsonText.Render(new SessionJsonArray(entries));
    }

    /// <summary>
    /// 把脚本条目里的 <c>{{fromRequest:…}}</c> 占位符按请求消息解析掉。
    /// </summary>
    /// <returns>解析后的条目（JSON）；失败时是一条 <c>error</c> 行。</returns>
    /// <remarks>
    /// <para>
    /// <b>输入形状：</b> <c>{"entry": {"kind":"chunks","chunks":[…]}, "messages": […]}</c>。
    /// 与上游 <c>resolveScriptedEntry(entry, messages)</c> 的两个参数一一对应。
    /// </para>
    /// <para>
    /// <b>⚠️ 消息只需解出 <c>role</c> 与 <c>content[].text</c> 就够构造语料</b>——
    /// 语料是"全部字符串叶子"，而这里的用途只有对拍与语料录制。
    /// **不追求完整的消息解码**：那需要一整套反向桥，而它会把本模式变成
    /// 另一个东西（消息编解码），与本片要钉的规则无关。
    /// </para>
    /// </remarks>
    private static string ResolvePlaceholders()
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);

        SessionJsonValue parsed;
        try
        {
            var text = Encoding.UTF8.GetString(raw.ToArray()).Trim();
            if (text.Length == 0)
            {
                return "{\"error\":\"empty input\"}";
            }

            parsed = SessionJsonText.Parse(text);
        }
        catch (SessionFormatException error)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        if (parsed is SessionJsonString literal)
        {
            try
            {
                parsed = SessionJsonText.Parse(literal.Value);
            }
            catch (SessionFormatException error)
            {
                return "{\"error\":\"" + OneLine(error.Message) + "\"}";
            }
        }

        if (parsed is not SessionJsonObject root
            || root.Get("entry") is not SessionJsonValue entryValue || entryValue is null
            || root.Get("messages") is not SessionJsonArray messages)
        {
            return "{\"error\":\"input needs entry and messages\"}";
        }

        // 条目里的 chunks 是**裸 chunk**（见 §621），所以按 chunk 逐条读。
        if (entryValue is not SessionJsonObject entryObject
            || entryObject.Get("chunks") is not SessionJsonArray chunkArray)
        {
            return "{\"error\":\"entry needs a chunks array\"}";
        }

        var chunks = new List<StreamChunk>(chunkArray.Items.Count);
        try
        {
            foreach (var item in chunkArray.Items)
            {
                chunks.Add(AssistantStreamBridge.ReadChunk(item, "entry"));
            }
        }
        catch (Exception error) when (error is SessionFormatException
            or ArgumentException
            or InvalidOperationException)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        var corpus = new List<string>();
        foreach (var message in messages.Items)
        {
            CollectMessageLeaves(message, corpus);
        }

        IReadOnlyList<StreamChunk> resolved;
        try
        {
            resolved = ReplayPlaceholders.Resolve(chunks, string.Join('\n', corpus));
        }
        catch (InvalidOperationException error)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        var items = new List<SessionJsonValue>(resolved.Count);
        foreach (var chunk in resolved)
        {
            items.Add(AssistantStreamBridge.EncodeChunk(chunk));
        }

        return SessionJsonText.Render(SessionJson.Object(
            ("kind", new SessionJsonString("chunks")),
            ("chunks", new SessionJsonArray(items))));
    }

    /// <summary>收集一条消息 JSON 的全部字符串叶子。</summary>
    /// <param name="value">消息 JSON。</param>
    /// <param name="leaves">收集目标。</param>
    private static void CollectMessageLeaves(SessionJsonValue value, List<string> leaves)
    {
        switch (value)
        {
            case SessionJsonString text:
                leaves.Add(text.Value);
                break;
            case SessionJsonArray array:
                foreach (var item in array.Items)
                {
                    CollectMessageLeaves(item, leaves);
                }

                break;
            case SessionJsonObject @object:
                foreach (var entry in @object.Entries)
                {
                    CollectMessageLeaves(entry.Value, leaves);
                }

                break;
            default:
                break;
        }
    }

    /// <summary>
    /// 解析一份 override sidecar，输出**规范形**（整体替换或增补列表）。
    /// </summary>
    /// <returns>规范形 JSON；不合法时是一条 <c>error</c> 行。</returns>
    /// <remarks>
    /// <b>⚠️ 输出规范形而不是原文回显。</b> 回显只能证明"我读得进"，
    /// 而规范形能证明"我理解成了什么"——两者的差别正是这个模式要暴露的。
    /// </remarks>
    private static string ParseOverride()
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);

        SessionJsonValue parsed;
        try
        {
            var text = Encoding.UTF8.GetString(raw.ToArray()).Trim();
            if (text.Length == 0)
            {
                return "{\"error\":\"empty input\"}";
            }

            parsed = SessionJsonText.Parse(text);
        }
        catch (SessionFormatException error)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        if (parsed is SessionJsonString literal)
        {
            try
            {
                parsed = SessionJsonText.Parse(literal.Value);
            }
            catch (SessionFormatException error)
            {
                return "{\"error\":\"" + OneLine(error.Message) + "\"}";
            }
        }

        ReplayOverrideDoc doc;
        try
        {
            doc = ReplayOverride.Parse(parsed, "corpus");
        }
        catch (InvalidOperationException error)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        return doc switch
        {
            ReplayOverrideDoc.WholeScript whole => SessionJsonText.Render(
                new SessionJsonArray([.. whole.Entries.Select(DescribeEntry)])),
            ReplayOverrideDoc.Patches patches => SessionJsonText.Render(SessionJson.Object(
                ("patches", new SessionJsonArray(
                    [.. patches.Items.Select(patch => SessionJson.Object(
                        ("at", SessionJsonNumber.Of(patch.At)),
                        ("entry", DescribeEntry(patch.Entry))))])))),
            _ => "{\"error\":\"unknown override document kind\"}",
        };
    }

    /// <summary>把一条脚本条目描述成**规范形** JSON。</summary>
    /// <param name="entry">条目。</param>
    /// <returns>规范形。</returns>
    /// <remarks>
    /// <b>⚠️ 只输出"这一条是什么"，不输出 chunk 细节。</b> 这个模式的目的是
    /// 检验"条目被理解成了哪一类、带了哪些必填字段"，chunk 逐字段的保真度
    /// 已由 `stream-expand` 与 `derive` 两个模式钉住。
    /// </remarks>
    private static SessionJsonValue DescribeEntry(ReplayEntry entry) => entry switch
    {
        ReplayEntry.ChunksEntry chunks => SessionJson.Object(
            ("kind", new SessionJsonString("chunks")),
            ("chunkCount", SessionJsonNumber.Of(chunks.Chunks.Count))),
        ReplayEntry.ThrowEntry thrown => SessionJson.Object(
            ("kind", new SessionJsonString("throw")),
            ("chunkCount", SessionJsonNumber.Of(thrown.Chunks.Count)),
            ("message", new SessionJsonString(thrown.Message)),
            ("code", new SessionJsonString(thrown.Code)),
            ("accepted", thrown.Accepted is null
                ? SessionJsonNull.Instance
                : SessionJsonBoolean.Of(thrown.Accepted.Value))),
        ReplayEntry.HangEntry hang => SessionJson.Object(
            ("kind", new SessionJsonString("hang")),
            ("readyFile", hang.ReadyFile is null
                ? SessionJsonNull.Instance
                : new SessionJsonString(hang.ReadyFile))),
        _ => SessionJson.Object(("kind", new SessionJsonString(entry.Kind))),
    };

    /// <summary>
    /// 替换一段文本里的 <c>{{session:N}}</c> 令牌。
    /// </summary>
    /// <returns><c>{"ok": 结果}</c> 或 <c>{"error": 说明}</c>。</returns>
    /// <remarks>
    /// <b>输入形状：</b> <c>{"text": "…", "ids": ["a", "b"]}</c>——
    /// 与上游 <c>materializeSessionTokens(entry, liveSessionIds)</c> 的两个参数对应。
    /// </remarks>
    private static string ReplaceTokens()
    {
        using var stdin = Console.OpenStandardInput();
        using var raw = new MemoryStream();
        stdin.CopyTo(raw);

        SessionJsonValue parsed;
        try
        {
            var input = Encoding.UTF8.GetString(raw.ToArray()).Trim();
            if (input.Length == 0)
            {
                return "{\"error\":\"empty input\"}";
            }

            parsed = SessionJsonText.Parse(input);
        }
        catch (SessionFormatException error)
        {
            return "{\"error\":\"" + OneLine(error.Message) + "\"}";
        }

        if (parsed is SessionJsonString literal)
        {
            try
            {
                parsed = SessionJsonText.Parse(literal.Value);
            }
            catch (SessionFormatException error)
            {
                return "{\"error\":\"" + OneLine(error.Message) + "\"}";
            }
        }

        if (parsed is not SessionJsonObject root
            || root.Get("text") is not SessionJsonString textValue
            || root.Get("ids") is not SessionJsonArray idsArray)
        {
            return "{\"error\":\"input needs text and ids\"}";
        }

        var ids = new List<string?>(idsArray.Items.Count);
        foreach (var item in idsArray.Items)
        {
            ids.Add(item is SessionJsonString id ? id.Value : null);
        }

        try
        {
            var replaced = ReplaySessionTokens.Replace(textValue.Value, ids);
            return SessionJsonText.Render(SessionJson.Object(
                ("ok", new SessionJsonString(replaced))));
        }
        catch (InvalidOperationException)
        {
            // 上游同样是"未绑定就抛"——这里换成一个可读的错误标记，
            // 让对拍能比"两边都失败了"这件事。
            return "{\"error\":\"unbound\"}";
        }
    }

    /// <summary>
    /// 收集 <c>--dump-config</c> 的补丁层（上游 <c>collectConfigDumpLayers</c>），输出层列表。
    /// </summary>
    /// <returns>层列表的 JSON（每层一个 <c>label</c> ＋ <c>ids</c>）。</returns>
    /// <remarks>
    /// <para>
    /// <b>这个模式只服务于对拍，不是语料被测方。</b>
    /// 语料要的是"逐字节的输出"，而这里输出的是结构化的层列表——
    /// 因为要守的是"层的顺序、label 的形状、缺席与空的区别"，这三样都**结构化之后才看得见**。
    /// </para>
    /// <para>
    /// <b>输入的形状是脚本约定，不是语料约定。</b> 所以这里用
    /// <see cref="System.Text.Json"/> 而不是会话那套 <c>SessionJsonText</c>——
    /// 后者是给 JSONL 事件流准备的，那套的 <c>UnwrapBytes</c> 解包规则不适用在这里
    /// （本模式的输入本来就是对象，不是被引号包住的字符串）。
    /// </para>
    /// </remarks>
    private static string CollectConfigDumpLayers()
    {
        var input = Console.In.ReadToEnd();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(input);
        }
        catch (JsonException error)
        {
            return "{\"error\":" + JsonText(OneLine(error.Message)) + "}";
        }

        using (document)
        {
            var root = document.RootElement;
            var dir = Path.Combine(Path.GetTempPath(), "dsh-corpus-layers-" + Guid.NewGuid().ToString("n"));
            var home = Path.Combine(dir, "home");
            var profileDir = Path.Combine(dir, "profile");
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(profileDir);
            var patchPath = Path.Combine(profileDir, "cordis.patch.yml");

            // profile 用户层：present ⇒ 写文件；absent ⇒ 不写。
            var profilePatches = new List<PatchOptions>();
            if (root.GetProperty("profilePatch").ValueKind != JsonValueKind.Null)
            {
                profilePatches = ReadPatches(root.GetProperty("profilePatch"));
                File.WriteAllText(patchPath, PatchBody(profilePatches));
            }

            // home 用户层：present ⇒ 写文件；absent ⇒ 不写。
            var homePatchFile = Path.Combine(home, "cordis.patch.yml");
            if (root.GetProperty("homePatch").ValueKind != JsonValueKind.Null)
            {
                File.WriteAllText(homePatchFile, PatchBody(ReadPatches(root.GetProperty("homePatch"))));
            }

            // argv 覆盖层：按 argv 顺序写文件。
            var argv = new List<string>();
            foreach (var overlay in root.GetProperty("argv").EnumerateArray())
            {
                var file = Path.Combine(dir, overlay.GetProperty("file").GetString()!);
                File.WriteAllText(file, PatchBody(ReadPatches(overlay.GetProperty("patches"))));
                argv.Add(file);
            }

            var bundles = new List<ProfileLayer>();
            foreach (var bundle in root.GetProperty("bundles").EnumerateArray())
            {
                bundles.Add(new ProfileLayer(
                    bundle.GetProperty("packageName").GetString()!,
                    Path.Combine(dir, "pkg"),
                    [],
                    ReadPatches(bundle.GetProperty("patches"))));
            }

            var loaded = new Profile("custom", profileDir, bundles, patchPath, profilePatches, []);
            var layers = ConfigDumpLayers.Collect(
                loaded, root.GetProperty("defaultOnly").GetBoolean(), argv, home: home);

            var projected = layers.Select(layer => new
            {
                // ⚠️ **label 原样输出**，归一化在 Python 侧做。
                //    两边的临时目录前缀不同（上游 `dsh-cc-`、本仓 `dsh-corpus-layers-`），
                //    若在各自进程里替换成同一个占位符，两边的规则就得写成"认自己的前缀"
                //    ——规则不同，归一化结果就可能不同形。
                //    统一在 Python 侧按同一条正则剥前缀：输入同形 ⇒ 输出必然同形。
                label = layer.Label,
                ids = layer.Patches.Select(patch => patch.Id).ToArray(),
            }).ToArray();

            // ⚠️ **手写 JSON，不用 `JsonSerializer.Serialize<T>`。**
            //    AOT 分析器会报 IL2026/IL3050（泛型序列化需要反射），
            //    而本工程是 `IsAotCompatible` 的 exe——报错即失败。
            //    这里的形状是固定的（label 字符串 + id 数组），手写反而更省。
            var builder = new StringBuilder("[");
            for (var index = 0; index < projected.Length; index++)
            {
                if (index > 0) builder.Append(',');
                builder.Append("{\"label\":").Append(JsonText(projected[index].label)).Append(",\"ids\":[");
                for (var idIndex = 0; idIndex < projected[index].ids.Length; idIndex++)
                {
                    if (idIndex > 0) builder.Append(',');
                    var id = projected[index].ids[idIndex];
                    builder.Append(id is null ? "null" : JsonText(id));
                }

                builder.Append("]}");
            }

            builder.Append(']');
            return builder.ToString();
        }
    }

    /// <summary>
    /// 跑完整的 <c>--dump-config</c> 入口（装载 → 收层 → 渲染），把 YAML 写到 stdout。
    /// </summary>
    /// <returns><c>--dump-config</c> 打出来的 YAML 文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>这个模式只服务于对拍，不是语料被测方。</b>
    /// 它与上一片的 <see cref="ConfigDumpLayersMode"/> 分工不同：那个只交**层列表**
    /// （守的是"层怎么收"），这个交**整份渲染产物**（守的是"接线对不对"）。
    /// 后者才能证明「装载用同一个 profile 目录、渲染锚在同一个根文件上」这两件事。
    /// </para>
    /// <para>
    /// <b>输入是 three 个字段：</b><c>profile</c>／<c>home</c>／<c>installAnchor</c>／
    /// <c>runtimeVersion</c>／<c>defaultOnly</c>／<c>patches</c>。
    /// <c>installAnchor</c> 必须由调用方给——上游它是模块级常量
    /// （<c>INSTALL_ANCHOR = ../package.json</c>），本仓做成参数（<c>C192</c>），
    /// 于是对拍可以让两边**指向同一个锚点**，bundle 解析到同一批真实包。
    /// </para>
    /// <para>
    /// ⚠️ <b>home 也由调用方给</b>，且对拍时两边必须是**同一个** home：
    /// 上游 <c>runDumpConfig</c> 会顺手把 profile 目录 init 出来（<c>prepareProfile</c> 里
    /// 写根配置），所以先跑上游、再跑本仓，本仓就装载上游造好的那份目录——
    /// 那才是"两条路锚在同一棵树上"的真验证。
    /// </para>
    /// </remarks>
    private static string RunDumpConfigEntry()
    {
        var input = Console.In.ReadToEnd();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(input);
        }
        catch (JsonException error)
        {
            return "{\"error\":" + JsonText(OneLine(error.Message)) + "}";
        }

        using (document)
        {
            var root = document.RootElement;
            var patches = new List<string>();
            foreach (var overlay in root.GetProperty("patches").EnumerateArray())
            {
                patches.Add(overlay.GetString()!);
            }

            var writer = new StringWriter();
            RunDumpConfig.Run(
                root.GetProperty("profile").GetString()!,
                root.GetProperty("defaultOnly").GetBoolean(),
                patches,
                root.GetProperty("fromDefaultProfile").ValueKind == JsonValueKind.Null
                    ? null
                    : root.GetProperty("fromDefaultProfile").GetString(),
                root.GetProperty("installAnchor").GetString()!,
                root.GetProperty("runtimeVersion").GetString()!,
                output: writer,
                home: root.GetProperty("home").GetString(),
                binName: root.GetProperty("binName").ValueKind == JsonValueKind.Null
                    ? null
                    : root.GetProperty("binName").GetString());

            return writer.ToString();
        }
    }

    /// <summary>把一段文本转成 JSON 字符串字面量（含引号）。</summary>
    /// <remarks>
    /// AOT 下不能反射序列化，所以这里手写转义。控制字符用 <c>\uXXXX</c>，
    /// 其余按 JSON 的短形式转义（与 <c>System.Text.Json</c> 的默认行为一致）。
    /// </remarks>
    private static string JsonText(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (character < ' ')
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>从输入的一段 JSON 数组读出补丁列表。</summary>
    private static List<PatchOptions> ReadPatches(JsonElement array)
    {
        var patches = new List<PatchOptions>();
        foreach (var patch in array.EnumerateArray())
        {
            patches.Add(new PatchOptions
            {
                Id = patch.GetProperty("id").GetString(),
                Overrides = new Dsh.Loader.EntryOptionsPatch { Disabled = Optional<bool?>.Of(true) },
            });
        }

        return patches;
    }

    /// <summary>把补丁列表写回"禁用某行"的 YAML 形态。</summary>
    private static string PatchBody(List<PatchOptions> patches)
    {
        var builder = new StringBuilder();
        foreach (var patch in patches)
        {
            builder.Append("- id: ").Append(patch.Id).Append("\n  disabled: true\n");
        }

        return builder.ToString();
    }

    /// <summary>读 stdin 并跑会话事件校验。</summary>
    /// <returns>结果报告。</returns>
    private static string RunSessionEvents()
    {
        var consoleIn = Console.In.ReadToEnd();
        return ValidateSessionEvents(Unwrap(consoleIn));
    }

    /// <summary>
    /// 把 stdin 的内容还原成裸 JSONL 文本。
    /// </summary>
    /// <param name="text">stdin 读到的原文。</param>
    /// <returns>要用作逐行输入的文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 为什么需要这一步：<c>corpus/README.md</c> 的 stdin 约定与"裸 JSONL"对不上。</b>
    /// README 说"文件里的 `payload` 键会被序列化后送入 stdin"，而 `diff_corpus.py` 用的是
    /// <c>json.dumps(payload)</c>——**payload 是字符串时它会加一对引号并把换行转义**。
    /// 于是被测程序收到的不是两行 JSONL，而是**一行**被引号包住的字符串。
    /// </para>
    /// <para>
    /// <b>⚠️ 不改 README 也不改工具，改被测方：</b>那两处是**所有语料共享**的协议，
    /// 为一条 JSONL 语料去动它们会让另外十一条的既有语义跟着变（已录的两条就是反例）。
    /// 于是这里接受两种形态：**裸 JSONL**（手工调试用）与**被引号包住的 JSONL**（工具送来的）。
    /// </para>
    /// <para>
    /// <b>⚠️ 只有整份能被解析成一个 JSON 字符串时才解开。</b> 裸 JSONL 的第一行也是一个
    /// 完整 JSON 对象，但**整份**不是合法 JSON（两行连着）⇒ 解析失败 ⇒ 原样使用。
    /// 这个判据是"整份"而不是"第一行"，否则单行输入会被误当字符串。
    /// </para>
    /// </remarks>
    private static string Unwrap(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed[0] != '"')
        {
            return text;
        }

        try
        {
            return SessionJsonText.Parse(trimmed) is SessionJsonString literal
                ? literal.Value
                : text;
        }
        catch (SessionFormatException)
        {
            return text;
        }
    }

    /// <summary>把一条诊断压成单行（报告是按行读的，换行会把一条拆成两条）。</summary>
    /// <param name="text">原始诊断。</param>
    /// <returns>不含换行的诊断。</returns>
    private static string OneLine(string text) =>
        text.Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    /// <summary>读 stdin 时每次取多少字节。</summary>
    /// <remarks>
    /// <b>⚠️ 用命令行参数而不是环境变量。</b> `diff_corpus.py` 的 `--program` 会被
    /// `str.split()` 切开后直接执行，**它不传 env**——环境变量只能靠继承，
    /// 那会让"这条语料用多大的块"这件事躲在进程环境里，读语料的人看不见。
    /// 参数是写在 `--program` 里的，一眼能看出来。
    ///
    /// <b>⚠️ 只认正整数。</b> 0 或负数会让 `Read` 空转（甚至死循环），
    /// 所以判非法就退回默认值——不能因为一个参数把工具卡住。
    /// </remarks>
    private static int ChunkSize { get; set; } = 4100;

    /// <summary>从命令行尾部取可选的块大小（`--chunk N`）。</summary>
    /// <param name="args">整个参数表。</param>
    /// <remarks>
    /// <b>⚠️ 非法值不报错、退回默认。</b> 这条命令是语料录制脚本调起来的，
    /// 让它为一个可选参数退出会把"语料录不成"和"参数写错了"混成同一件事。
    /// </remarks>
    private static void ApplyChunkOption(string[] args)
    {
        for (var index = 1; index < args.Length - 1; index++)
        {
            if (args[index] == "--chunk" && int.TryParse(args[index + 1], out var size) && size > 0)
            {
                ChunkSize = size;
                return;
            }
        }
    }

    /// <summary>语料用的固定会话 id（报告里不该出现随机值，否则语料不可复现）。</summary>
    private static readonly SessionId CorpusSession = new("corpus");

    /// <summary>语料用的固定会话头（只用来拼诊断，不参与断言）。</summary>
    private static readonly SessionHeader CorpusHeader = new()
    {
        Id = CorpusSession,
        CreatedAt = 0,
        IsSeeded = false,
    };
}
