namespace Dsh.Session.CheckpointPolicy;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 语义耐久检查点：在**模型请求**、**顶层工具派发**与**已完成的一步**之前，把会话日志里
/// 已经提交的那一段落到持久存储（上游 <c>@deepseek-ai/dsh-session-checkpoint-policy</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只做一件事：找一个会话，然后等它落盘。</b> 三条边界加起来只有一个动作
/// （<see cref="SessionStore.FlushAsync"/>），真正的设计问题是"在哪一刻等"——以及"等不到的时候，
/// 谁不许被调用"。
/// </para>
/// <para>
/// <b>为什么是这三条边界。</b> 上游的模块注释把理由写在第一行：模型请求、顶层工具派发、
/// 已完成的 agent 步骤是三种"从这里往后就有外部后果"的时刻。日志在它们之前落盘，进程被硬杀
/// 之后重放者才能看到一份**完整**的前缀：请求已经记下来了（于是不会凭空重发一次已经花过钱的
/// 请求）、工具意图已经记下来了（于是一次做过副作用的调用能被修成 `unknown` 而不是当成没发生）。
/// </para>
/// <para>
/// <b>失败是 fail-closed，而且两侧的处置不同。</b> 模型侧：检查点拒绝时下游适配器**一次都不被调用**
/// （那条流是延迟构造的，见 <see cref="AfterCheckpointAsync"/>）；工具侧：拒绝变成一个错误结论，
/// 工具体不跑。上游原话是 "the downstream adapter or tool body is not invoked"。
/// </para>
/// </remarks>
public sealed class CheckpointPolicy
{
    /// <summary>加载器诊断用的插件名（上游 <c>export const name</c>）。</summary>
    public const string PluginName = "session-checkpoint-policy";

    /// <summary>作为 cordis 插件加载（零配置）。</summary>
    /// <remarks>
    /// <b>依赖表里是四个服务，一个都不少。</b> 上游 <c>inject = ['llm', 'sessionPersistence',
    /// 'sessions', 'tools']</c>：少了任何一个，这个插件的三条监听器里就有一条落在没有对应服务的
    /// 进程里——那种进程里它**不该**激活，而不是"激活了但那条边界静默地不生效"。
    /// 本仓的声明表与上游的数组不是同一个形状（这里是 <c>名字 → 默认配置</c> 的字典，
    /// 上游是纯名字的数组），所以判据判的是**集合**而不是顺序。
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new CheckpointPolicy(ctx);
            return Effect.None.Instance;
        },
        PluginName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [LlmRuntime.ServiceName] = null,
            [SessionPersistence.ServiceName] = null,
            [SessionStore.ServiceName] = null,
            [ToolRuntime.ServiceName] = null,
        });

    private readonly SessionStore _sessions;

    /// <summary>把三条检查点监听器挂到 <paramref name="ctx"/> 的 fiber 上。</summary>
    /// <param name="ctx">挂载上下文。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">会话存储没装。</exception>
    /// <remarks>
    /// <b>只取 <c>sessions</c> 一个服务。</b> 另外三个服务出现在依赖表里，但这里一次都不取：
    /// 上游同样只用 <c>ctx.sessions</c>，其余三个是**监听点**（事件名来自它们的包），
    /// 不是要读的对象。把它们也 <c>Get</c> 一遍的后果是"某个服务被替换成第二个实例"这种
    /// 本该无声的事，变成一条启动期异常——而它跟这个插件的断言毫无关系。
    /// </remarks>
    public CheckpointPolicy(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        _sessions = ctx.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException(
                "session-checkpoint-policy requires the sessions service; load SessionStore first");

        // 三条监听器都挂在 ctx 的 fiber 上：卸载即摘掉（上游那条 "removes its wrappers when the
        // owning fiber is disposed" 判的就是这件事）。写成静态注册的话，热重载一次就多一层。
        _ = ctx.On(LlmRuntime.StreamEvent, ListenStream);
        _ = ctx.On(ToolEvents.Execute, ListenTools);
        _ = ctx.On(AgentEventNames.PreStep, ListenPreStep);
    }

    // ── 模型请求边界 ────────────────────────────────────────────────────────────

    /// <summary>瀑布监听器：请求带会话时把下游流的构造推迟到检查点之后。</summary>
    /// <param name="args"><c>[options, next]</c>。</param>
    /// <returns>chunk 流；没有可检查的会话时就是下游那条。</returns>
    private object? ListenStream(object?[] args)
    {
        var options = (GenerateOptions)args[0]!;
        var next = (Func<object?>)args[^1]!;

        // 上游 `if (options.sessionId === undefined) return next()`：**没有会话就没有要落的东西**。
        // 手搓的一次性调用（摘要、标题）就是这条路——给它们造一次空检查点会让"这条路径上没有
        // 存储调用"从事实变成推断。
        if (options.SessionId is null)
        {
            return next();
        }

        // `get` 而不是 `get` 失败即抛：会话可能已经**脱离**（拆分、恢复、测试用例里一个从未
        // 登记过的 id）。上游同一句 `session === undefined ? next() : afterCheckpoint(...)`。
        var session = _sessions.Get(new SessionId(options.SessionId));
        return session is null ? next() : AfterCheckpointAsync(session, next);
    }

    /// <summary>先等检查点，再构造下游流，然后把它的 chunk 原样转发。</summary>
    /// <param name="session">这次请求记在哪个会话上。</param>
    /// <param name="next">下游 <c>llm/stream</c> 链。</param>
    /// <returns>一条在第一次被拉取时才动手的流。</returns>
    /// <remarks>
    /// <para>
    /// <b><c>next()</c> 写在 <c>await</c> 之后，这是整条判据的关键。</b> 上游用异步生成器写
    /// <c>await ctx.sessions.flush(session); yield* next()</c>——生成器的函数体要等到第一次
    /// <c>next()</c>（这里是 <c>MoveNextAsync</c>）才跑，于是"检查点没完成 ⇒ 适配器没被叫过"
    /// 成立。把 <c>next()</c> 提到生成器外面（先拿到流再包一层）在**成功路径**上完全一样，
    /// 但在拒绝路径上它已经把一个适配器请求发出去了。
    /// </para>
    /// <para>
    /// <b>拒绝时抛出，不吞成一条失败 chunk。</b> 上游让检查点的 <c>reject</c> 直接穿过瀑布
    /// （判据 4 断言 <c>rejects.toThrow('disk unavailable')</c> 且适配器的顺序数组为空）。
    /// 吞成一条 <c>error</c> chunk 会把"存储坏了"降级成"模型这次答得不好"。
    /// </para>
    /// <para>
    /// <b>下游没给流是编程错误，不是空流。</b> 上游那句话在这里是 <c>yield* undefined</c> ⇒
    /// 运行期 <c>TypeError</c>；本仓在**交给消费方之前**抛，理由与注册表那边一样：
    /// 一个 <see langword="null"/> 流到消费方手里会炸在离现场很远的地方。
    /// </para>
    /// </remarks>
    private async IAsyncEnumerable<StreamChunk> AfterCheckpointAsync(Session session, Func<object?> next)
    {
        await _sessions.FlushAsync(session).ConfigureAwait(false);

        var downstream = next() as IAsyncEnumerable<StreamChunk>
            ?? throw new InvalidOperationException(
                "session-checkpoint-policy: the llm/stream chain below the checkpoint produced no chunk stream");

        await foreach (var chunk in downstream.ConfigureAwait(false))
        {
            yield return chunk;
        }
    }

    // ── 顶层工具派发边界 ────────────────────────────────────────────────────────

    /// <summary>瀑布监听器：顶层调用在工具体之前检查点。</summary>
    /// <param name="args"><c>[execution, next]</c>。</param>
    /// <returns>派发结论。</returns>
    /// <remarks>
    /// <b>没有主体、或者这是嵌套派发，都原样放行。</b> 上游的条件是
    /// <c>exec.agent === undefined || exec.parent !== undefined</c>：前者是"没有会话可检查"，
    /// 后者是 PTC 的子派发——它复用外层那次已经做过的检查点，再做一遍只是把同一份日志写两回。
    /// </remarks>
    private object? ListenTools(object?[] args)
    {
        var execution = (ToolExecution)args[0]!;
        var next = (Func<object?>)args[^1]!;

        if (execution.Agent is null || execution.Parent is not null)
        {
            return next();
        }

        return DispatchAfterCheckpointAsync(execution, next);
    }

    /// <summary>检查点 → 复查信号 → 派发。</summary>
    /// <param name="execution">这次调用的执行身份。</param>
    /// <param name="next">瀑布的下一段。</param>
    /// <returns>派发结论。</returns>
    /// <remarks>
    /// <para>
    /// <b>检查点之后必须**重新读一次**信号。</b> 上游原话：取消可能正好落在检查点那一段里
    /// （等待是异步的，这一等可能很长）。不看一眼就派发，会让"调用方已经放弃了"的那次调用
    /// 照样跑出副作用。判据 6 卡的就是这一格：门一开就 <c>abort()</c>，结论必须是
    /// "未派发就取消"，而工具体一次都不许跑。
    /// </para>
    /// <para>
    /// <b>"未派发就取消"用规范结论，不自造一份。</b> 上游那个函数逐字拼出
    /// <c>AbortError</c> / <c>ABORTED_BEFORE_DISPATCH</c> 与 <c>Error: </c> 信封；
    /// 本仓同一份东西在 <see cref="ToolOutcomes.AbortedBeforeDispatch"/> 里（§204 已落，
    /// 注册表自己的取消路径用的也是它）。在这里另拼一份的后果是**两份文案慢慢分岔**，
    /// 而模型看到的是同一种失败。
    /// </para>
    /// <para>
    /// <b>检查点自己抛错时什么都不必做。</b> 这条瀑布的派发段把监听器的异常收敛成
    /// <c>ToolOutcomes.Failure(error)</c>（判据 7 断言 <c>isError</c> 与
    /// <c>Error: disk unavailable</c>，且工具体没跑）——那正是上游"不跑体、给一条错误结论"的形状，
    /// 所以这里<b>不</b>再包一层 <c>try</c>：包了会让"注册表怎么收敛"与"这条策略怎么收敛"
    /// 变成两个答案。
    /// </para>
    /// </remarks>
    private async Task<ToolExecutionResult> DispatchAfterCheckpointAsync(
        ToolExecution execution,
        Func<object?> next)
    {
        await _sessions.FlushAsync(SessionOf(execution.Agent!)).ConfigureAwait(false);

        return execution.Signal.IsAborted
            ? ToolOutcomes.AbortedBeforeDispatch()
            : await ToolOutcomes.SettleResultAsync(next()).ConfigureAwait(false);
    }

    // ── 步骤边界 ────────────────────────────────────────────────────────────────

    /// <summary>瀑布监听器：每次请求之前，把上一步提交的那批落盘。</summary>
    /// <param name="args"><c>[payload, next]</c>。</param>
    /// <returns>前步决定。</returns>
    /// <remarks>
    /// <para>
    /// <b>第一步那次是刻意的空操作</b>（上游注释：<i>"the first step's call is an intentional no-op
    /// beyond any prompt intake"</i>）：没有可落的东西时 <see cref="SessionStore.FlushAsync"/>
    /// 只是跑一遍监听器，而它承不承担"至少一个持久化后端参与"这个返回值在这里没有用处。
    /// </para>
    /// <para>
    /// <b>内层的决定必须原样穿过。</b> 这条监听器只等，不改前步提议——把 <c>next()</c> 的返回值
    /// 换个包装（哪怕只是"复制一份"）会让排在这条之后的前步监听器读到一个别人重写的决定。
    /// </para>
    /// </remarks>
    private object? ListenPreStep(object?[] args)
    {
        var payload = (AgentPreStepPayload)args[0]!;
        var next = (Func<object?>)args[^1]!;
        return FlushThenStepAsync(payload, next);
    }

    /// <summary>检查点 → 原样穿过内层决定。</summary>
    /// <param name="payload">前步载荷（它带着主体，主体带着会话）。</param>
    /// <param name="next">瀑布的下一段。</param>
    /// <returns>内层合成之后的前步决定。</returns>
    /// <remarks>
    /// <b>这里必须自己摊平，不能把这个任务原样交回去。</b> <see cref="AgentEvents.SettleAsync{T}"/>
    /// 只认 <c>Task&lt;T&gt;</c> / <c>Task&lt;object&gt;</c> / 裸值三支（它<b>不</b>递归）——
    /// 交回一个 <c>Task&lt;object?&gt;</c>、而它装着的是一条 <c>Task&lt;PreStepDecision&gt;</c>，
    /// 外层那一格会走 <c>(T)(await …)</c> 然后抛 <c>InvalidCastException</c>。
    /// </remarks>
    private async Task<PreStepDecision> FlushThenStepAsync(AgentPreStepPayload payload, Func<object?> next)
    {
        await _sessions.FlushAsync(payload.Agent.Session).ConfigureAwait(false);
        return await AgentEvents.SettleAsync<PreStepDecision>(next()).ConfigureAwait(false);
    }

    // ── 主体 → 会话 ─────────────────────────────────────────────────────────────

    /// <summary>从"发起这次调用的那个东西"上读出它驱动的会话。</summary>
    /// <param name="agent"><see cref="ToolExecution.Agent"/> 的载荷。</param>
    /// <returns>这个主体驱动的活会话。</returns>
    /// <exception cref="InvalidOperationException">载荷不是会话主体。</exception>
    /// <remarks>
    /// <para>
    /// <b>这是一个下转型，上游没有。</b> 上游的 <c>exec.agent</c> 是 <c>Agent | undefined</c>，
    /// <c>agent.session</c> 由类型保证；本仓的 <see cref="ToolExecution.Agent"/> 是
    /// <see langword="object"/>?——那是 `Dsh.Tools` 不为一个它不认识的类型反向依赖
    /// <c>Dsh.AgentLoop</c> 的代价（`C309`）。
    /// </para>
    /// <para>
    /// <b>转的是 <see cref="IPromptSubject"/>，不是 <c>IAgent</c>：这里要的不是"一个代理"，
    /// 只是"一个能给出会话的主体"。</b> 收窄到最小的那个契约，将来任何一种"能驱动会话但不完整"
    /// 的主体都能当 <c>exec.agent</c>，而实现侧不必为了过这一关去实现半个代理。
    /// </para>
    /// <para>
    /// <b>不是主体就抛，不静默跳过。</b> 上游那半句由类型保证，本仓只能运行期判。若改成
    /// "不是主体就当没有主体、原样放行"，症状是**一次没有检查点的工具派发**——它不报错、
    /// 日志也看不出少了什么，只有硬杀之后重放时才会发现前缀不全。
    /// </para>
    /// </remarks>
    private static Session SessionOf(object agent) =>
        agent is IPromptSubject subject
            ? subject.Session
            : throw new InvalidOperationException(
                "session-checkpoint-policy: exec.agent is not a session-owning subject; " +
                "a top-level tool call with an agent must carry one (upstream's type fixes this " +
                "at compile time, this port only at run time)");
}
