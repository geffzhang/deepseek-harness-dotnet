namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 呈现模式与它派生出的两件事（§220）：一个事件**不该**变成模型消息，
/// 一次直呼**该**带着路由被拒；以及"默认模式"到底是哪一边。
/// </summary>
/// <remarks>
/// <para>
/// <b>四条判据来自上游那五条里的四条（1972／1999／2007／2016）。</b> 第五条（1991，
/// `maxParallelSubCalls` 非正数）本仓早有判据
/// （<see cref="ToolRuntimeRegistryTests.ADeploymentConfigWithANonPositiveSubCallCapIsRejectedAtConstruction"/>），
/// 这一片只把它旁边那两条"半格"补齐：上游 1999／2007 除了投影面还判了 <c>get(runCode)</c>。
/// </para>
/// <para>
/// <b>为什么"半格"也要补。</b> 上游 2007 判两件事——<c>registry.get(RUN_CODE_NAME)</c> 为
/// <see langword="undefined"/>，且装配出来的提示词里没有 <c>tools:sdk</c> 段。本仓只判了后者
/// （`RunCodeWireTests.NativeModeContributesEverySchemaAndNoSdkSectionNeedingNoRuntime`）。
/// 投影面与可见性面是两条独立的投影链：一个"投影里没有、但 <c>get</c> 拿得到"的实现照样绿，
/// 而模型直呼时走的正是 <c>get</c> 那条。
/// </para>
/// <para>
/// <b>第一条判据的形状与上游不同，但判的是同一句话（`C113`）。</b> 上游写
/// <c>session.append(type, data)</c>——第二参数省略就等于"不进表面"；本仓的
/// <see cref="SurfaceSessionEvent"/> 把这件事做成**类型**：只有五种消息类事件才带
/// <see cref="SurfaceSessionEvent.SurfaceOp"/>，<see cref="UnknownSessionEvent"/> 在类型上就没有
/// 那一格。于是上游"没给 surfaceOp"在这里落成"它不是消息类事件"。
/// </para>
/// </remarks>
public sealed class ModelPresentationTests
{
    /// <summary>上游 1972：一条 <c>tool/ptc-dispatch</c> 事件**不派生**模型消息。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>载荷照着上游写全，因为它"看起来像一条消息"。</b> 那条事件带着 <c>name</c>、
    /// <c>arguments</c> 与一段 <c>content</c>——一个"按 content 猜消息"的派生器正是被这些字段
    /// 骗到的。上游把它钉在 <c>deriveMessages()</c> 上，因为派生历史一旦多出一条，模型下一轮
    /// 就会看见一次它自己没做过的工具调用。
    /// </para>
    /// <para>
    /// <b>正对照是那条 user 消息。</b> 只判"派生长度是 1"而不判那一条是谁，一个把
    /// <c>tool/ptc-dispatch</c> 当成 <c>user</c>、又把真 user 丢掉的实现照样绿。
    /// </para>
    /// </remarks>
    [Fact]
    public void DoesNotDeriveAModelMessageFromAPtcDispatchEvent()
    {
        var session = Session.Create(new SessionId("ptc-derive"));
        session.Append(new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("hi")]))
        {
            SurfaceOp = SurfaceOp.Append,
        });
        session.Append(new UnknownSessionEvent("tool/ptc-dispatch", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["rootCallId"] = "p1",
            ["parentCallId"] = "p1",
            ["subCallId"] = "p1:ptc:1",
            ["name"] = "echo",
            ["arguments"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = "x" },
            ["isError"] = false,
            ["content"] = new object?[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "text",
                    ["text"] = "echo:x",
                },
            },
        }));

        var derived = session.DeriveMessages();

        var message = Assert.Single(derived);
        Assert.Equal(MessageRoles.User, message.Role);
    }

    /// <summary>上游 1999：PTC 模式下直接构造，`run_code` 在册，且并行上限有默认值。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>这条判的其实是"默认值没把装载搞炸"。</b> 上游那句断言只有
    /// <c>registry.get(RUN_CODE_NAME)</c> 有定义；本仓再加一条 <see cref="ToolRuntime.MaxParallelSubCalls"/>
    /// 等于 10——上游那个数是 <c>resolveMaxParallelSubCalls</c> 的缺省，不写出来的话"默认成 0
    /// 但装载没抛"这种实现（守卫写在别处）也能过。
    /// </remarks>
    [Fact]
    public void ADeploymentDefaultOfPtcRegistersRunCodeUnderItsDefaultCap()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());

        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: ToolPresentationMode.Ptc));

        Assert.NotNull(runtime.Get(ToolRuntime.RunCodeName));
        Assert.Equal(10, runtime.MaxParallelSubCalls);
    }

    /// <summary>上游 2007：不给配置就直接构造 ⇒ 默认 native，`run_code` **不在册**。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>投影面那半上游也判，本仓已有</b>（
    /// <see cref="RunCodeWireTests.NativeModeContributesEverySchemaAndNoSdkSectionNeedingNoRuntime"/>）。
    /// 这里补的是**可见性**那半：<c>get(runCode)</c> 为 <see langword="null"/>。两条投影链
    /// 各自都有实现，一条绿不代表另一条绿——上游把两半写进同一条用例，正说明它俩得一起判。
    /// </para>
    /// <para>
    /// <b>本仓的构造器要求一份配置，上游那三条用例都不给。</b> 这不是行为差异：一份全默认的
    /// <see cref="ToolRuntimeConfig"/> 就是上游的"没有配置"（`Mode = Native`、
    /// `MaxParallelSubCalls = 10`），差别只在 C# 侧没有"省略"这个写法。
    /// </para>
    /// </remarks>
    [Fact]
    public void ADeploymentWithoutConfigDefaultsToNativeSoRunCodeIsNotRegistered()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());

        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig());

        Assert.Null(runtime.Get(ToolRuntime.RunCodeName));
    }

    /// <summary>上游 2016：PTC 模式下直呼原生工具，拒绝里**带着路由**。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>文案是这条判据的全部意义。</b> 这个名字**确实**声明给了模型（它就在 SDK 目录里），
    /// 所以一句光秃秃的 <c>unknown tool "write"</c> 读起来像部署坏了；上游的注释原话是
    /// "The denial carries the route instead"。期望值逐字抄 <c>ptc.ts</c> 那句模板：
    /// <c>only `run_code` is callable directly — call `write` from inside a `run_code` program instead</c>。
    /// </para>
    /// <para>
    /// <b>错误身份与文案一起判。</b> code 单独判会把"文案丢了、码还在"放过——那正是模型唯一
    /// 读得到的那一半丢掉了。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DeniesAModelDirectCallUnderPtcWithTheRouteInTheMessage()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: ToolPresentationMode.Ptc));
        runtime.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "write",
            Description = "Write a file.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["text"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, _) => Task.FromResult<object?>("wrote"),
        }));

        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-1"),
            "write",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["text"] = "hello" },
            new AbortController().Signal));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("ToolNotFoundError", failure.Error.Info?.Name);
        Assert.Equal(ToolNotFoundError.ErrorCode, failure.Error.Info?.Code);
        Assert.Equal(
            "unknown tool \"write\": only `run_code` is callable directly — call `write` from inside a `run_code` program instead",
            failure.Error.Message);
        Assert.Equal($"Error: {failure.Error.Message}", Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
    }
}
