using Dsh.Cordis;
using Dsh.Infra;

namespace Dsh.Tools;

/// <summary>
/// 会话持有的终端进程控制（上游 <c>api/terminal-controller/src/index.ts</c> 的
/// <c>TerminalController</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 与上游的结构性差异（<c>C082</c> 同族）：没有 RPC 表面。</b> 上游继承
/// <c>TypertRemoteService</c> 并给每个方法挂 <c>@Remote</c>，因为渲染进程要调它们。
/// 本仓的 RPC 载具还没移植，这一层就是纯进程内对象；方法本身一个不少，
/// 少的是"暴露给远端"那层包装（<see cref="AttachAsync"/> 也直接返回帧序列，
/// 而不是 <c>RemoteStream</c>）。
/// </para>
/// <para>
/// <b>⚠️ 进程分配是注入的，不是自建。</b> 上游在 <c>spawn</c> 里调
/// <c>subprocess.spawnTerminal({...})</c>；本仓的 <c>subprocess-local</c> 尚未落地，
/// 所以这里接一个 <see cref="ITerminalProcessAllocator"/>。这不是"少做一步"——
/// 真 PTY 分配（含前台组、会话静止、信号投递）是 `subprocess` 包的一整个深度原语，
/// 把它塞进控制器会让两层职责混在一起。注入点的形状照抄上游那一次调用的入参。
/// </para>
/// <para>
/// <b>⚠️ 会话级与宿主级两层清理都要等"进行中的创建"。</b> 上游
/// <c>disposeOwner</c> 先 <c>Promise.allSettled(pending)</c> 再清已提交与待清理的；
/// <c>close</c> 也要先等 <c>pending</c>，否则会在进程还没分配完时就去删一个不存在的记录。
/// </para>
/// </remarks>
public sealed class TerminalController : IAsyncDisposable
{
    /// <summary>服务名（上游 <c>super(ctx, 'terminalController')</c> 的 serviceKey）。</summary>
    public const string ServiceName = "terminalController";

    /// <summary>远端命名空间（上游 <c>{ namespace: 'terminal' }</c>）。</summary>
    public const string Namespace = "terminal";

    private readonly Context _ctx;
    private readonly TerminalConfig _config;
    private readonly ITerminalProcessAllocator _allocator;
    private readonly Dictionary<string, OwnedSession> _owners = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>创建控制器并把它注册成 <c>terminalController</c> 服务。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <param name="config">已验证的终端限额与可选 shell profile。</param>
    /// <param name="allocator">进程分配器（真 PTY 由 subprocess 包提供）。</param>
    /// <remarks>
    /// 上游在 <c>TypertRemoteService</c> 的构造函数里完成服务注册，并挂一个宿主级 effect
    /// 做"控制器销毁时清全部会话"。本仓直接 <see cref="Context.Provide"/> ＋
    /// <see cref="Context.Effect"/>，同 <c>LlmRuntime</c> 的做法。
    /// </remarks>
    public TerminalController(Context ctx, TerminalConfig config, ITerminalProcessAllocator allocator)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(allocator);
        _ctx = ctx;
        _config = config;
        _allocator = allocator;
        ctx.Provide(ServiceName, this);

        // 宿主级清理：控制器销毁时把每个会话都收掉，失败的聚成一个异常抛出（上游 AggregateError）。
        ctx.Effect(
            () => new Effect.Disposer(async () =>
            {
                _lifetime.Cancel();
                var failures = new List<Exception>();
                string[] ids;
                lock (_gate)
                {
                    ids = [.. _owners.Keys];
                }

                foreach (var id in ids)
                {
                    OwnedSession? owner;
                    lock (_gate)
                    {
                        _owners.TryGetValue(id, out owner);
                    }

                    if (owner is null) continue;
                    try
                    {
                        await DisposeOwnerAsync(id, owner).ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        failures.Add(error);
                    }
                }

                if (failures.Count > 0)
                {
                    throw new AggregateException("Browser terminal cleanup failed", failures);
                }
            }),
            "terminal-controller.processes");
    }

    /// <summary>配置（判据用它读限额）。</summary>
    public TerminalConfig Config => _config;

    /// <summary>
    /// 读会话的当前目录与终端限额，不校验文件系统、不查 shell。
    /// </summary>
    /// <param name="info">会话主体（作用域键）。</param>
    /// <param name="cwd">已解析的当前目录。</param>
    /// <param name="signal">请求取消。</param>
    /// <returns>当前目录与限额；保留的终端保持各自的过程目录。</returns>
    public TerminalEnvironmentView Environment(object info, string cwd, CancellationToken signal = default)
    {
        _ = info;
        if (signal.IsCancellationRequested) throw new OperationCanceledException(signal);
        return new TerminalEnvironmentView(
            cwd,
            _config.MaxInputBytes,
            _config.MaxBufferedBytes,
            _config.MaxCols,
            _config.MaxRows,
            _config.Scrollback);
    }

    /// <summary>
    /// 列出保留的终端，**不解析也不激活 Agent**。
    /// </summary>
    /// <param name="sessionId">会话身份（含离线历史）。</param>
    /// <returns>本宿主生命周期内为它会保留的终端。</returns>
    /// <remarks>
    /// <b>⚠️ 参数是 <c>sessionId</c> 而不是 Agent。</b> 上游这么设计是因为"列历史终端"
    /// 不该把一个已经离线的会话重新激活起来；只读身份就够了。
    /// </remarks>
    public IReadOnlyList<WebTerminalInfo> List(string sessionId)
    {
        OwnedSession? owner;
        lock (_gate)
        {
            _owners.TryGetValue(sessionId, out owner);
        }

        if (owner is null) return [];
        return owner.Terminals.Values.Select(terminal => terminal.Info)
            .Concat(owner.Allocations.Values.Select(entry => entry.Info))
            .ToArray();
    }

    /// <summary>
    /// 为一个调用方生成的身份分配一次 shell（幂等：同一身份重复调用返回同一个终端）。
    /// </summary>
    /// <param name="sessionId">会话身份。</param>
    /// <param name="request">初始尺寸与幂等身份。</param>
    /// <param name="signal">分配取消；**已提交的终端不因断开而消失**。</param>
    /// <returns>既有或新提交的终端信息。</returns>
    public async Task<WebTerminalInfo> CreateAsync(
        string sessionId,
        TerminalCreateRequest request,
        CancellationToken signal = default)
    {
        if (_lifetime.IsCancellationRequested) throw new OperationCanceledException(_lifetime.Token);
        TerminalAdmission.RequireIdentity(request.Id);
        TerminalAdmission.RequireDimensions(request.Cols, request.Rows, _config);

        var owner = Owner(sessionId);
        if (owner.Lifetime.IsCancellationRequested) throw new OperationCanceledException(owner.Lifetime.Token);
        owner.Ledger.RequireOpen(request.Id);

        switch (owner.Ledger.Route(request.Id))
        {
            case TerminalAdmissionRoute.AlreadyCommitted:
                return owner.Terminals[request.Id].Info;
            case TerminalAdmissionRoute.AwaitPending:
                {
                    var existing = await owner.Pending[request.Id].ConfigureAwait(false);
                    owner.Ledger.RequireOpen(request.Id);
                    return existing.Info;
                }

            default:
                break;
        }

        owner.Ledger.Reserve(request.Id, _config.MaxTerminals);
        using var combined = CancellationTokenSource.CreateLinkedTokenSource(
            signal, _lifetime.Token, owner.Lifetime.Token);

        var allocation = SpawnAsync(owner, request, combined.Token);
        lock (owner.Gate)
        {
            owner.Pending[request.Id] = allocation;
        }

        try
        {
            var terminal = await allocation.ConfigureAwait(false);
            owner.Ledger.Commit(request.Id);
            lock (owner.Gate)
            {
                owner.Terminals[request.Id] = terminal;
            }

            terminal.Monitor(
                new TerminalRetentionPolicy(
                    _config.UnattendedTimeoutMs,
                    _config.ActivityPollIntervalMs,
                    _config.CleanupRetryMs),
                () => owner.Ledger.MarkClosed(request.Id),
                () =>
                {
                    lock (owner.Gate)
                    {
                        owner.Terminals.Remove(request.Id);
                    }
                },
                error => _ctx.Logger.Error(new InvalidOperationException("Browser terminal cleanup failed", error)));

            owner.Ledger.RequireOpen(request.Id);
            return terminal.Info;
        }
        finally
        {
            lock (owner.Gate)
            {
                owner.Pending.Remove(request.Id);
            }
        }
    }

    /// <summary>
    /// 为一个窗口保留既有终端，不激活 Agent、不取输入控制。
    /// </summary>
    /// <param name="sessionId">拥有该终端的会话身份。</param>
    /// <param name="id">终端身份。</param>
    /// <param name="signal">物理远端流取消。</param>
    /// <returns>持有确认，随后是一个打开的生存期流。</returns>
    /// <exception cref="TerminalAdmission.UnavailableException">终端不存在、已关闭或会话已销毁。</exception>
    public IAsyncEnumerable<TerminalRetentionFrame> Retain(string sessionId, string id, CancellationToken signal = default)
    {
        OwnedSession? owner;
        lock (_gate)
        {
            _owners.TryGetValue(sessionId, out owner);
        }

        BrowserTerminal? terminal = null;
        if (owner is not null)
        {
            lock (owner.Gate)
            {
                owner.Terminals.TryGetValue(id, out terminal);
            }
        }

        if (terminal is null || owner!.Ledger.IsClosed(id) || owner.Lifetime.IsCancellationRequested)
        {
            throw new TerminalAdmission.UnavailableException("Terminal is closing or unavailable");
        }

        return terminal.Retain(signal);
    }

    /// <summary>
    /// 关闭一个身份使它不能再被创建，并杀掉它的进程范围；重复关闭成功。
    /// </summary>
    /// <param name="sessionId">会话身份。</param>
    /// <param name="id">终端身份。</param>
    /// <returns>provider 清理成功之后；失败时保留该终端以便重试。</returns>
    /// <remarks>
    /// <b>⚠️ 先标记关闭、再等"进行中的创建"。</b> 上游注释写明
    /// "create publishes the allocation before this wait settles; close owns it even if
    /// create then rejects"——所以顺序不能反：先 markClosed 挡住后续请求，
    /// 再等 pending 落地（它可能成功也可能失败），两种情况 close 都要负责清理。
    /// </remarks>
    public async Task CloseAsync(string sessionId, string id)
    {
        var owner = Owner(sessionId);
        owner.Ledger.MarkClosed(id);

        Task<BrowserTerminal>? pending;
        lock (owner.Gate)
        {
            owner.Pending.TryGetValue(id, out pending);
        }

        if (pending is not null)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 创建自己会报它的失败；close 仍然负责它已经分配出来的进程。
            }
        }

        BrowserTerminal? terminal;
        lock (owner.Gate)
        {
            owner.Terminals.TryGetValue(id, out terminal);
        }

        if (terminal is not null)
        {
            await terminal.CloseAsync().ConfigureAwait(false);
            lock (owner.Gate)
            {
                owner.Terminals.Remove(id);
            }

            owner.Ledger.Release(id);
            return;
        }

        TerminalAllocation? allocation;
        lock (owner.Gate)
        {
            owner.Allocations.TryGetValue(id, out allocation);
        }

        if (allocation is null) return;
        await allocation.Cleanup.Close().ConfigureAwait(false);
        lock (owner.Gate)
        {
            owner.Allocations.Remove(id);
        }

        owner.Ledger.Release(id);
    }

    /// <summary>重命名一个终端，不改它的 shell。</summary>
    /// <param name="sessionId">会话身份。</param>
    /// <param name="id">终端身份。</param>
    /// <param name="title">非空展示标题，最多 120 字符。</param>
    public void Rename(string sessionId, string id, string? title)
    {
        var normalized = TerminalAdmission.RequireTitle(title);
        var terminal = RequireTerminal(sessionId, id);
        terminal.Rename(normalized);
    }

    /// <summary>释放整个控制器（宿主级清理）。</summary>
    /// <returns>所有会话都收掉之后。</returns>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _lifetime.Cancel();
        string[] ids;
        lock (_gate)
        {
            ids = [.. _owners.Keys];
        }

        var failures = new List<Exception>();
        foreach (var id in ids)
        {
            OwnedSession? owner;
            lock (_gate)
            {
                _owners.TryGetValue(id, out owner);
            }

            if (owner is null) continue;
            try
            {
                await DisposeOwnerAsync(id, owner).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("Browser terminal cleanup failed", failures);
        }
    }

    private OwnedSession Owner(string sessionId)
    {
        lock (_gate)
        {
            if (_owners.TryGetValue(sessionId, out var existing)) return existing;

            var created = new OwnedSession(sessionId);
            _owners[sessionId] = created;
            return created;
        }
    }

    private async Task DisposeOwnerAsync(string sessionId, OwnedSession owner)
    {
        Task? cleanup;
        lock (owner.Gate)
        {
            if (owner.Cleanup is not null) return;
            owner.Cleanup = DisposeOwnerCoreAsync(sessionId, owner);
            cleanup = owner.Cleanup;
        }

        await cleanup.ConfigureAwait(false);
    }

    private async Task DisposeOwnerCoreAsync(string sessionId, OwnedSession owner)
    {
        owner.Lifetime.Cancel();
        try
        {
            // 先等进行中的创建（它们可能已经派出进程）。
            Task<BrowserTerminal>[] pending;
            lock (owner.Gate)
            {
                pending = [.. owner.Pending.Values];
            }

            if (pending.Length > 0)
            {
                await Task.WhenAll(pending.Select(static task => task.ContinueWith(
                    static _ => { },
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default))).ConfigureAwait(false);
            }

            List<Task> disposals = [];
            lock (owner.Gate)
            {
                disposals.AddRange(owner.Terminals.Values.Select(terminal => terminal.DisposeAsync().AsTask()));
                disposals.AddRange(owner.Allocations.Values.Select(entry => entry.Cleanup.DisposeAsync()));
            }

            var results = await Task.WhenAll(disposals.Select(static task => task.ContinueWith(
                static completed => completed.Exception?.GetBaseException(),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default))).ConfigureAwait(false);

            var errors = results.Where(static error => error is not null).ToArray();
            if (errors.Length > 0)
            {
                throw new AggregateException("Session terminal cleanup failed", errors!);
            }

            lock (owner.Gate)
            {
                owner.Terminals.Clear();
                owner.Allocations.Clear();
            }

            lock (_gate)
            {
                _owners.Remove(sessionId);
            }
        }
        catch (Exception)
        {
            lock (owner.Gate)
            {
                owner.Cleanup = null;
            }

            throw;
        }
    }

    private BrowserTerminal RequireTerminal(string sessionId, string id)
    {
        OwnedSession? owner;
        lock (_gate)
        {
            _owners.TryGetValue(sessionId, out owner);
        }

        BrowserTerminal? terminal = null;
        if (owner is not null)
        {
            lock (owner.Gate)
            {
                owner.Terminals.TryGetValue(id, out terminal);
            }
        }

        if (terminal is null)
        {
            throw new TerminalAdmission.UnavailableException("Terminal no longer exists in this Session");
        }

        owner!.Ledger.RequireOpen(id);
        return terminal;
    }

    private async Task<BrowserTerminal> SpawnAsync(
        OwnedSession owner,
        TerminalCreateRequest request,
        CancellationToken signal)
    {
        string cwd;
        TerminalShell shell;
        ISubprocessTerminalHandle handle;
        try
        {
            var directories = _ctx.Get<IWorkingDirectorySeam>(ToolRuntime.WorkingDirectoryServiceName)
                ?? throw new InvalidOperationException(
                    "The Session execution environment requires a working-directory provider");

            cwd = await directories.EnsureAsync(owner.SessionId, ToAbortSignal(signal)).ConfigureAwait(false);

            var candidate = request.ShellPath is null
                ? await _allocator.ResolveShellAsync(_config, signal).ConfigureAwait(false)
                : await _allocator.ResolveNamedShellAsync(request.ShellPath, _config, signal).ConfigureAwait(false);

            shell = candidate
                ?? throw new InvalidOperationException("Selected shell is not available in this execution environment");

            handle = await _allocator.AllocateAsync(
                new TerminalAllocationRequest(
                    [shell.Path, .. shell.Args],
                    cwd,
                    request.Cols,
                    request.Rows,
                    "xterm-256color",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["DSH_SESSION_ID"] = owner.SessionId },
                    _config.DisposeGraceMs),
                signal).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 分配阶段失败不占位（候选清理自己会做）。
            owner.Ledger.Abandon(request.Id);
            throw;
        }

        var info = new WebTerminalInfo(
            request.Id,
            shell.Name,
            shell,
            cwd,
            request.Cols,
            request.Rows,
            "running");

        try
        {
            if (signal.IsCancellationRequested) throw new OperationCanceledException(signal);
            return new BrowserTerminal(handle, info, _config.Scrollback, _config.MaxBufferedBytes);
        }
        catch (Exception error)
        {
            // 屏幕建不起来：把已分配的进程降级成"失败待清理"，留给显式 close。
            var cleanup = new TerminalRetention(
                new TerminalRetentionPolicy(
                    _config.UnattendedTimeoutMs,
                    _config.ActivityPollIntervalMs,
                    _config.CleanupRetryMs),
                () => handle.InspectActivityAsync(),
                async () =>
                {
                    owner.Ledger.MarkClosed(request.Id);
                    await handle.TerminateAsync().ConfigureAwait(false);
                    lock (owner.Gate)
                    {
                        owner.Allocations.Remove(request.Id);
                    }
                },
                cleanupError => _ctx.Logger.Error(new InvalidOperationException("Browser terminal allocation cleanup failed", cleanupError)));

            lock (owner.Gate)
            {
                owner.Allocations[request.Id] = new TerminalAllocation(
                    info with { State = "failed", Error = error.Message },
                    cleanup);
            }

            owner.Ledger.Fail(request.Id);
            try
            {
                await cleanup.Close().ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException("Terminal allocation cleanup failed", error, cleanupError);
            }

            throw;
        }
    }

    private static AbortSignal ToAbortSignal(CancellationToken signal)
    {
        // `IWorkingDirectorySeam` 吃的是本仓的 `AbortSignal`（不是 CancellationToken）。
        // 用一个中继控制器把 CancellationToken 的取消传过去；调用方持有它直到任务结束即可。
        var controller = new AbortController();
        if (signal.CanBeCanceled)
        {
            signal.Register(() => controller.Abort(new OperationCanceledException(signal)));
        }

        return controller.Signal;
    }

    private sealed class OwnedSession(string sessionId)
    {
        public string SessionId { get; } = sessionId;

        public CancellationTokenSource Lifetime { get; } = new();

        public OwnedSessionLedger Ledger { get; } = new();

        public object Gate { get; } = new();

        public Dictionary<string, BrowserTerminal> Terminals { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Task<BrowserTerminal>> Pending { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, TerminalAllocation> Allocations { get; } = new(StringComparer.Ordinal);

        public Task? Cleanup { get; set; }
    }

    private sealed record TerminalAllocation(WebTerminalInfo Info, TerminalRetention Cleanup);
}

/// <summary>一次 create 请求（上游 <c>TerminalCreateRequest</c>）。</summary>
/// <param name="Id">调用方生成的幂等身份。</param>
/// <param name="Cols">初始列数。</param>
/// <param name="Rows">初始行数。</param>
/// <param name="ShellPath">可选的指定 shell 路径；缺席时用配置或环境默认。</param>
public sealed record TerminalCreateRequest(string Id, int Cols, int Rows, string? ShellPath = null);

/// <summary>环境查询的返回（上游 <c>environment()</c> 的形状）。</summary>
/// <param name="Cwd">登录的当前目录。</param>
/// <param name="MaxInputBytes">单条输入的字节上限。</param>
/// <param name="MaxBufferedBytes">每个跟随者的队列字节上限。</param>
/// <param name="MaxCols">列数上限。</param>
/// <param name="MaxRows">行数上限。</param>
/// <param name="Scrollback">保留的历史行上限。</param>
public sealed record TerminalEnvironmentView(
    string Cwd,
    int MaxInputBytes,
    int MaxBufferedBytes,
    int MaxCols,
    int MaxRows,
    int Scrollback);

/// <summary>一次终端进程分配请求（上游 <c>spawnTerminal</c> 的入参）。</summary>
/// <param name="Argv">可执行文件与参数。</param>
/// <param name="Cwd">工作目录。</param>
/// <param name="Cols">列数。</param>
/// <param name="Rows">行数。</param>
/// <param name="TerminalType">终端类型串。</param>
/// <param name="Env">注入的环境变量。</param>
/// <param name="GraceMs">终止宽限期。</param>
public sealed record TerminalAllocationRequest(
    IReadOnlyList<string> Argv,
    string Cwd,
    int Cols,
    int Rows,
    string TerminalType,
    IReadOnlyDictionary<string, string> Env,
    int GraceMs);

/// <summary>
/// 终端进程分配器（上游 <c>subprocess.spawnTerminal</c> 与 shell 解析的本仓接缝）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这是一个注入面，不是实现。</b> 真 PTY 分配属于 <c>subprocess-local</c> 包
/// （分配终端进程、检查/信号前台进程组、会话静止，三者是一个深度原语）。
/// 本仓那一层还没落，所以控制器接这个接口；判据用桩替换它就能驱动整条生命周期。
/// 形状照抄上游 <c>spawnTerminal</c> 那一次调用的入参与 <c>resolveShell</c> 的返回。
/// </remarks>
public interface ITerminalProcessAllocator
{
    /// <summary>解析配置或环境默认的 shell。</summary>
    /// <param name="config">终端配置。</param>
    /// <param name="signal">取消。</param>
    /// <returns>已校验的 shell；解析不到返回 <see langword="null"/>。</returns>
    Task<TerminalShell?> ResolveShellAsync(TerminalConfig config, CancellationToken signal = default);

    /// <summary>在已发现的 shell 里按路径挑一个。</summary>
    /// <param name="shellPath">请求指定的路径。</param>
    /// <param name="config">终端配置。</param>
    /// <param name="signal">取消。</param>
    /// <returns>匹配的 shell；不可用返回 <see langword="null"/>。</returns>
    Task<TerminalShell?> ResolveNamedShellAsync(string shellPath, TerminalConfig config, CancellationToken signal = default);

    /// <summary>分配一个终端进程。</summary>
    /// <param name="request">分配参数。</param>
    /// <param name="signal">取消；取消时应当清理已分配的资源。</param>
    /// <returns>已分配的进程句柄。</returns>
    Task<ISubprocessTerminalHandle> AllocateAsync(TerminalAllocationRequest request, CancellationToken signal = default);
}
