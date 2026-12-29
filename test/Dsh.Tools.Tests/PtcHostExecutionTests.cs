namespace Dsh.Tools.Tests;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 宿主侧一次 PTC 程序运行的完整编排（上游
/// <c>ptc-runtime-node/tests/runtime.spec.ts</c> / <c>host-failures.spec.ts</c> 的宿主编排面）。
/// </summary>
public sealed class PtcHostExecutionTests
{
    private static readonly PtcJsonObject Boot =
        Obj(("code", Str("return 42")), ("namespaces", Arr()), ("maxOutputBytes", Num(1024)));

    [Fact]
    public async Task T2678SendsBootAfterReadyAndReturnsDecodedCompletionWithLogs()
    {
        var process = new FakeHostProcess();
        var options = Options();

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        var boot = process.Transport.DecodedWritten()[0];
        Assert.Equal("boot", StrOf(boot, "type"));
        Assert.Equal("return 42", StrOf(Assert.IsType<PtcJsonObject>(boot.Entries["data"]), "code"));

        process.Transport.Push(Obj(("type", Str("log")), ("text", Str("hello"))));
        process.EmitStdout(Encoding.UTF8.GetBytes("native-out"));
        process.EmitStderr(Encoding.UTF8.GetBytes("native-err"));
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
        Assert.True(result.HasValue);
        Assert.Equal(["hello", "native-out", "native-err"], result.Logs);
        Assert.Equal(new PtcRunSandbox(SandboxMode.DangerFullAccess, false), result.Sandbox);
        Assert.True(process.Terminated);
    }

    [Fact]
    public async Task T2679RoutesBindingCallThroughDeclaredFunctionAndReply()
    {
        var process = new FakeHostProcess();
        PtcJsonValue? seenArgs = null;
        var bindings = new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal)
        {
            ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal)
            {
                ["echo"] = args =>
                {
                    seenArgs = args;
                    return Task.FromResult<PtcJsonValue?>(Obj(("n", Num(7))));
                },
            },
        };
        var options = Options(bindings: bindings);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("call")), ("id", Num(1)), ("global", Str("tools")),
            ("name", Str("echo")), ("args", Wire(Obj(("n", Num(7)))))));

        await WaitForAsync(() => process.Transport.Written.Count >= 2);
        var reply = process.Transport.DecodedWritten()[1];
        Assert.Equal("reply", StrOf(reply, "type"));
        Assert.Equal(1, NumOf(reply, "id"));
        Assert.True(Assert.IsType<PtcJsonBool>(reply.Entries["ok"]).Value);
        Assert.True(SameJson(Obj(("n", Num(7))),
            PtcJsonWireCodec.DecodeTokens(Assert.IsType<PtcJsonArray>(reply.Entries["value"]).Items)));
        Assert.True(SameJson(Obj(("n", Num(7))), seenArgs));

        process.Transport.Push(Obj(("type", Str("done"))));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.False(result.HasValue);
    }

    [Fact]
    public async Task T2680PropagatesProgramReportedInvalidOutputAndStillTerminatesProcess()
    {
        var process = new FakeHostProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("error",
            Obj(("kind", Str("invalid-output")), ("message", Str("lossy completion"))))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.InvalidOutput, result.Error?.Kind);
        Assert.Equal("lossy completion", result.Error?.Message);
        Assert.True(process.Terminated);
    }

    [Fact]
    public async Task T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit()
    {
        var process = new FakeHostProcess();
        var options = Options(maxOutputBytes: 80);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.EmitStdout(Encoding.UTF8.GetBytes("HEAD-" + new string('x', 10_000)));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Contains("HEAD-", string.Concat(result.Logs));
        var bytes = JsonByteMeter.StringBytesUpTo(string.Join(",", result.Logs), 10_000)
            + JsonByteMeter.StringBytesUpTo(result.Error!.Message, 10_000);
        Assert.True(bytes <= 80, $"expected bounded output, got {bytes} bytes");
        Assert.True(process.Terminated);
    }

    [Fact]
    public async Task T2682EndsAtDeadlineWithTimeoutAndTerminatesProcess()
    {
        var process = new FakeHostProcess();
        var deadline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = Options(timeoutMs: 50);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            delay: _ => deadline.Task, afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        deadline.SetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Timeout, result.Error?.Kind);
        Assert.Equal("execution deadline reached (50ms)", result.Error?.Message);
        Assert.True(process.Terminated);
    }

    [Fact]
    public async Task T2683MapsCallerAbortToAbortFailureWithReason()
    {
        var process = new FakeHostProcess();
        var controller = new AbortController();
        var run = PtcHostExecution.RunAsync(Options(signal: controller.Signal),
            (_, _) => Task.FromResult<IPtcHostProcess>(process), afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        Assert.True(controller.Abort("stop"));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("stop", result.Error?.Message);
        Assert.True(process.Terminated);
    }

    [Fact]
    public async Task T2684TurnsProtocolFailureIntoProtocolOutcomeAndStopsProcess()
    {
        var process = new FakeHostProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("done"))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Equal("program frame arrived before bootstrap readiness", result.Error?.Message);
        Assert.True(process.Terminated);
        Assert.Empty(process.Transport.DecodedWritten());
    }

    [Fact]
    public async Task T2685TurnsEarlyProcessExitIntoWorkerExitWithStderr()
    {
        var process = new FakeHostProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.EmitStderr(Encoding.UTF8.GetBytes("fatal crash"));
        process.CompleteDone();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("Node process exited before completing", result.Error!.Message);
        Assert.Contains("fatal crash", result.Error.Message);
    }

    [Fact]
    public async Task T2686AllowsQueuedControlFramesBeforeClassifyingExit()
    {
        var process = new FakeHostProcess();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => gate.Task);

        process.CompleteDone();
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));
        gate.SetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
    }

    [Fact]
    public async Task T2687AddsWorkerExitWhenOutputDoesNotDrainCleanly()
    {
        var process = new FakeHostProcess(cleanDrain: false);
        var clock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            delay: _ => clock.Task, afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));
        await WaitForAsync(() => process.Terminated);
        clock.SetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("Node process output did not close cleanly", result.Error?.Message);
    }

    [Fact]
    public async Task T2688MarksSandboxDeniedWhenFailureMatchesSignature()
    {
        var process = new FakeHostProcess();
        var run = PtcHostExecution.RunAsync(Options(denialSignatures: ["EPERM"]),
            (_, _) => Task.FromResult<IPtcHostProcess>(process), afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("error",
            Obj(("kind", Str("exception")), ("message", Str("EPERM: access denied"))))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Exception, result.Error?.Kind);
        Assert.Equal(new PtcRunSandbox(SandboxMode.DangerFullAccess, true), result.Sandbox);
    }

    [Fact]
    public async Task T2939TerminatesProcessTreeBeforePublishingProgramResult()
    {
        // 对应上游 runtime.spec.ts:178（closes a still-running descendant before returning the program result）：
        // 宿主先终止整棵进程树并等 Done 收口，再发布程序结论；cleanDrain=false 让 Done 只在显式放行后完成。
        var process = new FakeHostProcess(cleanDrain: false);
        var run = PtcHostExecution.RunAsync(Options(),
            (_, _) => Task.FromResult<IPtcHostProcess>(process), afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));

        var pending = run.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => process.TerminationStarted);
        process.Out.FinishEnd();
        process.Err.FinishEnd();
        Assert.False(pending.IsCompleted);
        process.CompleteDone();

        var result = await pending;
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
    }

    [Fact]
    public async Task T2946ReportsFailedManagedCleanupEvenWhenProgramReturnsSuccessfully()
    {
        // 对应上游 host-failures.spec.ts:381：程序正常返回值后，受管进程清理失败仍须报为 worker-exit。
        var process = new FakeHostProcess(
            waitForExit: () => Task.FromException(new InvalidOperationException("range cannot be observed")));
        var run = PtcHostExecution.RunAsync(Options(),
            (_, _) => Task.FromResult<IPtcHostProcess>(process), afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("managed process cleanup failed: range cannot be observed", result.Error?.Message);
        Assert.Null(result.Value);
        Assert.False(result.HasValue);
    }

    [Fact]
    public async Task T2947PreservesExecutionContextForBindingsDeliveredByExternalControlStream()
    {
        // 对应上游 host-failures.spec.ts:539：绑定调用由外部控制流送达时，
        // 回调仍须看到发起本次运行时的调用方 AsyncLocal 上下文。
        var local = new AsyncLocal<string>();
        var bindings = new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal)
        {
            ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal)
            {
                ["current"] = _ => Task.FromResult<PtcJsonValue?>(Str(local.Value ?? "outside")),
            },
        };
        var process = new FakeHostProcess();
        local.Value = "binding context";
        Task<PtcRunResult> run;
        try
        {
            run = PtcHostExecution.RunAsync(Options(bindings: bindings),
                (_, _) => Task.FromResult<IPtcHostProcess>(process), afterExitFrames: () => Task.CompletedTask);
        }
        finally
        {
            local.Value = "outside";
        }

        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("call")), ("id", Num(1)), ("global", Str("tools")),
            ("name", Str("current")), ("args", Wire(Str("probe")))));

        await WaitForAsync(() => process.Transport.Written.Count >= 2);
        var reply = process.Transport.DecodedWritten()[1];
        Assert.True(Assert.IsType<PtcJsonBool>(reply.Entries["ok"]).Value);
        var value = PtcJsonWireCodec.DecodeTokens(Assert.IsType<PtcJsonArray>(reply.Entries["value"]).Items);
        Assert.Equal("binding context", Assert.IsType<PtcJsonString>(value).Value);

        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
    }

    [Fact]
    public async Task T2961NullDeadlineOutlivesNumericCeilingUntilCallerAborts()
    {
        var controller = new AbortController();
        var delays = 0;
        var waitExits = 0;
        var process = new FakeHostProcess(waitForExit: () =>
        {
            Interlocked.Increment(ref waitExits);
            return Task.CompletedTask;
        });

        // 上游 host-failures.spec.ts:206：部署上限 20/40ms，显式 null 死线不注册 wall timer。
        var run = PtcHostExecution.RunAsync(
            Options(signal: controller.Signal, timeoutMs: null, deploymentTimeoutMs: 20, deploymentMaxTimeoutMs: 40),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            delay: span =>
            {
                Interlocked.Increment(ref delays);
                // 死线计时永不到点；grace 排空仍按真实时间，避免挂住清理。
                return span.TotalMilliseconds < 25 ? new TaskCompletionSource().Task : Task.Delay(span);
            },
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        await Task.Delay(60);

        Assert.False(run.IsCompleted);
        Assert.Equal(0, delays);
        Assert.False(process.TerminationStarted);

        Assert.True(controller.Abort("stop unlimited run"));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("stop unlimited run", result.Error?.Message);
        Assert.Equal(1, process.TerminateCalls);
        Assert.Equal(1, waitExits);
    }

    [Fact]
    public async Task T2964RefusesAndCleansUpProcessWithoutRequestedControlPipe()
    {
        var waitExits = 0;
        var process = new FakeHostProcess(waitForExit: () =>
        {
            Interlocked.Increment(ref waitExits);
            return Task.CompletedTask;
        })
        {
            SuppressControl = true,
        };

        // 上游 host-failures.spec.ts:184 / index.ts:233：缺控制管道须报错并清理已分配进程。
        var result = await PtcHostExecution.RunAsync(Options(),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("did not supply the requested control", result.Error?.Message);
        Assert.Equal(1, process.TerminateCalls);
        Assert.Equal(1, waitExits);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task T2965RefusesAndCleansUpProcessWithoutRawOutputPipe(bool suppressStdout, bool suppressStderr)
    {
        var waitExits = 0;
        var process = new FakeHostProcess(waitForExit: () =>
        {
            Interlocked.Increment(ref waitExits);
            return Task.CompletedTask;
        })
        {
            SuppressStdout = suppressStdout,
            SuppressStderr = suppressStderr,
        };

        var result = await PtcHostExecution.RunAsync(Options(),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("did not supply the requested control", result.Error?.Message);
        Assert.Equal(1, process.TerminateCalls);
        Assert.Equal(1, waitExits);
    }

    [Fact]
    public async Task T2972KeepsSuccessfulOutcomeWhenCallerAbortsAfterTerminalFrame()
    {
        var process = new FakeHostProcess();
        var controller = new AbortController();
        var run = PtcHostExecution.RunAsync(Options(signal: controller.Signal),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
        controller.Abort("late abort");
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
        Assert.Equal(1, process.TerminateCalls);
    }

    [Fact]
    public async Task T2973KeepsProgramFailureWhenCallerAbortsAfterTerminalFrame()
    {
        var process = new FakeHostProcess();
        var controller = new AbortController();
        var run = PtcHostExecution.RunAsync(Options(signal: controller.Signal),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("error",
            Obj(("kind", Str("invalid-output")), ("message", Str("lossy completion"))))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.InvalidOutput, result.Error?.Kind);
        controller.Abort("late abort");
        Assert.Equal("lossy completion", result.Error?.Message);
        Assert.Equal(1, process.TerminateCalls);
    }

    [Fact]
    public async Task T2974DeduplicatesTerminationAcrossRepeatedAbortsDuringCleanup()
    {
        var exitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new FakeHostProcess(waitForExit: () => exitGate.Task);
        var controller = new AbortController();
        var run = PtcHostExecution.RunAsync(Options(signal: controller.Signal),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        controller.Abort("first abort");
        await WaitForAsync(() => process.TerminateCalls == 1);
        controller.Abort("second abort");
        exitGate.SetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("first abort", result.Error?.Message);
        Assert.Equal(1, process.TerminateCalls);
    }

    [Fact]
    public async Task T2975KeepsFirstProtocolOutcomeWhenAbortArrivesDuringCleanup()
    {
        var exitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new FakeHostProcess(waitForExit: () => exitGate.Task);
        var controller = new AbortController();
        var run = PtcHostExecution.RunAsync(Options(signal: controller.Signal),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("log")), ("text", Num(1))));
        await WaitForAsync(() => process.TerminateCalls == 1);
        controller.Abort("late abort");
        exitGate.SetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Contains("invalid log frame", result.Error?.Message);
        Assert.Equal(1, process.TerminateCalls);
    }

    [Theory]
    [InlineData("done")]
    [InlineData("invalid-output")]
    [InlineData("abort")]
    [InlineData("protocol")]
    [InlineData("cleanup-failure")]
    public async Task T2980CancelsDeadlineTimerOnSettlement(string outcome)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken? seenToken = null;
        var process = new FakeHostProcess(waitForExit: outcome == "cleanup-failure"
            ? () => Task.FromException(new IOException("cleanup boom"))
            : null);
        var controller = new AbortController();
        var run = PtcHostExecution.RunAsync(Options(signal: controller.Signal, timeoutMs: 60_000),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask,
            deadlineDelay: (_, token) =>
            {
                seenToken = token;
                return gate.Task;
            });
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        switch (outcome)
        {
            case "done":
                process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));
                break;
            case "invalid-output":
                process.Transport.Push(Obj(("type", Str("done")), ("error",
                    Obj(("kind", Str("invalid-output")), ("message", Str("lossy completion"))))));
                break;
            case "abort":
                controller.Abort("halt");
                break;
            case "protocol":
                process.Transport.Push(Obj(("type", Str("log")), ("text", Num(1))));
                break;
            case "cleanup-failure":
                process.Transport.Push(Obj(("type", Str("done"))));
                break;
        }

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(seenToken);
        Assert.True(seenToken!.Value.IsCancellationRequested);
        gate.SetResult();

        switch (outcome)
        {
            case "done":
                Assert.Null(result.Error);
                Assert.Equal(42, result.Value!.GetValue<int>());
                break;
            case "invalid-output":
                Assert.Equal(PtcFailureKind.InvalidOutput, result.Error?.Kind);
                break;
            case "abort":
                Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
                Assert.Equal("halt", result.Error?.Message);
                break;
            case "protocol":
                Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
                break;
            case "cleanup-failure":
                Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
                Assert.Contains("cleanup boom", result.Error?.Message);
                break;
        }
    }

    [Fact]
    public async Task T2981ReportsTimeoutWhenDeadlineExpiresBeforeSettlement()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken? seenToken = null;
        var process = new FakeHostProcess();
        var run = PtcHostExecution.RunAsync(Options(timeoutMs: 60_000),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask,
            deadlineDelay: (_, token) =>
            {
                seenToken = token;
                return gate.Task;
            });
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        Assert.NotNull(seenToken);
        Assert.False(seenToken!.Value.IsCancellationRequested);

        gate.SetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Timeout, result.Error?.Kind);
        Assert.Equal("execution deadline reached (60000ms)", result.Error?.Message);
        Assert.True(seenToken.Value.IsCancellationRequested);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task T2997PerCallJsonNullCompletionRespectsOuterBudget(int maxOutputBytes, bool expectLimit)
    {
        // 上游 host-failures.spec.ts:352 与 output-ledger.ts:23-26：无损 JSON null 完成值
        // 既不能被当作无值，也不能在紧预算下绕过 output-limit 折叠。
        var process = new FakeHostProcess();
        var run = PtcHostExecution.RunAsync(Options(maxOutputBytes: maxOutputBytes),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(new PtcJsonNull()))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        if (expectLimit)
        {
            Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
            Assert.False(result.HasValue);
        }
        else
        {
            Assert.Null(result.Error);
            Assert.True(result.HasValue);
            Assert.True(result.ValuePresent);
            Assert.Null(result.Value);
        }

        Assert.True(process.Terminated);
    }

    private static PtcHostExecutionOptions Options(
        AbortSignal? signal = null,
        double? timeoutMs = null,
        int maxOutputBytes = 1024,
        IReadOnlyList<string>? denialSignatures = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>? bindings = null,
        double deploymentTimeoutMs = 120_000,
        double deploymentMaxTimeoutMs = 600_000) =>
        new(
            PtcLaunch.ValidateConfig(new PtcNodeConfig
            {
                TimeoutMs = deploymentTimeoutMs,
                MaxTimeoutMs = deploymentMaxTimeoutMs,
                MaxOutputBytes = maxOutputBytes,
                MaxMessageBytes = 1024 * 1024,
                GraceMs = 50,
            }),
            Boot,
            bindings ?? PtcHostControlOptions.EmptyBindings,
            new SandboxExecutionPolicy(SandboxMode.DangerFullAccess, "/workspace"),
            "/workspace",
            timeoutMs,
            signal,
            denialSignatures);

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for control frame");
            await Task.Delay(5);
        }
    }

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static PtcJsonArray Arr(params PtcJsonValue[] items) => new(items);

    private static PtcJsonArray Wire(PtcJsonValue value) => new(PtcJsonWireCodec.Encode(value).ToArray());

    private static PtcJsonNumber Num(double value) => new(value);

    private static PtcJsonString Str(string value) => new(value);

    private static string? StrOf(PtcJsonObject obj, string key) =>
        obj.Entries.TryGetValue(key, out var found) && found is PtcJsonString text ? text.Value : null;

    private static double NumOf(PtcJsonObject obj, string key) =>
        obj.Entries.TryGetValue(key, out var found) && found is PtcJsonNumber number ? number.Value : double.NaN;

    private static bool SameJson(PtcJsonValue left, PtcJsonValue? right) =>
        right is not null && JsonNode.DeepEquals(
            JsonNode.Parse(PtcJsonValueBytes.Serialize(left)),
            JsonNode.Parse(PtcJsonValueBytes.Serialize(right)));

    private sealed class FakeTransport : IJsonChannelTransport
    {
        public IJsonChannelSink? Sink { get; private set; }

        public List<byte[]> Written { get; } = [];

        public void Attach(IJsonChannelSink sink) => Sink = sink;

        public void Detach() => Sink = null;

        public Task WriteAsync(ReadOnlyMemory<byte> frame)
        {
            Written.Add(frame.ToArray());
            return Task.CompletedTask;
        }

        public void Destroy() { }

        public void Push(PtcJsonValue value)
        {
            var body = PtcJsonValueBytes.Serialize(value);
            var frame = new byte[4 + body.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)body.Length);
            body.CopyTo(frame, 4);
            Sink!.OnData(frame);
        }

        public List<PtcJsonObject> DecodedWritten() => Written.Select(frame =>
            Assert.IsType<PtcJsonObject>(
                OutputLedger.FromJsonNode(JsonNode.Parse(Encoding.UTF8.GetString(frame, 4, frame.Length - 4))))).ToList();
    }

    private sealed class FakeRawOutputStream(bool cleanDrain = true) : IManagedRawOutputStream
    {
        public bool ReadableEnded { get; private set; }

        public bool Destroyed { get; private set; }

        private readonly bool _cleanDrain = cleanDrain;

        public void Resume() { }

        public void Dispose() => Destroy();

        public void Destroy()
        {
            if (Destroyed) return;
            Destroyed = true;
            if (_cleanDrain) FinishEnd();
            else Close?.Invoke();
        }

        public void FinishEnd()
        {
            ReadableEnded = true;
            End?.Invoke();
        }

        public event Action? End;

        public event Action? Close;

        public event Action<Exception>? Error
        {
            add { }
            remove { }
        }
    }

    private sealed class FakeHostProcess(bool cleanDrain = true, Func<Task>? waitForExit = null) : IPtcHostProcess
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly bool _cleanDrain = cleanDrain;

        public FakeTransport Transport { get; } = new();

        public bool SuppressControl { get; init; }

        public IJsonChannelTransport? Control => SuppressControl ? null : Transport;

        public FakeRawOutputStream Out { get; } = new(cleanDrain);

        public FakeRawOutputStream Err { get; } = new(cleanDrain);

        public bool SuppressStdout { get; init; }

        public bool SuppressStderr { get; init; }

        public IManagedRawOutputStream? Stdout => SuppressStdout ? null : Out;

        public IManagedRawOutputStream? Stderr => SuppressStderr ? null : Err;

        public bool Terminated { get; private set; }

        public bool TerminationStarted { get; private set; }

        public int TerminateCalls { get; private set; }

        public Task Done => _done.Task;

        public event Action<byte[]>? StdoutData;

        public event Action<byte[]>? StderrData;

        public void Terminate()
        {
            TerminateCalls++;
            Terminated = true;
            TerminationStarted = true;
            if (_cleanDrain)
            {
                Out.FinishEnd();
                Err.FinishEnd();
            }
            _done.TrySetResult();
        }

        public Task WaitForExitAsync() => waitForExit?.Invoke() ?? Task.CompletedTask;

        public void CompleteDone() => _done.TrySetResult();

        public void EmitStdout(byte[] chunk) => StdoutData?.Invoke(chunk);

        public void EmitStderr(byte[] chunk) => StderrData?.Invoke(chunk);
    }
}
