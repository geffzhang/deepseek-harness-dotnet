namespace Dsh.Acp;

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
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
        AcpOutputTail? outputTail = null)
    {
        return RegisterCore(
            table, registry, null, imagePromptEnabled, configOptionsFactory, modelControlFactory,
            promptExecutor, sessionUpdateSink, closeFlusher, realPath, admissionServices,
            isLiveElsewhere, mcpMounter, personaRenderer, sessionListPageSize,
            loggedRequestHeader, promptErrors, cancelCompletions, agentIdle, claimedTurns,
            outputFailures, settleDrainer, agentCreator, agentResumer, agentOptions,
            persistedHeaderStat, persistedHeaderList, outputTail);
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
        AcpOutputTail? outputTail = null)
    {
        ArgumentNullException.ThrowIfNull(cancelAutonomousWork);
        return RegisterCore(
            table, registry, cancelAutonomousWork, imagePromptEnabled, configOptionsFactory,
            modelControlFactory, promptExecutor, sessionUpdateSink, closeFlusher, realPath,
            admissionServices, isLiveElsewhere, mcpMounter, personaRenderer, sessionListPageSize,
            loggedRequestHeader, promptErrors, cancelCompletions, agentIdle, claimedTurns,
            outputFailures, settleDrainer, agentCreator, agentResumer, agentOptions,
            persistedHeaderStat, persistedHeaderList, outputTail);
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
        AcpOutputTail? outputTail)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(registry);
        var promptErrorRegistry = promptErrors ?? new AcpPromptErrorRegistry();
        var cancelCompletionRegistry = cancelCompletions ?? new AcpCancelCompletionRegistry();
        var claimedTurnRegistry = claimedTurns ?? new AcpClaimedTurnRegistry();
        var outputFailureRegistry = outputFailures ?? new AcpOutputFailureRegistry();
        var cancellations = new AcpPromptCancellation();
        var closings = new AcpCloseCoordinator(registry);
        var configSerializer = new AcpConfigSerializer();
        var selections = new AcpSelectionStore();
        var turnCounters = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        // §1074：上游 sessions 表里的 AcpSession 记录——本仓只留「持有句柄的会话模块」这一格，
        // session/new·resume 成功后存入，session/close 或激活失败时释放其代理句柄。
        var ownedSessions = new ConcurrentDictionary<string, AcpSession>(StringComparer.Ordinal);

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
        table.OnRequest("session/new", async (parameters, _) =>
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
                        sessionId, cwd, agentOptions, mcpServers, control?.SelectionRef)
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

            IEnumerable<AcpConfigOption> options;
            try
            {
                options = owned is not null && owned.ModelControl is not null
                    ? await owned.ConfigOptionsAsync().ConfigureAwait(false)
                    : configOptionsFactory is null
                        ? []
                        : await configOptionsFactory(sessionId).ConfigureAwait(false);
            }
            catch
            {
                registry.RollbackNew(sessionId);
                cancellations.RetireSessionSlot(sessionId);
                await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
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
        table.OnRequest("session/set_config_option", async (parameters, _) =>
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
                        return await owned.SetConfigAsync(configId, value).ConfigureAwait(false);
                    }

                    var control = modelControlFactory(sessionId);
                    return await control.SetAsync(configId, value).ConfigureAwait(false);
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
                            sessionId, resumeCwd, agentOptions, mcpServers, control?.SelectionRef)
                            .ConfigureAwait(false);
                    }
                    catch (AcpMcpConfigException error)
                    {
                        throw AcpProtocolError.InvalidParams(error.Message);
                    }
                    if (ownedResume is not null)
                    {
                        // §1080：恢复出的控制器与控制器的选择 ref 归到会话模块同一格。
                        if (control is not null) ownedResume.BindModelControl(control, outputTail);
                        ownedSessions[sessionId] = ownedResume;
                    }
                }
                else if (mcpMounter is not null)
                {
                    await MountMcpAsync(mcpMounter, sessionId, mcpServers, resumeCwd)
                        .ConfigureAwait(false);
                }

                options = ownedResume is not null && ownedResume.ModelControl is not null
                    ? await ownedResume.ConfigOptionsAsync().ConfigureAwait(false)
                    : control is not null
                        ? await control.OptionsAsync().ConfigureAwait(false)
                        : await configOptionsFactory!(sessionId).ConfigureAwait(false);
            }
            catch
            {
                registry.EndResume(sessionId, activated: false);
                await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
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
            // §1080：上游 close() 一进入就同步置 closing；本仓 close 编排仍在桥里，
            // 起点先让会话模块的 assertActive 生效（配置读写据此按 session is closing 拒绝）。
            if (ownedSessions.TryGetValue(sessionId, out var closingOwned))
            {
                closingOwned.MarkClosing();
            }
            var control = modelControlFactory?.Invoke(sessionId);
            if (control is not null) selections.Save(sessionId, control.Snapshot());
            await cancellations.CancelAndWaitAsync(sessionId).ConfigureAwait(false);
            try
            {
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
                        await DisposeOwnedAsync(ownedSessions, id).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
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
            // §1061：在途 prompt 从这一刻起认领同会话的 agent/error；准入失败的路径没有认领者。
            promptErrorRegistry.Begin(sessionId);
            // §1062：同一刻开始跟踪这条 prompt 的取消完成；取消要等代理真 idle 才结算。
            cancelCompletionRegistry.Begin(sessionId);
            // §1063：同一刻开始跟踪这条 prompt 的 claim→turn 归属。
            claimedTurnRegistry.Begin(sessionId);
            // §1064：同一刻开始跟踪这条 prompt 的 assistant 输出投递失败（首错 ??=）。
            outputFailureRegistry.Begin(sessionId);
            var promptDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var promptToken = cancellations.StartSingleFlight(
                sessionId, cancellationToken, promptDone.Task);
            // §1062：取消登记挂在令牌本身上——session/cancel、session/close 与整桥卸载
            // 三条入口都靠这个令牌收口，不会有一条绕过完成门；agentIdle 取取消瞬间快照。
            using var cancelRegistration = promptToken.Register(() =>
                cancelCompletionRegistry.Cancel(sessionId, agentIdle?.Invoke(sessionId) ?? true));
            AcpModelControl? control = null;
            int? pinnedTurn = null;
            try
            {
                AcpPromptRequestGate.AdmitPrompt(parameters);
                var executor = promptExecutor;
                if (executor is null)
                {
                    throw AcpProtocolError.Internal("session/prompt execution is not implemented");
                }

                control = modelControlFactory?.Invoke(sessionId);
                var turnSelection = control?.Selection.Current;
                if (control is not null && turnSelection is not null)
                {
                    var turn = turnCounters.AddOrUpdate(sessionId, 1, (_, previous) => previous + 1);
                    control.PinTurn(turn, turnSelection);
                    pinnedTurn = turn;
                }

                AcpPromptResult result;
                try
                {
                    var blocks = AcpPromptWireParser.Parse(parameters["prompt"]!.AsArray());
                    var route = turnSelection is null
                        ? null
                        : new AcpAdmissionRoute(turnSelection.Provider, turnSelection.Model);
                    var content = admissionServices is null
                        ? AcpPromptAdmission.Admit(blocks, imagePromptEnabled)
                        : await AcpImageAdmission.AdmitAsync(
                            blocks, imagePromptEnabled, route, admissionServices, promptToken).ConfigureAwait(false);
                    var prompt = AcpPromptWireParser.ToJsonArray(content);
                    if (personaRenderer is not null && turnSelection is not null)
                    {
                        var persona = personaRenderer(turnSelection);
                        if (!string.IsNullOrEmpty(persona))
                        {
                            prompt.Insert(0, new JsonObject { ["type"] = "text", ["text"] = persona });
                        }
                    }
                    // 走到这里消息已过准入并排进执行器，errorChain 才允许算到这条 prompt 上。
                    promptErrorRegistry.MarkQueued(sessionId);
                    cancelCompletionRegistry.MarkQueued(sessionId);
                    result = await executor(sessionId, prompt, promptToken).ConfigureAwait(false);
                }
                catch (AcpContentException error) when (error.Kind == AcpContentFailureKind.Invalid)
                {
                    throw AcpProtocolError.InvalidParams(error.Message);
                }
                catch (AcpContentException error)
                {
                    throw AcpProtocolError.Internal(error.Message);
                }
                catch (NotSupportedException error)
                {
                    throw AcpProtocolError.Internal(error.Message);
                }

                if (string.IsNullOrEmpty(result.StopReason))
                {
                    throw AcpProtocolError.Internal("prompt executor must return a stopReason");
                }

                // 上游 settleAfterQuiescence 在揭开最终结局前先 `await this.outputTail`：
                // executor 返回时 assistant 投影可能仍在途，此时 outputFailureRegistry 还没 Observe，
                // 直接 Take 会漏掉失败、误报正常 stopReason。§1065 接真排空接缝，先等在途投递
                // 排空再 Take，让在途失败归到这条 prompt。dispose 时整桥排空用的是同一条尾。
                if (settleDrainer is not null)
                {
                    await settleDrainer(sessionId).ConfigureAwait(false);
                }

                // 上游 settleAfterQuiescence：入队后才认领的 agent 错误压过执行器的正常 stopReason；
                // §1063：只有与 claim 同回合的 turn/end 才给出终局；取消仍优先于两者。
                // §1064：同回合 assistant 投影失败（outputError）优先于 agent 错误与终局，
                // 只在 cancel 之后；Decide 内部顺序是 cancel > outputError > agentError > turnEnd。
                var agentError = promptErrorRegistry.Take(sessionId);
                var turnEnd = claimedTurnRegistry.Take(sessionId);
                var outputError = outputFailureRegistry.Take(sessionId);
                var stopReason = result.StopReason;
                if (outputError is not null || agentError is not null || turnEnd is not null)
                {
                    var outcome = AcpSettlementPolicy.Decide(
                        promptToken.IsCancellationRequested, outputError, agentError, turnEnd);
                    if (outcome.IsRejected)
                    {
                        throw AcpProtocolError.Internal(outcome.RejectionMessage!);
                    }
                    if (turnEnd is not null && outcome.StopReason is AcpStopReason mapped)
                    {
                        stopReason = AcpCodec.Wire(mapped);
                    }
                }

                // 上游 settleAfterQuiescence：取消一旦发生，要等 cancellationDone（代理真回 idle
                // 或从 idle 发起取消）才 resolve cancelled，不能跟着维护任务之后的 running 提前收口。
                // 完成门是"代理真回 idle"的门：只有宿主给了代理观察能力才可能结算，
                // 没有代理可观察的 handler 层装配不能拿它把取消挂住。
                if (promptToken.IsCancellationRequested && agentIdle is not null)
                {
                    await cancelCompletionRegistry.WaitAsync(sessionId).ConfigureAwait(false);
                }

                if (result.MessageText is not null && sessionUpdateSink is not null)
                {
                    sessionUpdateSink(sessionId, new JsonObject
                    {
                        ["sessionUpdate"] = "agent_message_chunk",
                        ["content"] = new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = result.MessageText,
                        },
                        ["messageId"] = Guid.NewGuid().ToString("N"),
                    });
                }

                if (result.UsedTokens is int used && result.ContextWindowSize is int size
                    && sessionUpdateSink is not null)
                {
                    sessionUpdateSink(sessionId, new JsonObject
                    {
                        ["sessionUpdate"] = "usage_update",
                        ["used"] = used,
                        ["size"] = size,
                    });
                }

                return (JsonNode?)new JsonObject { ["stopReason"] = stopReason };
            }
            finally
            {
                promptErrorRegistry.End(sessionId);
                cancelCompletionRegistry.End(sessionId);
                claimedTurnRegistry.End(sessionId);
                outputFailureRegistry.End(sessionId);
                if (control is not null && pinnedTurn is int turn) control.ReleaseTurn(turn);
                promptDone.TrySetResult();
                cancellations.Finish(sessionId);
            }
        });
        table.OnNotification("session/cancel", parameters =>
        {
            if (parameters["sessionId"] is JsonValue sessionNode
                && sessionNode.GetValueKind() == System.Text.Json.JsonValueKind.String)
            {
                var sessionId = sessionNode.GetValue<string>();
                if (!registry.Contains(sessionId)) return;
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
