namespace Dsh.AgentLoop.Tests;

using System.Globalization;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 五个协作边界在显式 <c>turn signal</c> 上收成同一个中止回合
/// （上游 <c>packages/core/agent-loop/tests/cancel.spec.ts:1080</c> 的
/// <c>it.each(['pre-step','system-prompt','request','stopping','tool'])</c>，真入口三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§428 按 §198 不照抄 §427 尾换族清单。</b>
/// 逐格重判后 §427 尾四个候选都站不住：<c>transport.spec.ts</c> 余 2 是 JS 裸抛值永久形状差（§410）；
/// <c>core/agent-loop/resume.spec.ts</c> 的 <c>:979</c> 两档与 <c>:776</c>／<c>:811</c>／<c>:866</c>
/// 已由 §306／§308／§252 收口；<c>tool-calls.spec.ts:725</c> 换落点被
/// <c>StepStreamingTests.PreservesTheStreamFailureWhenItsDurableSettlementIsRejected</c>
/// 一比一判过（两条 <c>InnerExceptions</c>、<c>agent/error</c> 恰好一条）；
/// <c>:749</c>／<c>wait.spec.ts</c>／<c>shutdown.spec.ts</c> 需 <c>subagents</c> 服务本体，
/// <c>system-prompt-admission.spec.ts</c> 需 <c>installModelSelection</c>／<c>deferLoading</c>。
/// 本片按「属性组合 ≠ 固定单点」回头量 <c>cancel.spec.ts:1080</c>：本仓只有
/// <c>PreStepAssemblyAbortTests.ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision</c>
/// 落了 <b>pre-step 单档</b>，其余四档零命中 ⇒ 典型「只判一档就假绿」。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>PreStepAssemblyAbortTests</c> 三条只挂 <c>agent/pre-step</c> 一个窗口，
/// 判「放行后不许开步」；本片三条挂在 <b>request／turn-stopping／tool</b> 三个不同阶段，
/// 判「阶段无关地收成同一个显式中止原因」＋逐位对比三档落盘形状。
/// ② <c>LateRetryCancellationTests</c>／<c>AbortedFinishEntryChainTests</c> 判的是恢复瀑布与
/// <c>finish.kind === 'aborted'</c> 两档入口，不挂协作边界闸门。
/// ③ <c>AbortedToolBatchContextsTests</c> 判中止批次的上下文停泊，不是「工具体自己挂住时拿到哪条信号」。
/// ④ <c>TurnBoundaryFailsafeTests</c>／<c>PreCommitSettlementVetoTests</c> 判否决与终态收口，
/// 不发 <c>Cancel(new UserAgentCancel())</c>。
/// ⇒ <b>「pre-step 单档判过 ≠ 五档属性组合判过」</b>、
/// <b>「取消终局判过 ≠ 显式信号真的递到每个协作边界判过」</b>。
/// </para>
/// <para>
/// <b>⚠️ 形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游把闸门挂在 <c>system-prompt/assemble</c> 的 <c>async</c> 监听器里；本仓
/// <c>SystemPrompt.Assemble</c> 是<b>同步</b>瀑布（§262／<c>C246</c> 已登记），
/// 同步阻塞会占住驱动线程 ⇒ 这一档不硬挂闸门，改钉它唯一能观察的等价后果：
/// <c>AssembleContext.Signal</c> 在场、<c>CanBeCanceled</c>、与各边界载荷是
/// <b>同一个 <c>CancellationToken</c></b>、取消后 <c>IsCancellationRequested</c> 置位
/// （上游 <c>if (context.signal === undefined) throw</c> 的等价物）。
/// 上游 <c>exec.signal</c> 必有 ⇒ 本仓 <c>ToolRunContext.Signal</c> 是 <c>AbortSignal</c>，
/// 改钉「取消后 <c>IsAborted</c> 为真」，不比类型、不比引用。
/// <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c> ＋有界等待（§254）。
/// </para>
/// <para>
/// <b>⚠️ 造情形手段必须有牙齿（§305／§427 沉淀③）：</b>每条判据都先钉
/// 「闸门恰好命中一次」「取消前 <c>idle</c> 未完成」「载荷信号取消前未置位、取消后已置位」，
/// 否则「整条循环被废掉」或「拿一个没取消的世界冒充」都能全绿。
/// 三档逐位形状表来自 §428 临时探针实测，是独立于生产代码的 oracle。
/// </para>
/// </remarks>
public sealed class CooperativeBoundaryCancellationTests
{
    /// <summary>本片真正新增的三个可异步挂住的协作边界。</summary>
    private static readonly string[] HeldStages = ["request", "stopping", "tool"];

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务（与 §276／§427 同形的真入口）。</summary>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>一个被挂住的协作边界，连同取消前后逐时点读数。</summary>
    private sealed record HeldResult(
        string Stage,
        DriverStack Stack,
        int GateHits,
        bool IdleBeforeCancel,
        bool SignalBeforeCancel,
        bool SignalAfterCancel,
        bool ToolSignalAfterCancel,
        CancellationToken BoundaryToken,
        CancellationToken? AssembleToken,
        int AssembleCalls,
        List<AgentErrorPayload> Errors);

    /// <summary>
    /// 三个新档各挂一个异步闸门，取消后收成同一个显式用户中止；
    /// 已经由 §PreStepAssemblyAbortTests 判过的 <c>pre-step</c> 档作正对照，不虚增报数。
    /// </summary>
    [Fact]
    public async Task EveryHeldCooperativeBoundarySettlesFromTheExplicitUserCancel()
    {
        var shapes = new List<string>();
        foreach (var stage in HeldStages)
        {
            var held = await HeldAsync(stage);

            Assert.Equal(1, held.GateHits);
            Assert.False(held.IdleBeforeCancel, stage + "：闸门未放行时活动不该已经收敛");
            Assert.False(held.SignalBeforeCancel, stage + "：取消前载荷信号不该已置位");
            Assert.True(held.SignalAfterCancel, stage + "：取消后载荷信号应置位");

            var end = Assert.Single(held.Stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
            Assert.Equal(new AbortedTurnEnd(new UserAgentCancel()), end.Reason);
            Assert.Equal(AgentStatus.Idle, held.Stack.Agent.Status);
            shapes.Add(stage + ":" + end.Reason.GetType().Name + ":" + held.Stack.Agent.Status);
        }

        Assert.Equal(
            [
                "request:AbortedTurnEnd:Idle",
                "stopping:AbortedTurnEnd:Idle",
                "tool:AbortedTurnEnd:Idle",
            ],
            shapes);

        // 正对照：上游 it.each 的第一档本仓已落单档判据；在同一世界再跑一遍，
        // 证明四个协作边界共用同一条收口规则（这一格不单独报数）。
        var known = await HeldAsync("pre-step");
        Assert.Equal(1, known.GateHits);
        Assert.Equal(
            new AbortedTurnEnd(new UserAgentCancel()),
            Assert.Single(known.Stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
    }

    /// <summary>显式回合信号真的递到每个协作边界与提示词装配上下文。</summary>
    [Fact]
    public async Task TheExplicitTurnSignalReachesEveryBoundaryAndTheAssemblyContext()
    {
        foreach (var stage in HeldStages)
        {
            var held = await HeldAsync(stage);

            Assert.Equal(1, held.AssembleCalls);
            Assert.True(held.AssembleToken.HasValue, stage + "：装配上下文应带回合信号");
            Assert.True(held.AssembleToken!.Value.CanBeCanceled, stage + "：装配信号应可取消");

            // 上游 `if (context.signal === undefined) throw` 的等价后果：
            // 装配上下文与各边界载荷拿到的是同一个回合 token，不是另造一条永不取消的信号。
            if (stage != "tool")
            {
                Assert.True(held.BoundaryToken.CanBeCanceled, stage + "：边界信号应可取消");
                Assert.Equal(held.BoundaryToken, held.AssembleToken.Value);
            }

            Assert.True(held.AssembleToken.Value.IsCancellationRequested, stage + "：取消后装配信号应置位");
            Assert.Empty(held.Errors);

            // 上游 `if (exec.signal === undefined) throw` 的等价后果（AbortSignal 不是 CancellationToken）。
            if (stage == "tool")
            {
                Assert.True(held.ToolSignalAfterCancel, "工具体应拿到被取消的那条信号");
            }
        }
    }

    /// <summary>各阶段的落盘形状逐位独立、取消不污染下一回合。</summary>
    [Fact]
    public async Task ACancelledCooperativeTurnKeepsItsStageShapeAndServesTheNextPrompt()
    {
        var shapes = new List<string>();
        foreach (var stage in HeldStages)
        {
            var held = await HeldAsync(stage);
            var log = held.Stack.Session.SnapshotEvents().ToList();
            var boundaries = string.Join(",", log
                .Where(entry => entry is TurnStartEvent or StepStartEvent or StepEndEvent or TurnEndEvent)
                .Select(entry => entry.Type));
            shapes.Add(string.Join("|",
            [
                stage,
                boundaries,
                held.Stack.Adapter.Requests.Count.ToString(CultureInfo.InvariantCulture),
                log.OfType<UserMessageEvent>().Count().ToString(CultureInfo.InvariantCulture),
                log.OfType<AssistantMessageEvent>().Count().ToString(CultureInfo.InvariantCulture),
            ]));
            Assert.Empty(held.Errors);
        }

        // 逐位 oracle：来自 §428 探针实测，不是从生产代码反推的形状。
        Assert.Equal(
            [
                "request|turn/start,step/start,step/end,turn/end|0|0|0",
                "stopping|turn/start,step/start,step/end,turn/end|1|1|1",
                "tool|turn/start,step/start,step/end,turn/end|1|1|1",
            ],
            shapes);

        // 否定断言配正对照：取消之后第二趟 prompt 要真的开一个完整回合。
        var held2 = await HeldAsync("stopping");
        var before = held2.Stack.Adapter.Requests.Count;
        held2.Stack.Agent.Followup(Message("continue"));
        await WaitBoundedAsync(held2.Stack.Agent.WhenIdleAsync(), "second turn");

        var ends = held2.Stack.Session.SnapshotEvents().OfType<TurnEndEvent>().ToList();
        Assert.Equal(2, ends.Count);
        Assert.IsType<AbortedTurnEnd>(ends[0].Reason);
        Assert.IsType<CompletedTurnEnd>(ends[1].Reason);
        Assert.Equal(before + 1, held2.Stack.Adapter.Requests.Count);
        Assert.Equal(AgentStatus.Idle, held2.Stack.Agent.Status);
    }

    /// <summary>把指定协作边界挂住、取消、放行，并收齐取消前后的逐时点读数。</summary>
    private static async Task<HeldResult> HeldAsync(string stage)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync().ConfigureAwait(false);
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateHits = 0;
        var assembleCalls = 0;
        var assembleTokens = new List<CancellationToken?>();
        var errors = new List<AgentErrorPayload>();

        AgentPreStepPayload? prePayload = null;
        AgentRequestPayload? requestPayload = null;
        AgentTurnStoppingPayload? stoppingPayload = null;
        ToolRunContext? toolRun = null;
        var boundaryToken = CancellationToken.None;

        // system-prompt/assemble 是同步瀑布：只记录 Signal，绝不在这里挂闸门（§262）。
        _ = ctx.On(SystemPrompt.AssembleEvent, args =>
        {
            assembleCalls++;
            assembleTokens.Add((args[1] as AssembleContext)?.Signal);
            return ((Func<object?>)args[^1]!)();
        });
        _ = ctx.On(AgentEventNames.Error, args =>
        {
            lock (errors)
            {
                errors.Add(Assert.IsType<AgentErrorPayload>(args[0]));
            }

            return null;
        });

        switch (stage)
        {
            case "pre-step":
                _ = ctx.On(AgentEventNames.PreStep, args =>
                {
                    prePayload = Assert.IsType<AgentPreStepPayload>(args[0]);
                    boundaryToken = prePayload.Signal;
                    Interlocked.Increment(ref gateHits);
                    entered.TrySetResult();
                    return WaitPreStepAsync(prePayload, gate.Task);
                });
                break;

            case "request":
                _ = ctx.On(AgentEventNames.Request, args =>
                {
                    requestPayload = Assert.IsType<AgentRequestPayload>(args[0]);
                    boundaryToken = requestPayload.Signal;
                    var seed = (Task<LlmCallConfig>)((Func<object?>)args[^1]!)()!;
                    Interlocked.Increment(ref gateHits);
                    entered.TrySetResult();
                    return WaitRequestAsync(seed, gate.Task);
                });
                break;

            case "stopping":
                _ = ctx.On(AgentEventNames.TurnStopping, args =>
                {
                    stoppingPayload = Assert.IsType<AgentTurnStoppingPayload>(args[0]);
                    boundaryToken = stoppingPayload.Signal;
                    Interlocked.Increment(ref gateHits);
                    entered.TrySetResult();
                    return gate.Task;
                });
                break;

            case "tool":
                _ = tools.At(ctx).Register(DefineTool.Create(new DefineToolOptions
                {
                    Name = "blocked",
                    Description = "wait for cancellation",
                    Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
                    Output = new ToolOutputSpec(
                        new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                        (_, value) => [new TextBlock(value as string ?? string.Empty)]),
                    IsConcurrencySafe = _ => true,
                    Execute = async (_, run) =>
                    {
                        toolRun = run;
                        Interlocked.Increment(ref gateHits);
                        entered.TrySetResult();
                        await gate.Task.ConfigureAwait(false);
                        return (object?)"cancelled";
                    },
                }));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(stage), stage, "unknown cooperative boundary");
        }

        var adapter = new ScriptedAdapter(stage == "tool"
            ? new[] { ToolCallScript(), TextScript("after wake") }
            : new[] { TextScript("done"), TextScript("after wake") });
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("cooperative-" + stage));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        agent.Followup(Message("go"));
        await WaitBoundedAsync(entered.Task, stage + " 闸门应命中");

        var idle = agent.WhenIdleAsync();
        var idleBeforeCancel = idle.IsCompleted;
        var signalBeforeCancel = BoundaryAborted(stage, prePayload, requestPayload, stoppingPayload, toolRun);

        agent.Cancel(new UserAgentCancel());
        var signalAfterCancel = BoundaryAborted(stage, prePayload, requestPayload, stoppingPayload, toolRun);
        var toolSignalAfterCancel = toolRun?.Signal.IsAborted ?? false;

        gate.SetResult();
        await WaitBoundedAsync(idle, stage + " 取消后应收敛");

        return new HeldResult(
            stage,
            new DriverStack(ctx, agent, session, adapter),
            Volatile.Read(ref gateHits),
            idleBeforeCancel,
            signalBeforeCancel,
            signalAfterCancel,
            toolSignalAfterCancel,
            boundaryToken,
            assembleTokens.Count > 0 ? assembleTokens[0] : null,
            assembleCalls,
            errors);
    }

    private static bool BoundaryAborted(
        string stage,
        AgentPreStepPayload? pre,
        AgentRequestPayload? request,
        AgentTurnStoppingPayload? stopping,
        ToolRunContext? tool) => stage switch
        {
            "pre-step" => pre!.Signal.IsCancellationRequested,
            "request" => request!.Signal.IsCancellationRequested,
            "stopping" => stopping!.Signal.IsCancellationRequested,
            "tool" => tool!.Signal.IsAborted,
            _ => false,
        };

    private static async Task<PreStepDecision> WaitPreStepAsync(AgentPreStepPayload payload, Task gate)
    {
        await gate.ConfigureAwait(false);
        return new EnterPreStep(payload.Messages);
    }

    private static async Task<LlmCallConfig> WaitRequestAsync(Task<LlmCallConfig> seed, Task gate)
    {
        await gate.ConfigureAwait(false);
        return await seed.ConfigureAwait(false);
    }

    /// <summary>有界等待：赢家必须是被测任务，否则判据会挂住、连汇总行都没有。</summary>
    private static async Task WaitBoundedAsync(Task pending, string what)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)))
            .ConfigureAwait(false);
        Assert.True(ReferenceEquals(pending, winner), $"[{what}] 有界等待超时");
        await pending.ConfigureAwait(false);
    }

    private static StreamChunk[] TextScript(string text) =>
    [
        new BlockStartChunk(0, "text"),
        new TextDeltaChunk(0, text),
        new BlockEndChunk(0, new TextBlock(text)),
        new FinishChunk(StopFinish.Instance),
    ];

    private static StreamChunk[] ToolCallScript() =>
    [
        new BlockStartChunk(0, "tool-call"),
        new ToolCallDeltaChunk(0, new ToolCallId("c1"), "blocked", "{}"),
        new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "blocked", "{}")),
        new UsageChunk(new TokenUsage(10, 5)),
        new FinishChunk(ToolCallsFinish.Instance),
    ];

    private static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask;
    }

    /// <summary>上游 <c>MockAdapter</c> 的等价物：脚本用完后重复最后一趟。</summary>
    private sealed class ScriptedAdapter(IReadOnlyList<StreamChunk[]> script) : LlmAdapter
    {
        private int _calls;

        public List<GenerateOptions> Requests { get; } = [];

        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            lock (Requests)
            {
                Requests.Add(options);
            }

            var step = script[Math.Min(index, script.Count - 1)];
            await foreach (var chunk in Yield(step).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }
    }
}
