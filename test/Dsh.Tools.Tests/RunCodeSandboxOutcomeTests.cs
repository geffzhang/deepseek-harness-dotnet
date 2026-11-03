namespace Dsh.Tools.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Ptc.Runtime;
using Dsh.Session;

/// <summary>
/// 上游 <c>ptc.spec.ts</c> 的 <c>describe('PTC standing file policy and sandbox outcomes')</c>
/// 里剩下的 3 次执行（§230）：成功输出上的"部分强制 + 观察到拒绝"，以及失败程序上那三格沙箱事实。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组的前两次执行已经在 §216 落过了。</b> 上游 2230（没有策略主人就别派发）与 2243
/// （无代理的程序解析**部署**策略）在 `RunCodeBridgeTests` 里各有一条判据，片号与行号都写在
/// 那个文件的头注里。这一片补的是**结论怎么被渲染**——它属于上游那组的后两条，与派发无关。
/// </para>
/// <para>
/// <b>为什么文案要逐字判。</b> 这两句是模型唯一能读到的"沙箱声明"：一句说"这台机器只能部分强制"，
/// 一句说"只读沙箱真的拒了一次操作"。前者写丢了，模型会以为自己的写入被完整执行；
/// 后者写丢了，模型会把一次被拒当成程序 bug 反复重试——两条都是"程序成功、结论骗人"。
/// </para>
/// </remarks>
public sealed class RunCodeSandboxOutcomeTests
{
    /// <summary>上游 2255：成功的程序也要把"部分强制 + 观察到拒绝"说出来。</summary>
    /// <remarks>
    /// <b>两条出口一起判。</b> 结构化值（<c>sandbox</c> 三格）给程序与 UI，文本给模型；
    /// 只判一边的话，另一边退化成"写死了 but nobody reads it"。
    /// </remarks>
    [Fact]
    public async Task PreservesPartialEnforcementAndObservedDenialInSuccessfulOutput()
    {
        var setup = await RunCodeHarness.MountedAsync();
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult(
            [],
            Sandbox: new PtcRunSandbox(SandboxMode.ReadOnly, Denied: true, SandboxEnforcement.Partial)));

        var result = await RunCodeHarness.RunAsync(setup, "return 1");

        // 失败时把结论里的整句带出来：光"类型不对"看不出是哪一步拒的。
        Assert.True(result.Value is ToolExecutionResult.Success, RunCodeHarness.TextOf(result));
        var success = (ToolExecutionResult.Success)result.Value;
        var value = JsonNode.Parse(JsonSerializer.Serialize(success.Value))!;
        Assert.Empty(value["logs"]!.AsArray());
        Assert.Equal("read-only", value["sandbox"]!["mode"]!.GetValue<string>());
        Assert.Equal("partial", value["sandbox"]!["enforcement"]!.GetValue<string>());
        Assert.True(value["sandbox"]!["denied"]!.GetValue<bool>());

        // 整句照抄上游：两句之间是一个换行，句末一个句点。
        Assert.Equal(
            "File sandbox enforcement is partial on this host.\nThe read-only file sandbox denied an operation.",
            RunCodeHarness.TextOf(result));
    }

    /// <summary>上游 2266：失败的程序那一段要**按实际有的格**拼，缺格就不许出现。</summary>
    /// <param name="mode">沙箱模式（线上词）。</param>
    /// <param name="denied">这次有没有观察到拒绝。</param>
    /// <param name="enforcement">强制程度；<see langword="null"/> 表示 provider 没报。</param>
    /// <remarks>
    /// <b>两个变体各钉一半。</b> 第一个变体（<c>danger-full-access</c>、没有 <c>enforcement</c>、
    /// 没有拒绝）钉的是"**缺格不许自己编**"：一段模板把三格都写死的话，它会凭空出现
    /// <c>enforcement: full</c> 与 <c>operation denied</c>——而这两句在"完全放开"的沙箱上
    /// 恰恰是反的。第二个变体钉的是"有的格必须都在"。
    /// </remarks>
    [Theory]
    [InlineData("danger-full-access", false, null)]
    [InlineData("read-only", true, "full")]
    public async Task IncludesTheAvailableSandboxFactsWithAFailedProgram(
        string mode,
        bool denied,
        string? enforcement)
    {
        var setup = await RunCodeHarness.MountedAsync();
        var sandbox = new PtcRunSandbox(
            mode == "read-only" ? SandboxMode.ReadOnly : SandboxMode.DangerFullAccess,
            denied,
            enforcement is null ? null : SandboxEnforcement.Full);
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult(
            [],
            Sandbox: sandbox,
            Error: new PtcRunFailure(PtcFailureKind.Exception, "failed")));

        var result = await RunCodeHarness.RunAsync(setup, "throw new Error(\"failed\")");

        Assert.True(result.Value is ToolExecutionResult.Failure);
        var text = RunCodeHarness.TextOf(result);
        Assert.Contains($"File sandbox: {mode}", text, StringComparison.Ordinal);
        Assert.Equal(enforcement is not null, text.Contains("enforcement: full", StringComparison.Ordinal));
        Assert.Equal(denied, text.Contains("operation denied", StringComparison.Ordinal));
    }
}
