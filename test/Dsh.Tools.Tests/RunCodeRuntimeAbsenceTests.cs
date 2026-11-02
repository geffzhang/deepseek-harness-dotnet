namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 缺运行时：一次**结构化**的失败，不是崩溃（上游 1610）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它与「装配时缺运行时」是两件事。</b> `RunCodeWireTests` 那两条判的是**读提示词**这条路：
/// 没有运行时时 `Assemble()` 抛 <see cref="InvalidOperationException"/>（上游 443／448）。
/// 这一条判的是**执行**这条路：调用真的发出去了，注册表必须把它结算成
/// <see cref="ToolExecutionResult.Failure"/>（带 <c>Error: </c> 信封的模型可读内容），
/// 而不是让异常穿透 <c>execute</c>。
/// </para>
/// <para>
/// <b>上游只判 <c>toContain('requires a PTC runtime')</c>，这里判整句。</b> 这条消息同时给出
/// 两种修法（装 provider 或改回 native），子串断言在"两种修法剩一种"时照样绿——
/// 而那正是模型按提示去修配置时会踩空的地方。
/// </para>
/// </remarks>
public sealed class RunCodeRuntimeAbsenceTests
{
    private const string RunCode = ToolRuntime.RunCodeName;

    /// <summary>上游 1610：没有运行时 ⇒ 结构化 isError，不是崩溃。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task FailsStructurallyInsteadOfCrashingWhenNoRuntimeIsMounted()
    {
        var (_, runtime) = await MountedWithoutRuntimeAsync();

        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-1"),
            RunCode,
            Arguments("program"),
            new AbortController().Signal));

        // ① 没有异常穿透：结论是**结算过**的失败（这一步本身就是"不是崩溃"）。
        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);

        // ② 消息是整句：两种修法都在，措辞逐字。
        Assert.Equal(
            "dsh-tools: mode \"ptc\" requires a PTC runtime — load a ctx.ptcRuntime "
            + "implementation (e.g. @deepseek-ai/dsh-ptc-runtime-node) or set tools mode to \"native\"",
            failure.Error.Message);

        // ③ 模型看到的那一块带 `Error: ` 信封。
        Assert.Equal($"Error: {failure.Error.Message}", RunCodeHarness.TextOf(result));

        // ④ 这次失败没有可路由身份：它不是 harness 错误，模型该读文案而不是按 code 分流。
        Assert.Null(failure.Error.Info);
    }

    /// <summary>正对照：同一个程序、同一份参数，装上运行时之后就**不是**这条失败。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>没有这一条，上一条会因为"任何失败"而绿。</b> 判据只判"失败"与"文案"，而一个把
    /// <c>run_code</c> 整条路径写坏的实现同样产出失败；正对照要求同一条路在正常运行时装上
    /// 运行时能走完，失败文案里也不再出现那句话。
    /// </remarks>
    [Fact]
    public async Task RunsTheSameProgramOnceARuntimeIsMounted()
    {
        var setup = await RunCodeHarness.MountedAsync();

        var result = await RunCodeHarness.RunAsync(setup, "program");

        _ = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        Assert.DoesNotContain(
            "requires a PTC runtime",
            RunCodeHarness.TextOf(result),
            StringComparison.Ordinal);
    }

    /// <summary>装一份 `mode: 'ptc'` 的注册表，**故意不装** PTC 运行时。</summary>
    /// <returns>装配好的上下文与注册表。</returns>
    /// <remarks>
    /// <b>与上游那份夹具一样，这里不装 `workingDirectory`／会话。</b> 上游 1610 装了
    /// `provideWorkingDirectoryFixture`，可它调的是一个**没有主体**的 `runCode`，那两个服务
    /// 一次都不会被读到——本仓同理：运行时检查排在 <c>run()</c> 的第一步之前，读服务的代码
    /// 根本到不了。
    /// </remarks>
    private static async Task<(Context Context, ToolRuntime Runtime)> MountedWithoutRuntimeAsync()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new Dsh.SystemPrompt.SystemPromptConfig());

        // 有界等待：插件激活挂住时**变红**，不是让整份判据停在 `Starting:`（§213 的教训）。
        await RunCodeHarness.Within(
            ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["mode"] = "ptc",
            }).AwaitAsync(),
            "the tools plugin to activate");

        return (ctx, ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!);
    }

    /// <summary>这次调用的参数表（`description` 与运行时的存在性无关，先过它）。</summary>
    /// <param name="code">程序正文。</param>
    /// <returns>参数字典。</returns>
    private static IReadOnlyDictionary<string, object?> Arguments(string code) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = code,
            ["description"] = "Run the test program",
        };
}
