namespace Dsh.Sdk.Client.Tests;

using System.Text;
using System.Text.Json.Nodes;
using JsonRpcAbortSignal = global::Dsh.Sdk.Protocol.JsonRpcAbortSignal;
using JsonRpcResponseError = global::Dsh.Sdk.Protocol.JsonRpcResponseError;
using IJsonRpcInput = global::Dsh.Sdk.Protocol.IJsonRpcInput;
using IJsonRpcOutput = global::Dsh.Sdk.Protocol.IJsonRpcOutput;

/// <summary>§1051 高层 API 判据共用的脚本运行时：与 §1050 的假进程同形，另加失败钩子。</summary>
internal sealed class SdkApiFactory : ISdkRuntimeProcessFactory
{
    private readonly Dictionary<string, Func<JsonObject, JsonNode>> _scripts =
        new(StringComparer.Ordinal);

    public int SpawnCount { get; private set; }
    public Exception? SpawnError { get; init; }
    public List<SdkApiProcess> Processes { get; } = [];
    public SdkApiProcess? Process => Processes.Count == 0 ? null : Processes[^1];
    public Action<SdkApiFactory, int>? OnSpawn { get; set; }

    public void Script(string method, Func<JsonObject, JsonNode> respond)
    {
        lock (_scripts) _scripts[method] = respond;
    }

    public ISdkRuntimeProcess Spawn(SdkRuntimeLaunch launch)
    {
        SpawnCount++;
        if (SpawnError is not null) return new SdkApiFailedProcess(SpawnError);
        var process = new SdkApiProcess(_scripts);
        Processes.Add(process);
        try { OnSpawn?.Invoke(this, SpawnCount); }
        catch { /* 钩子失败不当作 spawn 失败 */ }
        return process;
    }
}

internal sealed class SdkApiProcess : ISdkRuntimeProcess
{
    private readonly Dictionary<string, Func<JsonObject, JsonNode>> _scripts;
    private readonly SdkApiInput _output = new();
    private readonly SdkApiOutput _input;
    private readonly object _gate = new();
    private readonly List<Action> _exitObservers = [];
    private readonly List<Action<Exception>> _errorObservers = [];
    private readonly TaskCompletionSource _streamsSettled =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SdkApiProcess(Dictionary<string, Func<JsonObject, JsonNode>> scripts)
    {
        _scripts = scripts;
        _input = new SdkApiOutput(this);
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
    public bool FailOnForceKill { get; set; }
    public bool Exited { get; private set; }
    public List<JsonObject> Requests { get; } = [];

    public void BeginOutput() { }

    internal void OnRequest(string chunk)
    {
        if (chunk.Length == 0) return;
        var frame = JsonNode.Parse(chunk) as JsonObject
            ?? throw new InvalidOperationException("not a request frame");
        var method = (string?)frame["method"] ?? string.Empty;
        var id = frame["id"]?.DeepClone();
        lock (_gate) Requests.Add(frame);
        if (!_scripts.TryGetValue(method, out var respond)) return;
        var answer = respond(frame["params"] as JsonObject ?? new JsonObject());
        if (answer is JsonObject obj && (bool?)obj["$hang"] == true) return;
        if (id is not null && answer is JsonObject reply)
        {
            reply["id"] = id;
            _output.Feed(reply.ToJsonString() + "\n");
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
        if (signal == "SIGKILL" && FailOnForceKill)
        {
            lock (_gate)
            {
                foreach (var observer in _errorObservers.ToArray())
                {
                    observer(new InvalidOperationException("cleanup exploded"));
                }
            }
            return false;
        }
        SignalCode = signal;
        ExitCode = null;
        MarkExited();
        return true;
    }

    public IDisposable ObserveExit(Action onExit)
    {
        lock (_gate) _exitObservers.Add(onExit);
        return new SdkApiSubscription(() =>
        {
            lock (_gate) _exitObservers.Remove(onExit);
        });
    }

    public IDisposable ObserveError(Action<Exception> onError)
    {
        lock (_gate) _errorObservers.Add(onError);
        return new SdkApiSubscription(() =>
        {
            lock (_gate) _errorObservers.Remove(onError);
        });
    }

    private sealed class SdkApiInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data;
        public event Action<Exception>? Error;
        public event Action? End;
        public void Feed(string text) => Data?.Invoke(Encoding.UTF8.GetBytes(text));
        public void Fail(Exception error) => Error?.Invoke(error);
        public void Finish() => End?.Invoke();
    }

    private sealed class SdkApiOutput(SdkApiProcess owner) : IJsonRpcOutput
    {
        public void Write(string chunk, Action<Exception?>? callback = null)
        {
            owner.OnRequest(chunk);
            callback?.Invoke(null);
        }
    }
}

internal sealed class SdkApiFailedProcess(Exception error) : ISdkRuntimeProcess
{
    public IJsonRpcInput Output { get; } = new SdkApiDeadInput();
    public IJsonRpcOutput Input { get; } = new SdkApiDeadOutput();
    public Exception? SpawnError { get; } = error;
    public Task StreamsSettled => Task.CompletedTask;
    public event Action<string>? StderrLine { add { } remove { } }
    public int? ExitCode => null;
    public string? SignalCode => null;
    public bool HasStdin => false;
    public void BeginOutput() { }
    public void EndStdin() { }
    public bool Kill(string signal) => false;
    public IDisposable ObserveExit(Action onExit) => new SdkApiSubscription(() => { });
    public IDisposable ObserveError(Action<Exception> onError) => new SdkApiSubscription(() => { });

    private sealed class SdkApiDeadInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data { add { } remove { } }
        public event Action<Exception>? Error { add { } remove { } }
        public event Action? End { add { } remove { } }
    }

    private sealed class SdkApiDeadOutput : IJsonRpcOutput
    {
        public void Write(string chunk, Action<Exception?>? callback = null) { }
    }
}

internal sealed class SdkApiSubscription(Action unsubscribe) : IDisposable
{
    private bool _disposed;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        unsubscribe();
    }
}
