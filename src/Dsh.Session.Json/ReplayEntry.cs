namespace Dsh.Session.Json;

using Dsh.Ai;

/// <summary>
/// 回放脚本里的一条（上游 <c>ReplayEntry</c> 联合）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是联合而不是"带可选字段的记录"</b>，三种形态带的东西完全不同：
/// </para>
/// <list type="bullet">
/// <item><see cref="ChunksEntry"/>：正常流——一串 chunk（**裸 chunk，不带时间戳**）。</item>
/// <item><see cref="ThrowEntry"/>：这次调用**抛错**——在吐出这些 chunk 之后抛，
/// 给一个 message 与 code。<c>Accepted</c> 表示"这条抛错是被预期的"（重试测试要它）。</item>
/// <item><see cref="HangEntry"/>：这次调用**挂住不动**——用来测超时与取消。
/// <c>ReadyFile</c> 是"我已经挂上了"的信号文件，缺省则一直挂着。</item>
/// </list>
/// <para>
/// <b>⚠️ 为什么不用一个类加一堆可空字段。</b> 三种形态里同名字段含义不同
/// （<c>chunks</c> 只在 chunks/throw 里有；<c>hang</c> 根本没有 chunk），
/// 而"哪些字段该有值"本身就是判据要守的东西——用可空字段表达会让
/// "chunks 条目带了 message" 这种事变成合法状态。
/// </para>
/// </remarks>
public abstract record ReplayEntry
{
    /// <summary>种类标签（线上的判别字段）。</summary>
    public abstract string Kind { get; }

    /// <summary>正常流：一串 chunk。</summary>
    /// <remarks>
    /// <b>⚠️ 存的是裸 chunk，不带时间戳。</b> 上游 `ReplayEntry.chunks` 就是 `StreamChunk[]`——
    /// 时间戳只在"重放时按原节奏发"那一步用（那需要 <c>AssistantStreamExpansion</c> 的
    /// <c>TimedChunk</c>），而**脚本本身存的是内容**。§621 第一版存了时间戳，
    /// 结果与 override sidecar 侧（那里天然没有时间）对不上——两处形状必须一致。
    /// </remarks>
    /// <param name="Chunks">chunk 序列。</param>
    public sealed record ChunksEntry(IReadOnlyList<StreamChunk> Chunks) : ReplayEntry
    {
        /// <inheritdoc />
        public override string Kind => "chunks";
    }

    /// <summary>抛错：吐完 <paramref name="Chunks"/> 之后抛出。</summary>
    /// <param name="Chunks">抛错前吐出的 chunk。</param>
    /// <param name="Message">错误消息（非空）。</param>
    /// <param name="Code">错误码（非空）。</param>
    /// <param name="Accepted">这次抛错是否**被预期**；缺省表示"不被预期"。</param>
    /// <remarks>
    /// <b>⚠️ <paramref name="Accepted"/> 是三态，不是布尔。</b> 上游写的是
    /// <c>typeof accepted === 'boolean'</c> 才收，且键**缺席**是合法的。
    /// 缺席与 <c>false</c> 的区别在"要不要把这一条当成预期内的失败"——
    /// 用 <c>bool</c> 会把两者压平。
    /// </remarks>
    public sealed record ThrowEntry(
        IReadOnlyList<StreamChunk> Chunks,
        string Message,
        string Code,
        bool? Accepted = null) : ReplayEntry
    {
        /// <inheritdoc />
        public override string Kind => "throw";
    }

    /// <summary>挂住：这次调用不返回，直到被测方给出信号或超时。</summary>
    /// <param name="ReadyFile">"已经挂上"的信号文件；缺省表示一直挂着。</param>
    public sealed record HangEntry(string? ReadyFile = null) : ReplayEntry
    {
        /// <inheritdoc />
        public override string Kind => "hang";
    }
}

/// <summary>
/// 从会话反推出的回放脚本（上游 <c>deriveReplayScript</c> 的产物面）。
/// </summary>
public static class ReplayScript
{
    /// <summary>脚本里一条 <c>chunks</c> 条目应有的键集（上游 <c>hasExactKeys</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 键集是精确的，不是"至少这些"。</b> 上游用 <c>hasExactKeys</c>——
    /// 多一个键就是非法。<c>chunks</c> 条目只允许 <c>kind</c> 与 <c>chunks</c> 两个键。
    /// </remarks>
    public static IReadOnlyList<string> ChunksEntryKeys { get; } = ["kind", "chunks"];

    /// <summary>脚本里一条 <c>throw</c> 条目在没有 <c>accepted</c> 时的键集。</summary>
    public static IReadOnlyList<string> ThrowEntryKeys { get; } =
        ["kind", "chunks", "message", "code"];

    /// <summary>脚本里一条 <c>throw</c> 条目带 <c>accepted</c> 时的键集。</summary>
    public static IReadOnlyList<string> ThrowEntryKeysWithAccepted { get; } =
        ["kind", "chunks", "message", "code", "accepted"];

    /// <summary>脚本里一条 <c>hang</c> 条目在没有 <c>readyFile</c> 时的键集。</summary>
    public static IReadOnlyList<string> HangEntryKeys { get; } = ["kind"];

    /// <summary>脚本里一条 <c>hang</c> 条目带 <c>readyFile</c> 时的键集。</summary>
    public static IReadOnlyList<string> HangEntryKeysWithReadyFile { get; } = ["kind", "readyFile"];
}
