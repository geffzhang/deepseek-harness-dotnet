namespace Dsh.SystemPrompt.Tests;

using Dsh.Cordis;

/// <summary>
/// 插件入口（`C397`）：把 <see cref="SystemPrompt"/> 当插件装进一个上下文。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这一组判据值得单独存在。</b> 到 §684 为止，全仓所有 <c>SystemPrompt</c> 的判据都是
/// <c>new SystemPrompt(ctx, config)</c> 直接造——那证明的是"这个类能用"，**不是**"这个服务装得上"。
/// 而 <c>tools</c> 插件声明依赖 <c>systemPrompt</c>：没有可挂的插件入口 ⇒ 它的 fiber 永远停在
/// PENDING ⇒ `tools` 与 `tool-fs` 全都装不上，**且启动一声不响地成功**
/// （依赖没齐在 cordis 里不是错误，见 <c>C397</c>）。
/// </para>
/// <para>
/// <b>所以这里判的是"有没有"和"配置从哪来"，不是再判一遍装配语义。</b> 装配语义在
/// `SystemPromptServiceTests` 里；重复判一遍只会让这一组变成"多一条也绿"的装饰。
/// </para>
/// </remarks>
public sealed class PluginEntryTests
{
    [Fact]
    public async Task T2371TheServiceOnlyExistsAfterThePluginIsMounted()
    {
        // 负向：新上下文里没有 systemPrompt——**服务是被装出来的，不是凭空在的**。
        // 少了这一半，正向那半句会被"服务其实来自别处"的实现蒙过去。
        var empty = new Context();
        Assert.Null(empty.Get<SystemPrompt>(SystemPrompt.ServiceName, strict: false));

        var ctx = new Context();
        _ = await ctx.Plugin(SystemPrompt.Plugin).AwaitAsync();

        var service = ctx.Get<SystemPrompt>(SystemPrompt.ServiceName)
            ?? throw new InvalidOperationException("the plugin did not provide systemPrompt");

        // 装上之后真的是那个服务：内置身份句在装配里出现。
        Assert.Contains(
            service.Assemble().Sections,
            section => string.Equals(section.Name, SystemPrompt.HarnessIdentitySection, StringComparison.Ordinal)
                && string.Equals(section.Text, SystemPrompt.HarnessIdentityText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T2372ThePluginReadsConfigCellByCellAndFailsOnABadToolOrder()
    {
        // ① 只给一格，其余走上游默认值——**逐格读，不是整份替换**。
        //    写成"给了配置就用配置"会让"少写一格"变成"关掉一格"，而那种默认值看不见。
        var partial = new Context();
        _ = await partial.Plugin(SystemPrompt.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["personaSuffix"] = "Be brief.",
        }).AwaitAsync();

        var partialSections = Service(partial).Assemble().Sections;
        Assert.Contains(
            partialSections,
            section => string.Equals(section.Text, "Be brief.", StringComparison.Ordinal));
        Assert.Contains(
            partialSections,
            section => string.Equals(section.Name, SystemPrompt.HarnessIdentitySection, StringComparison.Ordinal));

        // ② 显式关掉身份句那一格：默认值不写也生效，写了就真的关。
        var muted = new Context();
        _ = await muted.Plugin(SystemPrompt.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["includeHarnessIdentity"] = false,
        }).AwaitAsync();
        Assert.DoesNotContain(
            Service(muted).Assemble().Sections,
            section => string.Equals(section.Name, SystemPrompt.HarnessIdentitySection, StringComparison.Ordinal));

        // ③ `toolOrder: []` 在**装载**时失败（缺 rest 标记），不是等到第一次装配。
        //    这条同时证明配置真的走到了校验器：一个"配置只用来读两个字符串"的实现会静默接受它。
        var broken = new Context();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => broken.Plugin(SystemPrompt.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["toolOrder"] = Array.Empty<string>(),
            }).AwaitAsync());
        Assert.Contains(Dsh.SystemPrompt.PromptOrders.ToolOrderRest, error.Message, StringComparison.Ordinal);
    }

    private static SystemPrompt Service(Context ctx) =>
        ctx.Get<SystemPrompt>(SystemPrompt.ServiceName)
        ?? throw new InvalidOperationException("the plugin did not provide systemPrompt");
}
