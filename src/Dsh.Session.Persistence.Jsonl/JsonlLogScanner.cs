namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Dsh.Session.Persistence;

/// <summary>一次扫描的进度快照（上游 <c>checkpoint()</c> 的返回值）。</summary>
/// <param name="InputBytes">已经喂进来的字节数（含还没凑成整行的尾巴）。</param>
/// <param name="CommittedBytes">可以安全追加的偏移：最后一条成功事件所在行的末尾。</param>
/// <param name="EventCount">已成功解码的事件条数。</param>
/// <remarks>
/// <b>两个游标不同步是刻意的。</b> <see cref="InputBytes"/> 每来一块就前进，
/// <see cref="CommittedBytes"/> 只在"整行解码成功"之后前进。差出来的这段尾巴正是
/// 崩溃时会被截掉的部分——用 <see cref="InputBytes"/> 去截会把一条刚到一半的行当下一条的开头。
/// </remarks>
public readonly record struct JsonlLogCheckpoint(
    long InputBytes,
    long CommittedBytes,
    SessionLogOffset EventCount);

/// <summary>一次完整扫描的结果（上游 <c>SessionLogScan</c>）。</summary>
/// <param name="Meta">头里的逻辑元数据。</param>
/// <param name="InheritedEventCount">继承前缀长度（真源是正文里最后一条带标记的 <c>session/end-seed</c>）。</param>
/// <param name="Events">连续的、成功解码的物理事件。</param>
/// <param name="CommittedBytes">可以安全追加的偏移。</param>
/// <remarks>
/// <b><see cref="Events"/> 是物理事件，不是 <c>SessionEvent</c>。</b> 上游这里只有一个
/// <c>as unknown as SessionEvent[]</c>——因为两套声明指的是同一个运行时对象，转换是零成本、
/// 甚至不需要写。本仓没有这种重合，所以桥（<c>Dsh.Session.Json</c> 的解码方向）
/// 必须在**后端**显式调用一次；把它藏进扫描器里，会让"格式层不认识会话强类型"这条分工消失。
/// </remarks>
public sealed record JsonlLogScan(
    SessionHeader Meta,
    SessionLogOffset InheritedEventCount,
    IReadOnlyList<SessionFormatEvent> Events,
    long CommittedBytes);

/// <summary>增量 JSONL 行扫描器（上游 <c>SessionLogScanner</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它只做四件事：</b> 攒行、解码、把"从哪里可以安全追加"往前推、以及一个
/// **可恢复**模式下的错误抑制器。<see cref="Finish"/> 才是把产物交出去的地方。
/// </para>
/// <para>
/// <b>可恢复模式的语法只有一条：读到 <c>turn/end</c> 就把第一条错误抛出来。</b>
/// 第一行坏掉之后，后面每一行都**不再解码**（既不推进条数、也不推进
/// <see cref="JsonlLogCheckpoint.CommittedBytes"/>），只等一个 <c>turn/end</c>——
/// 因为回合边界是"这一段历史可以被整体丢弃"的最小单位。所以一份坏在中间、
/// 后面还有三个回合的日志，会在坏行之后的第一个 <c>turn/end</c> 上抛**第一条**错误
/// （不是最后一条，也不是新造一条）。
/// </para>
/// <para>
/// <b>但结构拒绝跑在抑制器前面。</b> <c>assertV4RowAdmission</c> 在"有没有已记错误"这个
/// 判断**之前**执行，于是"退役事件类型"这类**自有**判据在可恢复模式下依然立刻抛。
/// 上游注释写了理由：它不依赖解码器状态。反过来说，如果把它挪到抑制器后面，
/// 一份坏行之后的退役类型就会被静默跳过——而它本该是一次"去升级"。
/// </para>
/// <para>
/// <b>跨写片段必须复制。</b> 上游的注释是"a decoder may reuse its output buffer after
/// <c>write()</c> returns"；本仓同理：调用方没有任何义务在 <see cref="Write"/> 返回后
/// 保住那块缓冲区。整行（块内自带换行）可以零拷贝直接解析，尾巴一律抄走。
/// </para>
/// </remarks>
public sealed class JsonlLogScanner
{
    private readonly SessionHeader _meta;
    private readonly ISessionFormatRestore _restore;
    private readonly SessionFormatRecovery _recovery;
    private readonly MemoryStream _pending = new();

    private long _inputBytes;
    private long _committedBytes;
    private long _eventCount;
    private long _eventLine;
    private SessionFormatException? _issue;
    private bool _finished;

    /// <summary>用恰好一条以换行结尾的头记录建扫描器。</summary>
    /// <param name="headerRecord">头的字节，含末尾 <c>0x0A</c>。</param>
    /// <param name="recovery">坏行策略；默认可恢复（上游默认值）。</param>
    /// <exception cref="SessionFormatUnsupportedException">头里的版本不是这一份构建读的版本。</exception>
    /// <exception cref="SessionFormatException">头缺失、不是 JSON 对象、带退役字段或形状不对。</exception>
    public JsonlLogScanner(
        ReadOnlySpan<byte> headerRecord,
        SessionFormatRecovery recovery = SessionFormatRecovery.Recoverable)
    {
        var parsed = JsonlHeaderLine.ParseHeaderRecord(headerRecord);
        _meta = parsed.Meta;
        _restore = parsed.Restore;
        _recovery = recovery;

        // 头也算"已经喂进来、并且已经提交"的字节：没有任何一行正文被解码，
        // 但头的末尾就是第一个可以安全追加的位置。
        _inputBytes = headerRecord.Length;
        _committedBytes = headerRecord.Length;
    }

    /// <summary>消费下一块原始纯文本字节，只保留末尾凑不成整行的那一段。</summary>
    /// <param name="chunk">紧接着此前所有字节之后的那一块。</param>
    /// <exception cref="InvalidOperationException">在 <see cref="Finish"/> 之后又写。</exception>
    public void Write(ReadOnlySpan<byte> chunk)
    {
        if (_finished)
        {
            throw new InvalidOperationException("cannot write to a finished session log scanner");
        }

        var chunkStart = _inputBytes;
        _inputBytes += chunk.Length;

        var lineStart = 0;
        while (true)
        {
            var newline = chunk[lineStart..].IndexOf((byte)0x0A);
            if (newline < 0)
            {
                break;
            }

            newline += lineStart;
            var segment = chunk[lineStart..newline];
            ReadOnlySpan<byte> line = segment;
            if (_pending.Length > 0)
            {
                _pending.Write(segment);
                line = _pending.ToArray();
                _pending.SetLength(0);
            }

            ConsumeEventLine(line, chunkStart + newline + 1);
            lineStart = newline + 1;
        }

        if (lineStart < chunk.Length)
        {
            _pending.Write(chunk[lineStart..]);
        }
    }

    /// <summary>当前进度快照。</summary>
    /// <returns>三个游标。</returns>
    public JsonlLogCheckpoint Checkpoint() => new(_inputBytes, _committedBytes, new SessionLogOffset(_eventCount));

    /// <summary>结束扫描：忽略末尾没有换行的那一段（撕裂尾巴），并交出发好的产物。</summary>
    /// <returns>头、连续事件前缀与安全截断偏移。</returns>
    /// <exception cref="SessionFormatException">产物里的关系不成立。</exception>
    public JsonlLogScan Finish()
    {
        _finished = true;
        var artifact = _restore.Finish();
        ReleasedV4Validation.AssertReleasedV4Relationships(artifact, KnownSessionEventTypes.All);

        return new JsonlLogScan(
            _meta,
            new SessionLogOffset(artifact.InheritedEventCount),
            artifact.Events,
            _committedBytes);
    }

    /// <summary>解码一整行，并推进"连续前缀"。</summary>
    /// <param name="line">不含换行的一整行字节。</param>
    /// <param name="endByte">这一行末尾之后（含换行）的绝对偏移。</param>
    private void ConsumeEventLine(ReadOnlySpan<byte> line, long endByte)
    {
        _eventLine += 1;

        SessionJsonValue decoded;
        try
        {
            decoded = SessionJsonText.Parse(line);
        }
        catch (SessionFormatException)
        {
            var issue = new SessionFormatException(
                $"corrupt session log: unparsable committed event at line {_eventLine}");
            if (_recovery == SessionFormatRecovery.Strict)
            {
                throw issue;
            }

            _issue ??= issue;
            return;
        }

        // 自有结构拒绝先于可恢复抑制：它不看解码器状态，也就不该被"已记错误"挡住。
        try
        {
            ReleasedV4SessionFormatCodec.AssertV4RowAdmission(decoded, KnownSessionEventTypes.All);
        }
        catch (SessionFormatUnsupportedMigrationException error)
        {
            // 上游在这里把迁移层的"不支持"翻成持久化层的"不支持"（同一个 message，新实例）。
            // 这一步是本仓 `C150` 的落地点：不翻的话，调用方的 `catch (SessionFormatUnsupportedException)`
            // 会漏掉它，于是"去升级"会被当成"日志损坏"。
            throw new SessionFormatUnsupportedException(error.Message);
        }

        if (_issue is not null)
        {
            if (IsTurnEnd(decoded))
            {
                throw _issue;
            }

            return;
        }

        try
        {
            _restore.DecodeRow(decoded);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var issue = new SessionFormatException(
                $"corrupt session log: invalid committed event at line {_eventLine}: {error.Message}",
                error);
            if (_recovery == SessionFormatRecovery.Strict)
            {
                throw issue;
            }

            _issue = issue;
            if (IsTurnEnd(decoded))
            {
                throw issue;
            }

            return;
        }

        _eventCount += 1;
        _committedBytes = endByte;
    }

    /// <summary>这一行是不是回合结束（判断用的是**物理行**，不是解码后的事件）。</summary>
    /// <param name="row">解析出来的行。</param>
    /// <returns>是 <c>turn/end</c> 为 <see langword="true"/>。</returns>
    private static bool IsTurnEnd(SessionJsonValue row) =>
        row is SessionJsonObject record && record.Get("type") is SessionJsonString { Value: "turn/end" };

    /// <summary>把一整份日志缓冲区扫成一条连续前缀（上游 <c>scanLog</c>）。</summary>
    /// <param name="buffer">日志的原始字节，第一行是头。</param>
    /// <returns>头、连续事件前缀与安全截断偏移。</returns>
    /// <exception cref="SessionFormatException">没有换行（连头都不完整）。</exception>
    /// <remarks>
    /// 它是 <see cref="JsonlLogScanner"/> 的薄包装：切出第一行当头条，其余全部喂进去。
    /// 保留它是为了让"一次性读完整个文件"这条路径有**唯一**写法——否则每处调用点都会
    /// 自己切一次头，而切法差一个字节就会把头的换行算进正文。
    /// </remarks>
    public static JsonlLogScan Scan(ReadOnlySpan<byte> buffer)
    {
        var headerEnd = buffer.IndexOf((byte)0x0A);
        if (headerEnd < 0)
        {
            throw new SessionFormatException("empty or header-less session log");
        }

        var scanner = new JsonlLogScanner(buffer[..(headerEnd + 1)]);
        scanner.Write(buffer[(headerEnd + 1)..]);
        return scanner.Finish();
    }
}
