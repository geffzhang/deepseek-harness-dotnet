namespace Dsh.Ai.DeepSeek;

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

/// <summary>把 Messages 事件翻译成 harness 流协议，同时保住块序与累计用量（上游 <c>translate.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>线上下标与本地下标是两个东西。</b> provider 给的 <c>index</c> 只保证"同一条流内不重复"，
/// 而 harness 的块下标必须是"首次出现的顺序"——因为装配器按下标顺序拼块。
/// 于是一条 <c>index: 7</c> 之后跟着 <c>index: 2</c> 的流，本地下标是 0 与 1。
/// 把两者混起来用的症状是块顺序错乱，而内容一个字都不少，于是没有任何断言会红。
/// </para>
/// <para>
/// <b>累计与增量同时维护。</b> 每个块既保存拼好的全文（供 <c>block-end</c> 携带完整块），
/// 又逐段发出 delta。只发 delta 会让"装配器收到的块"与"翻译器认为的块"分成两份真源。
/// </para>
/// </remarks>
public static class DeepSeekTranslator
{
    /// <summary>把解码后的 SSE 数据翻译成 harness 流协议。</summary>
    /// <param name="events">已分帧、已解码的 provider 事件，按到达顺序。</param>
    /// <param name="model">请求的模型 id，写进持久重放状态。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>若干块、恰好一条终态用量、恰好一条终态 finish。</returns>
    /// <exception cref="LlmError">
    /// 协议被违反（<see cref="DeepSeekErrorCodes.MalformedResponse"/>）、
    /// 出现了无法表达的响应块（<see cref="DeepSeekErrorCodes.UnsupportedContent"/>）、
    /// 一个块都没有（<see cref="LlmErrorCodes.EmptyResponse"/>），
    /// 或流在 <c>message_stop</c> 之前结束（<see cref="DeepSeekErrorCodes.StreamClosed"/>）。
    /// </exception>
    public static async IAsyncEnumerable<StreamChunk> TranslateAsync(
        IAsyncEnumerable<JsonElement> events,
        string model,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(model);

        var byWireIndex = new Dictionary<int, Block>();
        var ordered = new List<Block>();
        var usage = new UsageState();
        var started = false;
        FinishReason? reason = null;

        await foreach (var node in events.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            var type = node.GetProperty("type").GetString()!;

            if (string.Equals(type, "message_start", StringComparison.Ordinal))
            {
                if (started)
                {
                    throw Malformed("duplicate message_start");
                }

                if (!node.TryGetProperty("message", out var message))
                {
                    throw ExpectedObject();
                }

                UpdateUsage(usage, message.TryGetProperty("usage", out var startUsage) ? startUsage : default);
                started = true;
                continue;
            }

            if (type is not ("content_block_start" or "content_block_delta" or "content_block_stop"
                or "message_delta" or "message_stop"))
            {
                // Anthropic 允许额外的事件类型；真正带内容的那几种在下面逐个校验。
                continue;
            }

            if (!started)
            {
                throw Malformed("event precedes message_start");
            }

            if (string.Equals(type, "content_block_start", StringComparison.Ordinal))
            {
                var wireIndex = IndexOf(node);
                if (byWireIndex.ContainsKey(wireIndex) || reason is not null)
                {
                    throw Malformed("block starts after settlement or repeats an index");
                }

                var block = StartBlock(node, ordered.Count);
                byWireIndex.Add(wireIndex, block);
                ordered.Add(block);
                yield return new BlockStartChunk(block.Index, block.Kind);
                if (block.Kind is ContentBlockTypes.Text)
                {
                    if (block.Text.Length > 0)
                    {
                        yield return new TextDeltaChunk(block.Index, block.Text.ToString());
                    }
                }
                else if (block.Kind is ContentBlockTypes.Reasoning)
                {
                    if (block.Text.Length > 0)
                    {
                        yield return new ReasoningDeltaChunk(block.Index, block.Text.ToString());
                    }
                }
                else
                {
                    // 工具调用块开始时要立刻发一条带 name 的空 delta：装配器靠它建块，
                    // 后续的 input_json_delta 只带参数增量、不带 name。
                    yield return new ToolCallDeltaChunk(block.Index, block.CallId, block.Name, string.Empty);
                }

                continue;
            }

            if (string.Equals(type, "content_block_delta", StringComparison.Ordinal))
            {
                var target = Resolve(byWireIndex, node);
                if (!node.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                {
                    throw ExpectedObject();
                }

                var deltaType = delta.TryGetProperty("type", out var deltaTypeElement)
                    && deltaTypeElement.ValueKind == JsonValueKind.String
                        ? deltaTypeElement.GetString()
                        : null;

                if (string.Equals(deltaType, "text_delta", StringComparison.Ordinal)
                    && target.Kind == ContentBlockTypes.Text)
                {
                    var text = RequireString(delta, "text");
                    target.Text.Append(text);
                    yield return new TextDeltaChunk(target.Index, text);
                }
                else if (string.Equals(deltaType, "thinking_delta", StringComparison.Ordinal)
                    && target.Kind == ContentBlockTypes.Reasoning)
                {
                    var text = RequireString(delta, "thinking");
                    target.Text.Append(text);
                    yield return new ReasoningDeltaChunk(target.Index, text);
                }
                else if (string.Equals(deltaType, "signature_delta", StringComparison.Ordinal)
                    && target.Kind == ContentBlockTypes.Reasoning)
                {
                    // 签名是逐段追加的：它**不**产出 chunk，只补进重放元数据。
                    target.Signature = string.Concat(target.Signature ?? string.Empty, RequireString(delta, "signature"));
                }
                else if (string.Equals(deltaType, "input_json_delta", StringComparison.Ordinal)
                    && target.Kind == ContentBlockTypes.ToolCall)
                {
                    var partial = RequireString(delta, "partial_json");
                    target.Json.Append(partial);
                    yield return new ToolCallDeltaChunk(target.Index, target.CallId, Name: null, partial);
                }
                else
                {
                    throw Malformed($"unsupported delta {deltaType ?? "undefined"} for {target.Kind}");
                }

                continue;
            }

            if (string.Equals(type, "content_block_stop", StringComparison.Ordinal))
            {
                var target = Resolve(byWireIndex, node);
                target.Closed = true;
                yield return new BlockEndChunk(target.Index, target.ToContentBlock());
                continue;
            }

            if (string.Equals(type, "message_delta", StringComparison.Ordinal))
            {
                if (!node.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                {
                    throw ExpectedObject();
                }

                if (delta.TryGetProperty("stop_reason", out var stopReasonElement)
                    && stopReasonElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    reason = StopReason(stopReasonElement);
                }

                if (node.TryGetProperty("usage", out var deltaUsage))
                {
                    UpdateUsage(usage, deltaUsage);
                }

                continue;
            }

            // message_stop
            if (reason is null || ordered.Exists(block => !block.Closed))
            {
                throw Malformed("message_stop without settled blocks and stop reason");
            }

            if (ordered.Count == 0 && reason is StopFinish)
            {
                throw new LlmError("DeepSeek Messages returned no content", LlmErrorCodes.EmptyResponse);
            }

            // 截断时工具 JSON 保持原样留在流里，由共享装配器统一剪掉；
            // 其余情况下一个拼不出来的工具参数说明这条流已经不可信。
            if (reason is not MaxTokensFinish)
            {
                foreach (var block in ordered)
                {
                    if (block.Kind != ContentBlockTypes.ToolCall)
                    {
                        continue;
                    }

                    JsonElement parsed;
                    try
                    {
                        using var document = JsonDocument.Parse(block.ArgumentText);
                        parsed = document.RootElement.Clone();
                    }
                    catch (JsonException)
                    {
                        throw Malformed("tool input is invalid JSON");
                    }

                    if (parsed.ValueKind != JsonValueKind.Object)
                    {
                        throw ExpectedObject();
                    }
                }
            }

            // 上游把缓存读写也加进总数：`totalTokens = input + output + cacheRead + cacheWrite`。
            // 这与 `TokenUsage` 里"各计数互斥"的约定是同一条规则的两次表达。
            var total = usage.Input + usage.Output + (usage.CacheRead ?? 0) + (usage.CacheWrite ?? 0);
            yield return new UsageChunk(new TokenUsage(
                usage.Input,
                usage.Output,
                total,
                usage.CacheRead,
                usage.CacheWrite));

            var replay = new DeepSeekReplayBlock[ordered.Count];
            for (var index = 0; index < ordered.Count; index++)
            {
                replay[index] = ordered[index].ToReplayBlock();
            }

            yield return new FinishChunk(reason, DeepSeekReplay.State(model, replay));
            yield break;
        }

        throw new LlmError(
            "DeepSeek Messages stream ended before message_stop",
            DeepSeekErrorCodes.StreamClosed);
    }

    private static Block Resolve(Dictionary<int, Block> blocks, JsonElement node)
    {
        var wireIndex = IndexOf(node);
        if (!blocks.TryGetValue(wireIndex, out var block) || block.Closed)
        {
            throw Malformed("delta/stop without an open block");
        }

        return block;
    }

    private static int IndexOf(JsonElement node)
    {
        if (!node.TryGetProperty("index", out var element)
            || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt64(out var value)
            || value < 0
            || value > 9_007_199_254_740_991L)
        {
            // `Number.isSafeInteger` 的上界：2^53 - 1。超过它之后 JS 的整数运算会失真，
            // 而上游用"是不是安全整数"来拒绝——这不是洁癖，而是防止一个
            // 9 后面跟 20 个零的下标在下游被两份实现读成两个不同的数。
            throw Malformed("invalid block index");
        }

        return (int)value;
    }

    private static Block StartBlock(JsonElement node, int index)
    {
        if (!node.TryGetProperty("content_block", out var native) || native.ValueKind != JsonValueKind.Object)
        {
            throw ExpectedObject();
        }

        var type = native.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;

        switch (type)
        {
            case "text":
            {
                var block = new Block(index, ContentBlockTypes.Text);
                block.Text.Append(RequireString(native, "text"));
                return block;
            }

            case "thinking":
            {
                var block = new Block(index, ContentBlockTypes.Reasoning);
                block.Text.Append(RequireString(native, "thinking"));
                block.Signature = native.TryGetProperty("signature", out var signature)
                    && signature.ValueKind != JsonValueKind.Undefined
                        ? RequireString(native, "signature")
                        : null;
                return block;
            }

            case "tool_use":
            {
                var id = RequireString(native, "id");
                var name = RequireString(native, "name");
                if (id.Length == 0 || name.Length == 0)
                {
                    throw Malformed("empty tool identity");
                }

                JsonElement input;
                if (!native.TryGetProperty("input", out input) || input.ValueKind != JsonValueKind.Object)
                {
                    throw ExpectedObject();
                }

                var block = new Block(index, ContentBlockTypes.ToolCall)
                {
                    CallId = new ToolCallId(id),
                    Name = name,
                };
                block.Arguments = input.GetRawText();
                return block;
            }

            default:
                throw new LlmError(
                    $"DeepSeek Messages does not support response block {type ?? "undefined"}",
                    DeepSeekErrorCodes.UnsupportedContent);
        }
    }

    private static FinishReason StopReason(JsonElement raw)
    {
        var text = raw.ValueKind == JsonValueKind.String ? raw.GetString() : null;
        return text switch
        {
            "end_turn" or "stop_sequence" => StopFinish.Instance,
            "tool_use" => ToolCallsFinish.Instance,
            "max_tokens" => MaxTokensFinish.Instance,
            _ => throw Malformed($"unsupported stop reason {text ?? "undefined"}"),
        };
    }

    private static void UpdateUsage(UsageState usage, JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw ExpectedObject();
        }

        Read("input_tokens", value => usage.Input = value);
        Read("output_tokens", value => usage.Output = value);
        Read("cache_read_input_tokens", value => usage.CacheRead = value);
        Read("cache_creation_input_tokens", value => usage.CacheWrite = value);

        void Read(string wire, Action<long> assign)
        {
            if (!raw.TryGetProperty(wire, out var element))
            {
                // 缺字段 = 不覆盖已有值。这是"累计"语义：message_start 给输入、
                // message_delta 给输出与缓存，后面的那次不会把前面的清零。
                return;
            }

            if (element.ValueKind != JsonValueKind.Number
                || !element.TryGetInt64(out var value)
                || value < 0
                || value > 9_007_199_254_740_991L)
            {
                throw Malformed($"invalid {wire}");
            }

            assign(value);
        }
    }

    private static string RequireString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            throw new LlmError(
                "DeepSeek Messages expected a string field",
                DeepSeekErrorCodes.MalformedResponse);
        }

        return element.GetString()!;
    }

    private static LlmError Malformed(string detail) =>
        new($"DeepSeek Messages stream: {detail}", DeepSeekErrorCodes.MalformedResponse);

    private static LlmError ExpectedObject() =>
        new("DeepSeek Messages expected a JSON object", DeepSeekErrorCodes.MalformedResponse);

    private sealed class UsageState
    {
        public long Input { get; set; }

        public long Output { get; set; }

        public long? CacheRead { get; set; }

        public long? CacheWrite { get; set; }
    }

    private sealed class Block(int index, string kind)
    {
        public int Index { get; } = index;

        public string Kind { get; } = kind;

        public StringBuilder Text { get; } = new();

        public StringBuilder Json { get; } = new();

        public ToolCallId CallId { get; init; }

        public string Name { get; init; } = string.Empty;

        /// <summary>起手参数（provider 在块开始时给的完整 input 的文本）。</summary>
        public string Arguments { get; set; } = "{}";

        public string? Signature { get; set; }

        public bool Closed { get; set; }

        /// <summary>块的最终参数文本：有增量就用增量拼出来的那份。</summary>
        /// <remarks>
        /// 上游是 <c>if (block.json.length &gt; 0) block.content.arguments = block.json</c>。
        /// 于是"一个 <c>input_json_delta</c> 都没发"的块保留块开始时的 <c>JSON.stringify(input)</c>，
        /// 而发了增量的块以增量为准——这两条在真实流量里都会出现（前者是空参数调用）。
        /// </remarks>
        public string ArgumentText => Json.Length > 0 ? Json.ToString() : Arguments;

        public ContentBlock ToContentBlock() => Kind switch
        {
            ContentBlockTypes.Text => new TextBlock(Text.ToString()),
            ContentBlockTypes.Reasoning => new ReasoningBlock(Text.ToString()),
            _ => new ToolCallBlock(CallId, Name, ArgumentText),
        };

        public DeepSeekReplayBlock ToReplayBlock() => new(Kind, Signature);
    }
}
