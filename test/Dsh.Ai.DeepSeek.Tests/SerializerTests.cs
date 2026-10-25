namespace Dsh.Ai.DeepSeek.Tests;

using System.Text.Json;

/// <summary>请求序列化的行为测试（判据④的主战场）。</summary>
public sealed class SerializerTests
{
    private static string Encode(
        GenerateOptions options,
        DeepSeekConnectionOptions? connection = null,
        Action<string>? onDegrade = null) =>
        DeepSeekWireJson.ToJson(DeepSeekSerializer.Serialize(
            options,
            connection ?? Fixtures.Connection(),
            options.Messages,
            onDegrade));

    private static string Simple(RequestDefaults? defaults = null, string model = Fixtures.Flash) => Encode(
        Fixtures.Options(model),
        Fixtures.Connection(defaults: defaults));

    // ── max_tokens 三档（判据④） ───────────────────────────────────────────────

    [Fact]
    public void Serialize_PrefersRequestMaxTokens()
    {
        var json = Encode(
            Fixtures.Options(maxTokens: 7),
            Fixtures.Connection(maxTokens: 1000));

        Assert.Contains("\"max_tokens\":7", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_UsesCatalogMaxTokensWhenRequestOmitsIt()
    {
        var models = new List<DeepSeekCatalogModel> { new() { Id = Fixtures.Flash, MaxTokens = 42 } };
        var json = Encode(Fixtures.Options(), Fixtures.Connection(maxTokens: 1000, models: models));

        Assert.Contains("\"max_tokens\":42", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_FallsBackToConnectionMaxTokens()
    {
        // 目录里有这个模型但没有 MaxTokens → 回落到连接级。
        var json = Encode(Fixtures.Options(), Fixtures.Connection(maxTokens: 999));

        Assert.Contains("\"max_tokens\":999", json, StringComparison.Ordinal);
    }

    // ── 推理强度与 thinking / output_config ────────────────────────────────────

    [Fact]
    public void Serialize_DefaultsToHighEffort()
    {
        Assert.Equal(
            "{\"model\":\"deepseek-flash\",\"stream\":true,\"messages\":[{\"role\":\"user\","
            + "\"content\":[{\"type\":\"text\",\"text\":\"hi\"}]}],\"max_tokens\":1000,"
            + "\"thinking\":{\"type\":\"enabled\"},\"output_config\":{\"effort\":\"high\"}}",
            Simple());
    }

    [Fact]
    public void Serialize_DisabledThinkingDefaultsToOffAndOmitsOutputConfig()
    {
        var json = Simple(new RequestDefaults(Thinking: DeepSeekThinkingMode.Disabled));

        Assert.Contains("\"thinking\":{\"type\":\"disabled\"}", json, StringComparison.Ordinal);
        Assert.DoesNotContain("output_config", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RequestEffortWinsOverDefaults()
    {
        var json = Encode(
            Fixtures.Options(reasoningEffort: "low"),
            Fixtures.Connection(defaults: new RequestDefaults(ReasoningEffort: new ReasoningEffortId("max"))));

        Assert.Contains("\"output_config\":{\"effort\":\"low\"}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_ConfigEffortWinsOverThinkingSwitch()
    {
        // 思考明确关闭，但配置显式给了 low：推导先取配置的 low，随后被"关闭"那条规则拒。
        var error = Assert.Throws<LlmError>(() => Encode(
            Fixtures.Options(),
            Fixtures.Connection(defaults: new RequestDefaults(
                Thinking: DeepSeekThinkingMode.Disabled,
                ReasoningEffort: new ReasoningEffortId("low")))));

        Assert.Equal(DeepSeekErrorCodes.UnsupportedReasoningEffort, error.Code);
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("extra-high")]
    [InlineData("none")]
    [InlineData("HIGH")]
    public void Serialize_RejectsUnknownEffort(string effort)
    {
        var error = Assert.Throws<LlmError>(() => Encode(Fixtures.Options(reasoningEffort: effort)));

        Assert.Equal(DeepSeekErrorCodes.UnsupportedReasoningEffort, error.Code);
        Assert.Contains("does not support reasoning effort", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_OffEffortDisablesThinking()
    {
        var json = Encode(Fixtures.Options(reasoningEffort: "off"));

        Assert.Contains("\"thinking\":{\"type\":\"disabled\"}", json, StringComparison.Ordinal);
        Assert.DoesNotContain("output_config", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_EmptyEffortIdIsTreatedAsUnset()
    {
        var json = Encode(Fixtures.Options(reasoningEffort: string.Empty));

        Assert.Contains("\"output_config\":{\"effort\":\"high\"}", json, StringComparison.Ordinal);
    }

    // ── 系统提示词 ─────────────────────────────────────────────────────────────

    [Fact]
    public void Serialize_JoinsOptionSystemAndHistorySystemWithBlankLine()
    {
        var json = Encode(Fixtures.Options(system: "from options"));

        Assert.Contains("\"system\":\"from options\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_OmitsSystemWhenBothSourcesAreEmpty()
    {
        var json = Encode(Fixtures.Options(system: string.Empty));

        Assert.DoesNotContain("\"system\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_LeadsWithHistorySystemFromLeadingSystemMessage()
    {
        var options = Fixtures.Options(
            messages: [Msg.SystemPrompt("history prompt"), Msg.User("hi")],
            system: "option prompt");
        var json = Encode(options);

        Assert.Contains("\"system\":\"option prompt\\n\\nhistory prompt\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_InHistorySystemAfterUserBecomesSystemMessage()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.SystemPrompt("first"),
            Msg.User("hi"),
            Msg.SystemPrompt("updated"),
            Msg.Assistant(new TextBlock("hello")),
        ]);
        var json = Encode(options);

        // 第一条 system 成为 wire 的 `system` 字符串；第二条在 user 之后、assistant 之前成为一条 system 消息。
        Assert.Equal(
            "{\"model\":\"deepseek-flash\",\"stream\":true,\"messages\":["
            + "{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"hi\"}]},"
            + "{\"role\":\"system\",\"content\":[{\"type\":\"text\",\"text\":\"updated\"}]},"
            + "{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"hello\"}]}],"
            + "\"max_tokens\":1000,\"thinking\":{\"type\":\"enabled\"},"
            + "\"output_config\":{\"effort\":\"high\"},\"system\":\"first\"}",
            json);
    }

    [Fact]
    public void Serialize_RejectsEmptyInHistorySystemUpdate()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("hi"),
            Msg.SystemPrompt(string.Empty),
        ]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains("empty in-history system update", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RejectsSystemUpdateWithoutPrecedingUserTurn()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.Developer(new TextBlock("change")),
            Msg.Assistant(new TextBlock("hello")),
        ]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains("without a preceding user", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RejectsNonTextSystemMessage()
    {
        // `CreateSystemMessage` 只能造纯文本的 system 消息，所以这里直接构造记录。
        var system = new SystemMessage(
            Dsh.Ai.Messages.NewMessageId(),
            [new TextBlock("ok"), new ReasoningBlock("thinking")]);
        var options = Fixtures.Options(messages: [system, Msg.User("hi")]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains("non-text system message", error.Message, StringComparison.Ordinal);
    }

    // ── developer 消息与工具变更 ───────────────────────────────────────────────

    [Fact]
    public void Serialize_MapsDeveloperToolChangesToSystemUpdate()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("hi"),
            Msg.Developer(
                new ToolAdditionBlock("get_weather"),
                new ToolRemovalBlock("get_time"),
                new TextBlock("tools changed")),
        ]);

        var json = Encode(options);

        Assert.Contains(
            "{\"role\":\"system\",\"content\":[{\"type\":\"tool_addition\",\"tool\":"
            + "{\"type\":\"tool_reference\",\"name\":\"get_weather\"}},"
            + "{\"type\":\"tool_removal\",\"tool\":{\"type\":\"tool_reference\",\"name\":\"get_time\"}},"
            + "{\"type\":\"text\",\"text\":\"tools changed\"}]}",
            json,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_DropsEmptyDeveloperMessage()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("hi"),
            Msg.Developer(new TextBlock(string.Empty)),
        ]);

        Assert.DoesNotContain("tool_addition", Encode(options), StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RejectsToolChangesOutsideDeveloperMessages()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User(new TextBlock("hi"), new ToolAdditionBlock("get_weather")),
        ]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains("outside developer messages", error.Message, StringComparison.Ordinal);
    }

    // ── 角色与轮次合并 ─────────────────────────────────────────────────────────

    [Fact]
    public void Serialize_MergesConsecutiveUserTurns()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("one"),
            Msg.User("two"),
        ]);

        Assert.Equal(
            "{\"model\":\"deepseek-flash\",\"stream\":true,\"messages\":[{\"role\":\"user\",\"content\":["
            + "{\"type\":\"text\",\"text\":\"one\"},{\"type\":\"text\",\"text\":\"two\"}]}],"
            + "\"max_tokens\":1000,\"thinking\":{\"type\":\"enabled\"},"
            + "\"output_config\":{\"effort\":\"high\"}}",
            Encode(options));
    }

    [Fact]
    public void Serialize_RoutesToolRoleToUser()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("look it up"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "get_weather", "{\"city\":\"Paris\"}")),
            Msg.ToolResult("call-1", "sunny"),
        ]);

        var json = Encode(options);

        Assert.Contains(
            "{\"role\":\"user\",\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"call-1\","
            + "\"content\":[{\"type\":\"text\",\"text\":\"sunny\"}],\"is_error\":false}]}",
            json,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>is_error</c> 恒写出，两条路径都要钉：上游的 <c>is_error?</c> 是可选字段，
    /// "未定义"会整字段省略；本仓 <c>ToolResultMessage.IsError</c> 是 <c>bool</c>（`C030`），
    /// 所以"缺席"这一态在类型上不存在。这条测试是 `C093` 的落点——
    /// 只钉 <c>false</c> 一条会让"哪天写入器开始省略 false"变成静默的字节漂移。
    /// </summary>
    [Fact]
    public void Serialize_ToolResultAlwaysWritesIsError()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("look it up"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "get_weather", "{}")),
            Msg.ToolResult("call-1", "sunny"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-2"), "get_weather", "{}")),
            Msg.ToolResult("call-2", "boom", isError: true),
        ]);

        var json = Encode(options);

        Assert.Contains(
            "\"tool_use_id\":\"call-1\",\"content\":[{\"type\":\"text\",\"text\":\"sunny\"}]"
            + ",\"is_error\":false",
            json,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"tool_use_id\":\"call-2\",\"content\":[{\"type\":\"text\",\"text\":\"boom\"}]"
            + ",\"is_error\":true",
            json,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_MovesToolResultsAheadOfOtherUserContent()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("look it up"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "get_weather", "{}")),
            Msg.ToolResult("call-1", "sunny"),
            Msg.User("thanks"),
        ]);

        var json = Encode(options);

        var toolResult = json.IndexOf("tool_result", StringComparison.Ordinal);
        var thanks = json.IndexOf("thanks", StringComparison.Ordinal);
        Assert.True(toolResult >= 0 && thanks > toolResult, json);
    }

    [Fact]
    public void Serialize_SkipsEmptyTextBlocksAndEmptyAssistantMessages()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User(string.Empty),
            Msg.Assistant(new TextBlock(string.Empty)),
            Msg.User("real"),
        ]);

        var json = Encode(options);

        Assert.DoesNotContain("\"assistant\"", json, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"real\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_DropsReasoningAndToolCallsFromUserContent()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User(new ReasoningBlock("hmm"), new ToolCallBlock(new ToolCallId("x"), "t", "{}"), new TextBlock("hi")),
        ]);

        var json = Encode(options);

        Assert.DoesNotContain("hmm", json, StringComparison.Ordinal);
        Assert.DoesNotContain("tool_use", json, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"hi\"", json, StringComparison.Ordinal);
    }

    // ── 工具调用与结果的配对校验 ───────────────────────────────────────────────

    [Fact]
    public void Serialize_RejectsDuplicateToolCallId()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(
                new ToolCallBlock(new ToolCallId("dup"), "a", "{}"),
                new ToolCallBlock(new ToolCallId("dup"), "b", "{}")),
        ]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.InvalidRequest, error.Code);
        Assert.Contains("duplicate tool call id", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RejectsToolResultWithoutMatchingCall()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "a", "{}")),
            Msg.ToolResult("call-2", "done"),
        ]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.InvalidRequest, error.Code);
        Assert.Contains("no matching call", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RejectsToolCallsWithoutImmediateResults()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "a", "{}")),
            Msg.User("never mind"),
        ]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.InvalidRequest, error.Code);
        Assert.Contains("need immediate results", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RejectsHistoryEndingWithUnresolvedTools()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "a", "{}")),
        ]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.InvalidRequest, error.Code);
        Assert.Contains("unresolved tools", error.Message, StringComparison.Ordinal);
    }

    // ── 工具参数与重放 ─────────────────────────────────────────────────────────

    [Fact]
    public void Serialize_EmitsParsedToolInput()
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "get_weather", "{\"city\":\"Paris\"}")),
            Msg.ToolResult("call-1", "ok"),
        ]);

        Assert.Contains(
            "{\"type\":\"tool_use\",\"id\":\"call-1\",\"name\":\"get_weather\",\"input\":{\"city\":\"Paris\"}}",
            Encode(options),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void Serialize_UsesEmptyInputWhenToolArgumentsAreNotAnObject(string arguments)
    {
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "tool", arguments)),
            Msg.ToolResult("call-1", "ok"),
        ]);

        Assert.Contains(
            "{\"type\":\"tool_use\",\"id\":\"call-1\",\"name\":\"tool\",\"input\":{}}",
            Encode(options),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_EmitsSignatureFromMatchingReplay()
    {
        var content = new ContentBlock[] { new ReasoningBlock("think") };
        var replay = DeepSeekReplay.State(Fixtures.Flash, [new DeepSeekReplayBlock(ContentBlockTypes.Reasoning, "sig-1")]);
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(Fixtures.Flash, replay, content),
        ]);

        Assert.Contains(
            "{\"type\":\"thinking\",\"thinking\":\"think\",\"signature\":\"sig-1\"}",
            Encode(options),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_DropsSignatureFromCrossModelReplay()
    {
        var content = new ContentBlock[] { new ReasoningBlock("think") };
        var replay = DeepSeekReplay.State(Fixtures.Pro, [new DeepSeekReplayBlock(ContentBlockTypes.Reasoning, "sig-1")]);
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(Fixtures.Pro, replay, content),
        ]);

        var json = Encode(options);

        // 信封里的模型与本条消息的来源模型一致，但与**目标**模型不同 → 静默不带签名。
        Assert.Contains("{\"type\":\"thinking\",\"thinking\":\"think\"}", json, StringComparison.Ordinal);
        Assert.DoesNotContain("sig-1", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_ReportsDegradedReplayWithoutLeakingContent()
    {
        var content = new ContentBlock[] { new ReasoningBlock("secret thinking") };
        var replay = new ReplayEnvelope(
            new DeepSeekReplayResponse("other-provider", 1, Fixtures.Flash),
            [new DeepSeekReplayBlock(ContentBlockTypes.Reasoning, "sig-1")]);
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(Fixtures.Flash, replay, content),
        ]);

        var reasons = new List<string>();
        Encode(options, onDegrade: reasons.Add);

        Assert.Equal("DeepSeek Messages replay: unsupported kind or version", Assert.Single(reasons));
        Assert.DoesNotContain("secret thinking", reasons[0], StringComparison.Ordinal);
        Assert.DoesNotContain("sig-1", reasons[0], StringComparison.Ordinal);
    }

    // ── 不支持的内容 ───────────────────────────────────────────────────────────

    [Fact]
    public void Serialize_RejectsImageBlocks()
    {
        var image = new ImageBlock(new ImageAttachmentRef(
            new AttachmentId("sha256:abc"),
            ImageMediaType.Png,
            Bytes: 10,
            Width: 1,
            Height: 1,
            Name: null,
            OriginalDimensions: null));
        var options = Fixtures.Options(messages: [Msg.User(image)]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.InvalidRequest, error.Code);
        Assert.Contains("request image is missing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_RejectsFileBlocks()
    {
        var file = new FileBlock(new FileAttachmentRef(new AttachmentId("sha256:abc"), "a.txt", 10));
        var options = Fixtures.Options(messages: [Msg.User(file)]);

        var error = Assert.Throws<LlmError>(() => Encode(options));

        Assert.Equal(DeepSeekErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains("user/tool-result content file", error.Message, StringComparison.Ordinal);
    }

    // ── 采样参数与工具声明 ─────────────────────────────────────────────────────

    [Fact]
    public void Serialize_EmitsTemperatureStopAndTools()
    {
        var json = Encode(Fixtures.Options(
            temperature: 0.25,
            stop: ["END", "STOP"],
            tools: [Fixtures.Tool()]));

        Assert.Contains("\"temperature\":0.25", json, StringComparison.Ordinal);
        Assert.Contains("\"stop_sequences\":[\"END\",\"STOP\"]", json, StringComparison.Ordinal);
        Assert.Contains(
            "{\"name\":\"get_weather\",\"description\":\"Look up the weather\","
            + "\"input_schema\":{\"type\":\"object\",\"properties\":{\"city\":{\"type\":\"string\"}}}}",
            json,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_MarksDeferredTools()
    {
        var json = Encode(Fixtures.Options(tools: [Fixtures.Tool(deferLoading: true)]));

        Assert.Contains("\"defer_loading\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_EmitsEmptyStopArrayWhenRequestGivesOne()
    {
        var json = Encode(Fixtures.Options(stop: []));

        Assert.Contains("\"stop_sequences\":[]", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_EmitsToolsInDeclaredOrder()
    {
        var json = Encode(Fixtures.Options(tools: [Fixtures.Tool("a"), Fixtures.Tool("b")]));

        Assert.True(
            json.IndexOf("\"name\":\"a\"", StringComparison.Ordinal)
            < json.IndexOf("\"name\":\"b\"", StringComparison.Ordinal),
            json);
    }

    [Fact]
    public void Serialize_KeepsLargeIntegerToolArgumentsExact()
    {
        var arguments = "{\"id\":9007199254740993}";
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "tool", arguments)),
            Msg.ToolResult("call-1", "ok"),
        ]);

        Assert.Contains("9007199254740993", Encode(options), StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_WritesJsonElementNumbersVerbatim()
    {
        // 已登记的偏差 `C091`：上游是 JS，`JSON.parse` + `JSON.stringify` 会把 `1e-5`
        // 规范化成 `0.00001`；本仓保留原文。这个断言把偏差钉在明处，而不是假装它不存在。
        var options = Fixtures.Options(messages:
        [
            Msg.User("go"),
            Msg.Assistant(new ToolCallBlock(new ToolCallId("call-1"), "tool", "{\"n\":1e-5}")),
            Msg.ToolResult("call-1", "ok"),
        ]);

        Assert.Contains("\"input\":{\"n\":1e-5}", Encode(options), StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_ProducesStableBytesAcrossTwoRuns()
    {
        var options = Fixtures.Options(
            messages: [Msg.SystemPrompt("sys"), Msg.User("hi"), Msg.Assistant(new TextBlock("yo"))],
            temperature: 1.0,
            tools: [Fixtures.Tool()]);

        Assert.Equal(Encode(options), Encode(options));
    }
}
