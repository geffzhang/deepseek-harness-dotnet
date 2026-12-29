namespace Dsh.Tools;

using System.Runtime.CompilerServices;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>一个被状态归属者保留的持久 REPL 进程接缝（上游 <c>ptc-runtime-node/src/persistent.ts</c> 的 <c>Kernel</c>）。</summary>
/// <remarks>
/// <b>全部可变程序状态属于这个内核自己。</b> 上游由 <c>Kernel</c> 持有进程、控制通道、
/// 在飞求值与清理状态；本仓把它收成接缝，让 §1140 的外层归属者门与 §1141 的进程内协议机
/// 分开闭合。并发、清理中与关闭三态由 <see cref="AssertIdle"/> 与 <see cref="Closed"/> 表达。
/// </remarks>
public interface IPtcPersistentKernel
{
    SandboxExecutionPolicy Policy { get; }

    bool Closed { get; }

    /// <summary>拒绝同一归属者的并发运行或清理未收口的运行。</summary>
    void AssertIdle();

    Task<PtcRunResult> RunAsync(
        PtcRunSpec spec,
        IReadOnlyDictionary<string, PtcBindingNamespace> bindings,
        string code);

    /// <summary>终止保留进程、等待输出收口并注销策略失效登记（幂等）。</summary>
    Task DisposeAsync();
}

/// <summary>按已解析请求创建一个保留内核的接缝（上游 <c>new Kernel(...)</c>）。</summary>
public interface IPtcPersistentKernelFactory
{
    IPtcPersistentKernel Create(
        PtcRunSpec spec,
        SandboxExecutionPolicy policy,
        IPtcPolicyProcesses processes);
}

/// <summary><see cref="PtcPersistentRuntime"/> 的构造输入（上游 <c>Context</c> 与 <c>Config</c> 的解析结果）。</summary>
/// <param name="Config">已校验的节点配置与数值预算。</param>
/// <param name="DefaultSandboxMode">上游 <c>ctx.sandboxPolicy.defaultMode</c>。</param>
/// <param name="DefaultWorkspaceRoot">上游 <c>ctx.sandboxPolicy.resolve().workspaceRoot</c>。</param>
/// <param name="Processes">策略失效门；每次内核构造都会在其中登记。</param>
/// <param name="KernelFactory">保留内核创建接缝。</param>
/// <param name="StripProgram">可擦除 TypeScript 语法剥离接缝；缺省原样返回（形状差）。</param>
public sealed record PtcPersistentRuntimeOptions(
    PtcNodeConfig Config,
    SandboxMode DefaultSandboxMode,
    string DefaultWorkspaceRoot,
    IPtcPolicyProcesses Processes,
    IPtcPersistentKernelFactory KernelFactory,
    Func<string, string>? StripProgram = null);

/// <summary>
/// 持久内存 REPL 运行时前门与归属者生命周期（上游
/// <c>ptc-runtime-node/src/persistent.ts</c> 的 <c>InMemoryExecution</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>状态归属者是弱键，生命周期跟着主体与策略走。</b> 上游用 <c>WeakMap&lt;object, Kernel&gt;</c>
/// 把保留环境与调用方对象绑在一起，再用 <c>Set&lt;Kernel&gt;</c> 跟踪全部内核供卸载处置。
/// 本仓以 <see cref="ConditionalWeakTable{TKey,TValue}"/> 对应弱键语义，以 <see cref="HashSet{T}"/>
/// 跟踪活跃内核；无归属者的运行每次都是临时进程，完成后立即从集合摘除。
/// </para>
/// <para>
/// <b>四条硬门都在启动内核之前裁定。</b> 卸载后 resolve/run 拒绝；已解析输入缺策略或目录非绝对
/// 拒绝；同一归属者的内核处于并发或清理未收口时拒绝；保留内核的策略（模式／工作区根／会话）
/// 与本次请求不一致时要求先 <see cref="ReleaseAsync"/>。这些拒绝是契约误用，按上游抛给调用方。
/// </para>
/// <para>
/// <b>形状差：</b> C# 不内嵌 TypeScript 剥离器（<see cref="PtcPersistentRuntimeOptions.StripProgram"/>
/// 缺省原样透传；真 Node provider 在 Node 求值前调用 <c>node:module.stripTypeScriptTypes</c>）；
/// 真 Node provider 由 <see cref="PtcRealNodeProvider"/> 装配并验证，python provider 属独立范围。
/// </para>
/// </remarks>
public sealed class PtcPersistentRuntime : PtcRuntime
{
    private sealed class KernelEntry(IPtcPersistentKernel kernel)
    {
        public IPtcPersistentKernel Kernel { get; } = kernel;
    }

    private readonly PtcPersistentRuntimeOptions _options;
    private readonly PtcNodeConfig _config;
    private readonly Lock _gate = new();
    private readonly ConditionalWeakTable<object, KernelEntry> _owners = new();
    private readonly HashSet<KernelEntry> _kernels = [];
    private bool _disposed;

    public PtcPersistentRuntime(Context ctx, PtcPersistentRuntimeOptions options) : base(ctx)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _config = PtcLaunch.ValidateConfig(options.Config);
        if (_config.ExecutionMode == PtcExecutionMode.PersistentInMemory &&
            options.Config.Launch is PtcLaunchConfig.Embedded)
        {
            throw new InvalidOperationException("Persistent PTC requires a node-script launch");
        }

        _ = ctx.Effect(
            () => new Effect.Disposer(() => new ValueTask(DisposeAsync())),
            "Persistent PTC environments");
    }

    /// <summary>上层宿主装配入口：把默认真进程内核工厂接到持久运行时前门。</summary>
    public static PtcPersistentRuntime CreateHosted(
        Context ctx,
        PtcHostRuntimeOptions host,
        IPtcPolicyProcesses processes,
        string defaultWorkspaceRoot,
        PtcNodeConfig? config = null,
        Dsh.Session.SandboxMode defaultSandboxMode = Dsh.Session.SandboxMode.DangerFullAccess,
        Func<string, string>? stripProgram = null,
        Func<PtcOsProcessOptions, IPtcHostProcess>? spawn = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentException.ThrowIfNullOrEmpty(defaultWorkspaceRoot);
        var resolved = PtcLaunch.ResolveLaunch(host.Launch, host.IsPackaged, host.HostExecutable);
        var validated = PtcLaunch.ValidateConfig((config ?? new PtcNodeConfig()) with
        {
            ExecutionMode = PtcExecutionMode.PersistentInMemory,
            Launch = resolved,
        });
        return new PtcPersistentRuntime(ctx, new PtcPersistentRuntimeOptions(
            validated,
            defaultSandboxMode,
            defaultWorkspaceRoot,
            processes,
            new PtcPersistentKernelFactory(new PtcPersistentKernelHostOptions(host, validated, spawn)),
            stripProgram));
    }

    public override string Language => "typescript";

    public override string Isolation => "process";

    public override string ProgramFormat => ReplProgramFormat;

    public override SandboxMode? SandboxMode => _options.DefaultSandboxMode;

    public override PtcRuntimeTimeout Timeout =>
        new(Math.Min(_config.TimeoutMs, _config.MaxTimeoutMs), _config.MaxTimeoutMs);

    /// <summary>模型侧关于保留变量、权限、输出与恢复的用法说明（上游逐字文案）。</summary>
    public override string ExecutionInstructions =>
        "The program contains TypeScript REPL statements; only erasable syntax is accepted, with no enum or namespaces. Type annotations are advisory. Top-level declarations and await are supported; top-level return is not supported. Emit output with console.log(...) or a final lossless JSON expression. Only printed values and that final expression become program output. Variables, functions, and imported modules remain in memory for this Agent across calls. Use await import(...) for modules. Direct filesystem access follows this execution's sandbox policy; process.env starts empty. Changing the session sandbox mode clears retained variables. An approved sandbox escalation runs in a separate temporary environment: it cannot access retained variables, and its declarations are discarded afterward. Restart, Agent disposal, cancellation, timeout, output overflow, or process failure clears the environment. If a variable is undefined, recreate it and reacquire its resources. State is not restored from the conversation, and failed evaluations can leave earlier mutations in memory. Redeclaring an existing let, const, or class name fails; assign to a mutable binding or use a new name. Await all tool calls; background callbacks cannot call tools after their evaluation ends. Await child-process completion before ending an evaluation; raw subprocess output belongs to whichever evaluation is active when it arrives.";

    public bool Disposed => _disposed;

    /// <summary>解析文件策略、目录与死线；卸载后拒绝。</summary>
    public override PtcRunSpec Resolve(PtcRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed) throw new InvalidOperationException("persistent PTC: resolve after disposal");

        var policy = request.SandboxPolicy ?? DefaultPolicy();
        var cwd = request.Cwd ?? policy.WorkspaceRoot;
        if (!PtcLaunch.IsAbsoluteRemotePath(cwd))
        {
            throw new InvalidOperationException("persistent PTC: cwd must be absolute");
        }

        double? timeout;
        if (!request.TimeoutMs.HasValue)
        {
            timeout = Math.Min(_config.TimeoutMs, _config.MaxTimeoutMs);
        }
        else if (request.TimeoutMs.Value is null)
        {
            timeout = null;
        }
        else
        {
            var requested = request.TimeoutMs.Value.Value;
            if (!double.IsFinite(requested) || requested <= 0)
            {
                throw new InvalidOperationException("persistent PTC: timeoutMs must be a positive finite number");
            }

            timeout = Math.Min(requested, _config.MaxTimeoutMs);
        }

        return new PtcRunSpec(request with { SandboxPolicy = policy }, cwd, timeout);
    }

    /// <summary>在归属者的保留内核上求值，或无归属者时开一个临时内核。</summary>
    public override async Task<PtcRunResult> RunAsync(PtcRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (_disposed) throw new InvalidOperationException("persistent PTC: run after disposal");
        if (spec.Request.SandboxPolicy is not { } policy || !PtcLaunch.IsAbsoluteRemotePath(spec.Cwd) ||
            spec.TimeoutMs is { } timeout &&
            (!double.IsFinite(timeout) || timeout <= 0 || timeout > _config.MaxTimeoutMs))
        {
            throw new InvalidOperationException(
                "persistent PTC: run requires resolved inputs with a sandbox policy");
        }

        // 上游 index.ts 的持久/单次共用准入门：先登记本次运行，再等旧策略进程收口；
        // 等待期间策略再次切换会中止本次运行，且不启动进程。
        var controller = new AbortController();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unregister = _options.Processes.Register(policy, async () =>
        {
            controller.Abort(new InvalidOperationException("sandbox mode changed"));
            await completion.Task.ConfigureAwait(false);
        });

        using var linked = spec.Request.Signal is null
            ? default
            : AbortSignal.Any(controller.Signal, spec.Request.Signal);
        var signal = spec.Request.Signal is null ? controller.Signal : linked.Signal;
        var admitted = spec with { Request = spec.Request with { Signal = signal } };

        try
        {
            await _options.Processes.WaitAsync(policy.SessionId).ConfigureAwait(false);
            if (_disposed) throw new InvalidOperationException("persistent PTC: run after disposal");
            return await RunAdmittedAsync(admitted, policy).ConfigureAwait(false);
        }
        finally
        {
            unregister.Invoke();
            completion.TrySetResult();
        }
    }

    private async Task<PtcRunResult> RunAdmittedAsync(PtcRunSpec spec, SandboxExecutionPolicy policy)
    {
        var bindings = ValidateBindings(spec.Request);
        KernelEntry? entry = null;
        if (spec.Request.StateOwner is { } owner)
        {
            lock (_gate)
            {
                _owners.TryGetValue(owner, out entry);
            }

            entry?.Kernel.AssertIdle();
            if (entry is not null && !entry.Kernel.Closed &&
                !SamePolicy(entry.Kernel.Policy, policy))
            {
                throw new InvalidOperationException(
                    "persistent PTC: release the retained environment before changing its sandbox policy");
            }
        }

        string code;
        try
        {
            code = (_options.StripProgram ?? (value => value))(spec.Request.Program);
        }
        catch (Exception error)
        {
            // 上游 InMemoryExecution.run 的解析期溢出清理：异常诊断本身超过外层输出预算时
            // 折成 output-limit，并在返回前先释放归属者的保留环境，期间归属者仍被清理门占用。
            var maxOutputBytes = checked((int)_config.MaxOutputBytes);
            var ledger = new OutputLedger(maxOutputBytes,
                $"retained variables were cleared; outer output exceeded {maxOutputBytes} bytes");
            var outcome = ledger.Failure([], new PtcRunFailure(
                PtcFailureKind.Exception, PtcHostExecution.MessageOf(error)));
            if (outcome.Error?.Kind == PtcFailureKind.OutputLimit &&
                spec.Request.StateOwner is { } parseOwner)
            {
                try
                {
                    await ReleaseAsync(parseOwner).ConfigureAwait(false);
                }
                catch (Exception failure)
                {
                    return ledger.Failure([], new PtcRunFailure(PtcFailureKind.WorkerExit,
                        $"managed process cleanup failed: {PtcHostExecution.MessageOf(failure)}"));
                }
            }

            return outcome;
        }

        if (entry is null || entry.Kernel.Closed)
        {
            if (entry is not null)
            {
                lock (_gate)
                {
                    _kernels.Remove(entry);
                }
            }

            var kernel = _options.KernelFactory.Create(spec, policy, _options.Processes);
            entry = new KernelEntry(kernel);
            lock (_gate)
            {
                _kernels.Add(entry);
                if (spec.Request.StateOwner is { } retainedOwner)
                {
                    _owners.AddOrUpdate(retainedOwner, entry);
                }
            }
        }

        try
        {
            return await entry.Kernel.RunAsync(spec, bindings, code).ConfigureAwait(false);
        }
        finally
        {
            if (spec.Request.StateOwner is null)
            {
                lock (_gate)
                {
                    _kernels.Remove(entry);
                }
            }
        }
    }

    /// <summary>释放指定归属者的保留状态并等待其进程收口；重复释放无害。</summary>
    public override async Task ReleaseAsync(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        KernelEntry? entry;
        lock (_gate)
        {
            _owners.TryGetValue(owner, out entry);
        }

        if (entry is null) return;
        await entry.Kernel.DisposeAsync().ConfigureAwait(false);
        lock (_gate)
        {
            if (_owners.TryGetValue(owner, out var current) && ReferenceEquals(current, entry))
            {
                _owners.Remove(owner);
            }

            _kernels.Remove(entry);
        }
    }

    /// <summary>卸载：处置全部保留内核并等待它们收口（幂等）。</summary>
    public async Task DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        KernelEntry[] active;
        lock (_gate)
        {
            active = [.. _kernels];
            _kernels.Clear();
        }

        Exception? failure = null;
        foreach (var entry in active)
        {
            try
            {
                await entry.Kernel.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure ??= error;
            }
        }

        if (failure is not null) throw failure;
    }

    private SandboxExecutionPolicy DefaultPolicy() =>
        new(_options.DefaultSandboxMode, _options.DefaultWorkspaceRoot);

    private static bool SamePolicy(SandboxExecutionPolicy left, SandboxExecutionPolicy right) =>
        left.Mode == right.Mode &&
        left.WorkspaceRoot == right.WorkspaceRoot &&
        left.SessionId == right.SessionId;
}
