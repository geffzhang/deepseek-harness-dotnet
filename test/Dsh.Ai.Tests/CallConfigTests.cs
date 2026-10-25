namespace Dsh.Ai.Tests;

/// <summary>调用配置的相等性、控制参数往返与 agent-loop 身份标记。</summary>
public sealed class CallConfigTests
{
    private static LlmCallConfig Config(params string[] stop) => new()
    {
        Provider = "p",
        Model = "m",
        Stop = stop.Length == 0 ? null : stop,
    };

    [Fact]
    public void Equals_WhenOnlyTheStopListInstanceDiffers_ShouldBeEqual()
    {
        var left = Config("a", "b");
        var right = Config("a", "b");

        // 列表是两个不同实例——默认记录相等性在这里会判"不等"，
        // 而"配置没变"是"请求不用重建"的唯一判据。
        Assert.NotSame(left.Stop, right.Stop);
        Assert.True(left.Equals(right));
        Assert.True(left == right);
    }

    [Fact]
    public void Equals_WhenOneSideHasNoStopAndTheOtherHasAnEmptyList_ShouldDiffer()
    {
        var withoutStop = Config();
        var withEmptyStop = Config() with { Stop = [] };

        // null 与 [] 是两种配置，不是同一种。
        Assert.False(withoutStop.Equals(withEmptyStop));
    }

    [Fact]
    public void Equals_WhenBothSidesHaveNoStop_ShouldBeEqual()
    {
        Assert.True(Config().Equals(Config()));
    }

    [Fact]
    public void Equals_WhenStopListsDifferInOrder_ShouldDiffer()
    {
        Assert.False(Config("a", "b").Equals(Config("b", "a")));
    }

    [Fact]
    public void Equals_WhenTemperatureIsNaNOnBothSides_ShouldDiffer()
    {
        var left = Config() with { Temperature = double.NaN };
        var right = Config() with { Temperature = double.NaN };

        // 上游是 `a.temperature !== b.temperature`，NaN 与 NaN 不相等。
        // .NET 的 Nullable<double>.Equals 会判它们相等——那是另一套语义。
        Assert.False(left.Equals(right));
    }

    [Fact]
    public void Equals_WhenProviderDiffers_ShouldDiffer()
    {
        Assert.False(Config().Equals(Config() with { Provider = "other" }));
    }

    [Fact]
    public void Equals_WhenModelDiffers_ShouldDiffer()
    {
        Assert.False(Config().Equals(Config() with { Model = "other" }));
    }

    [Fact]
    public void Equals_WhenReasoningEffortDiffers_ShouldDiffer()
    {
        var left = Config() with { ReasoningEffort = new ReasoningEffortId("high") };
        var right = Config() with { ReasoningEffort = new ReasoningEffortId("low") };

        Assert.False(left.Equals(right));
    }

    [Fact]
    public void FromControls_ShouldRoundTripThroughToControls()
    {
        var controls = new LlmCallControls
        {
            ReasoningEffort = new ReasoningEffortId("high"),
            Temperature = 0.7,
            MaxTokens = 512,
            Stop = ["end"],
        };

        var config = LlmCallConfig.FromControls(controls, "p", "m");
        var back = config.ToControls();

        Assert.Equal("p", config.Provider);
        Assert.Equal("m", config.Model);
        Assert.Equal(controls.ReasoningEffort, back.ReasoningEffort);
        Assert.Equal(0.7, back.Temperature);
        Assert.Equal(512, back.MaxTokens);
        Assert.Equal(new[] { "end" }, back.Stop!.ToArray());
    }

    [Fact]
    public void GenerateOptionsToCallConfig_ShouldProjectTheSameFourControls()
    {
        var options = new GenerateOptions
        {
            Provider = "p",
            Model = "m",
            Messages = [],
            ReasoningEffort = new ReasoningEffortId("high"),
            Temperature = 0.2,
            MaxTokens = 99,
            Stop = ["x"],
        };

        var config = options.ToCallConfig();

        Assert.Equal("p", config.Provider);
        Assert.Equal(0.2, config.Temperature);
        Assert.Equal(99, config.MaxTokens);
        Assert.Equal(new[] { "x" }, config.Stop!.ToArray());
        Assert.True(options.ToCallConfig().Equals(config));
    }

    [Fact]
    public void WithConfig_ShouldOverwriteOnlyTheConfigFields()
    {
        var history = new ToolHistory([], []);
        var options = new GenerateOptions
        {
            Provider = "p",
            Model = "m",
            Messages = [],
            System = "sys",
            ToolHistory = history,
            Temperature = 0.1,
            MaxTokens = 1,
        };

        var updated = options.WithConfig(Config() with { MaxTokens = 777, Temperature = 0.9 });

        Assert.Equal(777, updated.MaxTokens);
        Assert.Equal(0.9, updated.Temperature);

        // 其余字段原样带过去（上游是 {...options, ...resolvedConfig}，效果相同）。
        Assert.Equal("sys", updated.System);
        Assert.Same(history, updated.ToolHistory);
    }

    [Fact]
    public void AgentLoopRequests_ShouldRecogniseTheMarkedInstanceOnly()
    {
        var marked = new GenerateOptions { Provider = "p", Model = "m", Messages = [] };
        var lookalike = new GenerateOptions { Provider = "p", Model = "m", Messages = [] };

        Assert.False(AgentLoopRequests.Is(marked));

        var returned = AgentLoopRequests.Mark(marked);

        Assert.Same(marked, returned);
        Assert.True(AgentLoopRequests.Is(marked));

        // 按引用判等：内容一样但对象不同，就不是同一次调用。
        Assert.False(AgentLoopRequests.Is(lookalike));
    }

    [Fact]
    public void AgentLoopRequests_ShouldTellApartRequestsThatCompareEqual()
    {
        // 两条请求的**所有字段都是同一个引用**，于是记录的值相等性判它们"相等"。
        // 而它们是两次不同的调用——这正是标记必须按引用存的原因。
        var messages = Array.Empty<IRequestMessage>();
        var first = new GenerateOptions { Provider = "p", Model = "m", Messages = messages };
        var second = new GenerateOptions { Provider = "p", Model = "m", Messages = messages };

        Assert.Equal(first, second);

        AgentLoopRequests.Mark(first);

        Assert.True(AgentLoopRequests.Is(first));
        Assert.False(AgentLoopRequests.Is(second));
    }
}
