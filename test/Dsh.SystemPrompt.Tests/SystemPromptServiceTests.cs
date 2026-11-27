namespace Dsh.SystemPrompt.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>服务本体：注册、装配、装配瀑布、complete 还原、变量。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>tests/system-prompt.spec.ts</c>（812 行 / 53 个 `it`）里**要真服务**的那批。
/// B3.4a 已经吃掉"直接对 <c>renderPrompt({...})</c> 断言"的 12 个（13 次执行）；
/// 本文件覆盖注册与装配这一半，`refreshContext` 那 4 个（5 次执行）与 `scoped.spec.ts` 的 14 个
/// 属 B3.4c。
/// </para>
/// <para>
/// <b>三条上游写法在本仓必须换一种观察方式，语义不变：</b>
/// </para>
/// <list type="number">
/// <item>上游 <c>await ctx.plugin(SystemPrompt, config)</c> 在这里写成
/// <c>new SystemPrompt(ctx, config)</c>——本仓的服务是普通类，构造器就是装载点；
/// <b>插件入口</b>（`SystemPrompt.Plugin`）另有一组判据（`PluginEntryTests`，`C397`），
/// 这一组只判装配语义，不重复判"装得上"。</item>
/// <item>上游监听器是 <c>async</c>，本仓的瀑布是同步的（`C246`）：<c>args[^1]</c> 是
/// <c>Func&lt;object?&gt;</c>，返回它就等于上游的 <c>return next()</c>。</item>
/// <item>上游断言 <c>assembly.variables</c> 是 <c>{ who: undefined }</c>；本仓是
/// <c>OrderedDictionary</c> 里一个 <see langword="null"/> 值——"键在、值没有"。</item>
/// </list>
/// </remarks>
public sealed class SystemPromptServiceTests
{
    private const string Identity = SystemPrompt.HarnessIdentityText;

    // ── 内置分区与配置 ──────────────────────────────────────────────────────

    /// <summary>可选上下文被抑制时，<c>required</c> 的用户上下文仍然留下。</summary>
    /// <remarks>
    /// 三件事一起判：① <c>required</c> 的活下来；② 可选提供者**根本没被求值**
    /// （不是"求值后丢掉"）；③ 瀑布里挂上的未注册上下文**也被清掉**——
    /// 只判前两条的话，一个"在装配末尾过滤一次"的实现会让第三条漏过去。
    /// </remarks>
    [Fact]
    public void RetainsRequiredUserContextWhenOptionalContextIsSuppressed()
    {
        var (ctx, service) = Mount(new SystemPromptConfig { IncludeRuntimeContext = false });

        service.Context(new PromptContext
        {
            Name = "directory",
            Order = 0,
            Required = true,
            Text = "Directory: /project",
        });
        service.Context(new PromptContext
        {
            Name = "optional",
            Order = 1,
            Text = PromptText.Dynamic(_ => throw new InvalidOperationException("suppressed provider ran")),
        });
        OnAssemble(ctx, (assembly, _, next) =>
        {
            assembly.Contexts.Add(new AssembledContext { Name = "unregistered", Text = "should stay suppressed" });
            return next();
        });

        var assembly = service.Assemble();

        Assert.Contains("Directory: /project", PromptRender.RenderContextSnapshot(assembly), StringComparison.Ordinal);
        Assert.Equal([("directory", "Directory: /project")], Pairs(assembly.Contexts));
        Assert.DoesNotContain("Directory: /project", PromptRender.RenderPrompt(assembly), StringComparison.Ordinal);
    }

    /// <summary>字面上下文在"拼好的快照"和"逐条归属的分区"两处都保持字面。</summary>
    [Fact]
    public void PreservesLiteralContextInBothTheJoinedSnapshotAndAttributedSections()
    {
        var (_, service) = Mount();
        service.Variable("project", _ => "expanded");

        const string literal = "/workspace/{{project}}/{{unregistered}}/{{malformed-name}}";
        service.Context(new PromptContext { Name = "literal", Order = 0, Text = literal, Interpolate = false });
        service.Context(new PromptContext { Name = "template", Order = 1, Text = "{{project}}", Interpolate = true });
        service.Context(new PromptContext { Name = "default", Order = 2, Text = "{{project}}" });

        var assembly = service.Assemble();

        Assert.Equal([literal, "{{project}}", "{{project}}"], assembly.Contexts.Select(context => context.Text));
        Assert.Null(assembly.Contexts[2].Interpolate);

        var sections = PromptRender.RenderContextSections(assembly);
        Assert.Equal(
            [("literal", literal), ("template", "expanded"), ("default", "expanded")],
            sections.Select(section => (section.Name, section.Text)));
    }

    /// <summary>内置身份与配置的人格都要注册，且人格槽名是保留的。</summary>
    [Fact]
    public void RegistersTheHarnessIdentityAndTheConfiguredDeploymentPersona()
    {
        var (_, service) = Mount(new SystemPromptConfig { PersonaPrefix = "You are DeepSeek Harness." });

        var assembly = service.Assemble();

        Assert.Equal(
            ["harness:identity", "deployment:persona-prefix", "deployment:persona-suffix"],
            assembly.Sections.Select(section => section.Name));
        Assert.Equal($"{Identity}\n\nYou are DeepSeek Harness.", PromptRender.RenderPrompt(assembly));

        var error = Assert.Throws<InvalidOperationException>(() => service.Section(new PromptSection
        {
            Name = "deployment:persona-prefix",
            Order = 0,
            Text = "imposter",
        }));
        Assert.Contains(
            "prompt section \"deployment:persona-prefix\" is already registered",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>没有配人格的部署只渲染身份（空正文在渲染时被丢掉）。</summary>
    [Fact]
    public void RendersNoPersonaSectionForAPersonaLessDeployment()
    {
        var (_, service) = Mount();

        Assert.Equal(Identity, PromptRender.RenderPrompt(service.Assemble()));
    }

    /// <summary>自己拥有完整人格的部署可以关掉内置身份。</summary>
    [Fact]
    public void CanOmitTheHarnessIdentityForADeploymentThatOwnsTheCompletePersona()
    {
        var (_, service) = Mount(new SystemPromptConfig
        {
            IncludeHarnessIdentity = false,
            PersonaPrefix = "You are a helpful software engineer assistant.",
        });

        var assembly = service.Assemble();

        Assert.Equal(
            ["deployment:persona-prefix", "deployment:persona-suffix"],
            assembly.Sections.Select(section => section.Name));
        Assert.Equal(
            "You are a helpful software engineer assistant.",
            PromptRender.RenderPrompt(assembly));
    }

    /// <summary>抑制运行时上下文：可选提供者一次都不跑，瀑布加的也不收。</summary>
    [Fact]
    public void CanSuppressRuntimeContextWithoutEvaluatingProvidersOrAcceptingWaterfallAdditions()
    {
        var (ctx, service) = Mount(new SystemPromptConfig { IncludeRuntimeContext = false });

        var providerCalls = 0;
        service.Context(new PromptContext
        {
            Name = "policy",
            Order = 0,
            Text = PromptText.Dynamic(_ => $"policy {++providerCalls}"),
        });
        OnAssemble(ctx, (assembly, _, next) =>
        {
            assembly.Contexts.Add(new AssembledContext { Name = "late", Text = "late context" });
            return next();
        });

        Assert.Empty(service.Assemble().Contexts);
        Assert.Equal(0, providerCalls);
    }

    /// <summary>抑制器一释放，可选上下文就回来（撤销动作不能丢）。</summary>
    /// <remarks>
    /// <b>自己补的判据。</b> 上游这条路径只被 `refreshContext` 那批用例间接走到（属 B3.4c），
    /// 而"装配时按抑制过滤"这一侧**一条用例都没有**——一个注册抑制器却返回空撤销的实现
    /// 会让全部上游用例保持绿色。三格必须一起判：注册前有、抑制时没有、释放后又有。
    /// </remarks>
    [Fact]
    public void LiftsSuppressionWhenTheSuppressorIsDisposed()
    {
        var (_, service) = Mount();
        service.Context(new PromptContext { Name = "optional", Order = 0, Text = "optional" });
        Assert.Single(service.Assemble().Contexts);

        var handle = service.SuppressRuntimeContext();
        Assert.Empty(service.Assemble().Contexts);

        handle.Dispose();
        Assert.Single(service.Assemble().Contexts);
    }

    /// <summary>直接构造（不经配置层）也要给出同样的内置项。</summary>
    /// <remarks>
    /// 上游这条挡的是"绕开 schema 带来的默认值"。本仓没有 schema 层，构造器的
    /// <see cref="SystemPromptConfig"/> 默认值就是那层默认值——这条判据仍然有用：
    /// 它钉住"默认配置等于上游 schema 的默认值"。
    /// </remarks>
    [Fact]
    public void ToleratesASchemaBypassingDirectConstruction()
    {
        var service = new SystemPrompt(new Context(), new SystemPromptConfig());

        Assert.Equal(Identity, PromptRender.RenderPrompt(service.Assemble()));
    }

    /// <summary>人格里未注册的引用，要在渲染时按分区名归因。</summary>
    /// <remarks>
    /// <b>归因名是 <c>deployment:persona-suffix</c>，不是"人格"。</b> 装配阶段不求值插值，
    /// 所以这条错误只能在渲染时报——那正是它必须指到具体分区的原因。
    /// </remarks>
    [Fact]
    public void ReportsStrictInterpolationErrorsAgainstTheContributingSection()
    {
        var (_, service) = Mount(new SystemPromptConfig
        {
            PersonaPrefix = "Model {{model}}.",
            PersonaSuffix = "Workspace {{cwd}}.",
        });
        service.Variable("model", _ => "m");
        service.Section(new PromptSection { Name = "guidance", Order = 100, Text = "Use tools." });

        var unresolved = service.Assemble();
        var error = Assert.Throws<InvalidOperationException>(() => PromptRender.RenderPrompt(unresolved));
        Assert.Contains(
            "unknown prompt variable \"{{cwd}}\" in section \"deployment:persona-suffix\"",
            error.Message,
            StringComparison.Ordinal);

        service.Variable("cwd", _ => "/work");
        Assert.Equal(
            $"{Identity}\n\nModel m.\n\nUse tools.\n\nWorkspace /work.",
            PromptRender.RenderPrompt(service.Assemble()));
    }

    // ── 装配 ────────────────────────────────────────────────────────────────

    /// <summary>分区按位置、上下文按位置、工具收齐、变量为空。</summary>
    [Fact]
    public void AssemblesSectionsInOrderWithContextResolvedTextAndCollectedTools()
    {
        var (_, service) = Mount(new SystemPromptConfig { PersonaPrefix = "You are DeepSeek Harness." });

        service.Section(new PromptSection
        {
            Name = "cwd",
            Order = 20,
            Text = PromptText.Dynamic(_ => "cwd: /tmp"),
        });
        service.Section(new PromptSection { Name = "rules", Order = 10, Text = "Be precise." });
        service.Context(new PromptContext
        {
            Name = "later",
            Order = 20,
            Text = PromptText.Dynamic(_ => "context 2"),
        });
        service.Context(new PromptContext { Name = "earlier", Order = 10, Text = "context 1" });
        service.Tools(_ => new ToolProviderResult([Tool("echo", "echo back")]));

        var assembly = service.Assemble();

        Assert.Equal(
            ["harness:identity", "deployment:persona-prefix", "rules", "cwd", "deployment:persona-suffix"],
            assembly.Sections.Select(section => section.Name));
        Assert.Equal(
            [Identity, "You are DeepSeek Harness.", "Be precise.", "cwd: /tmp", ""],
            assembly.Sections.Select(section => section.Text));
        Assert.Equal([("earlier", "context 1"), ("later", "context 2")], Pairs(assembly.Contexts));
        Assert.Equal(["echo"], assembly.Tools.Select(tool => tool.Name));
        Assert.Empty(assembly.Variables);
        Assert.Equal(
            $"{Identity}\n\nYou are DeepSeek Harness.\n\nBe precise.\n\ncwd: /tmp",
            PromptRender.RenderPrompt(assembly));
        Assert.Equal(
            $"{PromptRender.ContextSnapshotHeader}\n\ncontext 1\n\ncontext 2",
            PromptRender.RenderContextSnapshot(assembly));
    }

    /// <summary>同位置的分区按名字的 code-unit 序，与注册顺序无关。</summary>
    /// <remarks>
    /// <b>两个注册方向都要跑。</b> 只跑一个方向时，"按注册顺序输出"的实现也能通过；
    /// 用的两个名字（<c>zeta</c> 与 <c>äther</c>）在序数序与字典序下**顺序相反**，
    /// 于是这条同时钉住了"用序数比较"这件事。
    /// </remarks>
    [Fact]
    public void BreaksEqualSectionOrdersByCodeUnitNameRegardlessOfRegistrationOrder()
    {
        foreach (var names in new[] { new[] { "äther", "zeta" }, new[] { "zeta", "äther" } })
        {
            var (_, service) = Mount();
            foreach (var name in names)
            {
                service.Section(new PromptSection { Name = name, Order = 10, Text = name });
            }

            Assert.Equal(["zeta", "äther"], Contributed(service.Assemble()));
        }
    }

    /// <summary>分区正文的提供者每次装配都按本次上下文求值。</summary>
    [Fact]
    public void ResolvesSectionTextProvidersAgainstTheAssembleContextAtEachAssembleCall()
    {
        var (_, service) = Mount();
        var calls = 0;
        service.Section(new PromptSection
        {
            Name = "dynamic",
            Order = 0,
            Text = PromptText.Dynamic(context =>
                $"call {++calls} for {(context as MarkedContext)?.Who ?? "nobody"}"),
        });

        Assert.Equal(
            ["call 1 for alice"],
            service.Assemble(new MarkedContext { Who = "alice" }).Sections
                .Where(section => section.Name == "dynamic").Select(section => section.Text));
        Assert.Equal(
            ["call 2 for nobody"],
            service.Assemble().Sections
                .Where(section => section.Name == "dynamic").Select(section => section.Text));
    }

    /// <summary>注册跟着贡献它的 fiber 一起消失（HMR 安全）。</summary>
    /// <remarks>
    /// <b>内置的三条分区要活下来</b>——它们属于服务的 fiber，不属于那个插件。
    /// 只判"插件的四条都没了"的话，一个把内置也一起摘掉的实现仍然通过。
    /// </remarks>
    [Fact]
    public async Task RemovesContributionsWhenTheContributingFiberIsDisposed()
    {
        var (ctx, service) = Mount();

        var fiber = ctx.Registry.Plugin(ctx, new Plugin((inner, _) =>
        {
            service.Section(new PromptSection { Name = "scoped", Order = 0, Text = "scoped section" }, inner);
            service.Context(new PromptContext { Name = "scoped-context", Order = 0, Text = "scoped context" }, inner);
            service.Tools(_ => new ToolProviderResult([Tool("scoped-tool", "")]), inner);
            service.Variable("scoped_var", _ => "v", inner);
            return Effect.None.Instance;
        }, "scoped"));
        await fiber.AwaitAsync();

        var before = service.Assemble();
        Assert.Single(Contributed(before));
        Assert.Single(before.Contexts);
        Assert.Equal([("scoped_var", (string?)"v")], before.Variables.Select(entry => (entry.Key, entry.Value)));

        await fiber.DisposeAsync();

        var after = service.Assemble();
        Assert.Empty(Contributed(after));
        Assert.Empty(after.Contexts);
        Assert.Equal(
            ["harness:identity", "deployment:persona-prefix", "deployment:persona-suffix"],
            after.Sections.Select(section => section.Name));
        Assert.Empty(after.Tools);
        Assert.Empty(after.Variables);
    }

    /// <summary>一次装配是快照：改它的分区、上下文、工具与参数都不影响下一次。</summary>
    /// <remarks>
    /// <b>参数的**嵌套**层也要判。</b> 只判 <c>Tools[0].Description</c> 的话，
    /// 一个"只拷一层字典"的实现照样通过——而"只拷一层"在参数表上是常态错误。
    /// </remarks>
    [Fact]
    public void AssemblesSnapshotsSoOneStepMutationsDoNotLeakIntoFutureAssemblies()
    {
        var (_, service) = Mount();
        service.Section(new PromptSection { Name = "base", Order = 10, Text = "base" });
        service.Tools(_ => new ToolProviderResult([Tool("t", "tool", deferLoading: true)]));

        var first = service.Assemble();
        first.Sections[0].Name = "mutated";
        first.Sections[0].Text = "mutated";
        first.Contexts.Add(new AssembledContext { Name = "mutated", Text = "mutated" });
        first.Tools[0] = first.Tools[0] with { Description = "mutated" };
        var parameters = (Dictionary<string, object?>)first.Tools[0].Parameters;
        ((Dictionary<string, object?>)parameters["properties"]!)["leak"] = "yes";

        var second = service.Assemble();
        Assert.Equal(
            ["harness:identity", "deployment:persona-prefix", "base", "deployment:persona-suffix"],
            second.Sections.Select(section => section.Name));
        Assert.Equal(Identity, second.Sections[0].Text);
        Assert.Empty(second.Contexts);
        Assert.Equal("tool", second.Tools[0].Description);
        Assert.True(second.Tools[0].DeferLoading);
        Assert.Empty((Dictionary<string, object?>)second.Tools[0].Parameters["properties"]!);
    }

    /// <summary>装配会把参数表拷走：监听器改不到提供者手里那一份。</summary>
    /// <remarks>
    /// <b>自己补的判据，因为上游那条用例的参数是"每次现造一个"。</b> 上游 525 那条每调用一次
    /// 就 <c>parameters: {}</c> 造一个新对象，于是**没有任何一条上游用例**能把
    /// <c>structuredClone</c> 的缺席照出来——夹具的"每次都是新的"把判据一起稳定掉了。
    /// 这里让提供者复用同一张表（真实提供者就是这么写的：模块级常量），
    /// 于是"只拷一层"会红。
    /// </remarks>
    [Fact]
    public void CopiesParametersSoAListenerMutationDoesNotReachTheProvider()
    {
        var (ctx, service) = Mount();
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal),
        };
        service.Tools(_ => new ToolProviderResult([new ToolSchema("t", "tool", parameters)]));

        var providerSawLeak = false;
        OnAssemble(ctx, (assembly, _, next) =>
        {
            ((Dictionary<string, object?>)assembly.Tools[0].Parameters["properties"]!)["leak"] = "yes";
            providerSawLeak = ((Dictionary<string, object?>)parameters["properties"]!).Count > 0;
            return next();
        });

        var second = service.Assemble();

        // ① 提供者手里那张表没被改动 —— 这条是**否定断言**。
        Assert.False(providerSawLeak, "监听器改到了提供者的参数表：装配没拷参数");

        // ② 正对照：监听器确实改到了它自己拿到的装配（否则 ① 是空的）。
        Assert.Single((Dictionary<string, object?>)second.Tools[0].Parameters["properties"]!);
    }

    // ── 注册的拒绝与回滚 ────────────────────────────────────────────────────

    /// <summary>同名分区被拒，且失败的注册不留下任何痕迹。</summary>
    [Fact]
    public void RejectsADuplicateSectionNameWithoutLeaking()
    {
        var (_, service) = Mount();
        service.Section(new PromptSection { Name = "dup", Order = 0, Text = "first" });

        var error = Assert.Throws<InvalidOperationException>(
            () => service.Section(new PromptSection { Name = "dup", Order = 1, Text = "second" }));
        Assert.Contains("prompt section \"dup\" is already registered", error.Message, StringComparison.Ordinal);

        var assembly = service.Assemble();
        Assert.Equal(["dup"], Contributed(assembly));
        Assert.Equal(
            ["first"],
            assembly.Sections.Where(section => section.Name == "dup").Select(section => section.Text));
    }

    /// <summary>位置不是有限数即拒。</summary>
    /// <remarks>
    /// <c>NaN</c> 参与比较恒假，让它进表就是让整张表的顺序取决于比较次数——所以这条判在注册时，
    /// 且要求失败之后表里什么都没有（正对照）。
    /// </remarks>
    [Fact]
    public void RejectsANonFiniteSectionOrder()
    {
        var (_, service) = Mount();

        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => service.Section(new PromptSection { Name = "bad-order", Order = double.NaN, Text = "x" }));
        Assert.Contains("order must be a finite number", error.Message, StringComparison.Ordinal);
        Assert.Empty(Contributed(service.Assemble()));
    }

    /// <summary>上下文的重名与非有限位置都被拒，同样不留痕迹。</summary>
    [Fact]
    public void RejectsDuplicateAndNonFiniteContextRegistrationsWithoutLeaking()
    {
        var (_, service) = Mount();
        service.Context(new PromptContext { Name = "policy", Order = 1, Text = "first" });

        var duplicate = Assert.Throws<InvalidOperationException>(
            () => service.Context(new PromptContext { Name = "policy", Order = 2, Text = "second" }));
        Assert.Contains("prompt context \"policy\" is already registered", duplicate.Message, StringComparison.Ordinal);

        var nonFinite = Assert.Throws<ArgumentOutOfRangeException>(
            () => service.Context(new PromptContext { Name = "bad", Order = double.PositiveInfinity, Text = "x" }));
        Assert.Contains("prompt context \"bad\" order must be a finite number", nonFinite.Message, StringComparison.Ordinal);

        Assert.Equal([("policy", "first")], Pairs(service.Assemble().Contexts));
    }

    /// <summary>变化通知的监听器抛错时，这次注册要回滚。</summary>
    /// <remarks>
    /// <b>只抛第一次。</b> 回滚路径自己也会发一次通知；用"抛满三次"的守卫会把回滚那次也算进去，
    /// 于是分不清"注册失败"与"回滚失败"。
    /// </remarks>
    [Fact]
    public void RollsBackASectionWhenAChangeListenerThrows()
    {
        var (ctx, service) = Mount();

        var threw = false;
        var off = OnChange(ctx, () =>
        {
            if (!threw)
            {
                threw = true;
                throw new InvalidOperationException("boom change listener");
            }
        });

        var error = Assert.Throws<InvalidOperationException>(
            () => service.Section(new PromptSection { Name = "p", Order = 0, Text = "persona" }));
        Assert.Equal("boom change listener", error.Message);
        Assert.Empty(Contributed(service.Assemble()));

        off.Dispose();
        service.Section(new PromptSection { Name = "p", Order = 0, Text = "persona" });
        Assert.Equal(["p"], Contributed(service.Assemble()));
    }

    /// <summary>工具提供者的注册也要回滚。</summary>
    [Fact]
    public void RollsBackAToolProviderWhenAChangeListenerThrows()
    {
        var (ctx, service) = Mount();

        var threw = false;
        var off = OnChange(ctx, () =>
        {
            if (!threw)
            {
                threw = true;
                throw new InvalidOperationException("boom change listener");
            }
        });

        Assert.Throws<InvalidOperationException>(
            () => service.Tools(_ => new ToolProviderResult([Tool("t", "")])));
        Assert.Empty(service.Assemble().Tools);

        off.Dispose();
        service.Tools(_ => new ToolProviderResult([Tool("t", "")]));
        Assert.Equal(["t"], service.Assemble().Tools.Select(tool => tool.Name));
    }

    /// <summary>变量的注册也要回滚。</summary>
    [Fact]
    public void RollsBackAVariableWhenAChangeListenerThrows()
    {
        var (ctx, service) = Mount();

        var threw = false;
        var off = OnChange(ctx, () =>
        {
            if (!threw)
            {
                threw = true;
                throw new InvalidOperationException("boom change listener");
            }
        });

        Assert.Throws<InvalidOperationException>(() => service.Variable("v", _ => "x"));
        Assert.Empty(service.Assemble().Variables);

        off.Dispose();
        service.Variable("v", _ => "x");
        Assert.Equal([("v", (string?)"x")], service.Assemble().Variables.Select(entry => (entry.Key, entry.Value)));
    }

    /// <summary>装配期间的提供者注册不算本次——清单在求值**之前**就取好了。</summary>
    /// <remarks>
    /// <b>这条判的是顺序，不是数量。</b> 第一次装配看到 <c>first</c>、第二次看到
    /// <c>first ＋ late</c>；一个"边求值边扩表"的实现会在第一次就看到两条。
    /// </remarks>
    [Fact]
    public void SnapshotsToolProviderMembershipBeforeEvaluatingAnAssembly()
    {
        var (_, service) = Mount();
        var added = false;
        service.Tools(_ =>
        {
            if (!added)
            {
                added = true;
                service.Tools(_ => new ToolProviderResult([Tool("late", "")]));
            }

            return new ToolProviderResult([Tool("first", "")]);
        });

        Assert.Equal(["first"], service.Assemble().Tools.Select(tool => tool.Name));
        Assert.Equal(["first", "late"], service.Assemble().Tools.Select(tool => tool.Name));
    }

    // ── 装配瀑布 ────────────────────────────────────────────────────────────

    /// <summary>多个监听器按注册顺序串起来，并且都收得到调用方上下文。</summary>
    [Fact]
    public void ComposesMultipleAssembleWaterfallListenersInOrderWithTheContext()
    {
        var (ctx, service) = Mount();
        service.Section(new PromptSection { Name = "base", Order = 10, Text = "base" });

        var seenContexts = new List<AssembleContext>();
        OnAssemble(ctx, (assembly, context, next) =>
        {
            seenContexts.Add(context);
            assembly.Sections.Add(new AssembledSection { Name = "from-a", Text = "a" });
            return next();
        });

        var seenNames = new List<string[]>();
        OnAssemble(ctx, (assembly, _, next) =>
        {
            seenNames.Add([.. assembly.Sections.Select(section => section.Name)]);
            return next();
        });

        var passed = new AssembleContext();
        var assembly = service.Assemble(passed);

        Assert.Equal(
            [["harness:identity", "deployment:persona-prefix", "base", "deployment:persona-suffix", "from-a"]],
            seenNames);
        Assert.Equal(
            ["harness:identity", "deployment:persona-prefix", "base", "deployment:persona-suffix", "from-a"],
            assembly.Sections.Select(section => section.Name));
        Assert.Same(passed, seenContexts[0]);
    }

    /// <summary>不调 <c>next()</c> 即短路：返回什么就是什么。</summary>
    [Fact]
    public void LetsAWaterfallListenerShortCircuitByNotCallingNext()
    {
        var (ctx, service) = Mount();
        service.Section(new PromptSection { Name = "real", Order = 0, Text = "real" });

        OnAssemble(ctx, (_, _, _) => PromptAssembly.Empty());

        Assert.Empty(service.Assemble().Sections);
    }

    /// <summary>没有要还原的东西时，装配返回的**就是**瀑布给出的那个实例。</summary>
    /// <remarks>
    /// <b>自己补的判据，钉的是"瀑布结果即权威"这句注释。</b> 上游在两处直接
    /// <c>return transformed</c>——一处是"没有 complete 且没抑制"，另一处是无条件兜底。
    /// 少了这条，把那一支写成"总是重建一份"的实现也全绿（那是 M17 的绿），
    /// 而"重建一份"会让下游任何按引用认装配的地方（缓存、去重、日志）静默失配。
    /// </remarks>
    [Fact]
    public void ReturnsTheWaterfallValueItselfWhenNothingNeedsRestoring()
    {
        var (ctx, service) = Mount();
        var produced = PromptAssembly.Empty();
        OnAssemble(ctx, (_, _, _) => produced);

        Assert.Same(produced, service.Assemble());
    }

    /// <summary>一条生效的 complete 分区在瀑布之后被还原成**唯一**分区。</summary>
    /// <remarks>
    /// 两个方向都要判：监听器把它的正文改成 <c>mutated</c> 之后，还原的必须是**装配前**的
    /// <c>Exact prompt.</c>；监听器推进来的 <c>late</c> 也要消失。只判后者的话，
    /// 一个"把 sections 换成 [现在的 complete]"的实现照样通过。
    /// </remarks>
    [Fact]
    public void RestoresOneCompleteSectionAfterTheAssemblyWaterfall()
    {
        var (ctx, service) = Mount();
        service.Section(new PromptSection { Name = "complete", Order = 10, Text = "Exact prompt.", Complete = true });
        service.Section(new PromptSection { Name = "extra", Order = 20, Text = "extra" });

        OnAssemble(
            ctx,
            (assembly, _, next) =>
            {
                var complete = assembly.Sections.FirstOrDefault(section => section.Name == "complete")
                    ?? throw new InvalidOperationException("complete section missing before waterfall");
                complete.Text = "mutated";
                assembly.Sections.Add(new AssembledSection { Name = "late", Text = "late" });
                return next();
            },
            prepend: true);

        var assembly = service.Assemble();
        Assert.Equal(["complete"], assembly.Sections.Select(section => section.Name));
        Assert.Equal("Exact prompt.", assembly.Sections[0].Text);
    }

    /// <summary>两条生效的 complete 分区让装配失败（名字按 JSON 字面量列出）。</summary>
    [Fact]
    public void RejectsMultipleEffectiveCompleteSections()
    {
        var (_, service) = Mount();
        service.Section(new PromptSection { Name = "first", Order = 10, Text = "first", Complete = true });
        service.Section(new PromptSection { Name = "second", Order = 20, Text = "second", Complete = true });

        var error = Assert.Throws<InvalidOperationException>(() => service.Assemble());
        Assert.Equal("multiple complete prompt sections are active: \"first\", \"second\"", error.Message);
    }

    /// <summary>那条文案里的名字是 JSON 字面量，不是"两边加引号"。</summary>
    /// <remarks>
    /// <b>自己补的判据。</b> 上游那条用例只用 <c>first</c> / <c>second</c> 两个干净名字，
    /// 于是 <c>JSON.stringify</c> 与 `"\"" + name + "\""` 给出同一份文案——转义这一步
    /// 在任何上游用例里都碰不到。名字里放一个引号就能分开：
    /// <c>a"b</c> 必须印成 <c>"a\"b"</c>。源码里的实现在 <c>PromptQuote</c>（`C247`）。
    /// </remarks>
    [Fact]
    public void QuotesActiveCompleteSectionNamesAsJsonLiterals()
    {
        var (_, service) = Mount();
        service.Section(new PromptSection { Name = "first\"quoted", Order = 10, Text = "a", Complete = true });
        service.Section(new PromptSection { Name = "second", Order = 20, Text = "b", Complete = true });

        var error = Assert.Throws<InvalidOperationException>(() => service.Assemble());
        Assert.Equal(
            "multiple complete prompt sections are active: \"first\\\"quoted\", \"second\"",
            error.Message);
    }

    // ── 变化通知与直接撤销 ──────────────────────────────────────────────────

    /// <summary>注册与撤销各发一次变化通知。</summary>
    [Fact]
    public void EmitsChangeWhenAToolProviderIsRegisteredAndDisposed()
    {
        var (ctx, service) = Mount();
        var changes = 0;
        OnChange(ctx, () => changes++);

        var handle = service.Tools(_ => new ToolProviderResult([Tool("t", "")]));
        Assert.Equal(1, changes);

        handle.Dispose();
        Assert.Equal(2, changes);
    }

    /// <summary>上下文同理。</summary>
    [Fact]
    public void EmitsChangeWhenAContextIsRegisteredAndDisposed()
    {
        var (ctx, service) = Mount();
        var changes = 0;
        OnChange(ctx, () => changes++);

        var handle = service.Context(new PromptContext { Name = "c", Order = 0, Text = "c" });
        Assert.Equal(1, changes);

        handle.Dispose();
        Assert.Equal(2, changes);
    }

    /// <summary>fiber 释放时工具提供者也跟着走。</summary>
    [Fact]
    public async Task CleansUpToolProvidersOnFiberDispose()
    {
        var (ctx, service) = Mount();

        var fiber = ctx.Registry.Plugin(ctx, new Plugin((inner, _) =>
        {
            service.Tools(_ => new ToolProviderResult([Tool("scoped-tool", "")]), inner);
            return Effect.None.Instance;
        }, "tools-only"));
        await fiber.AwaitAsync();
        Assert.Single(service.Assemble().Tools);

        await fiber.DisposeAsync();
        Assert.Empty(service.Assemble().Tools);
    }

    /// <summary>直接调用返回的句柄也能撤掉一条分区。</summary>
    [Fact]
    public void RemovesSectionWhenReturnedDisposerIsCalledDirectly()
    {
        var (_, service) = Mount();
        var handle = service.Section(new PromptSection { Name = "s", Order = 0, Text = "s" });
        Assert.Equal(["s"], Contributed(service.Assemble()));

        handle.Dispose();
        Assert.Empty(Contributed(service.Assemble()));
    }

    /// <summary>工具提供者同理。</summary>
    [Fact]
    public void RemovesToolProviderWhenReturnedDisposerIsCalledDirectly()
    {
        var (_, service) = Mount();
        var handle = service.Tools(_ => new ToolProviderResult([Tool("t", "")]));
        Assert.Single(service.Assemble().Tools);

        handle.Dispose();
        Assert.Empty(service.Assemble().Tools);
    }

    // ── 变量 ────────────────────────────────────────────────────────────────

    /// <summary>变量按装配上下文求值；注册与撤销各发一次通知；<c>null</c> 是"注册了但没有值"。</summary>
    /// <remarks>
    /// 最后一行是这条用例的重点：<c>null</c> 的键**在表里**。用"没值就把键删掉"的实现
    /// 会让它从 <c>{ who: null }</c> 变成 <c>{}</c>，而下游渲染在两种情况下抛的是两条不同的话。
    /// </remarks>
    [Fact]
    public void ResolvesEachVariableAgainstTheAssembleContextAndEmitsChangeOnRegisterUnregister()
    {
        var (ctx, service) = Mount();
        var changes = 0;
        OnChange(ctx, () => changes++);

        var handle = service.Variable("who", context => (context as MarkedContext)?.Who);
        Assert.Equal(1, changes);

        Assert.Equal(
            [("who", (string?)"alice")],
            service.Assemble(new MarkedContext { Who = "alice" }).Variables.Select(entry => (entry.Key, entry.Value)));
        Assert.Equal(
            [("who", (string?)null)],
            service.Assemble().Variables.Select(entry => (entry.Key, entry.Value)));

        handle.Dispose();
        Assert.Equal(2, changes);
        Assert.Empty(service.Assemble().Variables);
    }

    /// <summary>求值期间注册的变量，后面的求值看得见（活迭代）。</summary>
    [Fact]
    public void LiveIteratesVariablesRegisteredByAnEarlierProvider()
    {
        var (_, service) = Mount();
        var added = false;
        service.Variable("first", _ =>
        {
            if (!added)
            {
                added = true;
                service.Variable("late", _ => "second value");
            }

            return "first value";
        });

        Assert.Equal(
            [("first", (string?)"first value"), ("late", (string?)"second value")],
            service.Assemble().Variables.Select(entry => (entry.Key, entry.Value)));
    }

    /// <summary>重名与不可引用的名字都被拒，且都不留痕迹。</summary>
    [Fact]
    public void RejectsADuplicateVariableNameAndAnUnreferenceableName()
    {
        var (_, service) = Mount();
        service.Variable("model", _ => "m1");

        var duplicate = Assert.Throws<InvalidOperationException>(() => service.Variable("model", _ => "m2"));
        Assert.Contains("prompt variable \"model\" is already registered", duplicate.Message, StringComparison.Ordinal);

        var invalid = Assert.Throws<InvalidOperationException>(() => service.Variable("Not Valid", _ => "x"));
        Assert.Contains("invalid prompt variable name \"Not Valid\"", invalid.Message, StringComparison.Ordinal);

        Assert.Equal(
            [("model", (string?)"m1")],
            service.Assemble().Variables.Select(entry => (entry.Key, entry.Value)));
    }

    /// <summary>人格里的 <c>{{name}}</c> 在渲染时插值。</summary>
    [Fact]
    public void InterpolatesNameReferencesInSectionTextAtRender()
    {
        var (_, service) = Mount(new SystemPromptConfig
        {
            PersonaPrefix = "You run on {{model}} in {{cwd}}.",
        });
        service.Variable("model", _ => "deepseek-v4");
        service.Variable("cwd", _ => "/work");

        Assert.Equal(
            $"{Identity}\n\nYou run on deepseek-v4 in /work.",
            PromptRender.RenderPrompt(service.Assemble()));
    }

    /// <summary>字面分区在 complete 与动态正文的四种组合下都保持字面。</summary>
    /// <param name="complete">是否当作完整提示词。</param>
    /// <param name="dynamic">正文是否由提供者给出。</param>
    /// <remarks>
    /// <b>四种组合一起判，因为这里有两个互不相关的开关。</b> <c>complete</c> 决定"整份提示词
    /// 是不是只剩这一条"，<c>dynamic</c> 决定"正文从哪来"，两者都不该影响"字面不被插值"。
    /// 只跑一种组合时，把 <c>interpolate: false</c> 写在 <c>complete</c> 分支里的实现也能通过。
    /// </remarks>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PreservesLiteralSectionTextWithCompleteAndDynamicCombinations(bool complete, bool dynamic)
    {
        var (_, service) = Mount(new SystemPromptConfig
        {
            IncludeHarnessIdentity = false,
            PersonaPrefix = "{{model}}",
        });
        service.Variable("model", _ => "actual-model");

        var text = "{{item}} {{model}} {{ model }} {{nested{{item}}}}";
        service.Section(new PromptSection
        {
            Name = "literal",
            Order = 1,
            Text = dynamic ? PromptText.Dynamic(_ => text) : text,
            Interpolate = false,
            Complete = complete,
        });

        Assert.Equal(
            complete ? text : $"actual-model\n\n{text}",
            PromptRender.RenderPrompt(service.Assemble()));
    }

    /// <summary>瀑布里的监听器可以加变量、也可以覆盖注册表里的值。</summary>
    /// <remarks>
    /// <b>覆盖与新增各要有判据。</b> 上游这条只判"新增"（<c>extra</c> 本来不在表里）；
    /// 本仓补一次覆盖：同一个键写两次在 <see cref="System.Collections.Specialized.OrderedDictionary{TKey,TValue}"/>
    /// 上**不改变位置**，而"先删再插"的实现会把它挪到表尾——那是渲染顺序之外的差别，
    /// 却会改变错误文案里 <c>registered variables:</c> 的顺序。
    /// </remarks>
    [Fact]
    public void LetsAWaterfallListenerAddOrOverrideVariablesBeforeRender()
    {
        var (ctx, service) = Mount();
        service.Variable("kept", _ => "original");
        service.Section(new PromptSection { Name = "s", Order = 0, Text = "{{extra}} {{kept}}" });

        OnAssemble(ctx, (assembly, _, next) =>
        {
            assembly.Variables["extra"] = "from-waterfall";
            assembly.Variables["kept"] = "overridden";
            return next();
        });

        Assert.Equal($"{Identity}\n\nfrom-waterfall overridden", PromptRender.RenderPrompt(service.Assemble()));
        Assert.Equal(
            ["kept", "extra"],
            service.Assemble(new MarkedContext()).Variables.Keys);
    }

    /// <summary>一个与原型属性同名的变量，注册之后就能用。</summary>
    /// <remarks>
    /// <b>这条在上游是"原型链的两面"，在本仓是"钉住它没有原型链"。</b>
    /// <c>{{constructor}}</c> 在 JS 里会被 <c>Object.prototype</c> 命中（`C245` 的另一半），
    /// 本仓的 <see cref="System.Collections.Specialized.OrderedDictionary{TKey,TValue}"/> 没有继承成员可找，
    /// 于是"注册之后能用"这条判据在这里判的是**注册之后一定命中**，而不是"不再走原型链"。
    /// </remarks>
    [Fact]
    public void AVariableNamedLikeAPrototypePropertyWorksOnceActuallyRegistered()
    {
        var (_, service) = Mount();
        service.Section(new PromptSection { Name = "s", Order = 0, Text = "{{constructor}}" });
        service.Variable("constructor", _ => "registered value");

        Assert.Equal($"{Identity}\n\nregistered value", PromptRender.RenderPrompt(service.Assemble()));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>带一个自定义字段的装配上下文（上游用例靠"塞一个 <c>who</c> 标记"做到这件事）。</summary>
    /// <remarks>
    /// 上游用 <c>as AssembleContext</c> 断言后直接读未声明的字段；本仓的
    /// <see cref="AssembleContext"/> 是可继承的普通类（`C242`），派生一层就是同一件事，
    /// 而且编译期就查得到字段名。
    /// </remarks>
    private sealed class MarkedContext : AssembleContext
    {
        public string? Who { get; init; }
    }

    private static (Context Ctx, SystemPrompt Service) Mount(SystemPromptConfig? config = null)
    {
        var ctx = new Context();
        return (ctx, new SystemPrompt(ctx, config ?? new SystemPromptConfig()));
    }

    /// <summary>挂一个装配瀑布监听器。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="listener">监听器；参数是装配、调用方上下文、<c>next</c>。</param>
    /// <param name="prepend">是否插到已有监听器之前。</param>
    /// <returns>注销句柄。</returns>
    private static IEffectHandle OnAssemble(
        Context ctx,
        Func<PromptAssembly, AssembleContext, Func<object?>, object?> listener,
        bool prepend = false) =>
        ctx.On(
            SystemPrompt.AssembleEvent,
            args => listener((PromptAssembly)args[0]!, (AssembleContext)args[1]!, (Func<object?>)args[^1]!),
            prepend);

    /// <summary>挂一个变化通知监听器（返回 <see langword="null"/>，<c>emit</c> 不看返回值）。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="listener">监听器。</param>
    /// <returns>注销句柄。</returns>
    private static IEffectHandle OnChange(Context ctx, Action listener) =>
        ctx.On(SystemPrompt.ChangeEvent, _ =>
        {
            listener();
            return null;
        });

    private static ToolSchema Tool(string name, string? description = null, bool deferLoading = false) => new(
        name,
        description ?? name,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal),
        },
        deferLoading);

    /// <summary>去掉三个内置分区之后的分区名（上游的 <c>contributed()</c>）。</summary>
    /// <param name="assembly">装配。</param>
    /// <returns>贡献的分区名。</returns>
    private static List<string> Contributed(PromptAssembly assembly) =>
        assembly.Sections
            .Where(section => section.Name is not ("harness:identity" or "deployment:persona-prefix" or "deployment:persona-suffix"))
            .Select(section => section.Name)
            .ToList();

    private static List<(string Name, string Text)> Pairs(IEnumerable<AssembledContext> contexts) =>
        contexts.Select(context => (context.Name, context.Text)).ToList();
}
