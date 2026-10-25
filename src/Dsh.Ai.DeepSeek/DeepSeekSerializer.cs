namespace Dsh.Ai.DeepSeek;

using System.Text.Json;

/// <summary>把系统快照、工具变更与会话轮次映射成 Messages 请求（上游 <c>serialize.ts</c>，169 行）。</summary>
/// <remarks>
/// <para>
/// <b>这是判据④的主战场。</b> 一条配置能不能产出同一份请求，取决于这里的四件事：
/// <c>max_tokens</c> 的三档选择、推理强度的推导与拒绝、<c>thinking</c>/<c>output_config</c>
/// 的成对出现、系统提示词的两源拼接。它们都不是"顺手写的默认值"，
/// 每一条在上游都有一句注释说明为什么不能换个写法。
/// </para>
/// <para>
/// <b>本仓在这一批对图片显式拒绝。</b> 上游从"已准备的请求图片"映射里取版本，取不到就
/// <c>INVALID_REQUEST</c>；本仓没有附件服务，那张映射永远是空的，于是每条带图请求
/// 都会以同一个码失败——**这是正确结局，不是待修的 bug**。
/// 图片与 Files API 是一整块（<c>file-store</c> / <c>files-api</c> / <c>upload-index</c> /
/// <c>images</c> / <c>image-tokens</c> / <c>request-pricing</c> / <c>request-files</c>，1,586 行），
/// 依赖 `Dsh.Attachment` 与 `Dsh.Fs`（与 <c>C083</c> 同一个缺口）。
/// </para>
/// </remarks>
public static class DeepSeekSerializer
{
    /// <summary>序列化一条完整请求。</summary>
    /// <param name="options">provider 中立的请求。</param>
    /// <param name="connection">已验证的缺省值与思考策略。</param>
    /// <param name="history">带完整系统快照的请求历史；持久消息本身不变。</param>
    /// <param name="onReplayDegrade">被丢弃的原生重放元数据的诊断。</param>
    /// <returns>Messages API 的 JSON 体。</returns>
    /// <exception cref="LlmError">
    /// 请求里有无法表达的内容（<see cref="DeepSeekErrorCodes.UnsupportedContent"/>）、
    /// 本身不合法（<see cref="DeepSeekErrorCodes.InvalidRequest"/>），
    /// 或推理强度不受支持（<see cref="DeepSeekErrorCodes.UnsupportedReasoningEffort"/>）。
    /// </exception>
    public static DeepSeekWireRequest Serialize(
        GenerateOptions options,
        DeepSeekConnectionOptions connection,
        IReadOnlyList<IRequestMessage> history,
        Action<string>? onReplayDegrade = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(history);

        var model = FindModel(connection, options.Model);
        var inHistory = model?.SystemPromptUpdate == SystemPromptUpdate.InHistory;

        var messages = new List<Builder>();
        var systemUpdates = new List<Builder>();
        string? historySystem = null;

        void FlushSystemUpdates()
        {
            if (systemUpdates.Count == 0)
            {
                return;
            }

            // Messages 把同一个系统更新放在那条 user/工具结果轮次之后、下一条 assistant 之前。
            // 没有"前一条 user"就意味着这条更新无处安放——宿主承认排在用户输入之前，
            // 而端点不承认，于是只能拒。
            if (messages.Count == 0 || !string.Equals(messages[^1].Role, MessageRoles.User, StringComparison.Ordinal))
            {
                throw Unsupported("system update without a preceding user or tool-result turn");
            }

            messages.AddRange(systemUpdates);
            systemUpdates.Clear();
        }

        foreach (var message in history)
        {
            if (string.Equals(message.Role, MessageRoles.Developer, StringComparison.Ordinal))
            {
                // developer 消息由 `LlmRuntime` 事先按这条路由投影过；这里只做形状转换。
                var content = DeveloperBlocks(message.Content);
                if (content.Count > 0)
                {
                    systemUpdates.Add(new Builder("system", content));
                }

                continue;
            }

            if (HasToolChange(message.Content))
            {
                throw Unsupported("tool-change blocks outside developer messages");
            }

            if (string.Equals(message.Role, MessageRoles.System, StringComparison.Ordinal))
            {
                var text = SystemText(message.Content);
                if (inHistory && messages.Count > 0)
                {
                    // 端点读任意位置的最新 system 消息，但空的那一条不表达任何东西，
                    // 而把它发出去会让端点把"有效系统提示词"更新成空串。
                    if (text.Length == 0)
                    {
                        throw Unsupported("empty in-history system update");
                    }

                    systemUpdates.Add(new Builder("system", [new DeepSeekWireText(text)]));
                }
                else
                {
                    // 多条前置 system 消息时后者覆盖前者——上游是赋值，不是拼接。
                    historySystem = text;
                }

                continue;
            }

            List<DeepSeekWireBlock> blocks;
            if (string.Equals(message.Role, MessageRoles.Assistant, StringComparison.Ordinal))
            {
                blocks = AssistantBlocks(message, options.Model, onReplayDegrade);
            }
            else if (string.Equals(message.Role, MessageRoles.Tool, StringComparison.Ordinal))
            {
                blocks = [BuildToolResult(message)];
            }
            else
            {
                blocks = [.. Input(message.Content)];
            }

            // 空文本块被跳过之后可能出现"整条消息什么都不剩"。用户与助手消息此时整条省掉；
            // 工具结果不会（它至少有一个 tool_result 块，而块里允许空内容）。
            if ((string.Equals(message.Role, MessageRoles.User, StringComparison.Ordinal)
                    || string.Equals(message.Role, MessageRoles.Assistant, StringComparison.Ordinal))
                && blocks.Count == 0)
            {
                continue;
            }

            if (string.Equals(message.Role, MessageRoles.Assistant, StringComparison.Ordinal))
            {
                FlushSystemUpdates();
            }

            var wireRole = string.Equals(message.Role, MessageRoles.Tool, StringComparison.Ordinal)
                ? MessageRoles.User
                : message.Role;

            if (messages.Count > 0 && string.Equals(messages[^1].Role, wireRole, StringComparison.Ordinal))
            {
                messages[^1].Content.AddRange(blocks);
            }
            else
            {
                messages.Add(new Builder(wireRole, blocks));
            }
        }

        FlushSystemUpdates();
        ValidateToolPairing(messages);

        var effort = ResolveEffort(options, connection);
        var system = JoinSystem(options.System, historySystem);

        return new DeepSeekWireRequest
        {
            Model = options.Model,
            MaxTokens = options.MaxTokens ?? model?.MaxTokens ?? connection.MaxTokens,
            Messages = [.. messages.Select(message => new DeepSeekWireMessage(message.Role, message.Content))],
            System = system,
            ThinkingEnabled = !string.Equals(effort, DeepSeekReasoningEfforts.Off, StringComparison.Ordinal),
            OutputEffort = string.Equals(effort, DeepSeekReasoningEfforts.Off, StringComparison.Ordinal) ? null : effort,
            Temperature = options.Temperature,
            StopSequences = options.Stop is null ? null : new List<string>(options.Stop),
            Tools = options.Tools is null ? null : new List<ToolSchema>(options.Tools),
        };
    }

    /// <summary>把历史里那条工具调用参数解析成可写进 wire 的对象。</summary>
    /// <param name="raw">持久化的原始参数 JSON 文本。</param>
    /// <returns>已脱离文档的对象；解析失败或不是对象时返回 <see langword="default"/>（写 <c>{}</c>）。</returns>
    /// <remarks>
    /// <para>
    /// <b>解析失败用空对象而不是拒绝整条历史。</b> 上游的注释把这条规则的两半分得很清楚：
    /// "历史参数如果 Messages 表达不了，用空 input；**持久内容保持不变**"。
    /// 会走到这里的真实情形只有"这一轮被截断了"——那段参数就是半个 JSON。
    /// 拒绝它等于让一次截断把整段会话变成不可继续；用空 input 则让模型看到
    /// "我调用过这个工具、参数不详"，而这恰好是事实。
    /// </para>
    /// <para>
    /// <b>非对象（数组、标量、<c>null</c>）也算不可表达。</b> 协议要求 <c>input</c> 是对象；
    /// 把 <c>[1,2]</c> 原样塞进去会让端点按参数校验失败，而失败信息指向的是
    /// "<c>input</c> 不是对象"，与真正的原因（历史里存了个数组）隔了一层。
    /// </para>
    /// </remarks>
    private static JsonElement ToolInput(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement.Clone();
            return root.ValueKind == JsonValueKind.Object ? root : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static List<DeepSeekWireBlock> AssistantBlocks(
        IRequestMessage message,
        string model,
        Action<string>? onReplayDegrade)
    {
        var replay = DeepSeekReplay.ReadReplay(message, model, onReplayDegrade);
        var result = new List<DeepSeekWireBlock>(message.Content.Count);
        for (var index = 0; index < message.Content.Count; index++)
        {
            switch (message.Content[index])
            {
                case TextBlock text:
                    if (text.Text.Length > 0)
                    {
                        result.Add(new DeepSeekWireText(text.Text));
                    }

                    break;

                case ReasoningBlock reasoning:
                    // 只有下标对得上时才带签名：`validateReplay` 已经保证了下标对齐，
                    // 但跨模型的信封会整个返回 null，于是签名一并缺席。
                    result.Add(new DeepSeekWireThinking(reasoning.Text, replay?[index].Signature));
                    break;

                case ToolCallBlock call:
                    result.Add(new DeepSeekWireToolUse(call.Id.Value, call.Name, ToolInput(call.Arguments)));
                    break;

                default:
                    throw Unsupported($"assistant content {message.Content[index].Type}");
            }
        }

        return result;
    }

    private static DeepSeekWireToolResult BuildToolResult(IRequestMessage message)
    {
        if (message is not ToolResultMessage tool)
        {
            throw Unsupported("tool-role message without a tool call identity");
        }

        return new DeepSeekWireToolResult(tool.ToolCallId.Value, Input(message.Content), tool.IsError);
    }

    private static List<DeepSeekWireInput> Input(IReadOnlyList<ContentBlock> blocks)
    {
        var result = new List<DeepSeekWireInput>(blocks.Count);
        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];
            switch (block)
            {
                case TextBlock text:
                    // 空串跳过：上游用 `block.text ? [..] : []`，JS 里空串是 falsy。
                    if (text.Text.Length > 0)
                    {
                        result.Add(new DeepSeekWireText(text.Text));
                    }

                    break;

                // 用户与工具结果里的推理块、工具调用块被丢弃：它们不是"用户说的内容"，
                // 而这条协议没有给它们位置。
                case ReasoningBlock or ToolCallBlock:
                    break;

                case ImageBlock:
                    // 上游在这一步去"已准备的请求图片"映射里取版本，取不到就拒。
                    // 本仓那张映射永远为空（没有附件服务），所以带图请求在这里失败。
                    throw new LlmError(
                        "DeepSeek Messages request image is missing: no attachment service is "
                        + "available to prepare request images for this build",
                        DeepSeekErrorCodes.InvalidRequest);

                default:
                    throw Unsupported($"user/tool-result content {block.Type}");
            }
        }

        return result;
    }

    private static List<DeepSeekWireBlock> DeveloperBlocks(IReadOnlyList<ContentBlock> blocks)
    {
        var result = new List<DeepSeekWireBlock>(blocks.Count);
        for (var index = 0; index < blocks.Count; index++)
        {
            switch (blocks[index])
            {
                case TextBlock text:
                    if (text.Text.Length > 0)
                    {
                        result.Add(new DeepSeekWireText(text.Text));
                    }

                    break;

                case ToolAdditionBlock addition:
                    result.Add(new DeepSeekWireToolChange(true, addition.ToolName));
                    break;

                case ToolRemovalBlock removal:
                    result.Add(new DeepSeekWireToolChange(false, removal.ToolName));
                    break;

                default:
                    throw Unsupported($"developer content {blocks[index].Type}");
            }
        }

        return result;
    }

    private static string SystemText(IReadOnlyList<ContentBlock> blocks)
    {
        for (var index = 0; index < blocks.Count; index++)
        {
            if (blocks[index] is not TextBlock)
            {
                throw Unsupported("non-text system message");
            }
        }

        // 上游是 `texts.map(...).join('')`：**无分隔符**拼接。系统提示词的分段是宿主的
        // 渲染细节，而这条协议只有一个字符串槽位，所以中间不能凭空加换行。
        var builder = new System.Text.StringBuilder();
        for (var index = 0; index < blocks.Count; index++)
        {
            builder.Append(((TextBlock)blocks[index]).Text);
        }

        return builder.ToString();
    }

    private static bool HasToolChange(IReadOnlyList<ContentBlock> blocks)
    {
        for (var index = 0; index < blocks.Count; index++)
        {
            if (blocks[index] is ToolAdditionBlock or ToolRemovalBlock)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>推导本次请求的推理强度并按端点能力拒绝。</summary>
    /// <param name="options">请求。</param>
    /// <param name="connection">连接事实。</param>
    /// <returns>四档之一。</returns>
    /// <exception cref="LlmError">取值不在四档里，或"思考关闭"却要求了非 <c>off</c> 的档。</exception>
    /// <remarks>
    /// <para>
    /// 推导顺序照抄上游：请求 → 配置 → （思考明确关闭则 <c>off</c>，否则 <c>high</c>）。
    /// </para>
    /// <para>
    /// <b>两种拒绝都必须存在，而且必须带同一个码。</b> 第一种（拼写不认识）拦住的是
    /// <c>N010</c> 那条：M.E.AI 的 <c>medium</c>/<c>extra-high</c> 不许被"就近映射"成
    /// <c>high</c>。第二种（显式关闭思考却要了 <c>low</c>）拦住的是一个自相矛盾的请求——
    /// 端点会接受它并忽略强度，于是用户以为自己调了强度而实际没有。
    /// </para>
    /// <para>
    /// <b>空的 <see cref="ReasoningEffortId"/> 按"未设置"处理。</b> 上游的字符串联合
    /// 表达不出空串；本仓的 <see cref="ReasoningEffortId"/> 能。把它当成未设置，
    /// 比把它当成"未知强度"进而拒绝更贴近上游——后者会让一个
    /// <c>default(ReasoningEffortId)</c> 把整条请求打死。
    /// </para>
    /// </remarks>
    private static string ResolveEffort(GenerateOptions options, DeepSeekConnectionOptions connection)
    {
        var requested = options.ReasoningEffort is { IsEmpty: false } id ? id.Value : null;
        var effort = requested
            ?? (connection.Defaults.ReasoningEffort is { IsEmpty: false } configured ? configured.Value : null)
            ?? (connection.Defaults.Thinking == DeepSeekThinkingMode.Disabled
                ? DeepSeekReasoningEfforts.Off
                : DeepSeekReasoningEfforts.High);

        var known = effort is DeepSeekReasoningEfforts.Off
            or DeepSeekReasoningEfforts.Low
            or DeepSeekReasoningEfforts.High
            or DeepSeekReasoningEfforts.Max;
        if (!known)
        {
            throw new LlmError(
                $"DeepSeek Messages does not support reasoning effort {effort}",
                DeepSeekErrorCodes.UnsupportedReasoningEffort);
        }

        if (connection.Defaults.Thinking == DeepSeekThinkingMode.Disabled
            && !string.Equals(effort, DeepSeekReasoningEfforts.Off, StringComparison.Ordinal))
        {
            throw new LlmError(
                $"DeepSeek Messages does not support reasoning effort {effort}",
                DeepSeekErrorCodes.UnsupportedReasoningEffort);
        }

        return effort;
    }

    private static string? JoinSystem(string? optionSystem, string? historySystem)
    {
        // `[options.system, historySystem].filter(Boolean).join('\n\n')`：
        // 空串与 undefined 一起被滤掉，非空的两段用**空行**分隔。
        // 用空行而不是单换行，是因为两段各自可能是多行提示词，
        // 单换行会让第二段看起来是第一段的续行。
        var parts = new List<string>(2);
        if (!string.IsNullOrEmpty(optionSystem))
        {
            parts.Add(optionSystem);
        }

        if (!string.IsNullOrEmpty(historySystem))
        {
            parts.Add(historySystem);
        }

        var joined = string.Join("\n\n", parts);
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>校验工具调用与结果的配对，并把工具结果提到同一条 user 消息的最前面。</summary>
    /// <param name="messages">已装配的消息。</param>
    /// <exception cref="LlmError">重复调用 id、结果无对应调用、调用没有立即结果、历史以未解析的调用结束。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么必须提到最前：</b> 一条 user 消息里既有工具结果又有新的用户文本时，
    /// 端点要求结果紧跟在它回答的那条 assistant 消息之后。放在文本之后会让
    /// "文本看起来是回复这条结果"——模型读到的因果顺序被调换了。
    /// </para>
    /// <para>
    /// <b><c>pending</c> 在每条 assistant 消息处**重新赋值**而不是累加。</b>
    /// 于是"上一轮的调用没被回答"这件事会在下一条 assistant 出现时被悄悄忘掉——
    /// 但它忘不掉：任何 user 消息在 <c>pending</c> 非空时就已经抛了。
    /// 这个"看起来多余的重置"是上游原样，本仓照抄。
    /// </para>
    /// </remarks>
    private static void ValidateToolPairing(List<Builder> messages)
    {
        var pending = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < messages.Count; index++)
        {
            var message = messages[index];
            if (string.Equals(message.Role, MessageRoles.Assistant, StringComparison.Ordinal))
            {
                var calls = new List<string>();
                for (var block = 0; block < message.Content.Count; block++)
                {
                    if (message.Content[block] is DeepSeekWireToolUse use)
                    {
                        calls.Add(use.Id);
                    }
                }

                pending = new HashSet<string>(calls, StringComparer.Ordinal);
                if (pending.Count != calls.Count)
                {
                    throw new LlmError("DeepSeek Messages duplicate tool call id", DeepSeekErrorCodes.InvalidRequest);
                }
            }
            else if (string.Equals(message.Role, MessageRoles.User, StringComparison.Ordinal))
            {
                var results = new List<DeepSeekWireBlock>();
                var others = new List<DeepSeekWireBlock>(message.Content.Count);
                for (var block = 0; block < message.Content.Count; block++)
                {
                    if (message.Content[block] is DeepSeekWireToolResult result)
                    {
                        if (!pending.Remove(result.ToolUseId))
                        {
                            throw new LlmError(
                                "DeepSeek Messages tool result has no matching call",
                                DeepSeekErrorCodes.InvalidRequest);
                        }

                        results.Add(result);
                    }
                    else
                    {
                        others.Add(message.Content[block]);
                    }
                }

                if (pending.Count > 0)
                {
                    throw new LlmError(
                        "DeepSeek Messages tool calls need immediate results",
                        DeepSeekErrorCodes.InvalidRequest);
                }

                message.Content.Clear();
                message.Content.AddRange(results);
                message.Content.AddRange(others);
            }
        }

        if (pending.Count > 0)
        {
            throw new LlmError(
                "DeepSeek Messages history ends with unresolved tools",
                DeepSeekErrorCodes.InvalidRequest);
        }
    }

    private static DeepSeekCatalogModel? FindModel(DeepSeekConnectionOptions connection, string model)
    {
        for (var index = 0; index < connection.Models.Count; index++)
        {
            if (string.Equals(connection.Models[index].Id, model, StringComparison.Ordinal))
            {
                return connection.Models[index];
            }
        }

        return null;
    }

    private static LlmError Unsupported(string type) =>
        new($"DeepSeek Messages cannot represent {type}", DeepSeekErrorCodes.UnsupportedContent);

    /// <summary>装配期的可变消息；只在序列化函数内部使用。</summary>
    private sealed class Builder(string role, List<DeepSeekWireBlock> content)
    {
        public string Role { get; } = role;

        public List<DeepSeekWireBlock> Content { get; } = content;
    }
}
