namespace Dsh.Tools.Tests;

using System.Buffers.Binary;

/// <summary>
/// 子进程控制握手与程序编排的接线（上游 <c>process.ts</c> 调 <c>runProgram</c>，
/// 判据 <c>tests/process-main.spec.ts</c> 的初始化／握手／终端帧／收口面）。
/// </summary>
public sealed class PtcProgramEvaluatorAdapterTests
{
    private sealed class FakeOutput : IProgramOutputStream
    {
        public readonly List<string> Writes = [];
        public bool Write(string text) { Writes.Add(text); return true; }
    }

    private sealed class FakeTransport : IJsonChannelTransport, IDisposable
    {
        private IJsonChannelSink? _sink;
        public FakeTransport? Peer { get; set; }
        public int DestroyCount { get; private set; }
        public bool HoldWrites { get; set; }
        public List<TaskCompletionSource> PendingWrites { get; } = [];
        public int WrittenFrames { get; private set; }
        public void Attach(IJsonChannelSink sink) => _sink = sink;
        public void Detach() => _sink = null;
        public Task WriteAsync(ReadOnlyMemory<byte> frame)
        {
            WrittenFrames++;
            var hold = HoldWrites;
            Peer?._sink?.OnData(frame.Span);
            if (!hold) return Task.CompletedTask;
            var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PendingWrites.Add(ack);
            return ack.Task;
        }
        public void CompleteWrites()
        {
            foreach (var ack in PendingWrites.ToArray()) ack.TrySetResult();
            PendingWrites.Clear();
        }
        public void Destroy() => DestroyCount++;
        public void FeedRaw(byte[] raw) => _sink?.OnData(raw);
        public void Error(Exception error) => _sink?.OnError(error);
        public void CloseHost() => _sink?.OnClose();
        public void Dispose() => _sink = null;
    }

    private delegate Task<PtcJsonValue?> Body(
        PtcProgramBoot boot,
        PtcProgramConsole console,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> namespaces,
        PtcProgramStream stdout,
        PtcProgramStream stderr);

    private sealed class DelegateEvaluator(Body body) : IPtcProgramEvaluator
    {
        public Task<PtcJsonValue?> EvaluateAsync(
            PtcProgramBoot boot,
            PtcProgramConsole console,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> namespaces,
            PtcProgramStream stdout,
            PtcProgramStream stderr) => body(boot, console, namespaces, stdout, stderr);
    }

    private static (FakeTransport Child, FakeTransport Host) LinkedPair()
    {
        var child = new FakeTransport();
        var host = new FakeTransport { Peer = child };
        child.Peer = host;
        return (child, host);
    }

    private static ProgramProcessState NewState(Dictionary<string, string?>? env = null, FakeOutput? stdout = null, FakeOutput? stderr = null) => new()
    {
        Env = env ?? [],
        Stdout = stdout ?? new FakeOutput(),
        Stderr = stderr ?? new FakeOutput(),
    };

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static PtcJsonArray Wire(PtcJsonValue value) => new(PtcJsonWireCodec.Encode(value).ToArray());

    private static PtcJsonObject Boot(int maxOutputBytes, params PtcNamespaceDeclaration[] namespaces)
    {
        var declarations = namespaces.Select(ns => Obj(
            ("global", new PtcJsonString(ns.Global)),
            ("names", new PtcJsonArray(ns.Names.Select(name => (PtcJsonValue)new PtcJsonString(name)).ToArray())),
            ("errorClass", ns.ErrorClass is null
                ? new PtcJsonNull()
                : Obj(
                    ("name", new PtcJsonString(ns.ErrorClass.Name)),
                    ("memberNameProperty", new PtcJsonString(ns.ErrorClass.MemberNameProperty)))))).ToArray();
        return Obj(
            ("type", new PtcJsonString("boot")),
            ("data", Obj(
                ("code", new PtcJsonString("return tools.echo({})")),
                ("namespaces", new PtcJsonArray(declarations)),
                ("maxOutputBytes", new PtcJsonNumber(maxOutputBytes)))));
    }

    private static PtcJsonObject Reply(long id, bool ok, PtcJsonValue? value = null, string? message = null) =>
        ok
            ? Obj(("type", new PtcJsonString("reply")), ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(true)), ("value", value!))
            : Obj(("type", new PtcJsonString("reply")), ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(false)), ("message", new PtcJsonString(message!)));

    private static string TypeOf(PtcJsonValue value) =>
        value is PtcJsonObject obj && obj.Entries.TryGetValue("type", out var kind) && kind is PtcJsonString text
            ? text.Value
            : string.Empty;

    private static Task peerSend(JsonChannel? peer, PtcJsonValue message) => peer!.SendAsync(message);

    private static PtcNamespaceDeclaration Tools(params string[] names) =>
        new("tools", names, new PtcBindingErrorDescriptor("ToolCallError", "toolName"));

    [Fact]
    public void T2746ParseBootReadsMaxOutputBytesNamespacesAndErrorClass()
    {
        var boot = PtcProgramEvaluatorAdapter.ParseBoot(Boot(1024, Tools("echo")).Entries["data"]);
        Assert.Equal(1024, boot.MaxOutputBytes);
        Assert.Equal("return tools.echo({})", boot.Code);
        Assert.Single(boot.Namespaces);
        Assert.Equal("tools", boot.Namespaces[0].Global);
        Assert.Equal(["echo"], boot.Namespaces[0].Names);
        Assert.Equal(new PtcBindingErrorDescriptor("ToolCallError", "toolName"), boot.Namespaces[0].ErrorClass);

        var minimal = PtcProgramEvaluatorAdapter.ParseBoot(Obj(
            ("maxOutputBytes", new PtcJsonNumber(4)),
            ("namespaces", new PtcJsonArray([]))));
        Assert.Equal(4, minimal.MaxOutputBytes);
        Assert.Empty(minimal.Namespaces);
        Assert.Equal(string.Empty, minimal.Code);
    }

    [Fact]
    public void T2747ParseBootRejectsInvalidLimitAndMalformedDeclarations()
    {
        foreach (var limit in new PtcJsonValue[]
        {
            new PtcJsonNumber(0), new PtcJsonNumber(3), new PtcJsonNumber(4.5),
            new PtcJsonNumber(double.NaN), new PtcJsonNumber((double)int.MaxValue + 1),
            new PtcJsonString("1024"), new PtcJsonNull(),
        })
        {
            var bad = Obj(("maxOutputBytes", limit), ("namespaces", new PtcJsonArray([])));
            Assert.Equal("invalid program boot data",
                Assert.Throws<InvalidOperationException>(() => PtcProgramEvaluatorAdapter.ParseBoot(bad)).Message);
        }

        var malformed = new PtcJsonValue[]
        {
            new PtcJsonNull(),
            Obj(("maxOutputBytes", new PtcJsonNumber(10))),
            Obj(("maxOutputBytes", new PtcJsonNumber(10)), ("namespaces", new PtcJsonObject(new Dictionary<string, PtcJsonValue>()))),
            Obj(("maxOutputBytes", new PtcJsonNumber(10)), ("namespaces", new PtcJsonArray([new PtcJsonNull()]))),
            Obj(("maxOutputBytes", new PtcJsonNumber(10)), ("namespaces", new PtcJsonArray([
                Obj(("global", new PtcJsonString("tools")), ("names", new PtcJsonArray([new PtcJsonNumber(1)])))]))),
        };
        foreach (var boot in malformed)
        {
            Assert.Equal("invalid program boot data",
                Assert.Throws<InvalidOperationException>(() => PtcProgramEvaluatorAdapter.ParseBoot(boot)).Message);
        }
    }

    [Fact]
    public async Task T2748EndToEndClearsEnvironmentDispatchesBindingReplyAndFlushesDone()
    {
        var (child, host) = LinkedPair();
        var native = new Dictionary<string, string?>
        {
            ["FIXTURE_SECRET"] = "test",
            ["PATH"] = "/native/bin",
            ["TEMP"] = "C:\\sandbox-temp",
        };
        var state = NewState(native);
        var messages = new List<PtcJsonValue>();
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            messages.Add(raw);
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot(1024, Tools("echo")));
            if (TypeOf(raw) == "call") _ = peerSend(peer, Reply(1, true, Wire(new PtcJsonNumber(42))));
            if (TypeOf(raw) == "done") hostClosed.TrySetResult();
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator(async (_, console, namespaces, _, _) =>
        {
            var value = await namespaces["tools"]["echo"](Obj(("n", new PtcJsonNumber(21))))
                .WaitAsync(TimeSpan.FromSeconds(5));
            console.Log("got", value);
            return Obj(("doubled", value));
        });

        await PtcChildProcess.RunNodeMainAsync(child, 4096, state,
            new PtcProgramEvaluatorAdapter(evaluator), () => hostClosed.Task);

        Assert.Empty(state.Env);
        Assert.Equal(["PATH", "TEMP"], native.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Null(state.ExitCode);
        Assert.Equal(["ready", "call", "log", "done"], messages.Select(TypeOf).ToArray());
        Assert.Equal("got 42", ((PtcJsonObject)messages[2]).Entries["text"] is PtcJsonString text ? text.Value : "");
        var done = messages[3];
        Assert.Equal(new PtcJsonNumber(42),
            Assert.IsType<PtcJsonObject>(PtcJsonWireCodec.Decode(Assert.IsType<PtcJsonArray>(((PtcJsonObject)done).Entries["value"]))).Entries["doubled"]);
        peer.Close();
    }

    [Fact]
    public async Task T2749EndToEndBridgesStdoutAndStderrWritesIntoTheSameLogBudget()
    {
        var (child, host) = LinkedPair();
        var state = NewState();
        var logs = new List<string>();
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot(1024));
            if (TypeOf(raw) == "log") logs.Add(((PtcJsonString)((PtcJsonObject)raw).Entries["text"]).Value);
            if (TypeOf(raw) == "done") hostClosed.TrySetResult();
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator((_, console, _, stdout, stderr) =>
        {
            stdout.Write("out-1");
            console.Warn("warn-2");
            stderr.Write("err-3");
            return Task.FromResult<PtcJsonValue?>(new PtcJsonNull());
        });

        await PtcChildProcess.RunNodeMainAsync(child, 4096, state,
            new PtcProgramEvaluatorAdapter(evaluator), () => hostClosed.Task);

        Assert.Equal(["out-1", "warn-2", "err-3"], logs);
        Assert.Null(state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2750EndToEndPreparedExceptionBecomesDoneError()
    {
        var (child, host) = LinkedPair();
        var state = NewState();
        PtcJsonValue? done = null;
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot(1024));
            if (TypeOf(raw) == "done") { done = raw; hostClosed.TrySetResult(); }
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator((_, _, _, _, _) => throw new InvalidOperationException("boom"));

        await PtcChildProcess.RunNodeMainAsync(child, 4096, state,
            new PtcProgramEvaluatorAdapter(evaluator), () => hostClosed.Task);

        var error = Assert.IsType<PtcJsonObject>(Assert.IsType<PtcJsonObject>(done).Entries["error"]);
        Assert.Equal("exception", ((PtcJsonString)error.Entries["kind"]).Value);
        Assert.Equal("boom", ((PtcJsonString)error.Entries["message"]).Value);
        Assert.Null(state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2751EndToEndLogsOverflowReportsOutputLimitBeforeDone()
    {
        var (child, host) = LinkedPair();
        var state = NewState();
        var messages = new List<PtcJsonValue>();
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            messages.Add(raw);
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot(4));
            if (TypeOf(raw) == "done") hostClosed.TrySetResult();
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator((_, console, _, _, _) =>
        {
            console.Log("12345");
            return Task.FromResult<PtcJsonValue?>(new PtcJsonNull());
        });

        await PtcChildProcess.RunNodeMainAsync(child, 4096, state,
            new PtcProgramEvaluatorAdapter(evaluator), () => hostClosed.Task);

        Assert.Equal(["ready", "output-limit", "done"], messages.Select(TypeOf).ToArray());
        var error = Assert.IsType<PtcJsonObject>(((PtcJsonObject)messages[2]).Entries["error"]);
        Assert.Equal("output-limit", ((PtcJsonString)error.Entries["kind"]).Value);
        Assert.Equal("outer output exceeded 4 bytes", ((PtcJsonString)error.Entries["message"]).Value);
        Assert.Null(state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2752EndToEndHostFailureReplyIsCatchableThroughAdapter()
    {
        var (child, host) = LinkedPair();
        var state = NewState();
        PtcJsonValue? done = null;
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot(1024, Tools("x")));
            if (TypeOf(raw) == "call") _ = peerSend(peer, Reply(1, false, message: "denied by host"));
            if (TypeOf(raw) == "done") { done = raw; hostClosed.TrySetResult(); }
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator(async (_, _, namespaces, _, _) =>
        {
            try
            {
                await namespaces["tools"]["x"](Obj()).WaitAsync(TimeSpan.FromSeconds(5));
                return null;
            }
            catch (PtcBindingCallException error)
            {
                return Obj(("caught", new PtcJsonBool(true)),
                    ("name", new PtcJsonString(error.Name)),
                    ("toolName", new PtcJsonString(error.MemberName)),
                    ("message", new PtcJsonString(error.Message)));
            }
        });

        await PtcChildProcess.RunNodeMainAsync(child, 4096, state,
            new PtcProgramEvaluatorAdapter(evaluator), () => hostClosed.Task);

        var result = Assert.IsType<PtcJsonObject>(
            PtcJsonWireCodec.Decode(Assert.IsType<PtcJsonArray>(Assert.IsType<PtcJsonObject>(done).Entries["value"])));
        Assert.Equal(new PtcJsonBool(true), result.Entries["caught"]);
        Assert.Equal(new PtcJsonString("ToolCallError"), result.Entries["name"]);
        Assert.Equal(new PtcJsonString("x"), result.Entries["toolName"]);
        Assert.Equal(new PtcJsonString("denied by host"), result.Entries["message"]);
        Assert.Null(state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2753EndToEndKeepsControlOpenUntilHostClosesAfterDone()
    {
        var (child, host) = LinkedPair();
        var state = NewState();
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot(1024, Tools("x")));
            if (TypeOf(raw) == "call") _ = peerSend(peer, Reply(1, true, Wire(new PtcJsonString("ok"))));
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator(async (_, _, namespaces, _, _) =>
            await namespaces["tools"]["x"](Obj()).WaitAsync(TimeSpan.FromSeconds(5)));

        var main = PtcChildProcess.RunNodeMainAsync(child, 4096, state,
            new PtcProgramEvaluatorAdapter(evaluator), () => hostClosed.Task);

        await Task.Delay(100);
        Assert.False(main.IsCompleted);
        Assert.Equal(0, child.DestroyCount);
        hostClosed.TrySetResult();
        await main.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2754EndToEndRecordsExitCodeOneWhenPeerFailsBeforeBoot()
    {
        var (child, host) = LinkedPair();
        var state = NewState();
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready") child.Error(new IOException("pipe failed"));
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator((_, _, _, _, _) => Task.FromResult<PtcJsonValue?>(null));

        await Assert.ThrowsAnyAsync<Exception>(() => PtcChildProcess.RunNodeMainAsync(child, 4096, state,
            new PtcProgramEvaluatorAdapter(evaluator)));

        Assert.Equal(1, state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2755EndToEndQueuedControlWriteOverflowSetsExitCodeOne()
    {
        var (child, host) = LinkedPair();
        var state = NewState();
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 1024, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready")
            {
                child.HoldWrites = true;
                _ = peerSend(peer, Boot(8_000));
            }
        }, (_, _) => { });
        var evaluator = new DelegateEvaluator((_, console, _, _, _) =>
        {
            for (var index = 0; index < 30; index++) console.Log(new string('x', 100));
            return Task.FromResult<PtcJsonValue?>(null);
        });

        await PtcChildProcess.RunNodeMainAsync(child, 1024, state,
            new PtcProgramEvaluatorAdapter(evaluator)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, state.ExitCode);
        child.CompleteWrites();
        peer.Close();
    }

    [Fact]
    public async Task T2756EndToEndRejectsInvalidLimitAndUnexpectedFirstFrame()
    {
        var evaluator = new DelegateEvaluator((_, _, _, _, _) => Task.FromResult<PtcJsonValue?>(null));
        var adapter = new PtcProgramEvaluatorAdapter(evaluator);
        foreach (var limit in new double[] { 0, -1, 1.5, 4_294_967_296d })
        {
            var (child, _) = LinkedPair();
            await Assert.ThrowsAsync<ArgumentException>(() =>
                PtcChildProcess.RunNodeMainAsync(child, limit, NewState(), adapter));
        }

        var (child2, host2) = LinkedPair();
        JsonChannel? peer = null;
        peer = new JsonChannel(host2, 4096, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Reply(1, true, Wire(new PtcJsonNumber(1))));
        }, (_, _) => { });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PtcChildProcess.RunNodeMainAsync(child2, 4096, NewState(), adapter));
        peer.Close();
    }
}
