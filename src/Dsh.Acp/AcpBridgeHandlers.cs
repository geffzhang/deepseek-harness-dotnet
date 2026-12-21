namespace Dsh.Acp;

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 把最小会话注册表挂到 ACP handler 表的四格（上游 <c>index.ts:384-391</c> 的子集）。
/// </summary>
/// <remarks>
/// 以最小会话注册表为核心；prompt 执行、model 配置与图片准入由宿主接缝注入，
/// agent 与持久化头不在此层伪造，缺席的能力按 fail-loud 报出而不是假装成功。
/// </remarks>
public static class AcpBridgeHandlers
{
    /// <summary>handler 表装配后交还给宿主的生命周期句柄。</summary>
    /// <param name="Cancellations">桥级 prompt 取消面，供整桥卸载排空。</param>
    /// <param name="Closings">逐会话 close 协调面。</param>
    /// <param name="OwnedSession">§1080：按会话 id 取回已登记的会话模块；未登记或薄入口时为 <see langword="null"/>。</param>
    public sealed record Registration(
        AcpPromptCancellation Cancellations,
        AcpCloseCoordinator Closings,
        Func<string, AcpSession?>? OwnedSession = null);

    /// <summary>注册四格 handler。</summary>
    public static Registration Register(
        AcpHandlerTable table,
        AcpSessionRegistry registry,
        bool imagePromptEnabled = false,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        AcpPromptExecutor? promptExecutor = null,
        Action<string, JsonObject>? sessionUpdateSink = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, string>? realPath = null,
        AcpAdmissionServices? admissionServices = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
        Func<ModelSelection, string?>? personaRenderer = null,
        int sessionListPageSize = AcpSessionList.DefaultPageSize,
        Func<string, EpochHeader?>? loggedRequestHeader = null,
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
        Func<bool>? isBridgeDisposed = null,
        Func<string, Task>? agentWhenIdle = null,
        Func<string, Task>? closeSubagentDrainer = null,
        Func<string, IAgent?>? agentOf = null,
        AcpPendingSelectionRegistry? pendingSelections = null)
    {
        return RegisterCore(
            table, registry, null, imagePromptEnabled, configOptionsFactory, modelControlFactory,
            promptExecutor, sessionUpdateSink, closeFlusher, realPath, admissionServices,
            isLiveElsewhere, mcpMounter, personaRenderer, sessionListPageSize,
            loggedRequestHeader, promptErrors, cancelCompletions, agentIdle, claimedTurns,
            outputFailures, settleDrainer, agentCreator, agentResumer, agentOptions,
            persistedHeaderStat, persistedHeaderList, outputTail, isBridgeDisposed,
            agentWhenIdle, closeSubagentDrainer, agentOf, pendingSelections);
    }

    /// <summary>注册四格 handler，并接入会话级自主工作取消。</summary>
    public static Registration Register(
        AcpHandlerTable table,
        AcpSessionRegistry registry,
        Action<string> cancelAutonomousWork,
        bool imagePromptEnabled = false,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        AcpPromptExecutor? promptExecutor = null,
        Action<string, JsonObject>? sessionUpdateSink = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, string>? realPath = null,
        AcpAdmissionServices? admissionServices = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
        Func<ModelSelection, string?>? personaRenderer = null,
        int sessionListPageSize = AcpSessionList.DefaultPageSize,
        Func<string, EpochHeader?>? loggedRequestHeader = null,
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
        Func<bool>? isBridgeDisposed = null,
        Func<string, Task>? agentWhenIdle = null,
        Func<string, Task>? closeSubagentDrainer = null,
        Func<string, IAgent?>? agentOf = null,
        AcpPendingSelectionRegistry? pendingSelections = null)
    {
        ArgumentNullException.ThrowIfNull(cancelAutonomousWork);
        return RegisterCore(
            table, registry, cancelAutonomousWork, imagePromptEnabled, configOptionsFactory,
            modelControlFactory, promptExecutor, sessionUpdateSink, closeFlusher, realPath,
            admissionServices, isLiveElsewhere, mcpMounter, personaRenderer, sessionListPageSize,
            loggedRequestHeader, promptErrors, cancelCompletions, agentIdle, claimedTurns,
            outputFailures, settleDrainer, agentCreator, agentResumer, agentOptions,
            persistedHeaderStat, persistedHeaderList, outputTail, isBridgeDisposed,
            agentWhenIdle, closeSubagentDrainer, agentOf, pendingSelections);
    }

    private static Registration RegisterCore(
        AcpHandlerTable table,
        AcpSessionRegistry registry,
        Action<string>? cancelAutonomousWork,
        bool imagePromptEnabled,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory,
        Func<string, AcpModelControl>? modelControlFactory,
        AcpPromptExecutor? promptExecutor,
        Action<string, JsonObject>? sessionUpdateSink,
        Func<string, Task>? closeFlusher,
        Func<string, string>? realPath,
        AcpAdmissionServices? admissionServices,
        Func<string, bool>? isLiveElsewhere,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter,
        Func<ModelSelection, string?>? personaRenderer,
        int sessionListPageSize,
        Func<string, EpochHeader?>? loggedRequestHeader,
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
        Func<bool>? isBridgeDisposed,
        Func<string, Task>? agentWhenIdle,
        Func<string, Task>? closeSubagentDrainer,
        Func<string, IAgent?>? agentOf,
        AcpPendingSelectionRegistry? pendingSelections)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(registry);

        // §1100：上游 index.ts:114-116 的 assertOpen()——桥进入卸载态后，在途 handler 在
        // 关键节点复核关闭，不得把创建/恢复出的会话当成功结果交出。
        void AssertBridgeOpen()
        {
            if (isBridgeDisposed?.Invoke() == true)
            {
                throw AcpProtocolError.Internal(AcpBridgeLifecycle.DisposedMessage);
            }
        }
        var promptErrorRegistry = promptErrors ?? new AcpPromptErrorRegistry();
        var cancelCompletionRegistry = cancelCompletions ?? new AcpCancelCompletionRegistry();
        var claimedTurnRegistry = claimedTurns ?? new AcpClaimedTurnRegistry();
        var pendingSelectionRegistry = pendingSelections ?? new AcpPendingSelectionRegistry();
        var outputFailureRegistry = outputFailures ?? new AcpOutputFailureRegistry();
        var cancellations = new AcpPromptCancellation();
        var closings = new AcpCloseCoordinator(registry);
        var configSerializer = new AcpConfigSerializer();
        var selections = new AcpSelectionStore();
        // §1074：上游 sessions 表里的 AcpSession 记录——本仓只留「持有句柄的会话模块」这一格，
        // session/new·resume 成功后存入，session/close 或激活失败时释放其代理句柄。
        var ownedSessions = new ConcurrentDictionary<string, AcpSession>(StringComparer.Ordinal);
        // §1081：会话模块的生命周期接缝（prompt/cancel/close/事件回调的宿主接缝）。
        // 已登记会话在 new/resume 时绑走这一份，薄入口与它共用同一份 prompt 编排。
        var lifecycle = new AcpSessionLifecycle
        {
            Cancellations = cancellations,
            PromptErrors = promptErrorRegistry,
            CancelCompletions = cancelCompletionRegistry,
            ClaimedTurns = claimedTurnRegistry,
            PendingSelections = pendingSelectionRegistry,
            OutputFailures = outputFailureRegistry,
            PromptExecutor = promptExecutor,
            AdmissionServices = admissionServices,
            ImagePromptEnabled = imagePromptEnabled,
            PersonaRenderer = personaRenderer,
            SessionUpdateSink = sessionUpdateSink,
            AgentIdle = agentIdle,
            AgentOf = agentOf,
            AgentWhenIdle = agentWhenIdle,
            CloseSubagentDrainer = closeSubagentDrainer,
            SettleDrainer = settleDrainer,
            ModelControlFactory = modelControlFactory,
            CancelAutonomousWork = cancelAutonomousWork,
            CloseFlusher = closeFlusher,
            Closings = closings,
            IsRegistered = registry.Contains,
            SaveSelection = id =>
            {
                var snapshotControl = modelControlFactory?.Invoke(id);
                if (snapshotControl is not null) selections.Save(id, snapshotControl.Snapshot());
            },
            ReleaseOwned = id => ownedSessions.TryRemove(id, out _),
            OutputTail = outputTail,
        };

        table.OnRequest("initialize", (parameters, _) =>
        {
            var requested = parameters["protocolVersion"] is JsonValue value
                && value.TryGetValue<int>(out var version)
                ? version
                : 0;
            return System.Threading.Tasks.Task.FromResult<JsonNode?>(
                AcpInitializeWire.ToJsonObject(requested, imagePromptEnabled));
        });
        table.OnRequest("authenticate", AcpSimpleHandlers.Authenticate);
        table.OnRequest("session/new", async (parameters, cancellationToken) =>
        {
            var cwd = RequireString(parameters, "cwd");
            var additionalDirectories = parameters["additionalDirectories"] is JsonArray array
                ? array.Select(node => node?.GetValue<string>() ?? string.Empty).ToArray()
                : null;
            string sessionId;
            try
            {
                AcpSessionList.ValidateWorkspace(cwd, additionalDirectories);
                sessionId = registry.Create(cwd);
            }
            catch (ArgumentException error)
            {
                throw AcpProtocolError.InvalidParams(error.Message);
            }

            // §1071/§1074：上游 AcpSession.create 把 agentOptions(config) 与 mcpServers 一并交给
            // ctx.agents.create，MCP 挂载在工厂 setup 里、代理发布前对 agentCtx 完成。
            // 本仓会话身份由 registry.Create 建表，工厂调用点可注入；缺席时（薄入口 / handler 单测）
            // 由直接的 mcpMounter 接缝按旧路挂载，两者都在时以工厂 setup 为准，不重复挂载。
            IReadOnlyList<AcpMcpServer> mcpServers = [];
            if (agentCreator is not null || mcpMounter is not null)
            {
                try
                {
                    mcpServers = AcpMcpWire.Parse(parameters["mcpServers"] as JsonArray);
                }
                catch (AcpMcpConfigException error)
                {
                    registry.RollbackNew(sessionId);
                    cancellations.RetireSessionSlot(sessionId);
                    throw AcpProtocolError.InvalidParams(error.Message);
                }
            }

            AcpSession? owned = null;
            if (agentCreator is not null)
            {
                // §1075：把该会话控制器的可变选择 ref 交给工厂 setup 装进 agent 作用域。
                var control = modelControlFactory?.Invoke(sessionId);
                try
                {
                    owned = await agentCreator(
                        sessionId, cwd, agentOptions, mcpServers, control?.SelectionRef, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (AcpMcpConfigException error)
                {
                    registry.RollbackNew(sessionId);
                    cancellations.RetireSessionSlot(sessionId);
                    throw AcpProtocolError.InvalidParams(error.Message);
                }
                catch
                {
                    registry.RollbackNew(sessionId);
                    cancellations.RetireSessionSlot(sessionId);
                    throw;
                }
                if (owned is not null)
                {
                    // §1080：把桥建好的控制器与输出尾归到会话模块，后续配置/拓扑面走会话方法。
                    // §1081：生命周期接缝同刻绑进会话模块，prompt/cancel/close/事件回调走会话方法。
                    owned.BindLifecycle(lifecycle);
                    if (control is not null) owned.BindModelControl(control, outputTail);
                    ownedSessions[sessionId] = owned;
                }
            }
            else if (mcpMounter is not null)
            {
                try
                {
                    await MountMcpAsync(mcpMounter, sessionId, mcpServers, cwd).ConfigureAwait(false);
                }
                catch
                {
                    registry.RollbackNew(sessionId);
                    cancellations.RetireSessionSlot(sessionId);
                    throw;
                }
            }

            // §1100：上游 index.ts:224-227 在 AcpSession.create 返回后复核 closed：
            // 建会话途中桥已卸载时先 `record.close('connection closed during session/new')`
            // （取消在途/等退场/flush/释放句柄），再报同文 internalError，不写入桥表。
            if (isBridgeDisposed?.Invoke() == true)
            {
                try
                {
                    if (owned is not null && owned.IsLifecycleBound)
                    {
                        await owned.CloseAsync("connection closed during session/new")
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    registry.RollbackNew(sessionId);
                    cancellations.RetireSessionSlot(sessionId);
                    await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                }

                throw AcpProtocolError.Internal("connection closed during session/new");
            }

            IEnumerable<AcpConfigOption> options;
            try
            {
                options = owned is not null && owned.ModelControl is not null
                    ? await owned.ConfigOptionsAsync(cancellationToken).ConfigureAwait(false)
                    : configOptionsFactory is null
                        ? []
                        : await configOptionsFactory(sessionId).ConfigureAwait(false);
                // §1100：上游在选项发现后 assertOpen()，卸载竞态走下方 catch 的
                // `session/new activation failed` close 编排，不把已卸载的桥当成功激活。
                AssertBridgeOpen();
                // §1097：上游 session/new 返回前 `ctx.sessions.flush(record.agent.session)` 把空会话
                // 物化落盘（注释：attached log writer's flush materializes an empty session durably）；
                // 没有真会话模块的薄入口没有可 flush 的会话。
                if (owned is not null && owned.IsLifecycleBound && lifecycle.CloseFlusher is not null)
                {
                    await lifecycle.CloseFlusher(sessionId).ConfigureAwait(false);
                }

                AssertBridgeOpen();
            }
            catch
            {
                // §1097：上游 catch 先删桥记录再 `await record.close('session/new activation failed')`
                // （取消在途/等退场/flush 物化/释放句柄）；flush 失败也走同一 close 编排。
                try
                {
                    if (owned is not null && owned.IsLifecycleBound)
                    {
                        await owned.CloseAsync("session/new activation failed").ConfigureAwait(false);
                    }
                }
                finally
                {
                    registry.RollbackNew(sessionId);
                    cancellations.RetireSessionSlot(sessionId);
                    await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                }

                throw;
            }
            return (JsonNode?)new JsonObject
            {
                ["sessionId"] = sessionId,
                ["configOptions"] = AcpConfigOptionWire.ToJsonArray(options),
            };
        });
        table.OnRequest("session/list", async (parameters, cancellationToken) =>
        {
            var cwd = OptionalString(parameters, "cwd");
            var cursor = OptionalString(parameters, "cursor");
            try
            {
                // §1078：上游 listSessions 先校验 cwd 与游标，再 persistence.list（index.ts:298-307）；
                // 无效请求不得打到持久化后端。
                var decodedCursor = AcpSessionRegistry.ValidateListRequest(cwd, cursor);
                IReadOnlyList<AcpPersistedHeader>? persistedHeaders = persistedHeaderList is null
                    ? null
                    : await persistedHeaderList(cancellationToken).ConfigureAwait(false);
                var (page, nextCursor) = registry.ListWithCursor(
                    cwd, decodedCursor, realPath, pageSize: sessionListPageSize,
                    isLiveElsewhere: isLiveElsewhere,
                    persistedHeaders: persistedHeaders);
                var result = new JsonObject
                {
                    ["sessions"] = new JsonArray(
                        page.Select(entry => (JsonNode?)new JsonObject
                        {
                            ["sessionId"] = entry.SessionId,
                            ["cwd"] = entry.Cwd,
                        }).ToArray()),
                };
                if (nextCursor is not null) result["nextCursor"] = nextCursor;
                return (JsonNode?)result;
            }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                throw AcpProtocolError.InvalidParams(error.Message);
            }
        });
        table.OnRequest("session/set_config_option", async (parameters, cancellationToken) =>
        {
            var (configId, value) = AcpConfigOptionRequestGate.Admit(registry, parameters);
            if (modelControlFactory is null)
            {
                throw AcpProtocolError.Internal("session/set_config_option execution is not implemented");
            }

            var sessionId = RequireString(parameters, "sessionId");
            var owned = ownedSessions.TryGetValue(sessionId, out var registered) ? registered : null;
            var options = await configSerializer.RunAsync(sessionId, async () =>
            {
                try
                {
                    // §1080：登记过的会话模块优先走 setConfig（closing 门 + 同一控制器）；
                    // 薄入口未登记时退回工厂控制器（与旧路一致）。
                    if (owned is not null && owned.ModelControl is not null)
                    {
                        return await owned.SetConfigAsync(configId, value, cancellationToken).ConfigureAwait(false);
                    }

                    var control = modelControlFactory(sessionId);
                    return await control.SetAsync(configId, value, cancellationToken).ConfigureAwait(false);
                }
                catch (AcpModelConfigException error)
                {
                    throw AcpProtocolError.InvalidParams(error.Message);
                }
            }).ConfigureAwait(false);

            return (JsonNode?)new JsonObject
            {
                ["configOptions"] = AcpConfigOptionWire.ToJsonArray(options),
            };
        });
        table.OnRequest("session/resume", async (parameters, cancellationToken) =>
        {
            await AcpResumeRequestGate.AdmitAsync(
                registry, parameters, realPath, isLiveElsewhere, persistedHeaderStat, cancellationToken)
                .ConfigureAwait(false);
            if (configOptionsFactory is null && modelControlFactory is null)
            {
                throw AcpProtocolError.Internal("session/resume execution is not implemented");
            }

            var sessionId = RequireString(parameters, "sessionId");
            var control = modelControlFactory?.Invoke(sessionId);
            var savedSelection = selections.Get(sessionId);
            if (control is not null)
            {
                // 上游 AcpSession.create 的 setup 用 selectionFor(agent.session.requestHeader(),
                // fallbackSelection) 重建控制器；没有已落盘请求头时才退回部署配置。
                var selection = loggedRequestHeader is null
                    ? savedSelection
                    : AcpSessionSelection.Restore(loggedRequestHeader(sessionId), control.Snapshot());
                if (selection is not null) control.Selection.Current = selection;
            }
            if (!registry.TryBeginResume(sessionId))
            {
                throw AcpProtocolError.InvalidParams($"session is already active: {sessionId}");
            }

            var resumeCwd = RequireString(parameters, "cwd");
            AcpSession? ownedResume = null;
            IReadOnlyList<AcpConfigOption> options;
            try
            {
                // §1071/§1074：上游 AcpSession.resume 把同一份 agentOptions(config) 与 mcpServers
                // 一并交给 ctx.agents.resume；MCP 挂载在工厂 setup 里、代理发布前完成。
                // 缺席工厂时退回直接的 mcpMounter 旧路；两者都在时以工厂 setup 为准。
                IReadOnlyList<AcpMcpServer> mcpServers = [];
                if (agentResumer is not null || mcpMounter is not null)
                {
                    try
                    {
                        mcpServers = AcpMcpWire.Parse(parameters["mcpServers"] as JsonArray);
                    }
                    catch (AcpMcpConfigException error)
                    {
                        throw AcpProtocolError.InvalidParams(error.Message);
                    }
                }

                if (agentResumer is not null)
                {
                    try
                    {
                        ownedResume = await agentResumer(
                            sessionId, resumeCwd, agentOptions, mcpServers, control?.SelectionRef,
                            cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (AcpMcpConfigException error)
                    {
                        throw AcpProtocolError.InvalidParams(error.Message);
                    }
                    if (ownedResume is not null)
                    {
                        // §1080：恢复出的控制器与控制器的选择 ref 归到会话模块同一格。
                        // §1081：生命周期接缝同刻绑进会话模块。
                        ownedResume.BindLifecycle(lifecycle);
                        if (control is not null) ownedResume.BindModelControl(control, outputTail);
                        ownedSessions[sessionId] = ownedResume;
                    }
                }
                else if (mcpMounter is not null)
                {
                    await MountMcpAsync(mcpMounter, sessionId, mcpServers, resumeCwd)
                        .ConfigureAwait(false);
                }

                // §1099：上游 index.ts:274-279 在恢复出的代理上复核 session.header.cwd 与请求 cwd
                // 同一目录（入口门只校验持久化头，工厂正常恢复同一头时不触发——上游标 v8 ignore）。
                if (ownedResume is not null
                    && !AcpWorkspaceIdentity.SameDirectory(
                        ownedResume.Agent.Session.Header.Cwd,
                        resumeCwd,
                        realPath ?? Path.GetFullPath))
                {
                    try
                    {
                        if (ownedResume.IsLifecycleBound)
                        {
                            await ownedResume.CloseAsync("session/resume cwd mismatch")
                                .ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        registry.EndResume(sessionId, activated: false);
                        await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                    }

                    throw AcpProtocolError.InvalidParams($"session cwd does not match: {resumeCwd}");
                }

                // §1100：上游 index.ts:281-284 在 AcpSession.resume（与 cwd 复核）之后复核 closed：
                // 恢复途中桥已卸载时先 `record.close('connection closed during session/resume')`
                // 再报同文 internalError（resume 成功路径上游不另做 assertOpen 后置检查）。
                if (isBridgeDisposed?.Invoke() == true)
                {
                    try
                    {
                        if (ownedResume is not null && ownedResume.IsLifecycleBound)
                        {
                            await ownedResume.CloseAsync("connection closed during session/resume")
                                .ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        registry.EndResume(sessionId, activated: false);
                        await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                    }

                    throw AcpProtocolError.Internal("connection closed during session/resume");
                }

                options = ownedResume is not null && ownedResume.ModelControl is not null
                    ? await ownedResume.ConfigOptionsAsync(cancellationToken).ConfigureAwait(false)
                    : control is not null
                        ? await control.OptionsAsync(cancellationToken).ConfigureAwait(false)
                        : await configOptionsFactory!(sessionId).ConfigureAwait(false);
            }
            catch
            {
                // §1098：上游 catch 先删桥记录再 `await record.close('session/resume option discovery failed')`
                // （取消在途/等退场/flush 物化/释放句柄）；本仓 close 协调器以 registry.Contains 为门，
                // resuming 仍在时 CloseAsync 才真正跑 flush+dispose，所以 close 先于 EndResume(false)。
                try
                {
                    if (ownedResume is not null && ownedResume.IsLifecycleBound)
                    {
                        await ownedResume.CloseAsync("session/resume option discovery failed")
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    registry.EndResume(sessionId, activated: false);
                    await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                }

                throw;
            }

            registry.EndResume(sessionId, activated: true);
            return (JsonNode?)new JsonObject
            {
                ["configOptions"] = AcpConfigOptionWire.ToJsonArray(options),
            };
        });
        table.OnRequest("session/close", async (parameters, _) =>
        {
            var sessionId = RequireString(parameters, "sessionId");
            // §1101：上游 closeSession 先 requireSession(sessionId)：只认桥表里的活跃记录，
            // 未知/已关闭的会话按 invalidParams 拒绝，不去碰 flush。
            if (!registry.Contains(sessionId))
            {
                throw AcpProtocolError.InvalidParams($"unknown session: {sessionId}");
            }

            var closingOwned = ownedSessions.TryGetValue(sessionId, out var registered)
                ? registered
                : null;
            try
            {
                // §1081：已绑接缝的会话模块走上游 close 编排（closing 置位、保存选择、取消并等退场、
                // 四段 teardown 失败聚合，再由协调器 flush 后释放句柄与桥表记录）；薄入口仍走桥的旧编排。
                if (closingOwned is not null && closingOwned.IsLifecycleBound)
                {
                    await closingOwned.CloseAsync("session close").ConfigureAwait(false);
                    return (JsonNode?)new JsonObject();
                }

                // §1080：上游 close() 一进入就同步置 closing；本仓 close 编排仍在桥里，
                // 起点先让会话模块的 assertActive 生效（配置读写据此按 session is closing 拒绝）。
                closingOwned?.MarkClosing();
                var control = modelControlFactory?.Invoke(sessionId);
                if (control is not null) selections.Save(sessionId, control.Snapshot());
                await cancellations.CancelAndWaitAsync(sessionId).ConfigureAwait(false);

                // §1074：上游 AcpSession.close 在 flush 之后 disposeAgent()；本仓把会话模块的
                // 代理句柄释放挂在同一段 close 编排里（flush 失败也照样释放，与上游同因）。
                await closings.CloseAsync(sessionId, async id =>
                {
                    try
                    {
                        if (closeFlusher is not null) await closeFlusher(id).ConfigureAwait(false);
                    }
                    finally
                    {
                        // §1104：薄入口 close 同样丢弃未认领的准入快照（上游 pendingSelections.clear()）。
                        pendingSelectionRegistry.Clear(id);
                        await DisposeOwnedAsync(ownedSessions, id).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }
            catch (AcpRequestException)
            {
                // 协调器已按 `session close failed: <errorChain>` 包好；不重复包装。
                throw;
            }
            catch (Exception error)
            {
                throw AcpProtocolError.Internal(
                    $"session close failed: {HarnessErrors.RenderChain(error)}");
            }
            finally
            {
                if (!registry.Contains(sessionId)) cancellations.RetireSessionSlot(sessionId);
            }
            return (JsonNode?)new JsonObject();
        });
        table.OnRequest("session/prompt", async (parameters, cancellationToken) =>
        {
            var promptSessionId = OptionalString(parameters, "sessionId");
            if (promptSessionId is not null && closings.IsClosing(promptSessionId))
            {
                throw AcpProtocolError.InvalidParams($"session is closing: {promptSessionId}");
            }

            var sessionId = AcpPromptRequestGate.RequireSession(registry, parameters);
            // §1081：已登记并绑接缝的会话模块走上游 prompt 方法面；薄入口共用同一份编排
            // （§1061–§1064 的认领表、单飞槽、准入、回合钉住与结算都在 RunPromptAsync）。
            var stopReason = ownedSessions.TryGetValue(sessionId, out var promptOwned)
                && promptOwned.IsLifecycleBound
                ? await promptOwned.PromptAsync(parameters, cancellationToken).ConfigureAwait(false)
                : await AcpSession.RunPromptAsync(
                    null, lifecycle, sessionId, parameters, cancellationToken).ConfigureAwait(false);
            return (JsonNode?)new JsonObject { ["stopReason"] = stopReason };
        });
        table.OnNotification("session/cancel", parameters =>
        {
            if (parameters["sessionId"] is JsonValue sessionNode
                && sessionNode.GetValueKind() == System.Text.Json.JsonValueKind.String)
            {
                var sessionId = sessionNode.GetValue<string>();
                if (!registry.Contains(sessionId)) return;
                // §1081：已登记并绑接缝的会话模块走上游 cancel 方法面；其余仍走桥的取消口。
                if (ownedSessions.TryGetValue(sessionId, out var cancellingOwned)
                    && cancellingOwned.IsLifecycleBound)
                {
                    cancellingOwned.Cancel();
                    return;
                }

                // §1062：完成门由 promptToken 上的注册统一推进，三条取消入口共用。
                if (!cancellations.TryCancel(sessionId))
                {
                    cancelAutonomousWork?.Invoke(sessionId);
                }
            }
        });
        return new Registration(
            cancellations,
            closings,
            id => ownedSessions.TryGetValue(id, out var session) ? session : null);
    }

    private static async ValueTask MountMcpAsync(
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask> mounter,
        string sessionId,
        IReadOnlyList<AcpMcpServer> servers,
        string cwd)
    {
        try
        {
            await mounter(sessionId, servers, cwd).ConfigureAwait(false);
        }
        catch (AcpMcpConfigException error)
        {
            throw AcpProtocolError.InvalidParams(error.Message);
        }
    }

    /// <summary>§1074：释放并移出会话模块持有的代理句柄；没有记录时是空操作。</summary>
    private static async Task DisposeOwnedAsync(
        ConcurrentDictionary<string, AcpSession> ownedSessions,
        string sessionId)
    {
        if (ownedSessions.TryRemove(sessionId, out var owned))
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string RequireString(JsonObject parameters, string name) =>
        OptionalString(parameters, name)
        ?? throw AcpProtocolError.InvalidParams($"{name} requires a string");

    private static string? OptionalString(JsonObject parameters, string name) =>
        parameters[name] is JsonValue value ? value.GetValue<string>() : null;
}
