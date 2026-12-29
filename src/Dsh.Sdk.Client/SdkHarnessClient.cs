namespace Dsh.Sdk.Client;

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>运行时子进程已消失或不可用（已退出、stdio 关闭、spawn 失败）。</summary>
public sealed class SdkTransportClosedException(string message) : Exception(message);

/// <summary>一次请求超过 bound（initialize / request / shutdown 三档）。</summary>
public sealed class SdkRequestTimeoutException(string message) : Exception(message);

/// <summary>运行时回答违反协议（如 initialize 缺 serverInfo、prompt 缺 messageId）。</summary>
public sealed class SdkProtocolException(string message) : Exception(message);

/// <summary>进程级握手参数（上游 <c>InitializeParams</c> 的读侧投影）。</summary>
public sealed record SdkInitializeParams(
    string Cwd,
    string Provider,
    string Model,
    string? ReasoningEffort = null,
    long? MaxTokens = null);

/// <summary>握手读回的运行线路身份；逐字校验 name/version 都是字符串。</summary>
public sealed record SdkServerInfo(string Name, string Version);

/// <summary>
/// 活着的运行时进程：JSON-RPC 两端 + stderr 尾 + dispose 阶梯所需的 IRuntimeChild 面。
/// </summary>
/// <remarks>
/// <b>⚠️ 可注入接缝</b>：生产实现用真 <see cref="System.Diagnostics.Process"/>，判据用
/// 与上游 fake-runtime 同形的脚本化替身。这样运行时编排（spawn → transport → 握手 →
/// 超时 → close 阶梯）走的是真实消费者路径，而不是测假数据。
/// </remarks>
public interface ISdkRuntimeProcess : IRuntimeChild
{
    /// <summary>子进程 stdout → transport 的推模式输入端。</summary>
    IJsonRpcInput Output { get; }

    /// <summary>transport 的输出端 → 子进程 stdin。</summary>
    IJsonRpcOutput Input { get; }

    /// <summary>spawn 阶段的失败；非 null 时没有可用进程。</summary>
    Exception? SpawnError { get; }

    /// <summary>stdio 收尾完成的信号；client 在抛 closedError 前最多等 STREAM_SETTLE_MS。</summary>
    Task StreamsSettled { get; }

    /// <summary>一行 stderr 诊断（原样，保留给 closedError 的 tail）。</summary>
    event Action<string>? StderrLine;

    /// <summary>
    /// transport 挂好监听后启动 stdout 读循环。必须先挂监听再读，避免首帧在订阅前丢失。
    /// </summary>
    void BeginOutput();
}

/// <summary>把一条启动规格变成活的运行时进程（可注入工厂）。</summary>
public interface ISdkRuntimeProcessFactory
{
    ISdkRuntimeProcess Spawn(SdkRuntimeLaunch launch);
}

/// <summary>
/// SDK 运行时客户端：拥有子进程，经 stdio 说 NDJSON-RPC，惰性 start、按档超时，
/// close 走 stdin EOF → SIGTERM → SIGKILL 阶梯到静默。
/// </summary>
/// <remarks>
/// 上游 `packages/sdk/client/src/client.ts` 的编排内核。它把 §1045 落的两个规则孤岛
/// （<see cref="SdkLaunchRules"/> 产出启动规格、<see cref="SdkDisposeLadder"/> 拆卸）
/// 接到真实路径：<see cref="SdkRuntimeLaunch"/> 由调用方用 launch 规则解析后传入，
/// close 真调 dispose 阶梯，帧收发复用协议层 <see cref="JsonRpcLineTransport"/>。
/// <para>无 wire 级 cancel：超时的请求在服务端继续跑，直到运行时被关闭。</para>
/// </remarks>
public sealed class SdkHarnessClient : IAsyncDisposable
{
    private const int StderrTailLimit = 400;
    private const int StreamSettleMs = 100;
    private const long DefaultShutdownTimeoutMs = 1_000;
    private const long DefaultDisposeEofGraceMs = 6_000;
    private const long DefaultDisposeGraceMs = 3_000;

    private readonly SdkRuntimeLaunch _runtime;
    private readonly ISdkRuntimeProcessFactory _factory;
    private readonly SdkDisposePlatform _platform;
    private readonly Action<string, JsonObject>? _notificationSink;
    private readonly List<string> _stderrTail = [];
    private readonly object _subscriptionsGate = new();
    private readonly Dictionary<int, SdkNotificationSubscription> _subscriptions = [];
    private readonly object _parentsGate = new();
    private readonly Dictionary<string, string> _sessionParents = new(StringComparer.Ordinal);
    private int _subscriptionSerial;

    private ISdkRuntimeProcess? _process;
    private JsonRpcLineTransport? _transport;
    private IDisposable? _exitSubscription;
    private Task? _closeTask;

    public SdkHarnessClient(
        SdkRuntimeLaunch runtime,
        ISdkRuntimeProcessFactory? factory = null,
        SdkDisposePlatform? platform = null,
        Action<string, JsonObject>? notificationSink = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        _factory = factory ?? new SystemSdkRuntimeProcessFactory();
        _platform = platform ?? (OperatingSystem.IsWindows()
            ? SdkDisposePlatform.Windows
            : SdkDisposePlatform.Posix);
        _notificationSink = notificationSink;
    }

    /// <summary>当前正在 owning 的子进程；start 之前为 null。</summary>
    public ISdkRuntimeProcess? Process => _process;

    /// <summary>已观察到 close（终态，不可复用）。</summary>
    public bool IsClosed => _closeTask is not null;

    /// <summary>
    /// 帧层当前在途请求数（上游用 <c>transport.pending.size</c> 直接读私有表）。
    /// 诊断用：超时放弃后必须为 0，证明没为永不到来的应答留状态。
    /// </summary>
    public int PendingRequestCount => _transport?.PendingRequestCount ?? 0;

    /// <summary>当前活着（未退订）的通知订阅数；诊断用，判据钉 run 收口不泄漏订阅。</summary>
    public int ActiveSubscriptionCount
    {
        get { lock (_subscriptionsGate) return _subscriptions.Count; }
    }

    /// <summary>
    /// spawn 子进程并开始读帧。幂等；close 之后拒绝复用。
    /// </summary>
    public void Start()
    {
        if (_closeTask is not null) throw new SdkTransportClosedException(ClosedReason("client is closed"));
        if (_process is not null) return;

        var process = _factory.Spawn(_runtime);
        _process = process;
        _exitSubscription = process.ObserveExit(() =>
            FailSubscriptions(ClosedError("DeepSeek Harness runtime exited")));
        process.StderrLine += OnStderrLine;

        if (process.SpawnError is null)
        {
            var transport = new JsonRpcLineTransport(process.Output, process.Input);
            transport.OnNotification(DispatchNotification);
            transport.Start();
            _transport = transport;
            // 先挂监听再开读：短命进程的首帧不能丢。
            process.BeginOutput();
        }
        else
        {
            // spawn 失败不会有 exit/input end：此刻就让订阅进入终态，不留永久等待者。
            FailSubscriptions(ClosedError("DeepSeek Harness runtime failed to start"));
        }
    }

    /// <summary>
    /// 订阅服务端通知。close 或运行时死亡后创建的订阅直接是终态（不挂等待）。
    /// </summary>
    public SdkNotificationSubscription Subscribe(SdkNotificationFilter? filter = null)
    {
        var id = -1;
        var subscription = new SdkNotificationSubscription(filter, () =>
        {
            lock (_subscriptionsGate) _subscriptions.Remove(id);
        });
        lock (_subscriptionsGate)
        {
            id = _subscriptionSerial++;
            if (_closeTask is not null || _process?.SpawnError is not null || _process?.ExitCode is not null)
            {
                subscription.Fail(ClosedError("DeepSeek Harness runtime closed"));
                return subscription;
            }
            _subscriptions.Add(id, subscription);
        }
        return subscription;
    }

    /// <summary>
    /// 只收 root 会话及其通过 <c>subagent.started</c> 血缘发现的 descendants 的通知。
    /// 运行时会向上下文里的所有会话发通知，范围由客户端这一侧裁。
    /// </summary>
    public SdkNotificationSubscription SubscribeSessionTree(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return Subscribe(notification =>
        {
            var parameters = notification.Parameters;
            if (notification.Method is "subagent.started" or "subagent.finished")
            {
                if (parameters["parentSessionId"] is JsonValue parent
                    && parent.TryGetValue<string>(out var parentId)
                    && IsDescendantOf(parentId, sessionId))
                {
                    return true;
                }
                return parameters["childSessionId"] is JsonValue child
                    && child.TryGetValue<string>(out var childId)
                    && childId == sessionId;
            }
            return parameters["sessionId"] is JsonValue value
                && value.TryGetValue<string>(out var relatedId)
                && IsDescendantOf(relatedId, sessionId);
        });
    }

    /// <summary>进程级握手；逐字校验 serverInfo.name/version，畸形抛 <see cref="SdkProtocolException"/>。</summary>
    public async Task<SdkServerInfo> InitializeAsync(SdkInitializeParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var wire = new JsonObject
        {
            ["cwd"] = parameters.Cwd,
            ["provider"] = parameters.Provider,
            ["model"] = parameters.Model,
        };
        if (parameters.ReasoningEffort is not null) wire["reasoningEffort"] = parameters.ReasoningEffort;
        if (parameters.MaxTokens is not null) wire["maxTokens"] = parameters.MaxTokens;

        var result = await RequestAsync("initialize", wire, _runtime.InitializeTimeoutMs).ConfigureAwait(false);
        if (result is not JsonObject envelope
            || envelope["serverInfo"] is not JsonObject info
            || info["name"] is not JsonValue name || !name.TryGetValue<string>(out var nameText)
            || info["version"] is not JsonValue version || !version.TryGetValue<string>(out var versionText))
        {
            throw new SdkProtocolException(
                "initialize returned no server identity: " + WireText(result));
        }
        return new SdkServerInfo(nameText, versionText);
    }

    /// <summary>入队一条 prompt，逐字校验 messageId。</summary>
    public async Task<string> PromptAsync(string sessionId, JsonArray contentBlocks)
    {
        ArgumentNullException.ThrowIfNull(contentBlocks);
        var wire = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["contentBlocks"] = contentBlocks,
        };
        var result = await RequestAsync("session/prompt", wire).ConfigureAwait(false);
        if (result is not JsonObject envelope
            || envelope["messageId"] is not JsonValue id || !id.TryGetValue<string>(out var messageId))
        {
            throw new SdkProtocolException("session/prompt returned no message id: " + WireText(result));
        }
        return messageId;
    }

    /// <summary>恢复持久化会话（不发 prompt）；失败原样上抛，不建会话。</summary>
    public Task ResumeSessionAsync(string sessionId) =>
        RequestAsync("session/resume", new JsonObject { ["sessionId"] = sessionId });

    /// <summary>读会话有效工作目录；逐字校验 cwd 是字符串。</summary>
    public async Task<string> GetWorkingDirectoryAsync(string sessionId)
    {
        var result = await RequestAsync(
            "session/working-directory/get", new JsonObject { ["sessionId"] = sessionId }).ConfigureAwait(false);
        return RequireCwd("session/working-directory/get", result);
    }

    /// <summary>改会话有效工作目录；逐字校验回读的 cwd 是字符串。</summary>
    public async Task<string> SetWorkingDirectoryAsync(string sessionId, string path)
    {
        var result = await RequestAsync(
            "session/working-directory/set",
            new JsonObject { ["sessionId"] = sessionId, ["path"] = path }).ConfigureAwait(false);
        return RequireCwd("session/working-directory/set", result);
    }

    /// <summary>
    /// 发一个 JSON-RPC 请求并等结果。<paramref name="timeoutMs"/> 覆盖单次请求档，
    /// 缺省用启动规格里的 request 档（null 表示无限等待）。
    /// </summary>
    /// <remarks>
    /// 超时经 <see cref="JsonRpcAbortSignal"/> 放弃在途条目：transport 会删掉 pending，
    /// 服务端工作仍跑到关闭。错误三态：响应错误 / 超时原样抛，transport 层失败补进程上下文。
    /// </remarks>
    public async Task<JsonNode?> RequestAsync(string method, JsonObject? parameters = null, long? timeoutMs = null)
    {
        Start();
        var process = _process!;
        if (process.SpawnError is not null || process.ExitCode is not null)
        {
            await SettleStreamsAsync(process).ConfigureAwait(false);
            throw ClosedError("DeepSeek Harness runtime is not running");
        }

        var transport = _transport!;
        var timeout = timeoutMs ?? _runtime.RequestTimeoutMs;
        try
        {
            if (timeout is null) return await transport.RequestAsync(method, parameters).ConfigureAwait(false);

            var abandon = new JsonRpcAbortSignal();
            using var timer = new Timer(
                _ => abandon.Abort(new SdkRequestTimeoutException(
                    TimeoutMessage(method, timeout.Value))),
                null,
                timeout.Value,
                Timeout.Infinite);
            return await transport.RequestAsync(method, parameters, abandon).ConfigureAwait(false);
        }
        catch (JsonRpcResponseError)
        {
            throw;
        }
        catch (SdkRequestTimeoutException)
        {
            throw;
        }
        catch (Exception error)
        {
            await SettleStreamsAsync(process).ConfigureAwait(false);
            throw ClosedError(ErrorMessage(error));
        }
    }

    /// <summary>
    /// 幂等关闭：best-effort 的 protocol shutdown（有界），随后走 stdin EOF → SIGTERM →
    /// SIGKILL 阶梯直到确实退出。shutdown 失败只记诊断，不阻挡拆卸。
    /// </summary>
    public Task CloseAsync() => _closeTask ??= PerformCloseAsync();

    /// <summary><see cref="CloseAsync"/> 的 await using 支持。</summary>
    public ValueTask DisposeAsync() => new(CloseAsync());

    private async Task PerformCloseAsync()
    {
        var process = _process;
        if (process is null) return;

        try
        {
            await RequestAsync("shutdown", null, _runtime.ShutdownTimeoutMs ?? DefaultShutdownTimeoutMs)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            RecordStderr([$"shutdown request failed: {ErrorMessage(error)}"]);
        }

        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            process,
            new SdkDisposeGraces(
                (int)(_runtime.DisposeEofGraceMs ?? DefaultDisposeEofGraceMs),
                (int)(_runtime.DisposeGraceMs ?? DefaultDisposeGraceMs)),
            _platform).ConfigureAwait(false);

        _exitSubscription?.Dispose();
        _transport?.Close();
        FailSubscriptions(ClosedError("DeepSeek Harness runtime closed"));
    }

    private void DispatchNotification(string method, JsonObject parameters)
    {
        RecordSessionRelationship(method, parameters);
        _notificationSink?.Invoke(method, parameters);

        SdkHarnessNotification? notification = null;
        SdkNotificationSubscription[] listeners;
        lock (_subscriptionsGate) listeners = [.. _subscriptions.Values];
        foreach (var listener in listeners)
        {
            notification ??= new SdkHarnessNotification(method, parameters);
            listener.Push(notification);
        }
    }

    private void RecordSessionRelationship(string method, JsonObject parameters)
    {
        if (method != "subagent.started") return;
        if (parameters["parentSessionId"] is not JsonValue parent
            || !parent.TryGetValue<string>(out var parentId)
            || parentId.Length == 0
            || parameters["childSessionId"] is not JsonValue child
            || !child.TryGetValue<string>(out var childId)
            || childId.Length == 0
            || parentId == childId)
        {
            return;
        }
        lock (_parentsGate) _sessionParents[childId] = parentId;
    }

    private bool IsDescendantOf(string sessionId, string rootSessionId)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = sessionId;
        while (visited.Add(current))
        {
            if (current == rootSessionId) return true;
            string? parent;
            lock (_parentsGate) _sessionParents.TryGetValue(current, out parent);
            if (parent is null) return false;
            current = parent;
        }
        return false;
    }

    private void FailSubscriptions(Exception error)
    {
        SdkNotificationSubscription[] listeners;
        lock (_subscriptionsGate) listeners = [.. _subscriptions.Values];
        foreach (var listener in listeners) listener.Fail(error);
    }

    private static string RequireCwd(string method, JsonNode? result)
    {
        if (result is JsonObject envelope
            && envelope["cwd"] is JsonValue value
            && value.TryGetValue<string>(out var cwd))
        {
            return cwd;
        }
        throw new SdkProtocolException($"{method} returned no working directory: {WireText(result)}");
    }

    private async Task SettleStreamsAsync(ISdkRuntimeProcess process)
    {
        await Task.WhenAny(process.StreamsSettled, Task.Delay(StreamSettleMs)).ConfigureAwait(false);
    }

    private string TimeoutMessage(string method, long timeout) =>
        $"{method} timed out after {timeout}ms waiting for {_runtime.Description}{StderrSuffix()}";

    private Exception ClosedError(string reason)
    {
        var parts = new List<string> { $"{_runtime.Description}: {reason}" };
        if (_process?.SpawnError is not null) parts.Add($"spawn error: {_process.SpawnError.Message}");
        if (_process?.ExitCode is not null) parts.Add($"exit code: {_process.ExitCode.Value}");
        if (_stderrTail.Count > 0) parts.Add("stderr tail:\n" + string.Join('\n', _stderrTail));
        return new SdkTransportClosedException(string.Join('\n', parts));
    }

    private string ClosedReason(string reason)
    {
        var parts = new List<string> { $"{_runtime.Description}: {reason}" };
        if (_stderrTail.Count > 0) parts.Add("stderr tail:\n" + string.Join('\n', _stderrTail));
        return string.Join('\n', parts);
    }

    private string StderrSuffix() =>
        _stderrTail.Count == 0 ? string.Empty : "; stderr tail:\n" + string.Join('\n', _stderrTail);

    private void OnStderrLine(string line) => RecordStderr([line]);

    private void RecordStderr(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            _stderrTail.Add(line);
        }
        if (_stderrTail.Count > StderrTailLimit)
        {
            _stderrTail.RemoveRange(0, _stderrTail.Count - StderrTailLimit);
        }
    }

    private static string WireText(JsonNode? node) =>
        node is null ? "null" : node.ToJsonString();

    private static string ErrorMessage(Exception error) => error.Message;
}

/// <summary>把启动规格接成真 <see cref="Process"/> 的默认工厂。</summary>
/// <remarks>
/// POSIX 上 <see cref="SdkProcessKiller"/> 经 libc <c>kill(2)</c> 发上游的具体信号；
/// Windows 两个信号名都映射到 <see cref="Process.Kill(bool)"/>
/// （与 Node 的 <c>TerminateProcess</c> 语义一致），且拆卸阶梯本来就跳过 SIGTERM。
/// </remarks>
public sealed class SystemSdkRuntimeProcessFactory : ISdkRuntimeProcessFactory
{
    private readonly ISdkPosixSignalSender _signalSender;

    public SystemSdkRuntimeProcessFactory(ISdkPosixSignalSender? signalSender = null)
    {
        _signalSender = signalSender ?? new LibcSdkPosixSignalSender();
    }

    public ISdkRuntimeProcess Spawn(SdkRuntimeLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        Process process;
        try
        {
            var start = new ProcessStartInfo(launch.Command)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in launch.Args) start.ArgumentList.Add(arg);
            if (launch.WorkingDirectory is not null) start.WorkingDirectory = launch.WorkingDirectory;
            // ⚠️ ProcessStartInfo.Environment 默认继承父进程环境；不先清空，launch 里
            // 「脱敏后删掉」的变量仍会从父进程漏进孩子（上游 Node spawn(env) 是替换语义）。
            start.Environment.Clear();
            foreach (var pair in launch.Environment())
            {
                if (pair.Value is null) start.Environment.Remove(pair.Key);
                else start.Environment[pair.Key] = pair.Value;
            }
            process = new Process { StartInfo = start, EnableRaisingEvents = true };
            if (!process.Start())
            {
                throw new InvalidOperationException("runtime process did not start");
            }
        }
        catch (Exception error)
        {
            return new FailedSdkRuntimeProcess(error);
        }

        return new SystemSdkRuntimeProcess(process, _signalSender);
    }

    private sealed class FailedSdkRuntimeProcess(Exception error) : ISdkRuntimeProcess
    {
        public IJsonRpcInput Output { get; } = new SilentJsonRpcInput();
        public IJsonRpcOutput Input { get; } = new SilentJsonRpcOutput();
        public Exception? SpawnError { get; } = error;
        public Task StreamsSettled => Task.CompletedTask;
        public event Action<string>? StderrLine { add { } remove { } }
        public int? ExitCode => null;
        public string? SignalCode => null;
        public bool HasStdin => false;
        public void BeginOutput() { }
        public void EndStdin() { }
        public bool Kill(string signal) => false;
        public IDisposable ObserveExit(Action onExit) => new NoopSubscription();
        public IDisposable ObserveError(Action<Exception> onError) => new NoopSubscription();
    }

    private sealed class SystemSdkRuntimeProcess : ISdkRuntimeProcess
    {
        private readonly Process _process;
        private readonly StreamJsonRpcInput _output;
        private readonly object _gate = new();
        private readonly List<Action> _exitObservers = [];
        private readonly List<Action<Exception>> _errorObservers = [];
        private readonly TaskCompletionSource _streamsSettled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _stderrDone;
        private bool _exited;
        private int? _exitCode;
        private readonly SdkProcessKiller _killer;

        public SystemSdkRuntimeProcess(Process process, ISdkPosixSignalSender signalSender)
        {
            _process = process;
            _killer = new SdkProcessKiller(
                process.Id,
                signalSender,
                () => process.Kill(entireProcessTree: true));
            _output = new StreamJsonRpcInput(process.StandardOutput.BaseStream);
            Output = _output;
            Input = new StreamJsonRpcOutput(process.StandardInput.BaseStream);
            process.Exited += (_, _) =>
            {
                _exitCode = process.ExitCode;
                lock (_gate)
                {
                    _exited = true;
                    if (_stderrDone) _streamsSettled.TrySetResult();
                    foreach (var observer in _exitObservers.ToArray()) observer();
                }
            };
            _ = ReadStderrAsync();
        }

        public IJsonRpcInput Output { get; }
        public IJsonRpcOutput Input { get; }
        public Exception? SpawnError => null;
        public Task StreamsSettled => _streamsSettled.Task;
        public event Action<string>? StderrLine;
        public int? ExitCode => _exitCode;
        public string? SignalCode => null;
        public bool HasStdin => true;

        public void BeginOutput() => _output.Start();

        private async Task ReadStderrAsync()
        {
            var buffer = new byte[16 * 1024];
            var pending = string.Empty;
            try
            {
                using var stderr = _process.StandardError.BaseStream;
                int count;
                while ((count = await stderr.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    pending += Encoding.UTF8.GetString(buffer, 0, count);
                    var newline = pending.IndexOf('\n');
                    while (newline >= 0)
                    {
                        StderrLine?.Invoke(pending[..newline]);
                        pending = pending[(newline + 1)..];
                        newline = pending.IndexOf('\n');
                    }
                }
                if (pending.Length > 0) StderrLine?.Invoke(pending);
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    foreach (var observer in _errorObservers.ToArray()) observer(error);
                }
            }
            finally
            {
                lock (_gate)
                {
                    _stderrDone = true;
                    if (_exited) _streamsSettled.TrySetResult();
                }
            }
        }

        public void EndStdin()
        {
            try { _process.StandardInput.Close(); }
            catch (Exception) { /* EOF 竞态：写入端已随进程死亡 */ }
        }

        public bool Kill(string signal) => _killer.Kill(signal);

        public IDisposable ObserveExit(Action onExit)
        {
            lock (_gate) _exitObservers.Add(onExit);
            return new ActionSubscription(() =>
            {
                lock (_gate) _exitObservers.Remove(onExit);
            });
        }

        public IDisposable ObserveError(Action<Exception> onError)
        {
            lock (_gate) _errorObservers.Add(onError);
            return new ActionSubscription(() =>
            {
                lock (_gate) _errorObservers.Remove(onError);
            });
        }
    }

    private sealed class StreamJsonRpcInput(Stream stream) : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data;
        public event Action<Exception>? Error;
        public event Action? End;

        public void Start() => _ = ReadLoopAsync();

        private async Task ReadLoopAsync()
        {
            var buffer = new byte[64 * 1024];
            try
            {
                while (true)
                {
                    var count = await stream.ReadAsync(buffer).ConfigureAwait(false);
                    if (count == 0) break;
                    Data?.Invoke(buffer.AsMemory(0, count));
                }
                End?.Invoke();
            }
            catch (Exception error)
            {
                Error?.Invoke(error);
            }
        }
    }

    private sealed class StreamJsonRpcOutput(Stream stream) : IJsonRpcOutput
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        public void Write(string chunk, Action<Exception?>? callback = null)
        {
            try
            {
                var bytes = StrictUtf8.GetBytes(chunk);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
                callback?.Invoke(null);
            }
            catch (Exception error)
            {
                callback?.Invoke(error);
                if (callback is null) throw;
            }
        }
    }

    private sealed class SilentJsonRpcInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data { add { } remove { } }
        public event Action<Exception>? Error { add { } remove { } }
        public event Action? End { add { } remove { } }
    }

    private sealed class SilentJsonRpcOutput : IJsonRpcOutput
    {
        public void Write(string chunk, Action<Exception?>? callback = null) { }
    }

    private sealed class NoopSubscription : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class ActionSubscription(Action unsubscribe) : IDisposable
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
