using Dsh.Ptc.Runtime;

namespace Dsh.Tools.Tests;

/// <summary>
/// PTC 宿主侧控制帧协议状态机（上游 <c>ptc-runtime-node/tests/host-failures.spec.ts</c>
/// 的协议帧族与 <c>bindings.ts</c> 的 <c>replyToBinding</c>）。
/// </summary>
public sealed class PtcHostControlTests
{
    private static readonly PtcJsonObject BootData = Obj(
        ("code", new PtcJsonString("return 42")),
        ("namespaces", new PtcJsonArray([])),
        ("maxOutputBytes", new PtcJsonNumber(1024)));

    [Fact]
    public void T2653SendsBootAfterReadyAndSettlesOnDone()
    {
        var control = NewControl();

        control.HandleFrame(Obj(("type", new PtcJsonString("ready"))), 9);
        Assert.True(control.Ready);
        Assert.Single(control.Sent);
        Assert.Equal("boot", TypeOf(control.Sent[0]));

        control.HandleFrame(Obj(("type", new PtcJsonString("log")), ("text", new PtcJsonString("hello"))), 20);
        control.HandleFrame(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonNumber(42))), 20);

        var result = Assert.IsType<PtcHostControlResult>(control.Result);
        Assert.Null(result.Failure);
        Assert.True(result.ValuePresent);
        Assert.Equal(new PtcJsonNumber(42), result.Value);
        Assert.Equal(["hello"], result.Logs);
        Assert.True(control.Settled);
    }

    [Fact]
    public void T2654RejectsTrafficBeforeReadinessWithoutInvokingBindings()
    {
        var calls = 0;
        var control = NewControl(bindings: Bindings(async _ => { calls++; return new PtcJsonNumber(1); }));

        control.HandleFrame(Call(1), 60);

        Assert.Equal(PtcFailureKind.Protocol, control.Result?.Failure?.Kind);
        Assert.Contains("before bootstrap readiness", control.Result!.Failure!.Message);
        Assert.Equal(0, calls);
        Assert.Empty(control.Sent);
    }

    [Fact]
    public void T2655RejectsMalformedProgramFramesAsProtocolFailures()
    {
        var cases = new (PtcJsonValue Frame, string Message)[]
        {
            (new PtcJsonNull(), "invalid control frame"),
            (Obj(("type", new PtcJsonString("log")), ("text", new PtcJsonNumber(1))), "invalid log frame"),
            (Obj(("type", new PtcJsonString("done")), ("error", new PtcJsonNull())), "invalid terminal error"),
            (Obj(("type", new PtcJsonString("done")), ("error", Obj(("kind", new PtcJsonString("exception")), ("message", new PtcJsonNumber(1))))), "invalid terminal error"),
            (Obj(("type", new PtcJsonString("done")), ("error", Obj(("kind", new PtcJsonString("timeout")), ("message", new PtcJsonString("forged"))))), "invalid terminal error"),
            (Call(0), "invalid binding call identity"),
            (Obj(("type", new PtcJsonString("call")), ("id", new PtcJsonNumber(1)), ("global", new PtcJsonString("tools")), ("name", new PtcJsonString("constructor")), ("args", new PtcJsonObject(new Dictionary<string, PtcJsonValue>()))), "undeclared binding"),
            (Obj(("type", new PtcJsonString("call")), ("id", new PtcJsonNumber(1)), ("global", new PtcJsonString("tools")), ("name", new PtcJsonString("test")), ("args", new PtcJsonUndefined())), "arguments must be lossless JSON"),
            (Obj(("type", new PtcJsonString("unknown"))), "unknown control message"),
        };

        foreach (var (frame, message) in cases)
        {
            var calls = 0;
            var control = NewControl(bindings: Bindings(async _ => { calls++; return new PtcJsonNumber(1); }));
            control.HandleFrame(Ready(), 9);
            control.HandleFrame(frame, 60);

            Assert.Equal(PtcFailureKind.Protocol, control.Result?.Failure?.Kind);
            Assert.Contains(message, control.Result!.Failure!.Message);
            Assert.Equal(0, calls);
        }
    }

    [Fact]
    public void T2656RefusesRepeatedCallIdInsteadOfDispatchingTwice()
    {
        var calls = 0;
        var control = NewControl(bindings: Bindings(async _ => { calls++; return new PtcJsonNumber(1); }));
        control.HandleFrame(Ready(), 9);

        control.HandleFrame(Call(1), 60);
        control.HandleFrame(Call(1), 60);

        Assert.Equal(PtcFailureKind.Protocol, control.Result?.Failure?.Kind);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T2657BoundsUnresolvedHostCallsByCount()
    {
        var release = new TaskCompletionSource<PtcJsonValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var control = NewControl(
            bindings: Bindings(async _ => { Interlocked.Increment(ref calls); return await release.Task; }),
            maxPendingCalls: 1);
        control.HandleFrame(Ready(), 9);

        control.HandleFrame(Call(1, new string('a', 300)), 320);
        control.HandleFrame(Call(2, new string('b', 300)), 320);

        Assert.Equal(PtcFailureKind.Protocol, control.Result?.Failure?.Kind);
        Assert.Contains("pending binding calls exceed", control.Result!.Failure!.Message);
        Assert.Equal(1, calls);
        release.TrySetResult(new PtcJsonNull());
    }

    [Fact]
    public void T2658BoundsUnresolvedHostCallsByFrameBytes()
    {
        var release = new TaskCompletionSource<PtcJsonValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var control = NewControl(
            bindings: Bindings(async _ => { Interlocked.Increment(ref calls); return await release.Task; }),
            maxMessageBytes: 512);
        control.HandleFrame(Ready(), 9);

        control.HandleFrame(Call(1, new string('a', 300)), 320);
        control.HandleFrame(Call(2, new string('b', 300)), 320);

        Assert.Equal(PtcFailureKind.Protocol, control.Result?.Failure?.Kind);
        Assert.Contains("pending binding calls exceed", control.Result!.Failure!.Message);
        Assert.Equal(1, calls);
        release.TrySetResult(new PtcJsonNull());
    }

    [Fact]
    public void T2659RejectsUntransferableCompletionWithoutSubstitutingValue()
    {
        var control = NewControl();
        control.HandleFrame(Ready(), 9);
        control.HandleFrame(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonUndefined())), 30);

        Assert.Equal(PtcFailureKind.InvalidOutput, control.Result?.Failure?.Kind);
        Assert.False(control.Result?.ValuePresent ?? false);
    }

    [Fact]
    public async Task T2660ReturnsNonLosslessBindingResolutionAsProgramVisibleFailure()
    {
        var control = NewControl(bindings: Bindings(_ => Task.FromResult<PtcJsonValue?>(new PtcJsonNumber(double.NaN))));
        control.HandleFrame(Ready(), 9);

        control.HandleFrame(Call(1), 60);
        control.HandleFrame(Obj(("type", new PtcJsonString("done"))), 14);
        await WaitForAsync(() => control.Sent.Count >= 2);

        Assert.Null(control.Result?.Failure);
        var reply = control.Sent.FirstOrDefault(frame => TypeOf(frame) == "reply");
        Assert.NotNull(reply);
        Assert.False(((PtcJsonObject)reply).Entries["ok"] is PtcJsonBool { Value: true });
        Assert.Contains("lossless JSON", ((PtcJsonString)((PtcJsonObject)reply).Entries["message"]!).Value);
    }

    [Fact]
    public async Task T2661DoesNotPublishLateBindingReplyAfterProgramSettles()
    {
        var release = new TaskCompletionSource<PtcJsonValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var control = NewControl(bindings: Bindings(async _ => await release.Task));
        control.HandleFrame(Ready(), 9);

        control.HandleFrame(Call(1), 60);
        control.HandleFrame(Obj(("type", new PtcJsonString("done"))), 14);
        Assert.True(control.Settled);
        release.TrySetResult(new PtcJsonNumber(42));
        await Task.Delay(30);

        Assert.DoesNotContain(control.Sent, frame => TypeOf(frame) == "reply");
    }

    [Fact]
    public async Task T2662TurnsOversizedBindingReplyIntoProtocolFailure()
    {
        var control = NewControl(
            bindings: Bindings(_ => Task.FromResult<PtcJsonValue?>(new PtcJsonString(new string('x', 512)))),
            send: _ => Task.FromException(new InvalidOperationException("control output exceeds 256 queued bytes")));
        control.HandleFrame(Ready(), 9);

        control.HandleFrame(Call(1), 60);
        await WaitForAsync(() => control.Settled);

        Assert.Equal(PtcFailureKind.Protocol, control.Result?.Failure?.Kind);
        Assert.Equal("control output exceeds 256 queued bytes", control.Result?.Failure?.Message);
    }

    [Fact]
    public void T2663RetainsAdmittedLogsWhenProgramReportsOutputLimit()
    {
        var control = NewControl();
        control.HandleFrame(Ready(), 9);
        control.HandleFrame(Obj(("type", new PtcJsonString("log")), ("text", new PtcJsonString("retained"))), 24);
        control.HandleFrame(Obj(("type", new PtcJsonString("done")), ("error", Obj(
            ("kind", new PtcJsonString("output-limit")),
            ("message", new PtcJsonString("child ledger exhausted"))))), 80);

        Assert.Equal(PtcFailureKind.OutputLimit, control.Result?.Failure?.Kind);
        Assert.Equal(["retained"], control.Result?.Logs);
        Assert.True(control.Result?.OutputOverflow);
    }

    [Fact]
    public async Task T2664ReplyToBindingMapsMissingThrownAndLosslessResolutions()
    {
        var missing = await PtcHostControl.ReplyToBindingAsync(1, null, new PtcJsonNull());
        Assert.False(missing.Entries["ok"] is PtcJsonBool { Value: true });
        Assert.Contains("binding is unavailable in this evaluation", ((PtcJsonString)missing.Entries["message"]).Value);

        var thrown = await PtcHostControl.ReplyToBindingAsync(2,
            _ => throw new InvalidOperationException("boom"), new PtcJsonNull());
        Assert.Equal("boom", ((PtcJsonString)thrown.Entries["message"]).Value);

        var ok = await PtcHostControl.ReplyToBindingAsync(3,
            _ => Task.FromResult<PtcJsonValue?>(new PtcJsonNumber(42)), new PtcJsonNull());
        Assert.Equal(new PtcJsonBool(true), ok.Entries["ok"]);
        Assert.Equal(new PtcJsonNumber(42), ok.Entries["value"]);
    }

    [Fact]
    public void T2932SerializesConcurrentRawAdmissionsWithoutLosingLogs()
    {
        var control = NewControl(maxOutputBytes: 1_000_000);
        using var barrier = new Barrier(2);
        var threads = new Thread[2];
        for (var t = 0; t < 2; t++)
        {
            var index = t;
            threads[t] = new Thread(() =>
            {
                for (var i = 0; i < 2000; i++)
                {
                    barrier.SignalAndWait();
                    control.Admit($"t{index}-{i}");
                }
            });
            threads[t].Start();
        }

        foreach (var thread in threads) thread.Join();
        Assert.Equal(4000, control.Logs.Count);
        Assert.Equal(4000, control.Logs.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("diagnostic-overflow")]
    [InlineData("late-native-overflow")]
    public void T2993KeepsTerminalFailureWhenOuterOutputOverflows(string trigger)
    {
        // 上游 index.ts:294-297 的 denied 归因先于 output.limit 定稿；排空期原生输出溢出只改结果，不改写终帧失败。
        var control = NewControl(maxOutputBytes: 128);
        control.HandleFrame(Ready(), 9);
        var message = "EACCES: policy denied" +
            (trigger == "diagnostic-overflow" ? "; " + new string('x', 200) : string.Empty);
        control.HandleFrame(Obj(("type", new PtcJsonString("done")), ("error",
            Obj(("kind", new PtcJsonString("exception")), ("message", new PtcJsonString(message))))), 64);
        if (trigger == "late-native-overflow")
        {
            control.Admit(new string('y', 200));
            control.RecalculateResult();
        }

        var result = Assert.IsType<PtcHostControlResult>(control.Result);
        Assert.Equal(PtcFailureKind.OutputLimit, result.Failure?.Kind);
        Assert.NotNull(control.TerminalFailure);
        Assert.Equal(PtcFailureKind.Exception, control.TerminalFailure.Kind);
        Assert.Equal(message, control.TerminalFailure.Message);
    }

    [Theory]
    [InlineData("before-ready", false)]
    [InlineData("after-success", false)]
    [InlineData("after-protocol", true)]
    public void T2994RecordsTerminalFailureOnlyOnSettledFailures(string outcome, bool expectFailure)
    {
        var control = NewControl();
        if (outcome == "after-success" || outcome == "after-protocol")
        {
            control.HandleFrame(Ready(), 9);
            if (outcome == "after-success")
            {
                control.HandleFrame(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonNumber(42))), 20);
            }
            else
            {
                control.HandleFrame(Obj(("type", new PtcJsonString("bogus"))), 9);
            }
        }

        if (expectFailure)
        {
            Assert.NotNull(control.TerminalFailure);
            Assert.Equal(PtcFailureKind.Protocol, control.TerminalFailure.Kind);
            Assert.Contains("unknown control message", control.TerminalFailure.Message);
        }
        else
        {
            Assert.Null(control.TerminalFailure);
        }
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public void T2996FoldsJsonNullCompletionWhenBudgetCannotCarryIt(int maxOutputBytes, bool expectLimit)
    {
        // 上游 output-ledger.ts:23-26：done.value = null 计入 4 字节完成值预算，不得被当作无值绕过。
        var control = NewControl(maxOutputBytes: maxOutputBytes);
        control.HandleFrame(Ready(), 9);
        control.HandleFrame(Obj(
            ("type", new PtcJsonString("done")),
            ("value", new PtcJsonNull())), 20);

        var result = Assert.IsType<PtcHostControlResult>(control.Result);
        if (expectLimit)
        {
            Assert.Equal(PtcFailureKind.OutputLimit, result.Failure?.Kind);
            Assert.False(result.ValuePresent);
            Assert.Null(result.Value);
        }
        else
        {
            Assert.Null(result.Failure);
            Assert.True(result.ValuePresent);
            Assert.Equal(new PtcJsonNull(), result.Value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T3010IsLosslessRejectsNegativeZeroAtEveryDepth(bool nested)
    {
        Assert.False(PtcHostControl.IsLossless(new PtcJsonNumber(-0.0)));
        Assert.True(PtcHostControl.IsLossless(new PtcJsonNumber(0.0)));
        PtcJsonValue candidate = nested
            ? Obj(("n", new PtcJsonArray([new PtcJsonNumber(-0.0)])))
            : new PtcJsonArray([new PtcJsonNumber(-0.0)]);
        Assert.False(PtcHostControl.IsLossless(candidate));
    }

    [Theory]
    [InlineData("root")]
    [InlineData("array")]
    [InlineData("object")]
    public void T3011DoneFrameRejectsNegativeZeroCompletion(string shape)
    {
        var control = NewControl();
        control.HandleFrame(Ready(), 9);
        PtcJsonValue value = shape switch
        {
            "root" => new PtcJsonNumber(-0.0),
            "array" => new PtcJsonArray([new PtcJsonNumber(-0.0)]),
            _ => Obj(("n", new PtcJsonNumber(-0.0))),
        };
        control.HandleFrame(Obj(("type", new PtcJsonString("done")), ("value", value)), 40);
        Assert.Equal(PtcFailureKind.InvalidOutput, control.Result?.Failure?.Kind);
        Assert.Contains("lossless JSON", control.Result!.Failure!.Message);

        var zero = NewControl();
        zero.HandleFrame(Ready(), 9);
        zero.HandleFrame(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonNumber(0.0))), 40);
        Assert.Null(zero.Result?.Failure);
        Assert.Equal(new PtcJsonNumber(0.0), zero.Result?.Value);
    }

    [Fact]
    public async Task T3012BindingResolutionRejectsNegativeZero()
    {
        var reply = await PtcHostControl.ReplyToBindingAsync(
            1, _ => Task.FromResult<PtcJsonValue?>(new PtcJsonNumber(-0.0)), new PtcJsonNull());
        Assert.False(Assert.IsType<PtcJsonBool>(reply.Entries["ok"]).Value);
        Assert.Contains("lossless JSON", Assert.IsType<PtcJsonString>(reply.Entries["message"]).Value);

        var ok = await PtcHostControl.ReplyToBindingAsync(
            2, _ => Task.FromResult<PtcJsonValue?>(new PtcJsonNumber(0.0)), new PtcJsonNull());
        Assert.True(Assert.IsType<PtcJsonBool>(ok.Entries["ok"]).Value);
    }

    [Fact]
    public void T3013BindingCallArgumentsRejectNegativeZero()
    {
        var calls = 0;
        var control = NewControl(bindings: Bindings(async _ => { calls++; return new PtcJsonNull(); }));
        control.HandleFrame(Ready(), 9);
        var call = Obj(
            ("type", new PtcJsonString("call")),
            ("id", new PtcJsonNumber(1)),
            ("global", new PtcJsonString("tools")),
            ("name", new PtcJsonString("test")),
            ("args", new PtcJsonArray([new PtcJsonNumber(-0.0)])));
        control.HandleFrame(call, 80);
        Assert.Equal(PtcFailureKind.Protocol, control.Result?.Failure?.Kind);
        Assert.Contains("binding arguments must be lossless JSON", control.Result!.Failure!.Message);
        Assert.Equal(0, calls);
    }

    private static PtcJsonObject Ready() => Obj(("type", new PtcJsonString("ready")));

    private static PtcJsonObject Call(long id, string arg = "arg") => Obj(
        ("type", new PtcJsonString("call")),
        ("id", new PtcJsonNumber(id)),
        ("global", new PtcJsonString("tools")),
        ("name", new PtcJsonString("test")),
        ("args", Obj(("text", new PtcJsonString(arg)))));

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> Bindings(
        Func<PtcJsonValue, Task<PtcJsonValue?>> fn) =>
        new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>
        {
            ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>> { ["test"] = fn },
        };

    private static PtcHostControl NewControl(
        Func<PtcJsonValue, Task>? send = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>? bindings = null,
        int maxPendingCalls = 128,
        int maxMessageBytes = 4096,
        int maxOutputBytes = 1024) =>
        new(new PtcHostControlOptions(
            BootData,
            bindings ?? PtcHostControlOptions.EmptyBindings,
            maxPendingCalls,
            maxMessageBytes,
            maxOutputBytes),
            send ?? (_ => Task.CompletedTask));

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static string TypeOf(PtcJsonValue value) =>
        value is PtcJsonObject obj && obj.Entries.TryGetValue("type", out var kind) && kind is PtcJsonString text
            ? text.Value
            : string.Empty;

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, cts.Token);
    }
}
