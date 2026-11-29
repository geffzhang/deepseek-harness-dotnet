namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;

/// <summary>
/// `N016` 生产工厂接线：`session/resume` 与 `working-directory/set` 的业务半边
/// 已在仓内实现，真入口必须接上它们，而不是继续说"未接线"。
/// </summary>
public sealed class SdkProductionWiringTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    [Fact]
    public async Task T2423TheProductionFactoryWiresTheResumeAndDirectorySetHandlers()
    {
        var ctx = new Context();
        var llm = new LlmRuntime(ctx);
        llm.RegisterAdapter(["mock"], new MinimalAdapter());
        _ = new AgentRegistry(ctx);

        var pair = Pair.Create();
        var dispatcher = new SdkRequestDispatcher(SdkServer.CreateHandlers(ctx));
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
        try
        {
            Assert.Equal(
                ServerInfoJson,
                (await pair.B.RequestAsync("initialize", new JsonObject
                {
                    ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock",
                }))?.ToJsonString());

            // 接上真 opener 后，空表档到达 AgentRegistry 的 fail-loud，而不是"未接线"。
            var resume = await FailureAsync(pair, "session/resume", new JsonObject { ["sessionId"] = "s" });
            Assert.Equal("no agent factory registered (load an agent-loop plugin)", resume);

            // 接上真 writer 后，先撞会话目录的 unknown，而不是"未接线"。
            var set = await FailureAsync(pair, "session/working-directory/set", new JsonObject
            {
                ["sessionId"] = "s", ["path"] = ".",
            });
            Assert.Equal("unknown SDK session: s", set);
        }
        finally
        {
            pair.Close();
            await ctx.Fiber.DisposeAsync();
        }
    }

    private sealed class MinimalAdapter : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield break;
        }
    }

    private static async Task<string> FailureAsync(Pair pair, string method, JsonObject parameters)
    {
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync(method, parameters));
        Assert.Equal(-32603, failure.Code);
        return failure.Message;
    }
}
