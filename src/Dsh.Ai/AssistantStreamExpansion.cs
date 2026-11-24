namespace Dsh.Ai;

/// <summary>
/// 把紧凑的 <see cref="AssistantStreamRecord"/> 序列展开成带时间戳的 chunk 序列。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是上游 <c>expandAssistantStream</c> 的等价物，用途是回放</b>：从一份录下来的会话
/// 反推出当时每一次模型调用吐出的 chunk 序列，再按同样的顺序重放给被测的 agent loop。
/// 没有它，会话日志只是一串"最终消息"，中间过程（增量、工具参数怎么一点点拼出来）全丢了。
/// </para>
/// <para>
/// <b>⚠️ 时间戳是**累加**出来的，不是每条都带的。</b> 紧凑记录只存"第一个成员的时间"与
/// "相邻成员之间的间隔"，所以展开时必须 `time += dt[i-1]`——**漏掉这一步会让所有 chunk
/// 挤在同一时刻**，而"首字节延迟"这类判据就全部失效。
/// </para>
/// <para>
/// <b>⚠️ `tool-call` 的 `name` 是可选字段，不是空串。</b> 上游写的是
/// <c>...Object.hasOwn(record, 'name') ? { name: record.name } : {}</c> ——
/// 键**缺席**与键在但值为 <see langword="null"/> 是两件事：前者表示"这一条不带名字"，
/// 后者会把名字显式写成"没有"。本仓用 <see langword="null"/> 表达缺席，
/// 由消费侧按"没有名字"处理，**不伪造空串**。
/// </para>
/// </remarks>
public static class AssistantStreamExpansion
{
    /// <summary>展开一条记录序列。</summary>
    /// <param name="stream">紧凑记录。</param>
    /// <returns>按原顺序展开的 chunk，各自带时间戳。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 紧凑记录的 <see cref="PackedStreamRun.Dt"/> 长度与成员数不匹配。
    /// </exception>
    public static IReadOnlyList<TimedChunk> Expand(IReadOnlyList<AssistantStreamRecord> stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var chunks = new List<TimedChunk>(stream.Count);

        foreach (var record in stream)
        {
            if (record is RawChunkRecord raw)
            {
                chunks.Add(new TimedChunk(raw.Time, raw.Chunk));
                continue;
            }

            if (record is not PackedStreamRun run)
            {
                throw new InvalidOperationException(
                    $"assistant stream record \"{record.GetType().Name}\" is not a packed run or a raw chunk");
            }

            // ⚠️ 成员数 - 1 才是间隔数。这个等式不成立说明记录本身坏了，
            //    继续展开只会产出被错位的时间戳。
            if (run.Dt.Count != run.Members.Count - 1)
            {
                throw new InvalidOperationException(
                    $"assistant stream record \"{record.GetType().Name}\" has {run.Members.Count} members "
                    + $"but {run.Dt.Count} intervals (expected {run.Members.Count - 1})");
            }

            var time = run.Time0;
            for (var index = 0; index < run.Members.Count; index++)
            {
                if (index > 0)
                {
                    time += run.Dt[index - 1];
                }

                chunks.Add(new TimedChunk(time, Materialize(run, index)));
            }
        }

        return chunks;
    }

    /// <summary>把紧凑记录的第 <paramref name="index"/> 个成员还原成一个 chunk。</summary>
    /// <param name="run">紧凑记录。</param>
    /// <param name="index">成员下标。</param>
    /// <returns>还原出的 chunk。</returns>
    private static StreamChunk Materialize(PackedStreamRun run, int index) => run switch
    {
        TextChunksRecord text => new TextDeltaChunk(text.Index, text.Texts[index]),
        ReasoningChunksRecord reasoning => new ReasoningDeltaChunk(reasoning.Index, reasoning.Texts[index]),
        ToolCallChunksRecord tool => new ToolCallDeltaChunk(
            tool.Index, tool.Id, tool.Name, tool.Args[index]),
        _ => throw new InvalidOperationException(
            $"assistant stream record \"{run.GetType().Name}\" is a packed run with no known chunk shape"),
    };
}

/// <summary>一个带时间戳的 chunk。</summary>
/// <param name="Time">发出时刻（相对会话开始）。</param>
/// <param name="Chunk">chunk。</param>
public readonly record struct TimedChunk(long Time, StreamChunk Chunk);
