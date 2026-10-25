namespace Dsh.TestSupport.Scenarios;

/// <summary>
/// 报告里一个偏离项的落点。
/// </summary>
/// <remarks>
/// <para>
/// 存在的理由只有一条：<b>偏离必须能定位到具体事件序号</b>（`01-baseline.md` 判据④的原话）。
/// "第 3 条流对不上"这种说法在 712 个 golden 面前等于没说；"事件 seq 12 对不上"才是可行动的。
/// </para>
/// <para>
/// 所以落点是**结构化**的（kind + index），不是拼好的字符串。拼字符串看着省事，
/// 代价是报告一旦要按落点筛选/排序就得回头解析自己写的文本。
/// </para>
/// </remarks>
public sealed record ScenarioLocation
{
    private ScenarioLocation(string kind, long index)
    {
        Kind = kind;
        Index = index;
    }

    /// <summary>落点种类：<c>event</c> / <c>line</c> / <c>call</c> / <c>chunk</c>。</summary>
    public string Kind { get; }

    /// <summary>1 起始的序号（事件 seq、行号、第几次模型调用、第几个 chunk）。</summary>
    public long Index { get; }

    /// <summary>会话事件序号（1 起始，与 dsh 的 <c>seq</c> 一致）。</summary>
    /// <param name="seq">事件序号。</param>
    /// <returns>落点。</returns>
    public static ScenarioLocation Event(long seq) => new("event", seq);

    /// <summary>JSONL 行号（1 起始）。</summary>
    /// <param name="line">行号。</param>
    /// <returns>落点。</returns>
    public static ScenarioLocation Line(long line) => new("line", line);

    /// <summary>第几次模型调用（1 起始，按录制顺序）。</summary>
    /// <param name="call">调用序号。</param>
    /// <returns>落点。</returns>
    public static ScenarioLocation Call(long call) => new("call", call);

    /// <summary>一次流里的第几个 chunk（1 起始）。</summary>
    /// <param name="chunk">chunk 序号。</param>
    /// <returns>落点。</returns>
    public static ScenarioLocation Chunk(long chunk) => new("chunk", chunk);
}
