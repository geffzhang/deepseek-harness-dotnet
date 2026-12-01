namespace Dsh.Acp;

/// <summary>
/// <c>initialize</c> 应答里的 <c>agentInfo</c>：上游两个字面量，不接受客户端覆盖。
/// </summary>
/// <param name="Name">上游固定名。</param>
/// <param name="Version">上游固定版本。</param>
public sealed record AcpInitializeAgentInfo(string Name, string Version);

/// <summary>MCP 能力广告；上游只开 HTTP。</summary>
/// <param name="Http">是否声明 HTTP 传输。</param>
public sealed record AcpMcpCapabilities(bool Http);

/// <summary>prompt 能力广告；只有 image 随路由和存储翻转。</summary>
public sealed record AcpPromptCapabilities(bool Image, bool Audio, bool EmbeddedContext);

/// <summary>三个空对象能力标记；用零字段记录表达上游的 <c>{}</c>。</summary>
public sealed record AcpEmptySessionCapability
{
    /// <summary>唯一实例。</summary>
    public static AcpEmptySessionCapability Instance { get; } = new();
}

/// <summary>会话能力广告；close/list/resume 都只宣告支持，没有载荷。</summary>
public sealed record AcpSessionCapabilities(
    AcpEmptySessionCapability Close,
    AcpEmptySessionCapability List,
    AcpEmptySessionCapability Resume);

/// <summary>完整能力面。</summary>
public sealed record AcpAgentCapabilities(
    AcpMcpCapabilities McpCapabilities,
    AcpPromptCapabilities PromptCapabilities,
    AcpSessionCapabilities SessionCapabilities);

/// <summary>
/// <c>initialize</c> 应答的纯投影。不是 handler：不读请求、不碰连接、不做认证。
/// </summary>
/// <param name="ProtocolVersion">服务端协议版本；客户端给什么都是这个值。</param>
/// <param name="AgentInfo">固定的代理身份。</param>
/// <param name="AgentCapabilities">能力广告。</param>
/// <param name="AuthMethods">上游恒为空数组。</param>
public sealed record AcpInitializeResponse(
    int ProtocolVersion,
    AcpInitializeAgentInfo AgentInfo,
    AcpAgentCapabilities AgentCapabilities,
    IReadOnlyList<string> AuthMethods);

/// <summary>
/// 上游 <c>index.ts</c> 的 <c>initialize</c> 响应投影：<c>authenticate</c> 是无操作，
/// <c>protocolVersion</c> 不随客户端请求变化，唯一变量是已经算好的 image 能力位。
/// </summary>
public static class AcpInitialize
{
    /// <summary>
    /// SDK 1.4.0 的 <c>PROTOCOL_VERSION</c>。上游是单版本服务端，
    /// “同版本”与“不支持时取最新”两支都归到 1。
    /// </summary>
    public const int ProtocolVersion = 1;

    /// <summary>上游固定代理名。</summary>
    public const string AgentName = "deepseek-harness-acp";

    /// <summary>上游固定代理版本。</summary>
    public const string AgentVersion = "0.0.1";

    /// <summary>
    /// 构造一次 <c>initialize</c> 应答。
    /// </summary>
    /// <param name="requestedVersion">客户端给的版本；上游忽略，仅为判“不跟随请求”留观察面。</param>
    /// <param name="imagePromptEnabled">由已落地的 <c>AcpContent.SupportsAcpImagePrompts</c> 算出的能力位。</param>
    public static AcpInitializeResponse Project(int requestedVersion, bool imagePromptEnabled) => new(
        ProtocolVersion,
        new AcpInitializeAgentInfo(AgentName, AgentVersion),
        new AcpAgentCapabilities(
            new AcpMcpCapabilities(Http: true),
            new AcpPromptCapabilities(imagePromptEnabled, Audio: false, EmbeddedContext: false),
            new AcpSessionCapabilities(
                AcpEmptySessionCapability.Instance,
                AcpEmptySessionCapability.Instance,
                AcpEmptySessionCapability.Instance)),
        []);
}
