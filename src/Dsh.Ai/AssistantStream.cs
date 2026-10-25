namespace Dsh.Ai;

/// <summary>一个模型 chunk 配上它原始的会话时间戳。</summary>
/// <param name="Time">毫秒时间戳（会话时间轴）。</param>
/// <param name="Chunk">chunk。</param>
public sealed record TimedStreamChunk(long Time, StreamChunk Chunk);

/// <summary>嵌在持久 Assistant 事件里的无损压缩记录。</summary>
/// <remarks>
/// <para>
/// <b>为什么要压缩：</b> 一次调用可能有几千条 delta，逐条写进会话日志会让日志
/// 比内容本身大两个数量级。压缩方式是把"同类型、同下标、时间连续"的 delta 合成一条
/// 带 <c>dt[]</c> 间隔数组的记录——**时间戳信息一点不丢**，只是换了个写法。
/// </para>
/// <para>
/// <b>为什么"时间连续"要判：</b> 间隔必须能用整数表达，一条记录才能无损。
/// 上游在 JS 里用 <c>Number.isSafeInteger</c> 判；本仓时间就是
/// <see cref="long"/>，间隔天然是整数且 <c>previous + gap == next</c> 恒成立
/// （除非溢出），所以这条判据在本仓没有对应物。这不是放宽，是类型上已经成立——
/// 记在 <c>C069</c> 里。
/// </para>
/// </remarks>
public abstract record AssistantStreamRecord;

/// <summary>一条压缩的 delta 记录（除原始 <c>chunk</c> 之外的所有形状）。</summary>
public abstract record PackedStreamRun : AssistantStreamRecord
{
    /// <summary>第一个成员的时间戳。</summary>
    public abstract long Time0 { get; init; }

    /// <summary>所属块下标。</summary>
    public abstract int Index { get; init; }

    /// <summary>每两个相邻成员之间的间隔，长度恒为成员数减一。</summary>
    public abstract IReadOnlyList<long> Dt { get; init; }

    /// <summary>成员文本（文本/推理是增量文本，工具调用是参数增量）。</summary>
    public abstract IReadOnlyList<string> Members { get; }
}

/// <summary>一段文本增量。</summary>
/// <param name="Time0">第一个成员的时间戳。</param>
/// <param name="Index">所属块下标。</param>
/// <param name="Dt">相邻成员间隔。</param>
/// <param name="Texts">增量文本。</param>
public sealed record TextChunksRecord(
    long Time0,
    int Index,
    IReadOnlyList<long> Dt,
    IReadOnlyList<string> Texts) : PackedStreamRun
{
    /// <inheritdoc />
    public override IReadOnlyList<string> Members => Texts;
}

/// <summary>一段推理增量。</summary>
/// <param name="Time0">第一个成员的时间戳。</param>
/// <param name="Index">所属块下标。</param>
/// <param name="Dt">相邻成员间隔。</param>
/// <param name="Texts">增量文本。</param>
public sealed record ReasoningChunksRecord(
    long Time0,
    int Index,
    IReadOnlyList<long> Dt,
    IReadOnlyList<string> Texts) : PackedStreamRun
{
    /// <inheritdoc />
    public override IReadOnlyList<string> Members => Texts;
}

/// <summary>一段工具调用参数增量。</summary>
/// <param name="Time0">第一个成员的时间戳。</param>
/// <param name="Index">所属块下标。</param>
/// <param name="Dt">相邻成员间隔。</param>
/// <param name="Id">provider 签发的调用 id。</param>
/// <param name="Name">工具名；<see langword="null"/> 表示这条 delta 没带名字。</param>
/// <param name="Args">参数增量。</param>
/// <remarks>
/// <b><paramref name="Name"/> 的"有无"本身是语义。</b> 上游在 JS 里用
/// <c>Object.hasOwn</c> 区分"没带 name"与"name 是空串"，本仓用
/// <see langword="null"/> 表达前者——空串根本进不了压缩记录
/// （见 <see cref="AssistantStreamAccumulator.Push"/>：空 name 一律落成原始 chunk），
/// 所以 <c>Name is not null</c> 与 <c>hasOwn</c> 等价。少了这条等价关系，
/// 多条参数 delta 会因为"有的带名字有的不带"被判成不同段，压缩率掉一半。
/// </remarks>
public sealed record ToolCallChunksRecord(
    long Time0,
    int Index,
    IReadOnlyList<long> Dt,
    ToolCallId Id,
    string? Name,
    IReadOnlyList<string> Args) : PackedStreamRun
{
    /// <inheritdoc />
    public override IReadOnlyList<string> Members => Args;
}

/// <summary>一条原样保留的 chunk。</summary>
/// <param name="Time">时间戳。</param>
/// <param name="Chunk">chunk。</param>
public sealed record RawChunkRecord(long Time, StreamChunk Chunk) : AssistantStreamRecord;

/// <summary>
/// 增量地把一次调用压成紧凑记录，且不额外保留第二份原始 chunk 列表。
/// </summary>
/// <remarks>
/// <b>"不保留第二份"是这个类存在的全部理由。</b> 一边记原始 chunk、一边记压缩记录，
/// 长流下内存翻倍；而流式调用的内存峰值恰恰是最敏感的指标。
/// </remarks>
public sealed class AssistantStreamAccumulator
{
    private readonly List<MutableRecord> _records = [];

    /// <summary>把一个带时间戳的 chunk 加进紧凑流。</summary>
    /// <param name="value">模型 chunk 与它原始的会话时间戳。</param>
    /// <returns>给装配与实时发布用的、脱离的不可变副本。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 或它的 chunk 为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentOutOfRangeException">下标为负。</exception>
    public TimedStreamChunk Push(TimedStreamChunk value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(value.Chunk);

        var time = value.Time;
        var chunk = value.Chunk;
        var timed = new TimedStreamChunk(time, chunk);
        var previous = _records.Count == 0 ? null : _records[^1];

        switch (chunk)
        {
            case TextDeltaChunk text:
            {
                SafeIndex(text.Index, RunKinds.Text);
                if (previous is MutableRun { Kind: RunKinds.Text } run && run.Index == text.Index)
                {
                    run.AppendMember(time, text.Text);
                }
                else
                {
                    _records.Add(MutableRun.Start(RunKinds.Text, time, text.Index, default, null, text.Text));
                }

                return timed;
            }

            case ReasoningDeltaChunk reasoning:
            {
                SafeIndex(reasoning.Index, RunKinds.Reasoning);
                if (previous is MutableRun { Kind: RunKinds.Reasoning } run && run.Index == reasoning.Index)
                {
                    run.AppendMember(time, reasoning.Text);
                }
                else
                {
                    _records.Add(MutableRun.Start(
                        RunKinds.Reasoning, time, reasoning.Index, default, null, reasoning.Text));
                }

                return timed;
            }

            case ToolCallDeltaChunk toolCall:
            {
                SafeIndex(toolCall.Index, RunKinds.ToolCall);

                // 空 id 或空 name 的 delta **不许进压缩记录**：压缩记录把 id/name 提升成
                // 段级字段，一条空 id 的 delta 一旦并进任何一段，整段的 id 就错了。
                // 上游的判据是 `id.length === 0 || name === ''`——注意是**严格等于空串**，
                // "没带 name"（undefined）不会落进这一支。
                if (toolCall.Id.IsEmpty || toolCall.Name == string.Empty)
                {
                    _records.Add(MutableRaw.Capture(time, chunk));
                    return timed;
                }

                // name 的"有无"必须一致才算同一段：上游逐个比
                // `Object.hasOwn(previous,'name') === Object.hasOwn(chunk,'name')` 与值。
                // 少了这一条，一条带名字的 delta 后面跟一条不带的，两段会被错误合并，
                // 而合并后的段名取决于谁先来——纯属巧合。
                if (previous is MutableRun { Kind: RunKinds.ToolCall } run
                    && run.Index == toolCall.Index
                    && run.Id == toolCall.Id
                    && (run.Name is not null) == (toolCall.Name is not null)
                    && string.Equals(run.Name, toolCall.Name, StringComparison.Ordinal))
                {
                    run.AppendMember(time, toolCall.ArgumentsDelta);
                }
                else
                {
                    _records.Add(MutableRun.Start(
                        RunKinds.ToolCall,
                        time,
                        toolCall.Index,
                        toolCall.Id,
                        toolCall.Name,
                        toolCall.ArgumentsDelta));
                }

                return timed;
            }

            case BlockStartChunk or BlockEndChunk or UsageChunk or FinishChunk:
                _records.Add(MutableRaw.Capture(time, chunk));
                return timed;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(value), chunk.Type, "unknown stream chunk type");
        }
    }

    /// <summary>取当前紧凑流。</summary>
    /// <returns>适合放进持久事件的脱离记录列表。</returns>
    public IReadOnlyList<AssistantStreamRecord> Snapshot()
    {
        var records = new List<AssistantStreamRecord>(_records.Count);
        foreach (var record in _records)
        {
            records.Add(record.ToRecord());
        }

        return records;
    }

    private static void SafeIndex(int index, string label)
    {
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index), index, $"{label} index must be a non-negative safe integer");
        }
    }

    /// <summary>run 的 kind 字面量。</summary>
    private static class RunKinds
    {
        public const string Text = "text-chunks";
        public const string Reasoning = "reasoning-chunks";
        public const string ToolCall = "tool-call-chunks";
    }

    /// <summary>压缩期的可变记录。</summary>
    /// <remarks>
    /// 可变是必需的：每次追加都重建 <see cref="IReadOnlyList{T}"/> 会让长流退化成
    /// O(n²)。<see cref="ToRecord"/> 是唯一的出口，它把内容复制成不可变形状。
    /// 分两个子类而不是一个带 <c>Raw</c> 可空字段的类：后者会让"这条记录是压缩段吗"
    /// 变成一次可空判断，而任何一处判错都会静默产出空的成员数组。
    /// </remarks>
    private abstract class MutableRecord
    {
        public abstract AssistantStreamRecord ToRecord();
    }

    private sealed class MutableRun : MutableRecord
    {
        private readonly List<long> _dt = [];
        private readonly List<string> _members = [];

        private MutableRun(
            string kind, long time0, int index, ToolCallId id, string? name, string first)
        {
            Kind = kind;
            Time0 = time0;
            Index = index;
            Id = id;
            Name = name;
            LastTime = time0;
            _members.Add(first);
        }

        public string Kind { get; }

        public long Time0 { get; }

        public int Index { get; }

        public ToolCallId Id { get; }

        public string? Name { get; }

        public long LastTime { get; private set; }

        public static MutableRun Start(
            string kind, long time0, int index, ToolCallId id, string? name, string first) =>
            new(kind, time0, index, id, name, first);

        public void AppendMember(long time, string member)
        {
            _dt.Add(time - LastTime);
            _members.Add(member);
            LastTime = time;
        }

        public override AssistantStreamRecord ToRecord() => Kind switch
        {
            RunKinds.Text => new TextChunksRecord(Time0, Index, [.. _dt], [.. _members]),
            RunKinds.Reasoning => new ReasoningChunksRecord(Time0, Index, [.. _dt], [.. _members]),
            RunKinds.ToolCall => new ToolCallChunksRecord(Time0, Index, [.. _dt], Id, Name, [.. _members]),
            _ => throw new InvalidOperationException($"unknown packed run kind '{Kind}'"),
        };
    }

    private sealed class MutableRaw(long time, StreamChunk chunk) : MutableRecord
    {
        public long Time { get; } = time;

        public StreamChunk Chunk { get; } = chunk;

        public static MutableRaw Capture(long time, StreamChunk chunk) => new(time, chunk);

        public override AssistantStreamRecord ToRecord() => new RawChunkRecord(Time, Chunk);
    }
}

/// <summary>把紧凑记录展开成精确的时间戳 chunk 序列（含校验）。</summary>
public static class AssistantStreams
{
    /// <summary>展开一个持久 Assistant 流。</summary>
    /// <param name="stream">一次持久结算里的紧凑记录。</param>
    /// <returns>保持每个原始 delta 边界的时间戳 chunk。</returns>
    /// <exception cref="ArgumentException">某条记录或重建出的时间戳不合法。</exception>
    /// <remarks>
    /// <b>这是"从持久边界读回来"时的校验通道。</b> 上游注释写明
    /// "readers trust the static record type; expandAssistantStream is the validating path
    /// for records read at a durable boundary"——本仓照此：其余读取函数信任入参，
    /// 只有这里逐条校验。校验项里刻意保留的两条是**自洽性**而不是合法性：
    /// 成员数组非空、<c>dt</c> 长度恰好是成员数减一。它们不自洽意味着日志已经坏了，
    /// 继续展开会得到一条时间轴对不上的流，而症状要到很久以后才显现。
    /// </remarks>
    public static IReadOnlyList<TimedStreamChunk> Expand(IReadOnlyList<AssistantStreamRecord> stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var chunks = new List<TimedStreamChunk>();
        foreach (var candidate in stream)
        {
            Validate(candidate);

            if (candidate is RawChunkRecord raw)
            {
                chunks.Add(new TimedStreamChunk(raw.Time, raw.Chunk));
                continue;
            }

            var run = (PackedStreamRun)candidate;
            var time = run.Time0;
            for (var offset = 0; offset < run.Members.Count; offset++)
            {
                if (offset > 0)
                {
                    time += run.Dt[offset - 1];
                }

                chunks.Add(new TimedStreamChunk(time, run switch
                {
                    TextChunksRecord _ => new TextDeltaChunk(run.Index, run.Members[offset]),
                    ReasoningChunksRecord _ => new ReasoningDeltaChunk(run.Index, run.Members[offset]),
                    ToolCallChunksRecord toolRun => new ToolCallDeltaChunk(
                        run.Index, toolRun.Id, toolRun.Name, run.Members[offset]),
                    _ => throw new ArgumentException(
                        $"unsupported packed run type '{run.GetType().Name}'", nameof(stream)),
                }));
            }
        }

        return chunks;
    }

    /// <summary>一次时间戳流里第一个 token 的时间（按 <see cref="IsTokenDelta"/> 判）。</summary>
    /// <param name="stream">紧凑记录。</param>
    /// <returns>第一个 token 的时间；没有 token 时为 <see langword="null"/>。</returns>
    /// <remarks>用于测量首字延迟。找到第一条命中的成员就停，不扫完。</remarks>
    public static long? FirstTokenTime(IReadOnlyList<AssistantStreamRecord> stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        foreach (var record in stream)
        {
            var time = record switch
            {
                RawChunkRecord raw => IsTokenDelta(raw.Chunk) ? raw.Time : (long?)null,
                PackedStreamRun run => RunFirstTokenTime(run),
                _ => null,
            };

            if (time is not null)
            {
                return time;
            }
        }

        return null;
    }

    /// <summary>一条压缩段里第一个满足 <see cref="IsTokenDelta"/> 的成员时间。</summary>
    /// <param name="run">压缩段。</param>
    /// <returns>成员时间；没有合格成员时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>带名字的工具调用段直接返回 <c>Time0</c>。</b> 因为
    /// <see cref="IsTokenDelta"/> 对"带 name 的 tool-call-delta"恒为真——
    /// 名字出现本身就是模型开始输出的信号，哪怕参数增量还是空的。
    /// </remarks>
    public static long? RunFirstTokenTime(PackedStreamRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (run is ToolCallChunksRecord { Name: not null })
        {
            return run.Time0;
        }

        return FirstRunMemberTime(run, static member => member.Length != 0);
    }

    /// <summary>一条压缩段里第一个非空白文本成员的时间。</summary>
    /// <param name="run">压缩段。</param>
    /// <returns>成员时间；工具调用段或没有合格成员时为 <see langword="null"/>。</returns>
    public static long? RunFirstVisibleTime(PackedStreamRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run is ToolCallChunksRecord ? null : FirstRunMemberTime(run, JsText.HasNonWhitespace);
    }

    /// <summary>一条紧凑流里是否含任何读者可见内容。</summary>
    /// <param name="stream">紧凑记录。</param>
    /// <returns>有可见内容为 <see langword="true"/>。</returns>
    public static bool HasVisibleContent(IReadOnlyList<AssistantStreamRecord> stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        foreach (var record in stream)
        {
            var visible = record switch
            {
                RawChunkRecord raw => IsVisibleChunk(raw.Chunk),
                PackedStreamRun run => RunFirstVisibleTime(run) is not null,
                _ => false,
            };

            if (visible)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>一条紧凑流里是否含非空白可见文本。</summary>
    /// <param name="stream">紧凑记录。</param>
    /// <returns>贡献了可见文本为 <see langword="true"/>。</returns>
    public static bool HasVisibleText(IReadOnlyList<AssistantStreamRecord> stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        foreach (var record in stream)
        {
            switch (record)
            {
                case TextChunksRecord textRun:
                    if (textRun.Texts.Any(JsText.HasNonWhitespace))
                    {
                        return true;
                    }

                    break;
                case RawChunkRecord raw when ChunkHasVisibleText(raw.Chunk):
                    return true;
                default:
                    break;
            }
        }

        return false;
    }

    /// <summary>一条紧凑流里最后一个指定类型的原始 chunk。</summary>
    /// <typeparam name="T">chunk 类型。</typeparam>
    /// <param name="stream">紧凑记录。</param>
    /// <returns>最后一个匹配的 chunk；没有时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>只对"从不被压缩"的类型有意义。</b> 上游用类型系统限定了入参只能是
    /// <c>block-start</c>/<c>block-end</c>/<c>usage</c>/<c>finish</c>；C# 表达不了
    /// "排除三个 delta 类型"的约束，所以这里**对 delta 类型恒返回
    /// <see langword="null"/>**——它们躺在压缩段里，不在原始记录里。
    /// 传 delta 类型不算错，但会得到空结果，这是 C# 侧的固有不对称（<c>C069</c>）。
    /// </remarks>
    public static T? LastChunk<T>(IReadOnlyList<AssistantStreamRecord> stream)
        where T : StreamChunk
    {
        ArgumentNullException.ThrowIfNull(stream);

        for (var index = stream.Count - 1; index >= 0; index--)
        {
            if (stream[index] is RawChunkRecord raw && raw.Chunk is T chunk)
            {
                return chunk;
            }
        }

        return null;
    }

    /// <summary>一条紧凑流里指定类型的全部原始 chunk（按流顺序）。</summary>
    /// <typeparam name="T">chunk 类型。</typeparam>
    /// <param name="stream">紧凑记录。</param>
    /// <returns>匹配的 chunk；没有时为空。</returns>
    public static IReadOnlyList<T> Chunks<T>(IReadOnlyList<AssistantStreamRecord> stream)
        where T : StreamChunk
    {
        ArgumentNullException.ThrowIfNull(stream);

        var chunks = new List<T>();
        foreach (var record in stream)
        {
            if (record is RawChunkRecord raw && raw.Chunk is T chunk)
            {
                chunks.Add(chunk);
            }
        }

        return chunks;
    }

    /// <summary>把流里的文本增量按流顺序拼起来（推理与工具参数不参与）。</summary>
    /// <param name="stream">紧凑记录。</param>
    /// <returns>拼接后的文本；没有文本增量为空串。</returns>
    public static string JoinText(IReadOnlyList<AssistantStreamRecord> stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var parts = new List<string>();
        foreach (var record in stream)
        {
            switch (record)
            {
                case TextChunksRecord run:
                    parts.Add(string.Concat(run.Texts));
                    break;
                case RawChunkRecord { Chunk: TextDeltaChunk delta }:
                    parts.Add(delta.Text);
                    break;
                default:
                    break;
            }
        }

        return string.Concat(parts);
    }

    /// <summary>把一条紧凑流喂给装配器，且不把成员逐个物化。</summary>
    /// <param name="stream">紧凑记录。</param>
    /// <param name="assembler">要喂的装配器；省略则新建一个。</param>
    /// <returns>喂完每条记录之后的同一个装配器。</returns>
    /// <remarks>
    /// <para>
    /// <b>每段只推一条"把成员拼起来"的 delta，装配结果不变。</b> 理由是装配对文本
    /// 只做字符串拼接，拼一次和拼 n 次的结果相同——这一点让重放不必逐 delta 走一遍。
    /// </para>
    /// <para>
    /// <b>入参被信任、不校验。</b> 从持久边界读回来的流应当先过
    /// <see cref="Expand"/>。少这一次校验是刻意的：重放热路径上再校验一遍，
    /// 等于把"日志坏了会被发现"这件事推迟到重放之后。
    /// </para>
    /// </remarks>
    public static BlockAssembler Assemble(
        IReadOnlyList<AssistantStreamRecord> stream,
        BlockAssembler? assembler = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var target = assembler ?? new BlockAssembler();

        foreach (var record in stream)
        {
            switch (record)
            {
                case RawChunkRecord raw:
                    target.Push(raw.Chunk);
                    break;
                case TextChunksRecord run:
                    target.Push(new TextDeltaChunk(run.Index, string.Concat(run.Texts)));
                    break;
                case ReasoningChunksRecord run:
                    target.Push(new ReasoningDeltaChunk(run.Index, string.Concat(run.Texts)));
                    break;
                case ToolCallChunksRecord run:
                    target.Push(new ToolCallDeltaChunk(
                        run.Index, run.Id, run.Name, string.Concat(run.Args)));
                    break;
                default:
                    throw new ArgumentException(
                        $"unsupported assistant stream record type '{record.GetType().Name}'",
                        nameof(stream));
            }
        }

        return target;
    }

    /// <summary>一个 chunk 是否携带模型的第一个输出 token（用于延迟测量）。</summary>
    /// <param name="chunk">任意流 chunk。</param>
    /// <returns>
    /// 非空的文本/推理增量、非空的工具参数增量、以及**任何带名字的工具调用 delta**
    /// 为 <see langword="true"/>；块、记账、结束 chunk 为 <see langword="false"/>。
    /// </returns>
    public static bool IsTokenDelta(StreamChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return chunk switch
        {
            TextDeltaChunk text => text.Text.Length != 0,
            ReasoningDeltaChunk reasoning => reasoning.Text.Length != 0,
            ToolCallDeltaChunk toolCall => toolCall.ArgumentsDelta.Length != 0 || toolCall.Name is not null,
            _ => false,
        };
    }

    /// <summary>一个 chunk 本身是否贡献读者可见的转写内容。</summary>
    /// <param name="chunk">任意流 chunk。</param>
    /// <returns>转写读者会看到这个 chunk 为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 文本与推理只在**含非空白内容**时算；其余块在"开始"和"结束"两处都算，
    /// <b>但工具调用不算</b>——它是协议而不是内容，用户不该在转写里看到一串 JSON。
    /// </remarks>
    public static bool IsVisibleChunk(StreamChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return chunk switch
        {
            TextDeltaChunk text => JsText.HasNonWhitespace(text.Text),
            ReasoningDeltaChunk reasoning => JsText.HasNonWhitespace(reasoning.Text),
            BlockStartChunk start => start.BlockType
                is not (ContentBlockTypes.Text or ContentBlockTypes.Reasoning or ContentBlockTypes.ToolCall),
            BlockEndChunk end => BlockIsVisible(end.Block),
            _ => false,
        };
    }

    /// <summary>一个 chunk 是否携带非空白文本（文本增量，或已完成的文本块）。</summary>
    /// <param name="chunk">任意流 chunk。</param>
    /// <returns>贡献了可见文本为 <see langword="true"/>。</returns>
    public static bool ChunkHasVisibleText(StreamChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return chunk switch
        {
            TextDeltaChunk text => JsText.HasNonWhitespace(text.Text),
            BlockEndChunk { Block: TextBlock block } => JsText.HasNonWhitespace(block.Text),
            _ => false,
        };
    }

    private static bool BlockIsVisible(ContentBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return block switch
        {
            ToolCallBlock => false,
            TextBlock text => JsText.HasNonWhitespace(text.Text),
            ReasoningBlock reasoning => JsText.HasNonWhitespace(reasoning.Text),
            _ => true,
        };
    }

    private static long? FirstRunMemberTime(PackedStreamRun run, Func<string, bool> predicate)
    {
        var time = run.Time0;
        for (var offset = 0; offset < run.Members.Count; offset++)
        {
            if (offset > 0)
            {
                time += run.Dt[offset - 1];
            }

            if (predicate(run.Members[offset]))
            {
                return time;
            }
        }

        return null;
    }

    private static void Validate(AssistantStreamRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        switch (record)
        {
            case RawChunkRecord raw:
                if (raw.Chunk is null)
                {
                    throw new ArgumentException("assistant stream raw chunk must not be null");
                }

                return;

            case TextChunksRecord run:
                ValidateRun(run, run.Texts, "text-chunks");
                return;

            case ReasoningChunksRecord run:
                ValidateRun(run, run.Texts, "reasoning-chunks");
                return;

            case ToolCallChunksRecord run:
                ValidateRun(run, run.Args, "tool-call-chunks");
                if (run.Id.IsEmpty)
                {
                    throw new ArgumentException("tool-call-chunks id must be a non-empty string");
                }

                if (run.Name is not null && run.Name.Length == 0)
                {
                    throw new ArgumentException("tool-call-chunks name must be a non-empty string");
                }

                return;

            default:
                throw new ArgumentException(
                    $"unsupported assistant stream record type '{record.GetType().Name}'");
        }
    }

    private static void ValidateRun(PackedStreamRun run, IReadOnlyList<string> members, string label)
    {
        if (members.Count == 0)
        {
            throw new ArgumentException($"{label} members must be non-empty");
        }

        if (run.Index < 0)
        {
            throw new ArgumentException($"{label} index must be a non-negative safe integer");
        }

        if (run.Dt.Count != members.Count - 1)
        {
            throw new ArgumentException(
                $"{label} dt length must be one less than its members "
                + $"(expected {members.Count - 1}, got {run.Dt.Count})");
        }
    }
}
