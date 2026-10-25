namespace Dsh.Ai.DeepSeek;

/// <summary>逐块保留的原生元数据（上游 <c>ReplayBlock</c>）。</summary>
/// <param name="Type">块类型：<c>text</c> / <c>reasoning</c> / <c>tool-call</c>。</param>
/// <param name="Signature">provider 签发的思考签名；只有 <c>reasoning</c> 块可能带。</param>
/// <remarks>
/// <b>它不含任何响应文本。</b> 持久块自己拥有全部文本；这个信封只补 provider
/// 要求原样回放的那一点点元数据。把文本也塞进来会出现两份真源，
/// 而两份真源在某次压缩之后必然分叉。
/// </remarks>
public sealed record DeepSeekReplayBlock(string Type, string? Signature = null);

/// <summary>响应级原生元数据。</summary>
/// <param name="Kind">协议族标签，固定 <c>deepseek-messages</c>。</param>
/// <param name="Version">格式版本，固定 <c>1</c>。</param>
/// <param name="Model">产出这条响应的模型 id；跨模型签名不可移植。</param>
public sealed record DeepSeekReplayResponse(string Kind, int Version, string Model);

/// <summary>原生思考元数据的构造与校验（上游 <c>replay.ts</c>）。</summary>
public static class DeepSeekReplay
{
    /// <summary>信封的协议族标签。</summary>
    public const string EnvelopeKind = "deepseek-messages";

    /// <summary>信封格式版本。</summary>
    public const int EnvelopeVersion = 1;

    private static readonly string[] BlockTypes = [ContentBlockTypes.Text, ContentBlockTypes.Reasoning, ContentBlockTypes.ToolCall];

    /// <summary>构造响应元数据，不复制助手文本。</summary>
    /// <param name="model">请求的模型身份。</param>
    /// <param name="blocks">按已发出块顺序排列的元数据。</param>
    /// <returns>由现有装配器持久化的带版本信封。</returns>
    public static ReplayEnvelope State(string model, IReadOnlyList<DeepSeekReplayBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(blocks);
        return new ReplayEnvelope(
            new DeepSeekReplayResponse(EnvelopeKind, EnvelopeVersion, model),
            [.. blocks]);
    }

    /// <summary>校验原生重放数据，在序列化持久内容之前丢弃不可用的元数据。</summary>
    /// <param name="message">持久助手内容与来源元数据。</param>
    /// <param name="model">目标模型；跨模型签名不可移植。</param>
    /// <param name="onDegrade">不可用元数据的诊断；**不接收**消息内容与签名。</param>
    /// <returns>按下标对齐的元数据；外来、跨模型或已降级的历史为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>降级而不是失败，是刻意的。</b> 一份不能用的思考签名意味着"这一轮的回放质量差一点"，
    /// 而整条消息发不出去意味着"这段会话从此不可继续"。前者有诊断可查，后者只能靠删历史。
    /// </para>
    /// <para>
    /// <b>诊断里不许出现内容与签名。</b> 上游在类型上就把它做成
    /// <c>(reason: string) =&gt; void</c>，本仓照抄：这里的 reason 是一句固定的短语
    /// （<c>unsupported kind or version</c> 之类），不是被拒绝的那个值。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<DeepSeekReplayBlock>? ReadReplay(
        IRequestMessage message,
        string model,
        Action<string>? onDegrade = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(model);
        try
        {
            return Validate(message, model);
        }
        catch (LlmError error) when (error.Code == DeepSeekErrorCodes.InvalidReplayState)
        {
            onDegrade?.Invoke(error.Message);
            return null;
        }
    }

    private static IReadOnlyList<DeepSeekReplayBlock>? Validate(IRequestMessage message, string model)
    {
        if (message is not AssistantMessage assistant)
        {
            return null;
        }

        var source = assistant.Source;
        if (source.ReplayState is null)
        {
            return null;
        }

        var envelope = source.ReplayState as ReplayEnvelope
            ?? throw Fail("unsupported kind or version");
        if (envelope.Response is not DeepSeekReplayResponse response
            || !string.Equals(response.Kind, EnvelopeKind, StringComparison.Ordinal)
            || response.Version != EnvelopeVersion)
        {
            throw Fail("unsupported kind or version");
        }

        if (!string.Equals(response.Model, source.Model, StringComparison.Ordinal))
        {
            throw Fail("model does not match assistant source model");
        }

        var durable = assistant.Content;
        if (envelope.Blocks is not { } raw || raw.Count != durable.Count)
        {
            throw Fail("block count mismatch");
        }

        var blocks = new DeepSeekReplayBlock[durable.Count];
        for (var index = 0; index < durable.Count; index++)
        {
            if (raw[index] is not DeepSeekReplayBlock block
                || !string.Equals(block.Type, durable[index].Type, StringComparison.Ordinal)
                || Array.IndexOf(BlockTypes, block.Type) < 0)
            {
                throw Fail("block type mismatch");
            }

            if (block.Signature is not null
                && (!string.Equals(block.Type, ContentBlockTypes.Reasoning, StringComparison.Ordinal)))
            {
                throw Fail("invalid signature");
            }

            blocks[index] = block;
        }

        return string.Equals(response.Model, model, StringComparison.Ordinal) ? blocks : null;
    }

    private static LlmError Fail(string detail) =>
        new($"DeepSeek Messages replay: {detail}", DeepSeekErrorCodes.InvalidReplayState);

    /// <summary>要求一个值是 JSON 对象。</summary>
    /// <param name="value">不可信的解码结果。</param>
    /// <param name="code">拥有这次失败的分类。</param>
    /// <returns>校验通过的 <see cref="System.Text.Json.JsonElement"/>（<see cref="System.Text.Json.JsonValueKind.Object"/>）。</returns>
    /// <exception cref="LlmError">不是对象（含数组与 <see langword="null"/>）。</exception>
    /// <remarks>
    /// 上游的 <c>object()</c> 同时拒绝数组：JS 里 <c>typeof [] === 'object'</c>，
    /// 所以那条检查必须显式排除 <c>Array.isArray</c>。C# 里 <see cref="System.Text.Json.JsonElement"/>
    /// 的 <see cref="System.Text.Json.JsonValueKind"/> 本来就分得清，这是移植时唯一
    /// "上游需要小心、本仓天然正确"的一处。
    /// </remarks>
    public static System.Text.Json.JsonElement RequireObject(
        System.Text.Json.JsonElement value,
        string code)
    {
        if (value.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            throw new LlmError("DeepSeek Messages expected a JSON object", code);
        }

        return value;
    }
}
