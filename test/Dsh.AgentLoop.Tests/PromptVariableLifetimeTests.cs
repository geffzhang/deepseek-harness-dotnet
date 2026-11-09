namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// `AgentLoop` 构造期注册的两条提示词变量（`provider`／`model`）归提示词服务，
/// 工厂卸载不撤它们；同一份世界重装会撞上重名。差异账 <c>C359</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第三十一次回头重判，差异账 <c>gap</c> 逐格复核的第三片。</b>
/// §313 之后按同一口径继续盘 31 条 <c>gap</c>。<b><c>C359</c> 的 <c>test</c>
/// 自己写着</b>「第二次会因变量重名而抛——<b>本片用不到，记为观察面</b>」，
/// 而 <c>decision</c> 开头写「<b>接受</b>（照抄上游的『不登记』）」
/// 却把 <c>status</c> 留成 <c>gap</c> —— 账本自相矛盾 + 明留观察面，
/// 按 §198 正是该回头重判的一族。
/// </para>
/// <para>
/// <b>⚠️ 它不是形状差。</b><c>what</c> 明写「本仓同形：SystemPrompt.Variable
/// 的缺省 caller 是服务自己的上下文，AgentLoop 只调用、不登记句柄」，
/// <c>decision</c> 还写「上游同样会，因为它的 effect 也还在」。
/// 欠的只是一条<b>入口判据</b>，不是一份生产结构 ⇒ 绿灯之后可以闭合。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305），五档实测形状</b>（临时 <c>_Probe314.cs</c>，
/// 跑完即删、未进 diff）：
/// ① 构造后、无主体：<c>provider=&lt;null&gt;,model=&lt;null&gt;</c>（两格已在册）；
/// ② 有真 <c>IAgent</c>：<c>provider=mock,model=probe-model</c>，
/// 渲染文本含 <c>P=mock M=probe-model</c>；
/// ③ <c>Loop.DisposeAsync()</c> 后：<c>registered=gone</c>（工厂真的卸了）
/// 但两格变量与值<b>逐字不变</b>；
/// ④ 同一 <c>Context</c> 再构造第二个 <c>AgentLoop</c> ⇒
/// <c>InvalidOperationException: prompt variable "provider" is already registered
/// (for a per-agent override, register through that agent's `agent.ctx` instead)</c>；
/// ⑤ 隔离提示词作用域那一档会先撞上「an agent factory is already registered」
/// —— 这是④留下的半构造状态，不是变量重名 ⇒ 正对照改用<b>全新世界</b>，
/// 不照抄夹具的 <c>Isolate</c> 写法。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>SystemPromptServiceTests.RejectsADuplicateVariableNameAndAnUnreferenceableName</c>
/// 直接调 <c>service.Variable("model", ...)</c> 两次，判的是<b>服务单元</b>的
/// 重名与不留痕迹，从不构造 <c>AgentLoop</c>；
/// ② <c>SystemPromptScopeTests</c> 判同一层／换作用域的重名，也停在单元层；
/// ③ <c>ConfiguredStartupTests.Reload</c> 的夹具用
/// <c>ctx.Isolate(PromptService.ServiceName)</c> <b>绕开</b>重名，注释明写
/// 「那是个真错误，只是它在这里是夹具造成的」—— <b>夹具参数存在 ≠ 观察点判过</b>；
/// ④ <c>AgentLoopFactoryTests.OwnsTheInboxProjectionUntilTheLoopUnloads</c>
/// 判的是卸载后投影消失，从不读提示词变量；
/// ⑤ <c>SystemPromptServiceTests</c> 的插值判据用固定 provider
/// （<c>service.Variable("model", _ =&gt; "m")</c>），从不判
/// 「按 <c>context.Agent</c> 读 <c>Options.Provider</c>／<c>Options.Model</c>」。
/// ⇒ 全仓没有「真入口注册 → 按主体解析 → 卸载后仍在 → 同世界重装撞名」这条链。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游两条 <c>ctx.systemPrompt.variable(...)</c> 没有 <c>yield</c> 进 effect，
/// 寿命跟服务 fiber；本仓 <c>SystemPrompt.Variable</c> 的缺省
/// <c>caller ?? _ctx</c> 是同一个后果。<c>PromptAssembly.Variables</c> 与
/// <c>PromptRender.RenderPrompt</c> 是公开观测面（与 §312／§313 同款）；
/// 「变量还活着」改钉「装配仍能按主体解析出逐字值」，
/// 「工厂真的卸了」用 <c>Agents.Get(id) is null</c> 作正对照。
/// 测试侧只挂一个立刻说完的假适配器，生产零改动、不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 补格（否定断言必配成功路径正对照）：</b>
/// T1 用「无主体 null」与「有主体逐字」两档对比（属性组合 ≠ 固定单点）；
/// T2 卸载<b>之前</b>先判变量在册、卸载<b>之后</b>补「工厂槽确实撤了」，
/// 免得「根本没卸」把「变量仍在」假绿；
/// T3 判「同世界重装会抛」时补「第一份变量没被覆盖」，
/// 再配「全新世界第一次构造不抛且变量可解析」。
/// </para>
/// </remarks>
public sealed class PromptVariableLifetimeTests
{
    private const string ProviderValue = "mock";
    private const string ModelValue = "probe-model";
    private const string Persona = "P={{provider}} M={{model}}";
    private const string RenderedVariables = "P=mock M=probe-model";

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>T1：构造期两条变量在册，按装配主体逐字解析出 provider／model。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task TheLoopRegistersProviderAndModelVariablesOnThePromptService()
    {
        var stack = await BuildAsync();

        // 无主体：两格已经在册，只是 provider 读不到主体 ⇒ null。
        var cold = stack.Prompt.Assemble();
        Assert.Equal(2, cold.Variables.Count);
        Assert.Null(cold.Variables["provider"]);
        Assert.Null(cold.Variables["model"]);

        var agent = await stack.Loop.CreateAsync(Sid("lifetime-one"), Options());

        // 有主体：两条 lambda 读的是 context.Agent 的 Options，不是固定值。
        var warm = stack.Prompt.Assemble(new AssembleContext { Agent = agent });
        Assert.Equal(ProviderValue, warm.Variables["provider"]);
        Assert.Equal(ModelValue, warm.Variables["model"]);
        Assert.Contains(
            RenderedVariables,
            PromptRender.RenderPrompt(warm),
            StringComparison.Ordinal);
    }

    /// <summary>T2：工厂真的卸载之后，两条变量仍归提示词服务，值与渲染逐字不变。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task UnloadingTheLoopDoesNotRetireThePromptServiceVariables()
    {
        var stack = await BuildAsync();
        var agent = await stack.Loop.CreateAsync(Sid("lifetime-two"), Options());

        // 正对照：卸载之前确实在册、确实能按主体解析。
        var before = stack.Prompt.Assemble(new AssembleContext { Agent = agent });
        Assert.Equal(ProviderValue, before.Variables["provider"]);
        Assert.Equal(ModelValue, before.Variables["model"]);

        await stack.Loop.DisposeAsync();

        // 「工厂真的卸了」—— 否则「变量还在」会被「根本没卸」假绿。
        Assert.Null(stack.Agents.Get(Sid("lifetime-two")));

        var after = stack.Prompt.Assemble(new AssembleContext { Agent = agent });
        Assert.Equal(2, after.Variables.Count);
        Assert.Equal(ProviderValue, after.Variables["provider"]);
        Assert.Equal(ModelValue, after.Variables["model"]);
        Assert.Contains(
            RenderedVariables,
            PromptRender.RenderPrompt(after),
            StringComparison.Ordinal);
    }

    /// <summary>T3：同一份世界重装撞上重名（账本明留的观察面），全新世界不撞。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task ReloadingTheSameWorldHitsTheDuplicateVariableButAFreshWorldDoesNot()
    {
        var same = await BuildAsync();
        var agent = await same.Loop.CreateAsync(Sid("lifetime-three"), Options());
        await same.Loop.DisposeAsync();

        var duplicate = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = new AgentLoop(
                same.Ctx,
                new AgentLoopConfig(),
                same.Sessions,
                same.Agents,
                same.Projections,
                same.Llm,
                same.Prompt);
        });
        Assert.Contains(
            "prompt variable \"provider\" is already registered",
            duplicate.Message,
            StringComparison.Ordinal);

        // 重名不留痕迹：第一份变量没有被第二份覆盖。
        var retained = same.Prompt.Assemble(new AssembleContext { Agent = agent });
        Assert.Equal(2, retained.Variables.Count);
        Assert.Equal(ProviderValue, retained.Variables["provider"]);
        Assert.Equal(ModelValue, retained.Variables["model"]);

        // 成功路径正对照（属性组合 ≠ 固定单点）：全新世界第一次构造不抛，
        // 两条变量照样在册、照样按主体解析。
        var fresh = await BuildAsync();
        var freshAgent = await fresh.Loop.CreateAsync(Sid("lifetime-four"), Options());
        var assembled = fresh.Prompt.Assemble(new AssembleContext { Agent = freshAgent });
        Assert.Equal(2, assembled.Variables.Count);
        Assert.Equal(ProviderValue, assembled.Variables["provider"]);
        Assert.Equal(ModelValue, assembled.Variables["model"]);
        Assert.Contains(
            RenderedVariables,
            PromptRender.RenderPrompt(assembled),
            StringComparison.Ordinal);
    }

    private static AgentOptions Options() => new()
    {
        Provider = ProviderValue,
        Model = ModelValue,
    };

    /// <summary>装一整套服务与一份工厂（每次都是全新世界）。</summary>
    /// <returns>装好的一套。</returns>
    private static async Task<Stack> BuildAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter([ProviderValue], new QuietAdapter());
        var prompt = new PromptService(ctx, new SystemPromptConfig { PersonaPrefix = Persona });
        var loop = new AgentLoop(ctx, new AgentLoopConfig(), sessions, agents, projections, llm, prompt);

        return new Stack(ctx, loop, sessions, projections, agents, llm, prompt);
    }

    /// <summary>立刻说完的假适配器：只为让 <c>CreateAsync</c> 找得到 provider。</summary>
    private sealed class QuietAdapter : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask;
        }
    }

    /// <summary>装好的一套。</summary>
    /// <param name="Ctx">根上下文。</param>
    /// <param name="Loop">代理循环。</param>
    /// <param name="Sessions">会话存储。</param>
    /// <param name="Projections">投影注册表。</param>
    /// <param name="Agents">代理注册表。</param>
    /// <param name="Llm">模型运行时。</param>
    /// <param name="Prompt">提示词服务。</param>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        SessionProjectionRegistry Projections,
        AgentRegistry Agents,
        LlmRuntime Llm,
        PromptService Prompt);
}
