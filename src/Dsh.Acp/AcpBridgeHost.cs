namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Sdk.Protocol;
using Dsh.Session;

/// <summary>
/// ACP 桥的同步装配入口：输入字节流 → 分派 → handler → 输出帧。
/// </summary>
/// <remarks>
/// 这一步只把已落地的零件按上游注册顺序接起来，不新增业务能力：
/// auth / initialize / new / list / close / prompt / cancel 仍是各自已标明的边界。
/// 宿主若需要进程级 stdio，自己提供 <see cref="IJsonRpcInput"/> 与
/// <see cref="IJsonRpcOutput"/> 的实现；本类不碰 Console。
/// </remarks>
public sealed class AcpBridgeHost : IDisposable, IAsyncDisposable
{
    private sealed record AutonomousCancellation(Action<string>? Callback);

    private static readonly TimeSpan DisposeDrainTimeout = TimeSpan.FromSeconds(5);

    private readonly AcpBridgeLifecycle _lifecycle = new();
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    private readonly Func<string, Task>? _sessionDisposer;
    private readonly Func<IReadOnlyList<string>, Task>? _descendantDrainer;
    private readonly Func<Task>? _deliveryDrainer;
    private readonly AcpBridgeHandlers.Registration _registration;

    /// <summary>与帧层一致：不做 ASCII 转义。</summary>
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>会话注册表。</summary>
    public AcpSessionRegistry Sessions { get; } = new();

    /// <summary>handler 表。</summary>
    public AcpHandlerTable Handlers { get; } = new();

    /// <summary>JSON-RPC 分派端。</summary>
    public AcpJsonRpcDispatcher Dispatcher { get; }

    /// <summary>NDJSON 输入桥。</summary>
    public AcpStdioBridge InputBridge { get; }

    /// <summary>拓扑变化时的配置选项发布器；没有配置工厂时为 null。</summary>
    public AcpConfigCatalogPublisher? ConfigCatalog { get; }

    /// <summary>桥是否已经进入卸载；卸载中不再接受新请求。</summary>
    public bool IsDisposed => _lifecycle.IsDisposed;

    /// <summary>整桥卸载时收集的会话 teardown 失败；没有失败时为无消息。</summary>
    public AcpTeardownFailureOutcome TeardownOutcome { get; private set; } = new(0, null);

    /// <summary>
    /// 整桥卸载时 continuable subagent 排空失败的告警文案；没有失败时为 null。
    /// 与 <see cref="TeardownOutcome"/> 分开，避免把 descendant 失败算作 owned 会话失败。
    /// </summary>
    public string? SubagentDrainWarning { get; private set; }

    /// <summary>
    /// 整桥卸载时异步助手投递排空失败的告警文案；没有失败时为 null。
    /// 与 <see cref="SubagentDrainWarning"/> 分离：投递失败不并入会话 teardown 失败。
    /// </summary>
    public string? DeliveryDrainWarning { get; private set; }

    /// <summary>装配一座桥并开始收输入。</summary>
    public AcpBridgeHost(
        IJsonRpcInput input,
        IJsonRpcOutput output,
        bool imagePromptEnabled = false,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        AcpPromptExecutor? promptExecutor = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, string>? realPath = null,
        AcpAdmissionServices? admissionServices = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
        Func<ModelSelection, string?>? personaRenderer = null,
        Func<string, Task>? sessionDisposer = null,
        Func<IReadOnlyList<string>, Task>? descendantDrainer = null,
        Func<Task>? deliveryDrainer = null,
        int sessionListPageSize = AcpSessionList.DefaultPageSize,
        Func<string, EpochHeader?>? loggedRequestHeader = null,
        Action<string>? idleCancellation = null,
        AcpClientRequestChannel? clientRequests = null,
        AcpPromptErrorRegistry? promptErrors = null,
        AcpCancelCompletionRegistry? cancelCompletions = null,
        Func<string, bool>? agentIdle = null,
        AcpClaimedTurnRegistry? claimedTurns = null,
        AcpOutputFailureRegistry? outputFailures = null,
        Func<string, Task>? settleDrainer = null,
        AcpAgentCreator? agentCreator = null,
        AcpAgentResumer? agentResumer = null,
        Dsh.AgentLoop.AgentOptions? agentOptions = null,
        Func<string, CancellationToken, Task<AcpPersistedHeader?>>? persistedHeaderStat = null,
        Func<CancellationToken, Task<IReadOnlyList<AcpPersistedHeader>>>? persistedHeaderList = null,
        AcpOutputTail? outputTail = null,
        Func<string, Task>? agentWhenIdle = null,
        Func<string, IAgent?>? agentOf = null,
        AcpPendingSelectionRegistry? pendingSelections = null)
        : this(
            input, output, new AutonomousCancellation(idleCancellation), imagePromptEnabled,
            configOptionsFactory, modelControlFactory, promptExecutor, closeFlusher, realPath,
            admissionServices, isLiveElsewhere, mcpMounter, personaRenderer, sessionDisposer,
            descendantDrainer, deliveryDrainer, sessionListPageSize, loggedRequestHeader,
            clientRequests, promptErrors, cancelCompletions, agentIdle, claimedTurns,
            outputFailures, settleDrainer, agentCreator, agentResumer, agentOptions,
            persistedHeaderStat, persistedHeaderList, outputTail, agentWhenIdle, agentOf,
            pendingSelections)
    {
    }

    /// <summary>装配桥并接入会话级自主工作取消。</summary>
    public AcpBridgeHost(
        IJsonRpcInput input,
        IJsonRpcOutput output,
        Action<string> cancelAutonomousWork,
        bool imagePromptEnabled = false,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        AcpPromptExecutor? promptExecutor = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, string>? realPath = null,
        AcpAdmissionServices? admissionServices = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
        Func<ModelSelection, string?>? personaRenderer = null,
        Func<string, Task>? sessionDisposer = null,
        Func<IReadOnlyList<string>, Task>? descendantDrainer = null,
        Func<Task>? deliveryDrainer = null,
        int sessionListPageSize = AcpSessionList.DefaultPageSize,
        Func<string, EpochHeader?>? loggedRequestHeader = null,
        AcpClientRequestChannel? clientRequests = null,
        AcpPromptErrorRegistry? promptErrors = null,
        AcpCancelCompletionRegistry? cancelCompletions = null,
        Func<string, bool>? agentIdle = null,
        AcpClaimedTurnRegistry? claimedTurns = null,
        AcpOutputFailureRegistry? outputFailures = null,
        Func<string, Task>? settleDrainer = null,
        AcpAgentCreator? agentCreator = null,
        AcpAgentResumer? agentResumer = null,
        Dsh.AgentLoop.AgentOptions? agentOptions = null,
        Func<string, CancellationToken, Task<AcpPersistedHeader?>>? persistedHeaderStat = null,
        Func<CancellationToken, Task<IReadOnlyList<AcpPersistedHeader>>>? persistedHeaderList = null,
        AcpOutputTail? outputTail = null,
        Func<string, Task>? agentWhenIdle = null,
        Func<string, IAgent?>? agentOf = null,
        AcpPendingSelectionRegistry? pendingSelections = null)
        : this(
            input, output,
            new AutonomousCancellation(cancelAutonomousWork
                ?? throw new ArgumentNullException(nameof(cancelAutonomousWork))),
            imagePromptEnabled, configOptionsFactory, modelControlFactory, promptExecutor,
            closeFlusher, realPath, admissionServices, isLiveElsewhere, mcpMounter, personaRenderer,
            sessionDisposer, descendantDrainer, deliveryDrainer, sessionListPageSize, loggedRequestHeader,
            clientRequests, promptErrors, cancelCompletions, agentIdle, claimedTurns,
            outputFailures, settleDrainer, agentCreator, agentResumer, agentOptions,
            persistedHeaderStat, persistedHeaderList, outputTail, agentWhenIdle, agentOf,
            pendingSelections)
    {
    }

    private AcpBridgeHost(
        IJsonRpcInput input,
        IJsonRpcOutput output,
        AutonomousCancellation cancellation,
        bool imagePromptEnabled,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory,
        Func<string, AcpModelControl>? modelControlFactory,
        AcpPromptExecutor? promptExecutor,
        Func<string, Task>? closeFlusher,
        Func<string, string>? realPath,
        AcpAdmissionServices? admissionServices,
        Func<string, bool>? isLiveElsewhere,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter,
        Func<ModelSelection, string?>? personaRenderer,
        Func<string, Task>? sessionDisposer,
        Func<IReadOnlyList<string>, Task>? descendantDrainer,
        Func<Task>? deliveryDrainer,
        int sessionListPageSize,
        Func<string, EpochHeader?>? loggedRequestHeader,
        AcpClientRequestChannel? clientRequests,
        AcpPromptErrorRegistry? promptErrors,
        AcpCancelCompletionRegistry? cancelCompletions,
        Func<string, bool>? agentIdle,
        AcpClaimedTurnRegistry? claimedTurns,
        AcpOutputFailureRegistry? outputFailures,
        Func<string, Task>? settleDrainer,
        AcpAgentCreator? agentCreator,
        AcpAgentResumer? agentResumer,
        Dsh.AgentLoop.AgentOptions? agentOptions,
        Func<string, CancellationToken, Task<AcpPersistedHeader?>>? persistedHeaderStat,
        Func<CancellationToken, Task<IReadOnlyList<AcpPersistedHeader>>>? persistedHeaderList,
        AcpOutputTail? outputTail,
        Func<string, Task>? agentWhenIdle,
        Func<string, IAgent?>? agentOf,
        AcpPendingSelectionRegistry? pendingSelections)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(cancellation);
        Action<string, JsonObject> sessionUpdateSink = (sessionId, update) =>
        {
            var frame = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "session/update",
                ["params"] = new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["update"] = update,
                },
            };
            output.Write(frame.ToJsonString(WireOptions) + "\n");
        };
        if (configOptionsFactory is not null)
        {
            ConfigCatalog = new AcpConfigCatalogPublisher(configOptionsFactory, sessionUpdateSink);
        }

        _sessionDisposer = sessionDisposer;
        _descendantDrainer = descendantDrainer;
        _deliveryDrainer = deliveryDrainer;
        // §1101：会话级 close 的子代理排空是上游 `drainDescendants([agent])` 的单会话形态；
        // 由宿主已接的 descendantDrainer 按 `[sessionId]` 复用，不另开一份服务查询。
        Func<string, Task>? closeSubagentDrainer = descendantDrainer is null
            ? null
            : id => descendantDrainer(new[] { id });
        var cancelAutonomousWork = cancellation.Callback;
        if (cancelAutonomousWork is null)
        {
            _registration = AcpBridgeHandlers.Register(
                Handlers,
                Sessions,
                imagePromptEnabled,
                configOptionsFactory,
                modelControlFactory,
                promptExecutor,
                sessionUpdateSink,
                closeFlusher,
                realPath,
                admissionServices,
                isLiveElsewhere,
                mcpMounter,
                personaRenderer, sessionListPageSize, loggedRequestHeader, promptErrors,
                cancelCompletions, agentIdle, claimedTurns, outputFailures, settleDrainer,
                agentCreator, agentResumer, agentOptions, persistedHeaderStat, persistedHeaderList,
                outputTail, () => _lifecycle.IsDisposed, agentWhenIdle, closeSubagentDrainer, agentOf,
                pendingSelections);
        }
        else
        {
            _registration = AcpBridgeHandlers.Register(
                Handlers,
                Sessions,
                cancelAutonomousWork,
                imagePromptEnabled,
                configOptionsFactory,
                modelControlFactory,
                promptExecutor,
                sessionUpdateSink,
                closeFlusher,
                realPath,
                admissionServices,
                isLiveElsewhere,
                mcpMounter,
                personaRenderer, sessionListPageSize, loggedRequestHeader, promptErrors,
                cancelCompletions, agentIdle, claimedTurns, outputFailures, settleDrainer,
                agentCreator, agentResumer, agentOptions, persistedHeaderStat, persistedHeaderList,
                outputTail, () => _lifecycle.IsDisposed, agentWhenIdle, closeSubagentDrainer, agentOf,
                pendingSelections);
        }
        Dispatcher = new AcpJsonRpcDispatcher(Handlers, output, _lifecycle, clientRequests);
        InputBridge = new AcpStdioBridge(input, Dispatcher, OnTransportDisconnected);
        InputBridge.Start();
        // 订阅先于读取：否则流输入可能在 bridge 挂上 Data 之前就把首批字节读走。
        if (input is IStartableJsonRpcInput startable) startable.Start();
    }

    /// <summary>通知桥：某个会话的适配器拓扑变了；发布在后台进行。</summary>
    /// <remarks>
    /// §1080：已登记会话模块的会话走 <see cref="AcpSession.TopologyChanged"/>——用会话自己的
    /// 控制器发现选项，并把 <c>config_option_update</c> 排在桥输出尾之后、不阻塞调用方；
    /// 薄入口（未登记会话模块）仍走配置目录发布器的旧接缝。
    /// </remarks>
    public void NotifyTopologyChanged(string sessionId)
    {
        if (OwnedSession(sessionId) is { } owned)
        {
            owned.TopologyChanged();
            return;
        }

        ConfigCatalog?.Notify(sessionId);
    }

    /// <summary>§1080：按会话 id 取回已登记的会话模块；未登记时为 <see langword="null"/>。</summary>
    internal AcpSession? OwnedSession(string sessionId) =>
        _registration.OwnedSession?.Invoke(sessionId);

    /// <summary>等待已收下的输入行分派完成。</summary>
    public Task DrainAsync() => InputBridge.DrainAsync();

    /// <inheritdoc />
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// 卸载整桥：先关门（标记 disposed、停输入）再走共享会话排空边界；
    /// 重复调用与 transport 断连共用同一个 quiescence task。
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            _lifecycle.MarkDisposed();
            InputBridge.Dispose();
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    /// <summary>
    /// transport 断连（end/error）时只排空 owned sessions，不标记桥 disposed、不停输入桥：
    /// 上游语义是「dispose its session without plugin disposal」，plugin/fiber 仍可被复用。
    /// </summary>
    private void OnTransportDisconnected()
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync();
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _registration.Cancellations.CancelAllAndWaitAsync().ConfigureAwait(false);
        try
        {
            await InputBridge.DrainAsync().WaitAsync(DisposeDrainTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 执行器完全不理取消时，已收下的分派不能把整桥永久挂住。
        }

        // 异步助手投递（如 image 的 attachments.read）不随 prompt 取消而中断：
        // 它可能在 prompt 已 resolve cancelled 后仍在途，必须先排空再释放 session。
        // 排空失败只记告警，不能卡住 owned 会话收口。
        if (_deliveryDrainer is not null)
        {
            try
            {
                await _deliveryDrainer().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                DeliveryDrainWarning =
                    $"{AcpTeardownFailures.DeliveryDrainFailurePrefix}: {error.Message}";
            }
        }

        // continuable subagent 森林比拥有它的 session 更长寿：先排空 descendant，
        // 再 dispose 那些 session。排空失败只记告警，不能卡住 owned 会话收口。
        if (_descendantDrainer is not null)
        {
            var owned = Sessions.ActiveSessionIds();
            try
            {
                await _descendantDrainer(owned).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                SubagentDrainWarning =
                    $"{AcpTeardownFailures.SubagentDrainFailurePrefix}: {error.Message}";
            }
        }

        // 上游把 owned sessions 的 dispose 放进同一个等待边界：先一起开始，
        // 再一起等完；一条失败不能让其它会话的清理被跳过。
        var disposals = Sessions.ActiveSessionIds().Select(DisposeSessionAsync).ToArray();
        await Task.WhenAll(disposals).ConfigureAwait(false);
        var failures = disposals
            .Select(disposal => disposal.Result)
            .Where(message => message is not null)
            .Select(message => message!)
            .ToArray();
        TeardownOutcome = AcpTeardownFailures.Combine(failures);

        async Task<string?> DisposeSessionAsync(string sessionId)
        {
            try
            {
                if (_sessionDisposer is not null)
                {
                    await _sessionDisposer(sessionId).ConfigureAwait(false);
                }
                return null;
            }
            catch (Exception error)
            {
                return error.Message;
            }
            finally
            {
                Sessions.RemoveActive(sessionId);
            }
        }
    }
}
