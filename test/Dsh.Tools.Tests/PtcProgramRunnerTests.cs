namespace Dsh.Tools.Tests;

/// <summary>
/// 子进程侧运行编排（上游 <c>ptc-runtime-node/tests/bootstrap.spec.ts</c> 的
/// <c>makeConsoleShim</c>／<c>captureStreamWrites</c>／<c>runProgram</c> 判据面）。
/// </summary>
public sealed class PtcProgramRunnerTests
{
    private sealed class FakePort : IPtcProgramPort
    {
        public List<PtcJsonValue> Sent { get; } = [];

        public Func<PtcJsonValue, PtcJsonValue?>? Respond { get; set; }

        public event Action<PtcJsonValue>? Message;

        public void PostMessage(PtcJsonValue message)
        {
            Sent.Add(message);
            var reply = Respond?.Invoke(message);
            if (reply is not null) _ = Task.Run(() => Deliver(reply));
        }

        public void Deliver(PtcJsonValue reply) => Message?.Invoke(reply);

        public List<string> Logs() => Sent
            .OfType<PtcJsonObject>()
            .Where(frame => frame.Entries.TryGetValue("type", out var kind) &&
                            kind is PtcJsonString { Value: "log" })
            .Select(frame => ((PtcJsonString)frame.Entries["text"]).Value)
            .ToList();

        public bool SawOutputLimit => Sent.OfType<PtcJsonObject>().Any(frame =>
            frame.Entries.TryGetValue("type", out var kind) &&
            kind is PtcJsonString { Value: "output-limit" });

        public PtcJsonObject Done()
        {
            var dones = Sent.OfType<PtcJsonObject>().Where(frame =>
                frame.Entries.TryGetValue("type", out var kind) &&
                kind is PtcJsonString { Value: "done" }).ToList();
            Assert.Single(dones);
            return dones[0];
        }

        public PtcJsonValue? DoneValue()
        {
            var done = Done();
            return done.Entries.TryGetValue("value", out var wire)
                ? PtcJsonWireCodec.Decode(wire)
                : null;
        }

        public (string Kind, string Message)? DoneError()
        {
            var done = Done();
            if (!done.Entries.TryGetValue("error", out var error) || error is not PtcJsonObject obj) return null;
            return (((PtcJsonString)obj.Entries["kind"]).Value, ((PtcJsonString)obj.Entries["message"]).Value);
        }
    }

    private delegate Task<PtcJsonValue?> EvaluatorBody(
        PtcProgramBoot boot,
        PtcProgramConsole console,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> namespaces,
        PtcProgramStream stdout,
        PtcProgramStream stderr);

    private sealed class DelegateEvaluator(EvaluatorBody body) : IPtcProgramEvaluator
    {
        public Task<PtcJsonValue?> EvaluateAsync(
            PtcProgramBoot boot,
            PtcProgramConsole console,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> namespaces,
            PtcProgramStream stdout,
            PtcProgramStream stderr) => body(boot, console, namespaces, stdout, stderr);
    }

    private static PtcJsonObject Frame(params (string Key, PtcJsonValue Value)[] entries)
    {
        var map = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return new PtcJsonObject(map);
    }

    private static PtcJsonObject Reply(long id, bool ok, PtcJsonValue? value = null, string? message = null) =>
        ok
            ? Frame(("type", new PtcJsonString("reply")), ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(true)), ("value", value!))
            : Frame(("type", new PtcJsonString("reply")), ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(false)), ("message", new PtcJsonString(message!)));

    private static PtcJsonArray Wire(PtcJsonValue value) => new(PtcJsonWireCodec.Encode(value).ToArray());

    private static PtcNamespaceDeclaration Tools(params string[] names) =>
        new("tools", names, new PtcBindingErrorDescriptor("ToolCallError", "toolName"));

    private static PtcProgramBoot Boot(int maxBytes = 65_536, params PtcNamespaceDeclaration[] namespaces) =>
        new(maxBytes, namespaces, "body");

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) => Frame(entries);

    private static long CallId(PtcJsonValue frame) =>
        frame is PtcJsonObject obj &&
        obj.Entries.TryGetValue("id", out var idValue) &&
        idValue is PtcJsonNumber { Value: var id }
            ? (long)id
            : throw new InvalidOperationException("missing call id");

    [Fact]
    public void T2734ConsoleShimCapturesFiveMethodsAndRendersNonStringsInspectStyle()
    {
        var seen = new List<string>();
        var console = new PtcProgramConsole(new PtcLogBuffer(1_000, seen.Add));
        console.Log("plain", Obj(("a", new PtcJsonNumber(1))));
        console.Info("i");
        console.Warn("w");
        console.Error("e");
        console.Debug("d");
        Assert.Equal(["plain { a: 1 }", "i", "w", "e", "d"], seen);
    }

    [Fact]
    public void T2735CaptureStreamWritesRedirectsWritesAndRestoresOnRequest()
    {
        var seen = new List<string>();
        var underlying = "";
        var stream = new PtcProgramStream((text, _) => { underlying += text; return true; });
        var buffer = new PtcLogBuffer(1_000, seen.Add);
        using (PtcProgramCapture.CaptureStreamWrites(buffer, stream))
        {
            stream.Write("captured");
            stream.Write("Bytes");
        }
        stream.Write("after");
        Assert.Equal(["captured", "Bytes"], seen);
        Assert.Equal("after", underlying);
    }

    [Fact]
    public async Task T2736CaptureStreamWritesInvokesCallbackAsynchronouslyInBothShapes()
    {
        var buffer = new PtcLogBuffer(1_000, _ => { });
        var stream = new PtcProgramStream();
        PtcProgramCapture.CaptureStreamWrites(buffer, stream);
        var calls = 0;
        stream.Write("two-arg", () => Interlocked.Increment(ref calls));
        stream.Write("three-arg", () => Interlocked.Increment(ref calls));
        Assert.Equal(0, calls);
        await Task.Delay(50);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task T2737CaptureStreamWritesStillFiresCallbackForDroppedWrite()
    {
        var buffer = new PtcLogBuffer(4, _ => { });
        var stream = new PtcProgramStream();
        PtcProgramCapture.CaptureStreamWrites(buffer, stream);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.Write("this write overflows the budget and is dropped", () => completion.TrySetResult());
        stream.Write("also dropped", () => completion.TrySetResult());
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T2738RunProgramEndToEndBindingsConsoleAndReturnValue()
    {
        var port = new FakePort
        {
            Respond = message => message is PtcJsonObject obj &&
                obj.Entries.TryGetValue("type", out var kind) &&
                kind is PtcJsonString { Value: "call" } &&
                obj.Entries.TryGetValue("args", out var wire) &&
                PtcJsonWireCodec.Decode(wire) is PtcJsonObject args &&
                args.Entries.TryGetValue("n", out var number) &&
                number is PtcJsonNumber n
                    ? Reply(CallId(message), true, Wire(new PtcJsonNumber(n.Value * 2)))
                    : null,
        };
        var evaluator = new DelegateEvaluator(async (_, console, namespaces, _, _) =>
        {
            var args = Obj(("n", new PtcJsonNumber(21)));
            var doubled = await namespaces["tools"]["double"](args).WaitAsync(TimeSpan.FromSeconds(5));
            console.Log("got", doubled);
            return Obj(("doubled", doubled));
        });

        var done = await PtcProgramRunner.RunAsync(port, Boot(65_536, Tools("double")),
            evaluator, new PtcProgramStream(), new PtcProgramStream());

        Assert.Equal(["got 42"], port.Logs());
        Assert.NotNull(port.DoneValue());
        Assert.Single(((PtcJsonObject)port.DoneValue()!).Entries);
        Assert.Equal(new PtcJsonNumber(42), ((PtcJsonObject)port.DoneValue()!).Entries["doubled"]);
        Assert.Equal(done, port.Done());
    }

    [Fact]
    public async Task T2739RunProgramReportsWorkerSideLogCaptureOverflowBeforeCompleting()
    {
        var port = new FakePort();
        var evaluator = new DelegateEvaluator((_, console, _, _, _) =>
        {
            console.Log("12345");
            return Task.FromResult<PtcJsonValue?>(new PtcJsonNull());
        });

        await PtcProgramRunner.RunAsync(port, Boot(4), evaluator, new PtcProgramStream(), new PtcProgramStream());

        Assert.Empty(port.Logs());
        Assert.True(port.SawOutputLimit);
        Assert.Equal(("output-limit", "outer output exceeded 4 bytes"), port.DoneError());
    }

    [Fact]
    public async Task T2740RunProgramReportsThrownProgramErrorOnDoneMessage()
    {
        var port = new FakePort();
        var evaluator = new DelegateEvaluator((_, _, _, _, _) =>
            throw new InvalidOperationException("boom"));

        await PtcProgramRunner.RunAsync(port, Boot(), evaluator, new PtcProgramStream(), new PtcProgramStream());

        Assert.Equal(("exception", "boom"), port.DoneError());
        Assert.False(port.Done().Entries.ContainsKey("value"));
    }

    [Fact]
    public async Task T2741RunProgramRendersNonErrorThrowsAndBareExceptions()
    {
        var rawPort = new FakePort();
        var rawEvaluator = new DelegateEvaluator((_, _, _, _, _) => throw new InvalidOperationException("raw-throw"));
        await PtcProgramRunner.RunAsync(rawPort, Boot(), rawEvaluator, new PtcProgramStream(), new PtcProgramStream());
        Assert.Equal(("exception", "raw-throw"), rawPort.DoneError());

        var barePort = new FakePort();
        var bareEvaluator = new DelegateEvaluator((_, _, _, _, _) => throw new Exception("bare"));
        await PtcProgramRunner.RunAsync(barePort, Boot(), bareEvaluator, new PtcProgramStream(), new PtcProgramStream());
        Assert.Equal(("exception", "bare"), barePort.DoneError());
    }

    [Fact]
    public async Task T2742RunProgramReplacesGiantThrownStringsBeforePostingDone()
    {
        var port = new FakePort();
        var evaluator = new DelegateEvaluator((_, _, _, _, _) =>
            throw new InvalidOperationException(new string('x', 1_000_000)));

        await PtcProgramRunner.RunAsync(port, Boot(64), evaluator, new PtcProgramStream(), new PtcProgramStream());

        Assert.Equal(("output-limit", "outer output exceeded 64 bytes"), port.DoneError());
    }

    [Fact]
    public async Task T2743RunProgramSurfacesHostFailureReplyAsCatchableBindingRejection()
    {
        var port = new FakePort
        {
            Respond = message => message is PtcJsonObject obj &&
                obj.Entries.TryGetValue("type", out var kind) &&
                kind is PtcJsonString { Value: "call" }
                    ? Reply(CallId(message), false, message: "denied by host")
                    : null,
        };
        var evaluator = new DelegateEvaluator(async (_, _, namespaces, _, _) =>
        {
            try
            {
                await namespaces["tools"]["x"](Obj()).WaitAsync(TimeSpan.FromSeconds(5));
                return null;
            }
            catch (PtcBindingCallException error)
            {
                return Obj(
                    ("caught", new PtcJsonBool(true)),
                    ("name", new PtcJsonString(error.Name)),
                    ("toolName", new PtcJsonString(error.MemberName)),
                    ("message", new PtcJsonString(error.Message)));
            }
        });

        await PtcProgramRunner.RunAsync(port, Boot(65_536, Tools("x")),
            evaluator, new PtcProgramStream(), new PtcProgramStream());

        var result = Assert.IsType<PtcJsonObject>(port.DoneValue());
        Assert.Equal(new PtcJsonBool(true), result.Entries["caught"]);
        Assert.Equal(new PtcJsonString("ToolCallError"), result.Entries["name"]);
        Assert.Equal(new PtcJsonString("x"), result.Entries["toolName"]);
        Assert.Equal(new PtcJsonString("denied by host"), result.Entries["message"]);
    }

    [Fact]
    public async Task T2744RunProgramMaterializesConsumerDeclaredErrorClass()
    {
        var port = new FakePort
        {
            Respond = message => message is PtcJsonObject obj &&
                obj.Entries.TryGetValue("type", out var kind) &&
                kind is PtcJsonString { Value: "call" }
                    ? Reply(CallId(message), false, message: "helper denied")
                    : null,
        };
        var evaluator = new DelegateEvaluator(async (_, _, namespaces, _, _) =>
        {
            try
            {
                await namespaces["helpers"]["x"](Obj()).WaitAsync(TimeSpan.FromSeconds(5));
                return null;
            }
            catch (PtcBindingCallException error)
            {
                return Obj(
                    ("caught", new PtcJsonBool(true)),
                    ("name", new PtcJsonString(error.Name)),
                    ("helperName", new PtcJsonString(error.MemberName)),
                    ("message", new PtcJsonString(error.Message)));
            }
        });
        var declaration = new PtcNamespaceDeclaration("helpers", ["x"],
            new PtcBindingErrorDescriptor("HelperCallError", "helperName"));

        await PtcProgramRunner.RunAsync(port, Boot(65_536, declaration),
            evaluator, new PtcProgramStream(), new PtcProgramStream());

        var result = Assert.IsType<PtcJsonObject>(port.DoneValue());
        Assert.Equal(new PtcJsonBool(true), result.Entries["caught"]);
        Assert.Equal(new PtcJsonString("HelperCallError"), result.Entries["name"]);
        Assert.Equal(new PtcJsonString("x"), result.Entries["helperName"]);
        Assert.Equal(new PtcJsonString("helper denied"), result.Entries["message"]);
    }

    [Fact]
    public async Task T2745RunProgramIgnoresUnknownReplyIdsAndKeepsStreamCaptureInstalled()
    {
        var port = new FakePort
        {
            Respond = message => message is PtcJsonObject obj &&
                obj.Entries.TryGetValue("type", out var kind) &&
                kind is PtcJsonString { Value: "call" }
                    ? Reply(CallId(message), true, Wire(new PtcJsonString("real")))
                    : null,
        };
        var evaluator = new DelegateEvaluator(async (_, _, namespaces, stdout, stderr) =>
        {
            port.Deliver(Reply(9_999, true, Wire(new PtcJsonString("stray"))));
            var result = await namespaces["tools"]["x"](Obj()).WaitAsync(TimeSpan.FromSeconds(5));
            stdout.Write("stdout-line");
            stderr.Write("stderr-line");
            return result;
        });
        var stdout = new PtcProgramStream();
        var stderr = new PtcProgramStream();
        await PtcProgramRunner.RunAsync(port, Boot(65_536, Tools("x")), evaluator, stdout, stderr);
        stdout.Write("post-run-write");

        Assert.Equal(new PtcJsonString("real"), port.DoneValue());
        Assert.Equal(["stdout-line", "stderr-line", "post-run-write"], port.Logs());
    }
}
