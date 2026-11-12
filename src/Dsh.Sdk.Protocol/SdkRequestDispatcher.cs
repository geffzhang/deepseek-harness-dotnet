using System.Text.Json.Nodes;

namespace Dsh.Sdk.Protocol;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:343-377` 的 `handleRequest`：
/// 把一条入站 JSON-RPC 请求按 method 分发到带类型的 handler，并在进入业务层之前
/// 校验 `sessionId` / `path` 的形状；未知方法抛错（由帧层转成 `-32603` 错误帧）。
/// </summary>
/// <remarks>
/// <para>
/// **为什么这一格能先于服务层落地**：`HarnessSdkJsonRpcServer` 的构造与其余方法依赖
/// `ctx.agents` / `ctx.workingDirectory` / `attachments` / `subagents` / `LlmRuntime`
/// 等运行时服务（其中 `subagents` 在本仓尚无工程），整类硬接会同时踩多个 §356 输入缺口。
/// 而 `handleRequest` 只碰 `method` 字符串与 `params` 对象 —— 方法是**线协议契约**的一部分，
/// 属于协议层；具体 handler 才是服务层。所以本仓把它落在 `Dsh.Sdk.Protocol`，
/// 用 <see cref="ISdkRequestHandlers"/> 做依赖倒置：`Dsh.Sdk` 服务层日后实现这套委托即可，
/// 不需要改分发器，也不需要为了落判据去造一堆假服务。
/// ⚠️ 【§392 时效标注】「日后实现」已**部分兑现**：`src/Dsh.Sdk` 工程已建，
/// `initialize` 一个 handler 实现了这套委托（只落零依赖半边），判据整体迁到
/// `test/Dsh.Sdk.Tests`；其余 6 格仍是 `N016` 的 `gap`。依赖倒置本身一条没改。
/// ⚠️ 【§393 时效标注】`resume`／`wait`／working-directory 的形状校验
/// **仍在本层、先于 handler**：新增的未初始化闸门只住在服务层的
/// `RequireInitialized()` 里，畸形参数仍由这里先拒（`resume.spec.ts:197`
/// 的「先 wire identity、后 not initialized」顺序）。分层边界一条没改。
/// </para>
/// <para>
/// 参数校验逐格照上游：`session/resume` 与 working-directory 两格的 `sessionId`
/// 必须是**非空**字符串；`session/wait` 只要求是字符串（空串合法）；
/// working-directory `set` 的 `path` 只要求是字符串（空串合法）。
/// `initialize` / `session/prompt` 不在这一层校验，原样把 params 交给 handler。
/// </para>
/// </remarks>
public sealed class SdkRequestDispatcher(ISdkRequestHandlers handlers)
{
    private readonly ISdkRequestHandlers _handlers = handlers
        ?? throw new ArgumentNullException(nameof(handlers));

    /// <summary>分发一条请求；帧层的 <c>OnRequest</c> 可以直接挂这个方法。</summary>
    public Task<JsonNode?> HandleAsync(string method, JsonObject? parameters)
    {
        var args = parameters ?? new JsonObject();
        switch (method)
        {
            case "initialize":
                return _handlers.InitializeAsync(args);
            case "session/prompt":
                return _handlers.SessionPromptAsync(args);
            case "session/resume":
                return _handlers.SessionResumeAsync(
                    RequiredNonEmpty(args, "sessionId", "session/resume requires a non-empty sessionId string"));
            case "session/wait":
                return _handlers.SessionWaitAsync(
                    RequiredString(args, "sessionId", "session/wait requires a sessionId string"));
            case "session/working-directory/get":
                return _handlers.GetWorkingDirectoryAsync(
                    RequiredNonEmpty(args, "sessionId", "working-directory requests require a non-empty sessionId"));
            case "session/working-directory/set":
            {
                var sessionId = RequiredNonEmpty(
                    args, "sessionId", "working-directory requests require a non-empty sessionId");
                var path = RequiredString(args, "path", "working-directory set requires a path string");
                return _handlers.SetWorkingDirectoryAsync(sessionId, path);
            }
            case "shutdown":
                return _handlers.ShutdownAsync();
            default:
                throw new InvalidOperationException(
                    "unknown DeepSeek Harness SDK runtime method: " + method);
        }
    }

    private static string RequiredString(JsonObject args, string key, string message) =>
        args[key] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new ArgumentException(message);

    private static string RequiredNonEmpty(JsonObject args, string key, string message)
    {
        var text = RequiredString(args, key, message);
        if (text.Length == 0) throw new ArgumentException(message);
        return text;
    }
}

/// <summary>
/// 上游 `HarnessSdkJsonRpcServer` 七个成员方法对应的委托面。
/// 本仓只提供分发骨架，真实实现由 `Dsh.Sdk` 服务层后续落地；
/// 参数形状刻意用 <see cref="JsonObject"/> 而不是 18 个 DTO，避免在没有消费者的
/// 阶段先造「类型面孤岛」（§389 的判定）。
/// </summary>
public interface ISdkRequestHandlers
{
    Task<JsonNode?> InitializeAsync(JsonObject parameters);

    Task<JsonNode?> SessionPromptAsync(JsonObject parameters);

    Task<JsonNode?> SessionResumeAsync(string sessionId);

    Task<JsonNode?> SessionWaitAsync(string sessionId);

    Task<JsonNode?> GetWorkingDirectoryAsync(string sessionId);

    Task<JsonNode?> SetWorkingDirectoryAsync(string sessionId, string path);

    Task<JsonNode?> ShutdownAsync();
}
