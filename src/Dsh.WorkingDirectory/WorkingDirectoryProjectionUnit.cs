namespace Dsh.WorkingDirectory;

using System.Text.Json.Nodes;

using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>workingDirectory</c> 投影单元：把会话日志里最后一条
/// <c>working-directory/change</c> 折成"当前记录目录"
/// （上游 <c>index.ts:82-89</c> 的 <c>ctx.sessionProjections.register</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b><c>init</c> 读的是会话头的 <c>cwd</c>，不是部署默认值。</b> 上游原文
/// <c>init: header =&gt; header.cwd ?? null</c>：一份没有原始项目目录的会话，
/// 它的投影状态是 <see langword="null"/>，而 <c>get(session)</c> 才把部署默认叠上去
/// （<c>index.ts:122-124</c>）。两件事分开，才能表达"会话头没写"、"头写了但还没变更"
/// 与"部署默认恰好等于记录值"这三种不同情况。
/// </para>
/// <para>
/// <b>只有强类型事件臂改变状态。</b> §403 之前 <c>working-directory/change</c> 只由
/// <c>UnknownSessionEvent</c> 兜底，折叠只能靠字符串比对事件名；现在 <c>Apply</c> 直接判
/// <see cref="WorkingDirectoryChangeEvent"/>，载荷由类型保证是字符串。
/// </para>
/// <para>
/// <b>不关心的事件必须返回同一个引用。</b> 这是 <see cref="ProjectionUnit"/> 的契约：
/// 视图计算、变更通知与检查点脏标记都挂在引用相等上。多造一份 <c>JsonValue</c> 会让每个
/// 无关事件都凭空发出一条 <c>workingDirectory</c> 变更通知 —— 判据
/// <c>OnlyACommittedDirectoryChangeMovesTheWireView</c> 钉住这一格。
/// </para>
/// <para>
/// <b><c>wire.view</c> 是恒等函数。</b> 上游 <c>view: state =&gt; state</c>：这个域没有
/// "宿主内部字段"可剥，状态本身就是给客户端看的值；恒等函数同时保证同一个引用直接过
/// <c>viewSchema</c>，不会每次快照都造新节点。
/// </para>
/// </remarks>
public sealed class WorkingDirectoryProjectionUnit : ProjectionUnit
{
    /// <summary>投影键（上游 <c>key: 'workingDirectory'</c>）。</summary>
    public const string ProjectionKey = "workingDirectory";

    /// <summary>单元是无状态的纯折叠，只需要一份；注册表按引用计数共享它。</summary>
    public static WorkingDirectoryProjectionUnit Instance { get; } = new();

    private WorkingDirectoryProjectionUnit()
    {
    }

    /// <inheritdoc />
    public override string Key => ProjectionKey;

    /// <inheritdoc />
    public override IConfigSchema StateSchema => WorkingDirectoryStateSchema.Instance;

    /// <summary>持久化状态的失效版本（上游 <c>stateVersion: 1</c>）。</summary>
    public override int StateVersion => 1;

    /// <inheritdoc />
    public override ProjectionWire Wire { get; } =
        new(WorkingDirectoryStateSchema.Instance, static state => state);

    /// <summary>空日志：会话头记着的原始项目目录；没有就是 <see langword="null"/>。</summary>
    /// <param name="header">被投影会话的不可变元数据。</param>
    /// <param name="inheritedEventCount">fork 继承前缀的长度（本单元不看它）。</param>
    /// <returns>初始状态。</returns>
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        header.Cwd is null ? null : JsonValue.Create(header.Cwd);

    /// <summary>折叠一条事件：最后一条耐久变更赢；别的事件原样返回状态引用。</summary>
    /// <param name="state">此前所有事件的折叠结果。</param>
    /// <param name="sessionEvent">下一条已提交事件。</param>
    /// <returns>新状态；不关心这条事件时返回 <paramref name="state"/> 本身。</returns>
    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) =>
        sessionEvent is WorkingDirectoryChangeEvent changed
            ? JsonValue.Create(changed.Cwd)
            : state;
}
