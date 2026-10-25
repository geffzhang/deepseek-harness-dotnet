namespace Dsh.Ai.ChatClient;

using System.Text.Json;
using Microsoft.Extensions.AI;

/// <summary>客户端构造期就必须定下来的东西。</summary>
/// <remarks>
/// <para>
/// <b><see cref="Provider"/> 不在本类型里</b>，它是 <see cref="DshChatClient"/> 的构造参数：
/// 一个客户端实例绑定**一条路由**，不是一台调度器。让调用方每次在
/// <see cref="Microsoft.Extensions.AI.ChatOptions"/> 里选 provider，等于把
/// "哪家供应商"这件事下沉到 M.E.AI 的词汇里，而那一层根本没有这个概念
/// （只有 <c>ModelId</c>）。
/// </para>
/// <para>
/// 这里的每一项都是**一次调用的默认值**，可被 <see cref="Microsoft.Extensions.AI.ChatOptions"/>
/// 上的同名字段覆盖。放默认值的理由很具体：M.E.AI 的 <c>ChatOptions</c> 没有
/// <c>SessionId</c>/<c>Purpose</c>/<c>System</c> 这三个 dsh 概念，
/// 而一个长期使用的客户端通常每次都用同一个值。
/// </para>
/// </remarks>
public sealed record DshChatClientOptions
{
    /// <summary>默认模型 id；<see cref="Microsoft.Extensions.AI.ChatOptions.ModelId"/> 优先。</summary>
    public string? Model { get; init; }

    /// <summary>默认会话身份（对应 dsh 的 <c>SessionId</c>）。</summary>
    /// <remarks>
    /// dsh 只会把它盖在请求上（重放用它分离游标、适配器可以映射成模型看不见的传输元数据），
    /// **不会**因为设了它就改变回合推进——回合的权威是 dsh 的追加日志，不是这个客户端。
    /// </remarks>
    public string? SessionId { get; init; }

    /// <summary>默认的辅助调用分类；普通对话不设。</summary>
    public RequestPurpose? Purpose { get; init; }

    /// <summary>默认系统提示词；仅在消息里没有 system 且没给 <c>Instructions</c> 时生效。</summary>
    public string? System { get; init; }
}

/// <summary>
/// <see cref="Microsoft.Extensions.AI.ChatMessage"/> 序列 + <see cref="Microsoft.Extensions.AI.ChatOptions"/>
/// → 一次 dsh 的 <see cref="GenerateOptions"/>。
/// </summary>
/// <remarks>
/// <para>
/// <b>本类的核心不是"映射"，是"拒绝"。</b> 两侧词汇不对称：dsh 有块下标、工具历史、
/// 推理强度、请求分类，M.E.AI 有 <c>TopP</c>/<c>Seed</c>/<c>ResponseFormat</c>/<c>ToolMode</c>。
/// 凡是 dsh 侧没有槽位的输入，本类**一律抛错并点名**，不做"近似"：
/// 请求参数被静默丢掉，模型看到的东西就和调用方以为的不一样，
/// 而这种差异没有任何断言能发现——它只会表现为"模型今天表现怪"。
/// </para>
/// <para>
/// 这与本仓对同类问题的既有立场一致（<c>C075</c> 上游用 <c>deepFreeze</c> 阻止监听器重写请求、
/// <c>C057</c> 写回时拒绝悄悄丢 <c>simplify</c>）：宁可失败得早且具体。
/// </para>
/// </remarks>
public static class ChatRequestProjection
{
    /// <summary>投影一次请求。</summary>
    /// <param name="messages">M.E.AI 消息序列。</param>
    /// <param name="options">M.E.AI 选项。</param>
    /// <param name="clientOptions">客户端默认值。</param>
    /// <param name="provider">这条客户端绑定的 provider 路由。</param>
    /// <param name="cancellationToken">取消令牌，直接落成 <see cref="GenerateOptions.Signal"/>。</param>
    /// <returns>装配好的 dsh 请求。</returns>
    /// <exception cref="DshChatClientException">请求里有 dsh 表达不了的东西。</exception>
    public static GenerateOptions Project(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options,
        DshChatClientOptions clientOptions,
        string provider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(clientOptions);
        ArgumentException.ThrowIfNullOrEmpty(provider);

        RefuseUnrepresentableOptions(options);

        var model = NullIfBlank(options?.ModelId)
                    ?? NullIfBlank(clientOptions.Model)
                    ?? throw new DshChatClientException(
                        "no model id was supplied: set ChatOptions.ModelId or "
                        + $"{nameof(DshChatClientOptions)}.{nameof(DshChatClientOptions.Model)}. "
                        + "A dsh request always names an exact model — the runtime resolves "
                        + "call defaults against it and has no 'whatever the route prefers' fallback",
                        DshChatClientErrorCodes.MissingModel);

        var system = ResolveSystemPrompt(messages, options, clientOptions, out var nonSystem);

        var projected = new List<IRequestMessage>(nonSystem.Count);
        foreach (var message in nonSystem)
        {
            projected.Add(ProjectMessage(message, provider, model));
        }

        if (projected.Count == 0 && string.IsNullOrEmpty(system))
        {
            throw new DshChatClientException(
                "the request carries no message and no system prompt; a dsh request with "
                + "both empty would serialize to a provider call with nothing in it",
                DshChatClientErrorCodes.EmptyRequest);
        }

        return new GenerateOptions
        {
            Provider = provider,
            Model = model,
            Messages = projected,
            System = system,
            Tools = ProjectTools(options?.Tools),
            Temperature = options?.Temperature,
            MaxTokens = options?.MaxOutputTokens,
            // 必须复制：GenerateOptions 的 Stop 是 IReadOnlyList，调用方塞进来的
            // 完全可能是自己还要改的那个 List。
            Stop = options?.StopSequences is { } stop ? [.. stop] : null,
            ReasoningEffort = ProjectReasoningEffort(options?.Reasoning),
            Signal = cancellationToken,
            SessionId = NullIfBlank(options?.ConversationId) ?? NullIfBlank(clientOptions.SessionId),
            Purpose = clientOptions.Purpose,
        };
    }

    /// <summary>
    /// 把 M.E.AI 的 <c>ChatOptions</c> 上"dsh 没有槽位"的成员逐个挡回去。
    /// </summary>
    /// <param name="options">选项。</param>
    /// <remarks>
    /// <b>只挡"设了值"的成员。</b> 全部为 <see langword="null"/> 时本方法什么都不做——
    /// 这是 M.E.AI 消费方的常态，也是这个桥能用的前提。
    /// <c>AdditionalProperties</c> 刻意不在挡的范围内：按 M.E.AI 的约定它是
    /// "给 provider 的私货"，而这里没有会读它的 provider，忽略它不改变任何行为。
    /// </remarks>
    private static void RefuseUnrepresentableOptions(ChatOptions? options)
    {
        if (options is null)
        {
            return;
        }

        Refuse(options.ResponseFormat, nameof(ChatOptions.ResponseFormat),
            "dsh 的请求词汇里没有结构化输出，schema 由适配器或工具层决定");

        // 显式要求 Auto 与不设置，对 dsh 是同一件事（模型自己决定），所以接受；
        // 其余（None / RequireAny / RequireSpecific）都要求一个 dsh 无法表达的约束。
        // 注意用 Equals 而不是 ReferenceEquals：ChatToolMode.Auto 是**属性**不是静态字段。
        if (options.ToolMode is { } toolMode && !Equals(toolMode, ChatToolMode.Auto))
        {
            throw DshChatClientException.For(
                "ChatOptions is not representable",
                DshChatClientErrorCodes.UnsupportedOption,
                nameof(ChatOptions.ToolMode),
                "dsh 的请求没有 tool_choice 字段；只有'模型自己决定'这一种行为");
        }

        if (options.AllowMultipleToolCalls == false)
        {
            throw DshChatClientException.For(
                "ChatOptions is not representable",
                DshChatClientErrorCodes.UnsupportedOption,
                nameof(ChatOptions.AllowMultipleToolCalls),
                "dsh 无法限制单轮工具调用条数；设 false 会让模型可以发多条而调用方以为只有一条");
        }

        if (options.AllowBackgroundResponses == true)
        {
            throw DshChatClientException.For(
                "ChatOptions is not representable",
                DshChatClientErrorCodes.UnsupportedOption,
                nameof(ChatOptions.AllowBackgroundResponses),
                "dsh 的流没有后台续传这回事，一次调用就是一次流");
        }

        Refuse(options.ContinuationToken, nameof(ChatOptions.ContinuationToken),
            "dsh 的流没有续传这回事，重放靠的是重放信封而不是续传令牌");
        Refuse(options.RawRepresentationFactory, nameof(ChatOptions.RawRepresentationFactory),
            "请求原文由 dsh 的适配器生成，本层没有可插手的构造点");
        Refuse(options.PresencePenalty, nameof(ChatOptions.PresencePenalty),
            "dsh 的 GenerateOptions 没有这个字段，近似等于静默改变采样");
        Refuse(options.FrequencyPenalty, nameof(ChatOptions.FrequencyPenalty),
            "dsh 的 GenerateOptions 没有这个字段，近似等于静默改变采样");
        Refuse(options.TopP, nameof(ChatOptions.TopP),
            "dsh 的 GenerateOptions 没有这个字段，近似等于静默改变采样");
        Refuse(options.TopK, nameof(ChatOptions.TopK),
            "dsh 的 GenerateOptions 没有这个字段，近似等于静默改变采样");
        Refuse(options.Seed, nameof(ChatOptions.Seed),
            "dsh 的 GenerateOptions 没有这个字段，接受它等于承诺一个本层给不了的确定性");

        if (options.Reasoning?.Output is { } output && output != ReasoningOutput.None)
        {
            throw DshChatClientException.For(
                "ChatOptions is not representable",
                DshChatClientErrorCodes.UnsupportedOption,
                $"{nameof(ChatOptions.Reasoning)}.{nameof(ReasoningOptions.Output)}",
                "dsh 只表达要多少推理，不表达推理内容怎么呈现；"
                + "provider 发什么它就转发什么");
        }
    }

    private static void Refuse<T>(T? value, string member, string reason)
    {
        if (value is not null)
        {
            throw DshChatClientException.For(
                "ChatOptions is not representable",
                DshChatClientErrorCodes.UnsupportedOption,
                member,
                reason);
        }
    }

    /// <summary>把系统提示词从消息序列里摘出来。</summary>
    /// <param name="messages">原消息序列。</param>
    /// <param name="options">选项。</param>
    /// <param name="clientOptions">客户端默认值。</param>
    /// <param name="rest">去掉 system 之后剩下的消息（保持原顺序）。</param>
    /// <returns>系统提示词文本；不需要发时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么摘出来而不是留在消息列表里：</b> dsh 的两种写法都合法
    /// （<see cref="GenerateOptions.System"/> 或消息列表首条 <see cref="SystemMessage"/>），
    /// 但 <see cref="GenerateOptions.System"/> 的文档明确写着它服务的是"一次性调用方"，
    /// 而循环装配出来的请求走另一条。本桥的调用方正是**一次性调用方**，走这条路语义更准。
    /// </para>
    /// <para>
    /// <b>三处都给就抛，不排优先级。</b> 排优先级看起来更友好，但它会让"我明明设了
    /// Instructions 却不生效"变成一次静默覆盖——而调用方唯一的线索是模型行为变了。
    /// </para>
    /// </remarks>
    private static string? ResolveSystemPrompt(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options,
        DshChatClientOptions clientOptions,
        out List<ChatMessage> rest)
    {
        rest = [];
        List<string>? systemTexts = null;
        var sawNonSystem = false;

        foreach (var message in messages)
        {
            ArgumentNullException.ThrowIfNull(message, nameof(messages));

            if (message.Role == ChatRole.System)
            {
                if (sawNonSystem)
                {
                    throw new DshChatClientException(
                        "a system message appeared after a non-system message; a dsh request "
                        + "carries its system prompt in one slot that always precedes the "
                        + "message list, so this ordering cannot be preserved",
                        DshChatClientErrorCodes.AmbiguousSystemPrompt);
                }

                systemTexts ??= [];
                systemTexts.Add(ReadText(message, "system"));
                continue;
            }

            sawNonSystem = true;
            rest.Add(message);
        }

        var fromMessages = systemTexts is null ? null : string.Join("\n\n", systemTexts);
        var fromInstructions = NullIfBlank(options?.Instructions);

        if (fromMessages is not null && fromInstructions is not null)
        {
            throw new DshChatClientException(
                "the system prompt was supplied twice: as system-role message(s) and as "
                + "ChatOptions.Instructions; a dsh request has exactly one system slot and "
                + "silently preferring one would hide the other",
                DshChatClientErrorCodes.AmbiguousSystemPrompt);
        }

        return fromInstructions ?? fromMessages ?? NullIfBlank(clientOptions.System);
    }

    private static string ReadText(ChatMessage message, string role)
    {
        var texts = new List<string>();
        foreach (var content in message.Contents)
        {
            if (content is not TextContent text)
            {
                throw DshChatClientException.For(
                    $"a '{role}' message carries unsupported content",
                    DshChatClientErrorCodes.UnsupportedContent,
                    content.GetType().Name,
                    $"dsh 的系统提示词槽位只承载文本，{content.GetType().Name} 无法进入它");
            }

            texts.Add(text.Text);
        }

        return string.Join(string.Empty, texts);
    }

    private static IRequestMessage ProjectMessage(ChatMessage message, string provider, string model)
    {
        if (message.Role == ChatRole.Tool)
        {
            return ProjectToolResult(message);
        }

        var blocks = ProjectContents(message.Contents, message.Role);

        if (message.Role == ChatRole.Assistant)
        {
            // 来源固定成"这条客户端绑定的路由"。重放状态是 null：本层手里没有
            // 适配器私有的原始响应，编一个会让下游以为可以重放。
            return new AssistantMessage(
                Messages.NewMessageId(),
                blocks,
                new ModelMessageSource(provider, model));
        }

        if (message.Role == ChatRole.User)
        {
            // 用户消息用 RequestUserInput：这批消息在 dsh 的日志里没有身份，
            // 它们属于调用方的历史。给它一个持久身份是凭空造一个"日志里能查到"的承诺。
            return new RequestUserInput(blocks);
        }

        throw DshChatClientException.For(
            "a message role is not representable",
            DshChatClientErrorCodes.UnsupportedRequest,
            message.Role.Value,
            "dsh 的消息角色只有 system / developer / user / assistant / tool");
    }

    private static ToolResultMessage ProjectToolResult(ChatMessage message)
    {
        FunctionResultContent? result = null;
        foreach (var content in message.Contents)
        {
            if (content is not FunctionResultContent candidate)
            {
                throw DshChatClientException.For(
                    "a 'tool' message carries non-result content",
                    DshChatClientErrorCodes.UnsupportedContent,
                    content.GetType().Name,
                    "dsh 的工具消息只承载一次工具调用的结果，一个 id 对一条结果");
            }

            if (result is not null)
            {
                throw DshChatClientException.For(
                    "a 'tool' message carries more than one result",
                    DshChatClientErrorCodes.UnsupportedRequest,
                    nameof(ChatMessage),
                    "dsh 用 ToolMessageSource 的单个 CallId 关联结果，一条消息回答不了两次调用");
            }

            result = candidate;
        }

        if (result is null)
        {
            throw new DshChatClientException(
                "a 'tool' message carries no FunctionResultContent; dsh would have no call id "
                + "to associate the message with",
                DshChatClientErrorCodes.UnsupportedRequest);
        }

        var isError = result.Exception is not null;
        var text = isError
            ? result.Exception!.Message
            : RenderResult(result.Result);

        return Messages.CreateToolResultMessage(
            new ToolCallId(result.CallId),
            [new TextBlock(text)],
            isError);
    }

    private static string RenderResult(object? result) => result switch
    {
        null => string.Empty,
        string text => text,
        // 非字符串结果按 JSON 落文本：dsh 的工具结果块是文本，而 ToString() 会给出
        // 一个类型名或调试表示——那会让模型读到 "System.Collections.Generic.List`1[...]"
        // 这种东西，而且没有任何一层会报错。
        _ => DshChatClientJson.Write(result, "tool result"),
    };

    private static IReadOnlyList<ContentBlock> ProjectContents(IList<AIContent> contents, ChatRole role)
    {
        var blocks = new List<ContentBlock>(contents.Count);
        foreach (var content in contents)
        {
            switch (content)
            {
                case TextContent text:
                    blocks.Add(new TextBlock(text.Text));
                    break;

                case TextReasoningContent reasoning:
                    blocks.Add(new ReasoningBlock(reasoning.Text ?? string.Empty));
                    break;

                case FunctionCallContent call:
                    blocks.Add(ProjectToolCall(call));
                    break;

                default:
                    throw DshChatClientException.For(
                        $"a '{role.Value}' message carries unsupported content",
                        DshChatClientErrorCodes.UnsupportedContent,
                        content.GetType().Name,
                        "dsh 的内容块只有 text / reasoning / image / file / tool-call / "
                        + "tool-addition / tool-removal；图片与文件需要附件服务持有的引用，"
                        + "从字节造不出合法的块（见 C083）");
            }
        }

        return blocks;
    }

    private static ToolCallBlock ProjectToolCall(FunctionCallContent call)
    {
        if (string.IsNullOrEmpty(call.CallId))
        {
            throw new DshChatClientException(
                "a FunctionCallContent has an empty CallId; dsh associates the tool result "
                + "with the call by id, so an empty id makes the result unattachable",
                DshChatClientErrorCodes.InvalidToolCall);
        }

        if (string.IsNullOrEmpty(call.Name))
        {
            throw new DshChatClientException(
                $"a FunctionCallContent ('{call.CallId}') has an empty Name; dsh would serialize "
                + "a tool call that no provider can resolve to a declared tool",
                DshChatClientErrorCodes.InvalidToolCall);
        }

        return new ToolCallBlock(
            new ToolCallId(call.CallId),
            call.Name,
            RenderArguments(call));
    }

    /// <summary>把工具调用参数还原成 dsh 要求的"原始 JSON 字符串"。</summary>
    /// <param name="call">工具调用内容。</param>
    /// <returns>JSON 文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>优先取增量原文。</b> 由本仓投影出来的 <see cref="FunctionCallContent"/> 的
    /// <see cref="FunctionCallContent.Arguments"/> 是**空**的，真正的字节在
    /// <c>dsh.argumentsDelta</c> 里（见 <see cref="ChatResponseProjection"/>）。
    /// 先看它，往返才能做到逐字节不变——重新把字典序列化一遍会改掉键序与数字写法。
    /// </para>
    /// <para>
    /// 参数为 <see langword="null"/> 且没有增量原文时给 <c>"{}"</c>：一个无参工具在 dsh 里
    /// 的参数就是空对象。给空串会让适配器把"空"当成"缺字段"。
    /// </para>
    /// </remarks>
    private static string RenderArguments(FunctionCallContent call)
    {
        if (call.Arguments is null)
        {
            return call.AdditionalProperties is { } properties
                   && properties.TryGetValue(ArgumentDeltaKey, out var delta)
                   && delta is string raw
                ? raw
                : "{}";
        }

        return DshChatClientJson.Write(call.Arguments, "tool-call arguments");
    }

    private const string ArgumentDeltaKey = "dsh.argumentsDelta";

    private static IReadOnlyList<ToolSchema>? ProjectTools(IList<AITool>? tools)
    {
        if (tools is null || tools.Count == 0)
        {
            return null;
        }

        var schemas = new List<ToolSchema>(tools.Count);
        foreach (var tool in tools)
        {
            if (tool is not AIFunctionDeclaration declaration)
            {
                throw DshChatClientException.For(
                    "a tool is not representable",
                    DshChatClientErrorCodes.UnsupportedTool,
                    tool.GetType().Name,
                    $"dsh 的请求只承载可声明的函数（{nameof(AIFunctionDeclaration)}）；"
                    + "托管工具与内建工具在 dsh 的词汇里没有位置");
            }

            if (string.IsNullOrEmpty(declaration.Name))
            {
                throw new DshChatClientException(
                    "an AIFunctionDeclaration has an empty Name; dsh keys the tool history and "
                    + "the removal blocks by name",
                    DshChatClientErrorCodes.UnsupportedTool);
            }

            schemas.Add(new ToolSchema(
                declaration.Name,
                declaration.Description ?? string.Empty,
                ReadSchema(declaration)));
        }

        return schemas;
    }

    /// <summary>把工具声明的 JSON Schema 读成 dsh 的配置容器形状。</summary>
    /// <param name="declaration">工具声明。</param>
    /// <returns>参数对象。</returns>
    /// <remarks>
    /// <para>
    /// <b>只搬形状，不解释内容。</b> dsh 的 <see cref="ToolSchema.Parameters"/> 是
    /// <see cref="IReadOnlyDictionary{TKey,TValue}"/>（与配置容器一致，`C042`），
    /// 而 M.E.AI 给的是 <see cref="JsonElement"/>。这里做一次结构化搬运：
    /// object→字典、array→列表、其余按原语。
    /// </para>
    /// <para>
    /// 根不是 object 时抛错。JSON Schema 允许 <c>true</c>/<c>false</c> 作为整个 schema，
    /// 但 dsh 的 <see cref="ToolSchema.Parameters"/> 要求一个对象——把一个布尔塞进字典位置
    /// 会让下游读 schema 的适配器在很远的地方失败。
    /// </para>
    /// </remarks>
    private static IReadOnlyDictionary<string, object?> ReadSchema(AIFunctionDeclaration declaration)
    {
        var schema = declaration.JsonSchema;
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw DshChatClientException.For(
                $"tool '{declaration.Name}' has an unusable schema",
                DshChatClientErrorCodes.InvalidToolSchema,
                nameof(AIFunctionDeclaration.JsonSchema),
                $"根必须是 JSON object，实际是 {schema.ValueKind}");
        }

        return ReadObject(schema);
    }

    private static Dictionary<string, object?> ReadObject(JsonElement element)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            result[property.Name] = ReadValue(property.Value);
        }

        return result;
    }

    private static object? ReadValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ReadObject(element),
        JsonValueKind.Array => ReadArray(element),
        JsonValueKind.String => element.GetString(),
        // 数字保持原始文本形状：`1.0` 与 `1` 在 JSON Schema 里是不同的写法，
        // 走 double 再回来会把 `1` 变成 `1`、`1.0` 变成 `1`——schema 是给模型读的，
        // 不是给我们算的，所以不做任何归一化。
        JsonValueKind.Number => ReadNumber(element),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => throw new DshChatClientException(
            $"unsupported JSON value kind {element.ValueKind} in a tool schema",
            DshChatClientErrorCodes.InvalidToolSchema),
    };

    private static object ReadNumber(JsonElement element) =>
        element.TryGetInt64(out var integer) ? integer : element.GetDouble();

    private static List<object?> ReadArray(JsonElement element)
    {
        var result = new List<object?>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            result.Add(ReadValue(item));
        }

        return result;
    }

    /// <summary>M.E.AI 的推理强度 → dsh 的适配器自有取值。</summary>
    /// <param name="reasoning">M.E.AI 推理选项。</param>
    /// <returns>推理强度标识；未指定时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>这里产出的拼写是 M.E.AI 的，不是任何 provider 的。</b>
    /// dsh 的 <see cref="ReasoningEffortId"/> 由各适配器自己声明取值，
    /// 所以本层给什么都有可能被 <c>LlmRuntime</c> 以
    /// <c>UnsupportedReasoningEffort</c> 拒掉——<b>那个拒绝才是正确的结局</b>：
    /// 本层猜一个"deepseek 大概认 high"的映射，会让调用方以为自己拿到了想要的档位，
    /// 而实际拿到的是别的（或没有）。
    /// </remarks>
    private static ReasoningEffortId? ProjectReasoningEffort(ReasoningOptions? reasoning) =>
        reasoning?.Effort switch
        {
            null => null,
            ReasoningEffort.None => new ReasoningEffortId("none"),
            ReasoningEffort.Low => new ReasoningEffortId("low"),
            ReasoningEffort.Medium => new ReasoningEffortId("medium"),
            ReasoningEffort.High => new ReasoningEffortId("high"),
            ReasoningEffort.ExtraHigh => new ReasoningEffortId("extra-high"),
            var other => throw new DshChatClientException(
                $"M.E.AI ReasoningEffort value '{other}' has no label this layer knows; "
                + "add it explicitly rather than letting it fall through to a guess",
                DshChatClientErrorCodes.UnsupportedOption),
        };

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
