namespace Dsh.Sdk.Client.Tests;

using System.Text;
using System.Text.Json.Nodes;
using JsonRpcAbortSignal = global::Dsh.Sdk.Protocol.JsonRpcAbortSignal;
using JsonRpcResponseError = global::Dsh.Sdk.Protocol.JsonRpcResponseError;
using IJsonRpcInput = global::Dsh.Sdk.Protocol.IJsonRpcInput;
using IJsonRpcOutput = global::Dsh.Sdk.Protocol.IJsonRpcOutput;

/// <summary>
/// §1050 SDK client 运行时编排判据：把 launch 规则与 dispose 阶梯接到真实消费者路径上。
/// </summary>
/// <remarks>
/// 用脚本化 <see cref="FakeRuntimeProcess"/> 替身（与上游 fake-runtime 同形）驱动请求/应答/
/// 超时/退出；断言编排行为而不是再次测帧层（帧层在 protocol 工程已判）。
/// </remarks>
public sealed class SdkHarnessClientTests
{
    private static SdkRuntimeLaunch Launch(
        long? initializeTimeoutMs = null,
        long? requestTimeoutMs = null,
        long? shutdownTimeoutMs = null,
        long? disposeEofGraceMs = null,
        long? disposeGraceMs = null) => new(
        Command: "runtime",
        Args: ["--profile", "sdk"],
        WorkingDirectory: null,
        Environment: () => new Dictionary<string, string?>(),
        Description: "dsh profile \"sdk\"",
        InitializeTimeoutMs: initializeTimeoutMs ?? 5_000,
        RequestTimeoutMs: requestTimeoutMs,
        ShutdownTimeoutMs: shutdownTimeoutMs,
        DisposeEofGraceMs: disposeEofGraceMs,
        DisposeGraceMs: disposeGraceMs);

    private static SdkInitializeParams Init(string cwd = "/work") =>
        new(cwd, "deepseek-official", "deepseek-v4-flash");

    /// <summary>构造期不 spawn；首次 Start 才建进程，重复 Start 幂等。</summary>
    [Fact]
    public void RuntimeSpawnsLazilyAndStartIsIdempotent()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);

        Assert.Equal(0, factory.SpawnCount);
        Assert.Null(client.Process);

        client.Start();
        Assert.Equal(1, factory.SpawnCount);
        var process = client.Process;
        Assert.NotNull(process);

        client.Start();
        Assert.Equal(1, factory.SpawnCount);
        Assert.Same(process, client.Process);
    }

    /// <summary>initialize 握手读出 serverInfo.name/version。</summary>
    [Fact]
    public async Task InitializeReadsBackServerIdentity()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("initialize", _ => Result(new JsonObject
        {
            ["serverInfo"] = new JsonObject { ["name"] = "harness-sdk", ["version"] = "9.9.9" },
        }));

        var info = await client.InitializeAsync(Init());

        Assert.Equal("harness-sdk", info.Name);
        Assert.Equal("9.9.9", info.Version);
        var frame = factory.Process!.Requests.Single();
        Assert.Equal("initialize", (string?)frame["method"]);
        Assert.Equal("/work", (string?)frame["params"]?["cwd"]);
        Assert.Equal("deepseek-official", (string?)frame["params"]?["provider"]);
    }

    /// <summary>initialize 的 reasoningEffort/maxTokens 只在给定时上线。</summary>
    [Fact]
    public async Task InitializeOmitsAbsentOptionalFields()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("initialize", _ => Result(new JsonObject
        {
            ["serverInfo"] = new JsonObject { ["name"] = "n", ["version"] = "v" },
        }));

        await client.InitializeAsync(new SdkInitializeParams("/w", "p", "m", "high", 1234));
        var withExtras = factory.Process!.Requests[^1]["params"]!;
        Assert.Equal("high", (string?)withExtras["reasoningEffort"]);
        Assert.Equal(1234, (int?)withExtras["maxTokens"]);

        await client.InitializeAsync(Init());
        var without = factory.Process!.Requests[^1]["params"]!;
        Assert.Null(without["reasoningEffort"]);
        Assert.Null(without["maxTokens"]);
    }

    /// <summary>initialize 缺 serverInfo（或字段不是字符串）抛协议错误，不当正常握手。</summary>
    [Theory]
    [InlineData("missing-info")]
    [InlineData("info-not-object")]
    [InlineData("name-not-string")]
    public async Task InitializeRejectsMalformedServerIdentity(string shape)
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("initialize", _ => Result(MalformedInfo(shape)));

        await Assert.ThrowsAsync<SdkProtocolException>(() => client.InitializeAsync(Init()));
    }

    /// <summary>initialize 在 initializeTimeoutMs 内无应答 → 超时，且在途条目被放弃清空。</summary>
    [Fact]
    public async Task InitializeTimeoutAbandonsPendingRequest()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(initializeTimeoutMs: 60), factory);
        // 不挂 initialize 应答 → 挂起。
        factory.Script("initialize", _ => Hang());

        await Assert.ThrowsAsync<SdkRequestTimeoutException>(() => client.InitializeAsync(Init()));
        Assert.Equal(0, client.PendingRequestCount);
    }

    /// <summary>单次 timeoutMs 覆盖启动规格的 request 档。</summary>
    [Fact]
    public async Task PerCallTimeoutOverridesRuntimeDefault()
    {
        var factory = new FakeFactory();
        // 默认 request 档很长；单次给 60ms 必须生效。
        var client = new SdkHarnessClient(Launch(requestTimeoutMs: 30_000), factory);
        factory.Script("session/resume", _ => Hang());

        await Assert.ThrowsAsync<SdkRequestTimeoutException>(
            () => client.RequestAsync("session/resume", new JsonObject(), timeoutMs: 60));
    }

    /// <summary>响应错误帧原样抛 JsonRpcResponseError（code/data 不丢）。</summary>
    [Fact]
    public async Task ResponseErrorPropagatesVerbatim()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("session/resume", _ => Error(7, "scripted failure", new JsonObject { ["hint"] = "x" }));

        var error = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => client.ResumeSessionAsync("s1"));

        Assert.Equal(7, error.Code);
        Assert.Contains("scripted failure", error.Message, StringComparison.Ordinal);
        Assert.Equal("x", (string?)error.Data?["hint"]);
    }

    /// <summary>进程已退出后请求 → SdkTransportClosedException，消息带 exit code 与 stderr 尾。</summary>
    [Fact]
    public async Task RequestAfterExitFailsWithProcessContext()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        client.Start();
        factory.Process!.EmitStderr("boot line");
        factory.Process!.Exit(17);

        var error = await Assert.ThrowsAsync<SdkTransportClosedException>(
            () => client.ResumeSessionAsync("s1"));

        Assert.Contains("exit code: 17", error.Message, StringComparison.Ordinal);
        Assert.Contains("boot line", error.Message, StringComparison.Ordinal);
    }

    /// <summary>spawn 失败：首次请求即 closedError，带 spawn error，不进帧层。</summary>
    [Fact]
    public async Task SpawnFailureFailsFirstRequest()
    {
        var factory = new FakeFactory { SpawnError = new IOException("ENOENT") };
        var client = new SdkHarnessClient(Launch(), factory);

        var error = await Assert.ThrowsAsync<SdkTransportClosedException>(
            () => client.ResumeSessionAsync("s1"));

        Assert.Contains("spawn error: ENOENT", error.Message, StringComparison.Ordinal);
    }

    /// <summary>prompt 逐字校验 messageId；缺字段抛协议错误。</summary>
    [Fact]
    public async Task PromptRequiresDurableMessageId()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("session/prompt", _ => Result(new JsonObject()));

        await Assert.ThrowsAsync<SdkProtocolException>(
            () => client.PromptAsync("s1", []));

        factory.Script("session/prompt", _ => Result(new JsonObject { ["messageId"] = "msg-1" }));
        Assert.Equal("msg-1", await client.PromptAsync("s1", []));
    }

    /// <summary>working-directory 两方法逐字校验 cwd 是字符串。</summary>
    [Fact]
    public async Task WorkingDirectoryRequiresStringCwd()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("session/working-directory/get", _ => Result(new JsonObject { ["cwd"] = 17 }));

        await Assert.ThrowsAsync<SdkProtocolException>(() => client.GetWorkingDirectoryAsync("s1"));

        factory.Script("session/working-directory/get", _ => Result(new JsonObject { ["cwd"] = "/abs" }));
        Assert.Equal("/abs", await client.GetWorkingDirectoryAsync("s1"));
    }

    /// <summary>服务端通知被派发到宿主 sink（通知消费者是真接线）。</summary>
    [Fact]
    public async Task NotificationsReachTheHostSink()
    {
        var factory = new FakeFactory();
        var seen = new List<(string Method, JsonObject Params)>();
        var client = new SdkHarnessClient(
            Launch(),
            factory,
            notificationSink: (method, parameters) => seen.Add((method, parameters)));
        factory.Script("session/resume", p =>
        {
            factory.Process!.EmitNotification("session.status", new JsonObject
            {
                ["sessionId"] = "s1", ["status"] = "running",
            });
            return Result(new JsonObject());
        });

        await client.ResumeSessionAsync("s1");

        var notification = Assert.Single(seen);
        Assert.Equal("session.status", notification.Method);
        Assert.Equal("s1", (string?)notification.Params["sessionId"]);
    }

    /// <summary>close 先发 shutdown，再走 dispose 阶梯（stdin EOF 后进程退出即收）。</summary>
    [Fact]
    public async Task CloseSendsShutdownThenDrivesDisposeLadder()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("shutdown", _ => Result(new JsonObject()));
        client.Start();
        var process = factory.Process!;
        // 合作型：stdin EOF 后自行退出。
        process.DiesOnEof = true;

        await client.CloseAsync();

        Assert.Contains("shutdown", process.Requests.Select(r => (string?)r["method"]));
        Assert.True(process.StdinEnded);
        Assert.True(process.Exited);
        Assert.True(client.IsClosed);
    }

    /// <summary>shutdown 失败只记诊断，不阻挡 dispose 阶梯收口。</summary>
    [Fact]
    public async Task CloseToleratesFailedShutdown()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("shutdown", _ => Hang()); // shutdown 超时
        client.Start();
        var process = factory.Process!;
        process.DiesOnEof = true;

        await client.CloseAsync();

        Assert.True(process.StdinEnded);
        Assert.True(process.Exited);
        Assert.True(client.IsClosed);
    }

    /// <summary>close 幂等；close 之后 Start 拒绝复用。</summary>
    [Fact]
    public async Task CloseIsIdempotentAndTerminal()
    {
        var factory = new FakeFactory();
        var client = new SdkHarnessClient(Launch(), factory);
        factory.Script("shutdown", _ => Result(new JsonObject()));
        client.Start();

        await client.CloseAsync();
        await client.CloseAsync();

        Assert.Equal(1, factory.SpawnCount);
        Assert.Equal(1, factory.Process!.ShutdownCalls);
        Assert.Throws<SdkTransportClosedException>(() => client.Start());
    }

    private static JsonNode Result(JsonNode result) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["result"] = result?.DeepClone(),
    };

    private static JsonNode Error(int code, string message, JsonNode? data)
    {
        var error = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        };
        if (data is not null) error["data"] = data;
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["error"] = error,
        };
    }

    private static JsonNode MalformedInfo(string shape) => shape switch
    {
        "missing-info" => Result(new JsonObject()),
        "info-not-object" => Result(new JsonObject { ["serverInfo"] = 42 }),
        "name-not-string" => Result(new JsonObject
        {
            ["serverInfo"] = new JsonObject { ["name"] = 7, ["version"] = "v" },
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static JsonNode Hang() => new JsonObject { ["$hang"] = true };

    /// <summary>脚本工厂：spawn 出可脚本化进程，或返回 spawn 失败。</summary>
    private sealed class FakeFactory : ISdkRuntimeProcessFactory
    {
        private readonly Dictionary<string, Func<JsonObject, JsonNode>> _scripts =
            new(StringComparer.Ordinal);

        public int SpawnCount { get; private set; }
        public Exception? SpawnError { get; init; }
        public FakeRuntimeProcess? Process { get; private set; }

        public void Script(string method, Func<JsonObject, JsonNode> respond) => _scripts[method] = respond;

        public ISdkRuntimeProcess Spawn(SdkRuntimeLaunch launch)
        {
            SpawnCount++;
            if (SpawnError is not null) return new FailedProcess(SpawnError);
            Process = new FakeRuntimeProcess(_scripts);
            return Process;
        }
    }

    /// <summary>
    /// 脚本化运行时：把 client 写出的请求帧解析成 method/script，按脚本回帧到 stdout 端。
    /// </summary>
    private sealed class FakeRuntimeProcess : ISdkRuntimeProcess
    {
        private readonly ScriptedInput _output = new();
        private readonly RecordingOutput _input;
        private readonly Dictionary<string, Func<JsonObject, JsonNode>> _scripts;
        private readonly object _gate = new();
        private readonly List<Action> _exitObservers = [];
        private readonly TaskCompletionSource _streamsSettled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeRuntimeProcess(Dictionary<string, Func<JsonObject, JsonNode>> scripts)
        {
            _scripts = scripts;
            _input = new RecordingOutput(this);
        }

        public IJsonRpcInput Output => _output;
        public IJsonRpcOutput Input => _input;
        public Exception? SpawnError => null;
        public Task StreamsSettled => _streamsSettled.Task;
        public event Action<string>? StderrLine;
        public int? ExitCode { get; private set; }
        public string? SignalCode { get; private set; }
        public bool HasStdin => true;
        public bool StdinEnded { get; private set; }
        public bool DiesOnEof { get; set; }
        public bool Exited { get; private set; }
        public int ShutdownCalls { get; private set; }
        public List<JsonObject> Requests { get; } = [];
        public int TransportPendingCount { get; private set; }

        public void Script(string method, Func<JsonObject, JsonNode> respond)
        {
            lock (_gate) _scripts[method] = respond;
        }

        public void BeginOutput() { }

        internal void OnRequest(string chunk)
        {
            if (chunk.Length == 0) return;
            var frame = JsonNode.Parse(chunk) as JsonObject
                ?? throw new InvalidOperationException("not a request frame");
            var method = (string?)frame["method"] ?? string.Empty;
            var id = frame["id"]?.DeepClone();
            lock (_gate)
            {
                Requests.Add(frame);
                if (method == "shutdown") ShutdownCalls++;
                TransportPendingCount++;
            }

            if (!_scripts.TryGetValue(method, out var respond))
            {
                // 没脚本就挂起（等价于运行时还没回答）。
                return;
            }
            var answer = respond(frame["params"] as JsonObject ?? new JsonObject());
            if (answer is JsonObject obj && (bool?)obj["$hang"] == true) return;
            if (id is not null && answer is JsonObject reply)
            {
                reply["id"] = id;
                _output.Feed(reply.ToJsonString() + "\n");
                lock (_gate) TransportPendingCount--;
            }
        }

        public void EmitNotification(string method, JsonObject parameters)
        {
            var frame = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters,
            };
            _output.Feed(frame.ToJsonString() + "\n");
        }

        public void EmitStderr(string line) => StderrLine?.Invoke(line);

        public void Exit(int code)
        {
            ExitCode = code;
            MarkExited();
        }

        private void MarkExited()
        {
            if (Exited) return;
            Exited = true;
            lock (_gate)
            {
                foreach (var observer in _exitObservers.ToArray()) observer();
            }
            _streamsSettled.TrySetResult();
        }

        public void EndStdin()
        {
            StdinEnded = true;
            if (DiesOnEof) { ExitCode = 0; MarkExited(); }
        }

        public bool Kill(string signal)
        {
            SignalCode = signal;
            ExitCode = null;
            MarkExited();
            return true;
        }

        public IDisposable ObserveExit(Action onExit)
        {
            lock (_gate) _exitObservers.Add(onExit);
            return new Subscription(() =>
            {
                lock (_gate) _exitObservers.Remove(onExit);
            });
        }

        public IDisposable ObserveError(Action<Exception> onError) => new Subscription(() => { });

        private sealed class ScriptedInput : IJsonRpcInput
        {
            public event Action<ReadOnlyMemory<byte>>? Data;
            public event Action<Exception>? Error;
            public event Action? End;

            public void Feed(string text) => Data?.Invoke(Encoding.UTF8.GetBytes(text));
            public void Fail(Exception error) => Error?.Invoke(error);
            public void Finish() => End?.Invoke();
        }

        private sealed class RecordingOutput(FakeRuntimeProcess owner) : IJsonRpcOutput
        {
            public void Write(string chunk, Action<Exception?>? callback = null)
            {
                owner.OnRequest(chunk);
                callback?.Invoke(null);
            }
        }

        private sealed class Subscription(Action unsubscribe) : IDisposable
        {
            private bool _disposed;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                unsubscribe();
            }
        }
    }

    private sealed class FailedProcess(Exception error) : ISdkRuntimeProcess
    {
        public IJsonRpcInput Output { get; } = new DeadInput();
        public IJsonRpcOutput Input { get; } = new DeadOutput();
        public Exception? SpawnError { get; } = error;
        public Task StreamsSettled => Task.CompletedTask;
        public event Action<string>? StderrLine { add { } remove { } }
        public int? ExitCode => null;
        public string? SignalCode => null;
        public bool HasStdin => false;
        public void BeginOutput() { }
        public void EndStdin() { }
        public bool Kill(string signal) => false;
        public IDisposable ObserveExit(Action onExit) => new DeadSubscription();
        public IDisposable ObserveError(Action<Exception> onError) => new DeadSubscription();

        private sealed class DeadInput : IJsonRpcInput
        {
            public event Action<ReadOnlyMemory<byte>>? Data { add { } remove { } }
            public event Action<Exception>? Error { add { } remove { } }
            public event Action? End { add { } remove { } }
        }

        private sealed class DeadOutput : IJsonRpcOutput
        {
            public void Write(string chunk, Action<Exception?>? callback = null) { }
        }

        private sealed class DeadSubscription : IDisposable
        {
            public void Dispose() { }
        }
    }
}
