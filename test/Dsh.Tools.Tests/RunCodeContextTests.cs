namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Ptc.Runtime;

/// <summary>上游 1446／1479：子调用带回来的上下文走哪条路，两个方向各一条判据。</summary>
/// <remarks>
/// <para>
/// <b>它们判的是同一件事的两端。</b> 子调用的"附加内容"有两条出口：图像类**最终内容**
/// 转成一条 <c>ptc-mode</c> 上下文（上游 1412，§214 已落地），而 <c>post-execute</c> 给的
/// <c>additionalContexts</c> 原样挂到 <c>run_code</c> 的结论上。两条都靠"延迟上下文"这一个通道，
/// 于是最容易出的错是**把该丢的也延迟了**（图像已经被策略拿掉，却还挂一条空的图像消息）
/// 或**把该留的也丢了**（运行失败 ⇒ 整棵结论被重建成失败，顺手把上下文扔掉）。
/// </para>
/// <para>
/// <b>1479 的重心不是"失败"，是"失败之后上下文还在"。</b> 上游那句断言在
/// <c>isError</c> 之后紧接着判一整个用户消息（<c>id</c> 任意、<c>role</c>、内容、来源），
/// 因为它要的是**同一个对象**流到了结论上——一次"重建失败结论"的实现最容易在这里少一格。
/// </para>
/// </remarks>
public sealed class RunCodeContextTests
{
    /// <summary>上游 1446：被嵌套 <c>post-execute</c> 拿掉的图像不再延迟。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>上游在一条 <c>it</c> 里跑两种决定（两次执行）。</b> <c>block</c> 把结论换成失败、
    /// <c>replace</c> 把内容换成一段文本——两条路都必须让"带图像 ⇒ 延迟"这个判断**看不到图像**。
    /// 少判任一格，一个"先延迟、后判决定"的实现照样绿：那条空图像消息会挂到下一次请求上。
    /// </remarks>
    [Fact]
    public async Task DoesNotDeferImagesRemovedByANestedPostExecuteDecision()
    {
        foreach (var decision in (string[])["block", "replace"])
        {
            var setup = await RunCodeHarness.MountedAsync($"nested-image-{decision}");
            RegisterImageTool(setup);

            _ = setup.Context.On(ToolEvents.PostExecute, args => DecidedAsync(args, decision));

            setup.Runtime.Behavior = async request =>
            {
                // 上游 `.catch(() => undefined)`：被 block 之后程序这一句是抛的，程序自己吞掉。
                try
                {
                    await request.Bindings[0].Functions["image_result"](new JsonObject()).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    // 拦下就是这条路；判据要的是"它没带来上下文"，不是"它没抛"。
                }

                return new PtcRunResult([], JsonValue.Create("done"));
            };

            var result = await RunCodeHarness.Within(
                RunCodeHarness.RunAsync(setup, "program", agent: setup.Agent),
                $"run_code to drop the image removed by {decision}");

            var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
            Assert.Null(success.AdditionalContexts);
        }
    }

    /// <summary>上游 1479：嵌套派发之后程序失败，子调用带回来的上下文仍然保留。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task KeepsSubCallContextsWhenTheRunFailsAfterTheNestedDispatch()
    {
        var setup = await RunCodeHarness.MountedAsync("nested-context-on-failure");

        _ = setup.Context.On(ToolEvents.PostExecute, args => AcceptWithContextAsync(args));

        setup.Runtime.Behavior = async request =>
        {
            await request.Bindings[0].Functions["echo"](
                new JsonObject { ["value"] = "x" }).ConfigureAwait(false);

            return new PtcRunResult(
                [],
                Error: new PtcRunFailure(PtcFailureKind.Exception, "program failed later"));
        };

        var result = await RunCodeHarness.Within(
            RunCodeHarness.RunAsync(setup, "program", agent: setup.Agent),
            "run_code to fail after a nested dispatch kept its context");

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        var context = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<UserMessage>>(failure.AdditionalContexts));
        Assert.False(string.IsNullOrEmpty(context.Id.Value));
        Assert.Equal(MessageRoles.User, context.Role);
        Assert.Equal("nested context", Assert.IsType<TextBlock>(context.Content[0]).Text);
        Assert.Equal("test", context.Source.Kind);
    }

    /// <summary>装一只返回一张图的内容工具（与 §214 那条判据同一份夹具）。</summary>
    /// <param name="setup">这次装配。</param>
    private static void RegisterImageTool(RunCodeHarness.Setup setup) =>
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "image_result",
            Description = "Return one durable image.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, _) =>
                [
                    new TextBlock("image result"),
                    new ImageBlock(new ImageAttachmentRef(
                        new AttachmentId("sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
                        ImageMediaType.Png,
                        1,
                        1,
                        1)),
                ]),
            Execute = (_, _) => Task.FromResult<object?>("image result"),
        }));

    /// <summary>上游那段 <c>post-execute</c>：只对 <c>image_result</c> 出手，别的一律放行。</summary>
    /// <param name="args">瀑布参数：<c>[execution, result, next]</c>。</param>
    /// <param name="decision">上游那个循环的两个值。</param>
    /// <returns>这条派发的决定。</returns>
    private static async Task<object?> DecidedAsync(object?[] args, string decision)
    {
        if (Assert.IsType<ToolExecution>(args[0]).Name != "image_result")
        {
            return await Next(args).ConfigureAwait(false);
        }

        return decision == "block"
            ? PostToolDecisions.Block([new TextBlock("blocked")])
            : PostToolDecisions.Replace([new TextBlock("replaced")]);
    }

    /// <summary>上游那段 <c>post-execute</c>：接受 <c>echo</c>，并附一条上下文。</summary>
    /// <param name="args">瀑布参数：<c>[execution, result, next]</c>。</param>
    /// <returns>这条派发的决定。</returns>
    private static async Task<object?> AcceptWithContextAsync(object?[] args)
    {
        if (Assert.IsType<ToolExecution>(args[0]).Name != "echo")
        {
            return await Next(args).ConfigureAwait(false);
        }

        return PostToolDecisions.Accept(
            [new UserMessage(
                new MessageId("nested-context"),
                [new TextBlock("nested context")],
                new OpaqueMessageSource("test", "{\"kind\":\"test\"}"))]);
    }

    /// <summary>把瀑布交给下一个监听器（或默认内容提供者）。</summary>
    /// <param name="args">瀑布参数。</param>
    /// <returns>下一个监听器给出的结论。</returns>
    /// <remarks><b>必须解一层 <c>Task</c>。</b> <c>next</c> 返回的是装箱的
    /// <c>Task&lt;object?&gt;</c>，直接返回它会让调用方拿到一个 <c>Task</c> 而不是内容。</remarks>
    private static async Task<object?> Next(object?[] args)
    {
        var next = ((Func<object?>)args[^1]!)();
        return next is Task<object?> task ? await task.ConfigureAwait(false) : next;
    }
}
