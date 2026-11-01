namespace Dsh.Guard.TimeoutPolicy.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.SystemPrompt;
using Dsh.TestSupport.Time;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 协作式超时执行者的判据。上游 `packages/guard/timeout-policy/tests/timeout-policy.spec.ts` 的
/// **12 个 `it`**（六组），逐条对应；另有一处"最强落点"写在
/// <see cref="ABudgetedToolReceivesADerivedSignalItsOwnDeadlineCanAbort"/> 的备注里。
/// </summary>
/// <remarks>
/// <para>
/// <b>夹具与上游同形：两个服务 ＋ 这个插件。</b> `mount()` 只装 <c>systemPrompt</c> 与
/// <c>ToolRuntime</c>，再挂超时策略。它不需要策略、审批、沙箱、调度器——超时是**环绕**派发的，
/// 不是派发前的闸门。
/// </para>
/// <para>
/// <b>"假计时器"的等价物是构造参数。</b> 上游那 4 条"死线赢了"的判据在
/// `vi.useFakeTimers()` 下推进虚拟时间；这里把 `ManualTime` 传进插件，拨表即触发。
/// **不用 `Task.Delay` 造"还没到点"**：拿真实时间当"还没"是时序运气，而每一条要判的
/// 都是两侧（到点前不换结论、到点后换）。
/// </para>
/// <para>
/// <b>每一条等待都有上界。</b> 协作式工具的语义是"只在信号中止时落定"，于是实现坏了的时候
/// 判据**挂住**而不是红——整份跑下来没有汇总行。`WaitAsync(Watchdog)` 把"工具一次都没落定"
/// 变成一条可读的红。
/// </para>
/// </remarks>
public sealed class TimeoutPolicyTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    // ── delegation（上游 3 条）─────────────────────────────────────────────────

    [Fact]
    public async Task AToolWithNoDeclaredBudgetDelegatesUnchangedAndNeverTouchesTheSignal()
    {
        var (ctx, _) = await MountedAsync();
        var runtime = Runtime(ctx);
        AbortSignal? seen = null;
        runtime.At(ctx).Register(Tool("probe", run =>
        {
            seen = run.Signal;
            return Task.FromResult<object?>("ok");
        }));

        var upstream = new AbortController().Signal;
        var result = await runtime.ExecuteAsync(Call("probe", upstream)).WaitAsync(Watchdog);

        Assert.False(ToolOutcomes.IsError(result));
        // 上游 `expect(seenSignal).toBe(upstream)`：没有预算就连信号都不碰。
        Assert.Same(upstream, seen);
    }

    [Fact]
    public async Task ABudgetedToolThatReturnsFastKeepsItsOwnResult()
    {
        var (ctx, _) = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("fast", timeoutMs: 10_000));

        var result = await runtime.ExecuteAsync(Call("fast", new AbortController().Signal)).WaitAsync(Watchdog);

        var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        Assert.Equal("ok", success.Value);
        Assert.Equal("ok", Text(success.Content));
    }

    [Fact]
    public async Task ABudgetedToolReceivesADerivedSignalItsOwnDeadlineCanAbort()
    {
        var (ctx, _) = await MountedAsync();
        var runtime = Runtime(ctx);
        AbortSignal? seen = null;
        runtime.At(ctx).Register(Tool("probe", run =>
        {
            seen = run.Signal;
            return Task.FromResult<object?>("ok");
        }, timeoutMs: 10_000));

        var upstream = new AbortController().Signal;
        _ = await runtime.ExecuteAsync(Call("probe", upstream)).WaitAsync(Watchdog);

        Assert.NotNull(seen);
        // 这条 `NotSame` 是有牙齿的，理由在注册表那边：`FuseSignals` 对"调用方那条与包装器那条
        // 是同一个实例"有短路（`ReferenceEquals` ⇒ 原样返回）。于是"插件忘了把死线换上去"的
        // 症状不是"工具拿到一条几乎一样的信号"，而是**拿到调用方那条本身** ⇒ 这里立刻红。
        Assert.NotSame(upstream, seen);
    }

    // ── signal restoration（上游 1 条）──────────────────────────────────────────

    [Fact]
    public async Task RestoresTheCallerSignalForPostExecuteAfterWrapping()
    {
        var (ctx, _) = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("fast", timeoutMs: 10_000));

        AbortSignal? post = null;
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            post = ((ToolExecution)args[0]!).Signal;
            return ((Func<object?>)args[^1]!)();
        });

        var upstream = new AbortController().Signal;
        _ = await runtime.ExecuteAsync(Call("fast", upstream)).WaitAsync(Watchdog);

        // 不还原的话，下游监听器拿到的是那条**可能已经中止**的超时信号，于是
        // "调用方有没有放弃这次调用"会被一个过期的计时器污染。
        Assert.Same(upstream, post);
    }

    // ── TOOL_TIMEOUT replacement（上游 4 条）────────────────────────────────────

    [Fact]
    public async Task ReplacesACooperativeToolResultWithToolTimeoutWhenItsOwnDeadlineFires()
    {
        var (ctx, time) = await MountedAsync();
        var runtime = Runtime(ctx);
        var (tool, entered) = Cooperative("slow", 100);
        runtime.At(ctx).Register(tool);

        var pending = runtime.ExecuteAsync(Call("slow", new AbortController().Signal));
        await entered.WaitAsync(Watchdog);
        time.Advance(TimeSpan.FromMilliseconds(150));
        var result = await pending.WaitAsync(Watchdog);

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("tool call timed out after 100ms", failure.Error.Message);
        Assert.Equal(TimeoutPolicy.TimeoutErrorName, failure.Error.Info?.Name);
        Assert.Equal(TimeoutPolicy.ToolTimeoutCode, failure.Error.Info?.Code);
        Assert.Equal("Error: tool call timed out after 100ms", Text(failure.Content));
    }

    [Fact]
    public async Task ReplacesAProviderOwnedAbortErrorWithToolTimeoutWhenTheSignalWasOurs()
    {
        var (ctx, time) = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(AbortThrowing("aborter", 100));

        var pending = runtime.ExecuteAsync(Call("aborter", new AbortController().Signal));
        time.Advance(TimeSpan.FromMilliseconds(150));
        var result = await pending.WaitAsync(Watchdog);

        // 工具自己抛的是 `WEB_ABORTED`；死线是咱们的，所以模型看到的是 `TOOL_TIMEOUT`。
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("tool call timed out after 100ms", failure.Error.Message);
        Assert.Equal(TimeoutPolicy.TimeoutErrorName, failure.Error.Info?.Name);
        Assert.Equal(TimeoutPolicy.ToolTimeoutCode, failure.Error.Info?.Code);
        Assert.Equal("Error: tool call timed out after 100ms", Text(failure.Content));
    }

    [Fact]
    public async Task PreservesRegistryAbortedWhenTheCallerAbortsFirst()
    {
        var (ctx, time) = await MountedAsync();
        var runtime = Runtime(ctx);
        var (tool, entered) = Cooperative("slow", 100);
        runtime.At(ctx).Register(tool);

        var upstream = new AbortController();
        var pending = runtime.ExecuteAsync(Call("slow", upstream.Signal));
        await entered.WaitAsync(Watchdog);
        _ = upstream.Abort("user cancelled");
        time.Advance(TimeSpan.Zero);
        var result = await pending.WaitAsync(Watchdog);

        // 取消先到 ⇒ 死线那条信号上的原因**不是** `TimeoutReason` ⇒ 按码去问问不到东西
        // ⇒ 保留注册表自己的取消结论，而不是误报超时。
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("tool call aborted", failure.Error.Message);
        Assert.Equal(ToolOutcomes.AbortedName, failure.Error.Info?.Name);
        Assert.Equal(ToolOutcomes.AbortedCode, failure.Error.Info?.Code);
        Assert.Equal("Error: tool call aborted", Text(failure.Content));
    }

    [Fact]
    public async Task PreservesToolTimeoutWhenTheDeadlineWinsBeforeALaterCallerAbort()
    {
        var (ctx, time) = await MountedAsync();
        var runtime = Runtime(ctx);
        var sawAbort = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.At(ctx).Register(Tool("slow-cleanup", async run =>
        {
            await UntilAbortedAsync(run.Signal);
            sawAbort.TrySetResult();
            await releaseCleanup.Task.WaitAsync(Watchdog);
            return "cleanup complete";
        }, timeoutMs: 100));

        var upstream = new AbortController();
        var pending = runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("timeout-first"), "slow-cleanup", Args(), upstream.Signal));

        time.Advance(TimeSpan.FromMilliseconds(100));
        await sawAbort.Task.WaitAsync(Watchdog);
        _ = upstream.Abort("too late to replace timeout");
        releaseCleanup.TrySetResult();

        // 死线先赢：即使调用方随后也中止、即使工具最后交回一条**成功**（`cleanup complete`），
        // 结论仍然是超时——判定发生在"工具跑到静默"的那一刻，而不是"最终谁先到"。
        var result = await pending.WaitAsync(Watchdog);
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("tool call timed out after 100ms", failure.Error.Message);
        Assert.Equal(TimeoutPolicy.ToolTimeoutCode, failure.Error.Info?.Code);
    }

    // ── contract（上游 1 条）───────────────────────────────────────────────────

    [Fact]
    public void ExposesTheOwnedCodeConstant() =>
        Assert.Equal("TOOL_TIMEOUT", TimeoutPolicy.ToolTimeoutCode);

    // ── disposal（上游 1 条）───────────────────────────────────────────────────

    [Fact]
    public async Task RemovesItsExecuteListenerWhenThePluginFiberDisposes()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var runtime = Runtime(ctx);

        AbortSignal? seen = null;
        runtime.At(ctx).Register(Tool("probe", run =>
        {
            seen = run.Signal;
            return Task.FromResult<object?>("ok");
        }, timeoutMs: 10_000));

        var fiber = await ctx.Plugin(TimeoutPolicy.Plugin).AwaitAsync();
        var upstream = new AbortController().Signal;
        _ = await runtime.ExecuteAsync(Call("probe", upstream)).WaitAsync(Watchdog);
        Assert.NotSame(upstream, seen);

        await fiber.DisposeAsync();

        _ = await runtime.ExecuteAsync(Call("probe", upstream)).WaitAsync(Watchdog);
        // 卸载之后工具体看到的是**调用方那条**：包装器已经不在瀑布里了。
        Assert.Same(upstream, seen);
    }

    // ── real-load-path（上游 2 条）──────────────────────────────────────────────

    [Fact]
    public async Task TheDeclarationCarriesItsNameAndItsToolsDependency()
    {
        // 上游那两条判的是 ESM 的"默认导出陷阱"（`{ default: module }` 会让加载器丢掉
        // `name` / `inject`）。本仓的插件是声明对象（`C036`：没有 default 与具名导出之分），
        // 那个陷阱**构造不出来**；能构造出来、也确实是同一件事的是"依赖表在不在"——
        // 少了 `tools` 这一格，插件会在一个没有注册表的进程里激活，然后从构造函数里抛。
        Assert.Equal("timeout-policy", TimeoutPolicy.Plugin.Name);
        Assert.Equal(TimeoutPolicy.PluginName, TimeoutPolicy.Plugin.Name);
        Assert.True(TimeoutPolicy.Plugin.Inject.ContainsKey(ToolRuntime.ServiceName));

        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        var fiber = await ctx.Plugin(TimeoutPolicy.Plugin).AwaitAsync();

        // 正对照：同一只 ctx 上直接构造会抛，所以上面那次"没抛"只可能是 fiber 根本没激活。
        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = new TimeoutPolicy(ctx);
        });
        Assert.Equal(FiberState.Pending, fiber.State);
    }

    [Fact]
    public async Task BootsOverTheRegistryDeclarationAndWrapsABudgetedTool()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var runtime = Runtime(ctx);
        AbortSignal? seen = null;
        runtime.At(ctx).Register(Tool("fast", run =>
        {
            seen = run.Signal;
            return Task.FromResult<object?>("ok");
        }, timeoutMs: 5_000));

        var fiber = await ctx.Plugin(TimeoutPolicy.Plugin).AwaitAsync();
        Assert.Equal(FiberState.Active, fiber.State);

        var upstream = new AbortController().Signal;
        var result = await runtime.ExecuteAsync(Call("fast", upstream)).WaitAsync(Watchdog);

        Assert.False(ToolOutcomes.IsError(result));
        Assert.NotSame(upstream, seen);
        await fiber.DisposeAsync();
    }

    // ── 自有判据（上游 12 条里没有的那一格）────────────────────────────────────

    [Fact]
    public async Task KeepsTheRegistryOutcomeWhenAnOuterDeadlineFiredFirst()
    {
        var (ctx, time) = await MountedAsync();
        var runtime = Runtime(ctx);
        // 内层预算 500ms——这轮**不会响**；它只是跟着外层那条一起中止。
        var (tool, entered) = Cooperative("slow", 500);
        runtime.At(ctx).Register(tool);

        // 外层包装器：自己一条 100ms 的死线（码 OUTER_TIMEOUT）。后注册但 prepend 到最前，
        // 于是它是最外层——先换信号，超时策略在它的里面。
        _ = ctx.On(
            ToolEvents.Execute,
            args =>
            {
                var execution = (ToolExecution)args[0]!;
                var next = (Func<object?>)args[^1]!;
                return OuterAsync(execution, next, time);
            },
            prepend: true);

        var pending = runtime.ExecuteAsync(Call("slow", new AbortController().Signal));
        await entered.WaitAsync(Watchdog);
        time.Advance(TimeSpan.FromMilliseconds(150));
        var result = await pending.WaitAsync(Watchdog);

        // **这一条是上游那 12 个 `it` 都没钉住的那一格**（上游的注释明说 `timeoutOf` 要按码
        // 限定，就是为了不让"外层那条先响的死线"被读成自己超时，但它的判据里没有任何一条
        // 构造得出来）。结论必须停在注册表自己的取消上：如果这里读成 `TOOL_TIMEOUT`，
        // 模型看到的失败原因就与事实不符——超时的是外层那条包装器，不是这个工具的预算。
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(ToolOutcomes.AbortedCode, failure.Error.Info?.Code);
        Assert.NotEqual(TimeoutPolicy.ToolTimeoutCode, failure.Error.Info?.Code);
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────

    private static async Task<(Context Ctx, ManualTime Time)> MountedAsync()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var time = new ManualTime();
        _ = new TimeoutPolicy(ctx, time);
        return (ctx, time);
    }

    private static ToolRuntime Runtime(Context ctx) =>
        ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
        ?? throw new InvalidOperationException("the tools service is not mounted");

    private static Dictionary<string, object?> Args() => new(StringComparer.Ordinal);

    private static ToolExecutionInput Call(string name, AbortSignal signal) =>
        new(new ToolCallId("c1"), name, Args(), signal);

    private static string Text(IReadOnlyList<ContentBlock> content) =>
        Assert.IsType<TextBlock>(content[0]).Text;

    /// <summary>上游 <c>cooperativeTool</c>：只在 <c>exec.signal</c> 中止时落定，回一段文本。</summary>
    /// <param name="name">工具名。</param>
    /// <param name="timeoutMs">声明的预算。</param>
    /// <returns>工具定义，以及"工具体已经开跑"的信号。</returns>
    /// <remarks>
    /// <b>自带"进场"信号，因为顺序在这里是判据。</b> "取消先到"与"超时先到"两条判据都必须先
    /// 确认工具体已经开跑，再分别按取消／拨表推进——靠"`ExecuteAsync` 一定同步跑到第一个 await"
    /// 这种时序推断会让两条判据在同一个时序假设上一起错。
    /// </remarks>
    private static (ToolDefinition Tool, Task Entered) Cooperative(string name, int timeoutMs)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tool = Tool(name, async run =>
        {
            entered.TrySetResult();
            await UntilAbortedAsync(run.Signal);
            return "stopped cooperatively";
        }, timeoutMs);
        return (tool, entered.Task);
    }

    /// <summary>上游 <c>abortThrowingTool</c>：中止时抛自己的 provider 级错误（web 那种形状）。</summary>
    /// <param name="name">工具名。</param>
    /// <param name="timeoutMs">声明的预算。</param>
    /// <returns>工具定义。</returns>
    private static ToolDefinition AbortThrowing(string name, int timeoutMs) =>
        Tool(name, async run =>
        {
            await UntilAbortedAsync(run.Signal);
            throw new HarnessError("web fetch aborted", "WEB_ABORTED");
        }, timeoutMs);

    /// <summary>等到信号中止为止（已经中止就立刻返回），带上界。</summary>
    /// <param name="signal">要等的信号。</param>
    /// <returns>中止之后完成。</returns>
    /// <remarks>
    /// <b>上界不是保险，是判据的形状。</b> 少了它，"实现从没把信号递给工具"这条缺陷的症状是
    /// 整份判据挂住（没有汇总行，谁也读不出红），而不是一条可读的失败。
    /// </remarks>
    private static async Task UntilAbortedAsync(AbortSignal signal)
    {
        if (signal.IsAborted)
        {
            return;
        }

        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = signal.Token.Register(() => stop.TrySetResult());
        await stop.Task.WaitAsync(Watchdog).ConfigureAwait(false);
    }

    /// <summary>外层包装器：换一条自己的死线（码 <c>OUTER_TIMEOUT</c>），委派，然后还原。</summary>
    /// <param name="execution">这次调用的执行身份。</param>
    /// <param name="next">瀑布的下一段。</param>
    /// <param name="time">时间源（与内层同一个，于是两条死线一起受拨表控制）。</param>
    /// <returns>派发结论。</returns>
    /// <remarks>
    /// <b>它冒充的是"另一个 <c>tools/execute</c> 包装器"</b>（上游注释里那种"另一次环绕包装器的
    /// 计时器先响"）。它<b>不</b>替换结论——这一条判的是超时策略会不会把别人的超时认成自己的。
    /// </remarks>
    private static async Task<object?> OuterAsync(ToolExecution execution, Func<object?> next, ManualTime time)
    {
        using var deadline = Timeouts.Deadline(execution.Signal, 100, "OUTER_TIMEOUT", time);
        var upstream = execution.Signal;
        execution.Signal = deadline.Signal;
        try
        {
            return await ToolOutcomes.SettleResultAsync(next()).ConfigureAwait(false);
        }
        finally
        {
            execution.Signal = upstream;
        }
    }

    /// <summary>一个回显 <c>ok</c> 的最小工具定义（上游 <c>defineContentToolFixture</c> 的窄版）。</summary>
    /// <param name="name">工具名。</param>
    /// <param name="execute">工具体；省略表示立刻回 <c>ok</c>。</param>
    /// <param name="timeoutMs">声明的预算；省略表示没有截止时间。</param>
    /// <returns>工具定义。</returns>
    private static ToolDefinition Tool(
        string name,
        Func<ToolRunContext, Task<object?>>? execute = null,
        int? timeoutMs = null) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = $"tool {name}",
            Parameters = Args(),
            TimeoutMs = timeoutMs,
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, run) => execute is null ? Task.FromResult<object?>("ok") : execute(run),
        });
}
