namespace Dsh.Session;

/// <summary>判断一个会话在被归档之前"还有什么在跑"的那一组词汇（上游 <c>@deepseek-ai/dsh-workspace</c> 的 <c>SessionActivity</c>）。</summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这些类型住在 <c>Dsh.Session</c>，而上游把它们放在 <c>packages/workspace/workspace</c>。</b>
/// 本仓还没有 <c>Dsh.Workspace</c> 那个工程；而这两个事件名的两端（发布方是 Workspace 注册表、
/// 订阅方是代理注册表）都必须在**同一层或更高层**认识它们。放进 <c>Dsh.AgentLoop</c>（L5）
/// 会让将来那个注册表反向依赖 L5，与 <c>C236</c> 里 <c>InboxTarget</c> 的取舍同因不同果：
/// 那一次是**落盘**逼着类型下到 L4，这一次是**依赖方向**逼的（`C254`）。
/// </para>
/// <para>
/// <b><c>Kind</c> 是开放字符串，不是封闭枚举——这与 <c>InboxTarget</c> 相反，理由也相反。</b>
/// 上游的 <c>SessionActivityKindMap</c> 是**每个程序各自合并**的空接口：基包一个族都不声明，
/// 提供方各自把 <c>turn</c> / <c>job</c> / <c>subagent</c> / <c>schedule</c> 并进来，
/// 于是"一个渲染器认识的族"恰好等于"它这份程序里合并过的那几个"。C# 没有跨程序集的声明合并
/// （<c>C110</c>），做成封闭结构体就只能装本仓今天有的 <c>turn</c>，将来 <c>job</c> 一进来
/// 要么改结构体要么绕开它——两种都比开放字符串差。
/// </para>
/// <para>
/// <b>它不进日志，所以没有线格式契约。</b> 这一组值只活在进程内的一次瀑布答复里
/// （归档准入的返回值），不写会话日志、不过线。<c>InboxTarget.Value</c> 之所以要逐字节钉住，
/// 是因为它会原样落进 <c>agent/inbox/spliced</c>；这里没有那个约束，所以不抄那一套。
/// </para>
/// </remarks>
public sealed record SessionActivity
{
    /// <summary>活动族。<see cref="SessionActivityKinds.Turn"/> 是代理注册表报的那一族。</summary>
    public required string Kind { get; init; }

    /// <summary>这一族里活跃的条目；没有逐条身份的那一族（<c>turn</c>）缺席。</summary>
    /// <remarks>
    /// <b>缺席与空表是两件事。</b> <see langword="null"/> 表示"这一族不列条目"，
    /// 空列表表示"列条目，但现在一个都没有"——后者本身就不该被报成一条活动。
    /// </remarks>
    public IReadOnlyList<SessionActivityItem>? Items { get; init; }
}

/// <summary>一个有逐条身份的活动族里的一条（上游 <c>SessionActivityItem</c>）。</summary>
/// <param name="Id">族内身份：会话 id、任务 id 或排期 id。</param>
public sealed record SessionActivityItem(string Id)
{
    /// <summary>给人看的标签；这一族带标签时才有（任务、子代理）。</summary>
    public string? Label { get; init; }
}

/// <summary>一次归档请求是关于哪个会话的（上游 <c>SessionActivityRequest</c>）。</summary>
/// <param name="SessionId">马上要写进归档集的那个会话。</param>
public sealed record SessionActivityRequest(SessionId SessionId);

/// <summary>本仓今天真的会报的活动族。</summary>
/// <remarks>
/// <b>只写有提供方的那一个。</b> 上游的基包一个都不声明；本仓把 <c>turn</c> 写成常量是因为
/// 代理注册表这一片就报它。<c>job</c> 在 §478 落了提供方、<c>subagent</c> 在 §1204 落了提供方；
/// <c>schedule</c> 仍不写——给还没有提供方、也没有订阅方的事件值留一个"已经接好了"的假象，
/// 与留一个空常量不是一件事。
/// </remarks>
public static class SessionActivityKinds
{
    /// <summary>会话自己的代理在跑一个回合（含等审批、等回答）。</summary>
    public const string Turn = "turn";

    /// <summary>
    /// 会话拥有的后台作业还没结算（§478 加）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这一族与 <see cref="Turn"/> 不同型：它**逐条有身份**。</b> <c>turn</c> 只答"有没有"，
    /// 所以 <see cref="SessionActivity.Items"/> 缺席；<c>job</c> 要答"是哪几个"——
    /// 归档确认对话框要把作业标签列给用户看，于是每条带 <c>Id</c> 与 <c>Label</c>。
    /// </para>
    /// <para>
    /// <b>现在才加它是刻意的。</b> 本类原先的注释写明「不先写 <c>job</c>，避免给没有提供方的事件值
    /// 留假象」；§478 落的归档准入正是它的提供方（`JobRegistry` 一旦存在就会装这两条监听器），
    /// 于是这个常量到这一刻才有真实含义。
    /// </para>
    /// </remarks>
    public const string Job = "job";

    /// <summary>
    /// 会话的子代理后代还在跑（§1204 加，上游 <c>@deepseek-ai/dsh-subagent</c> 的提供方声明）。
    /// </summary>
    /// <remarks>
    /// <b>与 <see cref="Job"/> 同型：逐条有身份。</b> 归档确认要把还在跑的子代理连同
    /// 它们的耐久创建标签列给用户看；fork 不算（它是独立会话，自己的 <see cref="Turn"/>
    /// 由代理注册表那一族报）。这一族到 §1204 落 <c>installSubagentArchiveAdmission</c>
    /// 的等价提供方时才有真实含义。
    /// </remarks>
    public const string Subagent = "subagent";
}

/// <summary>Workspace 注册表与各提供方之间的两条事件名。</summary>
/// <remarks>
/// <para>
/// <b>两条的模式不同，而模式写在这里没有用——它由分发点决定。</b> <c>session-activity</c> 是
/// 瀑布（每个提供方把自己的条目<b>前置</b>到 <c>next()</c> 的结果之前），<c>session-stop</c> 是
/// 并行（每个提供方只管停自己那一族，谁也不等谁）。本仓的监听器注册不分模式，
/// 所以这两句话只能落在注释与判据里。
/// </para>
/// <para>
/// <b>名字里的 <c>workspace/</c> 前缀是契约的一部分。</b> 它们会原样出现在配置与诊断里，
/// 而 Workspace 那一片开工时要用同一批字符串接上去。
/// </para>
/// </remarks>
public static class WorkspaceEventNames
{
    /// <summary>归档之前问"这个会话还有什么在跑"（瀑布，提供方前置自己的条目）。</summary>
    public const string SessionActivity = "workspace/session-activity";

    /// <summary>调用方选了"连活一起停"，请各提供方停掉自己那一族（并行，不等结算）。</summary>
    public const string SessionStop = "workspace/session-stop";
}
