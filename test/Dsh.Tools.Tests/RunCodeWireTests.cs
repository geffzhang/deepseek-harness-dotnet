namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Scope;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 <c>ptc.spec.ts</c> 的 <c>describe('mode-aware wire contribution')</c> 那 25 条里
/// **g 这一片打得动**的 24 条，加 <c>per-program execution controls</c> 的 2320（§210）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是 24 而不是 25。</b> 两条有各自的归属：<c>never exposes run_code to programs</c>
/// 断言的是**绑定表**长什么样（程序手里有没有那个句柄），没有桥就没有观察面；
/// <c>treats expert assembly output as authoritative</c> 走的是
/// <c>system-prompt/assemble</c> 瀑布的权威性，与工具侧一行代码都不相干。两条都在 §210
/// 记的"h／i"名下。
/// </para>
/// <para>
/// <b>夹具就是上游 <c>setup()</c> 的四件。</b> 上游装 <c>systemPrompt</c> ＋
/// <c>ToolRuntime</c> ＋ 一个可编程的 <c>FakeRuntime</c>；本仓同样，只是
/// <c>workingDirectory</c> 那一件按 `C315` 是**真实缺口**（本片没有消费者）。
/// 于是本片所有判据都**不装**那个服务，一条也不会因此变绿或变红。
/// </para>
/// <para>
/// <b>本片只读 schema 与分区。</b> 一条判据都不跑程序（那要桥，B3.9h）；唯一碰
/// <c>execute</c> 的是 2320 的尾巴，它断言的是"运行前就把这次调用挡下去"——`isError`
/// 且 `lastRequest` 没被设置。
/// </para>
/// </remarks>
public sealed class RunCodeWireTests
{
    private const string RunCode = "run_code";

    // ── 配置（上游 176） ─────────────────────────────────────────────────────

    [Fact]
    public async Task RejectsAnUnsupportedPresentationModeInConfiguration()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());

        var error = await Assert.ThrowsAnyAsync<Exception>(async () => await ctx
            .Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = "both" })
            .AwaitAsync());

        Assert.Contains("tools mode must be one of", error.Message, StringComparison.Ordinal);
    }

    // ── 提示词贡献的两支（上游 180/183、210、218、230） ─────────────────────────

    [Theory]
    [InlineData("typescript")]
    [InlineData("python")]
    public async Task PreservesLiteralBracesInTheSdkText(string language)
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc, language: language);
        setup.Prompt.Variable("model", _ => "actual-model");
        const string description = "Expand {{item}} with {{model}} or {{ model }}.";
        setup.Runtime_.At(setup.Context).Register(Tool(
            "template",
            description,
            parameters: new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["description"] = description,
                    ["enum"] = new[] { "{{item}}", "{{model}}" },
                    ["required"] = true,
                },
            }));

        var assembly = setup.Prompt.Assemble();
        var sdk = Section(assembly, "tools:sdk");
        Assert.NotNull(sdk);
        var prompt = PromptRender.RenderPrompt(assembly);

        Assert.Contains(description, prompt, StringComparison.Ordinal);
        Assert.Contains(sdk!.Text, prompt, StringComparison.Ordinal);
        // SDK 段是 `Interpolate = false`：字面花括号原样留下，变量不被替换。
        Assert.DoesNotContain("actual-model", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NativeModeContributesEverySchemaAndNoSdkSectionNeedingNoRuntime()
    {
        // 部署是 native 且**没有**运行时：这条判据同时钉"native 不要运行时"。
        var setup = await MountedAsync(ToolPresentationMode.Native, withRuntime: false);
        Echo(setup.Context, "echo");

        var assembly = setup.Prompt.Assemble();

        Assert.Equal(["echo"], ToolNames(assembly));
        Assert.Null(Section(assembly, "tools:sdk"));
        Assert.Null(Section(assembly, "tools:ptc-only"));
    }

    [Fact]
    public async Task PtcModeContributesExactlyRunCodePlusTheSdkSection()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        Echo(setup.Context, "echo");

        var assembly = setup.Prompt.Assemble();

        Assert.Equal([RunCode], ToolNames(assembly));
        var sdk = Section(assembly, "tools:sdk");
        Assert.NotNull(sdk);
        Assert.Contains("declare const tools: {", sdk!.Text, StringComparison.Ordinal);
        Assert.Contains("echo: {", sdk.Text, StringComparison.Ordinal);
        // 程序不能递归地调 run_code：SDK 里也不声明它。
        Assert.DoesNotContain("run_code:", sdk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PtcModeStatesTheRunCodeOnlyRuleBeforeThePerToolGuidance()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        Echo(setup.Context, "echo");
        // 站位的"某个工具的引导段"：它点出工具名，却一个字不提**怎么够到它**。
        _ = setup.Prompt.Section(
            new PromptSection
            {
                Name = "tool:echo",
                Order = setup.Prompt.GetSectionOrder("TOOL_READ"),
                Text = "Use the echo tool.",
            },
            setup.Context);

        var assembly = setup.Prompt.Assemble();
        var names = assembly.Sections.Select(section => section.Name).ToList();
        var rule = Section(assembly, "tools:ptc-only");

        Assert.NotNull(rule);
        Assert.Contains("`run_code` is the only tool you can call directly", rule!.Text, StringComparison.Ordinal);
        // 规则排在它所限定的那些引导**之前**，否则读的人读完了才知道它不合格。
        Assert.True(names.IndexOf("tools:ptc-only") < names.IndexOf("tool:echo"));
        Assert.True(names.IndexOf("tools:ptc-only") < names.IndexOf("tools:sdk"));
    }

    [Fact]
    public async Task ProjectsDeeplyNestedOutputSchemasIntoTheSdk()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        object? output = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" };
        for (var depth = 0; depth < 5_000; depth += 1)
        {
            output = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["oneOf"] = new object?[]
                {
                    output,
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "null" },
                },
            };
        }

        setup.Runtime_.At(setup.Context).Register(DefineContentTool(
            "deep_output",
            "Return a deeply nested output union.",
            output));

        var assembly = setup.Prompt.Assemble();
        var sdk = Section(assembly, "tools:sdk");

        Assert.NotNull(sdk);
        // 5,000 层：递归的投影会以栈溢出收场，而那看起来像"这个工具偶尔崩"。
        Assert.Contains("deep_output", sdk!.Text, StringComparison.Ordinal);
        Assert.Contains("string | null", sdk.Text, StringComparison.Ordinal);
    }

    // ── 作用域遮蔽与过滤（上游 292、309、336、359、397） ────────────────────────

    [Fact]
    public async Task LetsOneScopeShadowTheDefaultSdkSection()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        Echo(setup.Context, "echo");
        var (scope, key) = MintAgentScope(setup.Context, "scoped");
        _ = scope.Ctx.Get<PromptService>(PromptService.ServiceName)!.Section(
            new PromptSection
            {
                Name = "tools:sdk",
                Order = setup.Prompt.GetSectionOrder("TOOLS_SDK"),
                Text = "SCOPED SDK",
            },
            scope.Ctx);

        var scoped = setup.Prompt.Assemble(new AssembleContext { Scope = key });
        var global = setup.Prompt.Assemble();

        Assert.Equal("SCOPED SDK", Section(scoped, "tools:sdk")!.Text);
        Assert.Contains("declare const tools:", Section(global, "tools:sdk")!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsTheTransportOutsideScopedAllowListFiltering()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        Echo(setup.Context, "echo");
        Echo(setup.Context, "hidden");
        var (scope, key) = MintAgentScope(setup.Context, "scoped");
        var lift = ScopedRuntime(scope).Restrict(new ToolRestriction(Allow: ["echo"]));

        var assembly = setup.Prompt.Assemble(new AssembleContext { Scope = key });

        // 白名单削掉的是**全局能力**，不是呈现基础设施：一个 `allow: ['echo']` 的代理
        // 仍然看得见 run_code，否则它连"怎么用 echo"这条路的入口都没了。
        Assert.Equal([RunCode], ToolNames(assembly));
        var sdk = Section(assembly, "tools:sdk");
        Assert.Contains("echo: {", sdk!.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden:", sdk.Text, StringComparison.Ordinal);

        lift();
        var unrestricted = setup.Prompt.Assemble(new AssembleContext { Scope = key });
        Assert.Equal([RunCode], ToolNames(unrestricted));
    }

    [Fact]
    public async Task KeepsTheTransportOutsideScopedDenyListFiltering()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        Echo(setup.Context, "denied");
        Echo(setup.Context, "kept");
        var (scope, key) = MintAgentScope(setup.Context, "scoped");
        _ = ScopedRuntime(scope).Restrict(new ToolRestriction(Deny: ["denied"]));

        var assembly = setup.Prompt.Assemble(new AssembleContext { Scope = key });

        Assert.Equal([RunCode], ToolNames(assembly));
        var sdk = Section(assembly, "tools:sdk");
        Assert.DoesNotContain("denied:", sdk!.Text, StringComparison.Ordinal);
        Assert.Contains("kept: {", sdk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReservesTheNameAgainstScopedShadowsAndExplicitRestrictions()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        var (scope, key) = MintAgentScope(setup.Context, "scoped");
        var impostor = DefineContentTool(RunCode, "Scoped impostor.", null);

        // 作用域注册与全局注册**都**被拒：任何一个代理都可能自选 ptc，于是这个名字
        // 在部署默认下也不能被占。
        Assert.Contains(
            "reserved for the PTC mode presentation transport",
            Assert.Throws<InvalidOperationException>(() => ScopedRuntime(scope).Register(impostor)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "reserved for the PTC mode presentation transport",
            Assert.Throws<InvalidOperationException>(() => setup.Runtime_.At(setup.Context).Register(impostor)).Message,
            StringComparison.Ordinal);

        // 限制面也不许点它的名（它是保留名，不是可过滤的能力）。
        Assert.Contains(
            "cannot name reserved PTC mode presentation transport",
            Assert.Throws<InvalidOperationException>(
                () => ScopedRuntime(scope).Restrict(new ToolRestriction(Allow: [RunCode]))).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "cannot name reserved PTC mode presentation transport",
            Assert.Throws<InvalidOperationException>(
                () => ScopedRuntime(scope).Restrict(new ToolRestriction(Deny: [RunCode]))).Message,
            StringComparison.Ordinal);

        // 这一层再注册一个普通工具：它进 SDK，run_code 仍是**恰好一条**，且是那一份传输。
        ScopedRuntime(scope).Register(DefineContentTool("scoped_safe", "Safe scoped tool.", null));

        var assembly = setup.Prompt.Assemble(new AssembleContext { Scope = key });
        var transports = assembly.Tools.Where(tool => tool.Name == RunCode).ToList();
        Assert.Single(transports);
        Assert.Contains("Execute a TypeScript program", transports[0].Description, StringComparison.Ordinal);
        Assert.Contains("scoped_safe:", Section(assembly, "tools:sdk")!.Text, StringComparison.Ordinal);

        // 同一个作用域与全局视图读到的是**同一个实例**（保留名不进层，只有一份）。
        Assert.Same(setup.Runtime_.Get(RunCode), setup.Runtime_.Get(RunCode, key));
    }

    [Fact]
    public async Task KeepsRunCodeInTheToolOrderUniverseWithoutExposingItAsARestrictionTarget()
    {
        // `toolOrder` 里写着 run_code：装配**必须**接受它（它在 knownNames 里），
        // 而 `restrict()` 拒绝它（它不在 restrictableNames 里）。两件事同源。
        var setup = await MountedAsync(
            ToolPresentationMode.Ptc,
            toolOrder: [RunCode, PromptOrders.ToolOrderRest]);
        Echo(setup.Context, "echo");
        var (_, key) = MintAgentScope(setup.Context, "scoped");

        var assembly = setup.Prompt.Assemble(new AssembleContext { Scope = key });

        Assert.Equal([RunCode], ToolNames(assembly));
    }

    // ── 确定性（上游 434） ───────────────────────────────────────────────────

    [Fact]
    public async Task RendersByteIdenticalSdkTextAcrossConsecutiveAssemblies()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        Echo(setup.Context, "echo");

        var first = Section(setup.Prompt.Assemble(), "tools:sdk")!.Text;
        var second = Section(setup.Prompt.Assemble(), "tools:sdk")!.Text;

        // 提示词跟着缓存走：同一组工具产出两种字节序会让前缀缓存整个失效。
        Assert.Equal(first, second, StringComparer.Ordinal);
    }

    // ── 两处响亮失败（上游 443、448） ───────────────────────────────────────────

    [Fact]
    public async Task RejectsEveryAssemblyWhenANonNativeModeHasNoRuntime()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc, withRuntime: false);

        var error = Assert.Throws<InvalidOperationException>(() => setup.Prompt.Assemble());

        Assert.Contains("requires a PTC runtime", error.Message, StringComparison.Ordinal);
        // 文案要指名两种修法之一：装一个 provider，或者把模式改回 native。
        Assert.Contains("set tools mode to \"native\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsEveryAssemblyWhenTheLanguageHasNoRegisteredRenderer()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc, language: "ruby");

        var error = Assert.Throws<InvalidOperationException>(() => setup.Prompt.Assemble());

        Assert.Contains(
            "no SDK renderer registered for runtime language \"ruby\"",
            error.Message,
            StringComparison.Ordinal);
        Assert.Contains("known: \"typescript\", \"python\"", error.Message, StringComparison.Ordinal);
    }

    // ── SDK 正文按语言分岔（上游 453、465） ────────────────────────────────────

    [Fact]
    public async Task AssemblesUnderAPythonRuntimeByPickingThePythonRenderer()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc, language: "python");
        Echo(setup.Context, "echo");

        var assembly = setup.Prompt.Assemble();
        var sdk = Section(assembly, "tools:sdk");

        Assert.NotNull(sdk);
        Assert.Contains("class Tools(Protocol):", sdk!.Text, StringComparison.Ordinal);
        Assert.Contains("async def echo(self, args:", sdk.Text, StringComparison.Ordinal);
        Assert.Contains("and `description`, a short summary of what the program does", sdk.Text, StringComparison.Ordinal);
        Assert.Equal([RunCode], ToolNames(assembly));
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("python")]
    public async Task ListsCodeBeforeDescriptionForEveryRuntime(string language)
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc, language: language);

        var parameters = setup.Runtime_.Get(RunCode)!.EmitSchema!().Parameters;
        var properties = Properties(parameters);

        // `code` 在 `description` 之前，且两者都必填。顺序是契约：模型按声明序组织调用。
        // 这个 fake 没有预算也没有沙箱能力 ⇒ 三个控制参数**都不该出现**（2320 的另一半）。
        Assert.Equal(["code", "description"], properties.Keys);
        Assert.Equal(["code", "description"], Required(parameters));
        Assert.DoesNotContain(
            "Provide `description` before `code`",
            Property(parameters, "description")["description"] as string ?? string.Empty,
            StringComparison.Ordinal);

        var assembly = setup.Prompt.Assemble();
        var emitted = assembly.Tools.Single(tool => tool.Name == RunCode);
        // 装配读到的与定义读到的是**同一份**（同一个投影函数，两次求值结果相等）。
        Assert.Equal(parameters, emitted.Parameters);
        Assert.Contains("arguments: `code`", emitted.Description, StringComparison.Ordinal);
    }

    // ── 定义面：三段 flavor（上游 490、505、521、534、551） ─────────────────────

    [Fact]
    public async Task EmitsATypescriptFlavoredSchemaUnderATypescriptRuntime()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc, language: "typescript");

        var schema = setup.Prompt.Assemble().Tools.Single(tool => tool.Name == RunCode);

        Assert.Contains("Execute a TypeScript program", schema.Description, StringComparison.Ordinal);
        Assert.Contains("`code`, the BODY of an async function", schema.Description, StringComparison.Ordinal);
        // 两个必填参数都在**描述正文**里点名：只写"传程序"会让模型发出 `{code}` 而撞 INVALID_ARGS。
        Assert.Contains("`description`", schema.Description, StringComparison.Ordinal);
        Assert.Equal(
            "The program: the body of an async TypeScript function.",
            Property(schema.Parameters, "code")["description"]);
    }

    [Fact]
    public async Task KeepsReplInstructionsWhileOrderingCodeBeforeDescription()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc);
        setup.PtcRuntime.ProgramFormatValue = PtcRuntime.ReplProgramFormat;

        var assembly = setup.Prompt.Assemble();
        var schema = assembly.Tools.Single(tool => tool.Name == RunCode);

        Assert.Equal(["code", "description"], Required(schema.Parameters));
        Assert.DoesNotContain("BODY of an async function", schema.Description, StringComparison.Ordinal);
        Assert.Contains("`code`, the program to execute", schema.Description, StringComparison.Ordinal);
        // SDK 那侧同样是"完整程序"那一份：两侧不能各说各的语言形态。
        Assert.DoesNotContain(
            "the body of an async TypeScript function",
            Section(assembly, "tools:sdk")!.Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmitsAPythonFlavoredSchemaUnderAPythonRuntime()
    {
        var setup = await MountedAsync(ToolPresentationMode.Ptc, language: "python");

        var schema = setup.Prompt.Assemble().Tools.Single(tool => tool.Name == RunCode);

        Assert.Contains("Execute a Python program", schema.Description, StringComparison.Ordinal);
        Assert.Contains("`code`", schema.Description, StringComparison.Ordinal);
        Assert.Contains("`description`", schema.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("TypeScript", schema.Description, StringComparison.Ordinal);
        Assert.Equal(
            "The Python program to execute, following this tool's execution instructions.",
            Property(schema.Parameters, "code")["description"]);
    }

    [Fact]
    public async Task ResolvesTheFlavorLazilyAndFailsLoudOnAnUnknownLanguage()
    {
        // flavor 的守卫读运行时（peek），**不是** requirePtcRuntime：装配那条路会在投影之前
        // 就被渲染器表拒掉，而这条判据要的是"读定义时"那条路能**独立**到达。
        var setup = await MountedAsync(ToolPresentationMode.Ptc, language: "ruby");
        var definition = setup.Runtime_.Get(RunCode);

        var error = Assert.Throws<InvalidOperationException>(() => definition!.EmitSchema!());

        Assert.Contains(
            "no run_code schema flavor registered for runtime language \"ruby\"",
            error.Message,
            StringComparison.Ordinal);
        Assert.Contains("known: \"typescript\", \"python\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DegradesTheFlavorToTypescriptWhenNoRuntimeIsMounted()
    {
        // 读定义而没挂运行时：目录生成器就是这条路。它不喂模型，于是降级而不是抛。
        var setup = await MountedAsync(ToolPresentationMode.Ptc, withRuntime: false);
        var definition = setup.Runtime_.Get(RunCode);

        var schema = definition!.EmitSchema!();

        Assert.Contains("Execute a TypeScript program", schema.Description, StringComparison.Ordinal);
        Assert.Equal(
            "The TypeScript program to execute, following this tool's execution instructions.",
            Property(schema.Parameters, "code")["description"]);
        // 降级带着"没有运行时"的痕迹：那句 cwd 说明只在挂了运行时出现。
        Assert.DoesNotContain("Each program starts in the Session's current directory", schema.Description, StringComparison.Ordinal);
    }

    // ── toolOrder 与 HMR（上游 565、571） ─────────────────────────────────────

    [Fact]
    public async Task RejectsTheAssemblyWhenToolOrderNamesANativeToolPtcNoLongerContributes()
    {
        var setup = await MountedAsync(
            ToolPresentationMode.Ptc,
            toolOrder: ["echo", PromptOrders.ToolOrderRest]);
        Echo(setup.Context, "echo");

        var error = Assert.Throws<InvalidOperationException>(() => setup.Prompt.Assemble());

        Assert.Contains("toolOrder lists unregistered tool \"echo\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemovesRunCodeAndTheSdkSectionWhenTheRegistryDisposes()
    {
        var ctx = new Context();
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        _ = new FakeRuntime(ctx, "typescript");
        var fiber = ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = "ptc" });
        await fiber.AwaitAsync();

        Assert.NotNull(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!.Get(RunCode));

        await fiber.DisposeAsync();

        var assembly = prompt.Assemble();
        Assert.DoesNotContain(RunCode, ToolNames(assembly));
        Assert.Null(Section(assembly, "tools:sdk"));
        Assert.Null(Section(assembly, "tools:ptc-only"));
    }

    // ── 执行控制参数的**广告**（上游 2320） ────────────────────────────────────

    [Fact]
    public async Task AdvertisesConfiguredTimeoutValuesAndOneExecutionScopeOnlyWhenSupported()
    {
        var setup = await MountedAsync(
            ToolPresentationMode.Ptc,
            capabilities: runtime =>
            {
                runtime.SandboxModeValue = SandboxMode.ReadOnly;
                runtime.ExecutionInstructionsValue = "Programs start with an empty environment.";
                runtime.TimeoutValue = new PtcRuntimeTimeout(120_000, 600_000);
            });

        var schema = setup.Runtime_.Schemas().Single(tool => tool.Name == RunCode);
        var parameters = JsonOf(schema.Parameters);

        Assert.Contains("Default 120000; capped at 600000", parameters, StringComparison.Ordinal);
        Assert.Contains("sandbox_permissions", parameters, StringComparison.Ordinal);
        Assert.Contains("Nested tools retain their own policies", schema.Description, StringComparison.Ordinal);
        Assert.Contains("Programs start with an empty environment.", schema.Description, StringComparison.Ordinal);
        Assert.Contains(
            "Each program starts in the Session's current directory. Running programs keep their initial directory.",
            schema.Description,
            StringComparison.Ordinal);

        // python 运行时（同一个 fake、三格能力都没给）：预算与升级字段**都不出现**，
        // 描述里也没有程序说明——但 cwd 那句仍在（它只看"有没有运行时"）。
        var python = await MountedAsync(ToolPresentationMode.Ptc, language: "python");
        var bare = python.Runtime_.Schemas().Single(tool => tool.Name == RunCode);
        var bareParameters = JsonOf(bare.Parameters);

        Assert.DoesNotContain("timeoutMs", bareParameters, StringComparison.Ordinal);
        Assert.DoesNotContain("sandbox_permissions", bareParameters, StringComparison.Ordinal);
        Assert.DoesNotContain("Programs start with an empty environment.", bare.Description, StringComparison.Ordinal);
        Assert.Contains(
            "Each program starts in the Session's current directory. Running programs keep their initial directory.",
            bare.Description,
            StringComparison.Ordinal);

        // 尾巴：这个运行时**没有**预算选项 ⇒ 一次带 `timeoutMs` 的调用在启动之前就被挡下。
        var rejected = await python.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("hidden-timeout"),
            RunCode,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "pass",
                ["description"] = "Try unsupported timeout",
                ["timeoutMs"] = 5,
            },
            new AbortController().Signal));

        Assert.True(rejected.Value is ToolExecutionResult.Failure);
        Assert.Null(python.PtcRuntime.LastRequest);
    }

    // ── 升级目标词表（上游 `the target enum is the closed set`，打在**参数表**上） ──────

    [Fact]
    public async Task AdvertisesExactlyTheTwoEscalationTargetsWithReadOnlyAsTheFloor()
    {
        // B3.9g 在这一格上从 `SandboxModes.All` 投影，于是公告了**三个**值——把只读也公告成了
        // 一个可以请求的升级目标。它当时没被抓住：这张表的判据住在上游的 `escalation.spec.ts`
        // 里，而 g 只搬了 `ptc.spec.ts`；`run_code` 的参数表本身一条判据都没数过 enum。
        var setup = await MountedAsync(
            ToolPresentationMode.Ptc,
            capabilities: runtime => runtime.SandboxModeValue = SandboxMode.ReadOnly);

        var schema = setup.Runtime_.Schemas().Single(tool => tool.Name == RunCode);
        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            schema.Parameters["properties"]);
        var controls = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            properties["sandbox_permissions"]);

        // 顺序也是契约：它就是表本身的形状（`ESCALATION_TARGETS`）。
        // 元素是 `object` 而不是 `string`：`schemas()` 交出去的是**脱钩后的快照**（`C302`），
        // 那一步把 `IReadOnlyList<string>` 归一成 `List<object>`。
        Assert.Equal(
            new object?[] { "workspace-write", "danger-full-access" },
            Assert.IsAssignableFrom<IReadOnlyList<object?>>(controls["enum"]));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private sealed record Setup(
        Context Context,
        PromptService Prompt,
        ToolRuntime Runtime_,
        FakeRuntime PtcRuntime);

    private static async Task<Setup> MountedAsync(
        ToolPresentationMode mode,
        bool withRuntime = true,
        string language = "typescript",
        IReadOnlyList<string>? toolOrder = null,
        Action<FakeRuntime>? capabilities = null)
    {
        var ctx = new Context();
        var prompt = new PromptService(ctx, new SystemPromptConfig { ToolOrder = toolOrder });
        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = mode == ToolPresentationMode.Ptc ? "ptc" : "native",
        }).AwaitAsync();

        FakeRuntime? runtime = null;
        if (withRuntime)
        {
            runtime = new FakeRuntime(ctx, language);
            capabilities?.Invoke(runtime);
        }

        return new Setup(ctx, prompt, ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!, runtime!);
    }

    private static ToolScope ScopedRuntime(Scope scope) =>
        scope.Ctx.Get<ToolRuntime>(ToolRuntime.ServiceName) is { } runtime
            ? runtime.At(scope.Ctx)
            : throw new InvalidOperationException("the tools service is not reachable from this scope");

    /// <summary>铸一个"键即代理"的作用域（上游 <c>mintAgentScope</c>）。</summary>
    /// <remarks>
    /// <b>键必须是同一个实例。</b> 作用域层按引用索引；只带同样 id 的第二个对象会让
    /// "读自己那一层"永远读不到。
    /// </remarks>
    private static (Scope Scope, AgentKey Key) MintAgentScope(Context ctx, string name)
    {
        var key = new AgentKey(name);
        return (Scope.Mint(ctx, key), key);
    }

    private static AssembledSection? Section(PromptAssembly assembly, string name) =>
        assembly.Sections.FirstOrDefault(section => section.Name == name);

    private static string[] ToolNames(PromptAssembly assembly) =>
        [.. assembly.Tools.Select(tool => tool.Name).OrderBy(name => name, StringComparer.Ordinal)];

    private static IReadOnlyDictionary<string, object?> Properties(IReadOnlyDictionary<string, object?> parameters) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(parameters["properties"]);

    private static IReadOnlyDictionary<string, object?> Property(
        IReadOnlyDictionary<string, object?> parameters,
        string name) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Properties(parameters)[name]);

    private static string[] Required(IReadOnlyDictionary<string, object?> parameters) =>
        [.. Assert.IsAssignableFrom<IEnumerable<object?>>(parameters["required"]).Select(name => (string)name!)];

    private static string JsonOf(object? value) => System.Text.Json.JsonSerializer.Serialize(value);

    /// <summary>上游 <c>registerEcho</c>：带一个必填字符串参数的最小回显工具。</summary>
    /// <remarks>
    /// <b>参数不能是空表。</b> 上游那个 echo 声明了 <c>value: { type: 'string', required: true }</c>，
    /// 而 SDK 里"这个工具长什么样"正是从参数渲染出来的——空参数的工具在 TS 侧渲染成
    /// <c>Record&lt;string, JsonValue&gt;</c>，于是"某个名字出现在 SDK 里"这条判据就没有落点。
    /// </remarks>
    private static void Echo(Context ctx, string name) => ctx
        .Get<ToolRuntime>(ToolRuntime.ServiceName)!
        .At(ctx)
        .Register(Tool(
            name,
            $"Echo tool {name}.",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                },
            }));

    /// <summary>上游 <c>registerEcho</c>：一个回显字符串的最小工具。</summary>
    private static ToolDefinition Tool(
        string name,
        string description,
        IReadOnlyDictionary<string, object?>? parameters = null) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = description,
            Parameters = parameters ?? new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, _) => Task.FromResult<object?>($"{name}:echo"),
        });

    /// <summary>上游 <c>defineContentToolFixture</c>：只要注册得进、跑得通，不需要参数。</summary>
    private static ToolDefinition DefineContentTool(string name, string description, object? output) =>
        new(
            new ToolSchema(name, description, new Dictionary<string, object?>(StringComparer.Ordinal)),
            new ToolOutputDefinition(
                JsonSchemaGuard.AssertSupportedJsonSchema(
                    output ?? new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" }),
                (_, value) => [new TextBlock(value as string ?? "ok")]),
            (_, _) => Task.FromResult<object?>("ok"));

    /// <summary>上游 <c>FakeRuntime</c>：三格能力与一个记账的 <c>lastRequest</c>。</summary>
    private sealed class FakeRuntime(Context ctx, string language) : PtcRuntime(ctx)
    {
        public override string Language => language;

        public override string Isolation => "fake";

        public SandboxMode? SandboxModeValue { get; set; }

        public PtcRuntimeTimeout? TimeoutValue { get; set; }

        public string ExecutionInstructionsValue { get; set; } = string.Empty;

        public string ProgramFormatValue { get; set; } = FunctionBodyProgramFormat;

        public PtcRunRequest? LastRequest { get; private set; }

        public override Dsh.Session.SandboxMode? SandboxMode => SandboxModeValue;

        public override PtcRuntimeTimeout? Timeout => TimeoutValue;

        public override string ExecutionInstructions => ExecutionInstructionsValue;

        public override string ProgramFormat => ProgramFormatValue;

        public override PtcRunSpec Resolve(PtcRunRequest request) =>
            new(request, request.Cwd ?? "/workspace", 120_000);

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec)
        {
            LastRequest = spec.Request;
            return Task.FromResult(new PtcRunResult([]));
        }
    }

    private sealed record AgentKey(string Id);
}
