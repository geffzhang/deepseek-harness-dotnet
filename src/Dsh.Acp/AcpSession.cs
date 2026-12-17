namespace Dsh.Acp;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 宿主提供的 MCP 客户端挂载端点（上游 <c>agentCtx.plugin(McpClient, config)</c> 的等价物）。
/// </summary>
/// <param name="agentCtx">正在组合的 agent 作用域；客户端与工具归它所有。</param>
/// <param name="config">已校验的 stdio／HTTP 客户端配置。</param>
/// <returns>挂载完成。</returns>
/// <remarks>
/// 本仓尚未移植 <c>dsh-mcp-client</c>（无真实传输实现），端点因此是宿主接缝：
/// 缺席时组合期只做声明校验（对齐 <see cref="AcpMcp"/>「只做声明面，不打开任何传输」）。
/// 角逐该落 <c>AcpSession</c> 的 <see cref="AcpSession.ComposeSetup"/> 在发布前调用一次。
/// </remarks>
public delegate ValueTask AcpMcpPlugin(Context agentCtx, AcpMcpClientConfig config);

/// <summary>
/// 上游 <c>packages/acp/acp/src/session.ts::AcpSession</c> 的会话模块最小本体：
/// 持有一次组合产出的代理句柄（<c>AgentHandle</c>），并在发布前完成
/// 「模型选择 install ＋ 声明的 MCP 服务挂载」的组合期装配。
/// </summary>
/// <remarks>
/// <para>
/// <b><see cref="Owns"/> 与 <see cref="DisposeAsync"/> 是上游 <c>owns(agent)</c> 与
/// <c>disposeAgent()</c> 的那两格。</b> 上游 <c>AcpSession</c> 在构造里接下 <c>AgentHandle</c>
/// 并持有到 <c>close()</c>；本仓此前 <c>agents.CreateAsync</c> 的返回值被丢弃，
/// 句柄从未被任何消费者持有——这一版把它交给会话模块，<c>session/close</c> 时释放。
/// </para>
/// <para>
/// <b>⚠️ 不是类本体全量等价。</b> 上游 <c>AcpSession</c> 还聚合了 inflight＋outputTail、
/// pendingSelections、close 编排与事件回调（<c>configOptions</c>／<c>setConfig</c>／
/// <c>topologyChanged</c>／<c>onSessionEvent</c>／<c>prompt</c>／<c>cancel</c> 等）；
/// 那些在桥里仍由 <c>AcpBridgeHandlers</c>／<c>AcpBridgeRuntime</c> 与各收口注册表分担，
/// 本类只接组合期与句柄归属两格。
/// </para>
/// </remarks>
public sealed class AcpSession
{
    private readonly Func<Task> _disposeAgent;

    private AcpSession(string sessionId, AgentHandle handle)
    {
        SessionId = sessionId;
        Agent = handle.Agent;
        _disposeAgent = handle.Dispose;
    }

    /// <summary>本会话的身份（由 <c>session/new</c> 创建，或 <c>session/resume</c> 装载）。</summary>
    public string SessionId { get; }

    /// <summary>本会话拥有且已发布的代理。</summary>
    public IAgent Agent { get; }

    /// <summary>上游 <c>owns(agent)</c>：只认恰好这一个代理实例。</summary>
    /// <param name="agent">被观察到的代理引用。</param>
    /// <returns>是否就是本会话拥有的那个实例。</returns>
    public bool Owns(IAgent agent) => ReferenceEquals(Agent, agent);

    /// <summary>上游 <c>disposeAgent()</c>：释放本会话持有的代理句柄。</summary>
    public Task DisposeAsync() => _disposeAgent();

    /// <summary>
    /// 上游 <c>AcpSession.create</c> 的组合形态：经真工厂创建代理并持有其句柄。
    /// </summary>
    /// <param name="ownerCtx">调用方（桥）上下文。</param>
    /// <param name="agents">提供 <see cref="AgentRegistry.CreateAsync"/> 的注册表。</param>
    /// <param name="sessionId">新会话身份。</param>
    /// <param name="cwd">会话主工作区（也是 stdio MCP 的 <c>cwd</c>）。</param>
    /// <param name="agentOptions">profile 投影出的循环选项。</param>
    /// <param name="mcpServers">本次 <c>session/new</c> 声明的 MCP 服务。</param>
    /// <param name="mcpPlugin">宿主 MCP 客户端挂载端点；缺席时只校验声明。</param>
    /// <param name="selection">§1075 会话级可变选择；提供时 install 的就是这一份 ref。</param>
    /// <returns>持有句柄的会话模块。</returns>
    public static async Task<AcpSession> CreateAsync(
        Context ownerCtx,
        AgentRegistry agents,
        string sessionId,
        string cwd,
        AgentOptions? agentOptions,
        IReadOnlyList<AcpMcpServer> mcpServers,
        AcpMcpPlugin? mcpPlugin = null,
        ModelSelectionRef? selection = null)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(cwd);
        ArgumentNullException.ThrowIfNull(mcpServers);

        var handle = await agents.CreateAsync(
            ownerCtx,
            new CreateAgentOptions
            {
                SessionId = new SessionId(sessionId),
                Meta = new SessionCreationMeta { Cwd = cwd },
                AgentOptions = agentOptions,
                Setup = ComposeSetup(agentOptions, mcpServers, cwd, mcpPlugin, selection),
            }).ConfigureAwait(false);
        return new AcpSession(sessionId, handle);
    }

    /// <summary>
    /// 上游 <c>AcpSession.resume</c> 的组合形态：经真工厂恢复代理并持有其句柄。
    /// </summary>
    /// <param name="ownerCtx">调用方（桥）上下文。</param>
    /// <param name="agents">提供 <see cref="AgentRegistry.ResumeAsync"/> 的注册表。</param>
    /// <param name="sessionId">要恢复的已持久化会话身份。</param>
    /// <param name="cwd">请求主工作区（stdio MCP 的 <c>cwd</c>）。</param>
    /// <param name="agentOptions">profile 投影出的循环选项。</param>
    /// <param name="mcpServers">本次 <c>session/resume</c> 声明的 MCP 服务。</param>
    /// <param name="mcpPlugin">宿主 MCP 客户端挂载端点；缺席时只校验声明。</param>
    /// <param name="selection">§1075 会话级可变选择；提供时 install 的就是这一份 ref。</param>
    /// <returns>持有句柄的会话模块。</returns>
    /// <remarks>
    /// §1076：上游 <c>AcpSession.resume</c> 在组合期用 <c>agent.session.requestHeader()</c>
    /// 重建所选路由，再装进 agent 作用域。这里经
    /// <see cref="ComposeSetup"/> 的 <c>restoreSelectionFromSession</c> 打开同一格：
    /// 恢复出的日志头优先，共享 ref 当前值（部署兜底）只作 fallback。
    /// </remarks>
    public static async Task<AcpSession> ResumeAsync(
        Context ownerCtx,
        AgentRegistry agents,
        string sessionId,
        string cwd,
        AgentOptions? agentOptions,
        IReadOnlyList<AcpMcpServer> mcpServers,
        AcpMcpPlugin? mcpPlugin = null,
        ModelSelectionRef? selection = null)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(cwd);
        ArgumentNullException.ThrowIfNull(mcpServers);

        var handle = await agents.ResumeAsync(
            ownerCtx,
            new ResumeAgentOptions
            {
                ResumeSessionId = new SessionId(sessionId),
                AgentOptions = agentOptions,
                Setup = ComposeSetup(
                    agentOptions, mcpServers, cwd, mcpPlugin, selection, restoreSelectionFromSession: true),
            }).ConfigureAwait(false);
        return new AcpSession(sessionId, handle);
    }

    /// <summary>
    /// 上游 <c>AcpSession.create/resume</c> 的工厂 <c>setup</c> 回调：在 agent 的两个 id
    /// 发布<b>之前</b>依次完成两格——<c>modelControl.install(agentCtx)</c> 与
    /// <c>await mountAcpMcpServers(agentCtx, mcpServers, cwd)</c>。
    /// </summary>
    /// <param name="agentOptions">profile 投影出的循环选项；无路由时模型选择那一格缺席。</param>
    /// <param name="mcpServers">本次会话声明的 MCP 服务。</param>
    /// <param name="cwd">stdio MCP 的主工作区。</param>
    /// <param name="mcpPlugin">宿主 MCP 客户端挂载端点；缺席时只做声明校验。</param>
    /// <param name="selection">§1075 会话级可变选择；提供时安装这一份 ref 而非按 agentOptions 另造。</param>
    /// <param name="restoreSelectionFromSession">
    /// §1076：是否在组合期从恢复出的会话日志头重建所选路由（上游 <c>AcpSession.resume</c>）；
    /// 新建会话（创建）不读日志头，只看 ref 当前值／agentOptions 投影。
    /// </param>
    /// <returns>两格都缺席时为 null；否则是组合期装配回调。</returns>
    public static AgentSetup? ComposeSetup(
        AgentOptions? agentOptions,
        IReadOnlyList<AcpMcpServer> mcpServers,
        string cwd,
        AcpMcpPlugin? mcpPlugin = null,
        ModelSelectionRef? selection = null,
        bool restoreSelectionFromSession = false)
    {
        ArgumentNullException.ThrowIfNull(mcpServers);
        ArgumentNullException.ThrowIfNull(cwd);

        var selectionSetup = SelectionSetup(agentOptions, selection, restoreSelectionFromSession);
        if (selectionSetup is null && mcpServers.Count == 0)
        {
            return null;
        }

        return async (agentCtx, agent) =>
        {
            if (selectionSetup is not null)
            {
                await selectionSetup(agentCtx, agent).ConfigureAwait(false);
            }

            if (mcpServers.Count > 0)
            {
                // 上游先 resolveMcpConfigs(全部声明) 再逐个挂载：任一声明不合法时一个都不挂。
                // 校验由 AcpMcp 完成；宿主端点缺席时用不挂载的端点，仅做声明面。
                AcpMcpPlugin plugin = mcpPlugin ?? (static (_, _) => default);
                await AcpMcp.MountAcpMcpServersAsync(
                    config => plugin(agentCtx, config), mcpServers, cwd).ConfigureAwait(false);
            }

            return null;
        };
    }

    /// <summary>
    /// §1073：上游 <c>modelControl.install(agentCtx)</c> 一格——在 agent 的两个 id 发布
    /// <b>之前</b>把选择装进 agent 作用域，使该会话的提示词装配写 provider/model 变量、
    /// 请求改写走所选路由。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上游装的是会话级可变选择（<c>set_config</c> 之后下一次请求跟着换路由）。§1075 起
    /// 桥把 <c>AcpModelControl.SelectionRef</c> 作为 <paramref name="selection"/> 传进来，
    /// 这里 install 的就是控制器自己持有的那一份 ref——<c>set_config_option</c> 写进同一对象，
    /// 下一回合的装配变量与请求改写读到新路由。调用方不提供时仍按 profile 的 agentOptions
    /// 另造一份最小 ref（直连工厂的判据/旧调用点路径）。
    /// </para>
    /// <para>
    /// install 句柄挂到 agentCtx 的 effect 上，随 agent 拆除幂等释放；与 <c>ModelSelectionInstaller</c>
    /// 内部三个监听器同寿命，不重复释放。
    /// </para>
    /// </remarks>
    private static AgentSetup? SelectionSetup(
        AgentOptions? agentOptions,
        ModelSelectionRef? selection,
        bool restoreSelectionFromSession)
    {
        var installed = selection;
        if (installed is null)
        {
            if (agentOptions is null
                || agentOptions.Provider is null
                || agentOptions.Model is null)
            {
                if (!restoreSelectionFromSession)
                {
                    return null;
                }

                // 恢复期即便没有部署兜底路由也要装：日志里可能还存着上一次的选择。
                installed = new ModelSelectionRef();
            }
            else
            {
                installed = new ModelSelectionRef
                {
                    Current = new ModelSelection
                    {
                        Provider = agentOptions.Provider,
                        Model = agentOptions.Model,
                        ReasoningEffort = agentOptions.ReasoningEffort,
                    },
                };
            }
        }

        return (agentCtx, agent) =>
        {
            if (restoreSelectionFromSession)
            {
                // 上游 resume 的 setup：selectionFor(agent.session.requestHeader(), fallback)。
                var restored = AcpSessionSelection.Restore(agent.Session.RequestHeader(), installed.Current);
                if (restored is not null)
                {
                    installed.Current = restored;
                }
            }

            var handle = ModelSelectionInstaller.Install(agentCtx, installed);
            _ = agentCtx.Effect(
                () => new Effect.Disposer(() =>
                {
                    handle.Dispose();
                    return ValueTask.CompletedTask;
                }),
                "acp.selection.setup");
            return Task.FromResult<IAgentSetupCommit?>(null);
        };
    }
}
