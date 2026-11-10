namespace Dsh.Tools;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// <c>run_code</c> 的派发桥：一次程序运行期间的全部子派发（上游 <c>ptc.ts</c> 的 409–750 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的理由只有一条：程序里的 <c>tools.xxx()</c> 不是一次工具调用，而是几十次。</b>
/// 那些调用必须与原生循环遵守**同一套**并发规则（有序阶段串行、只有"环绕派发 ＋ 工具体"
/// 可重叠、独占调用等到池子排空、结果按提交序收尾），否则"同一段程序在 PTC 模式下能跑、
/// 换成原生多轮就死锁"这类差异会永远查不出来。
/// </para>
/// <para>
/// <b>三段结构，与上游一一对应，但都不再是闭包。</b>
/// 上游把调度器写在 <c>run()</c> 里（<c>pendingQueue</c> / <c>commitQueue</c> / <c>drive</c>
/// 全是闭包变量）；本仓把它们提成字段与具名方法，理由不是风格：
/// 闭包里的状态**无法被单独判据钉住**，而这个状态机的每一条规则（提交序、独占屏障、背压、
/// abandon）都各自是要付费的（§208 记过"`private` 是 per-class 不是 per-assembly"）。
/// </para>
/// <para>
/// <b>两条不变量必须一直成立。</b>
/// ① 一次子派发的结论**只 resolve 一次**（`_outcome` 是 <see cref="TaskCompletionSource{TResult}"/>，
/// 用 <c>TrySet*</c>）；② 有序阶段（记 start、<c>pre-execute</c>、<c>post-execute</c>、
/// 上下文延迟、settle 记录）**只在驱动道里跑**，任何一处挪到并发路径上都会让"策略看见的顺序"
/// 与"程序提交的顺序"分叉。
/// </para>
/// </remarks>
internal sealed class PtcRunBridge
{
    /// <summary>程序里那个命名空间名（上游 <c>global: 'tools'</c>）。</summary>
    private const string ToolsGlobal = "tools";

    /// <summary>类型化拒绝契约（上游 <c>{ name: 'ToolCallError', memberNameProperty: 'toolName' }</c>）。</summary>
    private const string BindingErrorName = "ToolCallError";

    /// <summary>成员名字段名。</summary>
    private const string BindingMemberProperty = "toolName";

    private readonly ToolRuntime _registry;
    private readonly Context _ctx;
    private readonly ToolRunContext _outer;
    private readonly PtcRuntime _runtime;
    private readonly SandboxExecutionPolicy? _policy;
    private readonly SandboxExecutionPolicy? _standingPolicy;
    private readonly string? _cwd;
    private readonly string _code;
    private readonly Optional<double?> _timeoutMs;
    private readonly int _maxParallel;

    /// <summary>这次运行自己的中止源：跟着外层信号走，并在 run 结算时**无条件**中止。</summary>
    private readonly AbortController _runController = new();

    private readonly List<PendingDispatch> _pending = [];
    private readonly List<PendingDispatch> _commit = [];
    private readonly HashSet<Task> _inflight = [];
    private readonly HashSet<Task> _logWork = [];

    private bool _exclusiveActive;
    private bool _driving;
    private Task _driverRun = Task.CompletedTask;
    private Action? _wake;
    private int _dispatches;

    /// <summary>造一台桥。</summary>
    /// <param name="registry">注册表；四个 staged 门面与派发日志瀑布都从它来。</param>
    /// <param name="ctx">注册上下文（取会话接缝、记日志）。</param>
    /// <param name="outer">外层那次 <c>run_code</c> 的运行上下文。</param>
    /// <param name="runtime">挂着的运行时。</param>
    /// <param name="policy">这次执行要交给运行时的策略；没有沙箱模式时为 <see langword="null"/>。</param>
    /// <param name="standingPolicy">常驻策略（升级前的那一份）；用来判断"模式有没有变过"。</param>
    /// <param name="cwd">程序的工作目录；无主体时为 <see langword="null"/>。</param>
    /// <param name="code">程序源码。</param>
    /// <param name="timeoutMs">这次的预算；省略表示用 provider 默认。</param>
    public PtcRunBridge(
        ToolRuntime registry,
        Context ctx,
        ToolRunContext outer,
        PtcRuntime runtime,
        SandboxExecutionPolicy? policy,
        SandboxExecutionPolicy? standingPolicy,
        string? cwd,
        string code,
        Optional<double?> timeoutMs)
    {
        _registry = registry;
        _ctx = ctx;
        _outer = outer;
        _runtime = runtime;
        _policy = policy;
        _standingPolicy = standingPolicy;
        _cwd = cwd;
        _code = code;
        _timeoutMs = timeoutMs;
        _maxParallel = registry.MaxParallelSubCalls;
    }

    /// <summary>跑一次程序，把结论交回去；程序自己失败时抛 <see cref="CodeRunFailedError"/>。</summary>
    /// <param name="callSignal">这次运行的信号。</param>
    /// <returns>程序打印的行、返回值与文件约束结论。</returns>
    /// <exception cref="CodeRunFailedError">程序的 <c>error</c> 字段在场。</exception>
    /// <remarks>
    /// <para>
    /// <b>它拿到的是 <c>calls.run</c> 合成的信号，不是外层那条。</b> 门禁与登记在上游的
    /// `execute` 里（见 <see cref="ToolRuntime"/> 的第三步），所以桥这一层不必知道
    /// <see cref="PtcCalls"/> 的存在——它只负责"用这条信号跑，并在跑完之前收敛"。
    /// </para>
    /// <para>
    /// <b>finally 里那两句的顺序是契约。</b> 先 <c>abort</c>（让在飞的孩子停下来、让排队的被
    /// abandon），再 <c>drain</c>（等它们连 <c>post-execute</c> 都收完）。反过来会留下
    /// "程序已经返回、可它的子派发还在写盘"的窗口，而那个窗口里的写入**属于一个已经结束的
    /// 回合**——下一次请求装配时读到的日志因此会多出几条晚到的记录。
    /// </para>
    /// </remarks>
    public async Task<RunCodeOutput> RunAsync(AbortSignal callSignal)
    {
        ArgumentNullException.ThrowIfNull(callSignal);

        // 上游 413–415 与 748：`addEventListener('abort', …, {once:true})` 配一句
        // `removeEventListener`。本仓的注册句柄自己就是那两格——`Dispose` 摘下它就是移除。
        using var outerAbort = callSignal.Token.Register(
            () => _runController.Abort(callSignal.Reason ?? new OperationCanceledException()));

        PtcRunResult? result = null;
        try
        {
            // 上游 `ptc.ts:711`：有主体时把"这个主体的环境"挂到**它的作用域**上回收。
            // 位置在 `runtime.run` 之前——第一次运行就要登记，否则第一次留下的环境永远没人管。
            if (_outer.Execution.Agent is { } agent)
            {
                _registry.RetainEnvironment(agent, _runtime);
            }

            result = await _runtime.RunAsync(_runtime.Resolve(Request())).ConfigureAwait(false);
        }
        finally
        {
            // `run_code settled` 是这次中止的原因：它是一句诊断，不是给模型看的。
            _runController.Abort(new InvalidOperationException("run_code settled"));
            await DrainAsync().ConfigureAwait(false);
        }

        if (result.Error is { } failure)
        {
            throw new CodeRunFailedError(FailureText(result, failure));
        }

        // §361 / C332：把「有没有返回值」显式带过去，`return null` 才不会退化成"没返回"。
        return new RunCodeOutput(result.Logs, result.Value, result.Sandbox, result.HasValue);
    }

    /// <summary>拼这次运行请求（上游 <c>runtime.resolve({...})</c> 的那个字面量）。</summary>
    /// <returns>交给运行时的请求。</returns>
    /// <remarks>
    /// <b><c>stateOwner</c> 只在"策略没被升级过"时带。</b> 上游那句是
    /// <c>exec.agent === undefined || policy?.mode !== standingPolicy?.mode ? {} : { stateOwner: exec.agent }</c>：
    /// 一次升级换掉的是文件权限，而复用旧环境的内存状态会让"新策略下的程序"看见"旧策略下
    /// 留下的变量"——那是一次真实的越权读。两个都是 <see langword="null"/> 时模式"相等"
    /// （运行时没声明沙箱模式），照带。
    /// </remarks>
    private PtcRunRequest Request()
    {
        var escalated = (_policy?.Mode) != (_standingPolicy?.Mode);
        var stateOwner = _outer.Execution.Agent is { } agent && !escalated ? agent : null;

        return new PtcRunRequest(
            Program: _code,
            Bindings:
            [
                new PtcBindingNamespace(
                    ToolsGlobal,
                    Bindings(),
                    new PtcBindingErrorClass(BindingErrorName, BindingMemberProperty)),
            ],
            StateOwner: stateOwner,
            Cwd: _cwd,
            TimeoutMs: _timeoutMs,
            SandboxPolicy: _policy,
            Signal: _runController.Signal);
    }

    /// <summary>失败文本（上游 736–740 行那一串拼接）。</summary>
    /// <param name="result">运行结论。</param>
    /// <param name="failure">结果上的失败字段。</param>
    /// <returns>整句：分类 ＋ 消息 ＋ 捕获输出 ＋ 沙箱 ＋ 升级提示。</returns>
    /// <remarks>
    /// <b>顺序与分隔符逐字照抄。</b> 判据（<c>converts a failed run into a structured isError
    /// result carrying kind, message, and captured output</c>）钉的是这一整句；模型靠它决定
    /// "改代码"还是"少要一点权限"。
    /// </remarks>
    private string FailureText(PtcRunResult result, PtcRunFailure failure)
    {
        var logsText = result.Logs.Count > 0
            ? $"\nCaptured output:\n{string.Join("\n", result.Logs)}"
            : string.Empty;

        var sandboxText = result.Sandbox is { } sandbox
            ? $"\nFile sandbox: {SandboxText(sandbox)}."
            : string.Empty;

        var guidance = result.Sandbox?.Denied == true ? RunCode.EscalationGuidance(_runtime) : string.Empty;

        return $"code run failed ({PtcFailureKinds.ToWire(failure.Kind)}): {failure.Message}"
            + logsText + sandboxText + guidance;
    }

    /// <summary>沙箱那一段（上游模板 <c>${mode}${enforcement}; denied</c>）。</summary>
    /// <param name="sandbox">结论上的沙箱字段。</param>
    /// <returns>不带前导换行与末尾句点的一段。</returns>
    private static string SandboxText(PtcRunSandbox sandbox)
    {
        var enforcement = sandbox.Enforcement is { } level ? $"; enforcement: {LevelText(level)}" : string.Empty;
        var denied = sandbox.Denied ? "; operation denied" : string.Empty;
        return $"{ModeText(sandbox.Mode)}{enforcement}{denied}";
    }

    /// <summary>沙箱模式的线上拼法。</summary>
    /// <param name="mode">模式。</param>
    /// <returns>上游那几个小写连字符词之一。</returns>
    private static string ModeText(SandboxMode mode) => mode switch
    {
        SandboxMode.ReadOnly => "read-only",
        SandboxMode.WorkspaceWrite => "workspace-write",
        SandboxMode.DangerFullAccess => "danger-full-access",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "unknown sandbox mode"),
    };

    /// <summary>执行完整度的线上拼法。</summary>
    /// <param name="level">完整度。</param>
    /// <returns>上游那个词。</returns>
    private static string LevelText(SandboxEnforcement level) => level switch
    {
        SandboxEnforcement.Full => "full",
        SandboxEnforcement.Partial => "partial",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "unknown sandbox enforcement"),
    };

    // ── 调度：一条有序驱动道 ＋ 两条队列 ────────────────────────────────────

    /// <summary>把一次派发推进队列并唤醒驱动道；返回"程序拿到的那个值"或它的拒绝。</summary>
    /// <param name="schema">这次派发的工具声明（已冻结）。</param>
    /// <param name="rawArgs">程序给的参数树。</param>
    /// <returns>工具的成功值。</returns>
    /// <exception cref="InvalidOperationException">运行已经结束（三种文案之一起）。</exception>
    /// <remarks>
    /// <para>
    /// <b>两次快照，两次独立。</b> 上游 <c>jsonNormalizeArgs</c> 把同一个值快照两次：
    /// 一次给工具（派发用），一次给日志（耐久用）。本仓的 <see cref="JsonNodes.From"/> 每次
    /// 都造新容器，于是"工具改了参数"改不动日志里那一份——判据
    /// （<c>dispatches and logs independent snapshots of the same lossless JSON value</c>）
    /// 判的就是这件事。
    /// </para>
    /// <para>
    /// <b>三种"运行已经结束"的文案是三件事</b>：开工前发现（<c>not dispatched</c>，这次调用根本
    /// 没排队）、拿到结论后才发现（<c>result discarded</c>，工具真的跑了但答案被丢弃）、
    /// 排队中被 abandon（<c>abandoned</c>，由驱动道写）。合并成一句会让"这次工具有没有副作用"
    /// 变得不可判。
    /// </para>
    /// </remarks>
    private async Task<System.Text.Json.Nodes.JsonNode?> DispatchAsync(ToolSchema schema, System.Text.Json.Nodes.JsonNode? rawArgs)
    {
        var name = schema.Name;
        if (RunOver())
        {
            throw new InvalidOperationException(
                $"run_code run is over ({ReasonText()}); {name} not dispatched");
        }

        // 两次 From：派发一份、日志一份。第一次失败就是"参数不是无损 JSON"。
        var dispatched = Norm(rawArgs);
        var logged = Norm(rawArgs);

        var n = ++_dispatches;
        var subCallId = new ToolCallId($"{_outer.CallId.Value}:ptc:{n}");
        var input = new ToolExecutionInput(
            subCallId,
            name,
            dispatched,
            _runController.Signal,
            RootCallId: _outer.RootCallId,
            Agent: _outer.Execution.Agent,
            Parent: _outer.Execution.Token,
            Schema: schema);

        var entry = new PendingDispatch(this, schema, input, logged, subCallId);
        _pending.Add(entry);
        Wakeup();
        _ = DriveAsync();

        var outcome = await entry.Outcome.Task.ConfigureAwait(false);

        if (RunOver())
        {
            throw new InvalidOperationException(
                $"run_code run is over ({ReasonText()}); {name} result discarded");
        }

        return outcome.IsError
            ? throw new InvalidOperationException(outcome.Message)
            : outcome.Value;
    }

    /// <summary>把程序给的参数树快照成一份独立的 <see cref="object"/> 形状。</summary>
    /// <param name="rawArgs">程序给的树。</param>
    /// <returns>独立的一份。</returns>
    /// <exception cref="InvalidOperationException">树里有六种 JSON 节点之外的东西。</exception>
    /// <remarks>
    /// <b>上游在这里判"是不是无损 JSON"，本仓由 <see cref="JsonNode"/> 的类型保证。</b> 那四种
    /// 喂给上游会失败的形状（<c>undefined</c>、getter 抛、Proxy、<c>BigInt</c>）在 CLR 上
    /// 构造不出 <see cref="System.Text.Json.Nodes.JsonNode"/>（`C322`）。剩下的失败面只有
    /// 手写节点，所以这一层只可能是 <see cref="JsonNodes.From"/> 那一句抛。
    /// </remarks>
    private static object? Norm(System.Text.Json.Nodes.JsonNode? rawArgs)
    {
        try
        {
            return JsonNodes.From(rawArgs);
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidOperationException(
                $"tool arguments must be lossless JSON: {error.Message}", error);
        }
    }

    /// <summary>程序里看到的那个 <c>tools</c> 对象：调用主体的可见集，除了 <c>run_code</c> 自己。</summary>
    /// <returns>按名字索引的可调用成员。</returns>
    /// <remarks>
    /// <para>
    /// <b>枚举的是**调用主体**的可见集</b>（上游 <c>registry.schemas(exec.agent)</c>）：一个受限
    /// 子代理的程序只绑得上它自己那一份工具，而全局的 <c>run_code</c> 必须被排掉——否则程序里
    /// 可以再开一个程序，而那条路径不受这次的预算与策略约束。
    /// </para>
    /// <para>
    /// <b><c>__proto__</c> 这类名字在本仓天然是普通键。</b> 上游要用 <c>Object.create(null)</c> ＋
    /// <c>defineProperty</c> 才躲开原型 setter；<see cref="Dictionary{TKey,TValue}"/> 没有原型链。
    /// 那条判据仍然要留着（照抄上游），因为它钉的是"程序能把一个叫 <c>__proto__</c> 的工具
    /// 当作普通成员调到"，而这句话在任何语言里都可能被一个"顺手加个继承表"的改动打破。
    /// </para>
    /// </remarks>
    private IReadOnlyDictionary<string, PtcBindingFunction> Bindings()
    {
        var functions = new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal);
        foreach (var schema in _registry.Schemas(_outer.Execution.Agent))
        {
            if (string.Equals(schema.Name, ToolRuntime.RunCodeName, StringComparison.Ordinal))
            {
                continue;
            }

            functions[schema.Name] = rawArgs => DispatchAsync(schema, rawArgs);
        }

        return functions;
    }

    /// <summary>运行是否已经结束（上游 <c>runOver</c>）。</summary>
    /// <returns>已结束为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>走方法而不是直接读 <c>.IsAborted</c>。</b> 上游注释写的是"abort 状态在 await 之间真的会变，
    /// 而直接读会被控制流分析收窄掉"；本仓的属性是每次都读的，没有那个问题——但保留一层
    /// 方法仍然有意义：它是**唯一的**读点，改判据（比如加"底座已死"）只需要改这里。
    /// </remarks>
    private bool RunOver() => _runController.Signal.IsAborted;

    /// <summary>中止原因的文本形式（上游 <c>String(signal.reason)</c>）。</summary>
    /// <returns>原因的字符串；没有原因时是空串。</returns>
    private string ReasonText() => _runController.Signal.Reason?.ToString() ?? string.Empty;

    /// <summary>驱动道：把有序阶段串起来，直到队列与池子同时为空。</summary>
    /// <returns>驱完之后的完成；重入时返回同一条。</returns>
    /// <remarks>
    /// <para>
    /// <b>一次循环做三件事中的一件。</b> ① 提交队列的头已经落定 ⇒ 走它的 <c>commit</c>
    /// （有序 <c>post-execute</c>）；② 派发队列有头且槽位够 ⇒ 走它的 <c>start</c>（有序
    /// <c>pre-execute</c>）；③ 否则睡到"有人落定或有人提交"为止。
    /// </para>
    /// <para>
    /// <b>唤醒用的 <see cref="TaskCompletionSource"/> 必须在看状态**之前**造。</b> 反过来会让
    /// "检查完、还没 await"之间到达的落定丢失，症状是驱动道永久睡下去——而这正是本仓在
    /// <c>Cordis.Fiber</c> 上已经付过一次代价的形状（`C320`）。
    /// </para>
    /// </remarks>
    private Task DriveAsync()
    {
        if (_driving)
        {
            return _driverRun;
        }

        _driving = true;
        _driverRun = DriveLoopAsync();
        return _driverRun;
    }

    private async Task DriveLoopAsync()
    {
        try
        {
            while (true)
            {
                var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _wake = () => signal.TrySetResult();

                if (_commit.Count > 0 && _commit[0].Settled)
                {
                    var head = _commit[0];
                    _commit.RemoveAt(0);
                    await head.CommitAsync().ConfigureAwait(false);
                    if (head.Mode == ToolExecutionMode.Exclusive)
                    {
                        // 屏障覆盖 post-execute：后面的 start 要等到独占调用**整条管线**跑完。
                        _exclusiveActive = false;
                    }

                    continue;
                }

                if (_pending.Count > 0)
                {
                    var head = _pending[0];
                    if (RunOver())
                    {
                        _pending.RemoveAt(0);
                        head.Abandon();
                        continue;
                    }

                    // 开工这一刻重新分类：排队期间注册表可能变了，而"变了之后按新的算"是
                    // 失败即独占那一条的延伸（上游注释：matching the native scheduler's
                    // lazy reclassification）。
                    var mode = head.Classify();
                    var capacity = !_exclusiveActive
                        && (mode == ToolExecutionMode.Exclusive
                            ? _inflight.Count == 0
                            : _inflight.Count < _maxParallel);
                    if (capacity)
                    {
                        if (mode == ToolExecutionMode.Exclusive)
                        {
                            _exclusiveActive = true;
                        }

                        head.Mode = mode;
                        _pending.RemoveAt(0);
                        // 先入提交队列再 start：提交游标因此看见的是**提交顺序**，
                        // 而 `settled` 翻之前谁也不会把它提交掉。
                        _commit.Add(head);
                        await head.StartAsync().ConfigureAwait(false);
                        TrackFlight(head.Flight);
                        continue;
                    }
                }

                if (_pending.Count == 0 && _commit.Count == 0 && _inflight.Count == 0)
                {
                    return;
                }

                await signal.Task.ConfigureAwait(false);
            }
        }
        finally
        {
            _driving = false;
            _wake = null;
        }
    }

    /// <summary>把一条在飞的派发记进池子，并在它完成时出池、唤醒驱动道。</summary>
    /// <param name="flight">这次派发的"环绕派发 ＋ 工具体"那一段。</param>
    /// <remarks>
    /// <para>
    /// <b>先入池再启动观察，顺序不能反。</b> 上游写 <c>head.flight.finally(…)</c> 再
    /// <c>inFlight.add(...)</c>，在 JS 里安全（<c>finally</c> 的回调永远排在微任务里）；本仓的
    /// <c>await</c> 对**已完成**的任务是同步的，于是"先观察再入池"会让出池跑在入池之前，
    /// 池子里永久留一条幽灵——驱动道再也看不到"空池"，`drainDispatches` 直接挂死。
    /// </para>
    /// <para>
    /// <b>异常不吞，记日志。</b> 与上游的一处差异（`C324`）：上游让无人观察的 Promise 拒绝冒到
    /// 进程级；本仓把 <c>Task</c> 的异常记进注册表日志，因为 .NET 里那条路要等到 GC 才显形，
    /// 而"几周后才发现某个子派发一路抛"没有诊断价值。
    /// </para>
    /// </remarks>
    private void TrackFlight(Task flight)
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _inflight.Add(settled.Task);
        _ = WatchAsync(flight, settled);
    }

    private async Task WatchAsync(Task flight, TaskCompletionSource settled)
    {
        try
        {
            await flight.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _ctx.Logger.Error(new InvalidOperationException(
                $"run_code sub-dispatch flight failed: {error.Message}", error));
        }
        finally
        {
            _inflight.Remove(settled.Task);
            settled.TrySetResult();
            Wakeup();
        }
    }

    /// <summary>叫醒驱动道（上游 <c>wakeup</c>）。</summary>
    /// <remarks><b>先把 <c>_wake</c> 摘下来再叫。</b> 否则一次唤醒会把后来的等待者也放跑，
    /// 那一轮的状态检查因此可能看见"两边都空"而提前返回。</remarks>
    private void Wakeup()
    {
        var release = _wake;
        _wake = null;
        release?.Invoke();
    }

    /// <summary>等所有子派发**落定并提交完**，再等每一条 settle 记录写完。</summary>
    /// <returns>静默之后的完成。</returns>
    /// <remarks>
    /// <b>静默的定义是"两个队列空、池子也空"。</b> 上游注释："One run reaching the
    /// empty-queues/empty-pool state is quiescence." 少了池子那一项会让一次已经启动、
    /// 还没落定的派发被漏掉——程序返回了，工具还在写盘。
    /// </remarks>
    private async Task DrainAsync()
    {
        await DriveAsync().ConfigureAwait(false);

        while (_logWork.Count > 0)
        {
            var pending = _logWork.ToArray();
            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // 上游 `Promise.allSettled`：这里只负责"等完"，不负责传话。
                _ctx.Logger.Error(new InvalidOperationException(
                    $"run_code settle record failed: {error.Message}", error));
            }
        }
    }

    /// <summary>一条排队的派发（上游 <c>PendingDispatch</c> 接口的实现）。</summary>
    /// <remarks>
    /// <b>是 class 不是 record。</b> 它有可变状态（<see cref="Flight"/>、<see cref="Settled"/>、
    /// <see cref="Mode"/>、parked 的结论），而且按**身份**进两条队列、按身份被唤醒与移除。
    /// 值相等会让"两条同参数的派发"在队列里被认成同一条（§179 记过同族的坑）。
    /// </remarks>
    private sealed class PendingDispatch(
        PtcRunBridge bridge,
        ToolSchema schema,
        ToolExecutionInput input,
        object? logged,
        ToolCallId subCallId)
    {
        /// <summary>程序的这次调用等的那一格结论。</summary>
        internal TaskCompletionSource<DispatchOutcome> Outcome { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>这次派发开工时的分类；独占调用靠它把屏障留到 <c>commit</c>。</summary>
        internal ToolExecutionMode Mode { get; set; } = ToolExecutionMode.Exclusive;

        /// <summary>结论已经 park；提交游标等的就是它。</summary>
        internal bool Settled { get; set; }

        /// <summary>"环绕派发 ＋ 工具体"那一段；<see cref="StartAsync"/> 会替换它。</summary>
        internal Task Flight { get; set; } = Task.CompletedTask;

        private Parked? _parked;

        /// <summary>有序阶段①：记 start、跑 <c>pre-execute</c>、把工具体扔进 <see cref="Flight"/>。</summary>
        /// <returns>这一段走完的完成。</returns>
        internal async Task StartAsync()
        {
            if (bridge._outer.Execution.Agent is not null)
            {
                bridge.Append("tool/ptc-dispatch-start", new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["rootCallId"] = bridge._outer.RootCallId.Value,
                    ["parentCallId"] = bridge._outer.CallId.Value,
                    ["subCallId"] = subCallId.Value,
                    ["name"] = schema.Name,
                    ["arguments"] = logged,
                });
            }

            // 有序 prepare 跑在驱动道里：下一条的 pre-execute 等这一次的解析，与原生调度一致。
            // 只有下面扔出去的那一段可以重叠。
            var prepared = await bridge._registry.PrepareStagedAsync(input).ConfigureAwait(false);
            if (prepared.Stage == ToolStage.Dispatch)
            {
                Flight = DispatchAndParkAsync(prepared.Run);
                return;
            }

            Park(new Parked(prepared.Stage, prepared.Run, prepared.Result ?? throw MissingResult()));
        }

        /// <summary>开工这一刻的并发分类。</summary>
        /// <returns>这条派发能不能与兄弟重叠。</returns>
        internal ToolExecutionMode Classify() => bridge._registry.ExecutionMode(input);

        /// <summary>运行已经结束、这条还没开工：给程序的等待一个拒绝。</summary>
        internal void Abandon() =>
            Outcome.TrySetException(new InvalidOperationException(
                $"run_code run is over ({bridge.ReasonText()}); {schema.Name} tool call abandoned"));

        /// <summary>有序阶段②：<c>post-execute</c>／收尾、上下文延迟、settle 记录、背压。</summary>
        /// <returns>这一段走完的完成。</returns>
        internal async Task CommitAsync()
        {
            if (_parked is not { } parked)
            {
                // 与上游那句 `/* v8 ignore next */` 同义：只有 `settled` 翻过才会进 commit，
                // 而翻它与 park 是同一步。
                return;
            }

            var result = parked.Stage == ToolStage.PostResult
                ? await bridge._registry.FinalizeStagedAsync(parked.Run, parked.Result).ConfigureAwait(false)
                : bridge._registry.FinishStaged(parked.Run, parked.Result);

            var parts = Parts(result);

            // 图像类内容改走"下一次请求的上下文"：程序已经拿到了它的结构化值，
            // 而模型需要**看到那张图**（渲染进工具结果会把它塞进一个已经很长的一步里）。
            if (!parts.IsError && parts.Content.Any(static block => block is ImageBlock))
            {
                bridge._outer.DeferContext(bridge.ImageContext(subCallId, parts.Content));
            }

            foreach (var context in parts.Contexts ?? [])
            {
                bridge._outer.DeferContext(context);
            }

            // 只有成功的嵌套结论才能结束这一回合（`ToolExecutionFailure` 的类型里根本没有这一格），
            // 所以一次被策略改写的失败没法透过程序停掉回合。
            if (parts.ConcludesTurn)
            {
                bridge._outer.ConcludeTurn();
            }

            Settle(result, parts);

            // 背压：每条 settle 记录都攥着一整条结论，池子上限因此也是"滞留结果"的上限。
            // 超过上限就**在有序道里**等，于是后面的子调用起不来，待写 I/O 不会无界增长。
            while (bridge._logWork.Count > bridge._maxParallel)
            {
                await Task.WhenAny(bridge._logWork).ConfigureAwait(false);
            }
        }

        private async Task DispatchAndParkAsync(ToolRunContext run)
        {
            var dispatched = await bridge._registry.DispatchStagedAsync(run).ConfigureAwait(false);
            Park(new Parked(dispatched.Stage, dispatched.Run, dispatched.Result ?? throw MissingResult()));
        }

        private void Park(Parked parked)
        {
            _parked = parked;
            Settled = true;
            bridge.Wakeup();
        }

        /// <summary>把结论交给程序，并启动那条**不挡它**的耐久记录。</summary>
        /// <param name="result">落定的结论。</param>
        /// <param name="parts">已经拆开的那几格。</param>
        /// <remarks>
        /// <b>先给程序值、再记账。</b> 一个慢的日志后端不该占住一个派发槽位——上游把这句话写在
        /// <c>settle</c> 的注释里，而它是 PTC 相对"多轮工具调用"的核心好处之一。
        /// </remarks>
        private void Settle(ToolExecutionResult result, ResultParts parts)
        {
            var value = parts.IsError ? null : JsonNodes.To(parts.Value);
            Outcome.TrySetResult(new DispatchOutcome(
                parts.IsError,
                value,
                parts.IsError ? parts.Message : null));

            if (bridge._outer.Execution.Agent is null)
            {
                return;
            }

            bridge.TrackLogWork(bridge.RecordAsync(
                subCallId,
                schema.Name,
                logged,
                result,
                parts));
        }
    }

    /// <summary>一条已经定下、等着按提交序收尾的结论。</summary>
    /// <param name="Stage">这一条该走哪一段。</param>
    /// <param name="Run">这次执行的运行上下文。</param>
    /// <param name="Result">已定的结论。</param>
    private sealed record Parked(ToolStage Stage, ToolRunContext Run, ToolExecutionResult Result);

    /// <summary>一条结论摊开之后的几格（联合上取不到的成员，这里统一取一次）。</summary>
    /// <param name="IsError">是不是失败。</param>
    /// <param name="Value">成功值；失败时为空。</param>
    /// <param name="Message">失败消息；成功时为空。</param>
    /// <param name="Content">面向上模型的内容。</param>
    /// <param name="Meta">工具私有的呈现载荷。</param>
    /// <param name="Contexts">要附到下一次请求上的上下文。</param>
    /// <param name="ConcludesTurn">要不要在提交这批之后停下。</param>
    private readonly record struct ResultParts(
        bool IsError,
        object? Value,
        string? Message,
        IReadOnlyList<ContentBlock> Content,
        object? Meta,
        IReadOnlyList<UserMessage>? Contexts,
        bool ConcludesTurn);

    private static ResultParts Parts(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Success success => new ResultParts(
            false, success.Value, null, success.Content, success.Meta, success.AdditionalContexts, success.ConcludesTurn),

        ToolExecutionResult.Failure failure => new ResultParts(
            true, null, failure.Error.Message, failure.Content, failure.Meta, failure.AdditionalContexts, false),

        _ => throw new InvalidOperationException("unknown tool execution result case"),
    };

    // ── 耐久记录 ────────────────────────────────────────────────────────────

    /// <summary>写一条子派发的耐久记录（上游 <c>settle</c> 里那段 <c>logWork</c>）。</summary>
    /// <param name="subCallId">子调用 id。</param>
    /// <param name="name">工具名。</param>
    /// <param name="logged">这次派发**自己那一份**参数快照。</param>
    /// <param name="result">落定的结论。</param>
    /// <param name="parts">摊开之后的几格。</param>
    /// <returns>写完的完成。</returns>
    /// <remarks>
    /// <b>内容先过 <c>tools/ptc-dispatch-log</c> 瀑布，再落盘。</b> 监听器可以把重内容换成
    /// 预览＋定位指针（spill 就这么干）；改的是**日志里那一份**，程序与模型看到的都不动。
    /// 瀑布自己收敛（坏监听器退回原内容），所以这里不会因为一次监听器抛错就不落盘。
    /// </remarks>
    private async Task RecordAsync(
        ToolCallId subCallId,
        string name,
        object? logged,
        ToolExecutionResult result,
        ResultParts parts)
    {
        var shaped = await _registry.ShapeDispatchLogAsync(new PtcDispatchLog(
            _outer.Execution,
            subCallId,
            name,
            parts.IsError,
            parts.Content,
            _outer.Execution.Agent)).ConfigureAwait(false);

        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["rootCallId"] = _outer.RootCallId.Value,
            ["parentCallId"] = _outer.CallId.Value,
            ["subCallId"] = subCallId.Value,
            ["name"] = name,
            ["arguments"] = logged,
            ["isError"] = parts.IsError,
            ["content"] = ContentJson(shaped),
        };

        if (parts.IsError && result.Value is ToolExecutionResult.Failure failure && failure.Error.Info is { } info)
        {
            data["error"] = ErrorJson(info);
        }

        if (parts.Meta is { } meta)
        {
            data["meta"] = meta;
        }

        Append("tool/ptc-dispatch", data);
    }

    private void TrackLogWork(Task task)
    {
        _logWork.Add(task);
        _ = task.ContinueWith(
            _ => _logWork.Remove(task),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>把一条结论的内容块摊成能进日志的 JSON 树（`C326`）。</summary>
    /// <param name="content">渲染之后的模型内容。</param>
    /// <returns>一个列表，逐块是上游那个形状。</returns>
    /// <remarks>
    /// <para>
    /// <b>上游不需要这一步，本仓需要。</b> JS 里内容块本来就是普通对象，<c>session.append</c> 直接收；
    /// 本仓的 <see cref="ContentBlock"/> 是封闭的联合（记录），而
    /// <c>UnknownSessionEvent.Data</c> 那条无类型出口要求整棵是 JSON 树
    /// （<c>JsonSerializable.Validate</c>），于是这里必须摊一次。
    /// </para>
    /// <para>
    /// <b>字段名逐字照 <c>Dsh.Session.Json</c> 的编码器抄。</b> 那是写盘的唯一权威
    /// （<c>MessageJson.EncodeBlock</c>）；这里抄错一个键，症状是**同一批内容块经过
    /// <c>tool/result</c> 与经过 <c>tool/ptc-dispatch</c> 之后形状不同**，而回放时才显形。
    /// 两份实现的分岔面由这一条 remarks 标出来：等 `tool/ptc-dispatch` 有了具名事件类，
    /// 这一份就该删掉（§216 的缺口表里记着）。
    /// </para>
    /// </remarks>
    private static List<object?> ContentJson(IReadOnlyList<ContentBlock> content) =>
    [
        .. content.Select(static block => (object?)BlockJson(block)),
    ];

    private static Dictionary<string, object?> BlockJson(ContentBlock block) => block switch
    {
        TextBlock text => Obj(("type", text.Type), ("text", text.Text)),
        ReasoningBlock reasoning => Obj(("type", reasoning.Type), ("text", reasoning.Text)),

        ImageBlock image => image.Offloaded
            ? Obj(
                ("type", image.Type),
                ("attachment", ImageJson(image.Attachment)),
                ("offloaded", true))
            : Obj(("type", image.Type), ("attachment", ImageJson(image.Attachment))),

        FileBlock file => Obj(
            ("type", file.Type),
            ("attachment", Obj(
                ("attachmentId", file.Attachment.AttachmentId.Value),
                ("name", file.Attachment.Name),
                ("bytes", file.Attachment.Bytes)))),

        ToolCallBlock call => Obj(
            ("type", call.Type),
            ("id", call.Id.Value),
            ("name", call.Name),
            ("arguments", call.Arguments)),

        ToolAdditionBlock addition => Obj(("type", addition.Type), ("toolName", addition.ToolName)),
        ToolRemovalBlock removal => Obj(("type", removal.Type), ("toolName", removal.ToolName)),

        _ => throw new InvalidOperationException(
            $"content block type \"{block.Type}\" has no log encoding"),
    };

    private static Dictionary<string, object?> ImageJson(ImageAttachmentRef attachment)
    {
        var json = Obj(
            ("attachmentId", attachment.AttachmentId.Value),
            ("mediaType", attachment.MediaType.ToWire()),
            ("bytes", attachment.Bytes),
            ("width", (long)attachment.Width),
            ("height", (long)attachment.Height));

        if (attachment.Name is { } name)
        {
            json["name"] = name;
        }

        if (attachment.OriginalDimensions is { } original)
        {
            json["originalDimensions"] = Obj(
                ("width", (long)original.Width),
                ("height", (long)original.Height));
        }

        return json;
    }

    /// <summary>失败身份那三格（上游 <c>result.error.info</c>）。</summary>
    /// <param name="info">工具给出的错误身份。</param>
    /// <returns><c>{name, code}</c>，理由在场时多一格。</returns>
    private static Dictionary<string, object?> ErrorJson(ToolErrorInfo info)
    {
        var json = Obj(("name", info.Name), ("code", info.Code));
        if (info.Reason is { } reason)
        {
            json["reason"] = reason;
        }

        return json;
    }

    private static Dictionary<string, object?> Obj(params (string Key, object? Value)[] entries)
    {
        var json = new Dictionary<string, object?>(entries.Length, StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            json[key] = value;
        }

        return json;
    }

    /// <summary>往调用主体的会话里追加一条记录。</summary>
    /// <param name="type">事件类型。</param>
    /// <param name="data">载荷。</param>
    /// <exception cref="InvalidOperationException">有主体而部署里没有会话接缝。</exception>
    /// <remarks>
    /// <b>只写 <c>Ignorable</c> 为假的普通事件。</b> 这两条（<c>tool/ptc-dispatch</c> /
    /// <c>-start</c>）在 <c>KnownSessionEventTypes</c> 里，读一方认得它们；标成可忽略会让
    /// 一份"缺了这些记录的日志"被静默读成一个正常的会话。
    /// </remarks>
    private void Append(string type, object? data)
    {
        if (_outer.Execution.Agent is not { } agent)
        {
            return;
        }

        SessionOf(agent).Append(new UnknownSessionEvent(type, data));
    }

    private Session SessionOf(object agent) =>
        _ctx.Get<IAgentSessionSeam>(ToolRuntime.AgentSessionServiceName, strict: false) is { } seam
            ? seam.SessionOf(agent)
            : throw new InvalidOperationException("dsh-tools: run_code with an Agent requires agentSession");

    /// <summary>一条带 <c>ptc-mode</c> 来源的用户消息：图像类内容走这一条进下一次请求。</summary>
    /// <param name="subCallId">子调用 id（当消息 id 用）。</param>
    /// <param name="content">这次子调用的完整内容。</param>
    /// <returns>可以延迟的上下文。</returns>
    /// <remarks>
    /// <b><c>ptc-mode</c> 在本仓是不透明来源（`C236` 一族）。</b> <c>Dsh.Ai</c> 只建了那几种有
    /// 消费者的具名来源，其余一律走 <see cref="OpaqueMessageSource"/> 保原文。写这一条时把
    /// <c>{"kind":"ptc-mode"}</c> 原样带上，于是读回来的形状与上游写下的那份一致。
    /// </remarks>
    private UserMessage ImageContext(ToolCallId subCallId, IReadOnlyList<ContentBlock> content) =>
        new(
            new MessageId($"ptc:{subCallId.Value}"),
            content,
            new OpaqueMessageSource("ptc-mode", "{\"kind\":\"ptc-mode\"}"));

    /// <summary>一条派发等到的结论。</summary>
    /// <param name="IsError">是不是失败。</param>
    /// <param name="Value">成功值（已换成程序那一侧的树）。</param>
    /// <param name="Message">失败消息；成功时为空。</param>
    private readonly record struct DispatchOutcome(bool IsError, System.Text.Json.Nodes.JsonNode? Value, string? Message);

    private static InvalidOperationException MissingResult() =>
        new("the staged tool pipeline reported a settled step without a result");
}
