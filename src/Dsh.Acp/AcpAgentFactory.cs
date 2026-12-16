namespace Dsh.Acp;

/// <summary>
/// 上游 <c>AcpSession.create</c> 里 <c>ctx.agents.create({ sessionId, meta: { cwd }, agentOptions })</c>
/// 的桥层接缝：新建会话时把配置投影出的 agentOptions 交给宿主提供的 agent 工厂调用点。
/// </summary>
/// <remarks>
/// <b>它是通知，不是生命周期拥有。</b> 上游工厂返回 <c>AgentHandle</c> 由 <c>AcpSession</c> 持有；
/// 本仓 agent 的创建、<see cref="Dsh.AgentLoop.AgentRegistry.Enter"/> 与销毁都由宿主另一条线负责
/// （判据里用替身钉收到的身份与选项；生产 acp profile 只装 sessions/agents，没有注册 agent factory）。
/// 因此这里只交参数、不接句柄，避免把尚未全量等价的 profile 工厂硬塞进桥而炸掉现有会话语义。
/// </remarks>
public delegate Task AcpAgentCreator(
    string sessionId,
    string cwd,
    Dsh.AgentLoop.AgentOptions? agentOptions);

/// <summary>
/// 上游 <c>AcpSession.resume</c> 里 <c>ctx.agents.resume({ resumeSessionId, agentOptions })</c>
/// 的桥层接缝：恢复会话时把同一份 agentOptions 交给宿主工厂调用点。
/// </summary>
public delegate Task AcpAgentResumer(
    string sessionId,
    string cwd,
    Dsh.AgentLoop.AgentOptions? agentOptions);
