namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>代理的生命周期状态（上游 <c>'idle' | 'running'</c>）。</summary>
/// <remarks>
/// <para>
/// <b>只有两态，而且"销毁"不在里面。</b> 上游把这句话写进注释：删除代理是把它从注册表里拿掉，
/// 不是一个可观察的第三种状态。加一个 <c>disposed</c> 看着更完整，实际会让
/// "都销毁了还报 running"这类真 bug 变成合法序列的一部分。
/// </para>
/// <para>
/// <b>本仓用枚举而不是字符串。</b> 这个值只活在进程内（不进日志、不过线），
/// 上游那两个字面量没有任何外部读者；写成枚举让 <c>switch</c> 在加态时立刻红，
/// 与 <c>ArchivedTurnEnd</c> 那类"落盘字面量"理由相反——那些必须逐字节一致，这个不必。
/// </para>
/// </remarks>
public enum AgentStatus
{
    /// <summary>没有驱动器在跑。</summary>
    Idle,

    /// <summary>从唤醒输入进入前步处理开始，直到驱动器排空、收尾、检查点结束。</summary>
    Running,
}

/// <summary>一个代理的创建选项（上游 <c>AgentOptions</c>）。</summary>
/// <remarks>
/// <b>上游这个 interface 是可合并扩展的，本仓把它收成封闭记录。</b> 没有别的包往
/// <c>AgentOptions</c> 里加字段的真实需求：人格属于系统提示词分区，工具属于作用域注册。
/// 真需要扩展时是一层子类，不是"再声明一次"（同 <c>C242</c> 的形状）。
/// </remarks>
public sealed record AgentOptions
{
    /// <summary>provider 路由（调用时必须已有注册的适配器）。</summary>
    public string? Provider { get; init; }

    /// <summary>由所选 provider 适配器解释的模型 id。</summary>
    public string? Model { get; init; }

    /// <summary>适配器拥有的推理强度。</summary>
    public ReasoningEffortId? ReasoningEffort { get; init; }

    /// <summary>每次对话模型请求的输出 token 上限。</summary>
    public int? MaxTokens { get; init; }

    /// <summary>
    /// 委派深度：顶层代理为 0，子代理为父深度 ＋ 1（上游 <c>dsh-subagent</c>
    /// 用 <c>declare module</c> 往 <c>AgentOptions</c> 上补的那一格）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这个字段不属于 agent-loop 自己的语义，而是 subagent 包扩展出来的。</b>
    /// 上游的写法是声明合并（<c>declare module '@deepseek-ai/dsh-agent'</c>），
    /// 好处是 <c>dsh-agent</c> 不必认识「子代理」这个概念；C# 没有声明合并，
    /// 按 `C250` 的处置并进同一个 record。
    /// </remarks>
    public int? SubagentDepth { get; init; }
}

/// <summary>取消一个活跃代理时调用方给的选项（上游 <c>CancelOptions</c>）。</summary>
/// <remarks>
/// <b><see cref="KeepInbox"/> 是"停止键"与"归档"之间唯一的差别。</b> 用户按停止键要保留排队输入
/// （<c>keepInbox: true</c>）；会话被归档时排队的输入随会话一起丢掉，而且那一次丢弃要
/// 落一条 <c>canceled</c> 的 inbox 拼接——两种取消的**日志形状不同**，不是同一个动作换个参数。
/// </remarks>
public sealed record CancelOptions
{
    /// <summary>保留排队与插话的输入，而不是丢弃它们。</summary>
    /// <remarks>
    /// 活跃的那一回合照样被打断，但没开始的活留到以后的回合，也不会落那条 <c>canceled</c> 拼接。
    /// </remarks>
    public bool KeepInbox { get; init; }
}

/// <summary>这一步要不要进，进去的时候带哪些消息（上游 <c>PreStepDecision</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两态：拒绝，或进入。</b> "拒绝"没有消息——被拒的那一批既不会补发也不会变成
/// <c>user/message</c>，它就在这里结束。
/// </para>
/// <para>
/// <b><see cref="EnterPreStep.StartsRequestSeries"/> 是三态，不是布尔。</b> 上游是
/// <c>startsRequestSeries?: true</c>：缺席表示"跟在当前这一串后面"，<see langword="true"/>
/// 表示"在这批之前另起一串"。写成 <see langword="false"/> 表示"跟在后面"会把两件事压成一件，
/// 与 <c>C234</c> 的 <c>out</c> 布尔同族。本仓用可空布尔，<see langword="null"/> 即缺席。
/// </para>
/// </remarks>
public abstract record PreStepDecision
{
    /// <summary>拒绝这一步。</summary>
    public static readonly RejectPreStep Reject = new();
}

/// <summary>拒绝这一步：这批消息到此为止。</summary>
public sealed record RejectPreStep : PreStepDecision;

/// <summary>进入这一步，并给出真正要送进模型的消息。</summary>
/// <param name="Messages">进入这一步的消息。</param>
public sealed record EnterPreStep(IReadOnlyList<UserMessage> Messages) : PreStepDecision
{
    /// <summary>在这一步自己的消息之前另起一串模型消息。</summary>
    /// <remarks><see langword="null"/> 表示上游那个键缺席：继续当前这一串。</remarks>
    public bool? StartsRequestSeries { get; init; }
}

/// <summary>活着的代理（上游 <c>Agent</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游这个 interface 分两半声明：<c>types.ts</c> 只有 <c>id</c>，<c>agent-loop</c> 用
/// <c>declare module</c> 补上其余七个成员。</b> 那个拆法的用处是让"只知道 id"的消费者
/// （会话事件表、typert 查找）不必拖上运行时。本仓没有声明合并，合成一个接口（`C250`）——
/// 代价是"只想读 id"的消费者也得看见 <c>Cancel</c>；收益是**这个类型只有一个真源**，
/// 而拆成两个接口之后，任何一处写错边都会长出一个"能编译但永远拿不到实现"的假成员。
/// </para>
/// <para>
/// <b>属性全只读，行为全走方法。</b> 上游的注释把每个成员的"什么时候不许调"写得很细，
/// 这里照抄那些约束而不是把它们降级成注释：一个 <see cref="IAgent"/> 的
/// <see cref="Session"/> 是它的**耐久真源**，<see cref="Status"/> 是
/// <c>agent/status</c> 的镜像，两者都不该由外部写。
/// </para>
/// </remarks>
public interface IAgent : IPromptSubject
{
    /// <summary>会话支撑的代理身份（与 <see cref="Session"/> 的 id 同一个值）。</summary>
    SessionId Id { get; }

    /// <summary>这个代理的请求用的 provider 路由与模型。</summary>
    AgentOptions Options { get; }

    // `Session` 不在这里再声明一遍：它来自 IPromptSubject（`C292`），而"这个代理驱动的活会话；
    // 它的日志是耐久真源"这条契约写在那个接口上。重复声明会让 C# 报 CS0108（隐藏继承成员），
    // 而加 `new` 更糟——它会把同一件事变成两个槽位，实现方得同时满足两个签名。

    /// <summary>代理侧对耐久待处理输入的访问。</summary>
    IInbox Inbox { get; }

    /// <summary>当前生命周期状态，与每次 <c>agent/status</c> 迁移同步。</summary>
    AgentStatus Status { get; }

    /// <summary>代理级上下文：贡献是代理本地的，销毁时回收，销毁后拒绝再注册。</summary>
    Context Ctx { get; }

    /// <summary>清空排队输入（除非 <see cref="CancelOptions.KeepInbox"/>）并打断活跃的回合或回合间任务。</summary>
    /// <param name="cause">稳定下来的调用方意图，随活跃操作的信号一起走。</param>
    /// <param name="options">取消选项；<see cref="CancelOptions.KeepInbox"/> 保留待处理输入。</param>
    /// <remarks>
    /// <b>先到的原因赢。</b> 同一段活跃期间第二次取消不改变日志里那个原因。
    /// 没有活跃动作时这次调用是空操作，而且**不会武装**以后的工作——"停下来"不等于
    /// "下一个进来的东西立刻死"。
    /// </remarks>
    void Cancel(AgentCancelCause cause, CancelOptions? options = null);

    /// <summary>等到整个代理的活动静默下来。</summary>
    /// <returns>既没有活跃驱动器也没有维护任务时完成。</returns>
    /// <remarks>
    /// 它跟着"被观察的那个驱动器退休之前启动的替代工作"走，但**不标识任何一条消息的结算**。
    /// 想等某一条消息有结果的人不能拿它当判据。
    /// </remarks>
    Task WhenIdleAsync();

    /// <summary>从真正的空闲相位跑一次非回合维护任务。</summary>
    /// <typeparam name="T">任务结果。</typeparam>
    /// <param name="task">操作；它的完成或失败被原样保留，信号由 <see cref="Cancel"/> 打断。</param>
    /// <returns>任务的结果。</returns>
    /// <remarks>
    /// <b>认领这个相位之后同步开始</b>；之后进来的唤醒输入留在队列里等它结算，
    /// 而公开状态仍是 <see cref="AgentStatus.Idle"/>。
    /// </remarks>
    Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task);

    /// <summary>把一条带身份的消息送去某条队列边界，并可选地唤醒驱动器。</summary>
    /// <param name="message">内容与它的来源。</param>
    /// <param name="target">偏好的队列边界。</param>
    /// <param name="wakeup">这次投递能不能唤醒驱动器。</param>
    void Send(UserMessage message, InboxTarget target, bool wakeup);

    /// <summary>排一个普通的后续回合并唤醒驱动器。</summary>
    /// <param name="message">提示词内容与它的来源。</param>
    void Followup(UserMessage message);

    /// <summary>投一条插话，交给最近的步边界。</summary>
    /// <param name="message">插话内容与它的来源。</param>
    void Steer(UserMessage message);

    /// <summary>把一条面向模型的上下文排进下一次前步，但**不**唤醒驱动器。</summary>
    /// <param name="message">注入内容与它的来源。</param>
    void Inject(UserMessage message);
}
