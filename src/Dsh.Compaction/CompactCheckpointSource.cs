namespace Dsh.Compaction;

using Dsh.Commands;
using Dsh.Ai;

/// <summary>
/// 压缩 checkpoint 的消息来源：每个后端用它来替换一段历史的那条用户消息
/// （上游 <c>compaction/src/checkpoint.ts</c>，51 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是"来源"的一种，不是"记录"的一种。</b> 它出现在会话消息上，标记"这条用户消息
/// 是一次压缩的产物"，但它不认识会话、不认识历史范围、不认识摘要内容——那些都在
/// <c>index.ts</c> 的 <c>CompactionEngine</c> 里，本仓尚未落。
/// </para>
/// <para>
/// <b>⚠️ 判别靠 <see cref="MarkerKind"/> 这一个**唯一标记**，不靠类型形状。</b>
/// 上游的谓词是 <c>source.kind === 'compact-checkpoint'</c>——一个字符串比较。
/// 本仓保留了这一层：<see cref="IsCheckpoint"/> 先看类型（编译期就够），
/// 再看 <c>Kind</c>（处理"从持久化读回来的来源是别的类型但带同一个 kind"这一情形）。
/// </para>
/// <para>
/// <b>⚠️ 为什么标记要冻结（上游 <c>Object.freeze</c>）：</b> 它同时是**线上的判别值**与
/// **持久记录的判别值**。一旦某个调用方改掉它，同一份会话在"刚写出"与"重新读入"两条路上
/// 就会得出不同的判别结果——而这种不一致只会在回放时暴露。本仓用 <c>const</c> 字符串表达同一件事。
/// </para>
/// </remarks>
public sealed record CompactCheckpointMessageSource : MessageSource
{
    /// <summary>线上与持久记录里的判别标记（上游 <c>COMPACT_CHECKPOINT_MARKER.kind</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 它是协议常量，不是文案。</b> 改它等于改持久格式——已写出的会话将读不出 checkpoint。
    /// </remarks>
    public const string MarkerKind = "compact-checkpoint";

    /// <summary>创建一个与某次压缩事务关联的 checkpoint 来源。</summary>
    /// <param name="compactionId">所属压缩事务身份。</param>
    /// <param name="sourceCommandId">发起这次手动压缩的命令；自动触发时为 <see langword="null"/>。</param>
    /// <exception cref="ArgumentException"><paramref name="compactionId"/> 是默认值。</exception>
    public CompactCheckpointMessageSource(CompactionId compactionId, CommandId? sourceCommandId = null)
    {
        // ⚠️ 空 id 的 checkpoint 没有意义：它无法与任何一次事务对上，
        //    回放时也查不出"这条消息属于哪次压缩"。上游的 `Branded` 不管这件事
        //    （TS 侧空串是合法字符串），本仓在构造函数上挡住——这是**收紧**，
        //    但收紧的是"什么都不指向"的那种值，不会误伤真实用法。
        if (compactionId.IsEmpty)
        {
            throw new ArgumentException(
                "a compaction checkpoint must name a non-empty compaction id", nameof(compactionId));
        }

        CompactionId = compactionId;
        SourceCommandId = sourceCommandId;
    }

    /// <summary>所属压缩事务身份。</summary>
    public CompactionId CompactionId { get; }

    /// <summary>发起这次手动压缩的命令；自动触发时为 <see langword="null"/>。</summary>
    /// <remarks>
    /// <b>⚠️ 可缺是刻意的。</b> 上游用 `...sourceCommandId === undefined ? {} : { sourceCommandId }`
    /// 表达"没这个字段"与"有这个字段"的区别——自动压缩不是命令触发的，它的 checkpoint 上
    /// **不应该**出现一个空的 command id。本仓用 <see langword="null"/> 承载同一个语义，
    /// 并在序列化层保证"null 不写出字段"（`C004` 的三态纪律）。
    /// </remarks>
    public CommandId? SourceCommandId { get; }

    /// <inheritdoc />
    public override string Kind => MarkerKind;
}

/// <summary>
/// checkpoint 来源的判别与构造（上游 <c>compactCheckpointSource</c> / <c>isCompactCheckpointSource</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 与上游的根本差别：C# 从名义出发，TS 从结构出发。</b>
/// 上游的 <c>isCompactCheckpointSource</c> 判的是 <c>source.kind === 'compact-checkpoint'</c>——
/// 一个**字符串比较**，因为 TS 的类型在运行期被擦除，结构是唯一的真相。
/// 本仓相反：<see cref="CompactCheckpointMessageSource"/> **是一个真类型**，
/// 类型本身就是身份，<c>Kind</c> 只是它在线上与持久记录里的名字。
/// </para>
/// <para>
/// <b>⚠️ 所以这里没有"用 kind 判出一个能读字段的假类型"这种事。</b>
/// 我曾按上游的形状写过一个"先看类型、再看 Kind"的两段判别，理由是
/// "持久化读回来的可能是另一个类型、带同一个 Kind"——**那个场景在本仓不存在**：
/// <c>MessageReader.ReadSource</c> 按 <c>kind</c> 分派，认识的 kind 会分派成具体类型，
/// 不认识的落到 <see cref="OpaqueMessageSource"/>（它保留原始 JSON，字段读得出来）。
/// 换句话说本仓只有三种落点，没有"半认识的伪类型"那一格。**从 TS 的结构化类型反推 C# 的设计会造出幻影。**
/// </para>
/// <para>
/// <b>⚠️ 仍有 <c>Opaque</c> 这一格，但它是"读侧还没学会这个 kind"，不是常态。</b>
/// 给它判"是 checkpoint"是对的（<c>kind</c> 精确），但**不假装能给出
/// <see cref="CompactCheckpointMessageSource"/> 实例**——那需要解析原始 JSON，
/// 而正确做法是让读侧学会这个 kind（一行分派），不是在这里兜底造对象。
/// </para>
/// </remarks>
public static class CompactCheckpointSources
{
    /// <summary>创建一个与某次压缩事务关联的 checkpoint 来源（上游 <c>compactCheckpointSource</c>）。</summary>
    /// <param name="compactionId">所属压缩事务身份。</param>
    /// <param name="sourceCommandId">发起这次手动压缩的命令；自动触发时省略。</param>
    /// <returns>不可变的 checkpoint 来源。</returns>
    /// <exception cref="ArgumentException"><paramref name="compactionId"/> 是默认值。</exception>
    public static CompactCheckpointMessageSource Create(
        CompactionId compactionId,
        CommandId? sourceCommandId = null) => new(compactionId, sourceCommandId);

    /// <summary>判断一个消息来源是不是压缩 checkpoint（上游 <c>isCompactCheckpointSource</c>）。</summary>
    /// <param name="source">从消息上取到的来源。</param>
    /// <returns>是不是 checkpoint 来源。</returns>
    /// <remarks>
    /// <b>⚠️ 主判据是类型，不是字符串。</b> 这是 C# 与 TS 的分岔点：上游写
    /// <c>source.kind === 'compact-checkpoint'</c>，本仓写
    /// <c>source is CompactCheckpointMessageSource</c>。
    /// 第二句（<see cref="OpaqueMessageSource"/> 的 kind 比对）只在**读侧还没学会这个 kind** 时救场，
    /// 它是补丁，不是主干——别把它当成"主流路径"。
    /// </remarks>
    public static bool IsCheckpoint(MessageSource? source) => source switch
    {
        CompactCheckpointMessageSource => true,
        // 读侧暂存态：kind 精确，所以判别成立；但字段不在类型上（见 AsCheckpoint 的说明）。
        OpaqueMessageSource opaque => string.Equals(
            opaque.SourceKind, CompactCheckpointMessageSource.MarkerKind, StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>把来源当 checkpoint 取出来。</summary>
    /// <param name="source">从消息上取到的来源。</param>
    /// <returns>checkpoint 来源；不是时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 它只做一次类型转换，不解析、不兜底、不造对象。</b>
    /// 上游不需要这个函数——TS 的类型谓词会自动窄化调用方的变量，于是
    /// <c>if (isCompactCheckpointSource(s)) { s.compactionId }</c> 直接可读。
    /// C# 没有这种窄化，所以取字段要单独来一次 <c>as</c>。
    /// <para>
    /// 对 <see cref="OpaqueMessageSource"/> 返回 <see langword="null"/> 是**如实的**：
    /// 那种情形下 id 在原始 JSON 里，正确修法是让 <c>MessageReader</c> 认识这个 kind
    /// （分派一行），而不是在这里塞一段 JSON 解析。
    /// </para>
    /// </remarks>
    public static CompactCheckpointMessageSource? AsCheckpoint(MessageSource? source) =>
        source as CompactCheckpointMessageSource;
}
