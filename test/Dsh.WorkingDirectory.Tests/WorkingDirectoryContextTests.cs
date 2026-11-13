namespace Dsh.WorkingDirectory.Tests;

using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// <c>working-directory:current</c> 运行时上下文的六格观察点
/// （上游 <c>working-directory/src/index.ts:90-96</c> 与 <c>:172-174</c>，
/// 判据对应 <c>tests/working-directory.spec.ts:139-149</c>／<c>:180-208</c> 的等价后果）。
/// </summary>
/// <remarks>
/// <para>
/// <b>期望值全部硬编码，不引用生产常量。</b> 上游句子逐字抄：
/// <c>`Current working directory: ${JSON.stringify(this.get(session))}.`</c>。
/// 引用 <c>WorkingDirectoryService.ContextName</c> 之类的常量会把"常量拼错了"
/// 从红单变成绿单（§403 沉淀⑤）。
/// </para>
/// <para>
/// <b>⚠️ 上游 <c>:180</c> 那两条 <c>it.each(['remove','replace'])</c> 在本仓构造不出来</b>：
/// 本仓 <c>SystemPrompt.Assemble</c> 的 <c>required</c> 语义是"关掉可选运行时上下文时
/// 仍保留这一条"，没有"瀑布变换删掉之后重新加回来"那道闸（<c>C242</c> 同族形状差）。
/// 按 §198「改钉等价后果、不新增差异号」，本片把 <c>required</c> 钉在
/// <c>IncludeRuntimeContext = false</c> 的两档逐位对比上，而不照抄上游的消息序列。
/// </para>
/// </remarks>
public sealed class WorkingDirectoryContextTests
{
    [Fact]
    public async Task RendersTheCurrentDirectoryIntoTheContextSnapshotButNotTheSystemPrompt()
    {
        var stack = await PromptHarness.MountAsync("/deployment/fallback");
        var session = stack.Create("sess-context", "/origin/project");

        // 一条非空分区当正对照：否则 RenderPrompt 恒为空串，"不含 cwd" 是平凡绿。
        _ = stack.Prompt.Section(new PromptSection
        {
            Name = "probe:base",
            Order = 1,
            Text = "BASE-PROMPT",
        });

        var assembly = stack.Assembly(session);

        // 上游 :146 的逐字句子；:147 判它不进系统提示词正文。
        Assert.Contains("Current working directory: \"/origin/project\".", stack.Snapshot(session));
        Assert.Contains("BASE-PROMPT", stack.PromptText(session));
        Assert.DoesNotContain("/origin/project", stack.PromptText(session));

        // 贡献形状：恰好一条、名字逐字、不插值。
        Assert.Single(assembly.Contexts);
        Assert.Equal("working-directory:current", assembly.Contexts[0].Name);
        Assert.Equal((bool?)false, assembly.Contexts[0].Interpolate);

        // 上游 :148：`assemble()` 没有装配主体时整份快照为空串，
        // 而不是"这条上下文不存在"或含部署默认目录。
        Assert.Equal(string.Empty, stack.Snapshot(null));
        Assert.Equal("/origin/project", stack.Service.Get(session));
    }

    [Fact]
    public async Task TheContextFollowsTheCommittedDirectoryInsteadOfTheImmutableHeader()
    {
        var stack = await PromptHarness.MountAsync("/deployment/fallback");
        var session = stack.Create("sess-moved", "/origin/project");

        // 变更前是会话头那一档（成功路径正对照）。
        Assert.Contains("Current working directory: \"/origin/project\".", stack.Snapshot(session));

        _ = session.Append(new WorkingDirectoryChangeEvent("/origin/project/child"));

        // 正文读的是 Get(session)（投影状态），不是 header.cwd；头仍是原始项目目录。
        Assert.Contains("Current working directory: \"/origin/project/child\".", stack.Snapshot(session));
        Assert.DoesNotContain("Current working directory: \"/origin/project\".", stack.Snapshot(session));
        Assert.Equal("/origin/project/child", stack.Service.Get(session));
        Assert.Equal("/origin/project", session.Header.Cwd);
    }

    [Fact]
    public async Task ARequiredContextSurvivesRuntimeContextSuppressionWhileOptionalOnesDoNot()
    {
        // 本片自己注册一条非 required 的上下文作对照，专门用来证明
        // "required" 那一格真的在 SystemPrompt.Assemble 里被消费了。
        var normal = await PromptHarness.MountAsync("/deployment/fallback", includeRuntimeContext: true);
        var normalSession = normal.Create("sess-normal", "/origin/project");
        _ = normal.Prompt.Context(new PromptContext
        {
            Name = "probe:optional",
            Order = normal.Prompt.GetContextOrder("WEB_SURFACE"),
            Text = "OPTIONAL-PROBE",
        });
        Assert.Contains("Current working directory: \"/origin/project\".", normal.Snapshot(normalSession));
        Assert.Contains("OPTIONAL-PROBE", normal.Snapshot(normalSession));

        var suppressed = await PromptHarness.MountAsync("/deployment/fallback", includeRuntimeContext: false);
        var suppressedSession = suppressed.Create("sess-suppressed", "/origin/project");
        _ = suppressed.Prompt.Context(new PromptContext
        {
            Name = "probe:optional",
            Order = suppressed.Prompt.GetContextOrder("WEB_SURFACE"),
            Text = "OPTIONAL-PROBE",
        });
        Assert.Contains("Current working directory: \"/origin/project\".", suppressed.Snapshot(suppressedSession));
        Assert.DoesNotContain("OPTIONAL-PROBE", suppressed.Snapshot(suppressedSession));
    }

    [Fact]
    public async Task VariableLookingDirectoryNamesStayLiteralInTheSnapshot()
    {
        var stack = await PromptHarness.MountAsync("/deployment/fallback");
        var directory = "/origin/{{project}}-{{unknown}}-{{malformed-name}}";
        var session = stack.Create("sess-variables", directory);

        // 如果 interpolate 被放开，{{project}} 会被换成下面这句、{{unknown}} 则直接抛。
        _ = stack.Prompt.Variable("project", _ => "wrong-directory");

        var snapshot = stack.Snapshot(session);
        Assert.Contains("Current working directory: \"/origin/{{project}}-{{unknown}}-{{malformed-name}}\".", snapshot);
        Assert.DoesNotContain("wrong-directory", snapshot);
        Assert.Equal(directory, stack.Service.Get(session));
    }

    [Fact]
    public async Task QuotesAndBackslashesInTheDirectoryUseTheJsonStringifyShape()
    {
        var stack = await PromptHarness.MountAsync("/deployment/fallback");
        var session = stack.Create("sess-escapes", "/origin/\"quoted\"\\dir");

        // §199 / C295：JSON.stringify 的短转义与 ES2019 well-formed 规则不是任一 .NET 编码器。
        // 这里从真装配入口钉住本片复用的是仓内手写线格式渲染器。
        Assert.Contains(
            "Current working directory: \"/origin/\\\"quoted\\\"\\\\dir\".",
            stack.Snapshot(session));
        Assert.DoesNotContain("Current working directory: /origin", stack.Snapshot(session));
    }

    [Fact]
    public async Task DisposingThePluginRemovesTheContextContribution()
    {
        var stack = await PromptHarness.MountAsync("/deployment/fallback");
        var session = stack.Create("sess-hmr-context", "/origin/project");

        // 在场档：caller 跟着插件 fiber 走之前，贡献是可见的。
        Assert.Contains("Current working directory: \"/origin/project\".", stack.Snapshot(session));

        await stack.Fiber.DisposeAsync();

        // 卸载档：服务和投影键都撤掉之后，这条上下文也不能再出现在模型快照里。
        Assert.Equal(string.Empty, stack.Snapshot(session));
        Assert.Empty(stack.Assembly(session).Contexts);
    }
}
