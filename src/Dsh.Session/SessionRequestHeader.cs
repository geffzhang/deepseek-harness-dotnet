namespace Dsh.Session;

using Dsh.Ai;

/// <summary>一次请求的日志头：调用配置与工具声明（上游 <c>EpochHeader</c>）。</summary>
/// <remarks>
/// <para>
/// <b>系统提示词不在这里。</b> 上游刻意把 <c>system</c> 保留成一个 <c>never</c> 字段并注明
/// "系统提示词属于 <c>system/message</c> 事件"——因为提示词是**派生历史的第 0 个表面节点**，
/// 而不是请求头的元数据。把它塞回头里会让"改提示词"变成"换请求头"，
/// 于是 <see cref="SessionRequestHeader.HeaderEquals"/> 会判成"新的一次请求"。
/// </para>
/// <para>
/// <b>可空字段的空值与缺席是一回事，但只在规范化之后。</b>
/// <see cref="SessionRequestHeader.CanonicalHeader"/> 负责把空工具列表变成缺席；
/// 在它之前，两者是不同的状态。
/// </para>
/// </remarks>
public sealed record EpochHeader
{
    /// <summary>会话的调用配置（provider、model、推理强度、采样标量）。</summary>
    public required LlmCallConfig Config { get; init; }

    /// <summary>由精确适配器物化（而不是调用方提议）的字段。</summary>
    public LlmCallConfigAdapterDefaults? AdapterDefaults { get; init; }

    /// <summary>装配好的工具 schema；无工具的请求为缺席。</summary>
    public IReadOnlyList<ToolSchema>? Tools { get; init; }
}

/// <summary>一次 <c>request/header</c> 快照为什么被追加。</summary>
public enum RequestHeaderReason
{
    /// <summary>日志的第一个头（新会话）。</summary>
    Initial,

    /// <summary>一个循环实例在已有头的日志上的第一次请求（重启、fork 种子）。</summary>
    Resume,

    /// <summary>后续请求用了不同的头。</summary>
    Change,

    /// <summary>未变的头开始了一段显式区分的消息序列，或跟在一次表面替换之后。</summary>
    Series,
}

/// <summary>请求头的规范化与相等（上游 <c>request-header.ts</c> 的前半，69 行里的 40 行）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要规范化。</b> 同一次请求的头有两条来源：调用方提议的、以及适配器物化之后的。
/// 前者可能带着空工具列表，后者把空列表省掉。不规范化就会出现"两个语义相同的头被判定为不同"，
/// 于是循环每走一步都写一条 <c>request/header</c>——日志膨胀而没人看得出原因。
/// </para>
/// <para>
/// <b>顺序是契约。</b> 工具数组按声明顺序比较：同名工具换位置在协议上是不同的请求
/// （缓存命中、提示词里的位置都会变），所以这里不能用集合相等。
/// </para>
/// <para>
/// <b>本批没有 <c>foldRequestHeader</c>。</b> 它要遍历整张会话事件联合，而事件词表随 B3.1b 落地。
/// 少写一个只有签名没有消费者的函数，比写一个用 <c>object</c> 装载荷的版本更诚实。
/// </para>
/// </remarks>
public static class SessionRequestHeader
{
    /// <summary>把头规范成唯一表示。</summary>
    /// <param name="header">要规范化的头（不修改）。</param>
    /// <returns>规范形态。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="header"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 两条规则：空的工具列表变成缺席；<c>adapterDefaults</c> 只有在至少一项为真时保留。
    /// 后者对应上游的 <c>reasoningEffort === true || maxTokens === true</c>——
    /// 一个"什么也没物化"的默认值对象不该出现在日志里。
    /// </remarks>
    public static EpochHeader CanonicalHeader(EpochHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        var defaults = header.AdapterDefaults;
        var keepDefaults = defaults is not null && (defaults.ReasoningEffort || defaults.MaxTokens);
        var keepTools = header.Tools is { Count: > 0 };

        return new EpochHeader
        {
            Config = header.Config,
            AdapterDefaults = keepDefaults ? defaults : null,
            Tools = keepTools ? header.Tools : null,
        };
    }

    /// <summary>按字段比较两个**规范**头。</summary>
    /// <param name="left">一个规范头。</param>
    /// <param name="right">另一个规范头。</param>
    /// <returns>配置、适配器默认与工具全部相同则为真。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// 三个可空字段的比法各不相同，每一处都有一次踩过的坑：
    /// </para>
    /// <list type="bullet">
    ///   <item><description>
    ///   <c>config</c> 用 <see cref="LlmCallConfig.Equals(LlmCallConfig?)"/>（自定义实现：
    ///   <c>Temperature</c> 的 NaN 不等于自身，<c>Stop</c> 一侧为 null 就退回引用比较）。
    ///   </description></item>
    ///   <item><description>
    ///   <c>adapterDefaults</c> 逐项比 <c>true</c> 与"缺席"两态。本仓把它压成
    ///   <c>bool?</c>：<c>true</c> 或 <see langword="null"/>，**永远不产生 <c>false</c>**
    ///   ——JS 那个字段的类型就是 <c>true | undefined</c>，多出来的 <c>false</c> 会让
    ///   "默认值对象存在但两项都为假"与"没有默认值对象"比较不相等，而它们在语义上是同一件事。
    ///   </description></item>
    ///   <item><description>
    ///   <c>tools</c> 缺席与空列表等价（规范化之后两者都变成缺席），逐项比且**保序**。
    ///   </description></item>
    /// </list>
    /// </remarks>
    public static bool HeaderEquals(EpochHeader left, EpochHeader right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (!left.Config.Equals(right.Config))
        {
            return false;
        }

        if (MaterializedEffort(left) != MaterializedEffort(right)
            || MaterializedMaxTokens(left) != MaterializedMaxTokens(right))
        {
            return false;
        }

        var leftTools = left.Tools ?? [];
        var rightTools = right.Tools ?? [];
        if (leftTools.Count != rightTools.Count)
        {
            return false;
        }

        for (var index = 0; index < leftTools.Count; index++)
        {
            if (!SameSchema(leftTools[index], rightTools[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>推理强度是否由适配器物化（<c>true</c> 或"没有默认值对象"）。</summary>
    /// <remarks>
    /// <b>返回 <c>bool?</c> 而不是 <see langword="bool"/>：</b>三个状态必须分开——
    /// "没有默认值对象"与"有默认值对象但没物化这一项"在上游是 <c>undefined</c> 与 <c>undefined</c>
    /// （等价），而"物化了"是 <c>true</c>。压成布尔会把前两者合并成 <c>false</c>，
    /// 于是 <c>null</c> 与"两项皆假的默认值对象"被判成不同。
    /// </remarks>
    private static bool? MaterializedEffort(EpochHeader header) =>
        header.AdapterDefaults?.ReasoningEffort == true ? true : null;

    private static bool? MaterializedMaxTokens(EpochHeader header) =>
        header.AdapterDefaults?.MaxTokens == true ? true : null;

    /// <summary>
    /// 两个 schema 是否"同一个"：同一路径装配出来的产物，按内容比较。
    /// </summary>
    /// <remarks>
    /// 判据在 <see cref="ToolSchemas.Same"/>。上游这里是 <c>JSON.stringify</c> 的字节相等，
    /// 它连 <c>parameters</c> 的**键顺序**都比；本仓的 <c>parameters</c> 是
    /// <see cref="IReadOnlyDictionary{TKey,TValue}"/>，丢了插入顺序，只能按内容比（`C108`）。
    /// 与 <c>tool-history</c> 的"是否重新声明"共用同一份实现——两处各写一遍，
    /// 迟早一处改了另一处没改。
    /// </remarks>
    private static bool SameSchema(ToolSchema left, ToolSchema right) => ToolSchemas.Same(left, right);

    /// <summary>把一段日志（或任意前缀）的头事件折叠成最后一个快照生效的头。</summary>
    /// <param name="events">按日志顺序排列的事件。</param>
    /// <param name="from">一个已折叠过的状态，从它继续。</param>
    /// <returns>最新的规范头；还没有任何头事件时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// 这是**纯离线重建**路径；活跃的 <c>Session</c> 用增量方式跟踪同一个折叠。
    /// 两条路径必须给出一致的结论——不一致的症状是"重启后请求头变了"，而日志看起来完好。
    /// </para>
    /// <para>
    /// 非头事件直接跳过；每个 <c>request/header</c> 都过一遍
    /// <see cref="CanonicalHeader"/>，所以"最后一个"总是规范形态。
    /// </para>
    /// </remarks>
    public static EpochHeader? Fold(IReadOnlyList<SessionEvent> events, EpochHeader? from = null)
    {
        ArgumentNullException.ThrowIfNull(events);

        var state = from;
        foreach (var sessionEvent in events)
        {
            if (sessionEvent is RequestHeaderEvent header)
            {
                state = CanonicalHeader(header.Header);
            }
        }

        return state;
    }
}
