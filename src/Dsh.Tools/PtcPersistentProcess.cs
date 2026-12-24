using Dsh.Ptc.Runtime;

namespace Dsh.Tools;

/// <summary>持久 REPL 子进程的环境、可写原生流与目录切换接缝（上游 <c>PersistentProcess</c>）。</summary>
public sealed record PtcPersistentProcessState
{
    public required Dictionary<string, string?> Env { get; set; }

    public required PtcProgramStream Stdout { get; init; }

    public required PtcProgramStream Stderr { get; init; }

    public required Action<string> Chdir { get; init; }
}

/// <summary>
/// 传给持久 REPL 求值接缝的一次求值上下文（上游 <c>repl.eval</c> 可见的 <c>repl.context</c>
/// 加上求值局部状态）。<see cref="Globals"/> 跨求值保留，模拟同一 REPL 上下文的持久全局变量。
/// </summary>
public sealed class PtcPersistentEvaluationContext
{
    internal PtcPersistentEvaluationContext(
        long id,
        int maxOutputBytes,
        string cwd,
        string code,
        string source,
        IDictionary<string, object?> globals,
        PtcProgramConsole console,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> namespaces,
        PtcProgramStream stdout,
        PtcProgramStream stderr,
        PtcProgramStream replOutput,
        PtcPersistentProcessState process)
    {
        Id = id;
        MaxOutputBytes = maxOutputBytes;
        Cwd = cwd;
        Code = code;
        Source = source;
        Globals = globals;
        Console = console;
        Namespaces = namespaces;
        Stdout = stdout;
        Stderr = stderr;
        ReplOutput = replOutput;
        Process = process;
    }

    public long Id { get; }

    public int MaxOutputBytes { get; }

    public string Cwd { get; }

    /// <summary>宿主发来的原始程序文本（上游 <c>data.code</c>）。</summary>
    public string Code { get; }

    /// <summary>交给 REPL 求值的文本（前导 <c>{</c> 补 <c>;</c>，末尾补换行，与上游一致）。</summary>
    public string Source { get; }

    public IDictionary<string, object?> Globals { get; }

    public PtcProgramConsole Console { get; }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> Namespaces { get; }

    public PtcProgramStream Stdout { get; }

    public PtcProgramStream Stderr { get; }

    /// <summary>REPL 自身的错误输出槽（上游 <c>output</c> Writable）：写入非空文本以 <c>exception</c> 收口当前活跃求值。</summary>
    public PtcProgramStream ReplOutput { get; }

    public PtcPersistentProcessState Process { get; }
}

/// <summary>持久 REPL 求值接缝（上游 Node <c>repl.eval</c>）。</summary>
/// <remarks>
/// <b>形状差：不内嵌 Node REPL 与 TypeScript 剥离器。</b> 上游 <c>runPersistentMain</c> 用
/// <c>node:repl</c> 在 <c>useGlobal: false</c> 的上下文里逐段求值；本仓把「上下文全局表 +
/// console／process／绑定命名空间注入 + 输出归属 + 协议信封」全部落在 <see cref="PtcPersistentProcess"/>，
/// 具体求值体由本接缝注入。
/// </remarks>
public interface IPtcPersistentReplEvaluator
{
    Task<PtcJsonValue?> EvaluateAsync(PtcPersistentEvaluationContext context, CancellationToken cancellationToken);
}

/// <summary>
/// 持久 REPL 子进程服务（上游 <c>ptc-runtime-node/src/persistent-process.ts</c> 的
/// <c>runPersistentMain</c> 与 <c>persistent-process-entry.ts</c> 的服务主体）。
/// </summary>
/// <remarks>
/// <para>
/// <b>先清环境，发一次 <c>ready</c>，再循环服务顺序 <c>run</c> 求值直到通道关闭。</b> 每次求值建立
/// <see cref="PtcLogBuffer"/> 与信封 <c>{ id, payload }</c> 发送器；console 与两路原生流只往
/// 求值活跃期写入，REPL 错误槽与绑定调用同样以 <see cref="AsyncLocal{T}"/> 归属发起它的那次求值，
/// 过期异步回调的迟到输出被忽略、绑定调用抛「evaluation has ended」，不影响后续求值。
/// </para>
/// <para>
/// <b>停机与预算收口：</b> 求值结束先置 <c>active = false</c>，再以
/// <c>PTC evaluation ended before the binding completed</c> 拒绝全部未完成绑定调用；同一归属者并发
/// 收到第二个 <c>run</c> 帧直接关闭通道结束服务；终帧超出通道写预算时发送失败关闭通道并结束服务。
/// </para>
/// <para>
/// <b>形状差：</b> Node <c>AsyncLocalStorage</c> 换 <see cref="AsyncLocal{T}"/>；Node <c>repl</c>
/// 的 <c>input/output/PassThrough</c> 换求值器接缝与 <see cref="PtcProgramStream"/>；流捕获在服务结束时
/// 恢复原写槽（上游 <c>repl.close()</c> 释放资源）。
/// </para>
/// </remarks>
public static class PtcPersistentProcess
{
    private const string BindingCallEndedMessage = "PTC evaluation ended before the binding completed";
    private const string EvaluationEndedMessage = "PTC evaluation has ended; call this function from a new run_code evaluation";

    public static Task RunPersistentMainAsync(
        IJsonChannelTransport transport,
        double maxMessageBytes,
        PtcPersistentProcessState processState,
        IPtcPersistentReplEvaluator evaluator,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(processState);
        ArgumentNullException.ThrowIfNull(evaluator);

        if (!double.IsFinite(maxMessageBytes) || maxMessageBytes <= 0 ||
            maxMessageBytes > uint.MaxValue || maxMessageBytes != Math.Floor(maxMessageBytes))
        {
            throw new ArgumentException("invalid control message limit", nameof(maxMessageBytes));
        }

        return new Session(transport, (int)maxMessageBytes, processState, evaluator, cancellationToken).RunAsync();
    }

    private sealed class EvalState(long id, PtcLogBuffer logs, int maxOutputBytes)
    {
        private int _finished;

        public long Id { get; } = id;

        public PtcLogBuffer Logs { get; } = logs;

        public int MaxOutputBytes { get; } = maxOutputBytes;

        public bool Active => Volatile.Read(ref _finished) == 0;

        public bool TryFinish() => Interlocked.CompareExchange(ref _finished, 1, 0) == 0;
    }

    private sealed class ChannelPort(Action<PtcJsonValue> post) : IPtcProgramPort
    {
        public event Action<PtcJsonValue>? Message;

        public void PostMessage(PtcJsonValue message) => post(message);

        public void Emit(PtcJsonValue message) => Message?.Invoke(message);
    }

    private sealed class Session
    {
        private readonly IJsonChannelTransport _transport;
        private readonly int _maxMessageBytes;
        private readonly PtcPersistentProcessState _state;
        private readonly IPtcPersistentReplEvaluator _evaluator;
        private readonly CancellationToken _cancellationToken;
        private readonly AsyncLocal<EvalState?> _ambient = new();
        private readonly Dictionary<string, object?> _globals = new(StringComparer.Ordinal);
        private readonly Dictionary<long, PtcPendingCall> _pending = new();
        private readonly Dictionary<string, PtcBindingErrorDescriptor> _errorClasses = new(StringComparer.Ordinal);
        private readonly PtcCallIdCounter _nextId = new();
        private readonly PtcProgramConsole _console;
        private readonly PtcProgramStream _replOutput;
        private readonly ChannelPort _port;
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<IDisposable> _patches = [];
        private JsonChannel? _channel;
        private EvalState? _current;

        public Session(
            IJsonChannelTransport transport,
            int maxMessageBytes,
            PtcPersistentProcessState state,
            IPtcPersistentReplEvaluator evaluator,
            CancellationToken cancellationToken)
        {
            _transport = transport;
            _maxMessageBytes = maxMessageBytes;
            _state = state;
            _evaluator = evaluator;
            _cancellationToken = cancellationToken;
            _console = new PtcProgramConsole(LogSink);
            _replOutput = new PtcProgramStream((text, callback) =>
            {
                ReplOutputSink(text);
                callback?.Invoke();
                return true;
            });
            _port = new ChannelPort(PostFromProgram);
        }

        public async Task RunAsync()
        {
            // clearProgramEnvironment：原环境字典只留启动变量，程序可见 env 换成新空表。
            foreach (var key in _state.Env.Keys
                         .Where(key => !PtcChildProcess.StartupEnvironmentNames.Contains(key.ToUpperInvariant(), StringComparer.Ordinal))
                         .ToArray())
            {
                _state.Env.Remove(key);
            }

            _state.Env = new Dictionary<string, string?>(StringComparer.Ordinal);

            _globals["console"] = _console;
            _globals["process"] = _state;
            // REPL 交互结果占位符 _ 与 _error 初始化为 undefined（null），后续赋值属于普通保留全局。
            _globals["_"] = null;
            _globals["_error"] = null;

            PtcProgramBindings.WireReplies(_port, _pending);
            _patches.Add(PtcProgramCapture.CaptureStreamWrites(LogSink, _state.Stdout));
            _patches.Add(PtcProgramCapture.CaptureStreamWrites(LogSink, _state.Stderr));

            var registration = _cancellationToken.CanBeCanceled
                ? _cancellationToken.Register(CloseAndComplete)
                : default;

            try
            {
                _channel = new JsonChannel(
                    _transport,
                    _maxMessageBytes,
                    OnFrame,
                    (_, _) => CloseAndComplete());

                await _channel.SendAsync(new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
                {
                    ["type"] = new PtcJsonString("ready"),
                })).ConfigureAwait(false);
                await _closed.Task.ConfigureAwait(false);
            }
            finally
            {
                registration.Dispose();
                Cleanup();
            }
        }

        private void Cleanup()
        {
            if (_current is { } current) current.TryFinish();
            foreach (var call in _pending.Values.ToArray()) call.Reject(BindingCallEndedMessage);
            _pending.Clear();
            foreach (var patch in _patches) patch.Dispose();
            _patches.Clear();
            _channel?.Close();
        }

        private void CloseAndComplete()
        {
            _channel?.Close();
            _closed.TrySetResult();
        }

        private void OnFrame(PtcJsonValue raw, int bytes)
        {
            if (raw is PtcJsonObject replyObj &&
                replyObj.Entries.TryGetValue("type", out var replyType) &&
                replyType is PtcJsonString { Value: "reply" })
            {
                _port.Emit(raw);
                return;
            }

            if (_current is { Active: true })
            {
                CloseAndComplete();
                return;
            }

            try
            {
                if (raw is not PtcJsonObject runObj ||
                    !runObj.Entries.TryGetValue("id", out var idValue) ||
                    idValue is not PtcJsonNumber { Value: var idNumber } ||
                    !PtcHostControl.IsSafeInteger(idNumber) ||
                    !runObj.Entries.TryGetValue("cwd", out var cwdValue) ||
                    cwdValue is not PtcJsonString cwd ||
                    !runObj.Entries.TryGetValue("data", out var dataValue))
                {
                    CloseAndComplete();
                    return;
                }

                var id = (long)idNumber;
                var boot = PtcProgramEvaluatorAdapter.ParseBoot(dataValue);
                var logs = new PtcLogBuffer(
                    boot.MaxOutputBytes,
                    text => Send(id, Frame(("type", Text("log")), ("text", Text(text)))),
                    () => Send(id, Frame(("type", Text("output-limit")))));
                var evaluation = new EvalState(id, logs, boot.MaxOutputBytes);
                _current = evaluation;
                _ = RunOneAsync(evaluation, cwd.Value, boot);
            }
            catch
            {
                CloseAndComplete();
            }
        }

        private async Task RunOneAsync(EvalState evaluation, string cwd, PtcProgramBoot boot)
        {
            // 本方法后续所有 await 与求值器派生的后台回调都捕获同一个 ExecutionContext（含本次求值的 AsyncLocal）。
            _ambient.Value = evaluation;
            try
            {
                _state.Chdir(cwd);
                foreach (var ns in boot.Namespaces)
                {
                    if (ns.ErrorClass is not { } descriptor)
                    {
                        _errorClasses.Remove(ns.Global);
                        continue;
                    }

                    // 契约未变时复用同一缓存实例（上游构造器引用不变）。
                    if (_errorClasses.TryGetValue(ns.Global, out var previous) && previous == descriptor) continue;
                    _errorClasses[ns.Global] = descriptor;
                }

                var namespaces = PtcProgramBindings.MakeNamespaces(
                    boot.Namespaces, _port, _pending, _errorClasses, _nextId);
                foreach (var ns in boot.Namespaces)
                {
                    _globals[ns.Global] = namespaces[ns.Global];
                    if (ns.ErrorClass is { } descriptor)
                    {
                        _globals[descriptor.Name] = _errorClasses[ns.Global];
                    }
                }

                var code = boot.Code;
                var source = (code.TrimStart().StartsWith('{') ? ";" + code : code) + "\n";
                var context = new PtcPersistentEvaluationContext(
                    evaluation.Id,
                    boot.MaxOutputBytes,
                    cwd,
                    code,
                    source,
                    _globals,
                    _console,
                    namespaces,
                    _state.Stdout,
                    _state.Stderr,
                    _replOutput,
                    _state);

                try
                {
                    var value = await _evaluator.EvaluateAsync(context, _cancellationToken).ConfigureAwait(false);
                    Finish(evaluation, PtcProgramOutput.PrepareCompletion(
                        value, evaluation.Logs.RemainingOutputBytes(), boot.MaxOutputBytes));
                }
                catch (Exception error)
                {
                    Finish(evaluation, PtcProgramOutput.PrepareException(
                        error.Message, evaluation.Logs.RemainingOutputBytes(), boot.MaxOutputBytes));
                }
            }
            catch (Exception error)
            {
                Finish(evaluation, PtcProgramOutput.PrepareException(
                    error.Message, evaluation.Logs.RemainingOutputBytes(), boot.MaxOutputBytes));
            }
        }

        private void Finish(EvalState evaluation, PtcProgramDone fragment)
        {
            if (!evaluation.TryFinish()) return;

            foreach (var call in _pending.Values.ToArray()) call.Reject(BindingCallEndedMessage);
            _pending.Clear();

            var entries = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["type"] = Text("done"),
            };
            if (fragment.Value is { } wire)
            {
                entries["value"] = new PtcJsonArray(wire.ToArray());
            }

            if (fragment.Error is { } error)
            {
                entries["error"] = Frame(
                    ("kind", Text(error.Kind switch
                    {
                        PtcFailureKind.Exception => "exception",
                        PtcFailureKind.InvalidOutput => "invalid-output",
                        _ => "output-limit",
                    })),
                    ("message", Text(error.Message)));
            }

            Send(evaluation.Id, new PtcJsonObject(entries));
        }

        private void PostFromProgram(PtcJsonValue message)
        {
            if (_ambient.Value is not { Active: true } evaluation)
            {
                throw new InvalidOperationException(EvaluationEndedMessage);
            }

            Send(evaluation.Id, message);
        }

        private void LogSink(string text)
        {
            if (_ambient.Value is { Active: true } evaluation)
            {
                evaluation.Logs.Push(text);
            }
        }

        private void ReplOutputSink(string chunk)
        {
            var evaluation = _ambient.Value;
            var message = chunk.Trim();
            if (evaluation is { Active: true } && message.Length > 0)
            {
                Finish(evaluation, PtcProgramOutput.PrepareException(
                    message, evaluation.Logs.RemainingOutputBytes(), evaluation.MaxOutputBytes));
            }
        }

        private void Send(long id, PtcJsonValue payload)
        {
            var envelope = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["id"] = new PtcJsonNumber(id),
                ["payload"] = payload,
            });
            _ = SendEnvelopeAsync(envelope);
        }

        private async Task SendEnvelopeAsync(PtcJsonObject envelope)
        {
            try
            {
                var channel = _channel;
                if (channel is null) return;
                await channel.SendAsync(envelope).ConfigureAwait(false);
            }
            catch
            {
                CloseAndComplete();
            }
        }

        private static PtcJsonString Text(string value) => new(value);

        private static PtcJsonObject Frame(params (string Key, PtcJsonValue Value)[] entries)
        {
            var map = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal);
            foreach (var (key, value) in entries) map[key] = value;
            return new PtcJsonObject(map);
        }
    }
}
