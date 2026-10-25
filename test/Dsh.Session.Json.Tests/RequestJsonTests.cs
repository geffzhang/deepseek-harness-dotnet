namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>请求头那半边：调用配置、适配器默认、工具 schema、路由元数据，以及两条"没有子类"的路。</summary>
public sealed class RequestJsonTests
{
    [Fact]
    public void MinimalHeaderWritesOnlyConfigAndReason()
    {
        Assert.Equal(
            "{\"type\":\"request/header\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"header\":{\"config\":{\"provider\":\"deepseek\",\"model\":\"chat\"}},"
            + "\"reason\":\"initial\"}}",
            Bridge.Text(Bridge.RequestHeader()));
    }

    [Fact]
    public void CallConfigOmitsControlsThatWereNotSet()
    {
        // 缺省的含义是"用所选路由自己的默认值"；写成 null 会把"没指定"变成"指定为空"。
        Assert.Equal(
            "{\"provider\":\"deepseek\",\"model\":\"chat\"}",
            CallConfig(new LlmCallConfig { Provider = "deepseek", Model = "chat" }));
    }

    [Fact]
    public void CallConfigWritesControlsInDeclarationOrder()
    {
        Assert.Equal(
            "{\"provider\":\"deepseek\",\"model\":\"chat\",\"reasoningEffort\":\"high\","
            + "\"temperature\":0.25,\"maxTokens\":4096,\"stop\":[\"END\",\"STOP\"]}",
            CallConfig(Bridge.FullConfig()));
    }

    [Fact]
    public void EmptyStopListIsWrittenNotEmpty()
    {
        // 上游 callConfigEquals 用 `a.stop === b.stop`：空数组与缺席是**不同**的配置。
        Assert.Equal(
            "{\"provider\":\"p\",\"model\":\"m\",\"stop\":[]}",
            CallConfig(new LlmCallConfig { Provider = "p", Model = "m", Stop = [] }));
    }

    [Fact]
    public void AdapterDefaultsWritesOnlyTheMaterializedFlags()
    {
        // 两项的类型都是字面量 true：为假时键不能出现（C154）。
        Assert.Equal(
            "{\"config\":{\"provider\":\"p\",\"model\":\"m\"},"
            + "\"adapterDefaults\":{\"maxTokens\":true}}",
            Header(new LlmCallConfig { Provider = "p", Model = "m" },
                new LlmCallConfigAdapterDefaults { MaxTokens = true }));

        Assert.Equal(
            "{\"config\":{\"provider\":\"p\",\"model\":\"m\"},"
            + "\"adapterDefaults\":{\"reasoningEffort\":true,\"maxTokens\":true}}",
            Header(new LlmCallConfig { Provider = "p", Model = "m" },
                new LlmCallConfigAdapterDefaults { ReasoningEffort = true, MaxTokens = true }));
    }

    [Fact]
    public void AdapterDefaultsWithNoFlagIsOmitted()
    {
        // 两项皆假的对象在磁盘上没有合法形态：上游类型是 {reasoningEffort?: true; maxTokens?: true}，
        // 两项皆假就是 {}，而 canonicalHeader 从不写它。
        Assert.DoesNotContain(
            "adapterDefaults",
            Header(new LlmCallConfig { Provider = "p", Model = "m" }, new LlmCallConfigAdapterDefaults()),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ToolSchemaWritesDeferLoadingFirstAndParametersAsJson()
    {
        // 上游声明顺序是 deferLoading?, name, description, parameters —— 可选项在最前，不是最后。
        Assert.Equal(
            "{\"config\":{\"provider\":\"p\",\"model\":\"m\"},\"tools\":[{"
            + "\"deferLoading\":true,\"name\":\"bash\",\"description\":\"run a command\","
            + "\"parameters\":{\"type\":\"object\",\"properties\":{\"cmd\":{\"type\":\"string\"}}}}]}",
            Header(new LlmCallConfig { Provider = "p", Model = "m" }, tools: [Bridge.Tool(deferLoading: true)]));
    }

    [Fact]
    public void EmptyToolListIsOmitted()
    {
        // 空工具列表与缺席在规范化之后是一回事，而日志里只出现缺席那种形态。
        Assert.DoesNotContain(
            "tools",
            Header(new LlmCallConfig { Provider = "p", Model = "m" }, tools: []),
            StringComparison.Ordinal);
    }

    [Fact]
    public void StartsSeriesOnlyAppearsWhenTrue()
    {
        Assert.DoesNotContain(
            "startsSeries",
            Bridge.Text(Bridge.RequestHeader(startsSeries: false)),
            StringComparison.Ordinal);

        Assert.Contains(
            "\"reason\":\"resume\",\"startsSeries\":true}}",
            Bridge.Text(Bridge.RequestHeader(reason: RequestHeaderReason.Resume, startsSeries: true)),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RequestHeaderReason.Initial, "initial")]
    [InlineData(RequestHeaderReason.Resume, "resume")]
    [InlineData(RequestHeaderReason.Change, "change")]
    [InlineData(RequestHeaderReason.Series, "series")]
    public void HeaderReasonsUseTheirWireLiterals(RequestHeaderReason reason, string expected)
    {
        Assert.Contains($"\"reason\":\"{expected}\"", Bridge.Text(Bridge.RequestHeader(reason: reason)), StringComparison.Ordinal);
    }

    [Fact]
    public void RequestContextDataIsTheContextItself()
    {
        // 与 user/message 同类：data 就是载荷，没有 turn/step 外壳。
        Assert.Equal(
            "{\"type\":\"request/context\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"provider\":\"deepseek\",\"model\":\"chat\","
            + "\"contextWindow\":64000,\"systemPromptUpdate\":\"in-history\"}}",
            Bridge.Text(Bridge.RequestContext(new RequestContext(
                "deepseek",
                "chat",
                ContextWindow: 64000,
                SystemPromptUpdate: SystemPromptUpdate.InHistory))));
    }

    [Fact]
    public void RequestContextOmitsAbsentOptionals()
    {
        Assert.Equal(
            "{\"type\":\"request/context\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"provider\":\"deepseek\",\"model\":\"chat\"}}",
            Bridge.Text(Bridge.RequestContext(new RequestContext("deepseek", "chat"))));
    }

    [Fact]
    public void TemperatureGoesThroughTheLosslessNumberRule()
    {
        // temperature 是 h0b 那"七条通道"之一：NaN 一旦落盘就成了 null，事实再也读不回来。
        Assert.Throws<SessionFormatException>(
            () => Header(new LlmCallConfig { Provider = "p", Model = "m", Temperature = double.NaN }));

        Assert.Throws<SessionFormatException>(
            () => Header(new LlmCallConfig { Provider = "p", Model = "m", Temperature = -0.0 }));
    }

    [Fact]
    public void UnknownEventPassesItsDataThroughVerbatim()
    {
        // 剩下 47 种插件事件：载荷原样透传，带 ignorable 才能被不认识的读一方跳过。
        var @event = new UnknownSessionEvent(
            "llm/retry",
            new Dictionary<string, object?> { ["attempt"] = 2 })
        {
            Seq = Bridge.Seq,
            Time = 4,
            Ignorable = true,
        };

        Assert.Equal(
            "{\"type\":\"llm/retry\",\"seq\":3,\"time\":4,\"data\":{\"attempt\":2},\"ignorable\":true}",
            Bridge.Text(@event));
    }

    [Fact]
    public void UnknownEventWithNoDataWritesJsonNullBecauseDataIsRequired()
    {
        // data 是格式层的**必填键**，所以这条字段没有"缺席"这个合法形态——
        // 与 C155 那条"可选字段按缺席写"刚好相反。
        var @event = new UnknownSessionEvent("plugin/ping") { Seq = Bridge.Seq, Time = 4 };

        Assert.Equal(
            "{\"type\":\"plugin/ping\",\"seq\":3,\"time\":4,\"data\":null}",
            Bridge.Text(@event));
    }

    private static string CallConfig(LlmCallConfig config) =>
        SessionJsonText.Render(RequestJson.EncodeCallConfig(config));

    private static string Header(
        LlmCallConfig config,
        LlmCallConfigAdapterDefaults? defaults = null,
        IReadOnlyList<ToolSchema>? tools = null) =>
        SessionJsonText.Render(RequestJson.EncodeHeader(Bridge.Header(config, defaults, tools)));
}
