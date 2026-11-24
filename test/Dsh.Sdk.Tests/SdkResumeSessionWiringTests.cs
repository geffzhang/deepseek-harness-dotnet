namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// <c>session/resume</c> 的接线判据（§611）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组补的是"恢复那条门后面有没有东西"。</b> 在此之前 <c>resume</c> 的准入半边
/// 齐全（闸门、<c>already open</c>），但业务体一直是一句 <c>NotSupportedException</c>。
/// </para>
/// <para>
/// <b>⚠️ 未接线的部署仍然看到原来那句。</b> 与 §610 同一条理由：
/// 接不接线是部署的事，不是协议的事。
/// </para>
/// </remarks>
public sealed class SdkResumeSessionWiringTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private const string ResumeNotImplemented =
        "session/resume handler is not implemented (N016)";

    private const string AlreadyOpen = "SDK session is already open or opening: ";

    private static JsonObject Baseline() =>
        new()
        {
            ["cwd"] = ".",
            ["provider"] = "mock",
            ["model"] = "mock",
            ["reasoningEffort"] = "high",
            ["maxTokens"] = 4096,
        };

    private static JsonObject Resume(string sessionId) => new() { ["sessionId"] = sessionId };

    private static void Wire(Pair pair, SdkInitializeHandler handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static async Task<Pair> ReadyAsync(SdkInitializeHandler handler)
    {
        var pair = Pair.Create();
        Wire(pair, handler);
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        return pair;
    }

    [Fact]
    public async Task AWiredOpenerReturnsAnEmptyResult()
    {
        // ⚠️ 上游 `resume` 返回**空对象**，不是 `{"cwd":...}`——恢复的产出是"代理就绪"。
        //    多给一个键会让客户端以为那是一次目录查询的结果。
        var opener = new RecordingOpener();
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            sessionOpener: opener));

        var result = (await pair.B.RequestAsync("session/resume", Resume("r")))?.ToJsonString();

        Assert.Equal("{}", result);
        Assert.Equal(["r"], opener.Opened);
        pair.Close();
    }

    [Fact]
    public async Task TheHandshakeRouteIsForwardedToTheOpener()
    {
        // ⚠️ 恢复出来的代理必须用**与握手同一个模型**，否则一次 resume 会悄悄换掉模型。
        var opener = new RecordingOpener();
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            sessionOpener: opener));

        await pair.B.RequestAsync("session/resume", Resume("r"));

        var route = Assert.Single(opener.Routes);
        Assert.Equal("mock", route.Provider);
        Assert.Equal("mock", route.Model);
        Assert.Equal("high", route.ReasoningEffort);
        Assert.Equal(4096L, route.MaxTokens);
        pair.Close();
    }

    [Fact]
    public async Task AnAlreadyOpenSessionIsRejectedBeforeTheOpenerRuns()
    {
        // ⚠️ `already open` 那道门必须**先赢**：让它走到开启器会白开一条会话。
        var opener = new RecordingOpener();
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub { Present = true },
            new NoopWorkingDirectoryReader(),
            sessionOpener: opener));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/resume", Resume("s")));

        Assert.Equal(AlreadyOpen + "s", failure.Message);
        Assert.Empty(opener.Opened);
        pair.Close();
    }

    [Fact]
    public async Task AnUnwiredHostKeepsTheOriginalMessage()
    {
        // ⚠️ 未接线 ⇒ 还是 §401 那句，逐字不变。
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader()));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/resume", Resume("r")));

        Assert.Equal(ResumeNotImplemented, failure.Message);
        pair.Close();
    }

    [Fact]
    public async Task AnOpenerFailurePropagates()
    {
        // ⚠️ 恢复失败原样冒出去——折成一句"恢复失败"会让调用方分不清
        //    "没有这条会话"与"会话被别的进程占着"。
        var opener = new RecordingOpener { Failure = "session is owned by another process" };
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            sessionOpener: opener));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/resume", Resume("r")));

        Assert.Contains("owned by another process", failure.Message, StringComparison.Ordinal);
        pair.Close();
    }

    [Fact]
    public async Task TheShutdownGateWinsOverTheOpener()
    {
        // ⚠️ shutdown 之后 resume 被门拦下，开启器一次都不该被调。
        var opener = new RecordingOpener();
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            sessionOpener: opener));

        // ⚠️ 【§613】`shutdown` 现在成功返回 `{}`，但它已经置了 `_shuttingDown`——
        //    下面那条 `resume` 被门挡下才是这条判据真正要的后果。
        Assert.Equal("{}", (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString());

        await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/resume", Resume("r")));

        Assert.Empty(opener.Opened);
        pair.Close();
    }

    [Fact]
    public void TheRouteConversionKeepsEveryField()
    {
        // ⚠️ 直接判转换本身（不是"替身收到了什么"）——这是 M2/M5 首轮 GREEN 暴露的缺口。
        var options = AgentRegistrySessionOpener.ToAgentOptions(
            new SdkInitializeRoute(".", "p", "m", "high", 4096));

        Assert.Equal("p", options.Provider);
        Assert.Equal("m", options.Model);
        Assert.Equal("high", options.ReasoningEffort?.Value);
        Assert.Equal(4096, options.MaxTokens);
    }

    [Fact]
    public void AnOmittedReasoningEffortStaysNull()
    {
        // ⚠️ 缺席与空串不是一回事：把 `null` 变成一个空的 brand 会告诉适配器
        //    "用户要求了某种强度"，而那是一次凭空发明的要求。
        var options = AgentRegistrySessionOpener.ToAgentOptions(
            new SdkInitializeRoute(".", "p", "m", null, null));

        Assert.Null(options.ReasoningEffort);
        Assert.Null(options.MaxTokens);
    }

    [Fact]
    public void AnOutOfRangeMaxTokensIsRejectedRatherThanTruncated()
    {
        // ⚠️ 静默截断会让每次请求的 token 上限变成一个用户没要求的数——
        //    而那个数不报错，只会让长回答被莫名其妙地切短。
        var failure = Assert.Throws<InvalidOperationException>(
            () => AgentRegistrySessionOpener.ToAgentOptions(
                new SdkInitializeRoute(".", "p", "m", null, (long)int.MaxValue + 1)));

        Assert.Contains("out of range", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANegativeMaxTokensIsRejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => AgentRegistrySessionOpener.ToAgentOptions(
                new SdkInitializeRoute(".", "p", "m", null, -1)));
    }

    /// <summary>记录调用并可注入失败的开启器替身。</summary>
    private sealed class RecordingOpener : ISdkSessionOpener
    {
        public List<string> Opened { get; } = [];

        public List<SdkInitializeRoute> Routes { get; } = [];

        public string? Failure { get; set; }

        public Task OpenAsync(string sessionId, SdkInitializeRoute route)
        {
            Opened.Add(sessionId);
            Routes.Add(route);
            if (Failure is not null)
            {
                throw new InvalidOperationException(Failure);
            }

            return Task.CompletedTask;
        }
    }
}
