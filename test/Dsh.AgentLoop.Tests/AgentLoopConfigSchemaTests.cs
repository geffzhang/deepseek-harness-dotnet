namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cosmokit;
using Dsh.Schema;
using Dsh.Session;

/// <summary>
/// 声明式代理配置的 schema 面与解析入口（上游 <c>agent-loop/index.ts</c> 的 <c>static Config</c>，
/// 加上游 <c>agent-loop/tests/config-session-id.spec.ts</c> 第 2 条——它等的就是这层）。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据全部在构造之前立住。</b> 上游这份 schema 是 <c>zod</c>（schemastery）声明：
/// 加载时先过它、再进构造函数，所以"哪些配置根本到不了构造函数"由它一家说了算。
/// 本仓装载器在 B4 才落，<see cref="AgentLoopConfigSchema.Parse"/> 先由这里的判据直接驱动；
/// "加载层还没调用它"仍记在 <c>C264</c> 的 <c>gap</c> 里。
/// ⚠️ **§369 时效标注**：上面是 B3.4h 时点的快照，按 §337 保留作历史。
/// 这 16 条是**单元判据**（直接驱动 <c>Parse</c>），按 §198 不等于入口判据；
/// <c>AgentLoop.Plugin</c> 接进装载路径后，真入口判据另落
/// <c>AgentLoopConfigLoadTests</c>。本文件判据逐字未改。
/// </para>
/// <para>
/// <b>三条自有判据各防一件上游判不到的事：</b>2^53−1 在 schema 层被接受而
/// <see cref="int"/> 装不下（C263 的另一半，C265 的守卫点）；空串 resume 的
/// **schema 接受**半边（准入判据只判了"等于没写"的后果）；同一颗缺省常量写在两处、
/// 删任一处都要有判据打红。
/// </para>
/// </remarks>
public sealed class AgentLoopConfigSchemaTests
{
    private static IDictionary<string, object?> Config(
        (string, object?)? maxParallel = null,
        (string, object?)? agents = null)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (maxParallel is { } parallel)
        {
            data[parallel.Item1] = parallel.Item2;
        }

        if (agents is { } list)
        {
            data[list.Item1] = list.Item2;
        }

        return data;
    }

    private static IDictionary<string, object?> Agent(
        string? id = "main",
        object? sessionId = null,
        object? resume = null,
        object? maxTokens = null)
    {
        var entry = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (id is not null)
        {
            entry["id"] = id;
        }

        if (sessionId is not null)
        {
            entry["sessionId"] = sessionId;
        }

        if (resume is not null)
        {
            entry["resumeSessionId"] = resume;
        }

        if (maxTokens is not null)
        {
            entry["maxTokens"] = maxTokens;
        }

        return entry;
    }

    [Fact]
    public void AMissingParallelCountFallsToTheSchemaDefaultThroughTheVolatileWrap()
    {
        var config = AgentLoopConfigSchema.Parse(Config());

        Assert.Equal(10, config.MaxParallelToolCalls);
    }

    [Fact]
    public void AnExplicitParallelCountIsAcceptedAndUnwrapped()
    {
        var data = Config(("maxParallelToolCalls", 4L));
        var result = AgentLoopConfigSchema.Node.Validate(data);

        // schema 层：volatile 字段包成 VolatileRef（这就是"易失覆盖"的表示）。
        var resolved = Assert.IsAssignableFrom<IDictionary<string, object?>>(result.Value);
        var wrapped = Assert.IsAssignableFrom<VolatileRef>(resolved["maxParallelToolCalls"]);
        Assert.Equal(4.0, Convert.ToDouble(wrapped.Get()));

        Assert.Equal(4, AgentLoopConfigSchema.Parse(data).MaxParallelToolCalls);
    }

    [Fact]
    public void AParallelCountBelowOneIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(Config(("maxParallelToolCalls", 0L))));

        Assert.Contains("expected number >= 1 but got 0", error.Message);
    }

    [Fact]
    public void AFractionalParallelCountIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(Config(("maxParallelToolCalls", 1.5))));

        Assert.Contains("expected number multiple of 1 but got 1.5", error.Message);
    }

    [Fact]
    public void AMissingAgentListFallsToAnEmptyOne()
    {
        var config = AgentLoopConfigSchema.Parse(Config());

        Assert.Empty(config.Agents);
    }

    [Fact]
    public void AnEmptySessionIdIsRejectedBeforeTheConstructorSeesIt()
    {
        // 上游 config-session-id.spec.ts 第 2 条的"构造之前"半条：
        // sessionId: '' 被 zod 的 min(1) 拒，构造函数根本到不了。
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(Config(agents: ("agents", new List<object?> { Agent(sessionId: "") }))));

        Assert.Contains("expected string length >= 1 but got 0", error.Message);
    }

    [Fact]
    public void AnEmptyResumeIdIsAcceptedByTheSchema()
    {
        // 不对称的另一半：resumeSessionId 故意没有 min(1)——空串"等于没写"由准入规则判，
        // schema 不替它把关。schema 层必须收，否则"没写"与"写了空串"两种写法在
        // 错误信息里就分不开了。
        var result = AgentLoopConfigSchema.Node.Validate(
            Config(agents: ("agents", new List<object?> { Agent(resume: "") })));

        Assert.Null(result.Issues);
        var resolved = Assert.IsAssignableFrom<IDictionary<string, object?>>(result.Value);
        var entry = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            Assert.Single(Assert.IsAssignableFrom<IList<object?>>(resolved["agents"])));
        Assert.Equal(string.Empty, entry["resumeSessionId"]);
    }

    [Fact]
    public void AMissingAgentIdIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(Config(agents: ("agents", new List<object?> { Agent(id: null) }))));

        Assert.Contains("missing required value", error.Message);
    }

    [Fact]
    public void AnEmptyReasoningEffortIsRejected()
    {
        // 与 sessionId 同一条 min(1)，但它是另一个键：变异必须能分别打掉。
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(
                Config(agents: ("agents", new List<object?> { new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "main", ["reasoningEffort"] = "" } }))));

        Assert.Contains("expected string length >= 1 but got 0", error.Message);
    }

    [Fact]
    public void TheSchemaLayerAcceptsTheLargestSafeIntegerForMaxTokens()
    {
        // 2^53-1 在 schema 层是合法的 maxTokens——上限写的就是 Number.MAX_SAFE_INTEGER。
        var result = AgentLoopConfigSchema.Node.Validate(
            Config(agents: ("agents", new List<object?> { Agent(maxTokens: 9007199254740991L) })));

        Assert.Null(result.Issues);
    }

    [Fact]
    public void MaxTokensBeyondInt32RangeIsRejectedAtTheParseEntry()
    {
        // C265：schema 收得下、int 装不下 ⇒ 解析入口显式拒，而不是静默截断。
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(
                Config(agents: ("agents", new List<object?> { Agent(maxTokens: 9007199254740991L) }))));

        Assert.Contains("maxTokens 9007199254740991 exceeds int32 range", error.Message);
    }

    [Fact]
    public void MaxTokensAboveItsCeilingIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(
                Config(agents: ("agents", new List<object?> { Agent(maxTokens: 9007199254740992.0) }))));

        Assert.Contains("expected number <= 9007199254740991 but got 9007199254740992", error.Message);
    }

    [Fact]
    public void AFractionalMaxTokensIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentLoopConfigSchema.Parse(
                Config(agents: ("agents", new List<object?> { Agent(maxTokens: 1.5) }))));

        Assert.Contains("expected number multiple of 1 but got 1.5", error.Message);
    }

    [Fact]
    public void AFullAgentEntryIsMappedFieldByField()
    {
        var config = AgentLoopConfigSchema.Parse(Config(agents: ("agents", new List<object?>
        {
            Agent(sessionId: "s-1", maxTokens: 512L),
        })));

        var agent = Assert.Single(config.Agents);
        Assert.Equal("main", agent.ConfigId);
        Assert.Equal(new SessionId("s-1"), agent.SessionId);
        Assert.Null(agent.ResumeSessionId);
        Assert.Equal(512, agent.Options.MaxTokens);
    }

    [Fact]
    public void TheSameDefaultConstantSurvivesEitherCopyBeingRemoved()
    {
        // 同一规则写两遍（schema 缺省 10 ＋ record 属性缺省 10）：两处必须能分别打红。
        // 这里判的是 record 层那份——schema 缺省那份由 AMissingParallelCount… 判。
        Assert.Equal(10, new AgentLoopConfig().MaxParallelToolCalls);
        Assert.Equal(10, AgentLoopConfig.DefaultMaxParallelToolCalls);
    }

    [Fact]
    public void ANonObjectPayloadIsRejected()
    {
        var result = AgentLoopConfigSchema.Node.Validate("not-an-object");

        Assert.NotNull(result.Issues);
        Assert.NotEmpty(result.Issues);
    }
}
