namespace Dsh.Acp;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Ai;

/// <summary>把 ACP prompt 的 wire JSON 块翻译成 <see cref="AcpPromptBlock"/> 联合。</summary>
public static class AcpPromptWireParser
{
    /// <summary>解析一条不可信 prompt；字段缺失或类型错时按 invalid 拒绝。</summary>
    public static IReadOnlyList<AcpPromptBlock> Parse(JsonArray prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var blocks = new List<AcpPromptBlock>(prompt.Count);
        foreach (var node in prompt)
        {
            if (node is not JsonObject block) throw Invalid("prompt content block requires an object");
            var type = RequiredString(block, "type");
            blocks.Add(type switch
            {
                "text" => new AcpTextPromptBlock(RequiredString(block, "text")),
                "resource_link" => new AcpResourceLinkPromptBlock(
                    RequiredString(block, "name"), RequiredString(block, "uri")),
                "image" => new AcpImagePromptBlock(
                    RequiredString(block, "data"), RequiredString(block, "mimeType")),
                "audio" => new AcpAudioPromptBlock(
                    RequiredString(block, "data"), RequiredString(block, "mimeType")),
                "embedded_resource" => new AcpEmbeddedResourcePromptBlock(
                    RequiredString(block, "uri"), RequiredString(block, "text")),
                _ => new AcpUnknownPromptBlock(type),
            });
        }
        return blocks;
    }

    /// <summary>把零服务准入后的文本块写回执行器看到的 wire 形状。</summary>
    public static JsonArray ToJsonArray(IReadOnlyList<ContentBlock> content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var blocks = new JsonArray();
        foreach (var block in content)
        {
            switch (block)
            {
                case TextBlock text:
                    blocks.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = text.Text });
                    break;
                case ImageBlock image:
                    blocks.Add((JsonNode)new JsonObject
                    {
                        ["type"] = "image",
                        ["mediaType"] = image.Attachment.MediaType.ToWire(),
                        ["bytes"] = image.Attachment.Bytes,
                    });
                    break;
                default:
                    throw new AcpContentException(
                        "unsupported admitted prompt content",
                        AcpContentFailureKind.Internal);
            }
        }
        return blocks;
    }

    private static string RequiredString(JsonObject block, string name)
    {
        if (block[name] is not JsonValue value
            || value.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid($"{name} requires a string");
        }
        return value.GetValue<string>();
    }

    private static AcpContentException Invalid(string message) =>
        new(message, AcpContentFailureKind.Invalid);
}
