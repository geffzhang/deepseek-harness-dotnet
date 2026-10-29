namespace Dsh.Session.Projection;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Schema;

/// <summary>一个投影单元的客户端视图（上游 <c>ProjectionDefinition['wire']</c>）。</summary>
/// <param name="ViewSchema">离开宿主前对视图做的校验。</param>
/// <param name="View">状态 → 视图值。</param>
/// <remarks>
/// <b><see cref="View"/> 必须复用引用，否则每次内部状态变化都会发一次通知。</b>
/// 上游把这条写在契约注释里：活驱动保留最近两份**原始**视图结果并按 <c>Object.is</c> 比较，
/// 对象型视图只有复用引用才能把"只影响宿主内部字段"的变化压掉。这条判据由
/// <c>PublishesTheFirstObservedViewAndSuppressesLaterSameReferenceViews</c> 钉住。
/// </remarks>
public sealed record ProjectionWire(IConfigSchema ViewSchema, Func<JsonNode?, JsonNode?> View);

/// <summary>
/// 一个域的"状态驱动计算单元"：纯同步折叠 ＋ 声明，外加一个可选的客户端视图
/// （上游 <c>ProjectionDefinition</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>所有函数必须同步。</b> 上游理由照抄：异步单元会撕裂载体的"一致切口"——
/// 快照要求每个值与 <c>asOfSeq</c> 反映同一个日志位置，而一个 await 就把这件事交给调度器了。
/// C# 侧用签名直接排除异步（返回 <see cref="JsonNode"/> 而不是 <see cref="Task{TResult}"/>），
/// 与 `C039` 用类型签名排除异步配置校验是同一条纪律。
/// </para>
/// <para>
/// <b>状态必须是 JSON 纯值，本仓把它收窄成 <see cref="JsonNode"/>。</b> 上游类型是 <c>unknown</c>，
/// 契约上要求"plain JSON"（持久化缓存的前提）。C# 没有"任意纯值"这个类型，于是收窄成
/// <see cref="JsonNode"/>：它天生就是 JSON 纯值，<see cref="JsonNode.DeepClone"/>
/// 是准确的 <c>structuredClone</c> 等价物，而且不碰反射（AOT 安全）。差别的代价写在 `C233`：
/// 单元作者写的是 JSON 树而不是 POCO。
/// </para>
/// <para>
/// <b>不感兴趣的事件必须返回同一个引用</b>（<c>ReferenceEquals</c> 为真）。上游原文：
/// "an unchanged reference produces zero downstream work"。视图计算、通知、
/// 甚至 checkpoint 的脏标记都挂在这一条上。
/// </para>
/// </remarks>
public abstract class ProjectionUnit
{
    /// <summary>这个单元占用的键。</summary>
    public abstract string Key { get; }

    /// <summary>持久化状态在喂进折叠之前要过的校验。</summary>
    public abstract IConfigSchema StateSchema { get; }

    /// <summary>持久化缓存的失效版本；非负整数。</summary>
    /// <remarks>
    /// 序列化字段或折叠语义一变就要加一，否则持久化的 <c>(sessionId, key, ver, seq, val)</c>
    /// 行会被当成可用的起点、把一个旧语义的状态接着往下折叠。
    /// </remarks>
    public abstract int StateVersion { get; }

    /// <summary>客户端视图；纯宿主单元返回 <see langword="null"/>。</summary>
    public virtual ProjectionWire? Wire => null;

    /// <summary>空日志（及会话不可变元数据）对应的初始状态。</summary>
    /// <param name="header">被投影会话的不可变元数据。</param>
    /// <param name="inheritedEventCount">fork 继承前缀的精确长度。</param>
    /// <returns>初始状态。</returns>
    public abstract JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount);

    /// <summary>纯转移：旧状态 ＋ 一条已提交事件 → 新状态。</summary>
    /// <param name="state">覆盖了此前所有事件的状态。</param>
    /// <param name="sessionEvent">下一条已提交事件。</param>
    /// <returns>新状态；不关心这条事件时返回 <paramref name="state"/> 本身。</returns>
    public abstract JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent);
}

/// <summary>
/// 一次一致读里每个已注册客户端单元的值（上游 <c>ProjectionSnapshot</c>）。
/// </summary>
/// <param name="AsOfSeq">这些值反映到的最后一个事件序号；空日志是 <c>-1</c>。</param>
/// <param name="Values">按注册键排列的当前整值；纯宿主单元不出现。</param>
/// <remarks>
/// <b><c>asOfSeq</c> 是共享水位，不是一个装饰。</b> 它让"这一帧里的所有值来自同一个日志位置"
/// 成为可判的事实——否则一个值来自 12、另一个来自 15，画面上就会出现"消息已经出现但它的
/// 附件还没出现"这种撕裂。空日志用 <c>-1</c> 而不是 <c>0</c>：<c>0</c> 是第一条事件的序号。
/// </remarks>
public sealed record ProjectionSnapshot(long AsOfSeq, IReadOnlyDictionary<string, JsonNode?> Values);

/// <summary>一个单元的检查点行（上游 <c>ProjectionCheckpointRow</c>）。</summary>
/// <param name="Ver">折叠它的单元 <see cref="ProjectionUnit.StateVersion"/>。</param>
/// <param name="Seq">已折进 <paramref name="Value"/> 的最后一条事件序号；空日志是 <c>-1</c>。</param>
/// <param name="Value">单元内部状态（JSON 纯值）。</param>
/// <remarks>
/// 这是一行，不是权威事实：「永远只是一个折叠捷径」。版本不符、或它声称的事件数超过日志末端时，
/// 还原路径必须丢掉它并从头折——这条纪律由 B3.1j 的 <c>restore</c> 判。
/// </remarks>
public sealed record ProjectionCheckpointRow(int Ver, long Seq, JsonNode? Value);

/// <summary>一个会话的持久化投影缓存值：键 → 行。</summary>
/// <param name="Rows">按投影键排列的行。</param>
public sealed record ProjectionCheckpoint(IReadOnlyDictionary<string, ProjectionCheckpointRow> Rows)
{
    /// <summary>空检查点。</summary>
    public static ProjectionCheckpoint Empty { get; } =
        new(new Dictionary<string, ProjectionCheckpointRow>(StringComparer.Ordinal));

    /// <summary>取一行；没有这一键时返回 <see langword="null"/>。</summary>
    /// <param name="key">投影键。</param>
    /// <returns>行。</returns>
    public ProjectionCheckpointRow? Row(string key) =>
        Rows.TryGetValue(key, out var row) ? row : null;
}

/// <summary>一次冷读的结果：某个切点上的快照，加上可以写回磁盘的刷新后检查点。</summary>
/// <param name="Snapshot">按 <paramref name="Checkpoint"/> 折出来的那个切点上的视图。</param>
/// <param name="Checkpoint">每个已注册键在同一个切点上的新行（就地可写回）。</param>
/// <remarks>
/// <para>
/// <b>两半必须来自同一次折叠。</b> 分开算会让"写回的行"与"这一帧的值"差一个水位，
/// 下次还原就从那个偏了一格的水位接着折——于是某个键永远少一条事件，而所有单点用例全绿。
/// </para>
/// <para>
/// 上游这里返回匿名对象字面量；本仓给它一个名字，是为了让调用方拿不到"只有一半"的东西。
/// </para>
/// </remarks>
public sealed record ProjectionRestoreResult(ProjectionSnapshot Snapshot, ProjectionCheckpoint Checkpoint);

/// <summary>变化通知的监听器（上游 <c>ProjectionChangeListener</c>）。</summary>
/// <param name="Session">值变了的会话。</param>
/// <param name="Key">变了的投影键。</param>
/// <param name="Value">已过 <c>viewSchema</c> 校验的视图值。</param>
/// <param name="Seq">发出通知时该单元的水位（即造成变化的那条事件的序号）。</param>
public delegate void ProjectionChangeListener(Session Session, string Key, JsonNode? Value, SessionSeq Seq);

/// <summary>本仓对 <c>Object.is</c> 的等价物。</summary>
/// <remarks>
/// <para>
/// <b>JS 的 <c>Object.is</c> 不是"引用相等"，也不是 <c>==</c>。</b> 它的规则是：
/// 对象比引用、数字比值（且 <c>NaN</c> 等于自己、<c>+0</c> 不等于 <c>-0</c>）、
/// 字符串/布尔比值。本仓的状态被收窄成 <see cref="JsonNode"/>，于是三种情形要分开判：
/// </para>
/// <list type="number">
/// <item><description>同一个引用 ⇒ 相等（覆盖"对象"那一档，也是"不关心这条事件"的判据）。</description></item>
/// <item><description>两个都在 <see cref="JsonValueKind.Number"/> 且同为数字 ⇒ <b>比值</b>。
/// 这是 JS 数字那一档：<c>Object.is(2, 2)</c> 为真，而两个装箱的 <c>JsonValue(2)</c>
/// 是两个对象。⚠️ 只有这一档按值比——把对象也按值比会推翻上游整整一族"复用引用"的判据。</description></item>
/// <item><description>其余 ⇒ 不等。</description></item>
/// </list>
/// <para>
/// <b>为什么数字要单独一档。</b> 上游 <c>countUnit</c> 这类单元的状态就是数字，
/// <c>apply</c> 返回 <c>state + 1</c>。若按引用比，"同一个数"永远判成变化，
/// 视图缓冲区的轮转就会多出一格——4 状态恒等矩阵那条用例会红在 960 个场景里的某几个上，
/// 而单条玩具用例看不出来。
/// </para>
/// </remarks>
public static class ProjectionIdentity
{
    /// <summary>两份视图/状态是否"同一"。</summary>
    /// <param name="left">左值。</param>
    /// <param name="right">右值。</param>
    /// <returns>按 <c>Object.is</c> 语义是否相同。</returns>
    public static bool Same(JsonNode? left, JsonNode? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (left.GetValueKind() != JsonValueKind.Number || right.GetValueKind() != JsonValueKind.Number)
        {
            return false;
        }

        return SameNumber(Number(left), Number(right));
    }

    private static double Number(JsonNode node)
    {
        if (node is not JsonValue value)
        {
            return double.NaN;
        }

        if (value.TryGetValue<double>(out var real))
        {
            return real;
        }

        if (value.TryGetValue<long>(out var integer))
        {
            return integer;
        }

        if (value.TryGetValue<decimal>(out var exact))
        {
            return (double)exact;
        }

        // `JsonNode.Parse("3")` 造出来的数字是 `JsonElement` 背书的，前三种都读不出来。
        // 少了这一支，`Parse` 来的数字一律退化成本函数返回的 NaN —— 于是"两个不同的整数"
        // 被判成相等（NaN 等于 NaN），**静默少一条通知**。`C233` 记的就是这一格。
        if (value.TryGetValue<JsonElement>(out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetDouble(out var parsed))
        {
            return parsed;
        }

        return double.NaN;
    }

    private static bool SameNumber(double left, double right)
    {
        if (double.IsNaN(left) || double.IsNaN(right))
        {
            return double.IsNaN(left) && double.IsNaN(right);
        }

        if (left == 0d && right == 0d)
        {
            return double.IsNegative(left) == double.IsNegative(right);
        }

        return left.Equals(right);
    }
}
