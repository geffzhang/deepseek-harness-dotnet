namespace Dsh.AgentLoop;

using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Tools;

/// <summary>调度一个助手步里的工具调用（上游 <c>tool-calls.ts</c> 的 <c>executeToolCalls</c>）。</summary>
/// <remarks>
/// <para>
/// <b>三条互相独立、但必须同时成立的性质。</b> ① **分组**：互斥调用（写文件、跑命令）把模型给的
/// 顺序切成屏障，并行安全的调用则可重叠，而重叠的上限来自配置；② **顺序**：派发可以乱序完成，
/// 但"写回日志的结果"与"交给策略的顺序"**必须按模型给的顺序**；③ **静默**：取消或内部失败之后
/// 不再启动新的调用，已经开始的要收干，而**每一条没跑的调用也要有一条结果**——否则重放时
/// 那条调用永远悬着。
/// </para>
/// <para>
/// <b>"重分类"是这一层最容易被写错的一格。</b> 一个互斥调用可以在执行期间**替换掉某个工具**
/// （子代理注册表就是这样长的工具），于是排在它后面、原本并行安全的调用可能已经变成互斥。
/// 上游因此把并发许可的读取放在**每次启动之前**，而不是整批开始时读一次。
/// </para>
/// <para>
/// <b>它不读环境，参数全是显式的。</b> 上游从 <c>ctx</c> 上取三样东西（发起代理、它的会话、
/// 配置上限），本仓没有那个环境层可依赖——<c>Dsh.Agent</c> 也不在这条引用链上——于是会话、
/// 代理作用域键与上限都由调用方交进来。三个都是必填：默认值会让"忘了传代理"变成
/// "以匿名身份跑工具"（§231 同一族）。
/// </para>
/// </remarks>
public sealed class ToolCallScheduler
{
    private readonly IToolSchedulerSeam _seam;
    private readonly Session _session;
    private readonly object? _agent;
    private readonly Func<int> _maxParallel;

    /// <summary>造一个调度器。</summary>
    /// <param name="seam">工具运行时的调度门面。</param>
    /// <param name="session">写 <c>tool/call</c> 与 <c>tool/result</c> 的会话。</param>
    /// <param name="agent">发起这次批量的代理（作用域键）；嵌进每一次 <see cref="ToolExecutionInput"/>。</param>
    /// <param name="maxParallelToolCalls">并行上限的读取器（**每组读一次**，配置可以在批之间变）。</param>
    /// <exception cref="ArgumentNullException">任一必填参数为 <see langword="null"/>。</exception>
    public ToolCallScheduler(
        IToolSchedulerSeam seam,
        Session session,
        object? agent,
        Func<int> maxParallelToolCalls)
    {
        ArgumentNullException.ThrowIfNull(seam);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(maxParallelToolCalls);

        _seam = seam;
        _session = session;
        _agent = agent;
        _maxParallel = maxParallelToolCalls;
    }

    /// <summary>跑完一整个助手步的工具调用。</summary>
    /// <param name="turn">当前回合号。</param>
    /// <param name="step">当前步号。</param>
    /// <param name="toolCalls">模型给的调用，**按模型顺序**。</param>
    /// <param name="signal">这一步共享的取消信号。</param>
    /// <param name="acceptContext">收下"要附到下一次请求上的上下文"。</param>
    /// <returns>这批调用里有没有一条要求结束回合（上游 <c>{ concluded }</c>）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="toolCalls"/>／<paramref name="signal"/> 或 <paramref name="acceptContext"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>写回顺序与派发顺序是两件事。</b> 返回值只说"要不要结束回合"；结果的落盘顺序由
    /// 下面的"提交游标"决定——它只沿**连续的**模型位次前进。
    /// </remarks>
    public async Task<bool> ExecuteAsync(
        long turn,
        long step,
        IReadOnlyList<ToolCallBlock> toolCalls,
        AbortSignal signal,
        Action<UserMessage> acceptContext)
    {
        ArgumentNullException.ThrowIfNull(toolCalls);
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(acceptContext);

        // 输入逐个独立：`tools/execute` 的包装器可以替换掉 `exec.Signal`，共用一份会互相污染。
        var planned = toolCalls
            .Select(block => new PlannedCall(
                block,
                new ToolExecutionInput(
                    block.Id,
                    block.Name,
                    ParseArguments(block.Arguments),
                    signal,
                    Agent: _agent,
                    // 观测策略的 owner 要的是**会话**这个稳定身份，
                    // 而调度器手里正好有它（不必绕 agentSession 接缝再取一遍）。
                    AgentSession: _session)))
            .ToArray();

        var next = 0;
        var concluded = false;
        while (next < planned.Length)
        {
            // **先分类、再决定这一组到哪**：上一次提交之后注册表可能已经变了。
            var first = planned[next];
            var mode = _seam.ExecutionMode(first.Exec);
            IReadOnlyList<PlannedCall> group = mode == ToolExecutionMode.Parallel
                ? planned[next..]
                : [first];
            var outcome = await RunGroupAsync(turn, step, group, mode, signal, acceptContext)
                .ConfigureAwait(false);
            next += outcome.Consumed;
            concluded |= outcome.Concluded;
            if (outcome.Aborted)
            {
                // 剩下的调用一条都不跑，但**每一条都要有一条结果**。
                foreach (var call in planned[next..])
                {
                    AppendSkippedToolCall(turn, step, call.Block);
                }

                return concluded;
            }
        }

        return concluded;
    }

    /// <summary>解析模型给的参数：空的当 <c>{}</c>，解析不了的原样当文本。</summary>
    /// <param name="raw">模型产出的原始 JSON 字符串。</param>
    /// <returns>参数值。</returns>
    /// <remarks>
    /// <para>
    /// <b>"解析失败"不是"参数错误"。</b> 上游把原文交给工具，由工具自己的 schema 去拒——
    /// 在这里换成一个空的 <c>{}</c> 会让一条坏 JSON 变成"这个工具没收到参数"，而工具很可能
    /// 给它在代码里补一个默认值，于是模型永远学不到自己写错了。
    /// </para>
    /// <para>
    /// <b>解析出来的树要换向成注册表那侧的形状，不能把 <see cref="JsonNode"/> 直接交出去。</b>
    /// 上游只有一种表示（<c>JSON.parse</c> 给的就是普通对象），本仓有两种（`C322`）：
    /// <see cref="ToolExecution.Arguments"/> 是 <see cref="object"/>（字典／列表／标量），
    /// 而 <see cref="JsonValues.TrySnapshot"/> 把 <see cref="JsonNode"/> 当**叶子**原样放行。
    /// 于是直接交出树会让"参数校验"看到一个不是字典的值——<c>DefineTool</c> 的第一句话就是
    /// <c>must be an object</c>，任何带参工具都会在第一次真实调用时失败。
    /// </para>
    /// </remarks>
    private static object? ParseArguments(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        try
        {
            return JsonNodes.From(JsonNode.Parse(raw));
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    /// <summary>跑一个屏障或一个并行池，返回这一组消费了几个模型位次。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="group">这一组的调用（屏障只有一个）。</param>
    /// <param name="mode">这一组的并发许可。</param>
    /// <param name="signal">取消信号。</param>
    /// <param name="acceptContext">上下文接收器。</param>
    /// <returns>这一组的结局。</returns>
    /// <exception cref="Exception">调度器内部失败（已经收干所有派发之后抛第一个）。</exception>
    private async Task<GroupOutcome> RunGroupAsync(
        long turn,
        long step,
        IReadOnlyList<PlannedCall> group,
        ToolExecutionMode mode,
        AbortSignal signal,
        Action<UserMessage> acceptContext)
    {
        var cap = _maxParallel();
        var slots = new Slot?[group.Count];

        // 已经启动的位次留着它的 `tool/call` 序号，结果要引用它。
        var callSeqs = new SessionSeq[group.Count];
        var nextToStart = 0;
        var committed = 0;
        var started = 0;
        var aborted = signal.IsAborted;
        var concluded = false;
        Exception? schedulerFailure = null;

        void ThrowSchedulerFailure()
        {
            if (schedulerFailure is not null)
            {
                ExceptionDispatchInfo.Capture(schedulerFailure).Throw();
            }
        }

        // 提交游标只沿**连续的**模型位次前进：后完成的那条要等前面的落盘。
        async Task CommitReadyAsync()
        {
            while (committed < group.Count)
            {
                if (slots[committed] is not { } slot)
                {
                    break;
                }

                var call = group[committed];
                var result = slot.NeedsPost
                    ? await _seam.FinalizeAsync(slot.Exec, slot.Result).ConfigureAwait(false)
                    : _seam.Finish(slot.Exec, slot.Result);

                AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);
                foreach (var context in ToolOutcomes.ContextsOf(result) ?? [])
                {
                    acceptContext(context);
                }

                concluded |= ConcludesTurnOf(result);
                committed++;
            }
        }

        var inFlight = new Dictionary<int, Task<int>>();

        async Task StartCallAsync(int index)
        {
            var call = group[index];
            callSeqs[index] = AppendToolCall(turn, step, call.Block);
            started++;

            var prepared = await _seam.PrepareAsync(call.Exec).ConfigureAwait(false);
            ThrowSchedulerFailure();
            switch (prepared)
            {
                case ToolSchedulerStep.Dispatch dispatch:
                    inFlight[index] = DispatchAsync(index, dispatch.Run);
                    break;

                case ToolSchedulerStep.PostResult post:
                    slots[index] = new Slot(post.Run, post.Result, NeedsPost: true);
                    break;

                case ToolSchedulerStep.FinalResult final:
                    slots[index] = new Slot(final.Run, final.Result, NeedsPost: false);
                    break;

                default:
                    throw new InvalidOperationException("tool-call scheduler: unknown prepare step");
            }
        }

        // 派发那一段的失败**不抛给自己**，只记下第一个：上游那两条 `.then(ok, err => ...)`
        // 把失败折成"这一位次的结论没落定"，由驱动道统一收干。
        async Task<int> DispatchAsync(int index, ToolRunContext run)
        {
            try
            {
                var dispatched = await _seam.DispatchAsync(run).ConfigureAwait(false);
                switch (dispatched)
                {
                    case ToolSchedulerStep.PostResult post:
                        slots[index] = new Slot(post.Run, post.Result, NeedsPost: true);
                        break;

                    case ToolSchedulerStep.FinalResult final:
                        slots[index] = new Slot(final.Run, final.Result, NeedsPost: false);
                        break;

                    default:
                        schedulerFailure ??= new InvalidOperationException(
                            "tool-call scheduler: dispatch settled without a result");
                        break;
                }
            }
            catch (Exception error)
            {
                schedulerFailure ??= error;
            }

            return index;
        }

        async Task FillPoolAsync()
        {
            while (!aborted && nextToStart < group.Count && inFlight.Count < cap)
            {
                // **每次启动前重分类**：上一次提交之后注册表可能已经变了。
                var nextCall = group[nextToStart];
                if (nextToStart > 0
                    && mode == ToolExecutionMode.Parallel
                    && _seam.ExecutionMode(nextCall.Exec) != ToolExecutionMode.Parallel)
                {
                    break;
                }

                await StartCallAsync(nextToStart).ConfigureAwait(false);
                nextToStart++;
                ThrowSchedulerFailure();
                await CommitReadyAsync().ConfigureAwait(false);
                ThrowSchedulerFailure();

                // 取消可能在这两步里到达（pre-execute 也可以 await）。
                if (signal.IsAborted)
                {
                    aborted = true;
                }
            }
        }

        try
        {
            await FillPoolAsync().ConfigureAwait(false);
            while (inFlight.Count > 0)
            {
                var finished = await Task.WhenAny(inFlight.Values).ConfigureAwait(false);
                var settledIndex = await finished.ConfigureAwait(false);
                _ = inFlight.Remove(settledIndex);
                ThrowSchedulerFailure();
                await CommitReadyAsync().ConfigureAwait(false);
                ThrowSchedulerFailure();

                // 取消可能在某次提交或工具体里到达。
                if (signal.IsAborted)
                {
                    aborted = true;
                }

                await FillPoolAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            schedulerFailure ??= error;

            // 已经派发的一律收干再抛：留下一个还在跑的子派发会让它的结论落进下一条日志。
            await Task.WhenAll(inFlight.Values).ConfigureAwait(false);
            ExceptionDispatchInfo.Capture(schedulerFailure).Throw();
        }

        if (aborted)
        {
            // 已启动的结论先落盘，然后每一条没启动的补一条有序的合成结果。
            for (var index = started; index < group.Count; index++)
            {
                AppendSkippedToolCall(turn, step, group[index].Block);
            }

            return new GroupOutcome(group.Count, Aborted: true, concluded);
        }

        if (committed != started)
        {
            throw new InvalidOperationException("tool-call scheduler: uncommitted settled calls");
        }

        return new GroupOutcome(started, Aborted: false, concluded);
    }

    /// <summary>取消之后补一条"还没派发就被取消"的调用 ＋ 结果（重放仍然有效）。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="block">被跳过的调用。</param>
    private void AppendSkippedToolCall(long turn, long step, ToolCallBlock block)
    {
        var callSeq = AppendToolCall(turn, step, block);
        AppendToolResult(turn, step, block, ToolOutcomes.AbortedBeforeDispatch(), callSeq);
    }

    /// <summary>追加一条调用，并返回它的结果必须引用的序号。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="block">模型给的调用。</param>
    /// <returns>这条事件的序号。</returns>
    private SessionSeq AppendToolCall(long turn, long step, ToolCallBlock block) =>
        _session.Append(new ToolCallEvent(turn, step, block.Id, block.Name, block.Arguments)).Seq;

    /// <summary>按模型顺序追加一条结果，并指回它的调用事件。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="block">模型给的调用。</param>
    /// <param name="result">规范化之后的结论。</param>
    /// <param name="callSeq">对应 <c>tool/call</c> 的序号。</param>
    private void AppendToolResult(
        long turn,
        long step,
        ToolCallBlock block,
        ToolExecutionResult result,
        SessionSeq callSeq)
    {
        var message = Messages.CreateToolResultMessage(
            block.Id,
            ToolOutcomes.ContentOf(result),
            result is ToolExecutionResult.Failure);

        _session.Append(new ToolResultEvent(
            turn,
            step,
            message,
            ErrorOf(result),
            MetaOf(result))
        {
            SurfaceOp = SurfaceOp.Append,
            SourceEventSeqs = [callSeq],
        });
    }

    /// <summary>结论里的机器可路由身份（上游 <c>result.error?.info</c>）。</summary>
    /// <param name="result">结论。</param>
    /// <returns>错误身份；成功时为 <see langword="null"/>。</returns>
    private static ToolResultError? ErrorOf(ToolExecutionResult result) => result switch
    {
        ToolExecutionResult.Failure { Error.Info: { } info } => new ToolResultError(info.Name, info.Code, info.Reason),
        _ => null,
    };

    /// <summary>结论里的呈现载荷（上游 <c>result.meta</c>）。</summary>
    /// <param name="result">结论。</param>
    /// <returns>呈现载荷；没有时为 <see langword="null"/>。</returns>
    private static object? MetaOf(ToolExecutionResult result) => result switch
    {
        ToolExecutionResult.Success success => success.Meta,
        ToolExecutionResult.Failure failure => failure.Meta,
        _ => null,
    };

    /// <summary>这条结论要不要求结束回合（失败没有这一格，等价于 <see langword="false"/>）。</summary>
    /// <param name="result">结论。</param>
    /// <returns>是否要求结束回合。</returns>
    private static bool ConcludesTurnOf(ToolExecutionResult result) => result switch
    {
        ToolExecutionResult.Success success => success.ConcludesTurn,
        _ => false,
    };

    /// <summary>一个解析完参数、可以调度的调用。</summary>
    /// <param name="Block">模型给的那块。</param>
    /// <param name="Exec">交给运行时的输入。</param>
    private sealed record PlannedCall(ToolCallBlock Block, ToolExecutionInput Exec);

    /// <summary>已落定、等按模型顺序收尾的一位次。</summary>
    /// <param name="Exec">运行上下文。</param>
    /// <param name="Result">派发段定下的结论。</param>
    /// <param name="NeedsPost">策略还看不看得见（要走 <c>post-execute</c>）。</param>
    private sealed record Slot(ToolRunContext Exec, ToolExecutionResult Result, bool NeedsPost);

    /// <summary>一个组的结局。</summary>
    /// <param name="Consumed">消费了几个模型位次（取消时是整组）。</param>
    /// <param name="Aborted">这一组是不是因为取消而收的。</param>
    /// <param name="Concluded">有没有哪条结论要求结束回合。</param>
    private sealed record GroupOutcome(int Consumed, bool Aborted, bool Concluded);
}
