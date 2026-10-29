namespace Dsh.Session;

using Dsh.Ai;

/// <summary>代理的一条有序待处理消息列表（上游 <c>InboxTarget</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两个取值都是落盘的判别字段，不是枚举的别名。</b> <c>'next-turn'</c> / <c>'next-step'</c>
/// 会原样写进 <c>agent/inbox/spliced</c> 的 <c>target</c>，所以 <see cref="Value"/> 是契约。
/// </para>
/// <para>
/// <b>⚠️ 它住在本仓的 <c>Dsh.Session</c>，而不住在 <c>Dsh.AgentLoop</c>。</b> 上游把这个类型
/// 放在 <c>packages/core/agent</c>，事件映射也由那个包用模块增强声明进 <c>SessionEventMap</c>；
/// 本仓没有跨程序集的类型合并（`C110`），事件载荷必须有一个**具体 record**，
/// 而那个 record 要能被 `Dsh.Session.Json`（L4）编解码——让 L4 反向认识 L5 的
/// `Dsh.AgentLoop` 会直接打破依赖方向。于是判别值跟事件一起落在 L4，
/// 代价是 L4 认识"inbox"这个词（`C236`）。
/// </para>
/// <para>
/// <b><c>default(InboxTarget)</c> 不是合法取值。</b> 上游的类型是两个字符串字面量的联合，
/// 没有"第三态"；本仓是结构体，`default` 一定存在。所以 <see cref="Value"/> 在那种取值上
/// **直接抛**而不是返回空串——空串会一路流到编码器里，写出一条 `"target":""` 的日志，
/// 而读回来的那一刻才炸。
/// </para>
/// </remarks>
public readonly record struct InboxTarget
{
    /// <summary><c>next-turn</c> 的落盘取值。</summary>
    public const string NextTurnValue = "next-turn";

    /// <summary><c>next-step</c> 的落盘取值。</summary>
    public const string NextStepValue = "next-step";

    private readonly string? _value;

    private InboxTarget(string value) => _value = value;

    /// <summary>逐个回合消费的排队提示。</summary>
    public static InboxTarget NextTurn { get; } = new(NextTurnValue);

    /// <summary>下一个步边界消费的输入。</summary>
    public static InboxTarget NextStep { get; } = new(NextStepValue);

    /// <summary>落盘取值。</summary>
    /// <exception cref="InvalidOperationException">这是 <c>default(InboxTarget)</c>。</exception>
    public string Value =>
        _value ?? throw new InvalidOperationException("default(InboxTarget) is not a valid inbox target");

    /// <summary>认一个落盘取值。</summary>
    /// <param name="value">候选字符串。</param>
    /// <param name="target">认出来的目标。</param>
    /// <returns>是否是已知取值。</returns>
    public static bool TryParse(string? value, out InboxTarget target)
    {
        switch (value)
        {
            case NextTurnValue:
                target = NextTurn;
                return true;
            case NextStepValue:
                target = NextStep;
                return true;
            default:
                target = default;
                return false;
        }
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary><c>agent/inbox/spliced</c> 的 <c>outcome</c> 字段取值。</summary>
/// <remarks>
/// <b>只有一个取值，所以它不是一个枚举。</b> 上游的类型是字面量 <c>'canceled'</c>——
/// "别的时候这个键根本不出现"。本仓用一个常量承载它，事件上则是
/// <see cref="AgentInboxSplicedEvent.Canceled"/> 这个布尔；写成单成员枚举会让人
/// 以为将来还会有第二个取值，而那一天真到了，缺的是**读侧的拒收策略**，不是一个枚举成员。
/// </remarks>
public static class InboxSpliceOutcomes
{
    /// <summary>这次改动是一次取消：删掉的条目按丢弃通知出去。</summary>
    public const string Canceled = "canceled";
}

/// <summary>
/// 一次对代理待处理输入列表的规范化改动（上游 <c>agent/inbox/spliced</c> 的载荷）。
/// </summary>
/// <param name="Target">被改动的那条列表。</param>
/// <param name="Start">起点（已经归一化过：非负、且不超过原长度）。</param>
/// <param name="Inserted">插进这个位置的消息。</param>
/// <remarks>
/// <para>
/// <b>这个事件的 <c>data</c> 是一个对象，不是消息本身。</b> 形状是
/// <c>{ target, start, removedCount?, inserted, outcome? }</c>——两个可选键都只在该出现时出现，
/// 顺序也照上游字面量（`C237`）。照着"反正读回来一样"把它们写成恒在，症状是
/// 与上游日志逐字节对不上，而键集对了就没人看得见。
/// </para>
/// <para>
/// <b>追加时不校验坐标。</b> 上游把"这条 splice 说不说得通"全部留给折叠
/// （<c>apply</c>）判：越界的 <c>start</c>、越界的 <c>removedCount</c>、跨列表重复的消息身份
/// 都在<b>重建</b>时拒。写在追加侧会让"一条写坏了的日志"变成"一次当场报错的写入"，
/// 而真实症状恰恰是"昨天写下的日志今天读不回来"——那必须由读的人在读的时候判。
/// </para>
/// </remarks>
public sealed record AgentInboxSplicedEvent : SessionEvent
{
    /// <summary>构造一条待处理输入改动。</summary>
    /// <param name="target">被改动的那条列表。</param>
    /// <param name="start">起点。</param>
    /// <param name="inserted">插入的消息。</param>
    /// <exception cref="ArgumentNullException"><paramref name="inserted"/> 为 <see langword="null"/>。</exception>
    public AgentInboxSplicedEvent(InboxTarget target, long start, IReadOnlyList<UserMessage> inserted)
    {
        ArgumentNullException.ThrowIfNull(inserted);

        Target = target;
        Start = start;
        Inserted = inserted;
    }

    /// <summary>被改动的那条列表。</summary>
    public InboxTarget Target { get; }

    /// <summary>起点。</summary>
    public long Start { get; }

    /// <summary>插入的消息。</summary>
    /// <remarks>
    /// <b><c>init</c> 是给 <c>Session.append</c> 那趟脱钩用的。</b> 事件进日志前要复制一遍
    /// 与调用方共享的容器（见 <c>SessionEventSnapshot</c>），而它靠 <c>with</c> 表达式；
    /// 写成只读属性就只能整条重建。脱钩本身是判据要求的：调用方事后往自己那个列表里
    /// <c>Add</c> 一条，日志不能跟着变。
    /// </remarks>
    public IReadOnlyList<UserMessage> Inserted { get; init; }

    /// <summary>删掉了几条；零或负数时这个键**不写进日志**。</summary>
    /// <remarks>
    /// 上游的形状是 <c>removedCount?: number</c>，而且生产者只在非零时才带这个键
    /// （`...(actualDeleteCount === 0 ? {} : { removedCount })`）。读一方缺席按 0 处理。
    /// </remarks>
    public long? RemovedCount { get; init; }

    /// <summary>这次改动是否是一次"取消"（被删掉的那些条目按丢弃通知出去）。</summary>
    /// <remarks>
    /// 落盘取值是字面量 <c>'canceled'</c>，且只在<b>真的删掉了东西</b>时才出现；
    /// 本仓用布尔承载"是不是这个字面量"，缺席即 <see langword="false"/>。
    /// </remarks>
    public bool Canceled { get; init; }

    /// <inheritdoc />
    public override string Type => SessionEventTypes.AgentInboxSpliced;
}
