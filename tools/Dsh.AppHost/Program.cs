using Aspire.Hosting;
using ManagedCode.LlmTestServer.Aspire;
using ManagedCode.LlmTestServer.Client;

// §699：开发期编排。端点由 Aspire 注入，不写死 localhost:8080——
// `--llm-url` 正是 §697 给真 HTTP 适配器留的入口。
var builder = DistributedApplication.CreateBuilder(args);

const string key = "test-key";
const string model = "dsh-sim";
var selfCheck = args.Any(argument => string.Equals(argument, "--self-check", StringComparison.Ordinal));

var llm = builder.AddLlmTestServer();

// ⚠️ 时序：脚本必须在桌面开跑之前配好。OnResourceReady 在资源就绪之前跑完，
// 桌面再 WaitFor(llm)，两者串起来——不需要另起一个配置工程。
// 两段 streamChunks 是刻意的：§698 的帧数判据要靠它验真 SSE 分帧。
llm.OnResourceReady(async (resource, _, cancellationToken) =>
{
    var endpoint = resource.GetEndpoint(LlmTestServerResource.HttpEndpointName);
    var url = await endpoint.GetValueAsync(cancellationToken)
        ?? throw new InvalidOperationException("llm-test-server endpoint was not allocated");
    using var http = new HttpClient { BaseAddress = new Uri(url) };
    var control = LlmTestServerClient.Create(http, key);
    await control.ConfigureAsync(
        configuration => configuration
            .RequireBearerToken(key)
            .UseChatModel(model)
            .UseChatScenario("desktop", scenario => scenario
                .ForModel(model)
                .Responds("hello from Aspire", ["hel", "lo from Aspire"])),
        cancellationToken: cancellationToken);
});

var work = Path.Combine(Path.GetTempPath(), "dsh-aspire");
Directory.CreateDirectory(work);
// WithArgs 收的是 object：其中一格是 ReferenceExpression（Aspire 解析成实际 URL）。
var arguments = new List<object>();

if (selfCheck)
{
    // 自检不弹 GUI：跑 §697 那个 --llm-check，结果落文件（WinExe 没有控制台）。
    arguments.AddRange(["--llm-check", Path.Combine(work, "llm-check.txt")]);
}

arguments.AddRange([
    "--llm-url", llm.GetOpenAiEndpoint(),
    "--llm-key", key,
    "--llm-model", model,
    "--workspace", work,
    "--config", Path.Combine(work, "config.json"),
]);

builder.AddDotnetProject("desktop", "../../src/Dsh.Desktop/Dsh.Desktop.csproj")
    .WithArgs([.. arguments])
    .WaitFor(llm)
    // 与参考项目同构：桌面是开发便利，不进部署清单。
    .ExcludeFromManifest();

await builder.Build().RunAsync();
