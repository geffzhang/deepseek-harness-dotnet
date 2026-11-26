namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;

/// <summary>代理作主体的事件名（上游 <c>Events</c> 里那几条的生命周期与钩子）。</summary>
/// <remarks>
/// <para>
/// <b>这里只写真的会发的那几条。</b> 上游一共十一条代理主体事件；本仓现在落地七条：
/// 注册表发的 <c>agent/created</c>／<c>agent/disposed</c>，驱动器发的 <c>agent/status</c>、
/// <c>agent/turn-stopping</c>、<c>agent/pre-step</c>、<c>agent/request</c>，
/// 以及 §231 的 <c>agent/assistant-stream</c>。把剩下四条也写成常量，等于给不存在监听器
/// 的事件名留一个"已经接好了"的假象。
/// </para>
/// <para>
/// <c>agent/inbox/*</c> 那三条不在这里：它们在 <see cref="AgentInboxEvents"/>，走的是
/// <see cref="IAgentEventDispatch"/> 那条**还没有主体**的窄缝（`C239`）。
/// ⚠️ 【§381 时效标注】上句按 §337 留作历史：§381 起 <c>AgentEventDispatch</c> 已经把
/// 主体盖进强类型载荷（<c>C250</c> 的纪律）。这三条**仍然不走** <c>AgentEvents</c>：
/// <c>C251</c> 明确让它们继续用 <c>EmitContained</c> 的 <c>failed</c> ＋ 全量异常，
/// 而且这一路不做 carrier 过滤 —— 两格余账仍在 <c>C239</c>。
/// ⚠️ 【§382 时效标注】上一句按 §337 留作历史：§382 起这一路**已经**按
/// <c>AgentEvents.Carrier(agent)</c> 过滤（仍走 <c>EmitContained</c>，只是分发上下文换成
/// <c>ctx.Filtered(carrier.Admits)</c>）。<c>C239</c> 只剩 <c>threw</c>／<c>rejected</c> 一格，
/// 那一格才需要用户授权推翻 <c>C251</c> 的文案取舍。
/// </para>
/// </remarks>
public static class AgentEventNames
{
    /// <summary>注册表登记完成、开始公告的那一对中的前一半。</summary>
    public const string Created = "agent/created";

    /// <summary>代理从注册表里被摘掉（成对的后一半）。</summary>
    public const string Disposed = "agent/disposed";

    /// <summary>代理状态变了。</summary>
    public const string Status = "agent/status";

    /// <summary>这一回合要收了，通知挂在回合上的东西。</summary>
    public const string TurnStopping = "agent/turn-stopping";

    /// <summary>驱动器提议一步，监听器可以否决或改写。</summary>
    public const string PreStep = "agent/pre-step";

    /// <summary>驱动器要发一次模型请求，监听器可以改写配置。</summary>
    public const string Request = "agent/request";

    /// <summary>一次模型尝试的实时帧（开始／增量／结束）。</summary>
    /// <remarks>
    /// <b>它是通知，不是钩子。</b> 监听器改不了任何东西：帧已经在发出前定型（序号、位置、
    /// 时间都占好了），而"要不要收下这一帧"对这次尝试没有任何影响。上游把它归在
    /// <c>agent/assistant-stream</c> 的 <c>emit</c> 一侧，本仓照抄——订阅方唯一的用法是
    /// "把它抄进自己那条行"，副作用顶多是自己取消代理（判据里就有一条这么干）。
    /// </remarks>
    public const string AssistantStream = "agent/assistant-stream";

    /// <summary>驱动器报了一次失败（<c>agent/error</c>，上游 <c>runtime-types.ts:393</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>它是通知，不是钩子。</b> 失败**已经被报过了**：驱动器在抛出之前先发这条，
    /// 于是监听器看得到"哪一回合、哪一步、什么错"，但改不了任何东西——那条失败照样往上抛。
    /// </para>
    /// <para>
    /// <b>载荷里的失败是"原样"。</b> 上游声明的是 <c>error: unknown</c>：驱动器不替它
    /// 压平，也不替它分类（压平发生在 <c>turn/end</c> 那条耐久记录里，那是另一件事）。
    /// </para>
    /// </remarks>
    public const string Error = "agent/error";

    /// <summary>一次模型请求失败了，监听器可以决定要不要重试（<c>agent/request-error</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>它是钩子，而且钩子只回一个动作。</b> 监听器收到那次失败的事实（provider、
    /// 失败码、重试策略），然后回一个"要不要重试"的决定；不回就是"不重试"，
    /// 于是驱动器把那次失败原样抛出去、回合以错误收口。
    /// </para>
    /// <para>
    /// <b>它只看模型那半边的失败。</b> 上游那条事件是在**模型流结束成 error/aborted** 之后发的，
    /// 于是"请求还没发出去就失败"（中间件抛的、路由没注册的）**不进这条瀑布**——
    /// 前者根本没有一次请求，后者由 <c>agent/request</c> 那条瀑布兜底。
    /// </para>
    /// <para>
    /// <b>取消优先于重试。</b> 监听器回"重试"之后驱动器还要再查一次信号：
    /// 回合已经被中止的话，那个"重试"作废（上游 <c>request-error.spec.ts</c> 那条
    /// "lets cancellation win over a retry action"）。
    /// </para>
    /// </remarks>
    public const string RequestError = "agent/request-error";
}

/// <summary>一条代理主体事件共有的部分：主体本身。</summary>
/// <remarks>
/// <b>载荷里那个 <c>agent</c> 是本仓自己填的，调用方填不了。</b> 上游把这个字段从
/// <c>emit</c> 的参数类型里 <c>Omit</c> 掉，运行时再用 <c>{ ...payload, agent }</c> 把它盖上去；
/// 那个"先展开再覆盖"的写法就是为了让一个结构上带着 <c>agent</c> 的载荷盖不掉主体。
/// 本仓把这条**从类型上拿掉**（`C250`）：载荷由分发器的强类型方法自己造，
/// 于是"载荷里的主体与派发键不一致"在这层不可能发生，而不是"发生了也盖得回去"。
/// </remarks>
public abstract record AgentEventPayload
{
    /// <summary>这次派发的主体，同时是作用域路由键。</summary>
    public required IAgent Agent { get; init; }
}

/// <summary>状态迁移的载荷。</summary>
public sealed record AgentStatusPayload : AgentEventPayload
{
    /// <summary>刚进入的那个状态（迁移的终点，不是起点）。</summary>
    public required AgentStatus Status { get; init; }
}

/// <summary>创建公告的载荷（<c>agent/created</c>，串行分发、监听器抛错会让创建失败）。</summary>
/// <remarks>
/// <b>它和下面那条不走 <see cref="AgentEvents"/>。</b> 那两条是<b>注册表</b>发的生命周期边，
/// 由 <see cref="AgentRegistry"/> 自己按作用域载体分发；<see cref="AgentEvents"/> 是"代理主体 +
/// 派发键"的融合分发器，专供驱动器发它自己那些钩子。两者的路由规则一样、分发模式不一样
/// （这里是 <c>serial</c>，失败会让创建回滚），所以没有合成一处。
/// </remarks>
public sealed record AgentCreatedPayload : AgentEventPayload
{
    /// <summary>这次创建属于哪一种会话起点。</summary>
    public required SessionStartSource Source { get; init; }

    /// <summary>工厂初始化期的取消信号；没有就是 <see langword="null"/>。</summary>
    /// <remarks>
    /// 上游在载荷里<b>省略这个键</b>而不写 <c>undefined</c>（<c>...signal === undefined ? {} : { signal }</c>），
    /// 靠"C# 里可空属性恒在"表达不出"键缺席"。这条不可观测——载荷不进日志、不过线，
    /// 而且上游这 12 条判据里一次都没传过 signal。
    /// </remarks>
    public CancellationToken? Signal { get; init; }
}

/// <summary>销毁公告的载荷（<c>agent/disposed</c>，逐条隔离失败、不否决）。</summary>
public sealed record AgentDisposedPayload : AgentEventPayload;

/// <summary>回合收尾通知的载荷。</summary>
public sealed record AgentTurnStoppingPayload : AgentEventPayload
{
    /// <summary>要收的那个回合。</summary>
    public required long Turn { get; init; }

    /// <summary>这个回合的控制信号。</summary>
    public required CancellationToken Signal { get; init; }
}

/// <summary>一次前步提议的载荷。</summary>
public sealed record AgentPreStepPayload : AgentEventPayload
{
    /// <summary>提议属于哪个回合。</summary>
    public required long Turn { get; init; }

    /// <summary>提议的是第几步。</summary>
    public required long Step { get; init; }

    /// <summary>边界这一趟打算送进去的消息（监听器可以整批换掉）。</summary>
    public required IReadOnlyList<UserMessage> Messages { get; init; }

    /// <summary>这个回合的控制信号。</summary>
    public required CancellationToken Signal { get; init; }
}

/// <summary>一次模型请求的载荷。</summary>
public sealed record AgentRequestPayload : AgentEventPayload
{
    /// <summary>请求属于哪个回合。</summary>
    public required long Turn { get; init; }

    /// <summary>请求是第几步。</summary>
    public required long Step { get; init; }

    /// <summary>这个回合的控制信号。</summary>
    public required CancellationToken Signal { get; init; }
}

/// <summary>一帧实时流的载荷（<c>agent/assistant-stream</c>）。</summary>
/// <remarks>
/// <b>帧本身是联合，载荷不是。</b> 载荷只有一个字段，而"要不要写联合"由判据
/// <c>UnionShapeTests</c> 决定：载荷要过 <c>object?</c> 边界（监听器参数是
/// <c>object?[]</c>），联合事例过不了 <c>case T</c>——同 <see cref="AgentEventPayload"/> 的理由。
/// 帧活在载荷**里面**，只被按事例分派，所以它是联合。
/// </remarks>
public sealed record AgentAssistantStreamPayload : AgentEventPayload
{
    /// <summary>刚发出的那一帧。</summary>
    public required AssistantStreamFrame Frame { get; init; }
}

/// <summary>一次失败通知的载荷（<c>agent/error</c>）。</summary>
/// <remarks>
/// <b>失败是原样的。</b> 上游声明的是 <c>error: unknown</c>——驱动器不替它压平，
/// 也不替它分类（压平只发生在 <c>turn/end</c> 那条耐久记录里）。
/// </remarks>
public sealed record AgentErrorPayload : AgentEventPayload
{
    /// <summary>失败浮现在哪一回合。</summary>
    public required long Turn { get; init; }

    /// <summary>失败浮现在哪一步。</summary>
    public required long Step { get; init; }

    /// <summary>那个失败本身。</summary>
    public required Exception Error { get; init; }
}

/// <summary>一次模型请求失败的载荷（<c>agent/request-error</c>）。</summary>
/// <remarks>
/// <para>
/// <b>失败是结构化的，不是异常。</b> 这里给的是 <see cref="LlmFailure"/>（provider 中立的
/// 事实：消息、机器码、HTTP 状态），不是 <see cref="Exception"/>——
/// 与 <see cref="AgentErrorPayload"/> 那一格相反。上游这里是 <c>failure: LlmFailure</c>：
/// 听众要判断"这次失败该不该重试"，靠的是机器码，不是异常类型。
/// </para>
/// <para>
/// <b>重试策略是"看得见但不一定由你用"的。</b> 它是适配器捕获的那份已解析策略，
/// 放在载荷里是为了让听众知道"这次请求本来可以按什么退避重试"——
/// 上游那份策略是 provider 路由注册时捕获的，不是这次请求算出来的。
/// </para>
/// </remarks>
public sealed record AgentRequestErrorPayload : AgentEventPayload
{
    /// <summary>失败浮现在哪一回合。</summary>
    public required long Turn { get; init; }

    /// <summary>失败浮现在哪一步。</summary>
    public required long Step { get; init; }

    /// <summary>这次请求走的 provider 路由。</summary>
    public required string Provider { get; init; }

    /// <summary>那次失败的结构化事实。</summary>
    public required LlmFailure Failure { get; init; }

    /// <summary>这条路由捕获的已解析重试策略；没有捕获时为 <see langword="null"/>。</summary>
    public ResolvedRetryPolicy? RetryPolicy { get; init; }

    /// <summary>这个回合的控制信号。</summary>
    /// <remarks>
    /// <b>它在这里是"只读的事实"，不是"取消的入口"。</b> 上游把它放进载荷，
    /// 是为了让听众能看出"这次失败发生在中止之前还是之后"；听众自己不能靠它取消
    /// ——取消要走 <see cref="IAgent.Cancel"/>。
    /// </remarks>
    public required CancellationToken Signal { get; init; }
}

/// <summary>
/// 把代理主体与它的作用域路由键绑在一起的分发器（上游 <c>agentEvents()</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不是"每次分发传一个 carrier"。</b> 上游把主体与派发键做成同一个参数的两面，
/// 于是"派发键是 A、载荷里的主体是 B"这种错**写不出来**。本仓的
/// <see cref="ScopedCarrier.Target"/> 也能做到，但每个调用点各写一次就有写错的机会，
/// 于是收进这个对象：构造时把 carrier 算一次，之后的每次分发都走它。
/// </para>
/// <para>
/// <b>通知（<c>emit</c>）的失败逐条隔离，这是上游写死的行为。</b> cordis 的 <c>emit</c> 用
/// <c>Array.map</c>，一个同步抛错会饿死后面的监听器，返回的 promise 又被丢掉；而"代理级通知"
/// 是非否决的，所以上游自己取回监听器数组逐条 try/catch。本仓照抄，并且**把两种失败分开写**：
/// 同步抛是 <c>threw</c>、返回的任务失败是 <c>rejected</c>——那句话对读者唯一的用处就是这个区分
/// （<see cref="EventService.EmitContained"/> 把两者合并了，所以这里没用它，`C251`）。
/// </para>
/// </remarks>
public sealed class AgentEvents
{
    private readonly Context _filtered;
    private readonly IAgent _agent;

    private AgentEvents(Context filtered, IAgent agent)
    {
        _filtered = filtered;
        _agent = agent;
    }

    /// <summary>给一个代理造路由载体（上游 <c>agentCarrier</c>）。</summary>
    /// <param name="agent">主体，同时是作用域键。</param>
    /// <returns>可以重复使用的载体。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="agent"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>重复分发的调用方（驱动器）应当自己留一份。</b> 载体是无状态的，每次重建只是白分配；
    /// 而它同时是"这个代理"的路由身份，两处各造一个也不会不同——它没有身份，只有键。
    /// </remarks>
    public static ScopedCarrier Carrier(IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return ScopedCarrier.Target(agent, agent);
    }

    /// <summary>造一个往 <paramref name="ctx"/> 分发的融合分发器。</summary>
    /// <param name="ctx">任何一层上下文；过滤在它之上再叠一层。</param>
    /// <param name="agent">主体，同时是作用域键。</param>
    /// <param name="carrier">已经算好的载体；省略时按 <paramref name="agent"/> 现算。</param>
    /// <returns>分发器。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public static AgentEvents For(Context ctx, IAgent agent, ScopedCarrier? carrier = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(agent);

        return new AgentEvents(ctx.Filtered((carrier ?? Carrier(agent)).Admits), agent);
    }

    /// <summary>发一条状态迁移通知。</summary>
    /// <param name="status">刚进入的状态。</param>
    public void EmitStatus(AgentStatus status) =>
        Emit(AgentEventNames.Status, new AgentStatusPayload { Agent = _agent, Status = status });

    /// <summary>发一条失败通知（<c>agent/error</c>）。</summary>
    /// <param name="turn">失败浮现在哪一回合。</param>
    /// <param name="step">失败浮现在哪一步。</param>
    /// <param name="error">那个失败本身（原样）。</param>
    public void EmitError(long turn, long step, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        Emit(AgentEventNames.Error, new AgentErrorPayload
        {
            Agent = _agent,
            Turn = turn,
            Step = step,
            Error = error,
        });
    }

    /// <summary>发一帧实时流通知。</summary>
    /// <param name="frame">刚定型的帧。</param>
    /// <remarks>
    /// <b>它是同步的、返回 <see langword="void"/>。</b> 上游这条事件的声明是
    /// <c>(payload) =&gt; void</c>：帧已经发出去了，"监听器跑完没有"不是这次尝试的事。
    /// 返回一个任务会让调用方误以为可以等——而等待一个不改变任何状态的等待只是把
    /// 流式路径变成串行的。
    /// </remarks>
    public void EmitAssistantStream(AssistantStreamFrame frame) =>
        Emit(AgentEventNames.AssistantStream, new AgentAssistantStreamPayload { Agent = _agent, Frame = frame });

    /// <summary>串行发一条回合收尾通知，逐个等待监听器。</summary>
    /// <param name="turn">要收的回合。</param>
    /// <param name="signal">这个回合的控制信号。</param>
    /// <returns>整条串行链跑完。</returns>
    /// <remarks>
    /// <b>它可被拦截，但拦截没有返回值。</b> 上游给这条事件声明的返回是
    /// <c>Promise&lt;void&gt; | void</c>，所以"bail" 在这里只意味着<b>后面的监听器不跑了</b>——
    /// 收尾这件事本身不会因此不发生。返回值丢掉是刻意的：拿它当"已收尾"的凭据会把
    /// 一条通知读成一次提交。
    /// </remarks>
    public Task SerialTurnStoppingAsync(long turn, CancellationToken signal)
    {
        object?[] args = [new AgentTurnStoppingPayload { Agent = _agent, Turn = turn, Signal = signal }];
        return _filtered.SerialAsync(AgentEventNames.TurnStopping, args);
    }

    /// <summary>环绕分发一次前步提议。</summary>
    /// <param name="turn">回合。</param>
    /// <param name="step">步号。</param>
    /// <param name="messages">边界这一趟打算送进去的消息。</param>
    /// <param name="signal">回合的控制信号。</param>
    /// <param name="next">最内层行为，即"没人改就照原样进入"。</param>
    /// <returns>整条瀑布合成之后的决定。</returns>
    /// <remarks>
    /// <b><paramref name="next"/> 不放进监听器参数里。</b> 本仓的
    /// <see cref="Context.Waterfall"/> 自己把 <c>next</c> 追加成最后一个参数，
    /// 与上游"调用点显式传 <c>next</c>、监听器声明里它是最后一个形参"是同一件事的两头。
    /// </remarks>
    public Task<PreStepDecision> PreStepAsync(
        long turn,
        long step,
        IReadOnlyList<UserMessage> messages,
        CancellationToken signal,
        Func<Task<PreStepDecision>> next)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(next);

        object?[] args =
        [
            new AgentPreStepPayload
            {
                Agent = _agent,
                Turn = turn,
                Step = step,
                Messages = messages,
                Signal = signal,
            },
        ];

        return SettleAsync<PreStepDecision>(
            _filtered.Waterfall(AgentEventNames.PreStep, args, () => next()));
    }

    /// <summary>环绕分发一次模型请求。</summary>
    /// <param name="turn">回合。</param>
    /// <param name="step">步号。</param>
    /// <param name="signal">回合的控制信号。</param>
    /// <param name="next">最内层行为，即"没人改就用这份配置"。</param>
    /// <returns>整条瀑布合成之后的配置。</returns>
    /// <remarks>
    /// <b>整份配置进、整份配置出。</b> 上游的监听器返回的是一个新的 <c>LlmCallConfig</c>，
    /// 不是补丁；这里照抄，于是"谁最后写谁赢"这件事只在瀑布顺序里，而不在合并语义里。
    /// </remarks>
    public Task<LlmCallConfig> RequestAsync(
        long turn,
        long step,
        CancellationToken signal,
        Func<Task<LlmCallConfig>> next)
    {
        ArgumentNullException.ThrowIfNull(next);

        object?[] args =
        [
            new AgentRequestPayload { Agent = _agent, Turn = turn, Step = step, Signal = signal },
        ];

        return SettleAsync<LlmCallConfig>(
            _filtered.Waterfall(AgentEventNames.Request, args, () => next()));
    }

    /// <summary>环绕分发一次模型请求失败，询问要不要重试。</summary>
    /// <param name="turn">回合。</param>
    /// <param name="step">步号。</param>
    /// <param name="provider">这次请求走的 provider 路由。</param>
    /// <param name="failure">那次失败的结构化事实。</param>
    /// <param name="retryPolicy">这条路由捕获的已解析重试策略。</param>
    /// <param name="signal">回合的控制信号。</param>
    /// <param name="next">最内层行为，即"没人改就不重试"。</param>
    /// <returns>整条瀑布合成之后的动作。</returns>
    /// <remarks>
    /// <b>最内层是"不重试"。</b> 上游那里 <c>next</c> 回的是 <c>undefined</c>，
    /// 而"没有值"在本仓过不了 <c>object?</c> 边界（<see cref="RequestErrorAction"/> 的注释），
    /// 所以缺席被搬进类型：<see cref="RequestErrorAction.NoRetry"/>。
    /// </remarks>
    public Task<RequestErrorAction> RequestErrorAsync(
        long turn,
        long step,
        string provider,
        LlmFailure failure,
        ResolvedRetryPolicy? retryPolicy,
        CancellationToken signal,
        Func<Task<RequestErrorAction>> next)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(next);

        object?[] args =
        [
            new AgentRequestErrorPayload
            {
                Agent = _agent,
                Turn = turn,
                Step = step,
                Provider = provider,
                Failure = failure,
                RetryPolicy = retryPolicy,
                Signal = signal,
            },
        ];

        return SettleAsync<RequestErrorAction>(
            _filtered.Waterfall(AgentEventNames.RequestError, args, () => next()));
    }

    /// <summary>把一条瀑布的返回值摊成强类型结果。</summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="value">最外层监听器的返回值。</param>
    /// <returns>摊平之后的结果。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这里必须有三个分支，不是洁癖。</b> 监听器的返回类型是 <see cref="object"/>，
    /// 于是"异步监听器"在 C# 里落地成 <c>Task&lt;object&gt;</c>，而最内层的行为返回的是
    /// <c>Task&lt;T&gt;</c>——**两者不协变、互相转不过去**。只写 `(Task&lt;T&gt;)value` 会在
    /// "这一条瀑布上恰好有一个异步监听器"时炸掉，而那正是最常见的情形。
    /// </para>
    /// <para>
    /// <b>同步返回值也要认。</b> 一个不 await 就直接返回决定的监听器是合法的
    /// （上游那边它就是"返回一个值而不是 promise"），落到这里是 <typeparamref name="T"/> 本身。
    /// </para>
    /// <para>
    /// <b>它是 <see langword="public"/> 的，因为每个中间监听器都要它。</b> 一个挂在中间的监听器
    /// （`model-selection` 的前步那条就是）同样拿不准内层交回来的是哪一种任务形状——
    /// 让每处各写一遍 `switch` 的结果是"第一个写的人漏掉一个分支，而那条路径平时不经过"。
    /// </para>
    /// </remarks>
    public static async Task<T> SettleAsync<T>(object? value)
    {
        switch (value)
        {
            case Task<T> typed:
                return await typed.ConfigureAwait(false);
            case Task<object> boxed:
                return (T)(await boxed.ConfigureAwait(false))!;
            case T direct:
                return direct;
            case Task other:
                await other.ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"a waterfall listener for this agent event returned a task without a value, not a {typeof(T).Name}");
            default:
                throw new InvalidOperationException(
                    $"a waterfall listener for this agent event returned {value?.GetType().Name ?? "null"}, not a {typeof(T).Name}");
        }
    }

    /// <summary>发一条任意名称的代理级通知（上游 <c>agentEvents(ctx, agent).emit(name, payload)</c>）。</summary>
    /// <param name="name">事件名（如 <c>goal/changed</c>）。</param>
    /// <param name="payload">载荷。</param>
    /// <remarks>
    /// <b>给"域自己声明的事件名"留的出口。</b> 上游 <c>agentEvents(...).emit</c> 与类型化通知
    /// 走同一条逐条隔离路径；本仓的 <see cref="Emit(string, AgentEventPayload)"/> 只收
    /// <see cref="AgentEventPayload"/>，而 <c>goal/changed</c> 这种域自己的载荷不是那个基类。
    /// 于是把隔离循环抽成这条，两条公开入口共用同一份（否则"失败隔离"会有第二份实现）。
    /// </remarks>
    public void EmitNamed(string name, object? payload)
    {
        ArgumentNullException.ThrowIfNull(name);
        EmitCore(name, payload);
    }

    /// <summary>把一份载荷发给所有放行的监听器，逐条隔离失败。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="payload">载荷（主体已填好）。</param>
    /// <remarks>
    /// <b>先取快照、再逐条调用，与上游一致。</b> 上游写的是
    /// <c>const callbacks = ctx.events.dispatch('emit', args)</c> 然后遍历；
    /// 一个在回调里新注册的监听器**不会**参与这次派发。
    /// </remarks>
    private void Emit(string name, AgentEventPayload payload) => EmitCore(name, payload);

    private void EmitCore(string name, object? payload)
    {
        var args = new object?[] { payload };
        foreach (var callback in _filtered.ResolveListeners(name, args))
        {
            try
            {
                if (callback(args) is Task pending)
                {
                    _ = pending.ContinueWith(
                        task => Warn($"agent event \"{name}\" listener rejected: {Describe(task.Exception)}"),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            catch (Exception error)
            {
                Warn($"agent event \"{name}\" listener threw: {Describe(error)}");
            }
        }
    }

    private void Warn(string message) => _filtered.Logger.Log(LogLevel.Warning, message);

    /// <summary>把一份异常写成上游 <c>String(error)</c> 的样子。</summary>
    /// <param name="error">异常；聚合异常取它的第一个内层。</param>
    /// <returns><c>Error: 消息</c>。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么硬写 <c>Error:</c> 而不是 <c>error.ToString()</c>。</b> JS 的
    /// <c>String(new Error('x'))</c> 就是 <c>Error: x</c>，而 .NET 的
    /// <c>ToString()</c> 会带上类型名与整个调用栈——一行日志变成十几行，且混进了
    /// 与上游不可比的行号。这条消息只用来告诉人"哪个监听器坏了、为什么"。
    /// </para>
    /// <para>
    /// <b>代价是丢掉了 .NET 的类型名。</b> 在 C# 里那个信息不是没有用的
    /// （<c>NullReferenceException</c> 与自定义异常的消息可能一模一样），所以
    /// <see cref="EventService.EmitContained"/> 那条路上的调用方仍是
    /// <c>Logger.Error(exception)</c> 兜住全量（`C251`）。
    /// </para>
    /// </remarks>
    private static string Describe(Exception? error) => error switch
    {
        null => "Error",
        AggregateException { InnerException: { } inner } => $"Error: {inner.Message}",
        _ => $"Error: {error.Message}",
    };
}
