namespace Dsh.Tools.Tests;

using System.Buffers.Binary;

/// <summary>
/// PTC 子进程控制握手与收口（上游 <c>ptc-runtime-node/tests/process-main.spec.ts</c> 的 9 条判据）。
/// </summary>
public sealed class PtcChildProcessTests
{
    [Fact]
    public async Task T2634ClearsEnvironmentDispatchesBindingReplyAndFlushesTerminalFrame()
    {
        var (child, host) = LinkedPair();
        var native = new Dictionary<string, string?>
        {
            ["FIXTURE_SECRET"] = "test",
            ["SystemRoot"] = "C:\\Windows",
            ["PATH"] = "/native/bin",
            ["PATHEXT"] = ".EXE",
            ["WINDIR"] = "C:\\Windows",
            ["TEMP"] = "C:\\sandbox-temp",
            ["TMP"] = "C:\\sandbox-temp",
        };
        var state = NewState(native);
        var messages = new List<PtcJsonValue>();
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            messages.Add(raw);
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot("1024"));
            if (TypeOf(raw) == "call") _ = peerSend(peer, Reply(42));
            if (TypeOf(raw) == "done") hostClosed.TrySetResult();
        }, (_, _) => { });
        var evaluator = new ScriptedEvaluator(async (_, port) =>
        {
            var reply = new TaskCompletionSource<PtcJsonValue>(TaskCreationOptions.RunContinuationsAsynchronously);
            port.OnReply(value => reply.TrySetResult(value));
            port.PostMessage(Obj(("type", new PtcJsonString("call")), ("id", new PtcJsonNumber(1))));
            await reply.Task.WaitAsync(TimeSpan.FromSeconds(5));
            port.PostMessage(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonNumber(42))));
            return null;
        });

        await PtcChildProcess.RunNodeMainAsync(child, 4096, state, evaluator, () => hostClosed.Task);

        Assert.Empty(state.Env);
        Assert.Equal(
            new[] { "PATH", "PATHEXT", "SYSTEMROOT", "TEMP", "TMP", "WINDIR" },
            native.Keys.OrderBy(key => key, StringComparer.Ordinal).Select(key => key.ToUpperInvariant()).ToArray());
        Assert.Null(state.ExitCode);
        Assert.Equal("ready", TypeOf(messages[0]));
        Assert.Equal("call", TypeOf(messages[1]));
        Assert.Equal("done", TypeOf(messages[2]));
        var done = Assert.IsType<PtcJsonObject>(messages[2]);
        Assert.Equal(new PtcJsonNumber(42), done.Entries["value"]);
        peer.Close();
    }

    [Fact]
    public async Task T2635KeepsControlOpenForLateBindingReplyUntilHostCloses()
    {
        var (child, host) = LinkedPair();
        var state = NewState([]);
        var messages = new List<string>();
        var lateReplies = 0;
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) =>
        {
            messages.Add(TypeOf(raw));
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot("1024"));
            if (TypeOf(raw) == "done") { /* 宿主仍持有管道 */ }
        }, (_, _) => { });
        var evaluator = new ScriptedEvaluator((_, port) =>
        {
            port.OnReply(_ => Interlocked.Increment(ref lateReplies));
            port.PostMessage(Obj(("type", new PtcJsonString("call")), ("id", new PtcJsonNumber(7))));
            port.PostMessage(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonNumber(42))));
            return Task.FromResult<PtcJsonValue?>(null);
        });

        var main = PtcChildProcess.RunNodeMainAsync(child, 4096, state, evaluator, () => hostClosed.Task);
        await WaitForAsync(() => messages.Contains("done"));
        await Task.Delay(50);
        Assert.Equal(0, child.DestroyCount);
        Assert.Equal(new[] { "ready", "call", "done" }, messages);
        await peerSend(peer, Reply(42));
        await Task.Delay(50);
        Assert.Equal(0, lateReplies);

        hostClosed.TrySetResult();
        await main.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2636RejectsInvalidBootstrapFrameLimits()
    {
        var (child, _) = LinkedPair();
        foreach (var limit in new double[] { 0, -1, 1.5, 4294967296 })
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(() =>
                PtcChildProcess.RunNodeMainAsync(child, limit, NewState([]), new ScriptedEvaluator()));
            Assert.Contains("invalid control message limit", error.Message);
        }
    }

    [Fact]
    public async Task T2637RejectsUnexpectedFirstControlFrame()
    {
        var (child, host) = LinkedPair();
        var state = NewState([]);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (_, _) => _ = peerSend(peer, Obj(("type", new PtcJsonString("reply")))), (_, _) => { });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PtcChildProcess.RunNodeMainAsync(child, 4096, state, new ScriptedEvaluator()));

        Assert.Contains("expected program boot", error.Message);
        Assert.Equal(1, state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2638RecordsIoFailureBeforeTheBootFrame()
    {
        var (child, host) = LinkedPair();
        var state = NewState([]);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 4096, (raw, frameLength) => child.Error(new IOException("pipe failed")), (_, _) => { });

        await Assert.ThrowsAnyAsync<Exception>(() =>
            PtcChildProcess.RunNodeMainAsync(child, 4096, state, new ScriptedEvaluator()));

        Assert.Equal(1, state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2639ContainsProgramWritesThatExceedQueuedControlOutput()
    {
        var (child, host) = LinkedPair();
        var state = NewState([]);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 1024, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready")
            {
                child.AutoCompleteWrites = false;
                _ = peerSend(peer, Boot("8000"));
            }
        }, (_, _) => { });
        var evaluator = new ScriptedEvaluator((_, port) =>
        {
            for (var index = 0; index < 30; index++)
            {
                port.PostMessage(Obj(("type", new PtcJsonString("log")), ("text", new PtcJsonString(new string('x', 100)))));
            }

            return Task.FromResult<PtcJsonValue?>(null);
        });

        await PtcChildProcess.RunNodeMainAsync(child, 1024, state, evaluator);

        Assert.Equal(1, state.ExitCode);
        child.CompleteWrites();
        peer.Close();
    }

    [Fact]
    public async Task T2640RecordsTerminalFrameThatCannotFitTheWriteBudget()
    {
        var (child, host) = LinkedPair();
        var state = NewState([]);
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 1024, (raw, frameLength) =>
        {
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot("8000"));
        }, (_, _) => { });
        var evaluator = new ScriptedEvaluator((_, port) =>
        {
            port.PostMessage(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonString(new string('x', 2000)))));
            return Task.FromResult<PtcJsonValue?>(null);
        });

        await PtcChildProcess.RunNodeMainAsync(child, 1024, state, evaluator);

        Assert.Equal(1, state.ExitCode);
        peer.Close();
    }

    [Fact]
    public async Task T2641RetainsMalformedHostFrameFailureAfterTheTerminalFrame()
    {
        var (child, host) = LinkedPair();
        var state = NewState([]);
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<string>();
        JsonChannel? peer = null;
        peer = new JsonChannel(host, 1024, (raw, frameLength) =>
        {
            seen.Add(TypeOf(raw));
            if (TypeOf(raw) == "ready") _ = peerSend(peer, Boot("1000"));
        }, (_, _) => { });
        var evaluator = new ScriptedEvaluator((_, port) =>
        {
            port.PostMessage(Obj(("type", new PtcJsonString("done")), ("value", new PtcJsonNumber(42))));
            return Task.FromResult<PtcJsonValue?>(null);
        });

        var main = PtcChildProcess.RunNodeMainAsync(child, 1024, state, evaluator, () => hostClosed.Task);
        await WaitForAsync(() => seen.Contains("done"));
        var header = new byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(header, 1);
        header[4] = 0xff;
        child.FeedRaw(header);
        hostClosed.TrySetResult();
        await main.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, state.ExitCode);
        peer.Close();
    }

    [Fact]
    public void T2642ClearProgramEnvironmentKeepsNativePathsCaseInsensitively()
    {
        var native = new Dictionary<string, string?>
        {
            ["dsh_probe"] = "hidden",
            ["KEYBOARD_LAYOUT"] = "us",
            ["pAtHeXt"] = ".EXE",
            ["systemroot"] = "C:\\Windows",
            ["temp"] = "tmp",
        };
        var state = NewState(native);

        PtcChildProcess.ClearProgramEnvironment(state);

        Assert.Empty(state.Env);
        Assert.NotSame(native, state.Env);
        Assert.Equal(new[] { "pAtHeXt", "systemroot", "temp" }, native.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, cts.Token);
        }
    }

    private static (FakeTransport Child, FakeTransport Host) LinkedPair()
    {
        var child = new FakeTransport();
        var host = new FakeTransport { Peer = child };
        child.Peer = host;
        return (child, host);
    }

    private static ProgramProcessState NewState(Dictionary<string, string?> env) => new()
    {
        Env = env,
        Stdout = new FakeOutput(),
        Stderr = new FakeOutput(),
    };

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static PtcJsonObject Boot(string maxOutputBytes) => Obj(
        ("type", new PtcJsonString("boot")),
        ("data", Obj(
            ("code", new PtcJsonString("return tools.echo({})")),
            ("namespaces", new PtcJsonArray([
                Obj(
                    ("global", new PtcJsonString("tools")),
                    ("names", new PtcJsonArray([new PtcJsonString("echo")])))])),
            ("maxOutputBytes", new PtcJsonNumber(double.Parse(maxOutputBytes, System.Globalization.CultureInfo.InvariantCulture))))));

    private static PtcJsonObject Reply(int value) => Obj(
        ("type", new PtcJsonString("reply")),
        ("id", new PtcJsonNumber(1)),
        ("ok", new PtcJsonBool(true)),
        ("value", new PtcJsonNumber(value)));

    private static string TypeOf(PtcJsonValue value) =>
        value is PtcJsonObject obj && obj.Entries.TryGetValue("type", out var kind) && kind is PtcJsonString text
            ? text.Value
            : string.Empty;

    private static Task peerSend(JsonChannel? peer, PtcJsonValue message) => peer!.SendAsync(message);

    private sealed class ScriptedEvaluator(Func<PtcJsonValue, IProgramPort, Task<PtcJsonValue?>>? script = null) : IProgramEvaluator
    {
        public Task<PtcJsonValue?> EvaluateAsync(PtcJsonValue bootData, IProgramPort port, IProgramOutputStream stdout, IProgramOutputStream stderr) =>
            script is null ? Task.FromResult<PtcJsonValue?>(null) : script(bootData, port);
    }

    private sealed class FakeOutput : IProgramOutputStream
    {
        public bool Write(string text) => true;
    }

    private sealed class FakeTransport : IJsonChannelTransport, IDisposable
    {
        private IJsonChannelSink? _sink;

        public FakeTransport? Peer { get; set; }

        public int DestroyCount { get; private set; }

        public bool AutoCompleteWrites { get; set; } = true;

        public List<TaskCompletionSource> PendingWrites { get; } = [];

        public void Attach(IJsonChannelSink sink) => _sink = sink;

        public void Detach() => _sink = null;

        public Task WriteAsync(ReadOnlyMemory<byte> frame)
        {
            var autoComplete = AutoCompleteWrites;
            Peer?._sink?.OnData(frame.Span);
            if (autoComplete) return Task.CompletedTask;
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
}
