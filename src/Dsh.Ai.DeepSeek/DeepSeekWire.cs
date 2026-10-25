namespace Dsh.Ai.DeepSeek;

using System.Text;
using System.Text.Json;

/// <summary>DeepSeek 支持的那一部分 Messages 请求协议（上游 <c>wire-types.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一组类型是"线上形状的唯一真源"。</b> 序列化只负责填字段，
/// 写入器只负责按声明顺序吐字节；两处都不许"顺手多写一个字段"。
/// 判据④要的正是这件事：同一条配置必须产出同一份请求。
/// </para>
/// <para>
/// <b>为什么不直接 <c>JsonSerializer.Serialize</c> 一个记录树：</b>
/// 除 AOT 的理由（见 <see cref="ContainerJson"/>）之外，还有一条：上游是 JS 对象字面量，
/// <b>字段顺序就是字节顺序</b>。源生成的序列化器按属性声明顺序写出，虽然也能对上，
/// 但它同时会把所有 <see langword="null"/> 属性写成 <c>null</c>——
/// 而这里的缺省字段语义是**整个字段不出现**（<c>system</c>、<c>output_config</c>、
/// <c>temperature</c>、<c>stop_sequences</c>、<c>tools</c>、<c>signature</c>、
/// <c>is_error</c>、<c>defer_loading</c>）。多写一个 <c>"system": null</c>
/// 会让端点按"系统提示词为空"还是"没有系统提示词"做出不同的缓存行为。
/// </para>
/// </remarks>
public abstract record DeepSeekWireBlock;

/// <summary>用户消息与工具结果里可用的输入项：文本，或内联/文件引用的图片。</summary>
public abstract record DeepSeekWireInput : DeepSeekWireBlock;

/// <summary>一段文本。</summary>
/// <param name="Text">文本。</param>
public sealed record DeepSeekWireText(string Text) : DeepSeekWireInput;

/// <summary>内联 base64 图片。</summary>
/// <param name="MediaType">媒体类型。</param>
/// <param name="Data">base64 编码的字节。</param>
/// <remarks>本批不会产出它：图片在序列化入口就被拒。留着类型是为了让写入器的形状完整，也让缺口可见。</remarks>
public sealed record DeepSeekWireImageBase64(string MediaType, string Data) : DeepSeekWireInput;

/// <summary>Files API 引用图片。</summary>
/// <param name="FileId">provider 侧文件 id。</param>
public sealed record DeepSeekWireImageFile(string FileId) : DeepSeekWireInput;

/// <summary>按会话顺序激活或移除一个已声明的工具。</summary>
/// <param name="Addition">是激活（<see langword="true"/>）还是移除。</param>
/// <param name="ToolName">工具名。</param>
public sealed record DeepSeekWireToolChange(bool Addition, string ToolName) : DeepSeekWireBlock;

/// <summary>原生思考块，可选带签名。</summary>
/// <param name="Thinking">思考文本。</param>
/// <param name="Signature">provider 签发的签名；缺省表示不回放。</param>
public sealed record DeepSeekWireThinking(string Thinking, string? Signature = null) : DeepSeekWireBlock;

/// <summary>模型请求的一次工具调用。</summary>
/// <param name="Id">provider 签发的调用 id。</param>
/// <param name="Name">工具名。</param>
/// <param name="Input">
/// 已解析的参数对象。**<see cref="JsonValueKind.Undefined"/> 表示写 <c>{}</c>**——
/// 历史参数不可表达时上游用的就是空对象，而"持久内容不变"是那条规则的另一半：
/// 拒绝整条历史会让一次"参数里有个无法解析的尾巴"把整段会话变成不可发送。
/// </param>
public sealed record DeepSeekWireToolUse(string Id, string Name, JsonElement Input) : DeepSeekWireBlock;

/// <summary>一次工具调用的结果。</summary>
/// <param name="ToolUseId">被回答的调用 id。</param>
/// <param name="Content">结果内容（文本与图片）。</param>
/// <param name="IsError">这次调用是否失败。</param>
public sealed record DeepSeekWireToolResult(
    string ToolUseId,
    IReadOnlyList<DeepSeekWireInput> Content,
    bool IsError) : DeepSeekWireBlock;

/// <summary>一轮会话。</summary>
/// <param name="Role"><c>user</c> / <c>assistant</c> / <c>system</c>。</param>
/// <param name="Content">内容块。</param>
public sealed record DeepSeekWireMessage(string Role, IReadOnlyList<DeepSeekWireBlock> Content);

/// <summary>发给已解析 Messages 端点的 JSON 体。</summary>
/// <remarks>
/// <b><c>stream: true</c> 不在这里，是写入器无条件写的。</b> 这条适配器没有非流式路径：
/// 上游的返回类型里 <c>stream</c> 就是字面量 <c>true</c>。把它做成一个可设置的属性，
/// 只会让人以为某处可以关掉它，而关掉之后 <c>translate</c> 那条路立刻失效。
/// </remarks>
public sealed record DeepSeekWireRequest
{
    /// <summary>wire 模型 id。</summary>
    public required string Model { get; init; }

    /// <summary>单请求输出 token 上限。</summary>
    public required int MaxTokens { get; init; }

    /// <summary>会话轮次。</summary>
    public required IReadOnlyList<DeepSeekWireMessage> Messages { get; init; }

    /// <summary>系统提示词；<see langword="null"/> 表示整个字段不出现。</summary>
    public string? System { get; init; }

    /// <summary>是否打开思考。</summary>
    public required bool ThinkingEnabled { get; init; }

    /// <summary>思考强度；<see langword="null"/> 表示整个 <c>output_config</c> 不出现（即 <c>off</c>）。</summary>
    public string? OutputEffort { get; init; }

    /// <summary>采样温度；<see langword="null"/> 表示不出现。</summary>
    public double? Temperature { get; init; }

    /// <summary>停止序列；<see langword="null"/> 表示不出现（空列表会出现并写成 <c>[]</c>）。</summary>
    public IReadOnlyList<string>? StopSequences { get; init; }

    /// <summary>工具声明；<see langword="null"/> 表示不出现。</summary>
    public IReadOnlyList<ToolSchema>? Tools { get; init; }
}

/// <summary>把 <see cref="DeepSeekWireRequest"/> 写成线上字节。</summary>
/// <remarks>
/// <para>
/// <b>字段顺序照抄上游对象字面量，一字不差。</b>
/// <c>model, stream, messages, max_tokens, thinking, output_config?, system?,
/// temperature?, stop_sequences?, tools?</c>。
/// </para>
/// <para>
/// <b>缺省字段是"不出现"，不是"出现为 null"。</b> 每一个 <c>?</c> 都在下面有对应的
/// <c>if (x is not null)</c>，而它们的理由各不相同（<c>output_config</c> 缺席才表示
/// <c>off</c>；<c>system</c> 缺席才表示没有系统提示词；<c>stop_sequences</c> 缺席与
/// 空列表在语义上不同）。这就是为什么不能靠"把 null 也写出去"来偷懒。
/// </para>
/// </remarks>
public static class DeepSeekWireJson
{
    /// <summary>把请求写成 UTF-8 JSON 字节。</summary>
    /// <param name="request">请求。</param>
    /// <returns>JSON 字节。</returns>
    /// <exception cref="LlmError">某个工具的 <c>input_schema</c> 无法渲染。</exception>
    public static byte[] Write(DeepSeekWireRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, request);
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>把请求写成 UTF-8 JSON 文本。</summary>
    /// <param name="request">请求。</param>
    /// <returns>JSON 文本。</returns>
    public static string ToJson(DeepSeekWireRequest request) => Encoding.UTF8.GetString(Write(request));

    /// <summary>把请求写进一个已经打开的 writer。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="request">请求。</param>
    /// <exception cref="LlmError">某个工具的 <c>input_schema</c> 无法渲染。</exception>
    public static void Write(Utf8JsonWriter writer, DeepSeekWireRequest request)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(request);

        writer.WriteStartObject();
        writer.WriteString("model", request.Model);
        writer.WriteBoolean("stream", true);
        writer.WritePropertyName("messages");
        writer.WriteStartArray();
        for (var index = 0; index < request.Messages.Count; index++)
        {
            WriteMessage(writer, request.Messages[index]);
        }

        writer.WriteEndArray();
        writer.WriteNumber("max_tokens", request.MaxTokens);

        writer.WritePropertyName("thinking");
        writer.WriteStartObject();
        writer.WriteString("type", request.ThinkingEnabled ? "enabled" : "disabled");
        writer.WriteEndObject();

        if (request.OutputEffort is { } effort)
        {
            writer.WritePropertyName("output_config");
            writer.WriteStartObject();
            writer.WriteString("effort", effort);
            writer.WriteEndObject();
        }

        if (request.System is { } system)
        {
            writer.WriteString("system", system);
        }

        if (request.Temperature is { } temperature)
        {
            writer.WriteNumber("temperature", temperature);
        }

        if (request.StopSequences is { } stop)
        {
            writer.WritePropertyName("stop_sequences");
            writer.WriteStartArray();
            for (var index = 0; index < stop.Count; index++)
            {
                writer.WriteStringValue(stop[index]);
            }

            writer.WriteEndArray();
        }

        if (request.Tools is { } tools)
        {
            writer.WritePropertyName("tools");
            writer.WriteStartArray();
            for (var index = 0; index < tools.Count; index++)
            {
                WriteTool(writer, tools[index]);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void WriteMessage(Utf8JsonWriter writer, DeepSeekWireMessage message)
    {
        writer.WriteStartObject();
        writer.WriteString("role", message.Role);
        writer.WritePropertyName("content");
        writer.WriteStartArray();
        for (var index = 0; index < message.Content.Count; index++)
        {
            WriteBlock(writer, message.Content[index]);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteBlock(Utf8JsonWriter writer, DeepSeekWireBlock block)
    {
        switch (block)
        {
            case DeepSeekWireText text:
                writer.WriteStartObject();
                writer.WriteString("type", "text");
                writer.WriteString("text", text.Text);
                writer.WriteEndObject();
                return;

            case DeepSeekWireImageBase64 inline:
                writer.WriteStartObject();
                writer.WriteString("type", "image");
                writer.WritePropertyName("source");
                writer.WriteStartObject();
                writer.WriteString("type", "base64");
                writer.WriteString("media_type", inline.MediaType);
                writer.WriteString("data", inline.Data);
                writer.WriteEndObject();
                writer.WriteEndObject();
                return;

            case DeepSeekWireImageFile file:
                writer.WriteStartObject();
                writer.WriteString("type", "image");
                writer.WritePropertyName("source");
                writer.WriteStartObject();
                writer.WriteString("type", "file");
                writer.WriteString("file_id", file.FileId);
                writer.WriteEndObject();
                writer.WriteEndObject();
                return;

            case DeepSeekWireToolChange change:
                writer.WriteStartObject();
                writer.WriteString("type", change.Addition ? "tool_addition" : "tool_removal");
                writer.WritePropertyName("tool");
                writer.WriteStartObject();
                writer.WriteString("type", "tool_reference");
                writer.WriteString("name", change.ToolName);
                writer.WriteEndObject();
                writer.WriteEndObject();
                return;

            case DeepSeekWireThinking thinking:
                writer.WriteStartObject();
                writer.WriteString("type", "thinking");
                writer.WriteString("thinking", thinking.Thinking);
                if (thinking.Signature is { } signature)
                {
                    writer.WriteString("signature", signature);
                }

                writer.WriteEndObject();
                return;

            case DeepSeekWireToolUse use:
                writer.WriteStartObject();
                writer.WriteString("type", "tool_use");
                writer.WriteString("id", use.Id);
                writer.WriteString("name", use.Name);
                writer.WritePropertyName("input");
                if (use.Input.ValueKind == JsonValueKind.Undefined)
                {
                    writer.WriteStartObject();
                    writer.WriteEndObject();
                }
                else
                {
                    use.Input.WriteTo(writer);
                }

                writer.WriteEndObject();
                return;

            case DeepSeekWireToolResult result:
                writer.WriteStartObject();
                writer.WriteString("type", "tool_result");
                writer.WriteString("tool_use_id", result.ToolUseId);
                writer.WritePropertyName("content");
                writer.WriteStartArray();
                for (var index = 0; index < result.Content.Count; index++)
                {
                    WriteBlock(writer, result.Content[index]);
                }

                writer.WriteEndArray();

                // 上游写 `...isError === undefined ? {} : {is_error}`。本仓的
                // `ToolResultMessage.IsError` 是 `bool` 而不是 `bool?`（`C030` 的取舍），
                // 于是"未定义"这一态在类型上不存在，本字段总会出现。
                // `is_error: false` 与缺席在协议上同义，所以这是一处**无行为差别**的字节差异。
                writer.WriteBoolean("is_error", result.IsError);
                writer.WriteEndObject();
                return;

            default:
                throw new LlmError(
                    $"DeepSeek Messages cannot write {block.GetType().Name} to the wire",
                    DeepSeekErrorCodes.UnsupportedContent);
        }
    }

    private static void WriteTool(Utf8JsonWriter writer, ToolSchema tool)
    {
        writer.WriteStartObject();
        writer.WriteString("name", tool.Name);
        writer.WriteString("description", tool.Description);
        writer.WritePropertyName("input_schema");
        if (!ContainerJson.TryWrite(writer, tool.Parameters, out var failure))
        {
            throw new LlmError(
                $"DeepSeek Messages cannot render the schema of tool \"{tool.Name}\": {failure!.Describe()}",
                DeepSeekErrorCodes.UnsupportedContent);
        }

        if (tool.DeferLoading)
        {
            writer.WriteBoolean("defer_loading", true);
        }

        writer.WriteEndObject();
    }
}
