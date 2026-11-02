namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// `run_code` 与 <see cref="PtcCalls"/> 的接线（§217，B3.9h 收尾）：换策略取消的是**整段运行**。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片补的是 §216 查出来的最大缺口。</b> §195 落了 <see cref="PtcCalls"/>、八条判据全绿，
/// §212 的计划也写着"桥里直接用"——但全仓 <c>new PtcCalls</c> 只命中它自己的测试。后果不是
/// "少了一处调用"，而是 <c>sandbox/mode</c> 切换**不会中止**一个正在写盘的程序，也不会让下一个
/// 调用等它清理完。判据"绿"在这里再一次骗人：<see cref="PtcCalls"/> 的判据全在它自己的层上，
/// 而它**没有下游**时那一层判得再准也与 <c>run_code</c> 无关。
/// </para>
/// <para>
/// <b>接的是上游 <c>ptc.ts</c> 751 行那一句，不是"在桥里加一层"。</b>
/// <c>runtime.sandboxMode === undefined || exec.agent === undefined</c> 时直接跑，否则
/// <c>calls.run(session.id, exec.signal, () =&gt; resolveSandboxPolicy(exec).mode, run)</c>：
/// 包住的是**整个 <c>run</c> 闭包**，于是升级审批与工作目录读取都在里面。所以本文件里
/// "换模式"的观察面有三个，各自一个判据：程序本体收到的 <c>request.Signal</c>、审批通道收到的
/// 信号、目录接缝收到的信号。少判一个，"包住的只是程序"这种写法就绿了。
/// </para>
/// <para>
/// <b>一条 1:1 抄上游（<c>ptc.spec.ts</c> 2423 行的 <c>it.each</c>）：</b>
/// <c>cancels an outstanding approval after caller|policy cancellation without launching the program</c>。
/// 它把"取消"的两个来源放在同一格里，正是为了让"只接了调用方那一路"的写法露馅——
/// 上游那句 <c>AbortSignal.any([signal, controller.signal])</c> 的两半各判一次。
/// </para>
/// <para>
/// <b>不判拆解那一格。</b> 上游 <c>ptc-calls.spec.ts</c> 有一条"拆解只在调用停下之后完成"，
/// 本仓它在 <c>PtcCallsTests</c> 上判过；在这里判要主动拆 <see cref="Context"/> 的 fiber，而
/// <c>C320</c>（<c>Fiber.DisposeAsync</c> 对未装载 fiber 的竞态）会让那条判据变成"整类无汇总行"。
/// 等 <c>C320</c> 单独立片之后再把这一格搬过来。
/// </para>
/// </remarks>
public sealed class RunCodeCallsTests
{
    private const string RunCode = ToolRuntime.RunCodeName;

    private static readonly SandboxModeEvent SameAsStanding = new(SandboxMode.WorkspaceWrite);

    /// <summary>上游 2423 的 <c>it.each</c>：审批等着的时候被取消 ⇒ 程序不启动。</summary>
    /// <param name="source">取消从哪里来：调用方，或一次策略变更。</param>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>两格必须都判。</b> 上游那一句写在 <c>calls.run</c> 里面：交给 <c>run</c> 的是
    /// <c>AbortSignal.any([signal, controller.signal])</c> 的合成，所以审批拿到的既可能是调用方
    /// 那一路、也可能是策略变更那一路。只判 <c>caller</c> 一格，"审批收的是外层信号"这种写法
    /// （§217 之前的样子）照样绿——而它正好会放过一个**正在等批准的**程序。
    /// </para>
    /// <para>
    /// 期望值照上游抄：<c>isError</c> ＋ <c>runtime.lastRequest</c> 未被写（"没派发"）。
    /// 另外钉一句本仓多出来的观察面——审批接缝收到的信号**确实中止了**：只判"程序没启动"的话，
    /// 一句话"审批超时"也能让它绿。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("caller")]
    [InlineData("policy")]
    public async Task CancelsAnOutstandingApprovalWithoutLaunchingTheProgram(string source)
    {
        var stack = await MountedAsync();
        var approval = new HangingApproval();
        _ = stack.Ctx.Provide(ToolRuntime.ApprovalServiceName, approval);
        var controller = new AbortController();

        var call = stack.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-approval"),
            RunCode,
            EscalatingArgs(),
            controller.Signal,
            Agent: new AgentKey("escalating")));

        await Within(approval.Asked, "the approval request");

        if (source == "caller")
        {
            controller.Abort(new InvalidOperationException("tool call aborted"));
        }
        else
        {
            // 准入模式是 workspace-write（会话日志的缺省），改成只读就是"换策略"。
            stack.SetMode(SandboxMode.ReadOnly);
        }

        var result = await Within(call, "the cancelled call");

        Assert.True(result.Value is ToolExecutionResult.Failure);
        Assert.Empty(stack.PtcRuntime.Requests);
        Assert.True(approval.Signal!.IsAborted);
    }

    /// <summary>换策略时**正在跑的程序本体**被中止（这是 <see cref="PtcCalls"/> 接线的第一条后果）。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>自有判据：上游没有这一格。</b> 上游的 <c>ptc.spec.ts</c> 只判了"审批中"（2423 行）与
    /// "拆解"两处，没有一条判"程序已经跑起来之后改模式"。而 <c>PtcCalls</c> 存在的理由正是这个
    /// ——"一句话把 mode 改成只读"要让**正在写盘的那个程序**停下来。这一格此前唯一的守卫是
    /// 实现注释，删掉整段 <c>calls.run</c> 一条判据都不红。
    /// </para>
    /// <para>
    /// <b>判的是原因，不是"中止了"。</b> <c>request.Signal</c> 在正常运行结束时也会被桥中止
    /// （`run_code settled`），所以 <c>IsAborted</c> 单独一个不够——把它删掉，这条判据照样能
    /// 读出 <c>true</c>。<see cref="PtcCalls.ModeChangedMessage"/> 是唯一能区分"谁来叫停"的东西。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task CancelsTheRunningProgramWhenTheSandboxModeChanges()
    {
        var stack = await MountedAsync();
        var started = Gate();
        var release = Gate();
        var program = default(AbortSignal);
        stack.PtcRuntime.Run = request =>
        {
            program = request.Signal!;
            started.TrySetResult();
            return Halted(request.Signal!, release.Task);
        };

        var call = RunAsync(stack, ProgramArgs(), new AgentKey("running"));
        await Within(started.Task, "the program start");

        stack.SetMode(SandboxMode.ReadOnly);

        await Within(call, "the call");

        Assert.True(program!.IsAborted);
        Assert.Equal(
            PtcCalls.ModeChangedMessage,
            Assert.IsType<InvalidOperationException>(program.Reason).Message);
    }

    /// <summary>正对照：把模式设成**同一个值**不算换策略，程序照跑（上游 <c>ptc-calls.spec.ts</c> 30 行）。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>没有这一条，上一条可以被"任何 <c>sandbox/mode</c> 事件都取消"满足。</b> 上游把这两格写
    /// 在同一个用例里（先 <c>workspace-write</c> 再 <c>read-only</c> 再 <c>danger-full-access</c>），
    /// 分别证明"同值不动"与"异值即停"。本仓把它们拆成两条判据、共用一支夹具：拆开的理由是这个
    /// 文件要判的是 <c>run_code</c> 的观察面，而不是 <see cref="PtcCalls"/> 的内部时序。
    /// </remarks>
    [Fact]
    public async Task KeepsTheProgramRunningWhenTheModeIsSetToTheSameValue()
    {
        var stack = await MountedAsync();
        var started = Gate();
        var release = Gate();
        var program = default(AbortSignal);
        stack.PtcRuntime.Run = request =>
        {
            program = request.Signal!;
            started.TrySetResult();
            return Halted(request.Signal!, release.Task);
        };

        var call = RunAsync(stack, ProgramArgs(), new AgentKey("running"));
        await Within(started.Task, "the program start");

        stack.Target.Append(SameAsStanding);
        await SettledWindow();

        Assert.False(program!.IsAborted);
        Assert.False(call.IsCompleted);

        release.TrySetResult();
        Assert.False((await Within(call, "the call")).Value is ToolExecutionResult.Failure);
    }

    /// <summary>正对照：**别的会话**改模式不影响这一条调用（上游 <c>ptc-calls.spec.ts</c> 29 行）。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>它钉的是"登记时用的会话 id"。</b> 上游在使用例里顺手改了另一个会话的模式，证明取消是
    /// 按 <c>session.id</c> 找的。本仓的登记入口是 <see cref="ToolRuntime"/> 的会话接缝
    /// （<c>SessionOf</c>），接缝给错会话、或者监听器不看会话，这一条就会红。
    /// </remarks>
    [Fact]
    public async Task IgnoresAModeChangeInAnotherSession()
    {
        var stack = await MountedAsync();
        var started = Gate();
        var release = Gate();
        var program = default(AbortSignal);
        stack.PtcRuntime.Run = request =>
        {
            program = request.Signal!;
            started.TrySetResult();
            return Halted(request.Signal!, release.Task);
        };

        var call = RunAsync(stack, ProgramArgs(), new AgentKey("running"));
        await Within(started.Task, "the program start");

        stack.Store.Create(id: new SessionId("another")).Append(new SandboxModeEvent(SandboxMode.ReadOnly));
        await SettledWindow();

        Assert.False(program!.IsAborted);
        Assert.False(call.IsCompleted);

        release.TrySetResult();
        Assert.False((await Within(call, "the call")).Value is ToolExecutionResult.Failure);
    }

    /// <summary>正对照：**调用方**中止照样到得了程序（合成信号的另一路）。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>它钉的是 <c>AbortSignal.Any(signal, controller.Signal)</c> 里那第一路。</b> 写成
    /// <c>run(controller.Signal)</c>（只留策略那一路）时，上一条与这一条之外的三条判据全绿，
    /// 而"用户按下停止"从此再也停不下一个程序。
    /// </remarks>
    [Fact]
    public async Task ReachesTheProgramWhenTheCallerAbortsMidRun()
    {
        var stack = await MountedAsync();
        var started = Gate();
        var release = Gate();
        var program = default(AbortSignal);
        stack.PtcRuntime.Run = request =>
        {
            program = request.Signal!;
            started.TrySetResult();
            return Halted(request.Signal!, release.Task);
        };

        var controller = new AbortController();
        var call = stack.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-cancel"),
            RunCode,
            ProgramArgs(),
            controller.Signal,
            Agent: new AgentKey("running")));

        await Within(started.Task, "the program start");
        controller.Abort(new InvalidOperationException("caller went away"));

        await Within(call, "the call");

        Assert.True(program!.IsAborted);
        Assert.Equal("caller went away", Assert.IsType<InvalidOperationException>(program.Reason).Message);
    }

    /// <summary>换策略之后的下一次调用，要等前驱**连清理都做完**才被准入，且读的是新模式。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>这是 <see cref="PtcCalls"/> 守的那条不变量唯一的接缝级观察面。</b>
    /// <c>PtcCallsTests</c> 上判过同一个时序，但那是在它自己的层上；接进 <c>run_code</c> 之后
    /// 真正要问的是"两个 <c>RunProgramAsync</c> 会不会重叠"。所以这里用**两次真实调用**：
    /// 第一次被取消、清理被夹具卡住，第二次在卡住期间起跑——它必须停在那里。
    /// </para>
    /// <para>
    /// 三条断言缺一不可：① 卡住期间运行时只收到一次派发（"没重叠"）；② 时间线上
    /// <c>start#2</c> 在 <c>cleanup#1</c> 之后（"等的是清理，不是中止"）；③ 第二次派发带的策略
    /// 已经是只读（"模式是准入那一刻读的"）。只判 ① 的话，一个"等一拍就放行"的实现也能绿。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task WaitsForTheCanceledPredecessorToFinishCleaningUpBeforeAdmittingTheNext()
    {
        var stack = await MountedAsync();
        var started = Gate();
        var cleanup = Gate();
        var aborted = Gate();
        var timeline = new List<string>();
        var runs = 0;
        stack.PtcRuntime.Run = async request =>
        {
            var index = ++runs;
            timeline.Add($"start#{index}");
            if (index > 1)
            {
                return new PtcRunResult([]);
            }

            started.TrySetResult();
            await WaitUntilAborted(request.Signal!);
            timeline.Add("aborted#1");
            aborted.TrySetResult();
            await cleanup.Task;
            timeline.Add("cleanup#1");
            return new PtcRunResult([]);
        };

        var key = new AgentKey("queued");
        var first = RunAsync(stack, ProgramArgs(), key);
        await Within(started.Task, "the program start");

        stack.SetMode(SandboxMode.ReadOnly);

        // 等的是"中止到了程序"，**不是**"这次调用结束了"：它按设计正卡在下面那道清理闸门上。
        await Within(aborted.Task, "the abort reaching the program");

        // 第一次的清理还卡在夹具里：它会一直占着"已取消未结算"这一格，第二次因此不许起跑。
        stack.PtcRuntime.Run = request =>
        {
            timeline.Add($"start#{++runs}");
            return Task.FromResult(new PtcRunResult([]));
        };
        var second = RunAsync(stack, ProgramArgs(), key, callId: "call-2");
        await SettledWindow();

        Assert.False(second.IsCompleted);

        cleanup.TrySetResult();
        await Within(first, "the cancelled predecessor");
        await Within(second, "the successor");

        Assert.Equal("start#1|aborted#1|cleanup#1|start#2", string.Join("|", timeline));
        var admitted = Assert.IsType<SandboxExecutionPolicy>(stack.PtcRuntime.Requests[1].SandboxPolicy);
        Assert.Equal(SandboxMode.ReadOnly, admitted.Mode);
    }

    /// <summary>模式是在**等完前驱之后**读的，不是"排队之前读的"。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>这条钉的是顺序，不是取值。</b> 上一条判据的第三格（第二次派发带只读）分不出两种写法
    /// ——第二次起跑时模式已经是只读了，而 <c>request.SandboxPolicy</c> 是第 ⑥ 步**运行期**再读
    /// 一次的结果，两种写法都拿到最新值（这一格是 §217 第二轮变异才量出来的，见下）。
    /// </para>
    /// <para>
    /// <b>能分岔的只有"登记那一刻记下的是哪个模式"。</b> 它在 <see cref="PtcCalls"/> 里的唯一
    /// 消费者是"同值不取消"那次比较。于是判据要**再用一次收窄**去问它：第二次调用按最宽模式
    /// 准入（排队期间模式被改成了最宽），之后一句话把模式收回只读——按最宽登记的那次必须停，
    /// 按只读登记的（先读后等）则以为自己本来就在只读，继续在文件系统上跑。
    /// </para>
    /// <para>
    /// 上游把理由写在 <c>PtcCalls.run</c> 的注释里（"等过前驱之后再解析权限"）：反过来写，
    /// 一次收窄会让一个**排着队**的调用带着收窄之前的模式起跑，正好穿过那道策略闸门。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReadsTheModeOnlyAfterThePredecessorHasSettled()
    {
        var stack = await MountedAsync();
        var started = Gate();
        var aborted = Gate();
        var successor = Gate();
        var cleanup = Gate();
        var signals = new List<AbortSignal>();
        stack.PtcRuntime.Run = async request =>
        {
            signals.Add(request.Signal!);
            if (signals.Count > 1)
            {
                successor.TrySetResult();
                await WaitUntilAborted(request.Signal!);
                return new PtcRunResult([]);
            }

            started.TrySetResult();
            await WaitUntilAborted(request.Signal!);
            aborted.TrySetResult();
            await cleanup.Task;
            return new PtcRunResult([]);
        };

        var key = new AgentKey("hoisted");
        var first = RunAsync(stack, ProgramArgs(), key);
        await Within(started.Task, "the program start");
        stack.SetMode(SandboxMode.ReadOnly);
        await Within(aborted.Task, "the abort reaching the program");

        // 第二次调用排着队（还没登记），此刻改一次模式：它放行之后登记的是**最宽**那个。
        var second = RunAsync(stack, ProgramArgs(), key, callId: "call-2");
        await SettledWindow();
        Assert.Single(stack.PtcRuntime.Requests);

        stack.SetMode(SandboxMode.DangerFullAccess);
        cleanup.TrySetResult();
        await Within(first, "the cancelled predecessor");
        await Within(successor.Task, "the successor start");

        // 收窄：它按最宽登记，所以必须停。先读后等的写法会把它当成"本来就在只读"放过。
        stack.SetMode(SandboxMode.ReadOnly);
        await Within(second, "the narrowed successor");

        Assert.Equal(
            PtcCalls.ModeChangedMessage,
            Assert.IsType<InvalidOperationException>(signals[1].Reason).Message);
    }

    /// <summary>换策略时**正在做的目录查询**也被取消（"包住的是整段 run"的第二个落点）。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么审批那一格不够。</b> 上游 <c>run</c> 闭包里依次是"审批 → 目录 → 派发"，
    /// 把 <c>calls.run</c> 写得只包住审批也行、只包住程序也行；两条判据各自钉一个落点，
    /// 少这一条的话"目录用的是外层信号"（一个真实的写法）不会有任何红。
    /// </para>
    /// <para>
    /// <b>顺序在这一条上可判：</b>升级那一步没走（无 <c>sandbox_permissions</c>），所以目录是
    /// 第 ⑧ 步唯一的挂点；它被取消之后 <see cref="ScriptedRuntime.Requests"/> 仍然是空的
    /// ——"没有派发"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task CancelsTheWorkingDirectoryLookupWhenTheSandboxModeChanges()
    {
        var directory = new HangingDirectory();
        var stack = await MountedAsync(directory: directory);

        var call = RunAsync(stack, ProgramArgs(), new AgentKey("looking-up"));
        await Within(directory.Asked, "the directory lookup");

        stack.SetMode(SandboxMode.ReadOnly);

        await Within(call, "the cancelled call");

        Assert.True(directory.Signal!.IsAborted);
        Assert.Empty(stack.PtcRuntime.Requests);
    }

    /// <summary>有主体而没有会话接缝 ⇒ 登记这一步响亮失败，**不是**静默地不登记。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>"取不到会话就不登记"是最容易写出来的降级，也正是这条不变量最怕的。</b> 那样一次
    /// <c>sandbox/mode</c> 会放过一个正在写盘的程序，而日志上什么都看不出来。文案与桥里那一份
    /// 同一个理由：会话只有装配层知道（`C323`）。
    /// </remarks>
    [Fact]
    public async Task RefusesAnAgentOwnedProgramWithoutASessionSeam()
    {
        var stack = await MountedAsync(withSessionSeam: false);

        var result = await RunAsync(stack, ProgramArgs(), new AgentKey("stateless"));

        Assert.Equal(
            "Error: dsh-tools: run_code with an Agent requires agentSession",
            TextOf(result));
        Assert.Empty(stack.PtcRuntime.Requests);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>一次装载：上下文、存储、这个注册表被观察的那个会话、注册表本身、可编程的运行时。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Store">会话存储（用来造第二个会话）。</param>
    /// <param name="Target">会话接缝给的那个会话，也是改模式的落点。</param>
    /// <param name="Runtime_">被测的注册表。</param>
    /// <param name="PtcRuntime">可编程的运行时。</param>
    private sealed record Stack(
        Context Ctx,
        SessionStore Store,
        Session Target,
        ToolRuntime Runtime_,
        ScriptedRuntime PtcRuntime)
    {
        /// <summary>改模式：往会话里写一条 <c>sandbox/mode</c>（上游 <c>setSandboxMode</c>）。</summary>
        /// <param name="mode">新模式。</param>
        public void SetMode(SandboxMode mode) => Target.Append(new SandboxModeEvent(mode));
    }

    /// <summary>装一份 `mode: 'ptc'` 的注册表；三个接缝按需装上。</summary>
    /// <param name="withSessionSeam">装不装会话接缝（最后一条判据要它缺席）。</param>
    /// <param name="directory">目录接缝；不给就是"立刻给出 /work"。</param>
    /// <returns>装配好的服务。</returns>
    /// <remarks>
    /// <b>目录接缝是必需项，不是可选项。</b> 走 <c>calls.run</c> 的那几条判据全都带主体，而上游的
    /// 第 ⑧ 步"有代理就要工作目录"在它们上面照跑——不装它，判据会停在
    /// <c>run_code with an Agent requires workingDirectory</c> 上，看起来像"程序没启动"，
    /// 实际根本没走到派发（首版就是这么红掉五条的）。
    /// </remarks>
    private static async Task<Stack> MountedAsync(
        bool withSessionSeam = true,
        IWorkingDirectorySeam? directory = null)
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var session = store.Create(id: new SessionId("run-code-calls"));

        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = "ptc",
        }).AwaitAsync();

        if (withSessionSeam)
        {
            _ = ctx.Provide(ToolRuntime.AgentSessionServiceName, new FixedSession(session));
        }

        // 策略是**折会话日志**的：`sandbox/mode` 一变，下一次读到的模式就变。上游
        // `resolveSandboxPolicy` 做的正是这件事（`PtcCalls` 的 `mode()` 也是那时才读）。
        _ = ctx.Provide(ToolRuntime.SandboxPolicyServiceName, new LogPolicy(session));
        _ = ctx.Provide(ToolRuntime.WorkingDirectoryServiceName, directory ?? new FixedDirectory("/work"));

        var runtime = new ScriptedRuntime(ctx, "typescript");
        var runtime_ = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
        return new Stack(ctx, store, session, runtime_, runtime);
    }

    /// <summary>跑一次 <c>run_code</c>。</summary>
    /// <param name="stack">装配。</param>
    /// <param name="arguments">参数表。</param>
    /// <param name="agent">主体。</param>
    /// <param name="callId">调用 id。</param>
    /// <returns>这次调用的结论。</returns>
    private static Task<ToolExecutionResult> RunAsync(
        Stack stack,
        IReadOnlyDictionary<string, object?> arguments,
        object? agent,
        string callId = "call-1") =>
        stack.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId(callId),
            RunCode,
            arguments,
            new AbortController().Signal,
            Agent: agent));

    /// <summary>一次最普通的程序调用。</summary>
    /// <returns>参数表。</returns>
    private static IReadOnlyDictionary<string, object?> ProgramArgs() =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = "return 1",
            ["description"] = "Program",
        };

    /// <summary>要求升级到最宽模式的那一组参数。</summary>
    /// <returns>参数表。</returns>
    private static IReadOnlyDictionary<string, object?> EscalatingArgs() =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = "return 1",
            ["description"] = "Needs the network",
            ["sandbox_permissions"] = "danger-full-access",
            ["justification"] = "reach the registry",
        };

    /// <summary>折出会话日志里最后一条 <c>sandbox/mode</c> 的模式。</summary>
    /// <param name="session">会话。</param>
    /// <returns>当前模式。</returns>
    private static SandboxMode LatestMode(Session session)
    {
        var mode = SandboxMode.WorkspaceWrite;
        foreach (var evt in session.SnapshotEvents())
        {
            if (evt is SandboxModeEvent change)
            {
                mode = change.Mode;
            }
        }

        return mode;
    }

    /// <summary>一条不在完成线程上内联跑的闸门（理由同 <c>PtcCallsTests</c>）。</summary>
    /// <returns>闸门。</returns>
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>等一条信号中止；它中止之后立刻返回这次的运行结论。</summary>
    /// <param name="signal">程序收到的信号。</param>
    /// <param name="release">夹具的放行闸门（"程序自己跑完了"那一支）。</param>
    /// <returns>一次成功的运行结论。</returns>
    private static async Task<PtcRunResult> Halted(AbortSignal signal, Task release)
    {
        var stopped = Gate();
        using var registration = signal.Token.Register(() => stopped.TrySetResult());
        await Task.WhenAny(release, stopped.Task).ConfigureAwait(false);
        return new PtcRunResult([]);
    }

    /// <summary>等一条信号中止（不要结论）。</summary>
    /// <param name="signal">被等的信号。</param>
    /// <returns>中止之后的完成。</returns>
    private static async Task WaitUntilAborted(AbortSignal signal)
    {
        var stopped = Gate();
        using var registration = signal.Token.Register(() => stopped.TrySetResult());
        await stopped.Task.ConfigureAwait(false);
    }

    /// <summary>一个**有界**的"什么都没有发生"窗口。</summary>
    /// <returns>窗口走完的完成。</returns>
    /// <remarks>
    /// <b>判"没发生"只能靠等。</b> 这里付 150 毫秒是有意的：上面三条正对照要证明的东西
    /// （信号没中止、调用没结束）**没有任何事件**可以等。窗口给足到"要是会被取消，早就到了"，
    /// 又短到整类连跑仍在一秒量级。⚠️ 别把它换成 <c>Task.Yield()</c>——那只是让出一次调度，
    /// 一个"下一拍才取消"的实现照样能绿。
    /// </remarks>
    private static Task SettledWindow() => Task.Delay(TimeSpan.FromMilliseconds(150));

    /// <summary>一个有 10 秒上限的等待：挂住要变成一条点名的红，而不是把测试进程吊死。</summary>
    /// <param name="task">被等的任务。</param>
    /// <param name="what">超时时要点名的那件事。</param>
    /// <returns>判据的完成。</returns>
    private static async Task Within(Task task, string what)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(winner, task), what + " did not settle within 10 s");

        await task;
    }

    /// <summary>同上，带结果的那一半。</summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="task">被等的任务。</param>
    /// <param name="what">超时时要点名的那件事。</param>
    /// <returns>任务的结果。</returns>
    private static async Task<T> Within<T>(Task<T> task, string what)
    {
        await Within((Task)task, what);

        return await task;
    }

    /// <summary>失败文案（成功时给一句能一眼看出"不该成功"的占位）。</summary>
    /// <param name="result">结论。</param>
    /// <returns>文案。</returns>
    private static string TextOf(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Failure failure => Assert.IsType<TextBlock>(failure.Content[0]).Text,
        ToolExecutionResult.Success success => "unexpected success: " + success.Content.Count,
        _ => "unexpected result shape",
    };

    /// <summary>作用域键：只带一个身份。</summary>
    /// <param name="Id">身份。</param>
    private sealed record AgentKey(string Id);

    /// <summary>会话接缝的替身：任何代理都映射到同一个会话。</summary>
    /// <param name="session">那个会话。</param>
    private sealed class FixedSession(Session session) : IAgentSessionSeam
    {
        /// <summary>照给的会话。</summary>
        /// <param name="agent">代理（这里不看）。</param>
        /// <returns>会话。</returns>
        public Session SessionOf(object agent) => session;
    }

    /// <summary>策略接缝的替身：**每一次**都折会话日志的当前模式。</summary>
    /// <param name="session">会话。</param>
    /// <remarks>
    /// <b>不能缓存。</b> 缓存的话"准入那一刻读的是新模式"就判不出来了：第二次调用会拿到第一次
    /// 读到的值。上游 <c>resolveSandboxPolicy(exec)</c> 每次调用都重新折一遍日志。
    /// </remarks>
    private sealed class LogPolicy(Session session) : ISandboxPolicySeam
    {
        /// <summary>照当前模式回一份策略。</summary>
        /// <param name="agent">代理。</param>
        /// <returns>策略。</returns>
        public SandboxExecutionPolicy Resolve(object? agent) => new(LatestMode(session), "/work");
    }

    /// <summary>审批接缝的替身：把信号记下来，然后**一直等**到被取消。</summary>
    /// <remarks>
    /// <b>它自己不放行。</b> 取消必须来自被测代码——这正是那两条判据要证明的事：一次
    /// <c>sandbox/mode</c>（或调用方）能到达一次**正在等批准**的提问。
    /// </remarks>
    private sealed class HangingApproval : IToolApprovalSeam
    {
        private readonly TaskCompletionSource _asked = Gate();

        /// <summary>提问时收到的信号。</summary>
        public AbortSignal? Signal { get; private set; }

        /// <summary>"审批通道被问到了"这一格。</summary>
        public Task Asked => _asked.Task;

        /// <summary>挂到信号中止为止，然后把原因抛出去（上游 <c>throwIfAborted</c>）。</summary>
        /// <param name="agent">代理。</param>
        /// <param name="toolName">工具名。</param>
        /// <param name="callId">调用 id。</param>
        /// <param name="reason">理由。</param>
        /// <param name="signal">这次提问的信号。</param>
        /// <returns>人的决定（只有没被取消时才拿得到）。</returns>
        public async Task<ApprovalOutcome> RequestToolApprovalAsync(
            object agent,
            string toolName,
            ToolCallId? callId,
            string? reason,
            AbortSignal? signal)
        {
            Signal = signal;
            _asked.TrySetResult();
            await WaitUntilAborted(signal!).ConfigureAwait(false);
            signal!.ThrowIfAborted();
            return ApprovalOutcome.AllowedOnce;
        }
    }

    /// <summary>目录接缝的替身：立刻给出一个固定目录。</summary>
    /// <param name="directory">那个目录。</param>
    private sealed class FixedDirectory(string directory) : IWorkingDirectorySeam
    {
        /// <summary>照给的目录。</summary>
        /// <param name="agent">代理（这里不看）。</param>
        /// <param name="signal">这次运行的信号（这里不挂）。</param>
        /// <returns>目录。</returns>
        public Task<string> EnsureAsync(object agent, AbortSignal signal) => Task.FromResult(directory);
    }

    /// <summary>目录接缝的替身：把信号记下来，然后**一直等**到被取消。</summary>
    /// <remarks>
    /// <b>不许自己放行，理由同 <see cref="HangingApproval"/>。</b> "等目录"是一个真实的长时间
    /// 操作（要建目录、要探测写权限），把它排除在取消之外正好是这一片要修的那类缺口。
    /// </remarks>
    private sealed class HangingDirectory : IWorkingDirectorySeam
    {
        private readonly TaskCompletionSource _asked = Gate();

        /// <summary>查询时收到的信号。</summary>
        public AbortSignal? Signal { get; private set; }

        /// <summary>"目录接缝被问到了"这一格。</summary>
        public Task Asked => _asked.Task;

        /// <summary>挂到信号中止为止，然后把原因抛出去。</summary>
        /// <param name="agent">代理。</param>
        /// <param name="signal">这次运行的信号。</param>
        /// <returns>目录（只有没被取消时才拿得到）。</returns>
        public async Task<string> EnsureAsync(object agent, AbortSignal signal)
        {
            Signal = signal;
            _asked.TrySetResult();
            await WaitUntilAborted(signal).ConfigureAwait(false);
            signal.ThrowIfAborted();
            return "/work";
        }
    }

    /// <summary>可编程的运行时：每个用例自己给 <see cref="Run"/>，派发过的请求逐条留痕。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="language">语言。</param>
    private sealed class ScriptedRuntime(Context ctx, string language) : PtcRuntime(ctx)
    {
        /// <summary>语言。</summary>
        public override string Language => language;

        /// <summary>隔离方式。</summary>
        public override string Isolation => "scripted";

        /// <summary>声明的沙箱模式：**非空**才会走 <c>calls.run</c>（上游 751 行的门禁）。</summary>
        public override SandboxMode? SandboxMode => Dsh.Session.SandboxMode.WorkspaceWrite;

        /// <summary>没有预算选项。</summary>
        public override PtcRuntimeTimeout? Timeout => null;

        /// <summary>派发过的请求，按派发顺序。</summary>
        public List<PtcRunRequest> Requests { get; } = [];

        /// <summary>每个用例给的程序行为；不给就是"立刻成功"。</summary>
        public Func<PtcRunRequest, Task<PtcRunResult>>? Run { get; set; }

        /// <summary>原样把请求包成运行规格。</summary>
        /// <param name="request">请求。</param>
        /// <returns>规格。</returns>
        public override PtcRunSpec Resolve(PtcRunRequest request) =>
            new(request, request.Cwd ?? "/workspace", 120_000);

        /// <summary>记一笔，然后交给自己那段行为。</summary>
        /// <param name="spec">运行规格。</param>
        /// <returns>运行结论。</returns>
        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec)
        {
            Requests.Add(spec.Request);
            return Run?.Invoke(spec.Request) ?? Task.FromResult(new PtcRunResult([]));
        }
    }
}
