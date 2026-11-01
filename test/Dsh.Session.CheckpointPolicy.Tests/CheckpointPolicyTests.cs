namespace Dsh.Session.CheckpointPolicy.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 语义耐久检查点的判据。上游 `packages/session/session-checkpoint-policy/tests/
/// session-checkpoint-policy.spec.ts` 的 **11 个 `it`**（三组），逐条对应；另有两处
/// "上游没断过的那一半"写在文件末尾。
/// </summary>
/// <remarks>
/// <para>
/// <b>夹具与上游同形：四个服务 ＋ 这个插件。</b> 上游 `setup()` 依次挂 `SessionStore` /
/// `LlmRuntime` / `SystemPrompt` / `ToolRuntime` / `TestPersistence` / 策略。本仓多一分理由：
/// 策略的依赖表里写着这四个服务名，少一个 fiber 就停在 <see cref="FiberState.Pending"/>
/// ——那正是第 11 条判据要判的事。
/// </para>
/// <para>
/// <b>"还没发生"一律由夹具给，不靠时序运气。</b> 上游用 `await Promise.resolve()` 让微任务跑一轮
/// 再断言 <c>order</c>；本仓改成"检查点监听器自己被叫到时记一个信号"，等那个信号再断言
/// "适配器／工具体还没被叫"。前者依赖"`Promise.resolve` 之后它一定已经跑到"，后者只知道
/// 一件确定的事：**检查点已经开始了**——而它没完成，后面那一段就不可能开始。
/// </para>
/// <para>
/// <b>每一条等待都有上界。</b> 实现坏掉时（比如检查点从来没被等）判据会**挂住**而不是红，
/// 而挂住的整份跑下来没有汇总行。`WaitAsync(Watchdog)` 把"等不到"变成一条可读的失败。
/// </para>
/// </remarks>
public sealed class CheckpointPolicyTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    // ── 请求边界（上游 4 条）────────────────────────────────────────────────────

    [Fact]
    public async Task AwaitsTheLiveSessionCheckpointBeforeConstructingTheDownstreamModelStream()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("request-checkpoint"));
        session.Append(new TurnStartEvent(1));

        var (started, gate, order) = Gate(ctx);
        Llm(ctx).RegisterAdapter(["mock"], new RecordingAdapter(order));

        var pending = DrainAsync(Llm(ctx).StreamAsync(Options(session.Id.Value)));
        await started.WaitAsync(Watchdog);

        // 上游 `expect(order).toEqual(['flush:start'])`：检查点卡在门上，适配器**一次都没被请求**。
        Assert.Equal(["flush:start"], order);

        gate.SetResult();
        await pending.WaitAsync(Watchdog);
        Assert.Equal(["flush:start", "flush:end", "adapter"], order);
    }

    [Fact]
    public async Task PassesTheDownstreamChunksThroughUnchanged()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("chunk-passthrough"));
        Llm(ctx).RegisterAdapter(["mock"], new RecordingAdapter([]));

        // 上游那 11 条里 `drain()` 把每个 chunk 都丢掉，于是"包裹层把 chunk 吞了"一条都不红
        // ——而它是最贵的那种缺陷：检查点对了、顺序也对了，模型却收到一条空回复。
        // 这里判两半：终态 chunk 到得了，而且**就是下游那一份**（不是被重建的）。
        var chunks = new List<StreamChunk>();
        await foreach (var chunk in Llm(ctx).StreamAsync(Options(session.Id.Value)).ConfigureAwait(false))
        {
            chunks.Add(chunk);
        }

        var finish = Assert.IsType<FinishChunk>(Assert.Single(chunks));
        Assert.Same(StopFinish.Instance, finish.Reason);
    }

    [Fact]
    public async Task DelegatesARequestWithoutALiveSessionWithoutCheckpointing()
    {
        var (ctx, _) = await SetupAsync();
        var order = new List<string>();
        _ = ctx.On(SessionStore.FlushEvent, _ => Count(order, "flush"));
        Llm(ctx).RegisterAdapter(["mock"], new RecordingAdapter(order));

        await DrainAsync(Llm(ctx).StreamAsync(Options(sessionId: null))).WaitAsync(Watchdog);

        // 上游 `expect(order).toEqual(['adapter'])`：没有会话 ⇒ 连检查点都不发。
        Assert.Equal(["adapter"], order);
    }

    [Fact]
    public async Task DelegatesAnAlreadyDetachedSessionIdWithoutCheckpointing()
    {
        var (ctx, _) = await SetupAsync();
        var order = new List<string>();
        _ = ctx.On(SessionStore.FlushEvent, _ => Count(order, "flush"));
        Llm(ctx).RegisterAdapter(["mock"], new RecordingAdapter(order));

        // 这个 id **从未**在存储里登记过：上游那句 `session === undefined ? next() : …`。
        await DrainAsync(Llm(ctx).StreamAsync(Options("detached"))).WaitAsync(Watchdog);

        Assert.Equal(["adapter"], order);
    }

    [Fact]
    public async Task DoesNotDispatchTheAdapterWhenTheCheckpointRejects()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("request-failure"));
        var order = new List<string>();
        _ = ctx.On(SessionStore.FlushEvent, _ => Fail("disk unavailable"));
        Llm(ctx).RegisterAdapter(["mock"], new RecordingAdapter(order));

        // **fail-closed 的模型侧**：检查点的拒绝穿过瀑布，适配器没有开过头。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => DrainAsync(Llm(ctx).StreamAsync(Options(session.Id.Value))).WaitAsync(Watchdog));

        Assert.Equal("disk unavailable", error.Message);
        Assert.Empty(order);
    }

    // ── 工具与步骤边界（上游 5 条）──────────────────────────────────────────────

    [Fact]
    public async Task AwaitsTheCheckpointBeforeATopLevelToolBody()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("tool-checkpoint"));
        var (started, gate, order) = Gate(ctx);
        Write(ctx, order);

        var pending = Tools(ctx).ExecuteAsync(
            Call("write-1", new AbortController().Signal, new SessionOwner(session)));
        await started.WaitAsync(Watchdog);

        Assert.Equal(["flush:start"], order);

        gate.SetResult();
        var result = await pending.WaitAsync(Watchdog);
        Assert.False(ToolOutcomes.IsError(result));
        Assert.Equal(["flush:start", "flush:end", "tool"], order);
    }

    [Fact]
    public async Task DoesNotDispatchWhenCancellationLandsDuringTheToolCheckpoint()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("tool-checkpoint-cancel"));
        var controller = new AbortController();
        var (started, gate, order) = Gate(ctx);
        Write(ctx, order);

        // 装在内层的一个环绕包装器：它在检查点**之后**才轮到。取消落在门里时，它一次都不该被叫。
        // 这条断言是上游那 11 条里没有的——而它是"fail-closed"唯一可观测的那一半，见下面。
        var innerCalls = 0;
        _ = ctx.On(ToolEvents.Execute, args =>
        {
            innerCalls += 1;
            return ((Func<object?>)args[^1]!)();
        });

        var pending = Tools(ctx).ExecuteAsync(
            Call("write-cancelled", controller.Signal, new SessionOwner(session)));
        await started.WaitAsync(Watchdog);
        Assert.Equal(["flush:start"], order);

        // 取消落在**等待检查点的那一段里**——上游判据 6 的全部内容。
        controller.Abort("cancelled during checkpoint");
        gate.SetResult();

        // 上游用 `toEqual` 逐字比对四件事：内容、isError、error.message、error.info。
        var result = await pending.WaitAsync(Watchdog);
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("tool call aborted before dispatch", failure.Error.Message);
        Assert.Equal(ToolOutcomes.AbortedName, failure.Error.Info?.Name);
        Assert.Equal(ToolOutcomes.AbortedBeforeDispatchCode, failure.Error.Info?.Code);
        Assert.Equal("Error: tool call aborted before dispatch", Text(failure.Content[0]));

        // 工具体一次都没跑：顺序表里只有检查点自己那两段。
        Assert.Equal(["flush:start", "flush:end"], order);

        // **这一句是这一条判据的牙齿所在。** 注册表自己在 `DispatchBodyAsync` 开头有同一道闸门
        // （`signal.IsAborted ⇒ AbortedBeforeDispatch`），于是"策略这一句删掉"在**结论**上看不出
        // 任何差别——变异 T8 第一轮就是这么绿着的（§204 M7 的同族：双闸门）。能分出两者的只有
        // "内层有没有被叫到"：策略自己拦住时，排在它里面的包装器一次都不运行。
        Assert.Equal(0, innerCalls);
    }

    [Fact]
    public async Task TurnsARejectedCheckpointIntoAnErrorResultWithoutRunningTheToolBody()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("tool-failure"));
        var ran = false;
        _ = ctx.On(SessionStore.FlushEvent, _ => Fail("disk unavailable"));
        Register(ctx, "write", () =>
        {
            ran = true;
            return Task.FromResult<object?>(null);
        });

        // **fail-closed 的工具侧**：拒绝变成一条错误结论（注册表收敛监听器异常），体不跑。
        var result = await Tools(ctx)
            .ExecuteAsync(Call("write-2", new AbortController().Signal, new SessionOwner(session)))
            .WaitAsync(Watchdog);

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("disk unavailable", failure.Error.Message);
        Assert.Equal("Error: disk unavailable", Text(failure.Content[0]));
        Assert.False(ran);
    }

    [Fact]
    public async Task ReusesTheOuterCheckpointForANestedToolDispatch()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("nested-tool"));
        var flushes = 0;
        _ = ctx.On(SessionStore.FlushEvent, _ =>
        {
            flushes += 1;
            return Task.CompletedTask;
        });
        Register(ctx, "nested", () => Task.FromResult<object?>(null));

        // PTC 子派发：`parent` 非空 ⇒ 复用外层那次已经做过的检查点。
        _ = await Tools(ctx).ExecuteAsync(new ToolExecutionInput(
                new ToolCallId("nested-1"),
                "nested",
                Args(),
                new AbortController().Signal,
                Agent: new SessionOwner(session),
                Parent: new object()))
            .WaitAsync(Watchdog);

        Assert.Equal(0, flushes);
    }

    [Fact]
    public async Task CheckpointsDuringPreStepProcessing()
    {
        var (ctx, _) = await SetupAsync();
        var session = Sessions(ctx).Create(id: new SessionId("post-step"));
        var flushed = new List<SessionId>();
        _ = ctx.On(SessionStore.FlushEvent, args =>
        {
            flushed.Add(((Session)args[0]!).Id);
            return Task.CompletedTask;
        });

        // 上游 `agentEvents(ctx, agent).waterfall('agent/pre-step', …, next)`。
        var decision = await AgentEvents
            .For(ctx, new TestAgent(session))
            .PreStepAsync(
                turn: 1,
                step: 1,
                messages: [],
                signal: CancellationToken.None,
                next: () => Task.FromResult<PreStepDecision>(new EnterPreStep([])))
            .WaitAsync(Watchdog);

        Assert.Equal([session.Id], flushed);

        // 内层的决定原样穿过：这条监听器只等，不改前步提议。
        Assert.IsType<EnterPreStep>(decision);
    }

    // ── 生命周期（上游 2 条）────────────────────────────────────────────────────

    [Fact]
    public async Task RemovesItsWrappersWhenTheOwningFiberIsDisposed()
    {
        var ctx = await SetupWithoutPolicyAsync();
        var session = Sessions(ctx).Create(id: new SessionId("disposed-policy"));
        var flushes = 0;
        _ = ctx.On(SessionStore.FlushEvent, _ =>
        {
            flushes += 1;
            return Task.CompletedTask;
        });
        Llm(ctx).RegisterAdapter(["mock"], new RecordingAdapter([]));

        var fiber = await ctx.Plugin(CheckpointPolicy.Plugin).AwaitAsync();
        await DrainAsync(Llm(ctx).StreamAsync(Options(session.Id.Value))).WaitAsync(Watchdog);
        Assert.Equal(1, flushes);

        await fiber.DisposeAsync();
        await DrainAsync(Llm(ctx).StreamAsync(Options(session.Id.Value))).WaitAsync(Watchdog);

        // 卸载之后**不再有检查点**。写成静态注册的话这里会是 2，而且热重载一次还会再叠一层。
        Assert.Equal(1, flushes);
    }

    [Fact]
    public async Task KeepsTheLoaderSafeDeclarationShape()
    {
        // 上游那一条判的是 ESM 的默认导出陷阱（`{ default: module }` 让加载器丢掉 name / inject），
        // 本仓的插件是声明对象（`C036`：没有 default 与具名导出之分，`C050` 已把 `unwrapExports`
        // 整块收敛成 `IPluginSource`）⇒ 那个形状**构造不出来**。能构造、也确实是同一件事的是
        // "声明里写着什么" ＋ "声明真的在拦人"这两半。
        Assert.Equal("session-checkpoint-policy", CheckpointPolicy.PluginName);
        Assert.Equal("session-checkpoint-policy", CheckpointPolicy.Plugin.Name);

        // 四个服务，一个都不能少（上游是数组，本仓是名字 → 默认配置的字典 ⇒ 判集合不判顺序）。
        Assert.Equal(
            ["llm", "sessionPersistence", "sessions", "tools"],
            CheckpointPolicy.Plugin.Inject.Keys.Order(StringComparer.Ordinal));

        // 正对照：服务齐了，同一个声明**是活的**（装得起来、判到 Active）。
        var (_, complete) = await SetupAsync();
        Assert.Equal(FiberState.Active, complete.State);

        // 去掉 tools 之后它连激活都不该发生——依赖表在挡人，不是构造函数
        // （构造函数只取 sessions，所以"直接 new 会抛"在这里**不是**正对照）。
        var (partial, pending) = await SetupWithoutToolsAsync();
        Assert.Equal(FiberState.Pending, pending.State);

        // 而且"没激活"是真的没挂上监听器：同一个会话推一次请求，一次检查点都没有。
        var flushes = 0;
        _ = partial.On(SessionStore.FlushEvent, _ =>
        {
            flushes += 1;
            return Task.CompletedTask;
        });
        var session = Sessions(partial).Create(id: new SessionId("pending-policy"));
        Llm(partial).RegisterAdapter(["mock"], new RecordingAdapter([]));
        await DrainAsync(Llm(partial).StreamAsync(Options(session.Id.Value))).WaitAsync(Watchdog);
        Assert.Equal(0, flushes);
    }

    // ── 自有判据（上游没断过的那两半）───────────────────────────────────────────

    [Fact]
    public async Task ATopLevelCallWithoutAnAgentDelegatesWithoutCheckpointing()
    {
        var (ctx, _) = await SetupAsync();
        var flushes = 0;
        var ran = false;
        _ = ctx.On(SessionStore.FlushEvent, _ =>
        {
            flushes += 1;
            return Task.CompletedTask;
        });
        Register(ctx, "write", () =>
        {
            ran = true;
            return Task.FromResult<object?>(null);
        });

        // 上游的条件是 `exec.agent === undefined || exec.parent !== undefined`，但它的 11 个 `it`
        // 里**只有 `parent` 那半有判据**（第 8 条）。"没有主体"这半从没被断过——而它是
        // "一次没有会话可检查的调用"这条路径的**唯一**入口（脚本引擎直呼、宿主补发工具结果
        // 都走这里）。给它加一次空检查点会让这条路径从"没有存储调用"变成"每次都写一遍"。
        var result = await Tools(ctx)
            .ExecuteAsync(new ToolExecutionInput(new ToolCallId("anonymous"), "write", Args(), new AbortController().Signal))
            .WaitAsync(Watchdog);

        Assert.False(ToolOutcomes.IsError(result));
        Assert.True(ran);
        Assert.Equal(0, flushes);
    }

    [Fact]
    public async Task TreatsANonSubjectAgentAsAProgrammingError()
    {
        var (ctx, _) = await SetupAsync();
        var ran = false;
        _ = ctx.On(SessionStore.FlushEvent, _ => Task.CompletedTask);
        Register(ctx, "write", () =>
        {
            ran = true;
            return Task.FromResult<object?>(null);
        });

        // **这是本仓独有的一格。** 上游的 `exec.agent` 是 `Agent | undefined`，`agent.session`
        // 由类型保证；本仓为了不让 `Dsh.Tools` 反向依赖 `Dsh.AgentLoop` 把它退成 `object?`
        // （`C309`），于是"它不是会话主体"只能在运行期判。若改成"当没有主体、原样放行"，
        // 症状是一次**静默失去检查点**的派发：日志里看不出少了什么，只有硬杀之后重放时才会发现。
        var result = await Tools(ctx)
            .ExecuteAsync(Call("not-a-subject", new AbortController().Signal, new object()))
            .WaitAsync(Watchdog);

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Contains("not a session-owning subject", failure.Error.Message, StringComparison.Ordinal);
        Assert.False(ran);
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────

    private static async Task<(Context Ctx, Fiber Fiber)> SetupAsync()
    {
        var ctx = await SetupWithoutPolicyAsync();
        var fiber = await ctx.Plugin(CheckpointPolicy.Plugin).AwaitAsync();
        return (ctx, fiber);
    }

    private static async Task<Context> SetupWithoutPolicyAsync()
    {
        var ctx = new Context();
        _ = new SessionStore(ctx);
        _ = new LlmRuntime(ctx);
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        _ = new TestPersistence(ctx);
        return ctx;
    }

    /// <summary>四个服务里**少 tools** 的那只 ctx：依赖表应当让它连激活都不发生。</summary>
    /// <returns>上下文，以及那条**停在 Pending** 的策略 fiber。</returns>
    private static async Task<(Context Ctx, Fiber Fiber)> SetupWithoutToolsAsync()
    {
        var ctx = new Context();
        _ = new SessionStore(ctx);
        _ = new LlmRuntime(ctx);
        _ = new PromptService(ctx, new SystemPromptConfig());
        _ = new TestPersistence(ctx);
        var fiber = await ctx.Plugin(CheckpointPolicy.Plugin).AwaitAsync();
        return (ctx, fiber);
    }

    /// <summary>一道可以被"开门"的检查点闸门（上游 `Promise.withResolvers` 的那个 gate）。</summary>
    /// <param name="ctx">要挂监听器的上下文。</param>
    /// <returns>检查点已经开始的信号；门；顺序表。</returns>
    /// <remarks>
    /// <b>"开始了"这个信号是本仓对 `await Promise.resolve()` 的替换。</b> 上游那条
    /// `expect(order).toEqual(['flush:start'])` 依赖"微任务跑一轮之后检查点一定已经进到
    /// 自己函数体里"；本仓不去猜时序，改由监听器自己报"我进来了"——而它没出去，
    /// 后面那一段就不可能开始。
    /// </remarks>
    private static (Task Started, TaskCompletionSource Gate, List<string> Order) Gate(Context ctx)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        _ = ctx.On(SessionStore.FlushEvent, _ =>
        {
            order.Add("flush:start");
            started.TrySetResult();
            return Release(gate.Task, order);
        });

        return (started.Task, gate, order);

        static async Task Release(Task gate, List<string> order)
        {
            await gate.ConfigureAwait(false);
            order.Add("flush:end");
        }
    }

    /// <summary>挂一个会把 "tool" 记进顺序表的最小工具（上游那个 <c>write</c>）。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="order">顺序表。</param>
    private static void Write(Context ctx, List<string> order) =>
        Register(ctx, "write", () =>
        {
            order.Add("tool");
            return Task.FromResult<object?>(null);
        });

    /// <summary>挂一个最小工具。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="name">工具名。</param>
    /// <param name="execute">工具体。</param>
    private static void Register(Context ctx, string name, Func<Task<object?>> execute) =>
        _ = Tools(ctx).At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = $"tool {name}",
            Parameters = Args(),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "null" },
                (_, _) => []),
            Execute = (_, _) => execute(),
        }));

    private static Task Count(List<string> order, string label)
    {
        order.Add(label);
        return Task.CompletedTask;
    }

    private static Task Fail(string message) => Task.FromException(new InvalidOperationException(message));

    private static async Task DrainAsync(IAsyncEnumerable<StreamChunk> stream)
    {
        await foreach (var _ in stream.ConfigureAwait(false))
        {
        }
    }

    private static SessionStore Sessions(Context ctx) =>
        ctx.Get<SessionStore>(SessionStore.ServiceName)
        ?? throw new InvalidOperationException("the sessions service is not mounted");

    private static LlmRuntime Llm(Context ctx) =>
        ctx.Get<LlmRuntime>(LlmRuntime.ServiceName)
        ?? throw new InvalidOperationException("the llm service is not mounted");

    private static ToolRuntime Tools(Context ctx) =>
        ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
        ?? throw new InvalidOperationException("the tools service is not mounted");

    private static GenerateOptions Options(string? sessionId) => new()
    {
        Provider = "mock",
        Model = "mock",
        Messages = [],
        SessionId = sessionId,
    };

    private static Dictionary<string, object?> Args() => new(StringComparer.Ordinal);

    private static ToolExecutionInput Call(string callId, AbortSignal signal, object agent) =>
        new(new ToolCallId(callId), "write", Args(), signal, Agent: agent);

    private static string Text(ContentBlock block) => Assert.IsType<TextBlock>(block).Text;
}
