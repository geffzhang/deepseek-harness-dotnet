namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>
/// 把 <see cref="AcpInitialize.Project"/> 的投影落成上游逐字应答。
/// </summary>
/// <remarks>
/// 这里只做 JSON 形状，不读请求、不碰连接。字段名与大小写照
/// <c>bridge.spec.ts:45-58</c> 的完整对象比较。
/// </remarks>
public static class AcpInitializeWire
{
    /// <summary>把一次投影序列化成 <c>initialize</c> 的 result。</summary>
    public static JsonObject ToJsonObject(int requestedVersion, bool imagePromptEnabled)
    {
        var projection = AcpInitialize.Project(requestedVersion, imagePromptEnabled);
        return new JsonObject
        {
            ["protocolVersion"] = projection.ProtocolVersion,
            ["agentInfo"] = new JsonObject
            {
                ["name"] = projection.AgentInfo.Name,
                ["version"] = projection.AgentInfo.Version,
            },
            ["agentCapabilities"] = new JsonObject
            {
                ["mcpCapabilities"] = new JsonObject
                {
                    ["http"] = projection.AgentCapabilities.McpCapabilities.Http,
                },
                ["promptCapabilities"] = new JsonObject
                {
                    ["image"] = projection.AgentCapabilities.PromptCapabilities.Image,
                    ["audio"] = projection.AgentCapabilities.PromptCapabilities.Audio,
                    ["embeddedContext"] = projection.AgentCapabilities.PromptCapabilities.EmbeddedContext,
                },
                ["sessionCapabilities"] = new JsonObject
                {
                    ["close"] = new JsonObject(),
                    ["list"] = new JsonObject(),
                    ["resume"] = new JsonObject(),
                },
            },
            ["authMethods"] = new JsonArray(),
        };
    }
}
