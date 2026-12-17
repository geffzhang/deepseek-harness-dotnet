namespace Dsh.Acp;

/// <summary>
/// 上游 <c>AcpSession.create</c> 里 <c>ctx.agents.create({ sessionId, meta: { cwd }, agentOptions })</c>
/// 的桥层接缝：新建会话时把配置投影出的 agentOptions 与本次声明的 MCP 服务交给宿主工厂调用点。
/// </summary>
/// <remarks>
/// <para>
/// <b>§1074 起返回会话模块，<c>AcpSession</c> 接管句柄。</b> 上游工厂返回 <c>AgentHandle</c>
/// 由 <c>AcpSession</c> 持有到 <c>close()</c>；本仓真工厂（<c>AcpSession.CreateAsync</c>）把
/// 句柄封进会话模块交给桥持有，桥在 <c>session/close</c> 释放它。
/// </para>
/// <para>
/// <b>替身可以什么都不交。</b> 判据注入的替身只需记录收到的身份／选项／声明，返回 <c>null</c>
/// 表示「没有可持有的句柄」；生产 acp profile 缺席工厂时不接这条线，薄入口只装 sessions/agents。
/// </para>
/// <para>
/// <b>§1075 起多带一份会话级可变选择：</b> 桥把该会话控制器的 <see cref="AcpModelControl.SelectionRef"/>
/// 一并交给工厂，组合期 setup 把它装进 agent 作用域——之后 <c>set_config_option</c> 改选，
/// 同会话下一次装配/请求读到的就是新路由。缺席（<c>null</c>）时工厂按 agentOptions 自造一份。
/// </para>
/// </remarks>
public delegate Task<AcpSession?> AcpAgentCreator(
    string sessionId,
    string cwd,
    Dsh.AgentLoop.AgentOptions? agentOptions,
    IReadOnlyList<AcpMcpServer> mcpServers,
    Dsh.AgentLoop.ModelSelectionRef? selection = null);

/// <summary>
/// 上游 <c>AcpSession.resume</c> 里 <c>ctx.agents.resume({ resumeSessionId, agentOptions })</c>
/// 的桥层接缝：恢复会话时把同一份 agentOptions 与本次声明的 MCP 服务交给宿主工厂调用点。
/// </summary>
public delegate Task<AcpSession?> AcpAgentResumer(
    string sessionId,
    string cwd,
    Dsh.AgentLoop.AgentOptions? agentOptions,
    IReadOnlyList<AcpMcpServer> mcpServers,
    Dsh.AgentLoop.ModelSelectionRef? selection = null);
