namespace Dsh.SystemPrompt;

using System.Collections.Generic;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;

/// <summary>
/// 每个模型步之前被装配的那批提示词输入的注册表（上游 <c>SystemPrompt</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>注册一律走"注册上下文"而不是 <c>this</c>。</b> 一次注册的两件事——落在哪一层、
/// 清理挂在谁的 fiber 上——必须同源。上游靠 cordis 的"服务方法按访问上下文重绑"自动做到
/// 这一点；本仓没有这层重绑（`C240` 同族），于是每个注册方法多收一个
/// <paramref name="caller"/> 上下文，缺省时才退回服务自己的 <see cref="_ctx"/>。
/// 取错这一格**不会报错**：注册还在，只是从"跟着插件卸载"变成"跟着服务活着"。
/// </para>
/// <para>
/// <b><see cref="Assemble"/> 是同步的，上游是 <c>async</c>。</b> 上游那个 <c>async</c> 的
/// 全部作用是"把配置失败塞进声明的异步错误路径"（源码里就是这么注释的：<i>Keep configuration
/// failures on the declared asynchronous error path</i>），它 <c>await</c> 的唯一东西是
/// <c>ctx.waterfall</c>。本仓的 <see cref="Context.Waterfall"/> 是同步的、C# 也没有
/// "把同步抛出折成 rejection"这层需要，于是保留同步 —— 见 `C246`。
/// </para>
/// </remarks>
public sealed class SystemPrompt
{
    /// <summary>服务名（上游 <c>super(ctx, 'systemPrompt')</c>）。</summary>
    public const string ServiceName = "systemPrompt";

    /// <summary>围绕一次装配的合作式瀑布事件名。</summary>
    public const string AssembleEvent = "system-prompt/assemble";

    /// <summary>任何提示词提供者变化时的通知事件名（无载荷）。</summary>
    public const string ChangeEvent = "system-prompt/change";

    /// <summary>内置身份分区的名字。</summary>
    public const string HarnessIdentitySection = "harness:identity";

    /// <summary>内置身份分区的正文。</summary>
    public const string HarnessIdentityText = "You are an AI agent powered by DeepSeek Harness.";

    private readonly Context _ctx;
    private readonly ScopeLayers<PromptLayer> _layers;
    private readonly IReadOnlyList<string>? _toolOrder;

    /// <summary>构造并把自己注册成 <c>systemPrompt</c> 服务。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <param name="config">这一个部署的配置。</param>
    /// <exception cref="InvalidOperationException">配置里的 <c>toolOrder</c> 不合法。</exception>
    /// <remarks>
    /// <b>顺序是契约。</b> 先校验 <c>toolOrder</c>（配置错就不该留下任何已注册的痕迹），
    /// 再注册三个内置分区，最后按需抑制运行时上下文。把校验放到最后会让一个写错配置的部署
    /// 先挂上三张分区再失败——上层看到的"装插件失败"里就带着三处需要回收的副作用。
    /// </remarks>
    public SystemPrompt(Context ctx, SystemPromptConfig config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);

        _ctx = ctx;
        _toolOrder = ToolOrder.Validate(config.ToolOrder);
        _layers = new ScopeLayers<PromptLayer>(
            scope => new PromptLayer(scope),
            () => _ctx.Emit(ChangeEvent));

        ctx.Provide(ServiceName, this);

        // 与所选循环插件无关：Harness 自己的开场白不归任何一个循环。
        if (config.IncludeHarnessIdentity)
        {
            Section(new PromptSection
            {
                Name = HarnessIdentitySection,
                Order = PromptOrders.SectionOrder("HARNESS_IDENTITY"),
                Text = HarnessIdentityText,
            });
        }

        Section(new PromptSection
        {
            Name = PromptOrders.PersonaPrefixSection,
            Order = PromptOrders.SectionOrder("DEPLOYMENT_PERSONA_PREFIX"),
            Text = config.PersonaPrefix,
        });
        Section(new PromptSection
        {
            Name = PromptOrders.PersonaSuffixSection,
            Order = PromptOrders.SectionOrder("DEPLOYMENT_PERSONA_SUFFIX"),
            Text = config.PersonaSuffix,
        });

        if (!config.IncludeRuntimeContext)
        {
            SuppressRuntimeContext();
        }
    }

    /// <summary>在调用方作用域里注册一条有序分区。</summary>
    /// <param name="section">要注册的分区。</param>
    /// <param name="caller">注册方上下文；缺省为服务自己的上下文（全局层）。</param>
    /// <returns>注销这一次注册的句柄。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="PromptSection.Order"/> 不是有限数。</exception>
    /// <exception cref="InvalidOperationException">同一层里已有同名分区。</exception>
    /// <remarks>
    /// <b>顺序的有限性在这里挡，不在装配时挡。</b> <see cref="double.NaN"/> 参与比较恒假，
    /// 一条 <c>NaN</c> 顺序的分区会让整张表的排序结果依赖于它被比较的次数——
    /// 装配时再判就晚了，那时顺序已经排出来了。
    /// </remarks>
    public IEffectHandle Section(PromptSection section, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(section);

        if (!double.IsFinite(section.Order))
        {
            throw new ArgumentOutOfRangeException(
                nameof(section),
                section.Order,
                $"prompt section \"{section.Name}\" order must be a finite number");
        }

        return _layers.Effect(
            caller ?? _ctx,
            layer => layer.Sections.Insert(section.Name, section),
            "systemPrompt.section()");
    }

    /// <summary>在调用方作用域里注册一条有序运行时上下文。</summary>
    /// <param name="context">要注册的上下文。</param>
    /// <param name="caller">注册方上下文；缺省为服务自己的上下文。</param>
    /// <returns>注销这一次注册的句柄。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="PromptContext.Order"/> 不是有限数。</exception>
    /// <exception cref="InvalidOperationException">同一层里已有同名上下文。</exception>
    public IEffectHandle Context(PromptContext context, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!double.IsFinite(context.Order))
        {
            throw new ArgumentOutOfRangeException(
                nameof(context),
                context.Order,
                $"prompt context \"{context.Name}\" order must be a finite number");
        }

        return _layers.Effect(
            caller ?? _ctx,
            layer => layer.Contexts.Insert(context.Name, context),
            "systemPrompt.context()");
    }

    /// <summary>在调用方作用域里抑制可选的运行时上下文。</summary>
    /// <param name="caller">注册方上下文；缺省为服务自己的上下文。</param>
    /// <returns>注销这一次抑制的句柄。</returns>
    /// <remarks>
    /// <b>抑制只影响"可选"的那批，不碰产生事实的服务。</b> 抑制器是匿名条目：两个组件
    /// 各自抑制、各自释放，一个先释放不会把另一个的抑制一起解除——用布尔值就会。
    /// </remarks>
    public IEffectHandle SuppressRuntimeContext(Context? caller = null) =>
        _layers.Effect(
            caller ?? _ctx,
            layer => layer.RuntimeContextSuppressors.Append(true),
            "systemPrompt.suppressRuntimeContext()");

    /// <summary>在调用方作用域里注册一个工具声明提供者。</summary>
    /// <param name="provider">每次装配求值一次。</param>
    /// <param name="caller">注册方上下文；缺省为服务自己的上下文。</param>
    /// <returns>注销这一次注册的句柄。</returns>
    /// <remarks>
    /// <b>注册返回值只用来撤销，不参与求值。</b> 提供者返回保留名
    /// <c>&lt;unlisted-tools&gt;</c> 会让**装配**失败（不是注册失败）：那时才知道它返回了什么。
    /// </remarks>
    public IEffectHandle Tools(ToolProvider provider, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return _layers.Effect(
            caller ?? _ctx,
            layer => layer.ToolProviders.Append(provider),
            "systemPrompt.tools()");
    }

    /// <summary>在调用方作用域里注册一个提示词变量。</summary>
    /// <param name="name">引用名，必须匹配 <c>[a-z][a-z0-9_]*</c>。</param>
    /// <param name="provider">每次装配求值一次；可以返回 <see langword="null"/>。</param>
    /// <param name="caller">注册方上下文；缺省为服务自己的上下文。</param>
    /// <returns>注销这一次注册的句柄。</returns>
    /// <exception cref="InvalidOperationException">名字不合法，或同一层里已有同名变量。</exception>
    /// <remarks>
    /// <b>名字的合法性在注册时判、在渲染时还会再判一次。</b> 这里挡住的是"注册了一个永远引用不到的名字"，
    /// 那边（`PromptRender`）挡住的是"文本里写了一个不合法的引用"。两处文案不同，因为它们要指的方向不同。
    /// </remarks>
    public IEffectHandle Variable(string name, VariableProvider provider, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        if (!PromptRender.IsVariableName(name))
        {
            throw new InvalidOperationException(
                $"invalid prompt variable name \"{name}\" (must match {PromptRender.VariableNameSyntaxText})");
        }

        return _layers.Effect(
            caller ?? _ctx,
            layer => layer.Variables.Insert(name, provider),
            "systemPrompt.variable()");
    }

    /// <summary>读一个集中分配的分区位置。</summary>
    /// <param name="name">稳定的位置名。</param>
    /// <returns>分区的排序值。</returns>
    public double GetSectionOrder(string name) => PromptOrders.SectionOrder(name);

    /// <summary>读一个集中分配的上下文位置。</summary>
    /// <param name="name">稳定的位置名。</param>
    /// <returns>上下文的排序值。</returns>
    public double GetContextOrder(string name) => PromptOrders.ContextOrder(name);

    /// <summary>
    /// 装配全局与作用域提供者、脱开工具参数、排成规范顺序，然后跑装配瀑布。
    /// </summary>
    /// <param name="context">可选的作用域，以及插件自己往装配上下文里加的字段。</param>
    /// <returns>瀑布之后的装配；生效的 complete 分区已经还原成唯一分区。</returns>
    /// <exception cref="InvalidOperationException">
    /// 多于一条生效的 complete 分区、提供者返回保留名、<c>toolOrder</c> 点名了不在册的工具，
    /// 或瀑布返回了非装配值。
    /// </exception>
    public PromptAssembly Assemble(AssembleContext? context = null)
    {
        context ??= new AssembleContext();

        var scope = context.Scope;
        var scopeLayers = _layers.ChainLayers(scope);
        var suppressed = !_layers.Global.RuntimeContextSuppressors.IsEmpty
            || scopeLayers.Any(layer => !layer.RuntimeContextSuppressors.IsEmpty);

        // 作用域变量遮蔽全局变量：先铺全局，再沿链由远及近覆盖。
        var variables = new OrderedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var entry in _layers.Global.Variables.Entries())
        {
            variables[entry.Key] = entry.Value(context);
        }

        foreach (var layer in scopeLayers)
        {
            foreach (var entry in layer.Variables.Entries())
            {
                variables[entry.Key] = entry.Value(context);
            }
        }

        var sectionByName = _layers.Merge(scope, layer => layer.Sections);
        var contextByName = _layers.Merge(scope, layer => layer.Contexts);

        // 提供者清单**先**取成快照，再逐个求值：一个提供者在求值过程中注册了新的提供者，
        // 不该参与本次装配（否则"本次可见的工具"取决于提供者的求值顺序）。
        var providers = _layers.Global.ToolProviders.Values()
            .Concat(scopeLayers.SelectMany(layer => layer.ToolProviders.Values()))
            .ToList();

        var collected = new List<ToolSchema>();
        var knownNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            var result = provider(context);
            var schemas = result.Schemas
                .Select(schema => new ToolSchema(
                    schema.Name,
                    schema.Description,
                    ToolParameters.Snapshot(schema.Parameters),
                    schema.DeferLoading))
                .ToList();
            collected.AddRange(schemas);
            foreach (var name in result.KnownNames ?? schemas.Select(schema => schema.Name).ToList())
            {
                knownNames.Add(name);
            }
        }

        var sectionDefinitions = sectionByName.Values.ToList();
        sectionDefinitions.Sort(CompareSections);

        var completeSections = sectionDefinitions.Where(section => section.Complete == true).ToList();
        if (completeSections.Count > 1)
        {
            throw new InvalidOperationException(
                $"multiple complete prompt sections are active: {string.Join(", ", completeSections.Select(section => PromptQuote.Quote(section.Name)))}");
        }

        AssembledSection? completeSection = null;
        var sections = new List<AssembledSection>(sectionDefinitions.Count);
        foreach (var definition in sectionDefinitions)
        {
            var assembled = new AssembledSection
            {
                Name = definition.Name,
                Text = definition.Text.Resolve(context),
                Interpolate = definition.Interpolate,
            };

            // 存的是**装配前**的副本：瀑布里的监听器改得动 sections[]，改不动这一份。
            if (definition.Complete == true)
            {
                completeSection = new AssembledSection
                {
                    Name = assembled.Name,
                    Text = assembled.Text,
                    Interpolate = assembled.Interpolate,
                };
            }

            sections.Add(assembled);
        }

        var assembly = new PromptAssembly
        {
            Sections = sections,
            Contexts = contextByName.Values
                .Where(entry => !suppressed || entry.Required == true)
                .OrderBy(entry => entry.Order)
                .Select(entry => ResolveContext(entry, context))
                .ToList(),
            Tools = ToolOrder.Apply(collected, _toolOrder, knownNames),
            Variables = variables,
        };

        if (_ctx.Waterfall(AssembleEvent, [assembly, context], () => assembly) is not PromptAssembly transformed)
        {
            throw new InvalidOperationException(
                "the system-prompt/assemble waterfall returned no assembly (a waterfall listener must call next() or return one)");
        }

        if (completeSection is null && !suppressed)
        {
            return transformed;
        }

        var requiredContexts = new HashSet<string>(
            contextByName.Values.Where(entry => entry.Required == true).Select(entry => entry.Name),
            StringComparer.Ordinal);

        return new PromptAssembly
        {
            Sections = completeSection is null ? transformed.Sections : [completeSection],
            Contexts = suppressed
                ? transformed.Contexts.Where(entry => requiredContexts.Contains(entry.Name)).ToList()
                : transformed.Contexts,
            Tools = transformed.Tools,
            Variables = transformed.Variables,
        };
    }

    /// <summary>把一条注册的运行时上下文求值成装配条目。</summary>
    /// <param name="entry">注册的上下文。</param>
    /// <param name="context">本次装配的调用方上下文。</param>
    /// <returns>已求值、尚未插值的条目。</returns>
    private static AssembledContext ResolveContext(PromptContext entry, AssembleContext context) => new()
    {
        Name = entry.Name,
        Text = entry.Text.Resolve(context),
        Interpolate = entry.Interpolate,
    };

    /// <summary>分区排序：先按位置升序，位置相同再按名字的 code-unit 序。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>比较结果。</returns>
    /// <remarks>
    /// <b>同序按名字排，不是"按注册顺序"。</b> 注册顺序取决于插件装载顺序，那是一个
    /// 部署细节；名字是契约的一部分，所以用它做第二排序键能保证同一份注册在任何机器上同序。
    /// </remarks>
    private static int CompareSections(PromptSection left, PromptSection right)
    {
        var byOrder = left.Order.CompareTo(right.Order);
        return byOrder != 0 ? byOrder : string.CompareOrdinal(left.Name, right.Name);
    }
}
