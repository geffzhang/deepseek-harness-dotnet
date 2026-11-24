namespace Dsh.Corpus;

using System.Text;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;
using Dsh.Cli;
using Dsh.Session.Persistence;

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

    /// <summary>进程入口。</summary>
    /// <param name="args">第一个参数是模式名。</param>
    /// <returns>0 表示程序跑完了（判定看 stdout）；2 表示用法错。</returns>
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(
                $"usage: Dsh.Corpus <mode>\n  modes: {SessionEventMode}");
            return 2;
        }

        var mode = args[0];
        if (mode != SessionEventMode)
        {
            Console.Error.WriteLine($"unknown mode: {mode}");
            return 2;
        }

        // ⚠️ **先关掉 UTF-8 BOM 再写任何东西。** 本仓的 `ConsoleEncoding` 就是产品用的那一套
        //    （`UTF8Encoding(encoderShouldEmitUTF8Identifier: false)`）。
        ConsoleEncoding.Apply();

        var consoleIn = Console.In.ReadToEnd();
        var input = Unwrap(consoleIn);
        var output = ValidateSessionEvents(input);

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
            StorageContract.ValidateStoredEvents(CorpusHeader, events);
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
