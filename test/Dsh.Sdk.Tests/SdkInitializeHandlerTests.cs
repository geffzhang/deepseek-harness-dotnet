using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// 上游 `server.spec.ts:1045`／`:1065` 的 `initialize` 线边界校验，
/// 走**帧层真入口**：`JsonRpcLineTransport.OnRequest` → `SdkRequestDispatcher`
/// → `SdkInitializeHandler`。校验失败由帧层写成 `-32603`，
/// 判据同时钉错误码、消息逐字、以及「配置快照没被写过」。
///
/// ⚠️ 按属性组合逐档对比，不合并成单点：
/// `reasoningEffort` 缺省合法 / 给了就必须非空字符串；
/// `maxTokens` 缺省合法 / 给了就必须是正的安全整数（上界 2^53-1）。
///
/// ⚠️ 【§392 迁移】本文件从 `test/Dsh.Sdk.Protocol.Tests/` 整体迁到服务层测试工程，
/// 只改命名空间与 using：四条断言、期望字面量、双向正对照、逐格 fail-loud 逐字未改。
/// `SdkInitializeHandler` 由父命名空间 `Dsh.Sdk` 解析；`Pair` 是本工程的最小 wire 副本，
/// 帧层 `JsonRpcLineTransport`／`SdkRequestDispatcher`／`JsonRpcResponseError` 仍需显式 using。
/// </summary>
public sealed class SdkInitializeHandlerTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static void Wire(Pair pair, SdkInitializeHandler handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static async Task<JsonRpcResponseError> FailureAsync(
        Pair pair,
        string method,
        JsonObject? parameters)
    {
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync(method, parameters));
        Assert.Equal(-32603, failure.Code);
        return failure;
    }

    [Fact]
    public async Task RejectsMalformedReasoningEffortAtTheWireBoundary()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        JsonNode?[] malformed =
        [
            JsonValue.Create(string.Empty),
            JsonValue.Create(7),
            JsonValue.Create(false),
        ];
        foreach (var value in malformed)
        {
            var parameters = Baseline();
            parameters["reasoningEffort"] = value?.DeepClone();
            var failure = await FailureAsync(pair, "initialize", parameters);
            Assert.Equal(
                "initialize reasoningEffort must be a non-empty string",
                failure.Message);
        }
        Assert.False(handler.Initialized); // 校验失败不得写配置快照

        // 双向正对照：缺省合法、非空字符串也合法。
        Assert.Equal(ServerInfoJson, (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        Assert.True(handler.Initialized);
        Assert.Null(handler.Route.ReasoningEffort);

        var withEffort = Baseline();
        withEffort["reasoningEffort"] = "high";
        Assert.Equal(ServerInfoJson, (await pair.B.RequestAsync("initialize", withEffort))?.ToJsonString());
        Assert.Equal("high", handler.Route.ReasoningEffort);

        pair.Close();
    }

    [Fact]
    public async Task RejectsInvalidMaxTokensAtTheWireBoundary()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        JsonNode?[] malformed =
        [
            JsonValue.Create(0),
            JsonValue.Create(-1),
            JsonValue.Create(1.5),
            JsonValue.Create(9007199254740992L), // 2^53，超出 JS 安全整数
            JsonValue.Create("123"),
        ];
        foreach (var value in malformed)
        {
            var parameters = Baseline();
            parameters["maxTokens"] = value?.DeepClone();
            var failure = await FailureAsync(pair, "initialize", parameters);
            Assert.Equal(
                "initialize maxTokens must be a positive safe integer",
                failure.Message);
        }
        Assert.False(handler.Initialized);

        // 双向正对照：普通正值与安全整数上界都要放行。
        var ordinary = Baseline();
        ordinary["maxTokens"] = 123;
        Assert.Equal(ServerInfoJson, (await pair.B.RequestAsync("initialize", ordinary))?.ToJsonString());
        Assert.Equal(123, handler.Route.MaxTokens);

        var atCeiling = Baseline();
        atCeiling["maxTokens"] = 9007199254740991L;
        Assert.Equal(ServerInfoJson, (await pair.B.RequestAsync("initialize", atCeiling))?.ToJsonString());
        Assert.Equal(9007199254740991L, handler.Route.MaxTokens);

        pair.Close();
    }

    [Fact]
    public async Task ReturnsWireStableServerIdentityAndStoresTheResolvedRoute()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        var parameters = new JsonObject
        {
            ["cwd"] = "relative/child",
            ["provider"] = "mock",
            ["model"] = "plain-model",
            ["reasoningEffort"] = "high",
            ["maxTokens"] = 123,
        };

        var result = await pair.B.RequestAsync("initialize", parameters);

        Assert.Equal(ServerInfoJson, result?.ToJsonString());
        Assert.True(handler.Initialized);
        // `resolve(params.cwd)` 的等价后果：相对路径要变成绝对路径。
        Assert.Equal(Path.GetFullPath("relative/child"), handler.Route.Cwd);
        Assert.Equal("mock", handler.Route.Provider);
        Assert.Equal("plain-model", handler.Route.Model);
        Assert.Equal("high", handler.Route.ReasoningEffort);
        Assert.Equal(123, handler.Route.MaxTokens);

        pair.Close();
    }

    [Fact]
    public async Task UnimplementedHandlersFailLoudlyInsteadOfSilentlySucceeding()
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader());
        Wire(pair, handler);

        // ⚠️ 【§393 前置补齐】本片新增的未初始化闸门会挡住下面前五格；
        // 要判「handler 自己 fail-loud」就必须先成功走完 handshake。
        // 本条的断言逐字未改，只补造情形的一步；闸门两档由
        // `SdkInitializationGateTests` 逐格判，不在这一条里重复报数。
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        Assert.True(handler.Initialized);

        // 用合法参数穿过分发器的校验，才能证明是 handler 自己 fail-loud。
        //
        // ⚠️ **【§609】`session/prompt` 已从这张清单移出**：它现在会真的投一条消息
        // （纯文本路径已实现）。它自己的处置由 `SdkPromptDeliveryTests` 判。
        (string Method, JsonObject Params)[] pending =
        [
            // 【§401】`r` 缺席 ⇒ 仍走 fail-loud，本条的 Assert.Contains 逐字未改。
            ("session/resume", new JsonObject { ["sessionId"] = "r" }),
            // ⚠️ 【§612】`session/wait` 已移出这张清单：它现在**成功返回 `{}`**（退化实现）。
            //    它在**未初始化**档仍被闸门挡住，那一档由 `SdkInitializationGateTests` 判。
            ("session/working-directory/get", new JsonObject { ["sessionId"] = "s" }),
            ("session/working-directory/set", new JsonObject { ["sessionId"] = "s", ["path"] = "/tmp" }),
            // ⚠️ 【§613】`shutdown` 已从这张清单移出：它现在**成功返回 `{}`**（幂等、退化实现）。
        ];

        foreach (var (method, parameters) in pending)
        {
            var failure = await FailureAsync(pair, method, parameters);
            Assert.Contains("is not implemented (N016)", failure.Message);
        }

        pair.Close();
    }
}
