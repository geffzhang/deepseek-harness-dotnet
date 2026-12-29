namespace Dsh.Tools;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>会话文件策略失效门的接缝（本仓由 L5 的 <c>Dsh.Sandbox.Policy.PolicyProcesses</c> 实现）。</summary>
/// <remarks>
/// <b>形状差：L5 同层不能横向引用，故在工具层留接缝。</b>
/// 上游 <c>NodePtcRuntime</c> 直接 <c>new PolicyProcesses(ctx)</c>；本仓
/// <c>PolicyProcesses</c> 住在 <c>Dsh.Sandbox.Policy</c>（同为 L5），方法签名与本接口逐字一致，
/// 由上层装配注入，不复制一份策略失效逻辑。
/// </remarks>
public interface IPtcPolicyProcesses
{
    Action Register(SandboxExecutionPolicy policy, Func<Task> release);

    Task WaitAsync(SessionId? sessionId);
}

/// <summary>一次已解析运行的宿主执行接缝（默认由 <see cref="PtcHostExecutionExecutor"/> 接到 §1129 编排器）。</summary>
public interface IPtcProgramExecutor
{
    Task<PtcRunResult> ExecuteAsync(PtcHostExecutionOptions options);
}

/// <summary>把 <see cref="PtcHostExecution.RunAsync"/> 包成 <see cref="IPtcProgramExecutor"/> 的默认实现。</summary>
public sealed class PtcHostExecutionExecutor(
    Func<PtcHostExecutionOptions, CancellationToken, Task<IPtcHostProcess>> spawn,
    Func<TimeSpan, Task>? delay = null,
    Func<Task>? afterExitFrames = null) : IPtcProgramExecutor
{
    public Task<PtcRunResult> ExecuteAsync(PtcHostExecutionOptions options) =>
        PtcHostExecution.RunAsync(options, spawn, delay, afterExitFrames);
}

/// <summary><see cref="NodePtcRuntime"/> 的构造输入（上游 <c>Context</c> 服务与 <c>Config</c> 的解析结果）。</summary>
/// <param name="Config">已由 <see cref="PtcLaunch.ValidateConfig"/> 校验的数值预算与执行模式。</param>
/// <param name="Launch">已由 <see cref="PtcLaunch.ResolveLaunch"/> 解析的启动方式。</param>
/// <param name="DefaultSandboxMode">上游 <c>ctx.sandboxPolicy.defaultMode</c>。</param>
/// <param name="DefaultWorkspaceRoot">上游 <c>ctx.sandboxPolicy.resolve().workspaceRoot</c>。</param>
/// <param name="Processes">策略失效门。</param>
/// <param name="Executor">已解析运行的执行体。</param>
/// <param name="StripProgram">可擦除 TypeScript 语法剥离接缝；缺省原样返回（形状差）。</param>
public sealed record NodePtcRuntimeOptions(
    PtcNodeConfig Config,
    PtcLaunchConfig Launch,
    SandboxMode DefaultSandboxMode,
    string DefaultWorkspaceRoot,
    IPtcPolicyProcesses Processes,
    IPtcProgramExecutor Executor,
    Func<string, string>? StripProgram = null);

/// <summary>
/// Node PTC provider 的运行时前门与生命周期门（上游
/// <c>ptc-runtime-node/src/index.ts</c> 的 <c>NodePtcRuntime</c> 构造／<c>resolve</c>／<c>run</c>／卸载）。
/// </summary>
/// <remarks>
/// <para>
/// <b>前门负责契约与生命周期，执行交给 §1129 编排器。</b> 本类把
/// <see cref="PtcRuntime.Resolve"/> 的三态死线、绝对工作目录、策略解析与
/// <c>run</c> 的 disposal 门、live 集合、策略失效门登记/等待/注销接成一体，
/// 再把已解析的 <see cref="PtcRunSpec"/> 与宿主函数表交给 <see cref="IPtcProgramExecutor"/>。
/// </para>
/// <para>
/// <b>策略失效门先登记、再等待、后注销。</b> 与上游 <c>index.ts:109-129</c> 同序：
/// 登记在 <c>try</c> 之前，确保卸载或策略变更发生在等待期间也能命中本次运行；
/// <c>finally</c> 里注销并把 <c>completion</c> 结算，让挂在 release 上的等待者收口。
/// </para>
/// <para>
/// <b>形状差：</b> 不内嵌 TypeScript 剥离器（<see cref="NodePtcRuntimeOptions.StripProgram"/>
/// 缺省原样透传 <c>code</c>）；<c>persistent-in-memory</c> 的 REPL 状态 retained 与
/// <c>release(owner)</c> 仍未迁，本类只落 <c>per-call</c> 前门；<c>PolicyProcesses</c> 经接缝注入。
/// </para>
/// </remarks>
public sealed class NodePtcRuntime : PtcRuntime
{
    private sealed class LiveRun(AbortController controller, Task finished)
    {
        public AbortController Controller { get; } = controller;

        public Task Finished { get; } = finished;
    }

    private readonly NodePtcRuntimeOptions _options;
    private readonly PtcNodeConfig _config;
    private readonly Lock _gate = new();
    private readonly HashSet<LiveRun> _live = [];
    private bool _disposed;

    public NodePtcRuntime(Context ctx, NodePtcRuntimeOptions options) : base(ctx)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _config = PtcLaunch.ValidateConfig(options.Config);
        if (_config.ExecutionMode == PtcExecutionMode.PersistentInMemory &&
            options.Launch is PtcLaunchConfig.Embedded)
        {
            throw new InvalidOperationException("Persistent PTC requires a node-script launch");
        }

        _ = ctx.Effect(
            () => new Effect.Disposer(() => new ValueTask(DisposeAsync())),
            "Node ptc-runtime cleanup");
    }

    /// <summary>上层宿主装配入口：把 <see cref="PtcHostProcessLauncher"/> 接到本运行时前门。</summary>
    public static NodePtcRuntime CreateHosted(
        Context ctx,
        PtcHostRuntimeOptions host,
        IPtcPolicyProcesses processes,
        string defaultWorkspaceRoot,
        PtcNodeConfig? config = null,
        Dsh.Session.SandboxMode defaultSandboxMode = Dsh.Session.SandboxMode.DangerFullAccess,
        Func<string, string>? stripProgram = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentException.ThrowIfNullOrEmpty(defaultWorkspaceRoot);
        var resolved = PtcLaunch.ResolveLaunch(host.Launch, host.IsPackaged, host.HostExecutable);
        return new NodePtcRuntime(ctx, new NodePtcRuntimeOptions(
            PtcLaunch.ValidateConfig(config ?? new PtcNodeConfig()),
            resolved,
            defaultSandboxMode,
            defaultWorkspaceRoot,
            processes,
            new PtcHostProcessLauncher(host),
            stripProgram));
    }

    public override string Language => "typescript";

    public override string Isolation => "process";

    public override string ProgramFormat => FunctionBodyProgramFormat;

    public override string ExecutionInstructions =>
        "The program is the body of an async TypeScript function; only erasable syntax is accepted, with no enum or namespaces. Type annotations are advisory. Top-level await and return are supported. Emit output with console.log(...) or return a lossless JSON value. Only printed values and the returned value become program output. Each call runs in a fresh Node process. Node APIs are available through await import(...). Relative paths use the supplied working directory; process.env starts empty. Direct filesystem access follows this execution's sandbox policy.";

    public override SandboxMode? SandboxMode => _options.DefaultSandboxMode;

    public override PtcRuntimeTimeout Timeout =>
        new(Math.Min(_config.TimeoutMs, _config.MaxTimeoutMs), _config.MaxTimeoutMs);

    public bool Disposed => _disposed;

    /// <summary>解析目录、死线与文件策略；显式非法选项必须抛，不静默退回默认值。</summary>
    public override PtcRunSpec Resolve(PtcRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed) throw new InvalidOperationException("ptc-runtime-node: resolve after disposal");

        var policy = request.SandboxPolicy ?? DefaultPolicy();
        var cwd = request.Cwd ?? policy.WorkspaceRoot;
        if (!PtcLaunch.IsAbsoluteRemotePath(cwd))
        {
            throw new InvalidOperationException("ptc-runtime-node: cwd must be absolute");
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
                throw new InvalidOperationException("ptc-runtime-node: timeoutMs must be a positive finite number");
            }

            timeout = Math.Min(requested, _config.MaxTimeoutMs);
        }

        return new PtcRunSpec(request with { SandboxPolicy = policy }, cwd, timeout);
    }

    /// <summary>运行已解析的程序；策略模式变更与卸载都会中止在飞运行。</summary>
    public override async Task<PtcRunResult> RunAsync(PtcRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (_disposed) throw new InvalidOperationException("ptc-runtime-node: run after disposal");

        var controller = new AbortController();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var live = new LiveRun(controller, completion.Task);
        var unregister = spec.Request.SandboxPolicy is { } policy
            ? _options.Processes.Register(policy, async () =>
            {
                controller.Abort(new InvalidOperationException("sandbox mode changed"));
                await completion.Task.ConfigureAwait(false);
            })
            : null;
        lock (_gate)
        {
            _live.Add(live);
        }

        using var linked = spec.Request.Signal is null
            ? default
            : AbortSignal.Any(controller.Signal, spec.Request.Signal);
        var signal = spec.Request.Signal is null ? controller.Signal : linked.Signal;
        try
        {
            await _options.Processes.WaitAsync(spec.Request.SandboxPolicy?.SessionId).ConfigureAwait(false);
            // 等候旧策略清理期间 provider 可能被卸载；与持久前门同序，不把已处置运行交给执行体。
            if (_disposed)
            {
                throw new InvalidOperationException("ptc-runtime-node: run after disposal");
            }

            if (spec.Request.SandboxPolicy is null)
            {
                throw new InvalidOperationException("ptc-runtime-node: run requires a resolved sandbox policy");
            }

            if (!PtcLaunch.IsAbsoluteRemotePath(spec.Cwd) ||
                spec.TimeoutMs is { } timeout &&
                (!double.IsFinite(timeout) || timeout <= 0 || timeout > _config.MaxTimeoutMs))
            {
                throw new InvalidOperationException("ptc-runtime-node: run requires resolved cwd and timeout");
            }

            var bindings = ValidateBindings(spec.Request);
            var options = BuildOptions(spec, bindings, signal);
            return await _options.Executor.ExecuteAsync(options).ConfigureAwait(false);
        }
        finally
        {
            unregister?.Invoke();
            lock (_gate)
            {
                _live.Remove(live);
            }

            completion.TrySetResult();
        }
    }

    /// <summary>置 disposed、中止全部在飞运行并等待它们收口（幂等）。</summary>
    public async Task DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        LiveRun[] active;
        lock (_gate)
        {
            active = [.. _live];
        }

        foreach (var run in active)
        {
            run.Controller.Abort(new InvalidOperationException("runtime disposed"));
        }

        await Task.WhenAll(active.Select(run => run.Finished)).ConfigureAwait(false);
    }

    private SandboxExecutionPolicy DefaultPolicy() =>
        new(_options.DefaultSandboxMode, _options.DefaultWorkspaceRoot);

    private PtcHostExecutionOptions BuildOptions(
        PtcRunSpec spec,
        IReadOnlyDictionary<string, PtcBindingNamespace> bindings,
        AbortSignal signal)
    {
        var hostBindings = new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(
            StringComparer.Ordinal);
        var namespaces = new List<PtcJsonValue>();
        foreach (var ns in bindings.Values)
        {
            var members = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal);
            foreach (var (name, fn) in ns.Functions)
            {
                members[name] = async args =>
                {
                    var node = await fn(FromPtcJson(args)).ConfigureAwait(false);
                    return OutputLedger.FromJsonNode(node);
                };
            }

            hostBindings[ns.Global] = members;
            var descriptor = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["global"] = new PtcJsonString(ns.Global),
                ["names"] = new PtcJsonArray(ns.Functions.Keys.Select(name => (PtcJsonValue)new PtcJsonString(name)).ToArray()),
            };
            if (ns.ErrorClass is { } errorClass)
            {
                descriptor["errorClass"] = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
                {
                    ["name"] = new PtcJsonString(errorClass.Name),
                    ["memberNameProperty"] = new PtcJsonString(errorClass.MemberNameProperty),
                });
            }

            namespaces.Add(new PtcJsonObject(descriptor));
        }

        var code = _options.StripProgram is null
            ? spec.Request.Program
            : _options.StripProgram(spec.Request.Program);
        var bootData = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
        {
            ["code"] = new PtcJsonString(code),
            ["namespaces"] = new PtcJsonArray(namespaces.ToArray()),
            ["maxOutputBytes"] = new PtcJsonNumber(_config.MaxOutputBytes),
        });

        return new PtcHostExecutionOptions(
            _config,
            bootData,
            hostBindings,
            spec.Request.SandboxPolicy!,
            spec.Cwd,
            spec.TimeoutMs,
            signal);
    }

    private static JsonNode? FromPtcJson(PtcJsonValue value) =>
        JsonNode.Parse(PtcJsonValueBytes.Serialize(value));
}
