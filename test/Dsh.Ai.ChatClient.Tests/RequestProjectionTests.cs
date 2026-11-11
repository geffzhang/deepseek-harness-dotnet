namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

public sealed class RequestProjectionTests
{
    private const string Provider = "deepseek";

    [Fact]
    public void Project_WhenUserText_ShouldProduceRequestUserInputWithOneTextBlock()
    {
        var request = ProjectMessages(Inputs.User("hi"));

        Assert.Equal(Provider, request.Provider);
        Assert.Equal("deepseek-chat", request.Model);
        var input = Assert.IsType<RequestUserInput>(Assert.Single(request.Messages));
        Assert.Equal(MessageRoles.User, input.Role);
        Assert.Equal(new TextBlock("hi"), Assert.Single(input.Content));
    }

    [Fact]
    public void Project_WhenUserMessage_ShouldNotInventAPersistentMessageId()
    {
        var request = ProjectMessages(Inputs.User("hi"));

        // 这批消息在 dsh 的日志里没有身份（它们属于调用方的历史），
        // 给它一个持久身份等于凭空承诺"日志里查得到"。
        Assert.IsType<RequestUserInput>(Assert.Single(request.Messages));
    }

    [Fact]
    public void Project_WhenAssistantMessage_ShouldTagItWithTheRoutesProviderAndModel()
    {
        var request = ProjectMessages(Inputs.Assistant("earlier"));

        var assistant = Assert.IsType<AssistantMessage>(Assert.Single(request.Messages));
        Assert.Equal(Provider, assistant.Source.Provider);
        Assert.Equal("deepseek-chat", assistant.Source.Model);

        // 重放状态必须是 null：本层手里没有适配器私有的原始响应，编一个会让下游以为可以重放。
        Assert.Null(assistant.Source.ReplayState);
    }

    [Fact]
    public void Project_WhenAssistantCarriesReasoningAndToolCall_ShouldProjectBoth()
    {
        var request = ProjectMessages(Inputs.AssistantBlocks(
            new TextReasoningContent("pondering"),
            new TextContent("answer"),
            new FunctionCallContent("call-1", "get_weather", new Dictionary<string, object?>
            {
                ["city"] = "sf",
                ["days"] = 2,
            })));

        var assistant = Assert.IsType<AssistantMessage>(Assert.Single(request.Messages));

        Assert.Equal(new ReasoningBlock("pondering"), assistant.Content[0]);
        Assert.Equal(new TextBlock("answer"), assistant.Content[1]);
        var call = Assert.IsType<ToolCallBlock>(assistant.Content[2]);
        Assert.Equal(new ToolCallId("call-1"), call.Id);
        Assert.Equal("get_weather", call.Name);
        // 参数保持原始 JSON 字符串形态：装了它就得在"抛异常"与"吞掉"之间选一个。
        Assert.Equal("""{"city":"sf","days":2}""", call.Arguments);
    }

    [Fact]
    public void Project_WhenToolCallCarriesAnArgumentsDelta_ShouldReuseTheRawText()
    {
        var call = new FunctionCallContent("call-1", "get_weather", arguments: null)
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["dsh.argumentsDelta"] = """{"city": "sf"}""",
            },
        };

        var request = ProjectMessages(Inputs.AssistantBlocks(call));

        // 走增量原文而不是重新序列化：往返才能做到逐字节不变（键序与数字写法都不被改写）。
        Assert.Equal(
            """{"city": "sf"}""",
            Assert.IsType<ToolCallBlock>(request.Messages[0].Content[0]).Arguments);
    }

    [Fact]
    public void Project_WhenToolCallHasNoArgumentsAtAll_ShouldUseAnEmptyObject()
    {
        var request = ProjectMessages(Inputs.AssistantBlocks(
            new FunctionCallContent("call-1", "ping", arguments: null)));

        // 空串会被适配器当成"缺字段"；无参工具在 dsh 里的参数就是空对象。
        Assert.Equal("{}", Assert.IsType<ToolCallBlock>(request.Messages[0].Content[0]).Arguments);
    }

    [Fact]
    public void Project_WhenToolCallIdIsEmpty_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(
            Inputs.AssistantBlocks(new FunctionCallContent(string.Empty, "ping", arguments: null))));

        Assert.Equal(DshChatClientErrorCodes.InvalidToolCall, error.Code);
    }

    [Fact]
    public void Project_WhenToolCallNameIsEmpty_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(
            Inputs.AssistantBlocks(new FunctionCallContent("call-1", string.Empty, arguments: null))));

        Assert.Equal(DshChatClientErrorCodes.InvalidToolCall, error.Code);
    }

    [Fact]
    public void Project_WhenToolArgumentsContainAnOpaqueObject_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(
            Inputs.AssistantBlocks(new FunctionCallContent("call-1", "ping", new Dictionary<string, object?>
            {
                ["payload"] = new object(),
            }))));

        // 序列化不了就拒绝：写成 `{}` 会让模型拿到一个空参数去执行工具。
        Assert.Equal(DshChatClientErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains("System.Object", error.Message, StringComparison.Ordinal);
    }

    /// <summary>§364：100 层工具参数现在真的进 provider 请求（旧版在第 65 层被拒）。</summary>
    /// <remarks>
    /// 旧判据说「循环引用会打穿栈」，但造的其实是一棵**无环**的深树——把两件事混了。
    /// 上限取消后深树该放行；环单独放正对照，仍然结构化拒绝。
    /// </remarks>
    [Fact]
    public void Project_WhenToolArgumentsNestDeeply_ShouldReachTheProviderRequest()
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal) { ["leaf"] = "ok" };
        for (var depth = 0; depth < 100; depth++)
        {
            var parent = new Dictionary<string, object?>(StringComparer.Ordinal);
            parent["next"] = root;
            root = parent;
        }

        var request = ProjectMessages(Inputs.AssistantBlocks(
            new FunctionCallContent("call-1", "ping", root)));

        var arguments = Assert.IsType<ToolCallBlock>(request.Messages[0].Content[0]).Arguments;
        Assert.StartsWith("{\"next\":", arguments, StringComparison.Ordinal);
        Assert.Contains("\"leaf\":\"ok\"", arguments, StringComparison.Ordinal);
        Assert.True(arguments.Length > 100 * 8, $"arguments were silently truncated: {arguments.Length}");

        // 正对照：环仍然被拒绝，不是把环检测一起拆了。
        var cycle = new Dictionary<string, object?>(StringComparer.Ordinal);
        cycle["self"] = cycle;
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(
            Inputs.AssistantBlocks(new FunctionCallContent("call-2", "ping", cycle))));
        Assert.Equal(DshChatClientErrorCodes.UnsupportedRequest, error.Code);
        Assert.Contains("contains a cycle", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_WhenToolMessageHasOneResult_ShouldBecomeAToolResultMessage()
    {
        var request = ProjectMessages(new ChatMessage(
            ChatRole.Tool,
            [new FunctionResultContent("call-1", "18C sunny")]));

        var tool = Assert.IsType<ToolResultMessage>(Assert.Single(request.Messages));
        Assert.Equal(new ToolCallId("call-1"), tool.ToolCallId);
        Assert.False(tool.IsError);
        Assert.Equal(new TextBlock("18C sunny"), Assert.Single(tool.Content));
    }

    [Fact]
    public void Project_WhenToolResultCarriesAnException_ShouldMarkItAsAnError()
    {
        var request = ProjectMessages(new ChatMessage(
            ChatRole.Tool,
            [new FunctionResultContent("call-1", null) { Exception = new InvalidOperationException("nope") }]));

        var tool = Assert.IsType<ToolResultMessage>(Assert.Single(request.Messages));
        Assert.True(tool.IsError);
        Assert.Equal(new TextBlock("nope"), Assert.Single(tool.Content));
    }

    [Fact]
    public void Project_WhenToolMessageHasTwoResults_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(new ChatMessage(
            ChatRole.Tool,
            [
                new FunctionResultContent("call-1", "a"),
                new FunctionResultContent("call-2", "b"),
            ])));

        // dsh 用 ToolMessageSource 的单个 CallId 关联结果，一条消息回答不了两次调用。
        Assert.Equal(DshChatClientErrorCodes.UnsupportedRequest, error.Code);
    }

    [Fact]
    public void Project_WhenToolMessageHasNoResult_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(new ChatMessage(
            ChatRole.Tool,
            [new TextContent("loose text")])));

        Assert.Equal(DshChatClientErrorCodes.UnsupportedContent, error.Code);
    }

    [Fact]
    public void Project_WhenSystemMessageComesFirst_ShouldHoistItAndDropItFromTheList()
    {
        var request = ProjectMessages(Inputs.SystemPrompt("be terse"), Inputs.User("hi"));

        // dsh 的 System 槽位服务的是"一次性调用方"，而本桥的调用方正是那种。
        Assert.Equal("be terse", request.System);
        Assert.Single(request.Messages);
        Assert.Equal(MessageRoles.User, request.Messages[0].Role);
    }

    [Fact]
    public void Project_WhenInstructionsAreGiven_ShouldUseThem()
    {
        var request = ProjectWith(
            Inputs.Options(options => options.Instructions = "from instructions"),
            Inputs.User("hi"));

        Assert.Equal("from instructions", request.System);
    }

    [Fact]
    public void Project_WhenBothSystemMessageAndInstructions_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectWith(
            Inputs.Options(options => options.Instructions = "from instructions"),
            Inputs.SystemPrompt("from message"),
            Inputs.User("hi")));

        // 排优先级看起来更友好，但它会把"我明明设了 Instructions 却没生效"变成一次静默覆盖。
        Assert.Equal(DshChatClientErrorCodes.AmbiguousSystemPrompt, error.Code);
    }

    [Fact]
    public void Project_WhenSystemMessageAppearsAfterANormalMessage_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(
            Inputs.User("hi"),
            Inputs.SystemPrompt("late")));

        Assert.Equal(DshChatClientErrorCodes.AmbiguousSystemPrompt, error.Code);
    }

    [Fact]
    public void Project_WhenClientOptionsSupplyASystemPrompt_ShouldUseItAsDefault()
    {
        var request = ChatRequestProjection.Project(
            [Inputs.User("hi")],
            Inputs.Options(),
            new DshChatClientOptions { System = "default prompt" },
            Provider,
            CancellationToken.None);

        Assert.Equal("default prompt", request.System);
    }

    [Fact]
    public void Project_WhenNoModelAnywhere_ShouldRefuseNamingTheMissingModel()
    {
        var error = Assert.Throws<DshChatClientException>(() => ChatRequestProjection.Project(
            [Inputs.User("hi")],
            null,
            new DshChatClientOptions(),
            Provider,
            CancellationToken.None));

        Assert.Equal(DshChatClientErrorCodes.MissingModel, error.Code);
    }

    [Fact]
    public void Project_WhenModelIdIsGiven_ShouldOverrideTheClientDefault()
    {
        var request = ChatRequestProjection.Project(
            [Inputs.User("hi")],
            Inputs.Options("deepseek-reasoner"),
            new DshChatClientOptions { Model = "deepseek-chat" },
            Provider,
            CancellationToken.None);

        Assert.Equal("deepseek-reasoner", request.Model);
    }

    [Fact]
    public void Project_WhenConversationIdIsGiven_ShouldBecomeTheSessionId()
    {
        var request = ProjectWith(
            Inputs.Options(options => options.ConversationId = "conv-7"),
            Inputs.User("hi"));

        Assert.Equal("conv-7", request.SessionId);
    }

    [Fact]
    public void Project_WhenClientOptionsCarryASessionId_ShouldUseItAsDefault()
    {
        var request = ChatRequestProjection.Project(
            [Inputs.User("hi")],
            Inputs.Options(),
            new DshChatClientOptions { SessionId = "sess-1", Purpose = RequestPurpose.Compaction },
            Provider,
            CancellationToken.None);

        Assert.Equal("sess-1", request.SessionId);
        Assert.Equal(RequestPurpose.Compaction, request.Purpose);
    }

    [Fact]
    public void Project_WhenSamplingKnobsAreGiven_ShouldLandOnTheRequest()
    {
        var request = ProjectWith(
            Inputs.Options(options =>
            {
                options.Temperature = 0.25f;
                options.MaxOutputTokens = 512;
                options.StopSequences = ["STOP"];
            }),
            Inputs.User("hi"));

        Assert.Equal(0.25, request.Temperature!.Value, precision: 5);
        Assert.Equal(512, request.MaxTokens);
        Assert.Equal("STOP", Assert.Single(request.Stop!));
    }

    [Fact]
    public void Project_WhenStopSequencesAreGiven_ShouldCopyThem()
    {
        var stop = new List<string> { "STOP" };

        var request = ProjectWith(
            Inputs.Options(options => options.StopSequences = stop),
            Inputs.User("hi"));

        stop.Add("MORE");

        // 请求持有的是副本：调用方之后改自己的列表，不该改变一条已经装配好的请求。
        Assert.Single(request.Stop!);
    }

    [Fact]
    public void Project_WhenToolsAreDeclared_ShouldBecomeToolSchemas()
    {
        var request = ProjectWith(
            Inputs.Options(options => options.Tools =
                [Inputs.Tool("get_weather", """{"type":"object","properties":{"city":{"type":"string"}}}""")]),
            Inputs.User("hi"));

        var schema = Assert.Single(request.Tools!);
        Assert.Equal("get_weather", schema.Name);
        Assert.Equal("get_weather tool", schema.Description);
        Assert.Equal("object", schema.Parameters["type"]);

        var properties = Assert.IsType<Dictionary<string, object?>>(schema.Parameters["properties"]);
        var city = Assert.IsType<Dictionary<string, object?>>(properties["city"]);
        Assert.Equal("string", city["type"]);

        // 外部消费方没有 deferLoading 的词汇，缺省就是"发完整声明"。
        Assert.False(schema.DeferLoading);
    }

    [Fact]
    public void Project_WhenNoToolsAreDeclared_ShouldLeaveToolsNull()
    {
        var request = ProjectWith(
            Inputs.Options(options => options.Tools = []),
            Inputs.User("hi"));

        // null 与空列表在 dsh 里是两种形状：空列表意味着"明确不发工具"。
        Assert.Null(request.Tools);
    }

    [Fact]
    public void Project_WhenToolSchemaRootIsNotAnObject_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectWith(
            Inputs.Options(options => options.Tools = [Inputs.Tool("odd", "true")]),
            Inputs.User("hi")));

        Assert.Equal(DshChatClientErrorCodes.InvalidToolSchema, error.Code);
    }

    [Fact]
    public void Project_WhenToolIsNotADeclaration_ShouldRefuseNamingTheType()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectWith(
            Inputs.Options(options => options.Tools = [new BareTool()]),
            Inputs.User("hi")));

        Assert.Equal(DshChatClientErrorCodes.UnsupportedTool, error.Code);
        Assert.Contains(nameof(BareTool), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_WhenImageContentIsGiven_ShouldRefuseNamingTheType()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(
            new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 1, 2, 3 }, "image/png")])));

        // ImageAttachmentRef 是附件服务拥有的**引用**，不是字节；静默丢块会让模型看到
        // 一条少了一张图的请求，而调用方以为发过了。
        Assert.Equal(DshChatClientErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains(nameof(DataContent), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_WhenRoleIsUnknown_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ProjectMessages(
            new ChatMessage(new ChatRole("narrator"), "hi")));

        Assert.Equal(DshChatClientErrorCodes.UnsupportedRequest, error.Code);
    }

    [Fact]
    public void Project_WhenNothingIsSendable_ShouldRefuse()
    {
        var error = Assert.Throws<DshChatClientException>(() => ChatRequestProjection.Project(
            [],
            Inputs.Options(),
            new DshChatClientOptions(),
            Provider,
            CancellationToken.None));

        Assert.Equal(DshChatClientErrorCodes.EmptyRequest, error.Code);
    }

    [Fact]
    public void Project_WhenOnlyASystemPromptIsGiven_ShouldAccept()
    {
        var request = ProjectMessages(Inputs.SystemPrompt("only a prompt"));

        Assert.Empty(request.Messages);
        Assert.Equal("only a prompt", request.System);
    }

    [Fact]
    public void Project_ShouldCarryTheCancellationTokenAsTheSignal()
    {
        using var cts = new CancellationTokenSource();

        var request = ChatRequestProjection.Project(
            [Inputs.User("hi")],
            Inputs.Options(),
            new DshChatClientOptions(),
            Provider,
            cts.Token);

        Assert.Equal(cts.Token, request.Signal);
    }

    [Fact]
    public void Project_WhenReasoningEffortIsGiven_ShouldUseTheMEAIlabel()
    {
        var request = ProjectWith(
            Inputs.Options(options => options.Reasoning = new ReasoningOptions
            {
                Effort = ReasoningEffort.High,
            }),
            Inputs.User("hi"));

        // 拼写是 M.E.AI 的，不是任何 provider 的：适配器认不出来就用
        // UnsupportedReasoningEffort 拒掉，那个拒绝才是正确结局。
        Assert.Equal("high", request.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public void Project_WhenToolModeIsAuto_ShouldAccept()
    {
        var request = ProjectWith(
            Inputs.Options(options => options.ToolMode = ChatToolMode.Auto),
            Inputs.User("hi"));

        Assert.Equal("deepseek-chat", request.Model);
    }

    [Theory]
    [InlineData(nameof(ChatOptions.ResponseFormat))]
    [InlineData(nameof(ChatOptions.ToolMode))]
    [InlineData(nameof(ChatOptions.AllowMultipleToolCalls))]
    [InlineData(nameof(ChatOptions.AllowBackgroundResponses))]
    [InlineData(nameof(ChatOptions.ContinuationToken))]
    [InlineData(nameof(ChatOptions.RawRepresentationFactory))]
    [InlineData(nameof(ChatOptions.PresencePenalty))]
    [InlineData(nameof(ChatOptions.FrequencyPenalty))]
    [InlineData(nameof(ChatOptions.TopP))]
    [InlineData(nameof(ChatOptions.TopK))]
    [InlineData(nameof(ChatOptions.Seed))]
    [InlineData("Reasoning.Output")]
    public void Project_WhenAnOptionHasNoDshSlot_ShouldRefuseAndNameIt(string member)
    {
        var options = Unrepresentable(member);

        var error = Assert.Throws<DshChatClientException>(() => ProjectWith(options, Inputs.User("hi")));

        // 请求参数被静默丢掉，模型看到的东西就和调用方以为的不一样，而没有任何断言能发现。
        Assert.Equal(DshChatClientErrorCodes.UnsupportedOption, error.Code);
        Assert.Contains(member, error.Message, StringComparison.Ordinal);
    }

    private static ChatOptions Unrepresentable(string member) => member switch
    {
        nameof(ChatOptions.ResponseFormat) =>
            Inputs.Options(options => options.ResponseFormat = ChatResponseFormat.Json),
        nameof(ChatOptions.ToolMode) =>
            Inputs.Options(options => options.ToolMode = ChatToolMode.RequireAny),
        nameof(ChatOptions.AllowMultipleToolCalls) =>
            Inputs.Options(options => options.AllowMultipleToolCalls = false),
        nameof(ChatOptions.AllowBackgroundResponses) =>
            Inputs.Options(options => options.AllowBackgroundResponses = true),
        nameof(ChatOptions.ContinuationToken) =>
            Inputs.Options(options => options.ContinuationToken = ResponseContinuationToken.FromBytes("cont"u8.ToArray())),
        nameof(ChatOptions.RawRepresentationFactory) =>
            Inputs.Options(options => options.RawRepresentationFactory = _ => new object()),
        nameof(ChatOptions.PresencePenalty) =>
            Inputs.Options(options => options.PresencePenalty = 0.5f),
        nameof(ChatOptions.FrequencyPenalty) =>
            Inputs.Options(options => options.FrequencyPenalty = 0.5f),
        nameof(ChatOptions.TopP) =>
            Inputs.Options(options => options.TopP = 0.9f),
        nameof(ChatOptions.TopK) =>
            Inputs.Options(options => options.TopK = 40),
        nameof(ChatOptions.Seed) =>
            Inputs.Options(options => options.Seed = 42L),
        _ => Inputs.Options(options => options.Reasoning = new ReasoningOptions
        {
            Output = ReasoningOutput.Summary,
        }),
    };

    private static GenerateOptions ProjectMessages(params ChatMessage[] messages) =>
        ProjectWith(Inputs.Options(), messages);

    private static GenerateOptions ProjectWith(ChatOptions? options, params ChatMessage[] messages) =>
        ChatRequestProjection.Project(
            messages,
            options,
            new DshChatClientOptions(),
            Provider,
            CancellationToken.None);

    /// <summary>一个不是可声明函数的工具（用来打那条"托管工具没有位置"的分支）。</summary>
    private sealed class BareTool : AITool
    {
        public override string Name => "bare";
    }
}
