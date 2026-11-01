namespace Dsh.Ptc.Runtime.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// `packages/ptc-runtime/ptc-runtime` 的契约：四个可移植标识符排除集合，以及
/// <see cref="PtcRuntime"/> 作为服务接缝的形状。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 9 条 1:1，另补 5 条自有。</b> 上游两组：`seam-owned portable identifier exclusions`
/// 4 条、`PtcRuntime service seam` 5 条。自有的五条各自钉一片上游**没断过**的东西：
/// ① <c>\z</c> 与 <c>$</c> 的差别（照抄上游正则会在 .NET 上错）；② 宿主语言关键字**不在**
/// 保留字集合里；③ 上游 5 条判据只判了 5 个默认值里的 3 个，另外两个（`executionInstructions`、
/// `timeout`）删掉一条都不红；④ 失败分类的拼法往返（本仓新增的 `ToWire`／`TryParse`，
/// 上游是字面量联合，没有运行时拼法表）；⑤ 词表之外的枚举值要抛而不是猜一个拼法。
/// </para>
/// <para>
/// <b>夹具是 <see cref="StubRuntime"/>。</b> 这个包不发 provider，所以"抽象 API 能用"这件事
/// 只能由一个最小子类走通——上游也是这么做的。
/// </para>
/// </remarks>
public sealed class PtcRuntimeTests
{
    // ── 组 1：可移植标识符排除（上游 4 条 1:1） ──────────────────────────────

    [Fact]
    public void ReservedBindingGlobalsCoversEachBackendOwnedSlot()
    {
        Assert.Contains("console", PortableIdentifiers.ReservedBindingGlobals);
        Assert.Contains("__dsh_main__", PortableIdentifiers.ReservedBindingGlobals);
        Assert.Contains("__builtins__", PortableIdentifiers.ReservedBindingGlobals);
        Assert.Contains("__name__", PortableIdentifiers.ReservedBindingGlobals);
        Assert.Contains("__debug__", PortableIdentifiers.ReservedBindingGlobals);

        // 正对照：一个普通的、真的会被绑定的命名空间名不在排除集里。
        Assert.DoesNotContain("tools", PortableIdentifiers.ReservedBindingGlobals);
    }

    [Fact]
    public void ReservedErrorMembersCoversTheJsErrorAndPythonExceptionProtocolMembers()
    {
        foreach (var name in new[] { "name", "message", "stack", "args", "with_traceback", "add_note" })
        {
            Assert.Contains(name, PortableIdentifiers.ReservedErrorMembers);
        }

        // 正对照：`code` 是错误对象上常见的自有属性，但它不属于任何一方的协议成员。
        Assert.DoesNotContain("code", PortableIdentifiers.ReservedErrorMembers);
    }

    [Fact]
    public void DunderMemberMatchesDunderFormNamesOnly()
    {
        Assert.Matches(PortableIdentifiers.DunderMember, "__dict__");
        Assert.Matches(PortableIdentifiers.DunderMember, "__init__");

        Assert.DoesNotMatch(PortableIdentifiers.DunderMember, "_private");
        Assert.DoesNotMatch(PortableIdentifiers.DunderMember, "name");
        Assert.DoesNotMatch(PortableIdentifiers.DunderMember, "__mid");

        // 中间是空的，不是 CPython 里真实存在的 dunder 形式。
        Assert.DoesNotMatch(PortableIdentifiers.DunderMember, "__");
        Assert.DoesNotMatch(PortableIdentifiers.DunderMember, "____");

        // 中间一个字符是最短的真正 dunder 形式。
        Assert.Matches(PortableIdentifiers.DunderMember, "__x__");
    }

    [Fact]
    public void ReservedWordsIsTheUnionOfEcmaScriptAndPythonReservedWords()
    {
        // 只有 ECMAScript 才有的关键字。
        Assert.Contains("function", PortableIdentifiers.ReservedWords);

        // 只有 Python 才有的关键字——列在这里，正是为了让列表保持可移植。
        Assert.Contains("lambda", PortableIdentifiers.ReservedWords);
        Assert.Contains("nonlocal", PortableIdentifiers.ReservedWords);

        // 两边都有的。
        Assert.Contains("class", PortableIdentifiers.ReservedWords);

        // 普通标识符不是保留字。
        Assert.DoesNotContain("tools", PortableIdentifiers.ReservedWords);
    }

    // ── 组 2：服务接缝（上游 5 条 1:1） ──────────────────────────────────────

    [Fact]
    public async Task RegistersAsPtcRuntimeAndServesTheAbstractApi()
    {
        var (_, runtime) = await SetupAsync();

        Assert.Equal("typescript", runtime.Language);
        Assert.Equal("in-process-stub", runtime.Isolation);
        Assert.Null(runtime.SandboxMode);
        Assert.Equal(PtcRuntime.FunctionBodyProgramFormat, runtime.ProgramFormat);

        // 无状态 provider 的默认实现：什么都不做，也不抛。
        await runtime.ReleaseAsync(new object());

        var calls = new List<JsonNode?>();
        var result = await runtime.RunAsync(runtime.Resolve(new PtcRunRequest(
            "return 1",
            [
                new PtcBindingNamespace(
                    "tools",
                    new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
                    {
                        ["probe"] = args =>
                        {
                            calls.Add(args);
                            return Task.FromResult<JsonNode?>(null);
                        },
                    }),
            ])));

        Assert.Empty(result.Logs);
        Assert.Null(result.Error);
        Assert.Null(result.Value);
        Assert.Single(calls);
        Assert.Single(runtime.Requests);
    }

    [Fact]
    public async Task ReportsAFailedRunAsAnErrorFieldOnAResolvedResultNeverARejection()
    {
        var (_, runtime) = await SetupAsync();
        runtime.NextResult = new PtcRunResult(
            ["boom"],
            Error: new PtcRunFailure(PtcFailureKind.Exception, "boom"));

        // 没有 try：跑坏的程序是**正常结论**，不是异常路径。
        var result = await runtime.RunAsync(runtime.Resolve(new PtcRunRequest("throw", [])));

        Assert.Equal(new PtcRunFailure(PtcFailureKind.Exception, "boom"), result.Error);
        Assert.Null(result.Value);
        Assert.Equal(["boom"], result.Logs);
    }

    [Fact]
    public async Task ReportsAPreAbortedSignalAsAnAbortFailure()
    {
        var (_, runtime) = await SetupAsync();
        var controller = new AbortController();
        controller.Abort("cancelled");

        var result = await runtime.RunAsync(runtime.Resolve(new PtcRunRequest(
            "return 1",
            [],
            Signal: controller.Signal)));

        // 消息就是**那条原因**（上游判据钉的也是这个字符串）。
        Assert.Equal(new PtcRunFailure(PtcFailureKind.Abort, "cancelled"), result.Error);
    }

    [Fact]
    public async Task IsRemovedFromTheContextWhenTheProvidingFiberDisposes()
    {
        var ctx = new Context();
        var fiber = ctx.Plugin(StubRuntime.Plugin);
        await fiber.AwaitAsync();

        Assert.IsType<StubRuntime>(ctx.GetService(PtcRuntime.ServiceName));

        await fiber.DisposeAsync();

        Assert.Null(ctx.GetService(PtcRuntime.ServiceName));
    }

    [Fact]
    public async Task RejectsASecondImplementationInTheSameContext()
    {
        var ctx = new Context();
        var first = ctx.Plugin(StubRuntime.Plugin);
        await first.AwaitAsync();

        var second = ctx.Plugin(StubRuntime.Plugin);

        // 重名的服务在同一作用域里是**加载期失败**，不是"后一个赢"：
        // 静默覆盖会让两个组件各自以为自己在提供同一个服务。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => second.AwaitAsync());
        Assert.Contains("has been registered", error.Message, StringComparison.Ordinal);
    }

    // ── 自有 5 条：各钉一片上游没断过的东西 ──────────────────────────────────

    [Fact]
    public void DunderMemberDoesNotAcceptATrailingNewline()
    {
        // 上游写的是 /^__.+__$/：JS 的 `$`（无 m 标志）只匹配串尾。
        // .NET 的 `$` 在默认选项下还匹配"末尾换行之前" —— 照抄 `$` 会让这一格变成 dunder。
        Assert.DoesNotMatch(PortableIdentifiers.DunderMember, "__x__\n");

        // 正对照：同一个名字去掉换行之后是匹配的（否则上一条在"正则永远不匹配"时也绿）。
        Assert.Matches(PortableIdentifiers.DunderMember, "__x__");
    }

    [Fact]
    public void DoesNotReserveTheHostLanguageKeywords()
    {
        // 绑定的名字是给**程序**（TypeScript / Python）看的，不是给本仓源码看的。
        // 把 C# 关键字加进来会让一份在两个目标语言上都合法的表被一个只与实现语言有关的理由拒掉。
        foreach (var keyword in new[] { "namespace", "string", "partial", "record", "struct" })
        {
            Assert.DoesNotContain(keyword, PortableIdentifiers.ReservedWords);
        }

        // 正对照：两个目标语言共同的关键字仍然在（否则上一条在"集合是空的"时也绿）。
        Assert.Contains("class", PortableIdentifiers.ReservedWords);
    }

    [Fact]
    public void DefaultsTheCapabilitiesUpstreamNeverAsserts()
    {
        var runtime = new StubRuntime(new Context());

        // 上游那 5 条只判了 language / isolation / sandboxMode / programFormat / release，
        // 这两格删掉一条判据都不会红。
        Assert.Equal(string.Empty, runtime.ExecutionInstructions);
        Assert.Null(runtime.Timeout);
    }

    [Fact]
    public void FailureKindsRoundTripTheirWireSpellings()
    {
        Assert.Equal(8, PtcFailureKinds.All.Count);

        foreach (var kind in PtcFailureKinds.All)
        {
            var wire = PtcFailureKinds.ToWire(kind);
            Assert.True(PtcFailureKinds.TryParse(wire, out var back));
            Assert.Equal(kind, back);
        }

        // 拼法是模型看得见的那句话的一部分，逐字钉住两个最容易写错的。
        Assert.Equal("worker-exit", PtcFailureKinds.ToWire(PtcFailureKind.WorkerExit));
        Assert.Equal("sandbox-unavailable", PtcFailureKinds.ToWire(PtcFailureKind.SandboxUnavailable));

        // 认不出的拼法不落回 Exception：那会把"provider 报了个新类别"改写成"程序抛错了"。
        Assert.False(PtcFailureKinds.TryParse("nope", out _));
    }

    [Fact]
    public void RejectsAFailureKindOutsideTheVocabulary()
    {
        // "类型正确、词表之外"的合法 C# 值——强转进来的一格。
        Assert.Throws<ArgumentOutOfRangeException>(() => PtcFailureKinds.ToWire((PtcFailureKind)99));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static async Task<(Context Ctx, StubRuntime Runtime)> SetupAsync()
    {
        var ctx = new Context();
        var fiber = ctx.Plugin(StubRuntime.Plugin);
        await fiber.AwaitAsync();

        return (ctx, Assert.IsType<StubRuntime>(ctx.GetService(PtcRuntime.ServiceName)));
    }
}
