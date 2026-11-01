namespace Dsh.Tools.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// <see cref="PtcCalls"/> 的判据（上游 <c>ptc-calls.spec.ts</c> 的 **4 个 <c>it</c>**，加 2 条自有）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它守的那条不变量只有一句：换了策略之后，新调用不与它取消掉的前驱重叠。</b> 四条上游判据
/// 各自钉住这句话的一个面——即刻生效、失败也要释放、等待期间能被取消、拆解要看结算。上游那四条
/// 一条都不涉及"两个前驱"，而"等**全部**前驱"恰好是实现里唯一可能写成 <c>WhenAny</c> 的地方，
/// 所以第五条是自有判据（<c>WaitsForEveryCanceledPredecessorNotJustTheFirst</c>）。
/// </para>
/// <para>
/// <b>第六条是"被取消的调用失败时也必须结算"</b>（<c>ReleasesACanceledCallThatFails…</c>）：
/// 上游 <c>releases failed calls</c> 那一条的失败调用**没有被取消**，于是它在实现里根本进不了
/// "等前驱"的那条路——把 <c>finally</c> 里的 <c>done.SetResult()</c> 删掉它照样绿。这一条把
/// 两件事叠在一起（先取消、再失败），才真正落到结算上。
/// </para>
/// <para>
/// <b>夹具的 `mode` 读的是会话日志，不是一个服务。</b> 上游 <c>ctx.sandboxPolicy.resolve()</c>
/// 在本仓还没有对应物（沙箱供应商在 B6+），而 <c>PtcCalls</c> 要的只是"准入那一刻读到的值"。
/// 于是夹具把它实现成"折最后一条 <c>sandbox/mode</c> 事件"，而"改模式"就是往会话里 append 一条
/// ——与上游 <c>setSandboxMode()</c> 做的是同一件事，只是少了那层投影。
/// </para>
/// <para>
/// <b>没有一条判据去钉 <c>for (;;)</c> 的第二轮。</b> 本仓的准入规则让那个状态不可达：任何调用
/// 只有在"没有已取消未结算的前驱"时才被放进来，而一次 <c>sandbox/mode</c> 会把**所有**模式不同的
/// 在飞调用一起取消，所以"已取消集合"一旦非空就等于整个集合——单次 <c>Task.WhenAll</c> 与循环
/// 同结果。写一条"连续两波"的判据只会是在判一个造不出来的状态（§194 的 M18 就是这么绿掉的），
/// 所以那句循环的理由写在实现里，而不是假装它有判据。
/// </para>
/// </remarks>
public sealed class PtcCallsTests
{
    private static SessionId Sid(string value) => new(value);

    /// <summary>用例的装配：上下文、存储、一个会话、一个注册表、一路调用方信号。</summary>
    /// <param name="Ctx">上下文（拆解用它）。</param>
    /// <param name="Store">会话存储（用来造第二个会话）。</param>
    /// <param name="Target">这个注册表被观察的那个会话。</param>
    /// <param name="Calls">被测的注册表。</param>
    /// <param name="Signal">调用方信号（默认永不中止）。</param>
    private sealed record Stack(Context Ctx, SessionStore Store, Session Target, PtcCalls Calls, AbortSignal Signal)
    {
        /// <summary>此刻的沙箱模式：日志里最后一条 <c>sandbox/mode</c>，缺省工作区可写。</summary>
        /// <remarks>
        /// 缺省值照上游 <c>ctx.plugin(SandboxPolicy, { mode: 'workspace-write' })</c>。它不是
        /// "随便挑一个"——第一个用例靠"改回同一个模式不取消任何东西"来钉住"同模式不算换策略"，
        /// 那条判据的期望值依赖这个缺省。
        /// </remarks>
        public SandboxMode Mode => LatestMode(Target);

        /// <summary>改模式：往会话里写一条 <c>sandbox/mode</c>。</summary>
        /// <param name="mode">新模式。</param>
        public void SetMode(SandboxMode mode) => Target.Append(new SandboxModeEvent(mode));
    }

    /// <summary>装配一份最小的注册表。</summary>
    /// <returns>装配好的服务。</returns>
    private static async Task<Stack> StartAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var session = store.Create(id: Sid("ptc-calls"));

        return new Stack(ctx, store, session, new PtcCalls(ctx), new AbortController().Signal);
    }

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

    /// <summary>一个续体不在完成线程上内联跑的闸门。</summary>
    /// <returns>闸门。</returns>
    /// <remarks>
    /// <b>这个选项不是洁癖。</b> 上游的 <c>Promise</c> 一定在微任务里兑现续体；而
    /// <see cref="TaskCompletionSource"/> 默认会把续体**内联**跑在调用 <c>SetResult()</c> 的那条栈上。
    /// 本文件里 <c>SetResult()</c> 有两处发生在中止回调里（拆解、以及测试自己按开关），内联跑
    /// 等于在 <c>Abort</c> 的栈中间把测试的后续步骤插进去——那不是"更快"，那是换了一个时序。
    /// </remarks>
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 换策略即刻生效：在飞调用被取消，而新调用要等到前驱**连清理都做完**才读到模式。
    /// </summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 上游 <c>commits policy immediately, cancels existing calls, and waits for their complete
    /// cleanup before reading the latest mode</c>。三条断言各自有牙齿：
    /// "同模式不取消"（否则任何 append 都会让调用停下）、"另一个会话的模式变更不算"
    /// （全局订阅 + 按会话 id 分桶）、"新调用读到的是**等完之后**的模式"（把顺序写反就会读到
    /// <c>read-only</c>，而那正是要挡的那件事）。最后一条的关键是第三次改模式发生在
    /// **前驱还在跑的时候**：先 <c>mode()</c> 再等的实现会拿到 <c>read-only</c>。
    /// </remarks>
    [Fact]
    public async Task CommitsPolicyImmediatelyCancelsExistingCallsAndWaitsForCleanupBeforeReadingTheMode()
    {
        var stack = await StartAsync();
        var cleanup = Gate();
        AbortSignal? oldSignal = null;

        var first = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async current =>
        {
            oldSignal = current;
            await cleanup.Task;
            return true;
        });

        var admissions = 0;
        Task<SandboxMode> Admit(AbortSignal _)
        {
            admissions++;
            return Task.FromResult(stack.Mode);
        }

        try
        {
            // 无关事件不该动任何东西。
            stack.Target.Append(new TurnStartEvent(1));

            // 另一个会话改模式：注册表面向所有会话的 sandbox/mode，但**只**取消本会话的调用。
            stack.Store.Create(id: Sid("another")).Append(new SandboxModeEvent(SandboxMode.ReadOnly));

            // 改回同一个模式：没有换策略，不取消。
            stack.SetMode(SandboxMode.WorkspaceWrite);
            Assert.False(oldSignal!.IsAborted);

            stack.SetMode(SandboxMode.ReadOnly);
            Assert.Equal(SandboxMode.ReadOnly, stack.Mode);
            Assert.True(oldSignal.IsAborted);

            // 准入要等前驱清理完：此刻连 mode() 都还没读。
            var second = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, Admit);
            Assert.Equal(0, admissions);

            // 前驱还在跑的时候再改一次模式：新调用必须读到**这一个**。
            stack.SetMode(SandboxMode.DangerFullAccess);
            cleanup.SetResult();
            await Within(first, "the canceled predecessor");

            Assert.Equal(SandboxMode.DangerFullAccess, await Within(second, "the admitted call"));
        }
        finally
        {
            cleanup.TrySetResult();
            await Within(first, "the canceled predecessor (cleanup)");
        }
    }

    /// <summary>失败的调用也要释放：它不能留在册上挡住后来者。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 上游 <c>releases failed calls and allows same-policy calls to overlap</c>。这里的
    /// <paramref name="stack"/> 上有一个**没有被取消**的在飞调用：它必须不挡路（同模式重叠），
    /// 否则第三条断言会挂住而不是变红——所以用 <see cref="Within{T}(Task{T}, string)"/> 兜住。
    /// </remarks>
    [Fact]
    public async Task ReleasesFailedCallsAndAllowsSamePolicyCallsToOverlap()
    {
        var stack = await StartAsync();
        var cleanup = Gate();

        var first = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async _ =>
        {
            await cleanup.Task;
            return true;
        });

        try
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                stack.Calls.RunAsync<bool>(stack.Target.Id, stack.Signal, () => stack.Mode, _ =>
                    throw new InvalidOperationException("failed call")));
            Assert.Equal("failed call", failure.Message);

            // 失败已经结算，而第一个调用还在飞（同模式）——它不许挡住这一条。
            Assert.Equal(
                "next",
                await Within(
                    stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, _ => Task.FromResult("next")),
                    "a same-policy call behind a running one"));
        }
        finally
        {
            cleanup.TrySetResult();
            await Within(first, "the running call");
        }
    }

    /// <summary>
    /// 等前驱的时候调用方取消：新调用必须抛**调用方给的那个原因**，而且一次都不许进。
    /// </summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 上游 <c>honors cancellation while waiting for a canceled predecessor</c>。判据钉的是
    /// <c>rejects.toThrow('caller canceled')</c>——也就是**那条 message**，因为上游抛的就是
    /// <c>throwIfAborted()</c> 拿到的那个 <c>Error</c>；本仓原样重抛
    /// （<see cref="AbortSignal.ThrowIfAborted"/>），所以两边的 message 逐字相同。
    /// </remarks>
    [Fact]
    public async Task HonorsCancellationWhileWaitingForACanceledPredecessor()
    {
        var stack = await StartAsync();
        var cleanup = Gate();

        var first = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async _ =>
        {
            await cleanup.Task;
            return true;
        });

        var controller = new AbortController();
        var admissions = 0;

        try
        {
            stack.SetMode(SandboxMode.ReadOnly);

            var second = stack.Calls.RunAsync(stack.Target.Id, controller.Signal, () => stack.Mode, _ =>
            {
                admissions++;
                return Task.FromResult("unexpected");
            });

            controller.Abort(new InvalidOperationException("caller canceled"));
            cleanup.SetResult();
            await Within(first, "the canceled predecessor");

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Within(second, "the canceled call"));
            Assert.Equal("caller canceled", failure.Message);
            Assert.Equal(0, admissions);
        }
        finally
        {
            cleanup.TrySetResult();
            await Within(first, "the canceled predecessor (cleanup)");
        }
    }

    /// <summary>拆解：先置位、再中止、再等结算；置位之后连没有前驱的调用也拒。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 上游 <c>unloads the registry only after calls stop and refuses late admission</c>。
    /// 三段顺序各有对应的断言：<c>stopped</c> 证明中止真的到了在飞调用；拆解**没完成**之前
    /// 那次迟到调用被拒；结算之后新的调用同样被拒——最后一条是"置位"那一步的判据，
    /// 少了它，一个只在拆解时才检查 <c>_disposed</c> 的实现（等完前驱就当作没事）也能绿。
    /// </remarks>
    [Fact]
    public async Task UnloadsTheRegistryOnlyAfterCallsStopAndRefusesLateAdmission()
    {
        var stack = await StartAsync();
        var cleanup = Gate();
        var stopped = Gate();
        var registration = default(CancellationTokenRegistration);

        var first = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async current =>
        {
            registration = current.Token.Register(() => stopped.TrySetResult());
            await cleanup.Task;
            return true;
        });

        var disposed = stack.Ctx.Fiber.DisposeAsync();

        try
        {
            await Within(stopped.Task, "the in-flight abort");

            // 拆解卡在结算上：这一条会先等前驱，再撞上"已经置位"。
            var late = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, _ =>
                Task.FromResult("unexpected"));

            cleanup.SetResult();
            await Within(first, "the in-flight call");
            Assert.Equal(
                "PTC tool registry disposed",
                (await Assert.ThrowsAsync<InvalidOperationException>(() => Within(late, "the late call"))).Message);

            await Within(disposed, "the disposal");

            // 拆解完成之后，连"没有前驱可等"的调用也一样被拒。
            var after = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, _ =>
                Task.FromResult("unexpected"));
            Assert.Equal(
                "PTC tool registry disposed",
                (await Assert.ThrowsAsync<InvalidOperationException>(() => Within(after, "the call after disposal"))).Message);
        }
        finally
        {
            cleanup.TrySetResult();
            registration.Dispose();
            await Within(first, "the in-flight call (cleanup)");
        }
    }

    /// <summary>等的是**全部**已取消的前驱，不是最先完成的那一个。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// 上游没有这一条。两次同模式的调用可以重叠在飞（<see cref="ReleasesFailedCallsAndAllowsSamePolicyCallsToOverlap"/>
    /// 钉的就是这件事），而一次 <c>sandbox/mode</c> 会把它们**一起**取消；此后第三个调用必须等
    /// 两个都结算。实现写成 <c>Task.WhenAny</c>（或"只等第一个"）时，症状是"两个不同策略的调用
    /// 在文件系统上重叠"——日志里看不出来，只在下一次写盘时才知道谁赢了。
    /// </para>
    /// <para>
    /// <b>那条 100 毫秒的探针只可能让判据更难绿。</b> 它在"第一个前驱刚结算"之后给第三个调用
    /// 一点时间：正确的实现**永远**不会在这个窗口里被放行，所以机器再慢也不会假红；而错误的
    /// 实现会在微秒级就进来。反过来说，"没进来"这件事不能证明它将来不会早进来——所以真正的
    /// 判据是后面那句 <c>Assert.Equal("third", …)</c>：两个前驱都结算之后它必须放行。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task WaitsForEveryCanceledPredecessorNotJustTheFirst()
    {
        var stack = await StartAsync();
        var firstCleanup = Gate();
        var secondCleanup = Gate();

        var first = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async _ =>
        {
            await firstCleanup.Task;
            return true;
        });
        var second = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async _ =>
        {
            await secondCleanup.Task;
            return true;
        });

        try
        {
            // 同模式重叠：两个都在飞（准入时谁都不是"已取消的前驱"）。
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);

            // 一次事件把两个都取消。
            stack.SetMode(SandboxMode.ReadOnly);

            var third = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, _ =>
                Task.FromResult("third"));

            firstCleanup.SetResult();
            await Within(first, "the first predecessor");

            var probe = Task.Delay(TimeSpan.FromMilliseconds(100));
            Assert.True(
                ReferenceEquals(probe, await Task.WhenAny(third, probe)),
                "the third call was admitted while a canceled predecessor was still running");

            secondCleanup.SetResult();
            await Within(second, "the second predecessor");
            Assert.Equal("third", await Within(third, "the third call"));
        }
        finally
        {
            firstCleanup.TrySetResult();
            secondCleanup.TrySetResult();
            await Within(first, "the first predecessor (cleanup)");
            await Within(second, "the second predecessor (cleanup)");
        }
    }

    /// <summary>模式是**准入那一刻**读的：之后再写到同一个值不算换策略，不许取消。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// 上游那句 <c>const call = { mode: mode(), ... }</c> 写在"等前驱"**之后**。把顺序反过来
    /// （先读、再等）在返回值上看不出来——上游和自己那条 <c>commits policy…</c> 里，判据返回的
    /// 都是**当时**的 <c>mode()</c>，所以两者同结果。区别只在记进 <c>call.mode</c> 的那个值上：
    /// 它唯一的用途是"后面这次模式变更要不要取消我"。
    /// </para>
    /// <para>
    /// 于是判据这样造：等待期间把模式改成 <c>danger-full-access</c>（准入应当读到它），等完之后
    /// **再写一次同一个值**。正确实现里 <c>call.Mode</c> 就是它，同值不取消；读了旧值
    /// （<c>read-only</c>）的实现会把自己取消掉——症状正是"刚起跑就被自己那次准入前的事件打断"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReadsTheModeAtAdmissionSoLaterChangesToThatValueDoNotCancel()
    {
        var stack = await StartAsync();
        var firstCleanup = Gate();
        var secondCleanup = Gate();
        AbortSignal? handed = null;

        var first = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async _ =>
        {
            await firstCleanup.Task;
            return true;
        });

        stack.SetMode(SandboxMode.ReadOnly);

        var second = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, async current =>
        {
            handed = current;
            await secondCleanup.Task;
            return true;
        });

        // 它还卡在准入前：此刻改模式不涉及它（没在册），但它准入时**必须**读到这一个。
        stack.SetMode(SandboxMode.DangerFullAccess);

        firstCleanup.SetResult();
        await Within(first, "the canceled predecessor");

        // 同值：不算换策略。读到旧值的实现会在这里把自己取消。
        stack.SetMode(SandboxMode.DangerFullAccess);
        Assert.False(handed!.IsAborted);

        secondCleanup.SetResult();
        await Within(second, "the admitted call");
    }

    /// <summary>调用方的取消也要送到调用里：交给它的信号是两路的合成，原因取**先到**的那一个。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 上游写 <c>AbortSignal.any([signal, controller.signal])</c>。这一条判的是**那一路**：
    /// 只把策略那一路交出去（合成写成 <c>Any(controller.Signal, controller.Signal)</c>）时，
    /// 前面几条判据全绿——因为它们都是在等前驱、或者由拆解来中止的。症状是"用户按了取消，
    /// 调用还在跑"，而这条不变量恰好只在**在飞**的那一段可观测。
    /// <para>
    /// 断言用 <see cref="Assert.Same(object?, object?)"/> 而不是比 message：合成的原因必须是
    /// **同一个实例**，包装一层的话调用方就分不清是谁取消的（同 <c>AbortRacesTests</c> 那一族）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ForwardsCallerCancellationIntoTheSignalHandedToTheCall()
    {
        var stack = await StartAsync();
        var cleanup = Gate();
        var caller = new AbortController();
        AbortSignal? handed = null;

        var first = stack.Calls.RunAsync(stack.Target.Id, caller.Signal, () => stack.Mode, async current =>
        {
            handed = current;
            await cleanup.Task;
            return true;
        });

        var reason = new InvalidOperationException("caller canceled");
        caller.Abort(reason);

        Assert.True(handed!.IsAborted);
        Assert.Same(reason, handed.Reason);

        cleanup.SetResult();
        await Within(first, "the call whose caller canceled");
    }

    /// <summary>
    /// 被取消的调用**失败**时也要结算，否则继任者会永远等下去。
    /// </summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>为什么上游那一条不够。</b> <c>releases failed calls</c> 的失败调用没有被取消，于是
    /// 它根本不在"已取消未结算"的集合里——把 <c>finally</c> 里的 <c>done.SetResult()</c>
    /// 整句删掉，那一条照样绿。把两件事叠起来（先被取消、再抛）才落到结算上：结算没写，
    /// 继任者的 <c>Task.WhenAll</c> 永远不完成，症状是**挂住**，所以用 <see cref="Within{T}(Task{T}, string)"/>。
    /// </remarks>
    [Fact]
    public async Task ReleasesACanceledCallThatFailsSoSuccessorsAreNotBlockedForever()
    {
        var stack = await StartAsync();
        var cleanup = Gate();

        Func<AbortSignal, Task<bool>> failing = async _ =>
        {
            await cleanup.Task;
            throw new InvalidOperationException("boom after cleanup");
        };

        var first = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, failing);

        try
        {
            stack.SetMode(SandboxMode.ReadOnly);
            var second = stack.Calls.RunAsync(stack.Target.Id, stack.Signal, () => stack.Mode, _ =>
                Task.FromResult("next"));

            cleanup.SetResult();

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Within(first, "the failed predecessor"));
            Assert.Equal("boom after cleanup", failure.Message);

            Assert.Equal("next", await Within(second, "the successor of a failed predecessor"));
        }
        finally
        {
            cleanup.TrySetResult();
            await Assert.ThrowsAsync<InvalidOperationException>(() => Within(first, "the failed predecessor (cleanup)"));
        }
    }
}
