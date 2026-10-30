namespace Dsh.SystemPrompt.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>工具顺序：配置校验（装载时）与规范排序（装配时）。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>tests/tool-order.spec.ts</c>（115 行，**12 个 `it` / 展开 15 次执行**）。
/// 三张 <c>it.each</c> 表各两行，所以执行次数比 `it` 数多 3。
/// </para>
/// <para>
/// <b>这个 spec 有一条别处没有的性质：它把"两次失败不在同一时刻"分开判了。</b>
/// 缺 rest 标记、重名这两件事在**装载**时失败（那时一个工具都还没注册）；
/// 而"配置里点名了不在册的工具"只能在**装配**时失败。同一件事如果两处都判，
/// 另一个时刻永远走不到；两处都不判，就是静默。
/// </para>
/// </remarks>
public sealed class ToolOrderTests
{
    /// <summary>rest 标记的字面量只在这一处钉住；其余用例一律引用常量。</summary>
    /// <remarks>
    /// 上游 spec 的注释把理由写得很直白：这是**唯一**一处能钉住这个字面量的地方，
    /// 部署配置与其它测试都引用常量。改常量而不改这里，等于给整个仓库换协议。
    /// </remarks>
    [Fact]
    public void PinsTheRestEntryLiteral()
    {
        Assert.Equal("<unlisted-tools>", PromptOrders.ToolOrderRest);
    }

    /// <summary>没配 <c>toolOrder</c> 时按名字的字典序排，与提供者顺序无关。</summary>
    [Fact]
    public void OrdersByLexicographicNameWhenNoToolOrderIsConfigured()
    {
        var (ctx, service) = Mount();

        service.Tools(_ => new ToolProviderResult([Tool("charlie"), Tool("alpha")]));
        service.Tools(_ => new ToolProviderResult([Tool("bravo")]));

        Assert.Equal(["alpha", "bravo", "charlie"], Names(service.Assemble()));
    }

    /// <summary>装配结果与提供者的注册顺序无关。</summary>
    /// <remarks>
    /// <b>两个方向各跑一遍，不是冗余。</b> 只跑一个方向的话，"按注册顺序输出"的实现
    /// 在一半的输入上仍然给出正确顺序——这条判据要的是"换一下注册顺序结果不变"。
    /// </remarks>
    [Fact]
    public void OrdersIdenticallyRegardlessOfProviderRegistrationOrder()
    {
        var (forwardCtx, forward) = Mount();
        forward.Tools(_ => new ToolProviderResult([Tool("alpha")]));
        forward.Tools(_ => new ToolProviderResult([Tool("zulu")]));

        var (backwardCtx, backward) = Mount();
        backward.Tools(_ => new ToolProviderResult([Tool("zulu")]));
        backward.Tools(_ => new ToolProviderResult([Tool("alpha")]));

        Assert.Equal(["alpha", "zulu"], Names(forward.Assemble()));
        Assert.Equal(["alpha", "zulu"], Names(backward.Assemble()));
    }

    /// <summary>配了顺序时：列出的按位置，其余按字典序插在 rest 标记处。</summary>
    [Fact]
    public void AppliesConfiguredOrderWithRestInsertedLexicographically()
    {
        var (ctx, service) = Mount(new SystemPromptConfig
        {
            ToolOrder = ["todo_write", PromptOrders.ToolOrderRest, "bash"],
        });

        service.Tools(_ => new ToolProviderResult(
            [Tool("bash"), Tool("echo_b"), Tool("todo_write"), Tool("echo_a")]));

        Assert.Equal(["todo_write", "echo_a", "echo_b", "bash"], Names(service.Assemble()));
    }

    /// <summary>配置里点名了不在册的工具 ⇒ 装配失败（写错配置就该挡住工作）。</summary>
    [Fact]
    public void RejectsAnAssemblyNamingToolsThatAreNotRegistered()
    {
        var (ctx, service) = Mount(new SystemPromptConfig
        {
            ToolOrder = ["todo_write", "ghost", PromptOrders.ToolOrderRest, "wraith"],
        });

        service.Tools(_ => new ToolProviderResult([Tool("bash"), Tool("todo_write")]));

        var error = Assert.Throws<InvalidOperationException>(() => service.Assemble());
        Assert.Equal(
            "toolOrder lists unregistered tools \"ghost\", \"wraith\"; known tools: bash, todo_write",
            error.Message);
    }

    /// <summary>一个工具都没注册时，那条文案要写 <c>(none)</c> 而不是空串。</summary>
    [Fact]
    public void NamesTheSingleUnregisteredToolWhenNothingIsRegistered()
    {
        var (ctx, service) = Mount(new SystemPromptConfig { ToolOrder = ["ghost", PromptOrders.ToolOrderRest] });

        var error = Assert.Throws<InvalidOperationException>(() => service.Assemble());
        Assert.Equal("toolOrder lists unregistered tool \"ghost\"; known tools: (none)", error.Message);
    }

    /// <summary>提供者返回保留名 ⇒ 装配失败；有没有配 <c>toolOrder</c> 都一样。</summary>
    /// <param name="configured">是否配了只含 rest 标记的顺序。</param>
    /// <remarks>
    /// <b>两行数据是为了打掉"只有配了顺序才检查保留名"的写法。</b> 上游把这条判在
    /// <c>toolOrder === undefined</c> 之前，正是因为保留名是**协议**上的（它属于顺序配置本身），
    /// 不是"配置生效时才有约束"的东西。
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsAProviderToolNamedLikeTheReservedRestEntry(bool configured)
    {
        var (ctx, service) = Mount(configured
            ? new SystemPromptConfig { ToolOrder = [PromptOrders.ToolOrderRest] }
            : new SystemPromptConfig());

        service.Tools(_ => new ToolProviderResult([Tool(PromptOrders.ToolOrderRest)]));

        var error = Assert.Throws<InvalidOperationException>(() => service.Assemble());
        Assert.Contains(
            $"tool provider returned reserved tool name \"{PromptOrders.ToolOrderRest}\"",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>名字在册但这次没有出现 ⇒ 不算未知，不报错。</summary>
    /// <remarks>
    /// <b>自己补的判据。</b> 上游源码在这条上写得最清楚（<c>knownNames</c> 是"限制之前的名字全集"），
    /// 但**没有一条用例**走这条路：existing 那两条只判"真的不在册"。少了这条，
    /// 一个把 <c>knownNames</c> 直接当成 <c>schemas</c> 名字的实现会全绿——
    /// 而那正好让"某个作用域把工具裁掉了"变成一次装配失败。
    /// </remarks>
    [Fact]
    public void LetsAKnownButRestrictedNameBeAbsentFromTheAssembly()
    {
        var (_, service) = Mount(new SystemPromptConfig
        {
            ToolOrder = ["hidden", PromptOrders.ToolOrderRest],
        });
        service.Tools(_ => new ToolProviderResult([Tool("bash")], KnownNames: ["bash", "hidden"]));

        Assert.Equal(["bash"], Names(service.Assemble()));
    }

    /// <summary>同名工具的先后由**收集顺序**决定（排序必须稳定）。</summary>
    /// <remarks>
    /// <b>这条是 C# 侧唯一需要多写的判据。</b> 上游 <c>Array.prototype.sort</c> 自 ES2019
    /// 起保证稳定；.NET 的 <see cref="List{T}.Sort(Comparison{T})"/> 不稳定。若不把收集下标
    /// 当第二排序键，同一份注册在两次装配之间就可能换序——而这里用的是"名字相同、描述不同"
    /// 的两条，一旦换序描述的顺序就变。
    /// </remarks>
    [Fact]
    public void KeepsCollectionOrderBetweenToolsThatShareAName()
    {
        var (ctx, service) = Mount();

        service.Tools(_ => new ToolProviderResult(
            [Tool("dup", "first"), Tool("anchor"), Tool("dup", "second")]));

        Assert.Equal(
            ["anchor", "first", "second"],
            service.Assemble().Tools.Select(tool => tool.Description));
    }

    /// <summary>同名工具在**大表**上也保持收集顺序（.NET 的排序不是稳定的）。</summary>
    /// <remarks>
    /// <b>为什么要 24 条而不是 3 条。</b> <see cref="List{T}.Sort(Comparison{T})"/> 对小数组走
    /// 插入排序（恰好稳定），到 16 条以上才换成分区式排序（不稳定）。三条同名两同名的用例
    /// 在任何实现下都是绿的——这正是"夹具的规模把判据一起稳定掉"。
    /// 期望值由 <see cref="Enumerable.OrderBy{TKey,TElement}"/> 算出：它**保证**稳定，
    /// 与实现里的"补收集下标"是两条不同的路。
    /// </remarks>
    [Fact]
    public void KeepsCollectionOrderForManyToolsThatShareAName()
    {
        var (_, service) = Mount();
        var schemas = Enumerable.Range(0, 24)
            .Select(index => Tool(index % 2 == 0 ? "even" : "odd", index.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();
        service.Tools(_ => new ToolProviderResult(schemas));

        var expected = schemas
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .Select(tool => tool.Description);
        Assert.Equal(expected, service.Assemble().Tools.Select(tool => tool.Description));
    }

    /// <summary>规范化发生在瀑布**之前**：监听器看到的是排好的表，自己加的不再被排。</summary>
    /// <remarks>
    /// <b>"监听器自己负责它输出东西的确定性"是契约，不是遗漏。</b> 如果规范化发生在瀑布之后，
    /// 监听器加一条工具就永远排在最后（因为它不在注册表里）——那等于把"排哪一份"这件事
    /// 从注册表偷偷挪到了监听器。
    /// </remarks>
    [Fact]
    public void CanonicalizesBeforeTheAssembleWaterfall()
    {
        var (ctx, service) = Mount();
        service.Tools(_ => new ToolProviderResult([Tool("zulu"), Tool("alpha")]));

        List<string>? seen = null;
        ctx.On(SystemPrompt.AssembleEvent, args =>
        {
            var assembly = (PromptAssembly)args[0]!;
            seen = assembly.Tools.Select(tool => tool.Name).ToList();
            assembly.Tools.Add(Tool("aardvark"));
            return ((Func<object?>)args[^1]!)();
        });

        var assembly = service.Assemble();
        Assert.Equal(["alpha", "zulu"], seen);
        Assert.Equal(["alpha", "zulu", "aardvark"], Names(assembly));
    }

    /// <summary>装载时就拒：空表、缺 rest 标记 —— rest 标记是必需的。</summary>
    /// <param name="toolOrder">非法顺序。</param>
    [Theory]
    [InlineData("")]
    [InlineData("bash|todo_write")]
    public void RejectsAToolOrderWithoutTheRestEntry(string toolOrder)
    {
        var ctx = new Context();

        var error = Assert.Throws<InvalidOperationException>(
            () => new SystemPrompt(ctx, new SystemPromptConfig { ToolOrder = Split(toolOrder) }));
        Assert.Contains(
            $"must contain the \"{PromptOrders.ToolOrderRest}\" rest entry",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>装载时就拒：重名（含 rest 标记出现两次）。</summary>
    /// <param name="toolOrder">非法顺序。</param>
    [Theory]
    [InlineData("bash|bash|__REST__")]
    [InlineData("__REST__|bash|__REST__")]
    public void RejectsADuplicateNameOrRestEntryAtLoad(string toolOrder)
    {
        var ctx = new Context();

        var error = Assert.Throws<InvalidOperationException>(
            () => new SystemPrompt(ctx, new SystemPromptConfig { ToolOrder = Split(toolOrder) }));
        Assert.Contains("more than once", error.Message, StringComparison.Ordinal);
    }

    /// <summary>直接构造（不经配置层）也要拒。</summary>
    /// <remarks>
    /// 上游这条挡的是"绕开 <c>ctx.plugin</c> 的配置校验"。本仓的价值略有不同：
    /// 配置校验层还没移植（`C229` 一族），所以**构造器是唯一的闸门**——这条判据是它的正对照。
    /// </remarks>
    [Fact]
    public void RejectsAnInvalidToolOrderFromDirectConstruction()
    {
        var ctx = new Context();

        var error = Assert.Throws<InvalidOperationException>(
            () => new SystemPrompt(ctx, new SystemPromptConfig { ToolOrder = ["bash"] }));
        Assert.Contains("rest entry", error.Message, StringComparison.Ordinal);
    }

    private static ToolSchema Tool(string name, string? description = null) => new(
        name,
        description ?? name,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal),
        });

    private static (Context Ctx, SystemPrompt Service) Mount(SystemPromptConfig? config = null)
    {
        var ctx = new Context();
        return (ctx, new SystemPrompt(ctx, config ?? new SystemPromptConfig()));
    }

    /// <summary>把 <c>|</c> 分隔的用例数据切成顺序表；<c>__REST__</c> 换成 rest 常量。</summary>
    /// <remarks>
    /// <b>为什么不直接用 <c>[InlineData(new[] { … })]</c>。</b> 特性实参只接受"特性形参类型的
    /// 常量表达式或数组创建表达式"，而 <see cref="InlineDataAttribute"/> 的形参是
    /// <c>object?[]</c>；写 <c>new[] { "a", "b" }</c> 推出来的是 <c>string[]</c>，
    /// 落不进那个形参（CS0182）。于是数据写成一段文本、在用例里切。
    /// </remarks>
    private static List<string> Split(string spec) => spec.Length == 0
        ? []
        : spec.Split('|').Select(name => name == "__REST__" ? PromptOrders.ToolOrderRest : name).ToList();

    private static List<string> Names(PromptAssembly assembly) =>
        assembly.Tools.Select(tool => tool.Name).ToList();
}
