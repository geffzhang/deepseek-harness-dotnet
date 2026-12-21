namespace Dsh.Acp;

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;

/// <summary>
/// §1081：桥交给 <see cref="AcpSession"/> 的生命周期接缝——上游 <c>AcpSession</c> 构造时拿到的
/// <c>ctx</c>／<c>notify</c> 与自持输出尾的等价物。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>AcpSession.prompt/cancel/close/onSessionEvent/onInboxClaimed/onAgentError/onAgentStatus</c>
/// 直接读 <c>this.ctx</c> 与自身字段；本仓的 prompt 执行器、准入服务、persona、图片能力位、
/// 取消完成表与收口注册表都是桥装配时才知道的宿主接缝，因此收成这一份显式记录。
/// 薄入口（无 agent 工厂的 handler 层装配）与已登记会话模块共用同一份接缝，
/// 两条路走同一份 prompt 编排（<see cref="AcpSession.RunPromptAsync"/>），不各写一套。
/// </para>
/// <para>
/// 登记过的会话在 <c>session/new</c>／<c>session/resume</c> 时把这份接缝绑进会话模块
/// （<see cref="AcpSession.BindLifecycle"/>），此后该会话的 prompt、取消、关闭编排与
/// 四个事件回调都走会话方法；未绑定的薄入口仍由桥直接走旧接缝。
/// </para>
/// </remarks>
public sealed class AcpSessionLifecycle
{
    private readonly ConcurrentDictionary<string, int> _turnCounters = new(StringComparer.Ordinal);

    /// <summary>桥级 prompt 取消源（同时承担同会话 single-flight 门）。</summary>
    public required AcpPromptCancellation Cancellations { get; init; }

    /// <summary>在途 prompt 的 agent 错误归属表。</summary>
    public required AcpPromptErrorRegistry PromptErrors { get; init; }

    /// <summary>取消完成归属表（取消要等代理真 idle 才结算）。</summary>
    public required AcpCancelCompletionRegistry CancelCompletions { get; init; }

    /// <summary>在途 prompt 的 claim→turn 归属表。</summary>
    public required AcpClaimedTurnRegistry ClaimedTurns { get; init; }

    /// <summary>
    /// §1104：在途 prompt 的待钉住选择表（上游 <c>pendingSelections</c>）。
    /// 准入期存快照、claim 时取出钉到代理真回合、close 时清空。
    /// </summary>
    public required AcpPendingSelectionRegistry PendingSelections { get; init; }

    /// <summary>assistant 输出投递失败归属表。</summary>
    public required AcpOutputFailureRegistry OutputFailures { get; init; }

    /// <summary>宿主提供的 prompt 执行器；缺席时 <c>session/prompt</c> fail loud。</summary>
    public AcpPromptExecutor? PromptExecutor { get; init; }

    /// <summary>图片准入的宿主服务；缺席时走零服务准入。</summary>
    public AcpAdmissionServices? AdmissionServices { get; init; }

    /// <summary>initialize 广告的图片输入能力位。</summary>
    public bool ImagePromptEnabled { get; init; }

    /// <summary>acp-app 的 persona 模板渲染器；没有路由时不产出块。</summary>
    public Func<ModelSelection, string?>? PersonaRenderer { get; init; }

    /// <summary>prompt 响应之外的 <c>session/update</c> 帧出口（助手文本与用量）。</summary>
    public Action<string, JsonObject>? SessionUpdateSink { get; init; }

    /// <summary>cancel 瞬间代理是否已 idle（上游 <c>cancelStartedIdle</c>）。</summary>
    public Func<string, bool>? AgentIdle { get; init; }

    /// <summary>
    /// §1103：按会话 id 取回当前登记的代理（上游 <c>ctx.agents.get(this.agent.id)</c>）。
    /// 返回 <see langword="null"/> 或不同引用时 prompt 拒绝入队；缺席时薄入口跳过这道门。
    /// </summary>
    public Func<string, IAgent?>? AgentOf { get; init; }

    /// <summary>
    /// §1101：close 活动排空阶段等待代理回到 idle（上游 <c>close</c> 的 <c>this.agent.whenIdle()</c>）；
    /// 缺席时跳过（薄入口无代理可观察）。
    /// </summary>
    public Func<string, Task>? AgentWhenIdle { get; init; }

    /// <summary>
    /// §1101：close 子代理排空阶段（上游 <c>subagents?.drainDescendants([this.agent])</c>）；
    /// 缺席时跳过（未装 subagents 服务）。
    /// </summary>
    public Func<string, Task>? CloseSubagentDrainer { get; init; }

    /// <summary>结算前 join 子代理并排空输出尾的接缝；缺席时跳过。</summary>
    public Func<string, Task>? SettleDrainer { get; init; }

    /// <summary>按会话取路由控制器（未绑定控制器时的薄入口回退）。</summary>
    public Func<string, AcpModelControl?>? ModelControlFactory { get; init; }

    /// <summary>无活跃 prompt 时取消会话自主工作的宿主接缝。</summary>
    public Action<string>? CancelAutonomousWork { get; init; }

    /// <summary>close 在释放代理句柄前的耐久屏障（上游 <c>ctx.sessions.flush</c>）。</summary>
    public Func<string, Task>? CloseFlusher { get; init; }

    /// <summary>桥的逐会话 close 协调器（并发合并 + 注册表收口）；缺席时直接跑 flush。</summary>
    public AcpCloseCoordinator? Closings { get; init; }

    /// <summary>该会话是否仍在桥注册表里（close 收尾据此释放取消槽）。</summary>
    public Func<string, bool>? IsRegistered { get; init; }

    /// <summary>close 起点保存最后一次模型选择快照，供 resume 恢复。</summary>
    public Action<string>? SaveSelection { get; init; }

    /// <summary>close 释放句柄后把会话模块移出桥持有的会话表。</summary>
    public Action<string>? ReleaseOwned { get; init; }

    /// <summary>桥的串行输出尾（会话未经 <c>BindModelControl</c> 绑定输出尾时的来源）。</summary>
    public AcpOutputTail? OutputTail { get; init; }

    /// <summary>
    /// 为某会话取下一回合号：上游回合号由 Agent 在 claim 时分配，本仓准入期先按会话
    /// 自增钉住（与桥此前 handler 局部计数器同一行为；同一会话内严格递增）。
    /// </summary>
    public int NextTurn(string sessionId) =>
        _turnCounters.AddOrUpdate(sessionId, 1, (_, previous) => previous + 1);
}
