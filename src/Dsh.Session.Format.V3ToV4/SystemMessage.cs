namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>系统消息自己的字段（上游 <c>system-message.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一层只查"系统消息独有的那几样"：</b> 轮次与步号是正数、消息 id 非空、
/// 角色是 <c>system</c>、内容是块数组，以及四种已知块的必填字段。别的检查
/// （生产者归属、退役包装、生命周期位置）各在别的文件里——上游把它们拆成互不重叠的
/// 几层，是为了让"哪一层拒了这条记录"在诊断里可读。
/// </para>
/// <para>
/// <b>未知块类型放行。</b> 内容块表是可合并扩展的（<c>ContentBlockMap</c>），
/// 所以 <c>default</c> 分支什么也不做——只要求 <c>type</c> 是非空字符串，
/// 剩下的字段一个字节都不解释。
/// </para>
/// <para>
/// <b>两个"正数"用两种判据。</b> <c>turn</c>/<c>step</c> 先过
/// <see cref="SessionFormatJson.Count"/>（非负安全整数），再过 "!= 0"；
/// 而图片的 <c>width</c>/<c>height</c> 是另一层包装。所以 <c>turn: -1</c> 报的是
/// "must be a non-negative safe integer"（不带 <c>format v4</c> 前缀），
/// <c>turn: 0</c> 报的才是 "format v4 system/message turn must be positive"。
/// 这条口径差异是照抄的，不是笔误。
/// </para>
/// </remarks>
public static class V4SystemMessage
{
    private static readonly HashSet<string> SupportedImageMediaTypes = new(StringComparer.Ordinal)
    {
        "image/png", "image/jpeg", "image/webp", "image/gif",
    };

    /// <summary>校验一条 <c>system/message</c> 的系统字段，保留额外的 JSON 字段。</summary>
    /// <param name="row">完整逻辑事件，或损坏恢复之前的物理行。</param>
    /// <exception cref="SessionFormatException">系统字段不合法。</exception>
    public static void AssertV4SystemMessageFields(SessionJsonValue? row)
    {
        if (row is not SessionJsonObject record || record.Get("type") is not SessionJsonString { Value: "system/message" })
        {
            return;
        }

        var data = Record(record.Get("data"), "system/message data");
        Positive(data.Get("turn"), "system/message turn");
        Positive(data.Get("step"), "system/message step");
        var message = Record(data.Get("message"), "system message");
        String(message.Get("id"), "system message id", nonempty: true);
        if (message.Get("role") is not SessionJsonString { Value: "system" })
        {
            throw new SessionFormatException("format v4 system message requires system role");
        }

        if (message.Get("content") is not SessionJsonArray content)
        {
            throw new SessionFormatException("format v4 system message requires content array");
        }

        foreach (var value in content.Items)
        {
            var block = Record(value, "system content block");
            String(block.Get("type"), "system content type", nonempty: true);
            switch ((block.Get("type") as SessionJsonString)?.Value)
            {
                case "text":
                case "reasoning":
                    String(block.Get("text"), "system content text");
                    break;
                case "tool-call":
                    String(block.Get("id"), "system tool-call id", nonempty: true);
                    String(block.Get("name"), "system tool-call name", nonempty: true);
                    String(block.Get("arguments"), "system tool-call arguments");
                    break;
                case "image":
                    Image(block.Get("attachment"));
                    break;
                case "tool-result":
                    throw new SessionFormatException("format v4 system content rejects retired tool-result wrappers");
                default:
                    // ContentBlockMap 可合并扩展：这里只解释已知块的字段。
                    break;
            }
        }
    }

    private static void Image(SessionJsonValue? value)
    {
        var attachment = Record(value, "system image attachment");
        String(attachment.Get("attachmentId"), "system image attachmentId", nonempty: true);
        if (attachment.Get("mediaType") is not SessionJsonString mediaType
            || !SupportedImageMediaTypes.Contains(mediaType.Value))
        {
            throw new SessionFormatException("format v4 system image requires a supported mediaType");
        }

        SessionFormatJson.Count(attachment.Get("bytes"), "system image bytes");
        Positive(attachment.Get("width"), "system image width");
        Positive(attachment.Get("height"), "system image height");
        if (attachment.Get("name") is not null)
        {
            String(attachment.Get("name"), "system image name");
        }

        if (attachment.Get("originalDimensions") is not null)
        {
            var original = Record(attachment.Get("originalDimensions"), "system image originalDimensions");
            Positive(original.Get("width"), "system image original width");
            Positive(original.Get("height"), "system image original height");
        }
    }

    private static SessionJsonObject Record(SessionJsonValue? value, string subject) =>
        value as SessionJsonObject
        ?? throw new SessionFormatException($"format v4 {subject} requires an object");

    private static void String(SessionJsonValue? value, string subject, bool nonempty = false)
    {
        if (value is not SessionJsonString text || (nonempty && text.Value.Length == 0))
        {
            throw new SessionFormatException(
                $"format v4 {subject} requires a string{(nonempty ? " with content" : string.Empty)}");
        }
    }

    private static void Positive(SessionJsonValue? value, string subject)
    {
        if (SessionFormatJson.Count(value, subject) == 0)
        {
            throw new SessionFormatException($"format v4 {subject} must be positive");
        }
    }
}
