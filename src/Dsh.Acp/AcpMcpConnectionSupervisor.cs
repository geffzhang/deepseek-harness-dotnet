namespace Dsh.Acp;

using System.Globalization;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Tools;
using ModelContextProtocol.Protocol;

/// <summary>首次连接尝试的结局（上游 <c>ConnectionOutcome</c>）。</summary>
/// <param name="Error">首连或初始工具同步失败时的异常；成功为 <see langword="null"/>。</param>
internal sealed record AcpMcpConnectionOutcome(Exception? Error);

/// <summary>
/// MCP 客户端连接监督器：持有当前世代的连接与工具注册、按重连策略做有界指数退避、
/// 串行化所有 <c>syncTools</c> 重同步，并响应 <c>tools/list_changed</c>（上游
/// <c>dsh-mcp-client/src/connection.ts::startConnection</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>§1085：把 §1084 的简化挂载替换成上游监督器本体。</b> 一次断线共享一份尝试预算
/// （连续失败 <c>maxAttempts</c> 次，延迟从 <c>initialDelayMs</c> 加倍到 <c>maxDelayMs</c>）；
/// 连接稳定超过 <c>maxDelayMs</c> 才关闭本轮断线并重置预算。预算耗尽即注销本服务全部工具
/// 并停止重试；只有卸载／重载插件才能恢复。首连成功后的工具重同步同样受世代的
/// "仍是当前"门保护，晚到的通知或失败世代不会污染新世代。
/// </para>
/// <para>
/// <b>重连与通知在本仓是异步并发的，所有共享状态经 <c>_gate</c>。</b>
/// <c>syncChain</c> 用尾随任务串联，任何一次同步失败只把异常交给其调用方报告，
/// 不会毒化后续同步或 <see cref="DisposeAsync"/>。每个同步任务都先让出调度再检查世代
/// （对应上游 <c>syncChain.then</c> 的微任务时序），因此"通知入队后立刻释放"不会先跑一次同步。
/// 重连延迟、时钟与关闭窗口是 <see cref="AcpMcpPluginOptions"/> 上的测试接缝。
/// </para>
/// <para>
/// <b>关闭屏障与上游同形：</b>失败的连接尝试由 SDK 在 <c>CreateAsync</c> 返回前释放传输；
/// 已连接世代关闭时等待 <see cref="AcpMcpConnection.DisposeAsync"/> 与客户端
/// <c>Completion</c>，超过 <see cref="AcpMcpPluginOptions.GenerationCloseTimeoutMs"/>
/// 视为未能确认关闭并停掉重连／报告不完整拆卸，避免重叠子进程。
/// </para>
/// </remarks>
internal sealed class AcpMcpConnectionSupervisor
{
    /// <summary>非当前世代关闭失败与卸载关闭失败的稳定诊断文案（上游 <c>incompleteDisposalMessage</c>）。</summary>
    private const string IncompleteDisposalMessage = "transport closure could not be confirmed during disposal — server shutdown may be incomplete";

    private readonly Context _ctx;
    private readonly AcpMcpClientConfig _config;
    private readonly AcpMcpResolvedReconnectPolicy _policy;
    private readonly AcpMcpPluginOptions _options;
    private readonly ToolRuntime _tools;
    private readonly string _label;
    private readonly AcpMcpToolBridgeOptions _bridgeOptions;
    private readonly AcpMcpToolBridgeOptions _startupBridgeOptions;
    private readonly TimeProvider _timeProvider;

    private readonly object _gate = new();
    private readonly TaskCompletionSource<AcpMcpConnectionOutcome> _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private GenerationAttempt? _current;
    private Task _syncChain = Task.CompletedTask;
    private Dictionary<string, Action> _disposers = new(StringComparer.Ordinal);
    private string _serverInstructions = string.Empty;
    private long? _connectedAt;
    private int _failedAttempts;
    private Exception? _firstAttemptError;
    private CancellationTokenSource? _reconnectCts;
    private Task _settling = Task.CompletedTask;
    private Task? _disposeTask;
    private bool _disposed;

    /// <summary>构造并立即启动首次连接尝试（与上游 <c>startConnection</c> 同形）。</summary>
    public AcpMcpConnectionSupervisor(
        Context ctx,
        AcpMcpClientConfig config,
        AcpMcpResolvedReconnectPolicy policy,
        AcpMcpPluginOptions options,
        ToolRuntime tools)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(tools);

        _ctx = ctx;
        _config = config;
        _policy = policy;
        _options = options;
        _tools = tools;
        _label = $"mcp-client({config.ServerName})";
        _timeProvider = options.TimeProvider ?? TimeProvider.System;
        _bridgeOptions = new AcpMcpToolBridgeOptions
        {
            ServerName = config.ServerName,
            ToolCallTimeoutMs = config.ToolCallTimeoutMs,
            ImageAdmission = options.ImageAdmission,
            RegistrationFailure = AcpMcpRegistrationFailure.Contain,
        };
        // 初始同步在 failOnStartupError 时按 throw 处置注册冲突，让冲突进启动失败路径；
        // 后续重同步与重连同步一律 contain。
        _startupBridgeOptions = config.FailOnStartupError
            ? _bridgeOptions with { RegistrationFailure = AcpMcpRegistrationFailure.Throw }
            : _bridgeOptions;
        Resources = new SupervisorResourceProvider(this);

        lock (_gate)
        {
            var attempt = new GenerationAttempt();
            _current = attempt;
            _settling = ConnectGenerationAsync(attempt, startup: true);
        }
    }

    /// <summary>
    /// 当前连接世代上的资源访问面（上游 <c>connection.resources</c> 的等价物）；
    /// 每次请求读取当时已发布的世代，断线或未连接时前置拒绝。
    /// </summary>
    public AcpMcpResourceProvider Resources { get; }

    /// <summary>首次连接尝试的结局；不会因连接／同步失败而拒绝。</summary>
    public Task<AcpMcpConnectionOutcome> Ready => _ready.Task;

    /// <summary>
    /// 最近一次成功连接的归属指令快照；断线、预算耗尽或释放后为空串
    /// （上游 <c>ServerContext.instructions()</c>）。
    /// </summary>
    public string Instructions
    {
        get
        {
            lock (_gate)
            {
                return _serverInstructions;
            }
        }
    }

    /// <summary>
    /// 停掉重连、关闭当前世代、等在途尝试与同步链静默，再注销本服务仍登记的工具。
    /// 重复调用返回同一个完成。
    /// </summary>
    /// <returns>释放完成。</returns>
    public Task DisposeAsync()
    {
        lock (_gate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return _disposeTask;
        }
    }

    private async Task DisposeCoreAsync()
    {
        GenerationAttempt? current;
        CancellationTokenSource? reconnectCts;
        lock (_gate)
        {
            _disposed = true;
            _serverInstructions = string.Empty;
            reconnectCts = _reconnectCts;
            _reconnectCts = null;
            current = _current;
            _current = null;
            _connectedAt = null;
        }

        CancelQuietly(reconnectCts);
        if (current is not null)
        {
            CancelQuietly(current.Cts);
            if (current.Connection is not null)
            {
                var closed = await CloseGenerationAsync(current).ConfigureAwait(false);
                if (!closed)
                {
                    _ctx.Logger.Log(LogLevel.Error, $"{_label}: {IncompleteDisposalMessage}");
                }
            }
        }

        // 先等在途尝试（其中可能包含初始同步），再等同步链尾，最后注销 disposers：
        // 晚到的同步换代也会先落进 _disposers 再被这里清掉，不会留下工具。
        await _settling.ConfigureAwait(false);
        await _syncChain.ConfigureAwait(false);
        DisposeAllDisposers();
        lock (_gate)
        {
            _serverInstructions = string.Empty;
        }
    }

    private async Task ConnectGenerationAsync(GenerationAttempt attempt, bool startup)
    {
        // 离开启动方的锁再碰共享状态：调用方在 _gate 内原子地登记 _current 与 _settling。
        await Task.Yield();
        try
        {
            await ConnectGenerationCoreAsync(attempt, startup).ConfigureAwait(false);
        }
        finally
        {
            if (startup)
            {
                CompleteReady(attempt);
            }
        }
    }

    private void CompleteReady(GenerationAttempt attempt)
    {
        bool connected;
        Exception? error;
        lock (_gate)
        {
            connected = attempt.Connected && ReferenceEquals(_current, attempt) && !_disposed;
            error = _firstAttemptError;
        }

        _ready.TrySetResult(connected
            ? new AcpMcpConnectionOutcome(null)
            : new AcpMcpConnectionOutcome(
                error ?? new InvalidOperationException($"{_label}: initial connection failed")));
    }

    private async Task ConnectGenerationCoreAsync(GenerationAttempt attempt, bool startup)
    {
        AcpMcpConnection? connection;
        try
        {
            connection = await AcpMcpClient.ConnectAsync(
                _config,
                _options.TransportFactory,
                attempt.Cts.Token,
                () => OnToolsListChanged(attempt)).ConfigureAwait(false);
            attempt.Connection = connection;

            if (connection.Client.Completion.IsCompleted)
            {
                MarkSettled(attempt);
                GenerationDown(attempt);
                return;
            }

            if (!IsCurrent(attempt))
            {
                if (!await CloseGenerationAsync(attempt).ConfigureAwait(false))
                {
                    _ctx.Logger.Log(LogLevel.Error, $"{_label}: {IncompleteDisposalMessage}");
                }

                return;
            }

            // 连接成功后立即挂完成监听：传输在同步期间或之后关闭都能触发 generationDown。
            _ = WatchCompletionAsync(attempt, connection);

            bool pendingRefresh;
            lock (_gate)
            {
                pendingRefresh = attempt.PendingRefresh;
                attempt.PendingRefresh = false;
            }

            if (pendingRefresh)
            {
                // 连接握手期间到达的 list_changed 通知按普通重同步（contain）排在前面，
                // 不消耗当前尝试的严格启动语义。
                _ = RefreshToolsAsync(attempt);
            }

            var syncOptions = startup ? _startupBridgeOptions : _bridgeOptions;
            await EnqueueSyncAsync(attempt, syncOptions).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                _firstAttemptError ??= error;
            }

            // 释放已清空当前世代归属，所以只有仍存活的监督器报告尝试失败。
            if (IsCurrent(attempt))
            {
                _ctx.Logger.Log(LogLevel.Warning, $"{_label}: connection attempt failed: {error}");
            }

            var quiesced = await CloseGenerationAsync(attempt).ConfigureAwait(false);
            MarkSettled(attempt);
            SettleFailedGeneration(attempt, quiesced);
            return;
        }

        // 成功路径在校验关闭信号与发布连接状态之间不能放行关闭回调插进来：
        // 上游单线程下这段是同步的，本仓用 _gate 守住同一原子性。
        bool closeObserved;
        bool connectedPublished = false;
        int failedAttempts = 0;
        lock (_gate)
        {
            attempt.Settled = true;
            closeObserved = connection!.Client.Completion.IsCompleted;
            if (!closeObserved && !_disposed && ReferenceEquals(_current, attempt))
            {
                _serverInstructions = connection.Instructions;
                _connectedAt = NowMs();
                attempt.Connected = true;
                failedAttempts = _failedAttempts;
                connectedPublished = true;
            }
        }

        if (closeObserved)
        {
            GenerationDown(attempt);
            return;
        }

        if (!connectedPublished)
        {
            return;
        }

        if (failedAttempts > 0)
        {
            _ctx.Logger.Log(
                LogLevel.Information,
                $"{_label}: reconnected and re-synced tools (attempt {failedAttempts}/{_policy.MaxAttempts})");
        }
    }

    private async Task WatchCompletionAsync(GenerationAttempt attempt, AcpMcpConnection connection)
    {
        try
        {
            _ = await connection.Client.Completion.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Completion 按 SDK 契约总是成功完成；防御性吞掉观察异常，只按"已关闭"处理。
        }

        bool settledCurrent;
        lock (_gate)
        {
            settledCurrent = attempt.Settled && ReferenceEquals(_current, attempt) && !_disposed;
        }

        if (settledCurrent)
        {
            GenerationDown(attempt);
        }
    }

    private void OnToolsListChanged(GenerationAttempt attempt)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_current, attempt))
            {
                return;
            }

            if (attempt.Connection is null)
            {
                // 握手尚未交回连接：记下待办，连接建立后按普通重同步入队。
                attempt.PendingRefresh = true;
                return;
            }
        }

        _ = RefreshToolsAsync(attempt);
    }

    private async Task RefreshToolsAsync(GenerationAttempt attempt)
    {
        if (!IsCurrent(attempt))
        {
            return;
        }

        _ctx.Logger.Log(LogLevel.Information, $"{_label}: tool list changed, re-syncing");
        try
        {
            await EnqueueSyncAsync(attempt, _bridgeOptions).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (!IsDisposed())
            {
                _ctx.Logger.Log(LogLevel.Error, $"{_label}: tool re-sync failed: {error}");
            }
        }
    }

    private Task EnqueueSyncAsync(GenerationAttempt attempt, AcpMcpToolBridgeOptions syncOptions)
    {
        lock (_gate)
        {
            var previous = _syncChain;
            var run = ExecuteSyncAsync(previous, attempt, syncOptions);
            // 链尾吞掉异常，失败只归本次调用的 run 报告。ExecuteSyncAsync 先 Task.Yield()，
            // 因此 run 一定是未完成任务，链的推进只发生在其后。
            _syncChain = run.ContinueWith(
                static task => { _ = task.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return run;
        }
    }

    private async Task ExecuteSyncAsync(
        Task previous,
        GenerationAttempt attempt,
        AcpMcpToolBridgeOptions syncOptions)
    {
        // 与上游 syncChain.then(...) 一致：让出一次调度再检查世代，入队后立刻卸载/换代
        // 的通知重同步因此被丢弃而不是抢先跑一轮。
        await Task.Yield();
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 链尾已吞；这里只是等待前一次同步结束。
        }

        if (!IsCurrent(attempt))
        {
            return;
        }

        IReadOnlyDictionary<string, Action> previousDisposers;
        lock (_gate)
        {
            previousDisposers = _disposers;
        }

        var registered = await AcpMcpToolBridge.SyncToolsAsync(
            attempt.Connection!,
            _tools,
            _ctx,
            syncOptions,
            previousDisposers).ConfigureAwait(false);
        lock (_gate)
        {
            _disposers = new Dictionary<string, Action>(registered, StringComparer.Ordinal);
        }
    }

    private void GenerationDown(GenerationAttempt attempt)
    {
        AcpMcpConnection? connection;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_current, attempt))
            {
                return;
            }

            _current = null;
            connection = attempt.Connection;
        }

        ScheduleReconnect();
        if (connection is not null)
        {
            // 关闭信号已经到达；补一次异步释放收掉会话资源。
            _ = DisposeQuietlyAsync(connection);
        }
    }

    private void SettleFailedGeneration(GenerationAttempt attempt, bool quiesced)
    {
        if (!IsCurrent(attempt))
        {
            return;
        }

        if (!quiesced)
        {
            lock (_gate)
            {
                _current = null;
            }

            _ctx.Logger.Log(
                LogLevel.Error,
                $"{_label}: failed generation could not confirm transport closure — reconnect stopped to avoid overlapping server processes; reload the plugin or restart the Host to retry");
            return;
        }

        GenerationDown(attempt);
    }

    private void ScheduleReconnect()
    {
        bool lost;
        bool enabled = _policy.Enabled;
        bool giveUp = false;
        int delayMs = 0;
        int attemptNumber = 0;
        int maxAttempts = _policy.MaxAttempts;
        CancellationTokenSource? timerCts = null;

        lock (_gate)
        {
            lost = _connectedAt is not null;
            if (!enabled)
            {
                // 关闭了重连：保持现状（已注册工具直到卸载才注销），只报告人工恢复文案。
            }
            else
            {
                // 连上后稳定超过退避上限（最长等待间距）即视为旧断线结束，重开预算。
                if (_connectedAt is { } connectedAt && NowMs() - connectedAt >= _policy.MaxDelayMs)
                {
                    _failedAttempts = 0;
                }

                _connectedAt = null;
                _failedAttempts += 1;
                attemptNumber = _failedAttempts;
                if (_failedAttempts > _policy.MaxAttempts)
                {
                    giveUp = true;
                    EnqueueGiveUpCleanupLocked();
                }
                else
                {
                    delayMs = (int)Math.Min(
                        (double)_policy.MaxDelayMs,
                        _policy.InitialDelayMs * Math.Pow(2, _failedAttempts - 1));
                    timerCts = new CancellationTokenSource();
                    _reconnectCts = timerCts;
                }
            }
        }

        if (!enabled)
        {
            var message = lost
                ? "connection lost and reconnect is disabled — registered tools will fail until an HMR reload or Host restart"
                : "connection failed and reconnect is disabled — no tools were registered; reload the plugin or restart the Host to connect";
            _ctx.Logger.Log(LogLevel.Error, $"{_label}: {message}");
            return;
        }

        if (giveUp)
        {
            _ctx.Logger.Log(
                LogLevel.Error,
                $"{_label}: giving up after {maxAttempts} consecutive failed reconnect attempts — tools unregistered; reload the plugin or restart the Host to reconnect");
            return;
        }

        var action = lost ? "connection lost; reconnecting" : "connection failed; retrying";
        _ctx.Logger.Log(
            LogLevel.Warning,
            $"{_label}: {action} in {delayMs}ms (attempt {attemptNumber}/{maxAttempts})");
        ScheduleReconnectTimer(delayMs, timerCts!);
    }

    private void EnqueueGiveUpCleanupLocked()
    {
        var previous = _syncChain;
        _syncChain = GiveUpCleanupAsync(previous);
    }

    private async Task GiveUpCleanupAsync(Task previous)
    {
        // 与上游一样把清场排到同步链尾：在途重同步先落定，再把它发布的工具也清掉。
        await Task.Yield();
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 前一次同步失败由调用方报告；这里只负责排在它之后清场。
        }

        DisposeAllDisposers();
        lock (_gate)
        {
            _serverInstructions = string.Empty;
        }
    }

    private void ScheduleReconnectTimer(int delayMs, CancellationTokenSource cts)
    {
        Task delay;
        try
        {
            delay = _options.ReconnectDelay?.Invoke(delayMs, cts.Token)
                ?? Task.Delay(delayMs, cts.Token);
        }
        catch (Exception)
        {
            CancelQuietly(cts);
            return;
        }

        _ = RunReconnectAsync(delay, cts);
    }

    private async Task RunReconnectAsync(Task delay, CancellationTokenSource cts)
    {
        try
        {
            await delay.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_reconnectCts, cts))
            {
                return;
            }

            _reconnectCts = null;
            var attempt = new GenerationAttempt();
            _current = attempt;
            _settling = ConnectGenerationAsync(attempt, startup: false);
        }
    }

    private async Task<bool> CloseGenerationAsync(GenerationAttempt attempt)
    {
        var connection = attempt.Connection;
        if (connection is null)
        {
            // 尚未交回连接（握手前失败）：取消尝试即可，没有已附着的传输要等关闭信号。
            CancelQuietly(attempt.Cts);
            return true;
        }

        var timeout = TimeSpan.FromMilliseconds(Math.Max(1, _options.GenerationCloseTimeoutMs));
        try
        {
            await connection.DisposeAsync().AsTask().WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (Exception)
        {
            // 上游：attached 世代 close 抛错后仍继续等待关闭信号，不立即判失败。
        }

        if (connection.Client.Completion.IsCompleted)
        {
            return true;
        }

        try
        {
            _ = await connection.Client.Completion.WaitAsync(timeout).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (Exception)
        {
            return connection.Client.Completion.IsCompleted;
        }
    }

    private static async Task DisposeQuietlyAsync(AcpMcpConnection connection)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 关停路径失败不改变已建立的"连接已断"事实。
        }
    }

    private void DisposeAllDisposers()
    {
        Dictionary<string, Action> snapshot;
        lock (_gate)
        {
            snapshot = _disposers;
            _disposers = new Dictionary<string, Action>(StringComparer.Ordinal);
        }

        foreach (var dispose in snapshot.Values)
        {
            try
            {
                dispose();
            }
            catch (Exception)
            {
                // 注销失败不能让其余工具与释放路径卡住。
            }
        }
    }

    private void MarkSettled(GenerationAttempt attempt)
    {
        lock (_gate)
        {
            attempt.Settled = true;
        }
    }

    private bool IsCurrent(GenerationAttempt attempt)
    {
        lock (_gate)
        {
            return !_disposed && ReferenceEquals(_current, attempt);
        }
    }

    private bool IsDisposed()
    {
        lock (_gate)
        {
            return _disposed;
        }
    }

    private long NowMs() => _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经释放的取消源不再处理。
        }
    }

    /// <summary>
    /// 在当前已发布世代上执行一次资源请求（上游 <see cref="AcpMcpResourceProvider"/> 的
    /// <c>connection.resources.request</c>）。
    /// </summary>
    /// <remarks>
    /// <b>未连接或断线先拒绝。</b> 上游读 <c>client</c> 与 <c>connectedAt</c>：世代对象在，
    /// 但还没发布（握手／同步中）、已断线或已释放都算 <c>server is disconnected</c>，
    /// 不把请求发进一个半开连接。超时沿 <see cref="AcpMcpClientConfig.ToolCallTimeoutMs"/>
    /// 包一层链接取消，调用方自己的信号先中止时保留 <see cref="OperationCanceledException"/>。
    /// </remarks>
    private async Task<object?> RequestResourceAsync(
        AcpMcpResourceRequest request,
        ToolExecution exec)
    {
        AcpMcpConnection? connection;
        lock (_gate)
        {
            connection = !_disposed && _connectedAt is not null ? _current?.Connection : null;
        }

        if (connection is null)
        {
            throw new InvalidOperationException($"{_label}: server is disconnected");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(exec.Signal.Token);
        timeoutCts.CancelAfter(Math.Max(0, _config.ToolCallTimeoutMs));
        try
        {
            var token = timeoutCts.Token;
            switch (request)
            {
                case AcpMcpResourceRequest.ListResources list:
                {
                    var result = await connection.Client.ListResourcesAsync(
                        new ListResourcesRequestParams { Cursor = list.Cursor },
                        token).ConfigureAwait(false);
                    return ListResourcesJson(result);
                }

                case AcpMcpResourceRequest.ListResourceTemplates templates:
                {
                    var result = await connection.Client.ListResourceTemplatesAsync(
                        new ListResourceTemplatesRequestParams { Cursor = templates.Cursor },
                        token).ConfigureAwait(false);
                    return ListResourceTemplatesJson(result);
                }

                case AcpMcpResourceRequest.ReadResource read:
                {
                    var result = await connection.Client.ReadResourceAsync(
                        new ReadResourceRequestParams { Uri = read.Uri },
                        token).ConfigureAwait(false);
                    return ReadResourceJson(result);
                }

                default:
                    throw new InvalidOperationException("unknown MCP resource request case");
            }
        }
        catch (OperationCanceledException) when (!exec.Signal.IsAborted)
        {
            throw new TimeoutException(
                $"{_label}: resource request timed out after {_config.ToolCallTimeoutMs}ms");
        }
    }

    private static Dictionary<string, object?> ListResourcesJson(ListResourcesResult result)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["resources"] = result.Resources is null
                ? new List<object?>()
                : new List<object?>(result.Resources.Select(ResourceJson)),
        };
        AddPaginatedFields(json, result.NextCursor, result.Meta, result.ResultType, result.TimeToLive, result.CacheScope);
        return json;
    }

    private static Dictionary<string, object?> ListResourceTemplatesJson(ListResourceTemplatesResult result)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["resourceTemplates"] = result.ResourceTemplates is null
                ? new List<object?>()
                : new List<object?>(result.ResourceTemplates.Select(ResourceTemplateJson)),
        };
        AddPaginatedFields(json, result.NextCursor, result.Meta, result.ResultType, result.TimeToLive, result.CacheScope);
        return json;
    }

    private static Dictionary<string, object?> ReadResourceJson(ReadResourceResult result)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["contents"] = result.Contents is null
                ? new List<object?>()
                : new List<object?>(result.Contents.Select(ResourceContentsJson)),
        };
        AddPaginatedFields(json, nextCursor: null, result.Meta, result.ResultType, result.TimeToLive, result.CacheScope);
        return json;
    }

    private static void AddPaginatedFields(
        Dictionary<string, object?> json,
        string? nextCursor,
        JsonObject? meta,
        string? resultType,
        TimeSpan? timeToLive,
        CacheScope? cacheScope)
    {
        if (timeToLive is { } ttl)
        {
            json["ttlMs"] = (long)ttl.TotalMilliseconds;
        }

        if (cacheScope is { } scope)
        {
            json["cacheScope"] = scope == CacheScope.Public ? "public" : "private";
        }

        if (nextCursor is not null)
        {
            json["nextCursor"] = nextCursor;
        }

        if (meta is not null)
        {
            json["_meta"] = JsonNodes.From(meta);
        }

        if (resultType is not null)
        {
            json["resultType"] = resultType;
        }
    }

    private static Dictionary<string, object?> ResourceJson(Resource resource)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal);
        AddOptionalString(json, "name", resource.Name);
        AddOptionalString(json, "title", resource.Title);
        AddOptionalString(json, "uri", resource.Uri);
        AddOptionalString(json, "description", resource.Description);
        AddOptionalString(json, "mimeType", resource.MimeType);
        if (resource.Annotations is { } annotations)
        {
            json["annotations"] = AnnotationsJson(annotations);
        }

        if (resource.Size is { } size)
        {
            json["size"] = size;
        }

        if (resource.Icons is { } icons)
        {
            json["icons"] = new List<object?>(icons.Select(IconJson));
        }

        if (resource.Meta is not null)
        {
            json["_meta"] = JsonNodes.From(resource.Meta);
        }

        return json;
    }

    private static Dictionary<string, object?> ResourceTemplateJson(ResourceTemplate template)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal);
        AddOptionalString(json, "name", template.Name);
        AddOptionalString(json, "title", template.Title);
        AddOptionalString(json, "uriTemplate", template.UriTemplate);
        AddOptionalString(json, "description", template.Description);
        AddOptionalString(json, "mimeType", template.MimeType);
        if (template.Annotations is { } annotations)
        {
            json["annotations"] = AnnotationsJson(annotations);
        }

        if (template.Icons is { } icons)
        {
            json["icons"] = new List<object?>(icons.Select(IconJson));
        }

        if (template.Meta is not null)
        {
            json["_meta"] = JsonNodes.From(template.Meta);
        }

        return json;
    }

    internal static Dictionary<string, object?> ResourceContentsJson(ResourceContents contents)
    {
        // 线上顺序与协议对象一致：uri、mimeType，然后才是 text／blob 与 _meta。
        var json = new Dictionary<string, object?>(StringComparer.Ordinal);
        AddOptionalString(json, "uri", contents.Uri);
        AddOptionalString(json, "mimeType", contents.MimeType);
        switch (contents)
        {
            case TextResourceContents text:
                AddOptionalString(json, "text", text.Text);
                break;

            case BlobResourceContents blob:
                // ⚠️ 官方 C# SDK 2.5.0 的多态转换器把 BlobResourceContents.Blob 直接写成
                // 原始字节字符串；协议线与上游 TS 客户端认的是 base64 ⇒ 这里按协议输出 base64。
                json["blob"] = Convert.ToBase64String(blob.Blob.Span);
                break;
        }

        if (contents.Meta is not null)
        {
            json["_meta"] = JsonNodes.From(contents.Meta);
        }

        return json;
    }

    private static Dictionary<string, object?> AnnotationsJson(Annotations annotations)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (annotations.Audience is { } audience)
        {
            json["audience"] = new List<object?>(
                audience.Select(static role => (object?)(role == Role.User ? "user" : "assistant")));
        }

        if (annotations.Priority is { } priority)
        {
            json["priority"] = (double)priority;
        }

        if (annotations.LastModified is { } lastModified)
        {
            json["lastModified"] = lastModified.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
                CultureInfo.InvariantCulture);
        }

        return json;
    }

    private static Dictionary<string, object?> IconJson(Icon icon)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal);
        AddOptionalString(json, "src", icon.Source);
        AddOptionalString(json, "mimeType", icon.MimeType);
        if (icon.Sizes is { } sizes)
        {
            json["sizes"] = new List<object?>(sizes.Select(static size => (object?)size));
        }

        AddOptionalString(json, "theme", icon.Theme);
        return json;
    }

    private static void AddOptionalString(
        Dictionary<string, object?> json,
        string name,
        string? value)
    {
        if (value is not null)
        {
            json[name] = value;
        }
    }

    private sealed class SupervisorResourceProvider(AcpMcpConnectionSupervisor supervisor)
        : AcpMcpResourceProvider
    {
        public Task<object?> RequestAsync(AcpMcpResourceRequest request, ToolExecution exec) =>
            supervisor.RequestResourceAsync(request, exec);
    }

    private sealed class GenerationAttempt
    {
        public CancellationTokenSource Cts { get; } = new();

        public AcpMcpConnection? Connection { get; set; }

        public bool Settled { get; set; }

        public bool Connected { get; set; }

        public bool PendingRefresh { get; set; }
    }
}
