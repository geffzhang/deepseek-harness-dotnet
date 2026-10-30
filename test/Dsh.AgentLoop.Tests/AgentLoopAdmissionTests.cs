namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Session;

/// <summary>
/// 配置准入（上游 <c>agent-loop/tests/config-session-id.spec.ts</c> 里能在构造函数之前立住的那几条，
/// 加上本仓补的四条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游那份 spec 是 541 行、16 个 <c>it</c> 声明 / 17 次执行</b>（<c>describe('config-driven session id')</c>
/// 15 个，其中 <c>it.each(['resolve','reject'])</c> 两行；<c>describe('startup reporting after factory teardown')</c> 1 个）。
/// 它整体是端到端的：<c>expect.poll(() =&gt; ctx.agents.get(id))</c>、<c>resumeSessionId</c> 恢复、
/// 重挂载重叠，全都要求真的造出一个 <c>ReactLoopAgent</c>。这里只收**在造任何东西之前**就决定结局的
/// 三条：启动器身份怎么盖（第 1 条）、互斥与重复怎么拒（第 3 条的否定半条、第 4 条）。
/// 第 2 条（<c>sessionId: ''</c> 被 <c>expected string length &gt;= 1</c> 拒掉）是 <c>static Config</c>
/// 上那条 zod <c>min(1)</c> 的判据，已随 schema 面落在
/// <see cref="AgentLoopConfigSchemaTests.AnEmptySessionIdIsRejectedBeforeTheConstructorSeesIt"/>。
/// 其余留给造得出代理的那一片。
/// </para>
/// <para>
/// <b>四条自有判据各防一件上游判不到的事。</b>
/// </para>
/// <list type="bullet">
/// <item><see cref="ACleanLauncherIdentityReplacesTheConfiguredResumeKeyToo"/>：
/// 上游第 1 条的两条条目都是"配置里只有一个键"，所以"只填一个、不清另一个"也能全绿。</item>
/// <item><see cref="AnEmptyResumeIdentityIsAbsentWhileAnEmptySessionIdentityIsNot"/>：
/// 上游两句不对称的判据（<c>!== undefined &amp;&amp; !== ''</c> vs 直接用）在它的数据里从没分叉过。</item>
/// <item><see cref="UnmatchedEntriesKeepTheirInstance"/>：上游比的是内容，不是实例。</item>
/// <item><see cref="RejectedOptionsAreTheOnlyPlaceWhereTheSafeIntegerArmCanDisappear"/>：
/// 见 <c>C263</c>——"安全整数"那半句在 <see cref="int"/> 上不可表达。</item>
/// </list>
/// </remarks>
public sealed class AgentLoopAdmissionTests
{
    [Fact]
    public void ACleanLauncherIdentityReplacesTheConfiguredResumeKeyToo()
    {
        // 配置里两个键都写了（这份配置本身会被下面那条互斥检查拒掉），
        // 但启动器点名之后**只能剩下一个**。
        var configured = new ConfiguredAgent
        {
            ConfigId = "fresh",
            SessionId = new SessionId("config-fresh"),
            ResumeSessionId = new SessionId("config-resume"),
        };
        var identities = new Dictionary<string, LauncherAgentIdentity>(StringComparer.Ordinal)
        {
            ["fresh"] = new(new SessionId("launcher-fresh"), Resume: false),
        };

        var applied = Assert.Single(AgentLoopAdmission.ApplyLauncherIdentities([configured], identities));

        Assert.Equal(new SessionId("launcher-fresh"), applied.SessionId);
        Assert.Null(applied.ResumeSessionId);
        AgentLoopAdmission.ValidateConfiguredAgents([applied]);
    }

    [Fact]
    public void AResumeLauncherIdentityReplacesTheConfiguredSessionKeyToo()
    {
        var configured = new ConfiguredAgent
        {
            ConfigId = "resumed",
            SessionId = new SessionId("config-resumed"),
        };
        var identities = new Dictionary<string, LauncherAgentIdentity>(StringComparer.Ordinal)
        {
            ["resumed"] = new(new SessionId("launcher-resumed"), Resume: true),
        };

        var applied = Assert.Single(AgentLoopAdmission.ApplyLauncherIdentities([configured], identities));

        Assert.Null(applied.SessionId);
        Assert.Equal(new SessionId("launcher-resumed"), applied.ResumeSessionId);

        // 反过来也要成立：这份配置能被准入，说明"两个键都在"没有留下来。
        AgentLoopAdmission.ValidateConfiguredAgents([applied]);
    }

    [Fact]
    public void UnmatchedEntriesKeepTheirInstance()
    {
        ConfiguredAgent[] configured =
        [
            new() { ConfigId = "named", SessionId = new SessionId("config-named") },
            new() { ConfigId = "unchanged", SessionId = new SessionId("config-unchanged") },
        ];
        var identities = new Dictionary<string, LauncherAgentIdentity>(StringComparer.Ordinal)
        {
            ["named"] = new(new SessionId("launcher-named"), Resume: false),
        };

        var applied = AgentLoopAdmission.ApplyLauncherIdentities(configured, identities);

        Assert.Equal(2, applied.Count);
        Assert.Equal(new SessionId("launcher-named"), applied[0].SessionId);
        // 没被点名的那个必须**原样**回来：内容相等不够，它连实例都不该换。
        Assert.Same(configured[1], applied[1]);
    }

    [Fact]
    public void WithoutLauncherIdentitiesTheListIsReturnedAsIs()
    {
        ConfiguredAgent[] configured = [new() { ConfigId = "main", SessionId = new SessionId("config-main") }];

        Assert.Same(configured, AgentLoopAdmission.ApplyLauncherIdentities(configured, identities: null));
    }

    [Fact]
    public void BothIdentityKeysOnOneEntryAreRejected()
    {
        ConfiguredAgent configured = new()
        {
            ConfigId = "main",
            SessionId = new SessionId("fresh"),
            ResumeSessionId = new SessionId("persisted"),
        };

        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopAdmission.ValidateConfiguredAgents([configured]));

        // 逐字照抄上游那条消息：它同时点了配置标签与两个键的名字。
        Assert.Equal("agent \"main\": sessionId and resumeSessionId are mutually exclusive", error.Message);
    }

    [Fact]
    public void DuplicateExactIdentitiesAreRejectedNamingBothConfigLabels()
    {
        ConfiguredAgent[] configured =
        [
            new() { ConfigId = "first", SessionId = new SessionId("shared") },
            new() { ConfigId = "second", SessionId = new SessionId("shared") },
        ];

        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopAdmission.ValidateConfiguredAgents(configured));

        // 先到的那个在前：报错文案的键序是"先有谁、后有谁"，换顺序会报出另一句。
        Assert.Equal(
            "agents \"first\" and \"second\" use duplicate exact session identity \"shared\"",
            error.Message);
    }

    [Fact]
    public void AnEmptyResumeIdentityIsAbsentWhileAnEmptySessionIdentityIsNot()
    {
        // 空串的 resumeSessionId 等于没写：它既不算互斥、也不算一个身份。
        ConfiguredAgent[] emptyResume =
        [
            new() { ConfigId = "a", SessionId = new SessionId("a-id"), ResumeSessionId = new SessionId(string.Empty) },
            new() { ConfigId = "b", SessionId = new SessionId("b-id"), ResumeSessionId = new SessionId(string.Empty) },
        ];
        AgentLoopAdmission.ValidateConfiguredAgents(emptyResume);

        // 空串的 sessionId 是**一个身份**：两条同样的空身份必须撞。
        ConfiguredAgent[] emptySession =
        [
            new() { ConfigId = "a", SessionId = new SessionId(string.Empty) },
            new() { ConfigId = "b", SessionId = new SessionId(string.Empty) },
        ];
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopAdmission.ValidateConfiguredAgents(emptySession));

        Assert.Equal("agents \"a\" and \"b\" use duplicate exact session identity \"\"", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RejectedOptionsAreTheOnlyPlaceWhereTheSafeIntegerArmCanDisappear(int maxTokens)
    {
        var options = new AgentOptions { MaxTokens = maxTokens };

        var error = Assert.Throws<ArgumentException>(
            () => AgentLoopAdmission.AssertAgentOptions(options));

        Assert.Equal("agent maxTokens must be a positive safe integer", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public void PositiveOutputCapsPass(int? maxTokens)
    {
        AgentLoopAdmission.AssertAgentOptions(new AgentOptions { MaxTokens = maxTokens });
    }

    [Fact]
    public void ParallelDefaultMatchesTheSharedConstant()
    {
        Assert.Equal(10, AgentLoopConfig.DefaultMaxParallelToolCalls);
        Assert.Equal(10, new AgentLoopConfig().MaxParallelToolCalls);
        Assert.Empty(new AgentLoopConfig().Agents);
    }
}
