namespace Dsh.Tools;

using System.Globalization;
using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>持久内核真进程装配的静态输入（上游 <c>persistent.ts</c> 的 <c>Kernel</c> 构造闭包）。</summary>
/// <param name="Host">宿主侧启动接缝（可执行解析、沙箱 confine、环境清洗、计时与让路）。</param>
/// <param name="Config">已校验的节点配置与预算。</param>
/// <param name="Spawn">真进程创建接缝；缺省用 <see cref="PtcOsProcess.Start"/>（判据可注入替身）。</param>
public sealed record PtcPersistentKernelHostOptions(
    PtcHostRuntimeOptions Host,
    PtcNodeConfig Config,
    Func<PtcOsProcessOptions, IPtcHostProcess>? Spawn = null);

/// <summary>
/// <see cref="IPtcPersistentKernelFactory"/> 的默认真进程实现：按每次内核创建装配
/// <see cref="PtcPersistentKernelHost"/>（上游 <c>new Kernel(...)</c>）。
/// </summary>
public sealed class PtcPersistentKernelFactory(PtcPersistentKernelHostOptions options) : IPtcPersistentKernelFactory
{
    public IPtcPersistentKernel Create(
        PtcRunSpec spec,
        SandboxExecutionPolicy policy,
        IPtcPolicyProcesses processes)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(processes);
        return new PtcPersistentKernelHost(options, policy, processes);
    }
}

/// <summary>
/// 一个被状态归属者保留的持久 REPL 真子进程（上游 <c>ptc-runtime-node/src/persistent.ts</c>
/// 的 <c>Kernel.start</c>／<c>stop</c>／<c>dispose</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>一个内核只启动一次进程，跨求值保留程序状态。</b> 首次求值经
/// <see cref="PtcHostLaunch.ResolveAsync"/> 解析（<see cref="PtcHostLaunchOptions.Persistent"/>）
/// 并启动真子进程，挂上 <see cref="JsonChannel"/> 与 <see cref="PtcNativeOutput"/>，把控制帧交给
/// §1141 的 <see cref="PtcPersistentKernelControl"/> 状态机；普通完成保留进程与保留变量，
/// 终止、丢弃、输出溢出或无归属者才停机。
/// </para>
/// <para>
/// <b>三态门在启动前裁定。</b> 同一归属者并发运行、清理尚未收口、以及已退出内核的再次求值都由
/// 本类先行拒绝或结算，与 <see cref="PtcPersistentRuntime"/> 的外层归属者门配合。
/// </para>
/// <para>
/// <b>形状差：C# 不内嵌 TypeScript 剥离器与 JS/Python 求值体。</b> 真 Node 执行体由
/// <see cref="PtcRealNodeProvider"/> 提供上游已构建 bundle（求值前在 Node 内调
/// <c>node:module.stripTypeScriptTypes</c>），测试载体仍可注入辅助子进程；控制通道走
/// .NET 命名管道（真 Node）或可继承匿名管道对（辅助子进程）与 4 字节长度前缀帧，原生
/// stdout/stderr 走两条独立管道，与上游逐格同形。
/// </para>
/// </remarks>
public sealed class PtcPersistentKernelHost : IPtcPersistentKernel
{
    private sealed record ExitOutcome(int? ExitCode, string Stderr);

    private readonly PtcPersistentKernelHostOptions _options;
    private readonly PtcHostRuntimeOptions _host;
    private readonly PtcNodeConfig _config;
    private readonly SandboxExecutionPolicy _policy;
    private readonly AbortController _controller = new();
    private readonly Lock _gate = new();
    private Action? _unregister;
    private PtcPersistentKernelControl? _control;
    private JsonChannel? _channel;
    private PtcNativeOutput? _nativeOutput;
    private IPtcHostProcess? _process;
    private Task? _starting;
    private Task<bool>? _stopTask;
    private ExitOutcome? _exitOutcome;
    private bool _started;
    private bool _closed;
    private bool _cleanupPending;
    private bool _running;
    private SandboxEnforcement? _enforcement;
    private IReadOnlyList<RunnerFailureRule> _runnerRules = [];
    private IReadOnlyList<string> _denialSignatures = [];
    private bool _confinedMode;

    public PtcPersistentKernelHost(
        PtcPersistentKernelHostOptions options,
        SandboxExecutionPolicy policy,
        IPtcPolicyProcesses processes)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Host);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(processes);
        _options = options;
        _host = options.Host;
        _config = PtcLaunch.ValidateConfig(options.Config);
        _policy = policy;
        _unregister = processes.Register(policy, () => DisposeAsync());
    }

    public SandboxExecutionPolicy Policy => _policy;

    public bool Closed => _closed;

    /// <summary>拒绝同一归属者的并发运行或清理未收口的运行（上游 <c>assertIdle</c>）。</summary>
    public void AssertIdle()
    {
        if (_running)
        {
            throw new InvalidOperationException("persistent PTC does not accept concurrent runs for one state owner");
        }

        if (_cleanupPending)
        {
            throw new InvalidOperationException(
                "persistent PTC environment cleanup is incomplete; release the owner before running another program");
        }
    }

    public async Task<PtcRunResult> RunAsync(
        PtcRunSpec spec,
        IReadOnlyDictionary<string, PtcBindingNamespace> bindings,
        string code)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(bindings);
        _running = true;
        var sandbox = new PtcRunSandbox(_policy.Mode, false);
        try
        {
            var result = await EvaluateAsync(spec, bindings, code).ConfigureAwait(false);
            if (_confinedMode)
            {
                sandbox = sandbox with { Enforcement = _enforcement };
                if (result.Error?.Kind != PtcFailureKind.SandboxUnavailable &&
                    result.Error?.Message is { Length: > 0 } message &&
                    _denialSignatures.Any(signature =>
                        message.Contains(signature, StringComparison.OrdinalIgnoreCase)))
                {
                    sandbox = sandbox with { Denied = true };
                }
            }

            return result with { Sandbox = sandbox };
        }
        finally
        {
            _running = false;
        }
    }

    public async Task DisposeAsync()
    {
        // 上游 dispose()：每次都走 stop()，由 stop() 的停机槽保证幂等；
        // 清理失败时停机槽清空，允许 release() 重试进程观察后再释放归属者。
        _control?.DisposeActive();
        await StopAsync().ConfigureAwait(false);
    }

    private async Task<PtcRunResult> EvaluateAsync(
        PtcRunSpec spec,
        IReadOnlyDictionary<string, PtcBindingNamespace> bindings,
        string code)
    {
        var maxOutputBytes = checked((int)_config.MaxOutputBytes);
        if (_exitOutcome is { } exited)
        {
            // 上游 evaluate()：进程已死，先停机收口，再把退出诊断作为本次求值结论。
            var ledger = new OutputLedger(maxOutputBytes, PersistentLimitMessage(maxOutputBytes));
            PtcRunFailure failure = spec.Request.Signal?.IsAborted == true
                ? new PtcRunFailure(PtcFailureKind.Abort, "execution canceled; retained variables were cleared")
                : new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"{ExitMessage(exited.ExitCode, exited.Stderr)}; retained variables were cleared");
            try
            {
                await StopAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                return ledger.Failure([], new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"managed process cleanup failed: {PtcHostExecution.MessageOf(error)}"));
            }

            return ledger.Failure([], failure);
        }

        var control = EnsureControl();
        var run = control.BeginAsync(spec, code, ToFunctionBindings(bindings), ErrorClassesOf(bindings));
        if (!_started)
        {
            _started = true;
            _starting = StartAsync(spec.Cwd, control);
        }

        return await run.ConfigureAwait(false);
    }

    private PtcPersistentKernelControl EnsureControl() =>
        _control ??= new PtcPersistentKernelControl(new PtcPersistentKernelControlOptions(
            _config,
            SendAsync,
            _ => StopAsync(),
            _host.AfterExitFrames ?? (static () => Task.Run(static () => { })),
            _host.Delay,
            Warn: _host.Warn));

    private Task SendAsync(PtcJsonValue frame)
    {
        var channel = _channel;
        // 上游 dispatch 用 channel?.send(...)：通道未建立时不发帧；回复帧已由状态机编码成 wire。
        return channel is null
            ? Task.CompletedTask
            : channel.SendAsync(frame);
    }

    private async Task StartAsync(string cwd, PtcPersistentKernelControl control)
    {
        var maxMessageBytes = checked((int)_config.MaxMessageBytes);
        var maxOutputBytes = checked((int)_config.MaxOutputBytes);
        PtcHostLaunchSpec? spec = null;
        try
        {
            spec = await PtcHostLaunch.ResolveAsync(
                new PtcHostLaunchOptions(
                    _host.Launch,
                    _host.IsPackaged,
                    _host.HostExecutable,
                    _host.Fs,
                    _config,
                    cwd,
                    _host.ResolveExecutable,
                    _host.Confine,
                    _host.AmbientEnvironment,
                    Persistent: true),
                _policy,
                _controller.Signal.Token).ConfigureAwait(false);
            if (_closed) return;

            _confinedMode = _policy.Mode != SandboxMode.DangerFullAccess;
            _enforcement = spec.Enforcement;
            _runnerRules = spec.RunnerFailureRules;
            _denialSignatures = spec.DenialSignatures;

            var process = (_options.Spawn ?? (static options => PtcOsProcess.Start(options)))(
                new PtcOsProcessOptions(
                    spec.Argv,
                    spec.Cwd,
                    spec.Environment,
                    UseNamedPipeControl: _host.UseNamedPipeControl));
            _process = process;
            if (process.Control is null || process.Stdout is null || process.Stderr is null)
            {
                throw new InvalidOperationException("subprocess provider did not supply persistent PTC pipes");
            }

            _channel = new JsonChannel(
                process.Control,
                maxMessageBytes,
                (raw, bytes) => control.HandleFrame(PtcHostExecution.DecodeWireFrame(raw), bytes),
                (error, kind) =>
                {
                    if (kind == JsonChannelFailureKind.Protocol)
                    {
                        control.ChannelFailure(error, kind);
                        return;
                    }

                    // 上游 io 失败：让路后若内核未关且尚未记录退出则终止进程，由退出通知结算。
                    YieldThenAsync(() =>
                    {
                        if (!_closed && _exitOutcome is null) process.Terminate();
                    });
                });

            _nativeOutput = new PtcNativeOutput(process, new PtcNativeOutputOptions(
                maxOutputBytes,
                text => control.Admit(text),
                error => control.WorkerFailure(PtcFailureKind.WorkerExit, PtcHostExecution.MessageOf(error)),
                AdmitStderr: text => control.Admit(text, trackStderr: true)));

            _ = ObserveExitAsync(process, control);
        }
        catch (Exception error)
        {
            // 与 PtcHostExecution.FailFromProcessError 同口径：spawn 证据可能由桥接异常携带，
            // 否则带 runner 专属 ENOENT/path/syscall 的拒绝会被误判为普通 worker-exit。
            object spawnError = error is PtcRunnerSpawnException bridge ? bridge.Evidence : error;
            var kind = error is SandboxUnavailableError ||
                       spec?.ConfinementRunner is { Length: > 0 } runner &&
                       SandboxDiagnostics.IsRunnerSpawnFailure(spawnError, runner, cwd)
                ? PtcFailureKind.SandboxUnavailable
                : PtcFailureKind.WorkerExit;
            control.WorkerFailure(kind, PtcHostExecution.MessageOf(error));
        }
    }

    private async Task ObserveExitAsync(IPtcHostProcess process, PtcPersistentKernelControl control)
    {
        try
        {
            await process.Done.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            control.WorkerFailure(PtcFailureKind.WorkerExit, PtcHostExecution.MessageOf(error));
            return;
        }

        _exitOutcome = new ExitOutcome(process.ExitCode, control.Stderr);
        var grace = TimeSpan.FromMilliseconds(_config.GraceMs);
        await Task.WhenAll(
            PtcProcessTermination.DrainOutputAsync(process.Stdout, grace, _host.Delay),
            PtcProcessTermination.DrainOutputAsync(process.Stderr, grace, _host.Delay)).ConfigureAwait(false);
        _exitOutcome = new ExitOutcome(process.ExitCode, control.Stderr);
        await YieldFramesAsync().ConfigureAwait(false);
        if (_closed) return;

        var message = ExitMessage(process.ExitCode, control.Stderr);
        if (_confinedMode && _runnerRules.Count > 0 &&
            SandboxDiagnostics.ClassifyRunnerFailure(process.ExitCode, control.Stderr, _runnerRules) is not null)
        {
            control.WorkerFailure(PtcFailureKind.SandboxUnavailable, message);
        }
        else
        {
            control.Exit(process.ExitCode);
        }
    }

    private Task<bool> StopAsync()
    {
        TaskCompletionSource<bool> slot;
        lock (_gate)
        {
            if (_stopTask is { } cached) return cached;
            _closed = true;
            _cleanupPending = true;
            // 先占停机槽再启动收口：上游 stopped 先赋值，失败后才在 .then 的 rejection 分支清空，
            // 保证同步失败的清槽不会早于占槽，也不会把失败任务永久留在槽里。
            slot = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopTask = slot.Task;
        }

        _controller.Abort("persistent PTC environment stopped");
        _channel?.Close();
        _ = StopCoreAsync().ContinueWith(
            task =>
            {
                if (task.IsFaulted || task.IsCanceled)
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_stopTask, slot.Task)) _stopTask = null;
                    }

                    if (task.IsCanceled) slot.TrySetCanceled();
                    else slot.TrySetException(task.Exception!.InnerExceptions);
                }
                else
                {
                    slot.TrySetResult(task.Result);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return slot.Task;
    }

    private async Task<bool> StopCoreAsync()
    {
        if (_starting is { } starting)
        {
            try
            {
                await starting.ConfigureAwait(false);
            }
            catch
            {
                // 上游 await this.starting?.catch(() => {})。
            }
        }

        var process = _process;
        var drained = true;
        if (process is not null)
        {
            drained = await PtcProcessTermination.TerminateProcessAsync(
                process,
                TimeSpan.FromMilliseconds(_config.GraceMs),
                _host.Delay).ConfigureAwait(false);
            _nativeOutput?.Dispose();
            _nativeOutput = null;
            _process = null;
        }

        _cleanupPending = false;
        var unregister = _unregister;
        _unregister = null;
        unregister?.Invoke();
        // 上游 stop() 的排空告警：进程已退出但原始输出流未干净结束时仍完成清理，仅告警。
        if (!drained)
        {
            _host.Warn?.Invoke("persistent Node process exited but its output did not drain cleanly");
        }

        return drained;
    }

    private Task YieldFramesAsync()
    {
        var yield = _host.AfterExitFrames;
        if (yield is null) return Task.CompletedTask;
        return yield();
    }

    private void YieldThenAsync(Action action)
    {
        var yield = _host.AfterExitFrames;
        if (yield is null)
        {
            action();
            return;
        }

        _ = yield().ContinueWith(
            _ => action(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> ToFunctionBindings(
        IReadOnlyDictionary<string, PtcBindingNamespace> bindings)
    {
        // 上游 persistent-sandbox.spec.ts 的 binding-context 判据：同一个 REPL 跨求值调用绑定时，
        // 绑定函数必须看到发起本次求值时调用方的 AsyncLocalStorage 上下文。
        // call 帧由控制机在另一个 ExecutionContext 里派发，故在请求侧捕获，回调里恢复。
        var caller = ExecutionContext.Capture();
        var result = new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal);
        foreach (var (global, ns) in bindings)
        {
            var members = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal);
            foreach (var (name, fn) in ns.Functions)
            {
                var captured = fn;
                members[name] = args =>
                {
                    var node = args is PtcJsonUndefined
                        ? null
                        : JsonNode.Parse(PtcJsonValueBytes.Serialize(args));
                    if (caller is null) return InvokeBindingAsync(captured, node);
                    var pending = default(Task<PtcJsonValue?>);
                    ExecutionContext.Run(caller, _ => pending = InvokeBindingAsync(captured, node), null);
                    return pending!;
                };
            }

            result[global] = members;
        }

        return result;
    }

    private static IReadOnlyDictionary<string, PtcBindingErrorClass> ErrorClassesOf(
        IReadOnlyDictionary<string, PtcBindingNamespace> bindings)
    {
        var result = new Dictionary<string, PtcBindingErrorClass>(StringComparer.Ordinal);
        foreach (var (global, ns) in bindings)
        {
            if (ns.ErrorClass is { } errorClass) result[global] = errorClass;
        }

        return result;
    }

    private static async Task<PtcJsonValue?> InvokeBindingAsync(
        PtcBindingFunction captured,
        JsonNode? node)
    {
        // 上游 `await binding(args)` 返回 undefined 与 null 是两种结果：null 是合法的 JSON null
        // （lossless），只有抛出才算失败；C# 以 null 引用表示 JSON null，须经 FromJsonNode 落成 PtcJsonNull。
        var resolved = await captured(node).ConfigureAwait(false);
        return OutputLedger.FromJsonNode(resolved);
    }

    private static string PersistentLimitMessage(int maxOutputBytes) =>
        $"retained variables were cleared; outer output exceeded {maxOutputBytes} bytes";

    private static string ExitMessage(int? exitCode, string stderr)
    {
        var code = exitCode is { } value ? value.ToString(CultureInfo.InvariantCulture) : "null";
        var tail = stderr.Length > 0 ? $": {stderr}" : string.Empty;
        return $"Node process exited ({code}, signal null){tail}";
    }
}
