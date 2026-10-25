namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>请求头的规范化与相等：空值归一、逐字段、保序。</summary>
/// <remarks>
/// <para>
/// 上游 <c>request-header.spec.ts</c> 的两节逐条对齐（<c>foldRequestHeader</c> 那节归 B3.1b，
/// 因为它要遍历整张事件联合）。有一处刻意保留的差异：上游用
/// <c>JSON.stringify</c> 比工具 schema，**连键顺序都比**；本仓的
/// <c>parameters</c> 是字典、没有插入顺序，只能按内容比（`C108`）。
/// </para>
/// </remarks>
public sealed class SessionRequestHeaderTests
{
    private static LlmCallConfig Config(string provider = "mock", string model = "m", int? maxTokens = null) =>
        new() { Provider = provider, Model = model, MaxTokens = maxTokens };

    private static ToolSchema Tool(string name, string description = "d") =>
        new(name, description, new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "object" });

    /// <summary>空工具列表与"两项皆假"的默认值对象在规范化后都变成缺席。</summary>
    /// <remarks>
    /// 顺带钉住 <c>config</c> 是**引用透传**（上游 <c>config: header.config</c>）：
    /// 规范化不复制配置。写成 <c>Assert.Same(canonical.Config, canonical.Config)</c> 是恒真的，
    /// 那种断言读起来像在检查什么，实际什么也没检查。
    /// </remarks>
    [Fact]
    public void CanonicalHeaderDropsEmptyOptionalFields()
    {
        var config = Config();
        var canonical = SessionRequestHeader.CanonicalHeader(new EpochHeader
        {
            Config = config,
            AdapterDefaults = new LlmCallConfigAdapterDefaults(),
            Tools = [],
        });

        Assert.Null(canonical.AdapterDefaults);
        Assert.Null(canonical.Tools);
        Assert.Same(config, canonical.Config);
    }

    [Fact]
    public void CanonicalHeaderKeepsPopulatedFields()
    {
        var tools = new[] { Tool("a") };
        var canonical = SessionRequestHeader.CanonicalHeader(new EpochHeader
        {
            Config = Config(maxTokens: 256_000),
            AdapterDefaults = new LlmCallConfigAdapterDefaults { MaxTokens = true },
            Tools = tools,
        });

        Assert.NotNull(canonical.AdapterDefaults);
        Assert.True(canonical.AdapterDefaults!.MaxTokens);
        Assert.False(canonical.AdapterDefaults.ReasoningEffort);
        Assert.Same(tools, canonical.Tools);
        Assert.Equal(256_000, canonical.Config.MaxTokens);
    }

    /// <summary>只有一项为真也要保留整个对象（上游保留的是原对象，不是"只留真的那项"）。</summary>
    [Fact]
    public void CanonicalHeaderKeepsAOneSidedAdapterDefault()
    {
        var canonical = SessionRequestHeader.CanonicalHeader(new EpochHeader
        {
            Config = Config(),
            AdapterDefaults = new LlmCallConfigAdapterDefaults { ReasoningEffort = true },
        });

        Assert.NotNull(canonical.AdapterDefaults);
        Assert.True(canonical.AdapterDefaults!.ReasoningEffort);
    }

    [Fact]
    public void HeaderEqualsComparesEveryCanonicalField()
    {
        var config = Config();
        var baseline = SessionRequestHeader.CanonicalHeader(new EpochHeader
        {
            Config = config,
            Tools = [Tool("a")],
        });

        Assert.True(SessionRequestHeader.HeaderEquals(baseline, baseline with { }));
        Assert.False(SessionRequestHeader.HeaderEquals(
            baseline,
            baseline with { Config = Config(model: "other") }));
        Assert.False(SessionRequestHeader.HeaderEquals(
            baseline,
            baseline with { Config = config with { ReasoningEffort = new ReasoningEffortId("high") } }));
        Assert.False(SessionRequestHeader.HeaderEquals(baseline, baseline with { Tools = [] }));
        Assert.False(SessionRequestHeader.HeaderEquals(baseline, baseline with { Tools = [Tool("a", "changed")] }));
    }

    /// <summary>
    /// 配置相同但一边物化了 <c>maxTokens</c>、另一边没有：这是**两次不同的请求**，
    /// 即使最终发给模型的数字一样——因为"这个数字是配置写的还是适配器补的"会进日志，
    /// 而日志要能解释"为什么这次请求换了头"。
    /// </summary>
    [Fact]
    public void HeaderEqualsTreatsMaterializedDefaultsAsADifference()
    {
        var config = Config(maxTokens: 256_000);

        Assert.False(SessionRequestHeader.HeaderEquals(
            new EpochHeader { Config = config },
            new EpochHeader
            {
                Config = config,
                AdapterDefaults = new LlmCallConfigAdapterDefaults { MaxTokens = true },
            }));
    }

    /// <summary>工具顺序是契约：同名换位在协议上是另一个请求。</summary>
    [Fact]
    public void HeaderEqualsPreservesToolOrder()
    {
        var a = new EpochHeader { Config = Config(), Tools = [Tool("a"), Tool("b")] };
        var b = new EpochHeader { Config = Config(), Tools = [Tool("b"), Tool("a")] };

        Assert.False(SessionRequestHeader.HeaderEquals(a, b));
    }

    /// <summary>缺席与空列表在规范化之后是同一件事。</summary>
    [Fact]
    public void HeaderEqualsTreatsAbsentAndEmptyToolListsAsEquivalent()
    {
        var config = Config();

        Assert.True(SessionRequestHeader.HeaderEquals(
            new EpochHeader { Config = config },
            new EpochHeader { Config = config, Tools = [] }));
        Assert.True(SessionRequestHeader.HeaderEquals(
            new EpochHeader { Config = config, Tools = [] },
            new EpochHeader { Config = config }));
    }

    /// <summary>
    /// 一个"两项皆假"的默认值对象与"没有默认值对象"等价：JS 那个字段的类型是
    /// <c>true | undefined</c>，压成 <c>bool?</c> 之后两者都变成 <see langword="null"/>。
    /// 若不这样压，就会出现一个上游表达不出来的"不相等"。
    /// </summary>
    [Fact]
    public void HeaderEqualsCollapsesAnAllFalseDefaultObjectIntoAbsence()
    {
        var config = Config();

        Assert.True(SessionRequestHeader.HeaderEquals(
            new EpochHeader { Config = config },
            new EpochHeader
            {
                Config = config,
                AdapterDefaults = new LlmCallConfigAdapterDefaults(),
            }));
    }

    /// <summary>参数内容不同的同名工具不是同一个工具。</summary>
    [Fact]
    public void HeaderEqualsComparesToolParameters()
    {
        var left = new EpochHeader
        {
            Config = Config(),
            Tools =
            [
                new ToolSchema(
                    "a",
                    "d",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "object" }),
            ],
        };
        var right = new EpochHeader
        {
            Config = Config(),
            Tools =
            [
                new ToolSchema(
                    "a",
                    "d",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" }),
            ],
        };

        Assert.False(SessionRequestHeader.HeaderEquals(left, right));
    }

    /// <summary>
    /// 字典的插入顺序不同但内容相同：本仓判等（上游的 <c>JSON.stringify</c> 会判不等）。
    /// 这条测试就是 `C108` 的落点——它记录的是**放宽**，不是"应该这样"。
    /// </summary>
    [Fact]
    public void HeaderEqualsIgnoresParameterKeyOrder()
    {
        var left = new EpochHeader
        {
            Config = Config(),
            Tools =
            [
                new ToolSchema(
                    "a",
                    "d",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "object",
                        ["required"] = new List<object?> { "x" },
                    }),
            ],
        };
        var right = new EpochHeader
        {
            Config = Config(),
            Tools =
            [
                new ToolSchema(
                    "a",
                    "d",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["required"] = new List<object?> { "x" },
                        ["type"] = "object",
                    }),
            ],
        };

        Assert.True(SessionRequestHeader.HeaderEquals(left, right));
    }

    /// <summary>
    /// 没有快照跟在后面时，折叠原样返回传进来的基线——**同一个引用**。
    /// </summary>
    /// <remarks>
    /// 上游是 <c>expect(foldRequestHeader(unrelated, from)).toBe(from)</c>（<c>toBe</c> = 引用相等）。
    /// 这条性质在增量路径上有意义：恢复一份长日志时，调用方把已折叠的状态传进来，
    /// 而"后面没有新的头"不该产生一个新对象——生产新对象会让下游的变更通知多触发一轮。
    /// </remarks>
    [Fact]
    public void FoldReturnsTheSuppliedBaselineWhenNoSnapshotFollows()
    {
        EpochHeader from = new() { Config = Config(), Tools = [Tool("baseline")] };
        SessionEvent[] unrelated = [new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 }];

        Assert.Null(SessionRequestHeader.Fold(unrelated));
        Assert.Same(from, SessionRequestHeader.Fold(unrelated, from));
    }

    /// <summary>取最新的完整快照，跳过无关事件，并顺手规范化。</summary>
    [Fact]
    public void FoldTakesTheLatestSnapshotAndSkipsUnrelatedEvents()
    {
        SessionEvent[] events =
        [
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new RequestHeaderEvent(
                new EpochHeader { Config = Config(), Tools = [Tool("first")] },
                RequestHeaderReason.Initial)
            {
                Seq = new SessionSeq(1),
                Time = 2,
            },
            new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("hi")]))
            {
                Seq = new SessionSeq(2),
                Time = 3,
                SurfaceOp = SurfaceOp.Append,
            },
            new RequestHeaderEvent(
                new EpochHeader
                {
                    Config = Config(model: "other"),

                    // 空工具列表：折叠时必须被规范化成缺席。
                    Tools = [],
                },
                RequestHeaderReason.Change)
            {
                Seq = new SessionSeq(3),
                Time = 4,
            },
        ];

        var folded = SessionRequestHeader.Fold(events);

        Assert.NotNull(folded);
        Assert.Equal("other", folded.Config.Model);
        Assert.Null(folded.Tools);
    }

    /// <summary>从给定的基线继续折叠：基线被新的快照替换，而不是被丢弃。</summary>
    [Fact]
    public void FoldContinuesFromTheGivenBaseline()
    {
        EpochHeader from = new() { Config = Config(), Tools = [Tool("baseline")] };
        SessionEvent[] later =
        [
            new RequestHeaderEvent(new EpochHeader { Config = Config(model: "m2") }, RequestHeaderReason.Change)
            {
                Seq = new SessionSeq(9),
                Time = 9,
            },
        ];

        var folded = SessionRequestHeader.Fold(later, from);

        Assert.NotNull(folded);
        Assert.Equal("m2", folded.Config.Model);
        Assert.NotSame(from, folded);
    }
}
