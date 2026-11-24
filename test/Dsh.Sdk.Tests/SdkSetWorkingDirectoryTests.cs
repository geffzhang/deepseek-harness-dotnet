namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// <c>session/working-directory/set</c> 的接线判据（§610）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组补的是"那道门后面有没有东西"。</b> 在此之前 <c>set</c> 的准入半边齐全
/// （闸门、会话校验），但业务体一直是一句 <c>NotSupportedException</c>——
/// 于是"设一个目录"这件事从来没被跑通过。
/// </para>
/// <para>
/// <b>⚠️ 未接线的部署仍然看到原来那句。</b> 接线是部署的事，不是协议的事：
/// 一个没有文件系统的宿主不该因为本片落地而改变它对客户端的说法。
/// </para>
/// </remarks>
public sealed class SdkSetWorkingDirectoryTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private const string SetNotImplemented =
        "working-directory set handler is not implemented (N016)";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject SetParams(string path) =>
        new() { ["sessionId"] = "s", ["path"] = path };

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
    public async Task AWiredWriterReturnsTheCommittedDirectory()
    {
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            imageStore: null,
            directoryWriter: new RecordingDirectoryWriter("/committed")));

        var result = (await pair.B.RequestAsync("session/working-directory/set", SetParams("/target")))
            ?.ToJsonString();

        // 上游 `SessionWorkingDirectoryResult` 只有 `cwd` 一个键。
        Assert.Equal("{\"cwd\":\"/committed\"}", result);
        pair.Close();
    }

    [Fact]
    public async Task ThePathIsForwardedVerbatim()
    {
        // ⚠️ 路径**不在这里规范化**：解析（相对 → 绝对）是写入器的职责，
        //    在这一层 trim 或拼接会让"相对于当前目录"这件事失去依据。
        var writer = new RecordingDirectoryWriter("/out");
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            imageStore: null,
            directoryWriter: writer));

        await pair.B.RequestAsync("session/working-directory/set", SetParams("  rel/child  "));

        Assert.Equal(["  rel/child  "], writer.Paths);
        pair.Close();
    }

    [Fact]
    public async Task AnUnwiredHostKeepsTheOriginalMessage()
    {
        // ⚠️ 未接线 ⇒ 还是 §407 那句，逐字不变。
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader()));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/working-directory/set", SetParams("/target")));

        Assert.Equal(SetNotImplemented, failure.Message);
        pair.Close();
    }

    [Fact]
    public async Task AWriterRejectionPropagates()
    {
        // ⚠️ 写入器抛什么就冒什么——不折成一句"改不了"，
        //    否则"目录不存在"与"没接线"在客户端看来会一模一样。
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            imageStore: null,
            directoryWriter: new RecordingDirectoryWriter("/out") { Failure = "directory does not exist: \"/x\"" }));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/working-directory/set", SetParams("/x")));

        Assert.Contains("does not exist", failure.Message, StringComparison.Ordinal);
        pair.Close();
    }

    [Fact]
    public async Task TheGatesStillWinOverTheWriter()
    {
        // ⚠️ 未初始化时闸门先赢，写入器**一次都不该被调**。
        var writer = new RecordingDirectoryWriter("/out");
        var pair = Pair.Create();
        Wire(pair, new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r"),
            new NoopWorkingDirectoryReader(),
            imageStore: null,
            directoryWriter: writer));

        await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/working-directory/set", SetParams("/target")));

        Assert.Empty(writer.Paths);
        pair.Close();
    }

    /// <summary>记录调用路径并可注入失败的写入器替身。</summary>
    private sealed class RecordingDirectoryWriter(string result) : ISdkWorkingDirectoryWriter
    {
        public List<string> Paths { get; } = [];

        public string? Failure { get; set; }

        public string Write(string sessionId, string path)
        {
            Paths.Add(path);
            if (Failure is not null) throw new InvalidOperationException(Failure);
            return result;
        }
    }
}
