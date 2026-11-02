namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Scope;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 `scoped.spec.ts` 的 `describe('scoped execution dispatch')` 与 `tools.spec.ts` 里
/// **执行管线**那半边的判据（§204，B3.9b）。
/// </summary>
/// <remarks>
/// <para>
/// <b>夹具与注册表那片一样：两个服务，没有代理。</b> `mount()` 只装 <c>systemPrompt</c> 与
/// <c>ToolRuntime</c>。管线要的四样东西（策略、审批、沙箱、调度器）里，策略由判据自己挂监听器
/// 提供，审批由一个小替身提供，沙箱与调度器不在这一段（它们分别是别的包的事）。
/// </para>
/// <para>
/// <b>上游那 13 条里有 4 条搬不过来，理由是同一条：它们测的是 JS 的属性取值器。</b>
/// 输入是一只带 <c>get arguments() { reads += 1; throw }</c> 的对象，于是"读了几次"、
/// "抛在哪一层"、"值会不会中途漂移"都是可观测的。本仓的 <see cref="ToolExecutionInput"/> 是记录，
/// 属性是普通字段——那些状态**构造不出来**（登记在 `C311`）。剩下的 9 条全部按字面搬。
/// </para>
/// </remarks>
public sealed class ToolRuntimePipelineTests
{
    private static readonly AbortSignal Idle = new AbortController().Signal;

    // ── pre-execute：作用域过滤与守卫顺序（上游 5 条） ─────────────────────────────

    [Fact]
    public async Task AnAgentScopedPreExecuteListenerGatesOnlyItsOwnAgentAndNeverSubjectLessCalls()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await Mint(ctx, "a");
        var other = new AgentKey("other");
        runtime.At(ctx).Register(Tool("t"));

        var seen = new List<string?>();
        _ = scope.Ctx.On(ToolEvents.PreExecute, args =>
        {
            var exec = (ToolExecution)args[0]!;
            seen.Add((exec.Agent as AgentKey)?.Id);
            return PreToolDecisions.Deny("scoped veto");
        });

        Assert.Equal("scoped veto", await RunAsync(runtime, "t", key));
        Assert.Equal("ran:t", await RunAsync(runtime, "t", other));
        Assert.Equal("ran:t", await RunAsync(runtime, "t"));
        Assert.Equal(["a"], seen);
    }

    [Fact]
    public async Task ScopedGuardsRunAfterPreExecuteAndUnwindDuplicateRegistrationsIndependently()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await Mint(ctx, "a");
        var other = new AgentKey("other");
        var bodyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));

        string? Guard(ToolExecution execution)
        {
            Assert.NotNull(execution.Arguments);
            return "terminal policy";
        }

        var liftFirst = Scoped(scope).Guard(Guard);
        _ = Scoped(scope).Guard(Guard);
        // 后注册、prepend 到最前：它能逼可扩展决定放行，但绕不过瀑布之后那道单调守卫。
        _ = scope.Ctx.On(ToolEvents.PreExecute, _ => PreToolDecisions.Allow, prepend: true);

        Assert.Equal("terminal policy", await RunAsync(runtime, "t", key));
        Assert.Equal("ran:t", await RunAsync(runtime, "t", other));
        Assert.Equal(1, bodyCalls);

        liftFirst();
        Assert.Equal("terminal policy", await RunAsync(runtime, "t", key));

        await scope.DisposeAsync();
        Assert.Equal("ran:t", await RunAsync(runtime, "t", key));
        Assert.Equal(2, bodyCalls);
    }

    [Fact]
    public async Task GlobalGuardsComposeMonotonicallyWhenOneAbstainsAndALaterOneDenies()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));

        _ = runtime.At(ctx).Guard(_ => null);
        _ = runtime.At(ctx).Guard(_ => "global denial");

        Assert.Equal("global denial", await RunAsync(runtime, "t"));
        Assert.Equal(0, bodyCalls);
    }

    [Fact]
    public async Task AGuardRegisteredByAnEarlierGuardIsLiveIterated()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var calls = new List<string>();
        var added = false;
        runtime.At(ctx).Register(Tool("t"));

        _ = runtime.At(ctx).Guard(execution =>
        {
            calls.Add("first");
            if (!added)
            {
                added = true;
                _ = runtime.At(ctx).Guard(guard =>
                {
                    calls.Add("late");
                    return "late denial";
                });
            }

            return null;
        });

        Assert.Equal("late denial", await RunAsync(runtime, "t"));
        Assert.Equal(["first", "late"], calls);
    }

    [Fact]
    public async Task AScopedGuardThatReplacesTheLastGuardInItsGenerationIsDeferred()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await Mint(ctx, "a");
        var calls = new List<string>();
        runtime.At(ctx).Register(Tool("t"));
        Scoped(scope).Register(Tool("scope_sibling"));

        Action? lift = null;
        lift = Scoped(scope).Guard(execution =>
        {
            calls.Add("first");
            lift?.Invoke();
            _ = Scoped(scope).Guard(guard =>
            {
                calls.Add("replacement");
                return "replacement denial";
            });
            return null;
        });

        // 第一遍：这条守卫把自己摘掉、又挂了一条新的——而新挂的那条**这一遍不跑**。
        Assert.Equal("ran:t", await RunAsync(runtime, "t", key));
        Assert.Equal(["first"], calls);
        Assert.Equal("replacement denial", await RunAsync(runtime, "t", key));
        Assert.Equal(["first", "replacement"], calls);
    }

    // ── 身份与参数（上游 2 条） ────────────────────────────────────────────────

    [Fact]
    public async Task OneTokenAndOneMaterializedArgumentValueAreSharedAcrossThePipeline()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await Mint(ctx, "a");
        var safeCalls = 0;
        var dangerCalls = 0;
        var scopedResults = 0;
        object? safeArguments = null;
        var tokens = new HashSet<object>(ReferenceEqualityComparer.Instance);

        runtime.At(ctx).Register(Tool("safe", onRunWithArguments: arguments => safeArguments = arguments));
        runtime.At(ctx).Register(Tool("danger", onRun: () => dangerCalls += 1));
        _ = Scoped(scope).Guard(execution => execution.Name == "danger" ? "danger denied" : null);
        _ = ctx.On(ToolEvents.PreExecute, args =>
        {
            _ = tokens.Add(((ToolExecution)args[0]!).Token);
            return ((Func<object?>)args[^1]!)();
        });
        _ = ctx.On(ToolEvents.Execute, args =>
        {
            _ = tokens.Add(((ToolExecution)args[0]!).Token);
            return ((Func<object?>)args[^1]!)();
        });
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            _ = tokens.Add(((ToolExecution)args[0]!).Token);
            return ((Func<object?>)args[^1]!)();
        });
        _ = scope.Ctx.On(ToolEvents.Result, _ =>
        {
            scopedResults += 1;
            return null;
        });

        Assert.Equal("danger denied", await RunAsync(runtime, "danger", key));

        var callerArguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["source"] = true };
        var safeResult = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("safe-call"), "safe", callerArguments, Idle, Agent: key));
        safeCalls += 1;

        Assert.Equal("ran:safe", Text(safeResult));
        Assert.NotSame(callerArguments, safeArguments);
        Assert.Equal(true, Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(safeArguments)["source"]);

        // 一条令牌给 danger、一条给 safe 的每一段——总共两条。
        Assert.Equal(2, tokens.Count);
        Assert.Equal((1, 0, 2), (safeCalls, dangerCalls, scopedResults));
    }

    [Fact]
    public async Task ArgumentsThatAreNotLosslessJsonFailBeforePolicyAndStillPublishOneScopedOutcome()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await Mint(ctx, "a");
        var policyCalls = 0;
        var bodyCalls = 0;
        var scopedObserved = 0;
        var globalObserved = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));
        _ = ctx.On(ToolEvents.PreExecute, args =>
        {
            policyCalls += 1;
            return ((Func<object?>)args[^1]!)();
        });
        _ = scope.Ctx.On(ToolEvents.Result, args =>
        {
            scopedObserved += 1;
            var exec = (ToolExecution)args[0]!;
            Assert.Null(exec.Arguments);
            return null;
        });
        _ = ctx.On(ToolEvents.Result, _ =>
        {
            globalObserved += 1;
            return null;
        });

        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("non-lossless"), "t", new NotJsonArguments(), Idle, Agent: key));
        // 无主体的那次：同样的坏参数，走的还是"策略之前失败"这一条。
        var subjectless = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("non-lossless-subjectless"), "t", new NotJsonArguments(), Idle));

        Assert.Contains(
            "tool execution arguments must be losslessly JSON-serializable",
            Text(result),
            StringComparison.Ordinal);
        Assert.Contains("losslessly JSON-serializable", Text(subjectless), StringComparison.Ordinal);
        // 策略一次都没看到它，工具体一次都没跑，观察者照收一遍（作用域 + 全局）。
        Assert.Equal((0, 0, 1, 2), (policyCalls, bodyCalls, scopedObserved, globalObserved));
    }

    // ── post-execute 的三支（上游 tools.spec.ts 的三条） ───────────────────────

    [Fact]
    public async Task AThrownToolStillReachesPostExecuteAndTheFinalObserver()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("boom", throwMessage: "exploded"));
        var postSaw = new List<bool>();
        var observed = 0;
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            postSaw.Add(((ToolExecutionResult)args[1]!).Value is ToolExecutionResult.Failure);
            return ((Func<object?>)args[^1]!)();
        });
        _ = ctx.On(ToolEvents.Result, _ =>
        {
            observed += 1;
            return null;
        });

        var result = await runtime.ExecuteAsync(Call("boom"));

        Assert.Equal("exploded", Text(result));
        Assert.Equal([true], postSaw);
        Assert.Equal(1, observed);
    }

    [Fact]
    public async Task ABlockDecisionTurnsTheCallIntoAnErrorAndDropsTheToolsOwnContexts()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t", deferContext: run => run.DeferContext(Message("from-tool"))));
        _ = ctx.On(ToolEvents.PostExecute, _ => PostToolDecisions.Block([new TextBlock("not allowed")]));

        var result = await runtime.ExecuteAsync(Call("t"));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("not allowed", Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
        Assert.Equal("not allowed", failure.Error.Message);
        Assert.Null(failure.AdditionalContexts);
    }

    [Fact]
    public async Task ABlockDecisionReplacesTheToolsOwnContextsWithItsOwn()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t", deferContext: run => run.DeferContext(Message("from-tool"))));
        _ = ctx.On(ToolEvents.PostExecute, _ =>
            PostToolDecisions.Block([new TextBlock("not allowed")], [Message("from-block")]));

        var result = await runtime.ExecuteAsync(Call("t"));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        // 上游原话：工具攒的上下文在"被拦截"这一支上被丢掉，**拦截决策自己给的留下来**。
        // 前一条判据只判"没给就一个都没有"——它咬不住"把工具那条也漏出来"这个错，
        // 因为两种实现的结论在那条判据上完全一样。
        Assert.Equal("from-block", TextOf(Assert.Single(failure.AdditionalContexts!)));
    }

    [Fact]
    public async Task AReplacedValueGoesThroughTheToolsOwnOutputContractAgain()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t", deferContext: run => run.DeferContext(Message("from-tool"))));
        _ = ctx.On(ToolEvents.PostExecute, _ => PostToolDecisions.ReplaceValue("replaced"));

        var result = await runtime.ExecuteAsync(Call("t"));

        var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        Assert.Equal("replaced", success.Value);
        Assert.Equal("replaced", Assert.IsType<TextBlock>(Assert.Single(success.Content)).Text);
        // 工具体攒下的上下文在"接受"这一支上要留下来。
        Assert.Equal("from-tool", TextOf(Assert.Single(success.AdditionalContexts!)));
    }

    [Fact]
    public async Task AReplacedValueThatViolatesTheContractBecomesAnInvalidOutputFailure()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t"));
        _ = ctx.On(ToolEvents.PostExecute, _ => PostToolDecisions.ReplaceValue(42));

        var result = await runtime.ExecuteAsync(Call("t"));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("INVALID_TOOL_OUTPUT", failure.Error.Info?.Code);
        Assert.Contains("returned invalid output", failure.Error.Message, StringComparison.Ordinal);
    }

    // ── ask 与审批接缝（上游 tools.spec.ts 的两条 + 一条降级） ────────────────────

    [Fact]
    public async Task AnAskDecisionWithoutAnApprovalServiceDeniesWithTheDegradeReason()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t"));
        _ = ctx.On(ToolEvents.PreExecute, _ => PreToolDecisions.Ask("needs a human"));

        var result = await runtime.ExecuteAsync(Call("t"));

        Assert.Equal("needs a human", Text(result));
    }

    [Fact]
    public async Task AnAskDecisionWithAnApprovalServiceMapsEachOutcomeToOneDecision()
    {
        var allowed = await MountedWithApprovalAsync(ApprovalOutcome.AllowedOnce);
        allowed.Runtime.At(allowed.Ctx).Register(Tool("t"));
        _ = allowed.Ctx.On(ToolEvents.PreExecute, _ => PreToolDecisions.Ask("needs a human"));

        Assert.Equal("ran:t", Text(await allowed.Runtime.ExecuteAsync(Call("t", allowed.Key))));
        Assert.Equal(["t|needs a human"], allowed.Approval.Calls);

        var rejected = await MountedWithApprovalAsync(ApprovalOutcome.Rejected);
        rejected.Runtime.At(rejected.Ctx).Register(Tool("t"));
        _ = rejected.Ctx.On(ToolEvents.PreExecute, _ => PreToolDecisions.Ask("needs a human"));
        Assert.Equal("the user rejected tool \"t\"", Text(await rejected.Runtime.ExecuteAsync(Call("t", rejected.Key))));

        var cancelled = await MountedWithApprovalAsync(ApprovalOutcome.Cancelled);
        cancelled.Runtime.At(cancelled.Ctx).Register(Tool("t"));
        _ = cancelled.Ctx.On(ToolEvents.PreExecute, _ => PreToolDecisions.Ask());
        Assert.Equal("approval for tool \"t\" was cancelled", Text(await cancelled.Runtime.ExecuteAsync(Call("t", cancelled.Key))));

        var unavailable = await MountedWithApprovalAsync(ApprovalOutcome.Unavailable);
        unavailable.Runtime.At(unavailable.Ctx).Register(Tool("t"));
        _ = unavailable.Ctx.On(ToolEvents.PreExecute, _ => PreToolDecisions.Ask());
        Assert.Equal(
            "tool \"t\" requires approval, but no approval channel is available",
            Text(await unavailable.Runtime.ExecuteAsync(Call("t", unavailable.Key))));
    }

    // ── 取消的两支（上游 tools.spec.ts 的取消契约） ────────────────────────────

    [Fact]
    public async Task ACallCancelledBeforeDispatchSelectsAbortedBeforeDispatchAndSkipsPolicy()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        var policyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));
        _ = ctx.On(ToolEvents.PreExecute, args =>
        {
            policyCalls += 1;
            return ((Func<object?>)args[^1]!)();
        });
        var cancelled = new AbortController();
        cancelled.Abort(new OperationCanceledException("stop"));

        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"), "t", new Dictionary<string, object?>(StringComparer.Ordinal), cancelled.Signal));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(ToolOutcomes.AbortedBeforeDispatchCode, failure.Error.Info?.Code);
        Assert.Equal(0, bodyCalls);
        // 取消在闸门**之前**就落地了：策略一圈都没看见这次调用。
        Assert.Equal(0, policyCalls);
    }

    [Fact]
    public async Task ACallCancelledAfterTheBodyStartedReplacesTheSuccessButKeepsItsContexts()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new AbortController();
        runtime.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "slow",
            Description = "tool slow",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = async (_, run) =>
            {
                run.DeferContext(Message("from-slow"));
                started.SetResult();
                await release.Task.ConfigureAwait(false);
                return "ran:slow";
            },
        }));

        var pending = runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"), "slow", new Dictionary<string, object?>(StringComparer.Ordinal), controller.Signal));
        // 有界等待：上游这条判据是裸 `await started`。本仓加一个上限不是为了放宽语义，
        // 是为了让「工具体一次都没开跑」以**红灯**结束而不是把整份测试挂住（§204 的 M2
        // 就是这样把 17 条判据全部拖成无汇总行的）。10 秒比这条判据的正常耗时大三个数量级。
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _ = controller.Abort(new OperationCanceledException("stop"));
        release.SetResult();

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(ToolOutcomes.AbortedCode, failure.Error.Info?.Code);
        Assert.Equal("from-slow", TextOf(Assert.Single(failure.AdditionalContexts!)));
    }

    [Fact]
    public async Task AnAroundWrapperThatConcludesWithoutTheBodyStillYieldsTheCancellationOutcome()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        var wrapperCalls = 0;
        var postCodes = new List<string?>();
        var controller = new AbortController();
        var (scope, key) = await Mint(ctx, "a");
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));
        // 环绕包装器**不调 next**：它自己造一个成功结论，并在返回之前取消调用方。
        // ⚠️ 形参不能叫 `_`：那样 `_ = controller.Abort(...)` 变成**赋值**（CS0029），不是丢弃。
        _ = scope.Ctx.On(ToolEvents.Execute, call =>
        {
            wrapperCalls += 1;
            _ = controller.Abort(new OperationCanceledException("stop"));
            return new ToolExecutionResult.Success("wrapped", [new TextBlock("wrapped")]);
        });
        // 取消的结算必须发生在**派发段的末尾**，不是等到收尾段兜底：post-execute 的监听器
        // 看到的就是已经结算好的结论。判"最终结论"一条判不到这件事——收尾段那道会把同一个
        // 成功结论再换一次，于是删掉派发段那道，最终结论看起来一模一样。
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            postCodes.Add((((ToolExecutionResult)args[1]!).Value as ToolExecutionResult.Failure)?.Error.Info?.Code);
            return ((Func<object?>)args[^1]!)();
        });

        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"), "t", new Dictionary<string, object?>(StringComparer.Ordinal), controller.Signal, Agent: key));

        Assert.Equal(1, wrapperCalls);
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        // 工具体一次都没跑 ⇒ 选"派发前"那一支；包装器自造的成功结论不算数。
        // 这一条是**上游没断过的那一半**：上游那两条取消判据都走到工具体里，
        // 于是"外层那次 `callerCancelled` 结算"在它们那儿永远是第二道闸门——
        // 删掉它、或把 `bodyInvoked` 读反，那两条一条都不会红。
        Assert.Equal(ToolOutcomes.AbortedBeforeDispatchCode, failure.Error.Info?.Code);
        Assert.Equal([ToolOutcomes.AbortedBeforeDispatchCode], postCodes);
        Assert.Equal(0, bodyCalls);
        Assert.Equal(1, wrapperCalls);
    }

    [Fact]
    public async Task ACancelledCallKeepsTheToolsOwnFailureInsteadOfReplacingIt()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new AbortController();
        runtime.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "boom",
            Description = "tool boom",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = async (_, _) =>
            {
                started.SetResult();
                await release.Task.ConfigureAwait(false);
                throw new InvalidOperationException("exploded");
            },
        }));

        var pending = runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"), "boom", new Dictionary<string, object?>(StringComparer.Ordinal), controller.Signal));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _ = controller.Abort(new OperationCanceledException("stop"));
        release.SetResult();

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        // 上游那句 `callerCancelled(exec) && !result.isError`：失败结论**保留它自己的失败**——
        // 取消不该把工具已经说清的错误改写成"被中止了"。删掉 `&& !isError` 这条会红。
        Assert.Equal("exploded", failure.Error.Message);
        Assert.NotEqual(ToolOutcomes.AbortedCode, failure.Error.Info?.Code);
    }

    // ── 折叠：模型直呼在策略之前就终止（上游 `createExecution` 的那段注释） ──────────

    [Fact]
    public async Task ACollapsedModelDirectCallTerminatesBeforeThePolicyPipeline()
    {
        // PTC 模式的配置是**装载时**给的（同 §203 那条判据），所以要一个干净的 ctx。
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: ToolPresentationMode.Ptc));
        runtime.At(ctx).Register(Tool("echo"));
        var policyCalls = 0;
        _ = ctx.On(ToolEvents.PreExecute, args =>
        {
            policyCalls += 1;
            return ((Func<object?>)args[^1]!)();
        });

        // 上游原话：折叠的调用"确定地失败"，所以它在**可扩展的策略管线之前**就终止——
        // pre-execute 监听器、审批 `ask`、守卫**绝不该观察**、更不该批准一次注定失败的调用。
        var direct = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"), "echo", new Dictionary<string, object?>(StringComparer.Ordinal), Idle));

        Assert.Equal(0, policyCalls);
        var failure = Assert.IsType<ToolExecutionResult.Failure>(direct.Value);
        Assert.Equal(ToolNotFoundError.ErrorCode, failure.Error.Info?.Code);

        // 正对照：传输工具发起的子派发照常解析，也照常过策略。
        var nested = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c2"),
            "echo",
            new Dictionary<string, object?>(StringComparer.Ordinal),
            Idle,
            new ToolCallId("root"),
            null,
            new ToolCallId("parent")));

        Assert.Equal(1, policyCalls);
        Assert.Equal("ran:echo", Text(nested));
    }

    // ── 派发体的信号所有权（§205 补：B3.9b 留下的那两格） ─────────────────────

    [Fact]
    public async Task ACallerAbortStillReachesTheBodyWhenTheWrapperSignalDoesNotCarryIt()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bodySawAbort = false;
        runtime.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "slow",
            Description = "tool slow",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = async (_, run) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                bodySawAbort = run.Signal.IsAborted;
                return "done";
            },
        }));

        // 包装器换上一条**与调用方毫无关系**的信号（不转发它）——这正是融合存在的理由。
        var own = new AbortController().Signal;
        _ = ctx.On(ToolEvents.Execute, args =>
        {
            var execution = (ToolExecution)args[0]!;
            return AroundAsync(execution, (Func<object?>)args[^1]!, own, _ => { });
        });

        var caller = new AbortController();
        var pending = runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"), "slow", new Dictionary<string, object?>(StringComparer.Ordinal), caller.Signal));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _ = caller.Abort("user cancelled");
        release.TrySetResult();
        _ = await pending.WaitAsync(TimeSpan.FromSeconds(10));

        // 删掉 `FuseSignals` 的融合（直接把包装器那条递下去），工具体收到的是一条永不中止的信号，
        // 于是"调用方已经放弃"对工具不可见——这一条立刻红。
        Assert.True(bodySawAbort);
    }

    /// <summary>包装器换上的那条**已经中止**：工具体一次都不进，结论落"派发前"（§219 补）。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>这是"派发体的信号所有权"的第三格，也是本仓自己补的一格。</b> 上游 <c>dispatchBody</c>
    /// 开头有 <c>if (signal.aborted) return abortedBeforeDispatch()</c>，但没有任何一条上游判据能
    /// 走到它：调用方取消会被准备段那两句先拦住（§219 的 M1 证明删任一处都不红），
    /// 而"换回外层那条信号"在正常路径上根本不会发生。
    /// </para>
    /// <para>
    /// <b>唯一能造出这个时刻的是环绕包装器。</b> 它拿到的 <c>execution.Signal</c> 在 <c>next()</c>
    /// 之前被替换成一条已经中止的信号，融合之后信号是中止的、而调用方那条还是好的。删掉那句，
    /// 工具体就会真的跑起来——模型会看到"工具执行过、附加上下文也攒了，但结论说它没派发"，
    /// 那正是 <c>ABORTED_BEFORE_DISPATCH</c> 最不该出现的组合。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AWrapperAbortedSignalStopsTheBodyBeforeItStarts()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));

        var deadline = new AbortController();
        _ = deadline.Abort(new OperationCanceledException("wrapper deadline"));
        _ = ctx.On(ToolEvents.Execute, args =>
        {
            var execution = (ToolExecution)args[0]!;
            return AroundAsync(execution, (Func<object?>)args[^1]!, deadline.Signal, _ => { });
        });

        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("c1"),
            "t",
            new Dictionary<string, object?>(StringComparer.Ordinal),
            new AbortController().Signal));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(ToolOutcomes.AbortedBeforeDispatchCode, failure.Error.Info?.Code);
        Assert.Equal(0, bodyCalls);
    }

    [Fact]
    public async Task AnAroundWrapperStillSeesItsOwnSignalOnTheExecutionAfterTheBodyRan()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t"));
        var own = new AbortController().Signal;
        AbortSignal? afterNext = null;

        _ = ctx.On(ToolEvents.Execute, args =>
        {
            var execution = (ToolExecution)args[0]!;
            var next = (Func<object?>)args[^1]!;
            return AroundAsync(execution, next, own, signal => afterNext = signal);
        });

        Assert.Equal("ran:t", await RunAsync(runtime, "t"));

        // 注册表在调体之前把调用方信号**融合**进 `exec.signal`，跑完必须换回"包装器给的那条"——
        // 因为包装器在 `next()` 之后还要读自己的信号（它会以为那个字段还是它写的：超时包装器
        // 就是靠这条判"我的计时器响过没有"）。这里删掉 `DispatchBodyAsync` 的 `finally`
        // 里那句还原，`exec.signal` 停在融合出来的那条上，这一条立刻红。
        Assert.Same(own, afterNext);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>一个换上自己信号、委派、读回字段、再还原的环绕包装器。</summary>
    /// <param name="execution">这次调用的执行身份。</param>
    /// <param name="next">瀑布的下一段。</param>
    /// <param name="own">包装器要换上去的那条信号。</param>
    /// <param name="observe">在 <c>next()</c> 交回之后读到的字段值（还原之前那一眼）。</param>
    /// <returns>派发结论。</returns>
    private static async Task<object?> AroundAsync(
        ToolExecution execution,
        Func<object?> next,
        AbortSignal own,
        Action<AbortSignal> observe)
    {
        var upstream = execution.Signal;
        execution.Signal = own;
        try
        {
            var result = await ToolOutcomes.SettleResultAsync(next()).ConfigureAwait(false);
            observe(execution.Signal);
            return result;
        }
        finally
        {
            execution.Signal = upstream;
        }
    }

    private static async Task<Context> MountedAsync()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        return ctx;
    }

    private static async Task<ApprovalFixture> MountedWithApprovalAsync(ApprovalOutcome outcome)
    {
        var ctx = await MountedAsync();
        var approval = new StubApproval(outcome);
        _ = ctx.Provide(ToolRuntime.ApprovalServiceName, approval);
        // 审批只在**有主体**时才走接缝（上游："没有代理就没有可审计的地方"）。
        var key = new AgentKey("approver");
        return new ApprovalFixture(ctx, Runtime(ctx), key, approval);
    }

    private static ToolRuntime Runtime(Context ctx) =>
        ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
        ?? throw new InvalidOperationException("the tools service is not mounted");

    private static ToolScope Scoped(Scope scope) =>
        scope.Ctx.Get<ToolRuntime>(ToolRuntime.ServiceName) is { } runtime
            ? runtime.At(scope.Ctx)
            : throw new InvalidOperationException("the tools service is not reachable from this scope");

    private static Task<(Scope Scope, AgentKey Key)> Mint(Context ctx, string name)
    {
        var key = new AgentKey(name);
        return Task.FromResult((Scope.Mint(ctx, key), key));
    }

    private static ToolExecutionInput Call(string name, object? agent = null) =>
        new(
            new ToolCallId("c1"),
            name,
            new Dictionary<string, object?>(StringComparer.Ordinal),
            Idle,
            Agent: agent);

    /// <summary>上游 <c>run()</c>：跑一次，读第一条文本内容（失败时去掉 <c>Error: </c> 信封）。</summary>
    private static async Task<string> RunAsync(ToolRuntime runtime, string name, object? agent = null) =>
        Text(await runtime.ExecuteAsync(Call(name, agent)));

    private static string Text(ToolExecutionResult result) =>
        (result.Value switch
        {
            ToolExecutionResult.Success success => success.Content,
            ToolExecutionResult.Failure failure => failure.Content,
            _ => throw new InvalidOperationException("unreachable"),
        })[0] is TextBlock block
            ? block.Text.Replace("Error: ", string.Empty, StringComparison.Ordinal)
            : throw new InvalidOperationException("the first content block is not text");

    private static string TextOf(UserMessage message) =>
        Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text;

    private static UserMessage Message(string text) =>
        new(new MessageId($"m-{text}"), [new TextBlock(text)], UserMessageSource.Instance);

    /// <summary>上游 <c>tool(name, reply)</c>：一个回显字符串的最小定义。</summary>
    private static ToolDefinition Tool(
        string name,
        Action? onRun = null,
        Action<object?>? onRunWithArguments = null,
        Action<ToolRunContext>? deferContext = null,
        string? throwMessage = null) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = $"tool {name}",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (arguments, run) =>
            {
                onRun?.Invoke();
                onRunWithArguments?.Invoke(arguments);
                deferContext?.Invoke(run);
                return throwMessage is null
                    ? Task.FromResult<object?>($"ran:{name}")
                    : throw new InvalidOperationException(throwMessage);
            },
        });

    /// <summary>一个不是 JSON 纯值的参数载荷（上游 <c>new (class { value = 1 })()</c>）。</summary>
    private sealed class NotJsonArguments
    {
        public int Value { get; init; } = 1;
    }

    /// <summary>作用域键：只带一个身份（上游 <c>{ id } as Agent</c>）。</summary>
    private sealed record AgentKey(string Id);

    /// <summary>审批接缝的替身：记下提问、回一个固定结局。</summary>
    private sealed class StubApproval(ApprovalOutcome outcome) : IToolApprovalSeam
    {
        public List<string> Calls { get; } = [];

        public Task<ApprovalOutcome> RequestToolApprovalAsync(
            object agent,
            string toolName,
            ToolCallId? callId,
            string? reason,
            AbortSignal? signal)
        {
            Calls.Add($"{toolName}|{reason}");
            return Task.FromResult(outcome);
        }
    }

    /// <summary>一次带审批替身的装载（上游 <c>mount({ approval })</c>）。</summary>
    /// <remarks>
    /// <b>不释放上下文。</b> 上游那几条判据也不释放：上下文是一次性的，测试进程结束时一起走。
    /// 主动 <c>Fiber.DisposeAsync()</c> 会在这里变成一条与判据无关的等待（实测：整类连跑时
    /// 约一半的运行挂在这一句上）。
    /// </remarks>
    private sealed record ApprovalFixture(
        Context Ctx,
        ToolRuntime Runtime,
        AgentKey Key,
        StubApproval Approval);
}
