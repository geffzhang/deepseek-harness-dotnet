namespace Dsh.Tools.Tests;

using System.Globalization;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Ptc.Runtime;

/// <summary>上游 <c>ptc.spec.ts:1786</c>：比快照栈更深的绑定参数，既派发得出去，也落得进日志。</summary>
/// <remarks>
/// <para>
/// <b>上游那条判据的名字就是它要守的规则</b>：<c>dispatches and durably logs binding arguments
/// deeper than the structured-clone call stack</c>。它造一棵 5,000 层、每层只有一个元素的数组，
/// 从程序侧交给 <c>tools.deep_args</c>，然后判三件事：工具**真的看见**了 5,000 层（顺带叶子是
/// <c>'leaf'</c>，证明不是"截断到某一层"）、程序拿回的值是 <c>5000</c>、以及会话日志里那条
/// <c>tool/ptc-dispatch</c> 的 <c>arguments</c> 同样是 5,000 层同叶子。
/// </para>
/// <para>
/// <b>第三个断言才是这条判据的重心。</b> JS 的 <c>structuredClone</c> 在深层树上爆的是栈，
/// 于是"派发得出去"与"记得下来"会**分开坏**：前者靠一次深拷贝，后者靠另一次。本仓的对等风险
/// 不是栈而是两处显式上限（append 期快照的 <c>MaxDepth = 64</c> 与落盘的同一个数）——
/// 形状不同，可观测后果相同：参数被拒，日志里少一条记录。
/// </para>
/// <para>
/// ⚠️ **§364 时效标注**：上面「本仓的对等风险是两处显式上限
/// （append 期快照的 <c>MaxDepth = 64</c> 与落盘的同一个数）」是 §224 之前的快照。
/// 会话侧写／文本两段由 §224 改显式栈并取消上限，校验期深比较由 §362、
/// 读侧解码由 §363、出站 <c>ContainerJson</c> 由 §364 逐个收口
/// （§364 还额外放宽了 <c>Utf8JsonWriter</c> 自己的 1000 层默认门）。
/// 深树现在四段都不再被拒；原文保留作历史，本文件的判据逐字不变。
/// </para>
/// </remarks>
public sealed class RunCodeDeepArgumentsTests
{
    /// <summary>上游那个深度（<c>const depth = 5_000</c>）。</summary>
    private const int Depth = 5_000;

    /// <summary>上游 1786 一比一：5,000 层参数派发得出去、工具看得见、日志也记得下来。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task DispatchesAndDurablyLogsArgumentsDeeperThanTheSnapshotStack()
    {
        var setup = await RunCodeHarness.MountedAsync("deep-code-arguments");
        var observedDepth = 0;
        object? observedLeaf = null;

        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "deep_args",
            Description = "Measure a deeply nested JSON argument.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["nested"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "json",
                    ["required"] = true,
                },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "integer" },
                (_, value) => [new TextBlock(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null")]),
            Execute = (args, _) =>
            {
                object? cursor = ((IReadOnlyDictionary<string, object?>)args!)["nested"];
                while (cursor is IReadOnlyList<object?> layers)
                {
                    Assert.Single(layers);
                    observedDepth++;
                    cursor = layers[0];
                }

                observedLeaf = cursor;
                return Task.FromResult<object?>(observedDepth);
            },
        }));

        setup.Runtime.Behavior = async request =>
        {
            JsonNode nested = JsonValue.Create("leaf")!;
            for (var index = 0; index < Depth; index++)
            {
                nested = new JsonArray(nested);
            }

            var value = await request.Bindings[0].Functions["deep_args"](
                new JsonObject { ["nested"] = nested }).ConfigureAwait(false);

            return new PtcRunResult([], value);
        };

        var result = await RunCodeHarness.Within(
            RunCodeHarness.RunAsync(setup, "return tools.deep_args(...)", agent: setup.Agent),
            "run_code to settle a dispatch carrying 5,000-deep arguments");

        var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        var carried = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(success.Value);
        Assert.Equal(["logs", "result"], [.. carried.Keys]);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(carried["logs"]));
        Assert.Equal(Depth, Convert.ToInt32(carried["result"], CultureInfo.InvariantCulture));

        Assert.Equal(Depth, observedDepth);
        Assert.Equal("leaf", observedLeaf);

        var dispatch = Assert.Single(RunCodeHarness.Events(setup, "tool/ptc-dispatch"));
        var logged = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            RunCodeHarness.Data(dispatch)["arguments"]);
        var loggedDepth = 0;
        object? loggedCursor = logged["nested"];
        while (loggedCursor is IReadOnlyList<object?> layers)
        {
            Assert.Single(layers);
            loggedDepth++;
            loggedCursor = layers[0];
        }

        Assert.Equal(Depth, loggedDepth);
        Assert.Equal("leaf", loggedCursor);
    }
}
