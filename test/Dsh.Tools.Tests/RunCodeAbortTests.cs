namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Ptc.Runtime;

using static Dsh.Tools.Tests.RunCodeHarness;

/// <summary>
/// 取消面：信号在**三个不同时刻**响起来时，注册表分别交出什么（§219）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三条判据全部 1:1 抄上游 <c>ptc.spec.ts</c>：</b>
/// <c>short-circuits a pre-aborted outer signal before the PTC runtime</c>（1928）、
/// <c>reports cancellation after rejecting a late binding without dispatching it</c>（1952）、
/// <c>routes a pre-aborted collapsed call through ABORTED_BEFORE_DISPATCH</c>（2037）。
/// 期望值一律抄**字面量**：<c>tool call aborted before dispatch</c> / <c>tool call aborted</c>、
/// <c>AbortError</c> / <c>ABORTED_BEFORE_DISPATCH</c> / <c>ABORTED</c>。
/// </para>
/// <para>
/// <b>为什么这一片值得单独写：三个时刻落在三段不同的代码上，而它们的文案只差四个词。</b>
/// 派发前就中止走 <c>PrepareExecutionAsync</c> 的 <c>callerCancelled</c>；运行中途中止走
/// <c>DispatchBodyAsync</c> 末尾那个 <c>signal.IsAborted</c>；折叠的直呼走
/// <c>CreateExecution</c> 里那个三元。§216 的缺口表把这三条列成"判的是另外三个入口"，
/// 正因为**任何一条单独绿着都不能说明另两条存在**——它们的最终文案在三种实现下都可能一样
/// （统一写成"被取消"），差别是"运行时到底被调过没有"、"绑定到底被拒了没有"、
/// "工具到底跑过没有"。
/// </para>
/// <para>
/// <b>正对照不是凑数。</b> 第一条的替身运行时对"已中止的信号"会如实返回
/// <see cref="PtcFailureKind.Abort"/> 的失败（上游原话："The fake honors the seam contract for an
/// already-aborted signal"），于是"短路了"与"没短路、由运行时报的错"这两条路的结论分得开；
/// 第三条在同一用例里先把同一次直呼**不中止**地跑一遍，钉住"码不是 <c>UNKNOWN_TOOL</c>"。
/// </para>
/// </remarks>
public sealed class RunCodeAbortTests
{
    /// <summary>上游 1928：外层信号已经中止 ⇒ 运行时**一次都没被调用**。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>观察面是 <c>LastRequest</c>，不是结论文案。</b> 一个"进了运行时才发现信号响了"的实现
    /// 也能把结论写成 <c>aborted before dispatch</c>（谁都能 catch 住再编一条），但那样
    /// <see cref="ScriptedRuntime.LastRequest"/> 会留下痕迹——上游用的是同一条判据
    /// （<c>expect(runtime.lastRequest).toBeUndefined()</c>）。
    /// </para>
    /// <para>
    /// <b><c>echo</c> 那条断言是第二个入口。</b> <c>run_code</c> 短路之后，程序里的
    /// <c>echo</c> 自然一次都不该跑；它在这里的作用是分清"短路发生在桥之前"与
    /// "短路发生在桥里"——后者会先绑定、再被拒，绑定这一步本身不记账，于是只有
    /// 真正派发过才看得见。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ShortCircuitsAPreAbortedOuterSignalBeforeThePtcRuntime()
    {
        var setup = await MountedAsync();

        // 替身如实履行接缝契约：拿到一条已中止的信号就报 abort。这条**是正对照**——
        // 真被派发时结论会是 `code run failed (abort)`，与要判的那条区分得开。
        setup.Runtime.Behavior = request => Task.FromResult(
            request.Signal!.IsAborted
                ? new PtcRunResult(
                    [],
                    Error: new PtcRunFailure(PtcFailureKind.Abort, request.Signal.Reason?.ToString() ?? "aborted"))
                : new PtcRunResult([], JsonValue.Create("unreachable")));

        var controller = new AbortController();
        _ = controller.Abort("too-late");
        var result = await RunAsync(setup, "program", signal: controller.Signal);

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("tool call aborted before dispatch", failure.Error.Message);
        Assert.Equal(ToolOutcomes.AbortedName, failure.Error.Info?.Name);
        Assert.Equal(ToolOutcomes.AbortedBeforeDispatchCode, failure.Error.Info?.Code);
        Assert.Equal("Error: tool call aborted before dispatch", TextOf(result));

        Assert.Null(setup.Runtime.LastRequest);
        Assert.Empty(setup.EchoCalls);
    }

    /// <summary>上游 1952：运行中途中止 ⇒ 迟到的绑定被拒，且这次调用**一次都没派发**。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>这一条的结论是 <c>ABORTED</c>，不是 <c>ABORTED_BEFORE_DISPATCH</c>。</b> 程序已经跑起来了
    /// （运行时真的被调用、真的返回了一个值），所以取消取代的是那一次**成功**；"派发前"那一支
    /// 属于"工具体一次都没进"。两者只差 <c>before dispatch</c> 四个词，而模型读到的下一步完全不同
    /// （"还没开始"可以重试，"跑到一半被取消"要看日志）。
    /// </para>
    /// <para>
    /// <b><c>EchoCalls</c> 为空是这条判据的牙齿。</b> 绑定调用发生在信号已经响过之后：一个
    /// "只看外层信号、不看桥自己那条"的实现会照常把 <c>echo</c> 派下去，于是
    /// <c>echoCalls</c> 里多一个 <c>x</c>，而结论仍然是 <c>ABORTED</c>——文案一样，账不一样。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReportsCancellationAfterRejectingALateBindingWithoutDispatchingIt()
    {
        var setup = await MountedAsync();
        var controller = new AbortController();
        string? bindingMessage = null;

        setup.Runtime.Behavior = async request =>
        {
            _ = controller.Abort("cancelled-mid-run");
            try
            {
                // 上游 `.then(() => 'resolved', error => error.message)`：绑定要么交回一个值、
                // 要么被拒；这里把两种结局都收进 `bindingMessage`，好用一条断言分开。
                var value = await request.Bindings[0].Functions["echo"](
                    JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
                bindingMessage = value?.GetValue<string>() ?? "resolved";
            }
            catch (InvalidOperationException error)
            {
                bindingMessage = error.Message;
            }

            return new PtcRunResult([], JsonValue.Create(bindingMessage));
        };

        var result = await RunAsync(setup, "program", signal: controller.Signal);

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal("tool call aborted", failure.Error.Message);
        Assert.Equal(ToolOutcomes.AbortedName, failure.Error.Info?.Name);
        Assert.Equal(ToolOutcomes.AbortedCode, failure.Error.Info?.Code);
        Assert.Equal("Error: tool call aborted", TextOf(result));

        // 上游 1952 把这条消息塞回 `value` 却**没有断言**它；这里按 `ptc.ts` 第 542 行的字面量钉住。
        // 值得钉的原因是三种"运行已经结束"分得开：这次调用**根本没排队**（`not dispatched`），
        // 而排队中被丢是 `tool call abandoned`、工具跑了但答案丢弃是 `result discarded`——
        // 合并成一句，模型就再也分不清"我有没有副作用"。
        Assert.Equal("run_code run is over (cancelled-mid-run); echo not dispatched", bindingMessage);
        Assert.Empty(setup.EchoCalls);
    }

    /// <summary>上游 2037：折叠的直呼在**已中止**时也走 <c>ABORTED_BEFORE_DISPATCH</c>。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>折叠与取消是两个独立判定，先后顺序是有意的。</b> 直呼在 PTC 模式下"确定地失败"，
    /// 但一次**已经取消**的直呼报"未知工具"会让模型以为自己的工具名写错了，而实际上它该看的是
    /// 那一次取消。上游那两条判据（2025 的 <c>UNKNOWN_TOOL</c>、2037 的 <c>ABORTED_BEFORE_DISPATCH</c>）
    /// 各判一面；本用例把两面放在一起，于是一个"总是报未知工具"或"总是报取消"的实现都过不去。
    /// </para>
    /// <para>
    /// <b>正对照那一格不是重复。</b> 它证明的是"同一个工具、同一条路径、只差信号"，所以第一格
    /// 里出现的 <c>ABORTED_BEFORE_DISPATCH</c> 只可能来自信号——而不是因为这条路径上的工具
    /// 本来就解析不出来。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RoutesAPreAbortedCollapsedCallThroughAbortedBeforeDispatch()
    {
        var setup = await MountedAsync();

        // 正对照：同一次直呼、信号没响 ⇒ 折叠照常报未知工具（上游 2025）。
        var live = await setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-1"),
            "echo",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = "hello" },
            new AbortController().Signal));
        Assert.Equal(ToolNotFoundError.ErrorCode, Assert.IsType<ToolExecutionResult.Failure>(live.Value).Error.Info?.Code);

        // 上游这里是 `abort()`（无原因，规范补一个 `DOMException`）；本仓的 `Abort` 必填原因
        // （`C328`：`Reason` 是 `object?`，“没有原因”与“原因就是 null”不可区分，而
        // `ThrowIfAborted` 需要一条能抛的东西）。占位值不影响这条判据——`AbortedBeforeDispatch`
        // 压根不读原因。
        var aborted = new AbortController();
        _ = aborted.Abort("aborted");
        var result = await setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-2"),
            "echo",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = "hello" },
            aborted.Signal));

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(ToolOutcomes.AbortedName, failure.Error.Info?.Name);
        Assert.Equal(ToolOutcomes.AbortedBeforeDispatchCode, failure.Error.Info?.Code);
        Assert.Equal("Error: tool call aborted before dispatch", TextOf(result));
        Assert.Empty(setup.EchoCalls);
    }
}
