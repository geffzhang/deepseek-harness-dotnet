namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 持久内核控制帧状态机判据（§1141，上游 <c>persistent.ts</c> 的 <c>Kernel.receive</c>／
/// <c>evaluate</c>／<c>finish</c> 与 <c>persistent-host.spec.ts</c>）。
/// </summary>
public sealed class PtcPersistentKernelControlTests
{
    private static readonly string Cwd = Path.GetFullPath(".");
    private static readonly SandboxExecutionPolicy Policy = new(SandboxMode.DangerFullAccess, Cwd);

    [Fact]
    public async Task T2824RequiresReadinessThenDispatchesRunEnvelope()
    {
        var f = new Fixture();
        var run = f.Control.BeginAsync(f.Spec("let a = 1;"), "let a = 1;", f.BindingMap());
        Assert.Empty(f.Sent);
        Assert.False(f.Control.Ready);

        f.Ready();
        var sent = Assert.IsType<PtcJsonObject>(Assert.Single(f.Sent));
        Assert.Equal("run", Str(sent, "type"));
        Assert.Equal(1, Num(sent, "id"));
        Assert.Equal(Cwd, Str(sent, "cwd"));
        var data = (PtcJsonObject)sent.Entries["data"];
        Assert.Equal("let a = 1;", Str(data, "code"));
        Assert.Equal(1024, Num(data, "maxOutputBytes"));
        Assert.Single(((PtcJsonArray)data.Entries["namespaces"]).Items);

        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")), ("value", f.Wire(f.Num(42))))), 64);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2825RejectsNonReadyFirstFrameAndIdleFrames()
    {
        var f = new Fixture();
        var run = f.Control.BeginAsync(f.Spec("1"), "1", f.BindingMap());
        f.Control.HandleFrame(f.Obj(("type", f.Str("other"))), 32);
        Assert.Equal(PtcFailureKind.Protocol,
            (await run.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
        Assert.True(f.Control.Settled);

        var g = new Fixture();
        g.Ready();
        g.Control.HandleFrame(g.Frame(1, g.Obj(("type", g.Str("done")))), 32);
        g.Control.HandleFrame(g.Frame(1, g.Obj(("type", g.Str("log")), ("text", g.Str("late")))), 32);
        Assert.True(g.Control.Settled);
        Assert.Single(g.Stops);
    }

    [Fact]
    public async Task T2826ValidatesEnvelopeIdAndPayloadShape()
    {
        foreach (var raw in new PtcJsonValue[]
        {
            new PtcJsonUndefined(),
            new PtcJsonNumber(7),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["id"] = new PtcJsonNumber(99),
                ["payload"] = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
                {
                    ["type"] = new PtcJsonString("done"),
                }),
            }),
        })
        {
            var f = new Fixture();
            f.Ready();
            var run = f.Control.BeginAsync(f.Spec("1"), "1", f.BindingMap());
            f.Control.HandleFrame(raw, 32);
            Assert.Equal(PtcFailureKind.Protocol, (await run.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
        }

        var g = new Fixture();
        g.Ready();
        var second = g.Control.BeginAsync(g.Spec("1"), "1", g.BindingMap());
        g.Control.HandleFrame(g.Obj(("id", g.Num(1)), ("payload", g.Num(42))), 32);
        Assert.Equal(PtcFailureKind.Protocol, (await second.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
        Assert.Single(g.Stops);
    }

    [Fact]
    public async Task T2883FinalDiagnosticOverflowClearsRetainedOwnerAndReportsLimit()
    {
        var f = new Fixture(maxOutputBytes: 100);
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", owner: new object()), "1", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")),
            ("error", f.Obj(("kind", f.Str("exception")), ("message", f.Str(new string('x', 1000))))))), 1024);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Contains("retained variables were cleared", result.Error?.Message);
        Assert.Single(f.Stops);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T2884KeepsFirstOutcomeWhenRawOutputOverflowsBesideTerminalFrame(bool terminalFirst)
    {
        var f = new Fixture(maxOutputBytes: 100);
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", owner: new object()), "1", f.BindingMap());
        if (terminalFirst)
        {
            f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")),
                ("value", f.Wire(f.Num(42))))), 64);
            f.Control.Admit(new string('x', 1000));
        }
        else
        {
            f.Control.Admit(new string('x', 1000));
            f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")),
                ("value", f.Wire(f.Num(42))))), 64);
        }

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        if (terminalFirst)
        {
            // 终帧先结算后，空闲期原始输出按 T2832 语义忽略，不再触发第二次结算或停机。
            Assert.Null(result.Error);
            Assert.Equal(42, result.Value?.GetValue<int>());
            Assert.Empty(f.Stops);
        }
        else
        {
            // 上游 :320 的实际时序：microtask 溢出先于控制帧抵达，首结果是 output-limit 并停机一次。
            Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
            Assert.Single(f.Stops);
        }
    }

    [Fact]
    public async Task T2827AdmitsLogsAndBoundsOuterOutputWithRetainedClearMessage()
    {
        var f = new Fixture(maxOutputBytes: 40);
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1"), "1", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("log")), ("text", f.Str("first")))), 32);
        f.Control.Admit("second", trackStderr: true);
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("log")), ("text", f.Str(new string('x', 100))))), 32);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Contains("retained variables were cleared", result.Error?.Message);
        Assert.Single(f.Stops);
    }

    [Fact]
    public async Task T2828AcceptsTerminalErrorsAndRejectsLossyCompletion()
    {
        foreach (var (kind, expected) in new[]
        {
            ("exception", PtcFailureKind.Exception),
            ("invalid-output", PtcFailureKind.InvalidOutput),
            ("output-limit", PtcFailureKind.OutputLimit),
        })
        {
            var f = new Fixture();
            f.Ready();
            var run = f.Control.BeginAsync(f.Spec("1"), "1", f.BindingMap());
            f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")),
                ("error", f.Obj(("kind", f.Str(kind)), ("message", f.Str("example")))))), 64);
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expected, result.Error?.Kind);
            // 上游 finish() 对 output-limit 改走 output.limit(logs)，诊断文案随之改为统一溢出提示。
            Assert.Equal(expected == PtcFailureKind.OutputLimit
                ? "retained variables were cleared; outer output exceeded 1024 bytes"
                : "example", result.Error?.Message);
        }

        var lossy = new Fixture();
        lossy.Ready();
        var bad = lossy.Control.BeginAsync(lossy.Spec("1"), "1", lossy.BindingMap());
        lossy.Control.HandleFrame(lossy.Frame(1, lossy.Obj(("type", lossy.Str("done")), ("value", lossy.Str("bad")))), 64);
        Assert.Equal(PtcFailureKind.InvalidOutput, (await bad.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
    }

    [Fact]
    public async Task T2829RoundTripsBindingRepliesWithLosslessWire()
    {
        var f = new Fixture();
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", bindings: f.Bindings), "1", f.BindingMap());
        f.Control.HandleFrame(f.Call(1, "ping"), 128);

        var reply = Assert.IsType<PtcJsonObject>(f.Sent.Skip(1).FirstOrDefault(frame => Str(frame, "type") == "reply"));
        Assert.Equal(1, Num(reply, "id"));
        Assert.True(((PtcJsonBool)reply.Entries["ok"]).Value);
        var wire = Assert.IsType<PtcJsonArray>(reply.Entries["value"]);
        Assert.Equal("pong:ping", Assert.IsType<PtcJsonString>(PtcJsonWireCodec.DecodeTokens(wire.Items)).Value);

        f.Control.HandleFrame(f.Call(2, "x", global: "missing", name: "test"), 128);
        var unavailable = Assert.IsType<PtcJsonObject>(
            f.Sent.Last(frame => Str(frame, "type") == "reply" && Num(frame, "id") == 2));
        Assert.False(((PtcJsonBool)unavailable.Entries["ok"]).Value);
        Assert.Contains("unavailable", Str(unavailable, "message"));

        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")))), 32);
        Assert.Null((await run.WaitAsync(TimeSpan.FromSeconds(5))).Error);
    }

    [Fact]
    public async Task T2830EnforcesMonotonicCallIdAndPendingBudgetsAndDropsLateReplies()
    {
        var f = new Fixture(maxPendingCalls: 1);
        f.Ready();
        var pending = new TaskCompletionSource<PtcJsonValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = f.BindingMap(async _ => await pending.Task);
        var run = f.Control.BeginAsync(f.Spec("1", bindings: f.Bindings), "1", bindings);
        f.Control.HandleFrame(f.Call(1, "wait"), 128);
        f.Control.HandleFrame(f.Call(2, "skip"), 128);
        Assert.Equal(PtcFailureKind.Protocol, (await run.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);

        pending.TrySetResult(PtcJsonStringOf("late"));
        await Task.Delay(50);
        Assert.DoesNotContain(f.Sent, frame => Str(frame, "type") == "reply");
        Assert.Single(f.Stops);

        var g = new Fixture(maxPendingCalls: 5);
        g.Ready();
        var second = g.Control.BeginAsync(g.Spec("1"), "1", g.BindingMap());
        g.Control.HandleFrame(g.Call(7, "a", global: "tools", name: "missing"), 128);
        Assert.Equal(PtcFailureKind.Protocol, (await second.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
        Assert.Contains("binding identity", (await second).Error?.Message);
    }

    [Fact]
    public async Task T2831TimeoutAndAbortClearRetainedStateAndStop()
    {
        var timer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var f = new Fixture(delay: _ => timer.Task);
        f.Ready();
        var timeout = f.Control.BeginAsync(f.Spec("while (true) {}", timeoutMs: 50), "while (true) {}", f.BindingMap());
        timer.TrySetResult();
        var timedOut = await timeout.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Timeout, timedOut.Error?.Kind);
        Assert.Contains("retained variables were cleared", timedOut.Error?.Message);
        Assert.Single(f.Stops);

        var g = new Fixture();
        g.Ready();
        var controller = new AbortController();
        var aborted = g.Control.BeginAsync(
            f.Spec("await tools", signal: controller.Signal), "await tools", g.BindingMap());
        controller.Abort("canceled");
        var result = await aborted.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Contains("retained variables were cleared", result.Error?.Message);
        Assert.Single(g.Stops);
    }

    [Fact]
    public async Task T2832AdmitsRawOutputOnlyWhileEvaluationActive()
    {
        var f = new Fixture();
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", owner: new object()), "1", f.BindingMap());
        f.Control.Admit("stdout");
        f.Control.Admit("stderr", trackStderr: true);
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")))), 32);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["stdout", "stderr"], result.Logs);
        Assert.Equal("stderr", f.Control.Stderr);

        f.Control.Admit("idle stdout");
        f.Control.Admit("idle stderr", trackStderr: true);
        // 上游 start() 的 stderr 尾窗无条件更新，空闲期只忽略 active.admit()。
        Assert.Equal("stderridle stderr", f.Control.Stderr);
        Assert.Empty(f.Stops);
    }

    [Fact]
    public async Task T2833ExitAndChannelFailureSettleActiveAndPreserveCleanupFailure()
    {
        var f = new Fixture(stop: _ => Task.FromException<bool>(new IOException("cleanup failed")));
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1"), "1", f.BindingMap());
        f.Control.Admit("fatal output", trackStderr: true);
        f.Control.Exit(7, "SIGKILL");
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("cleanup failed", result.Error?.Message);

        var g = new Fixture();
        g.Ready();
        var channel = g.Control.BeginAsync(g.Spec("1"), "1", g.BindingMap());
        g.Control.ChannelFailure(new InvalidDataException("corrupt frame"), JsonChannelFailureKind.Protocol);
        Assert.Equal(PtcFailureKind.Protocol, (await channel).Error?.Kind);
        Assert.Single(g.Stops);
    }

    [Fact]
    public async Task T2834StopsOnOutputLimitOrOwnerlessButKeepsRetainedOwner()
    {
        var retained = new Fixture();
        retained.Ready();
        var first = retained.Control.BeginAsync(retained.Spec("1", owner: new object()), "1", retained.BindingMap());
        retained.Control.HandleFrame(retained.Frame(1, retained.Obj(("type", retained.Str("done")))), 32);
        Assert.Null((await first.WaitAsync(TimeSpan.FromSeconds(5))).Error);
        Assert.Empty(retained.Stops);

        var temporary = new Fixture();
        temporary.Ready();
        var second = temporary.Control.BeginAsync(temporary.Spec("1"), "1", temporary.BindingMap());
        temporary.Control.HandleFrame(temporary.Frame(1, temporary.Obj(("type", temporary.Str("done")))), 32);
        Assert.Null((await second.WaitAsync(TimeSpan.FromSeconds(5))).Error);
        Assert.Single(temporary.Stops);

        var overflow = new Fixture();
        overflow.Ready();
        var third = overflow.Control.BeginAsync(overflow.Spec("1", owner: new object()), "1", overflow.BindingMap());
        overflow.Control.HandleFrame(overflow.Frame(1, overflow.Obj(("type", overflow.Str("output-limit")))), 32);
        Assert.Equal(PtcFailureKind.OutputLimit, (await third.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
        Assert.Single(overflow.Stops);
    }

    [Fact]
    public async Task T2835YieldFramesLetsQueuedRawOutputWinOverTerminalFrame()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var f = new Fixture(maxOutputBytes: 100, yieldFrames: () => gate.Task);
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", owner: new object()), "1", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")), ("value", f.Wire(f.Num(42))))), 64);

        Assert.False(run.IsCompleted);
        f.Control.Admit(new string('x', 1000));
        gate.TrySetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Single(f.Stops);
    }

    [Fact]
    public async Task T2870IdleFailureWarnsBoundedStderrTailAndStopFailure()
    {
        var warnings = new List<string>();
        var f = new Fixture(
            maxOutputBytes: 100,
            warn: warnings.Add,
            stop: _ => Task.FromException<bool>(new IOException("release cleanup failed")));
        f.Ready();
        f.Control.Admit(new string('x', 200) + "idle fatal diagnostic", trackStderr: true);
        f.Control.Exit(9, "SIGKILL");

        await WaitUntilAsync(() => warnings.Count >= 2);
        Assert.Equal($"Node process exited (9, signal SIGKILL): {new string('x', 79)}idle fatal diagnostic",
            warnings[0]);
        Assert.DoesNotContain("retained variables were cleared", warnings[0]);
        Assert.Equal("release cleanup failed", warnings[1]);
        Assert.Single(f.Stops);
    }

    [Fact]
    public async Task T2871IdleProtocolFailureWarnsRawMessageAndClosesOnce()
    {
        var warnings = new List<string>();
        var f = new Fixture(warn: warnings.Add);
        f.Ready();
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("log")), ("text", f.Str("late")))), 32);

        await WaitUntilAsync(() => warnings.Count >= 1);
        Assert.Equal("frame arrived without an active PTC evaluation", Assert.Single(warnings));
        Assert.Single(f.Stops);

        f.Control.Exit(9);
        Assert.Single(warnings);
        Assert.Single(f.Stops);
    }

    [Fact]
    public async Task T2872ActiveFailureKeepsCleanupDeclarationAndDoesNotWarnIdle()
    {
        var warnings = new List<string>();
        var f = new Fixture(warn: warnings.Add);
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1"), "1", f.BindingMap());
        f.Control.Admit("fatal output", trackStderr: true);
        f.Control.Exit(7, "SIGKILL");

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("fatal output", result.Error?.Message);
        Assert.Contains("retained variables were cleared", result.Error?.Message);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("success", true, null)]
    [InlineData("exception", false, "denied")]
    [InlineData("non-error", false, "denied")]
    [InlineData("unavailable", false, "unavailable")]
    [InlineData("lossy", false, "lossless")]
    public async Task T2979ReturnsCurrentBindingSuccessesExceptionsAndUnavailableBindings(
        string kind, bool expectedOk, string? expectedMessage)
    {
        // 上游 persistent-host.spec.ts:249：回执 ok 与程序可见完成值一致，异常/不可用/有损解析不返回替代值。
        var f = new Fixture();
        f.Ready();
        Func<PtcJsonValue, Task<PtcJsonValue?>> fn = kind switch
        {
            "success" => _ => Task.FromResult<PtcJsonValue?>(new PtcJsonNumber(42)),
            "exception" => _ => throw new InvalidOperationException("denied"),
            "non-error" => _ => Task.FromException<PtcJsonValue?>(new Exception("denied")),
            "lossy" => _ => Task.FromResult<PtcJsonValue?>(new PtcJsonUndefined()),
            _ => _ => Task.FromResult<PtcJsonValue?>(new PtcJsonNull()),
        };
        var map = new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal)
        {
            ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal)
            {
                ["test"] = fn,
            },
        };
        var run = f.Control.BeginAsync(f.Spec("1", owner: new object(), bindings: f.Bindings), "1", map);
        f.Control.HandleFrame(kind == "unavailable"
            ? f.Call(1, "ping", global: "missing", name: "test")
            : f.Call(1, "ping"), 128);

        var reply = Assert.IsType<PtcJsonObject>(
            f.Sent.Skip(1).First(frame => Str(frame, "type") == "reply" && Num(frame, "id") == 1));
        Assert.Equal(expectedOk, ((PtcJsonBool)reply.Entries["ok"]).Value);
        if (expectedMessage is not null)
        {
            Assert.Contains(expectedMessage, Str(reply, "message"));
        }

        if (kind == "success")
        {
            var wire = Assert.IsType<PtcJsonArray>(reply.Entries["value"]);
            Assert.Equal(42, Assert.IsType<PtcJsonNumber>(PtcJsonWireCodec.DecodeTokens(wire.Items)).Value);
        }

        f.Control.HandleFrame(f.Frame(1, f.Obj(
            ("type", f.Str("done")),
            ("value", f.Wire(new PtcJsonBool(expectedOk))))), 32);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(expectedOk, result.Value?.GetValue<bool>());
    }

    [Fact]
    public async Task T2976ReportsFailedManagedCleanupWithinOutputBudget()
    {
        // 上游 persistent-host.spec.ts:387：清理失败诊断仍须经外层输出账本定稿。
        var f = new Fixture(
            maxOutputBytes: 1024,
            stop: _ => Task.FromException<bool>(new IOException("cleanup failed")));
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", owner: new object()), "1", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("output-limit")))), 32);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("cleanup failed", result.Error?.Message);
        Assert.Single(f.Stops);
        Assert.True(CombinedBytes(result) <= 1024);
    }

    [Theory]
    [InlineData(38, true, PtcFailureKind.WorkerExit)]
    [InlineData(4, true, PtcFailureKind.OutputLimit)]
    [InlineData(64, false, PtcFailureKind.WorkerExit)]
    [InlineData(4, false, PtcFailureKind.OutputLimit)]
    public async Task T2978BoundsCleanupAndDrainFailureDiagnostics(int maxOutputBytes, bool throws, PtcFailureKind expectedKind)
    {
        // 上游 persistent.ts:126-130 的 output.failure(logs, ...) 语义：清理与排空失败诊断同受外层预算封顶。
        var f = new Fixture(
            maxOutputBytes: maxOutputBytes,
            stop: _ => throws
                ? Task.FromException<bool>(new IOException("x"))
                : Task.FromResult(false));
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", owner: new object()), "1", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("output-limit")))), 32);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(expectedKind, result.Error?.Kind);
        if (expectedKind == PtcFailureKind.WorkerExit)
        {
            Assert.Contains(throws ? "cleanup failed: x" : "did not drain cleanly", result.Error?.Message);
        }

        Assert.True(CombinedBytes(result) <= maxOutputBytes,
            $"budget {maxOutputBytes}: {CombinedBytes(result)}");
        Assert.Single(f.Stops);
    }

    internal static int CombinedBytes(PtcRunResult result)
    {
        var logsJson = new PtcJsonArray(result.Logs.Select(text => (PtcJsonValue)new PtcJsonString(text)).ToArray());
        var logsBytes = JsonByteMeter.ValueBytesUpTo(logsJson, int.MaxValue) ?? int.MaxValue;
        var messageBytes = result.Error is null ? 0 : JsonByteMeter.StringBytesUpTo(result.Error.Message, int.MaxValue) ?? int.MaxValue;
        return logsBytes + messageBytes;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }

    [Theory]
    [InlineData("success")]
    [InlineData("output-limit")]
    [InlineData("abort")]
    [InlineData("protocol")]
    public async Task T2982CancelsEvaluationDeadlineTimerOnSettlement(string outcome)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken? seenToken = null;
        var f = new Fixture(deadlineDelay: (_, token) =>
        {
            seenToken = token;
            return gate.Task;
        });
        f.Ready();
        var controller = new AbortController();
        var run = f.Control.BeginAsync(f.Spec("1", signal: controller.Signal, timeoutMs: 60_000), "1", f.BindingMap());

        switch (outcome)
        {
            case "success":
                f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")))), 32);
                break;
            case "output-limit":
                f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("output-limit")))), 32);
                break;
            case "abort":
                controller.Abort("halt");
                break;
            case "protocol":
                f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("log")), ("text", f.Num(1)))), 32);
                break;
        }

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(seenToken);
        Assert.True(seenToken!.Value.IsCancellationRequested);
        gate.SetResult();

        switch (outcome)
        {
            case "success":
                Assert.Null(result.Error);
                break;
            case "output-limit":
                Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
                break;
            case "abort":
                Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
                Assert.Equal("execution canceled; retained variables were cleared", result.Error?.Message);
                break;
            case "protocol":
                Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
                break;
        }
    }

    [Fact]
    public async Task T2983GivesEachEvaluationAnIndependentDeadlineTimer()
    {
        var tokens = new List<CancellationToken>();
        var gates = new List<TaskCompletionSource>();
        var f = new Fixture(deadlineDelay: (_, token) =>
        {
            tokens.Add(token);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gates.Add(gate);
            return gate.Task;
        });
        f.Ready();

        var first = f.Control.BeginAsync(f.Spec("1", timeoutMs: 60_000), "1", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")))), 32);
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(tokens);
        Assert.True(tokens[0].IsCancellationRequested);

        var second = f.Control.BeginAsync(f.Spec("2", timeoutMs: 60_000), "2", f.BindingMap());
        Assert.Equal(2, tokens.Count);
        Assert.NotEqual(tokens[0], tokens[1]);
        Assert.False(tokens[1].IsCancellationRequested);
        f.Control.HandleFrame(f.Frame(2, f.Obj(("type", f.Str("done")))), 32);
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(tokens[1].IsCancellationRequested);
        foreach (var gate in gates) gate.SetResult();
    }

    [Fact]
    public async Task T2984IgnoresAlreadyCancelledDeadlineTimerWhileEvaluationIsActive()
    {
        using var external = new CancellationTokenSource();
        external.Cancel();
        var f = new Fixture(deadlineDelay: (_, _) => Task.FromCanceled(external.Token));
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("1", timeoutMs: 60_000), "1", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(("type", f.Str("done")))), 32);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task T2998PersistentJsonNullCompletionRespectsOuterBudget(int maxOutputBytes, bool expectLimit)
    {
        // 上游 persistent.ts:138 的 output.success / output.limit：持久求值同样按 4 字节
        // 计入 JSON null 完成值，超预算即折叠为 output-limit 并停机清状态。
        var f = new Fixture(maxOutputBytes: maxOutputBytes);
        f.Ready();
        var run = f.Control.BeginAsync(f.Spec("null", owner: new object()), "null", f.BindingMap());
        f.Control.HandleFrame(f.Frame(1, f.Obj(
            ("type", f.Str("done")),
            ("value", f.Wire(new PtcJsonNull())))), 32);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        if (expectLimit)
        {
            Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
            Assert.False(result.HasValue);
            Assert.Single(f.Stops);
        }
        else
        {
            Assert.Null(result.Error);
            Assert.True(result.HasValue);
            Assert.True(result.ValuePresent);
            Assert.Null(result.Value);
            Assert.Empty(f.Stops);
        }
    }

    private static PtcJsonValue PtcJsonStringOf(string value) => new PtcJsonString(value);

    private static string? Str(PtcJsonValue obj, string key) =>
        obj is PtcJsonObject o && o.Entries.TryGetValue(key, out var value) && value is PtcJsonString s
            ? s.Value : null;

    private static double? Num(PtcJsonValue obj, string key) =>
        obj is PtcJsonObject o && o.Entries.TryGetValue(key, out var value) && value is PtcJsonNumber n
            ? n.Value : null;

    private sealed class Fixture
    {
        public List<PtcJsonValue> Sent { get; } = [];

        public List<PtcRunFailure?> Stops { get; } = [];

        public PtcPersistentKernelControl Control { get; }

        public Fixture(
            int maxOutputBytes = 1024,
            int maxPendingCalls = 8,
            Func<PtcRunFailure?, Task<bool>>? stop = null,
            Func<TimeSpan, Task>? delay = null,
            Func<TimeSpan, CancellationToken, Task>? deadlineDelay = null,
            Func<Task>? yieldFrames = null,
            Action<string>? warn = null)
        {
            Control = new PtcPersistentKernelControl(new PtcPersistentKernelControlOptions(
                new PtcNodeConfig
                {
                    MaxOutputBytes = maxOutputBytes,
                    MaxMessageBytes = 1024 * 1024,
                    MaxPendingCalls = maxPendingCalls,
                    GraceMs = 200,
                },
                frame =>
                {
                    Sent.Add(frame);
                    return Task.CompletedTask;
                },
                failure =>
                {
                    Stops.Add(failure);
                    return stop is null ? Task.FromResult(true) : stop(failure);
                },
                YieldFrames: yieldFrames ?? (() => Task.CompletedTask),
                Delay: delay,
                DeadlineDelay: deadlineDelay,
                Warn: warn));
        }

        public IReadOnlyList<PtcBindingNamespace> Bindings =>
        [
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["test"] = args => Task.FromResult<JsonNode?>(JsonValue.Create("pong:" + args?.GetValue<string>())),
            }),
        ];

        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> BindingMap(
            Func<PtcJsonValue, Task<PtcJsonValue?>>? fn = null) =>
            new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal)
            {
                ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal)
                {
                    ["test"] = fn ?? (arg => Task.FromResult<PtcJsonValue?>(
                        PtcJsonStringOf("pong:" + (arg is PtcJsonString s ? s.Value : string.Empty)))),
                },
            };

        public PtcRunSpec Spec(
            string program,
            object? owner = null,
            IReadOnlyList<PtcBindingNamespace>? bindings = null,
            AbortSignal? signal = null,
            double? timeoutMs = null) =>
            new(new PtcRunRequest(program, bindings ?? Bindings, owner, Cwd, default, Policy, signal),
                Cwd, timeoutMs);

        public void Ready() => Control.HandleFrame(Obj(("type", Str("ready"))), 24);

        public PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
            new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

        public PtcJsonString Str(string value) => new(value);

        public PtcJsonNumber Num(double value) => new(value);

        public PtcJsonArray Wire(PtcJsonValue value) => new(PtcJsonWireCodec.Encode(value).ToArray());

        public PtcJsonObject Frame(int id, PtcJsonObject payload) => Obj(("id", Num(id)), ("payload", payload));

        public PtcJsonObject Call(int id, string argument, string global = "tools", string name = "test") =>
            Frame(1, Obj(
                ("type", Str("call")),
                ("id", Num(id)),
                ("global", Str(global)),
                ("name", Str(name)),
                ("args", Wire(PtcJsonStringOf(argument)))));
    }
}
