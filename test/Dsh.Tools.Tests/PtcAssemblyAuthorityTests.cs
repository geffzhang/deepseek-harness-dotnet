namespace Dsh.Tools.Tests;

using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 <c>ptc.spec.ts:274</c> 的那一条（§210 让给 i 段的"顶层 1"）：
/// <b><c>system-prompt/assemble</c> 瀑布的结论是权威的</b>——监听器可以把工具侧贡献的
/// 那两样东西一并拿掉，而没有任何一层会把它们加回去。
/// </summary>
/// <remarks>
/// <para>
/// <b>它判的不是工具侧，是"工具侧说了不算"。</b> 工具往装配里放了两样东西：<c>run_code</c>
/// 这条声明与 <c>tools:sdk</c> 那一段。两样都是 <c>await next()</c> 之后可以改的——上游用
/// 一个 <c>prepend: true</c> 的监听器把两者都过滤掉，然后断言装配里确实没有。这条判据保护的是
/// **专家的装配结论**（一个上层把"这次该给模型看什么"整体重写掉）：如果哪天有人把工具声明
/// 挪到瀑布**之后**再追加一次，模型就会看见一条被专家删掉的工具——而那种错误在任何
/// 单侧判据里都不显形。
/// </para>
/// <para>
/// <b>为什么要 <c>prepend</c>。</b> 瀑布按注册序跑，<c>next()</c> 之前的那一半是"别人还没跑"。
/// 不 prepend 也能过滤，但那时的语义变成"最后一个说话的人"——判据要钉的恰恰是
/// "先跑的人也能推翻，因为 <c>next()</c> 把最终结论交回给了它"。
/// </para>
/// </remarks>
public sealed class PtcAssemblyAuthorityTests
{
    private const string RunCode = ToolRuntime.RunCodeName;

    /// <summary>上游 274：专家装配的结论覆盖工具侧的贡献（两样都被拿掉）。</summary>
    [Fact]
    public async Task TreatsExpertAssemblyOutputAsAuthoritativeInModePtc()
    {
        var setup = await RunCodeHarness.MountedAsync();
        var prompt = setup.Context.Get<PromptService>(PromptService.ServiceName)!;

        // 先证明"没有监听器时两样都在"——否则下面那两条否定断言在裸夹具上也绿。
        var before = prompt.Assemble();
        Assert.Contains(before.Sections, section => section.Name == "tools:sdk");
        Assert.Contains(before.Tools, tool => tool.Name == RunCode);

        _ = setup.Context.On(
            PromptService.AssembleEvent,
            args =>
            {
                // 瀑布的契约：末位那个委托就是 `next()`；结论由它交回来，再被我改。
                var next = (Func<object?>)args[^1]!;
                if (next() is not PromptAssembly inner)
                {
                    return null;
                }

                return new PromptAssembly
                {
                    Sections = [.. inner.Sections.Where(section => section.Name != "tools:sdk")],
                    Contexts = inner.Contexts,
                    Tools = [.. inner.Tools.Where(tool => tool.Name != RunCode)],
                    Variables = inner.Variables,
                };
            },
            prepend: true);

        var after = prompt.Assemble();
        Assert.DoesNotContain(after.Sections, section => section.Name == "tools:sdk");
        Assert.DoesNotContain(after.Tools, tool => tool.Name == RunCode);
    }
}
