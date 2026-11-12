using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Protocol.Tests;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:343-377` `handleRequest` 的一比一落点，
/// 走**真入口**：`JsonRpcLineTransport.OnRequest` → `SdkRequestDispatcher` → 委托。
/// 校验失败由帧层写成 `-32603` 错误帧，判据因此能同时钉住错误码、消息逐字
/// 与「委托根本没被调用」，不是只判「抛了异常」的单元测试。
///
/// ⚠️ 上游各格的校验强度**不一样**，按属性组合逐档对比，不合并成单点：
/// `session/resume` 与 working-directory 的 `sessionId` 要非空；
/// `session/wait` 的 `sessionId` 与 working-directory `set` 的 `path` 只要求是字符串（空串合法）。
/// </summary>
public sealed class SdkRequestDispatcherTests
{
    private static void Wire(Pair pair, RecordingHandlers handlers)
    {
        var dispatcher = new SdkRequestDispatcher(handlers);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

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
    public async Task RoutesAllSevenWireMethodsToTheirOwnHandlerInOrder()
    {
        var pair = Pair.Create();
        var handlers = new RecordingHandlers();
        Wire(pair, handlers);

        (string Method, JsonObject Params)[] cases =
        [
            ("initialize", new JsonObject { ["cwd"] = "/w", ["provider"] = "p", ["model"] = "m" }),
            ("session/prompt", new JsonObject { ["sessionId"] = "main", ["contentBlocks"] = new JsonArray() }),
            ("session/resume", new JsonObject { ["sessionId"] = "main" }),
            ("session/wait", new JsonObject { ["sessionId"] = "main" }),
            ("session/working-directory/get", new JsonObject { ["sessionId"] = "main" }),
            ("session/working-directory/set", new JsonObject { ["sessionId"] = "main", ["path"] = "/tmp" }),
            ("shutdown", new JsonObject()),
        ];

        foreach (var (method, parameters) in cases)
        {
            // 每一趟都真的走过帧层往返，不是直接调分发器。
            Assert.Equal("ok", (await pair.B.RequestAsync(method, parameters))?.GetValue<string>());
        }

        // 位置也是判据：七格逐位相等，错一个路由就会整串错位。
        Assert.Equal(
            [
                "initialize",
                "session/prompt",
                "session/resume|main",
                "session/wait|main",
                "get|main",
                "set|main|/tmp",
                "shutdown",
            ],
            handlers.Calls);

        pair.Close();
    }

    [Fact]
    public async Task RejectsEmptyAndNonStringResumeSessionIdsBeforeAnyHandler()
    {
        var pair = Pair.Create();
        var handlers = new RecordingHandlers();
        Wire(pair, handlers);

        var empty = await FailureAsync(pair, "session/resume", new JsonObject { ["sessionId"] = "" });
        Assert.Equal("session/resume requires a non-empty sessionId string", empty.Message);

        var numeric = await FailureAsync(pair, "session/resume", new JsonObject { ["sessionId"] = 7 });
        Assert.Equal("session/resume requires a non-empty sessionId string", numeric.Message);
        Assert.Empty(handlers.Calls); // 两档都停在分发层，没进业务委托

        // 成功路径正对照：合法 id 能路由、能结算。
        Assert.Equal(
            "ok",
            (await pair.B.RequestAsync("session/resume", new JsonObject { ["sessionId"] = "main" }))
                ?.GetValue<string>());
        Assert.Equal(new[] { "session/resume|main" }, handlers.Calls);

        pair.Close();
    }

    [Fact]
    public async Task WaitRejectsNonStringSessionIdsButAdmitsAnEmptyOne()
    {
        var pair = Pair.Create();
        var handlers = new RecordingHandlers();
        Wire(pair, handlers);

        // 上游 :358 只判 `typeof sessionId !== 'string'`，没有 `length === 0`。
        var bad = await FailureAsync(pair, "session/wait", new JsonObject { ["sessionId"] = 7 });
        Assert.Equal("session/wait requires a sessionId string", bad.Message);
        Assert.Empty(handlers.Calls);

        Assert.Equal(
            "ok",
            (await pair.B.RequestAsync("session/wait", new JsonObject { ["sessionId"] = "" }))
                ?.GetValue<string>());
        Assert.Equal(new[] { "session/wait|" }, handlers.Calls);

        pair.Close();
    }

    [Fact]
    public async Task WorkingDirectoryGetAndSetValidateDifferentParams()
    {
        var pair = Pair.Create();
        var handlers = new RecordingHandlers();
        Wire(pair, handlers);

        // get 不需要 path。
        Assert.Equal(
            "ok",
            (await pair.B.RequestAsync(
                "session/working-directory/get",
                new JsonObject { ["sessionId"] = "main" }))?.GetValue<string>());

        // set 缺 path 被拒。
        var missingPath = await FailureAsync(
            pair, "session/working-directory/set", new JsonObject { ["sessionId"] = "main" });
        Assert.Equal("working-directory set requires a path string", missingPath.Message);

        // get/set 共用的 sessionId 非空校验。
        var emptyId = await FailureAsync(
            pair, "session/working-directory/get", new JsonObject { ["sessionId"] = "" });
        Assert.Equal("working-directory requests require a non-empty sessionId", emptyId.Message);

        // path 只要求是字符串：空串合法（上游 :369 只判 typeof）。
        Assert.Equal(
            "ok",
            (await pair.B.RequestAsync(
                "session/working-directory/set",
                new JsonObject { ["sessionId"] = "main", ["path"] = "" }))?.GetValue<string>());

        Assert.Equal(new[] { "get|main", "set|main|" }, handlers.Calls);
        pair.Close();
    }

    [Fact]
    public async Task UnknownMethodsAreRejectedWithoutTouchingAnyHandler()
    {
        var pair = Pair.Create();
        var handlers = new RecordingHandlers();
        Wire(pair, handlers);

        var failure = await FailureAsync(pair, "no.such.method", new JsonObject());
        Assert.Equal(
            "unknown DeepSeek Harness SDK runtime method: no.such.method",
            failure.Message);
        Assert.Empty(handlers.Calls);

        // 正对照：同一条 transport 随后仍能正常处理一个已知方法。
        Assert.Equal("ok", (await pair.B.RequestAsync("shutdown", new JsonObject()))?.GetValue<string>());
        Assert.Equal(new[] { "shutdown" }, handlers.Calls);

        pair.Close();
    }

    private sealed class RecordingHandlers : ISdkRequestHandlers
    {
        public List<string> Calls { get; } = [];

        public Task<JsonNode?> InitializeAsync(JsonObject parameters)
        {
            Assert.Equal("/w", parameters["cwd"]?.GetValue<string>());
            Calls.Add("initialize");
            return Ok();
        }

        public Task<JsonNode?> SessionPromptAsync(JsonObject parameters)
        {
            Assert.Equal("main", parameters["sessionId"]?.GetValue<string>());
            Calls.Add("session/prompt");
            return Ok();
        }

        public Task<JsonNode?> SessionResumeAsync(string sessionId)
        {
            Calls.Add("session/resume|" + sessionId);
            return Ok();
        }

        public Task<JsonNode?> SessionWaitAsync(string sessionId)
        {
            Calls.Add("session/wait|" + sessionId);
            return Ok();
        }

        public Task<JsonNode?> GetWorkingDirectoryAsync(string sessionId)
        {
            Calls.Add("get|" + sessionId);
            return Ok();
        }

        public Task<JsonNode?> SetWorkingDirectoryAsync(string sessionId, string path)
        {
            Calls.Add("set|" + sessionId + "|" + path);
            return Ok();
        }

        public Task<JsonNode?> ShutdownAsync()
        {
            Calls.Add("shutdown");
            return Ok();
        }

        private static Task<JsonNode?> Ok() =>
            Task.FromResult<JsonNode?>(JsonValue.Create("ok"));
    }
}
