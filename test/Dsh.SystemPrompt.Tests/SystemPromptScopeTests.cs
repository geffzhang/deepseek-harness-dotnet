namespace Dsh.SystemPrompt.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;

/// <summary>作用域：分区、变量、上下文、工具提供者沿作用域链的遮蔽与回收，以及按作用域路由的装配瀑布。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>tests/scoped.spec.ts</c>（247 行 / 14 个 `it`）**全部**。上游每条用例都经由
/// <c>scope.ctx.systemPrompt.…</c> 注册——那在 cordis 里等于"服务方法按访问上下文重绑"。
/// 本仓没有这层重绑（`C247`），于是每条用例都**显式把 <c>scope.Ctx</c> 传给注册方法**：
/// 这一格传错**不会报错**，注册还在，只是从"跟着作用域走"变成"跟着服务活着"，
/// 而下面每一条"销毁之后东西没了"的断言正是唯一能发现它的地方。
/// </para>
/// <para>
/// <b>两处上游写法在本仓换了形状，语义不变：</b>
/// </para>
/// <list type="number">
/// <item>上游 <c>mintScope</c> 用一个 <c>inject: ['systemPrompt']</c> 的插件铸作用域，
/// 是为了让作用域的上下文**能解析到服务**。本仓直接持有服务实例，于是
/// <see cref="Scope.Mint"/> 就够——要传的只是那个上下文。</item>
/// <item>上游 <c>await scope.dispose()</c> 对应 <see cref="Scope.DisposeAsync"/>；
/// `dispose()` 是同步的（作用域清理本身是异步的），所以用例是 <c>async Task</c>。</item>
/// </list>
/// </remarks>
public sealed class SystemPromptScopeTests
{
    private const string Identity = SystemPrompt.HarnessIdentityText;

    // ── 作用域分区 ──────────────────────────────────────────────────────────

    /// <summary>作用域里的人格分区只遮蔽它自己那个作用域。</summary>
    /// <remarks>
    /// <b>遮蔽靠"同名合并"，不靠顺序。</b> 合并按名字取最近的一层，于是作用域那一条无论
    /// 位置值是多少都顶掉全局那一条——判据要同时看两侧，只看作用域那侧的话，
    /// 一个"把两层都留下、只是把作用域的排在前面"的实现同样通过。
    /// </remarks>
    [Fact]
    public void AScopedPersonaShadowsTheDeploymentPersonaForThatScopeOnly()
    {
        var (ctx, service) = Mount(new SystemPromptConfig { PersonaPrefix = "You are the deployment." });
        var scope = Scope.Mint(ctx, "child");

        service.Section(
            new PromptSection
            {
                Name = PromptOrders.PersonaPrefixSection,
                Order = 0,
                Text = "You run tests.",
            },
            scope.Ctx);

        var scoped = PromptRender.RenderPrompt(service.Assemble(new AssembleContext { Scope = scope.Key }));
        var global = PromptRender.RenderPrompt(service.Assemble());

        Assert.Contains("You run tests.", scoped, StringComparison.Ordinal);
        Assert.DoesNotContain("You are the deployment.", scoped, StringComparison.Ordinal);
        Assert.Contains("You are the deployment.", global, StringComparison.Ordinal);
        Assert.DoesNotContain("You run tests.", global, StringComparison.Ordinal);
    }

    /// <summary>只有作用域里注册的分区只进那个作用域的装配；作用域销毁之后它们消失。</summary>
    [Fact]
    public async Task ScopedOnlySectionsJoinThatScopeAloneAndDisposalRemovesThem()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child");

        service.Section(new PromptSection { Name = "child:extra", Order = 50, Text = "Extra guidance." }, scope.Ctx);

        Assert.Contains(
            "Extra guidance.",
            PromptRender.RenderPrompt(service.Assemble(new AssembleContext { Scope = scope.Key })),
            StringComparison.Ordinal);
        Assert.DoesNotContain("Extra guidance.", PromptRender.RenderPrompt(service.Assemble()), StringComparison.Ordinal);

        await scope.DisposeAsync();

        Assert.DoesNotContain(
            "Extra guidance.",
            PromptRender.RenderPrompt(service.Assemble(new AssembleContext { Scope = scope.Key })),
            StringComparison.Ordinal);
    }

    /// <summary>重名按层判：全局那层的诊断指向 <c>agent.ctx</c>，作用域那层说"在这个作用域里已注册"。</summary>
    /// <remarks>
    /// <b>两条文案指的是两个不同的方向。</b> 全局那层要回答的是"我想覆盖部署的配置，该往哪写"，
    /// 所以指向每个 agent 自己的上下文；作用域那层要回答的是"这一层里为什么重复了"。
    /// 把两句话写成一句会让前一个问题没有答案。
    /// </remarks>
    [Fact]
    public void DuplicateNamesThrowPerLayer()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child");

        service.Section(new PromptSection { Name = "x", Order = 1, Text = "a" });
        var global = Assert.Throws<InvalidOperationException>(
            () => service.Section(new PromptSection { Name = "x", Order = 1, Text = "b" }));
        Assert.Contains("agent.ctx", global.Message, StringComparison.Ordinal);

        service.Section(new PromptSection { Name = "y", Order = 1, Text = "a" }, scope.Ctx);
        var scoped = Assert.Throws<InvalidOperationException>(
            () => service.Section(new PromptSection { Name = "y", Order = 1, Text = "b" }, scope.Ctx));
        Assert.Contains("already registered in this scope", scoped.Message, StringComparison.Ordinal);
    }

    /// <summary>遮蔽发生在求值之前：被顶掉的全局提供者一次都不跑。</summary>
    /// <remarks>
    /// <b>"没被调用"必须配一个正对照。</b> 同一条判据里作用域那个提供者**恰好被调用一次**——
    /// 否则一个"两个提供者都不求值"的坏实现也能让否定断言成立。
    /// </remarks>
    [Fact]
    public void ShadowsAGlobalSectionBeforeEvaluatingEitherTextProvider()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child");
        var globalCalls = 0;
        var scopedCalls = 0;

        service.Section(new PromptSection
        {
            Name = "shared",
            Order = 1,
            Text = PromptText.Dynamic(_ =>
            {
                globalCalls++;
                return "global text";
            }),
        });
        service.Section(new PromptSection
        {
            Name = "shared",
            Order = 1,
            Text = PromptText.Dynamic(_ =>
            {
                scopedCalls++;
                return "scoped text";
            }),
        }, scope.Ctx);

        var assembly = service.Assemble(new AssembleContext { Scope = scope.Key });

        Assert.Equal("scoped text", assembly.Sections.Single(section => section.Name == "shared").Text);
        Assert.Equal(0, globalCalls);
        Assert.Equal(1, scopedCalls);
    }

    // ── 作用域变量 ──────────────────────────────────────────────────────────

    /// <summary>作用域变量遮蔽全局同名变量，只对它自己那个作用域。</summary>
    [Fact]
    public void AScopedVariableShadowsItsGlobalNameTwinForThatScope()
    {
        var (ctx, service) = Mount(new SystemPromptConfig { PersonaPrefix = "Mode: {{mode}}." });
        var scope = Scope.Mint(ctx, "child");

        service.Variable("mode", _ => "normal");
        service.Variable("mode", _ => "strict", scope.Ctx);

        Assert.Contains(
            "Mode: strict.",
            PromptRender.RenderPrompt(service.Assemble(new AssembleContext { Scope = scope.Key })),
            StringComparison.Ordinal);
        Assert.Contains("Mode: normal.", PromptRender.RenderPrompt(service.Assemble()), StringComparison.Ordinal);
    }

    /// <summary>同一层里重名抛错；作用域销毁之后它的那一层是干净的。</summary>
    /// <remarks>
    /// <b>上游这条的注释与代码说的不是一件事。</b> 注释写"用**同一个键**重新铸一个作用域是干净的"，
    /// 代码却铸的是另一个名字（<c>child2</c>）。两件事本仓都判：换名字重铸干净（上游代码实际做的），
    /// **同键重铸也干净**（上游注释声称的）——后者是"层被回收"这件事真正的判据，
    /// 而前者在"层压根没被回收，只是新键没有旧内容"时同样成立。
    /// </remarks>
    [Fact]
    public async Task SameLayerVariableDuplicatesThrowAndTheLayerIsCleanAfterDisposal()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child");

        service.Variable("v", _ => "1", scope.Ctx);
        var duplicate = Assert.Throws<InvalidOperationException>(() => service.Variable("v", _ => "2", scope.Ctx));
        Assert.Contains("already registered in this scope", duplicate.Message, StringComparison.Ordinal);

        await scope.DisposeAsync();

        // 换一个键重新铸：干净。
        var renamed = Scope.Mint(ctx, "child2");
        service.Variable("v", _ => "3", renamed.Ctx);

        // **同一个键**重新铸：也干净（这一半钉的是"层被回收"，不是"新键没内容"）。
        var again = Scope.Mint(ctx, "child");
        service.Variable("v", _ => "4", again.Ctx);
        Assert.Equal("4", service.Assemble(new AssembleContext { Scope = again.Key }).Variables["v"]);
    }

    /// <summary>变量提供者在求值过程中把自己换掉：本次装配不受影响，下一次才生效。</summary>
    /// <remarks>
    /// <para>
    /// <b>机制是"代"不是"延迟"。</b> 提供者在求值里撤掉自己那张表的最后一个条目，表随之换了一代；
    /// 正在跑的那次迭代握的是旧代，于是看不见随后插进新代的那个提供者。
    /// 判据必须数**调用次数**（<c>calls</c>），只看返回的文本会在"两次都取到 replacement"时漏过去。
    /// </para>
    /// <para>
    /// <b>同层必须还有别的条目。</b> 这一层同时注册了一个分区，所以撤掉变量之后**层**不空、
    /// 不会被回收——被换代的只是变量那张表。如果层被回收了，第二次装配会走另一条路径，
    /// 这条用例就不再是在判"代"了。
    /// </para>
    /// </remarks>
    [Fact]
    public void DefersAScopedVariableThatReplacesTheLastProviderInItsGeneration()
    {
        var (ctx, service) = Mount(new SystemPromptConfig { PersonaPrefix = "Mode: {{mode}}." });
        var scope = Scope.Mint(ctx, "child");
        var calls = new List<string>();

        service.Section(new PromptSection { Name = "scope:sibling", Order = 1, Text = "Scoped." }, scope.Ctx);

        IEffectHandle? handle = null;
        handle = service.Variable("mode", _ =>
        {
            calls.Add("first");
            handle!.Dispose();
            service.Variable("mode", _ =>
            {
                calls.Add("replacement");
                return "replacement";
            }, scope.Ctx);
            return "first";
        }, scope.Ctx);

        var key = new AssembleContext { Scope = scope.Key };
        Assert.Contains("Mode: first.", PromptRender.RenderPrompt(service.Assemble(key)), StringComparison.Ordinal);
        Assert.Equal(new[] { "first" }, calls);

        Assert.Contains("Mode: replacement.", PromptRender.RenderPrompt(service.Assemble(key)), StringComparison.Ordinal);
        Assert.Equal(new[] { "first", "replacement" }, calls);
    }

    // ── 作用域上下文 ────────────────────────────────────────────────────────

    /// <summary>作用域上下文遮蔽全局同名上下文，并且随作用域一起清理。</summary>
    /// <remarks>重名的诊断文案在上下文这张表里也要精确到 <c>prompt context "policy"</c>——三张表共用一套文案模板，最容易在这里退化。</remarks>
    [Fact]
    public async Task ShadowsAGlobalContextForOneScopeAndCleansUpWithThatScope()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child-context");

        service.Context(new PromptContext { Name = "policy", Order = 1, Text = "global policy" });
        service.Context(new PromptContext { Name = "policy", Order = 1, Text = "scoped policy" }, scope.Ctx);

        var duplicate = Assert.Throws<InvalidOperationException>(
            () => service.Context(new PromptContext { Name = "policy", Order = 2, Text = "duplicate" }, scope.Ctx));
        Assert.Equal("prompt context \"policy\" is already registered in this scope", duplicate.Message);

        Assert.Contains(
            "scoped policy",
            PromptRender.RenderContextSnapshot(service.Assemble(new AssembleContext { Scope = scope.Key })),
            StringComparison.Ordinal);
        Assert.Contains(
            "global policy",
            PromptRender.RenderContextSnapshot(service.Assemble()),
            StringComparison.Ordinal);

        await scope.DisposeAsync();

        Assert.Contains(
            "global policy",
            PromptRender.RenderContextSnapshot(service.Assemble(new AssembleContext { Scope = scope.Key })),
            StringComparison.Ordinal);
    }

    /// <summary>抑制只作用于一个作用域，释放之后它自己恢复。</summary>
    /// <remarks>
    /// 三档都要判：抑制时该作用域**一条都没有**（不是"有但空正文"）、别的装配不受影响、
    /// 释放之后原样回来。只判第一档的话，一个"把抑制器做成全局开关"的实现同样通过。
    /// </remarks>
    [Fact]
    public void SuppressesAllContextForOneScopeAndRestoresItWhenDisposed()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "suppressed-context");
        var key = new AssembleContext { Scope = scope.Key };

        service.Context(new PromptContext { Name = "policy", Order = 1, Text = "global policy" });
        var restore = service.SuppressRuntimeContext(scope.Ctx);

        Assert.Empty(service.Assemble(key).Contexts);
        Assert.Contains("global policy", PromptRender.RenderContextSnapshot(service.Assemble()), StringComparison.Ordinal);

        restore.Dispose();

        Assert.Contains(
            "global policy",
            PromptRender.RenderContextSnapshot(service.Assemble(key)),
            StringComparison.Ordinal);
    }

    // ── 作用域工具提供者与 toolOrder × 限制 ─────────────────────────────────

    /// <summary>作用域提供者只对自己的作用域生效，全局提供者对两者都生效。</summary>
    /// <remarks>顺带钉住顺序：全局在前、作用域链在后——工具顺序是请求字节的一部分。</remarks>
    [Fact]
    public void ScopedProvidersAreConsultedOnlyForTheirScope()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child");

        service.Tools(_ => new ToolProviderResult([Tool("global_tool")]));
        service.Tools(_ => new ToolProviderResult([Tool("scoped_tool")]), scope.Ctx);

        Assert.Equal(
            new[] { "global_tool", "scoped_tool" },
            service.Assemble(new AssembleContext { Scope = scope.Key }).Tools.Select(tool => tool.Name).ToList());
        Assert.Equal(new[] { "global_tool" }, service.Assemble().Tools.Select(tool => tool.Name).ToList());
    }

    /// <summary>撤掉作用域里唯一的工具提供者：这一层空掉、被回收；再注册是一个新层。</summary>
    [Fact]
    public void DisposingAScopedToolProviderEmptiesItsLayerWithoutResidue()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child");
        var key = new AssembleContext { Scope = scope.Key };

        var handle = service.Tools(_ => new ToolProviderResult([Tool("scoped_tool")]), scope.Ctx);
        handle.Dispose();

        Assert.Empty(service.Assemble(key).Tools);

        service.Tools(_ => new ToolProviderResult([Tool("again")]), scope.Ctx);
        Assert.Equal(new[] { "again" }, service.Assemble(key).Tools.Select(tool => tool.Name).ToList());
    }

    /// <summary>被限制掉的 <c>toolOrder</c> 名字是"正常缺席"，拼错的名字仍然抛。</summary>
    /// <remarks>
    /// <b>两条错路必须分开。</b> 「这个名字存在、但本次装配看不见」与「这个名字根本没人注册」
    /// 在 <c>knownNames</c> 上分得开：前者在册（不抛）、后者不在册（抛）。
    /// 只看"装配里有没有这个工具"的话，两者长得一模一样。
    /// </remarks>
    [Fact]
    public void AToolOrderEntryRestrictedAwayIsANormalAbsenceWhileATypoStillThrows()
    {
        var (ctx, service) = Mount(new SystemPromptConfig { ToolOrder = ["bash", PromptOrders.ToolOrderRest] });
        service.Tools(_ => new ToolProviderResult([Tool("read")], ["read", "bash"]));

        Assert.Equal(new[] { "read" }, service.Assemble().Tools.Select(tool => tool.Name).ToList());

        var (_, bad) = Mount(new SystemPromptConfig { ToolOrder = ["basj", PromptOrders.ToolOrderRest] });
        bad.Tools(_ => new ToolProviderResult([Tool("read")], ["read", "bash"]));

        var error = Assert.Throws<InvalidOperationException>(() => bad.Assemble());
        Assert.Equal("toolOrder lists unregistered tool \"basj\"; known tools: bash, read", error.Message);
    }

    // ── 作用域上的装配与刷新 ────────────────────────────────────────────────

    /// <summary>刷新走的是同一套作用域提供者与抑制，与装配一致。</summary>
    /// <remarks>
    /// <para>
    /// 这条把三件事串起来：作用域上下文遮蔽全局、刷新**重新求值**（<c>before</c> → <c>after</c>）、
    /// 以及"当前抑制只留必需条目"。第二段换成"全局装配 + 无上下文刷新"，
    /// 判的是另一条：没有作用域的刷新只看全局那层，别把上一个作用域的状态带出来。
    /// </para>
    /// <para>
    /// 顺序也是判据：先装配再改 <c>current</c>，所以被接受的装配里是 <c>before</c>；
    /// 反过来写（先改再装配）会让"刷新是否重新求值"这件事判不出来。
    /// </para>
    /// </remarks>
    [Fact]
    public void RefreshesThroughTheSameScopedProvidersAndSuppressionAsAssembly()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "refresh");
        var current = "before";

        service.Context(new PromptContext { Name = "fact", Order = 0, Text = "global" });
        service.Context(new PromptContext
        {
            Name = "fact",
            Order = 0,
            Required = true,
            Text = PromptText.Dynamic(_ => current),
        }, scope.Ctx);
        service.Context(new PromptContext { Name = "optional", Order = 10, Text = "optional" }, scope.Ctx);

        var key = new AssembleContext { Scope = scope.Key };
        var accepted = service.Assemble(key);
        current = "after";

        var restore = service.SuppressRuntimeContext(scope.Ctx);
        Assert.Equal(new[] { ("fact", "after") }, Pairs(service.RefreshContext(accepted, key).Contexts));

        restore.Dispose();
        Assert.Equal(
            new[] { ("fact", "global") },
            Pairs(service.RefreshContext(service.Assemble()).Contexts));
    }

    /// <summary>注册在某个作用域上的装配监听器只整形那个作用域的装配。</summary>
    /// <remarks>
    /// <b>两个方向都要判。</b> 只判"作用域装配里有它"的话，一个把监听器装到全局的实现也通过；
    /// 只判"全局装配里没有它"的话，一个**没有把监听器接上**的实现同样通过。
    /// 再加上"被调用了几次"——<c>shaped</c> 恰好一条，说明全局那次装配根本没有走到它。
    /// </remarks>
    [Fact]
    public void AnAgentCtxAssembleListenerShapesOnlyItsOwnScopesAssemblies()
    {
        var (ctx, service) = Mount();
        var scope = Scope.Mint(ctx, "child");
        var shaped = new List<object?>();

        OnAssemble(scope.Ctx, (assembly, context, next) =>
        {
            shaped.Add(context.Scope);
            var result = next();
            ((PromptAssembly)result!).Sections.Add(new AssembledSection { Name = "listener:extra", Text = "listener text" });
            return result;
        });

        var scoped = service.Assemble(new AssembleContext { Scope = scope.Key });
        var global = service.Assemble();

        Assert.Contains(scoped.Sections, section => section.Name == "listener:extra");
        Assert.DoesNotContain(global.Sections, section => section.Name == "listener:extra");
        Assert.Equal(new object?[] { scope.Key }, shaped);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static (Context Ctx, SystemPrompt Service) Mount(SystemPromptConfig? config = null)
    {
        var ctx = new Context();
        return (ctx, new SystemPrompt(ctx, config ?? new SystemPromptConfig()));
    }

    private static IEffectHandle OnAssemble(
        Context ctx,
        Func<PromptAssembly, AssembleContext, Func<object?>, object?> listener) =>
        ctx.On(
            SystemPrompt.AssembleEvent,
            args => listener((PromptAssembly)args[0]!, (AssembleContext)args[1]!, (Func<object?>)args[^1]!));

    private static ToolSchema Tool(string name) => new(
        name,
        $"tool {name}",
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal),
        },
        false);

    private static List<(string Name, string Text)> Pairs(IEnumerable<AssembledContext> contexts) =>
        contexts.Select(context => (context.Name, context.Text)).ToList();
}
