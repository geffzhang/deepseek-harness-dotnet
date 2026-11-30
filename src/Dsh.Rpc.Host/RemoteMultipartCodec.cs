namespace Dsh.Rpc.Host;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Rpc;

/// <summary>
/// multipart 帧化：JSON metadata（含 path 表）+ bytes-N part 表。
/// </summary>
/// <remarks>
/// <b>这是上游 Connection 的那层信封，不是新的附件协议。</b> metadata 里的
/// `value` 还是带 null 占位的那棵 JSON；`attachments` 只说明哪个 path 对应哪个 part。
/// 客户端按 part id 取一次字节、按 path 把占位符换成原生字节视图。
/// </remarks>
public static class RemoteMultipartCodec
{
    private const string MetadataPart = "metadata";

    /// <summary>把一次带附件的结果帧成 metadata + parts。</summary>
    /// <param name="encoded">带附件的结果。</param>
    /// <param name="rpcId">这次调用的 id；客户端按它拒收发错请求的迟到结果。</param>
    /// <exception cref="RemoteAttachmentException">附件已被取走或 part id 重复。</exception>
    public static RemoteMultipartMessage Frame(RemoteEncodedResult encoded, string rpcId = "")
    {
        ArgumentNullException.ThrowIfNull(encoded);

        var table = new JsonArray();
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in encoded.Attachments)
        {
            if (!encoded.Store.TryTake(entry.Reference, out var bytes))
            {
                throw new RemoteAttachmentException(
                    "gateway/internal", $"attachment part \"{entry.Reference.Id}\" was already taken");
            }

            var path = new JsonArray();
            foreach (var step in entry.Attachment.Path)
            {
                // ⚠️ 显式落到 JsonNode：泛型 Add<T> 会触发 AOT/trim 警告。
                JsonNode stepNode = step.Field is { } field
                    ? JsonValue.Create(field)!
                    : JsonValue.Create(step.Index!.Value)!;
                path.Add(stepNode);
            }

            table.Add((JsonNode)new JsonObject
            {
                ["path"] = path,
                ["codec"] = RemoteAttachmentRef.Codec,
                ["part"] = entry.Reference.Id,
            });

            if (!parts.TryAdd(entry.Reference.Id, bytes))
            {
                throw new RemoteAttachmentException(
                    "gateway/internal", $"duplicate attachment part \"{entry.Reference.Id}\"");
            }
        }

        var metadata = new JsonObject
        {
            ["value"] = JsonNode.Parse(encoded.ValueJson),
            ["attachments"] = table,
        };

        return new RemoteMultipartMessage(
            metadata.ToJsonString(new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }),
            parts,
            rpcId);
    }

    /// <summary>
    /// 已取消/撤回的调用迟到的结果直接丢弃，不进解析（上游 cancel/withdraw 的语义）。
    /// </summary>
    public static bool TryParse(
        RemoteMultipartMessage message,
        string expectedRpcId,
        bool cancelled,
        out object? result)
    {
        if (cancelled)
        {
            result = null;
            return false;
        }

        result = Parse(message, expectedRpcId);
        return true;
    }

    /// <summary>校验 metadata + parts 并还原成业务对象图。</summary>
    /// <exception cref="RemoteAttachmentException">形状、路径、part、rpcId 或占位符不合法。</exception>
    public static object? Parse(RemoteMultipartMessage message, string? expectedRpcId = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!string.IsNullOrEmpty(expectedRpcId)
            && !string.Equals(message.RpcId, expectedRpcId, StringComparison.Ordinal))
        {
            throw new RemoteAttachmentException(
                "gateway/input-invalid", "binary response belongs to another rpc id");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(message.MetadataJson);
        }
        catch (JsonException error)
        {
            throw new RemoteAttachmentException("gateway/input-invalid", $"metadata is not JSON: {error.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("value", out var value)
                || !root.TryGetProperty("attachments", out var table)
                || table.ValueKind != JsonValueKind.Array
                || root.EnumerateObject().Count() != 2)
            {
                throw new RemoteAttachmentException(
                    "gateway/input-invalid", "metadata must contain exactly value and attachments");
            }

            var attachments = new List<RemoteAttachment>();
            var declared = new HashSet<string>(StringComparer.Ordinal);
            var paths = new List<IReadOnlyList<RemoteAttachmentPathStep>>();
            foreach (var item in table.EnumerateArray())
            {
                var metadata = ParseMetadata(item);
                if (!declared.Add(metadata.Part))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", $"duplicate attachment part \"{metadata.Part}\"");
                }

                if (string.Equals(metadata.Part, MetadataPart, StringComparison.Ordinal))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", "an attachment cannot occupy the metadata part");
                }

                if (!message.Parts.TryGetValue(metadata.Part, out var bytes))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", $"attachment part \"{metadata.Part}\" is missing");
                }

                if (paths.Any(existing => Overlaps(existing, metadata.Path)))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", "attachment paths overlap");
                }

                paths.Add(metadata.Path);
                attachments.Add(new RemoteAttachment(metadata.Path, bytes));
            }

            foreach (var part in message.Parts.Keys)
            {
                if (!declared.Contains(part))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", $"unclaimed attachment part \"{part}\"");
                }
            }

            return RemoteAttachmentCodec.Decode(value.GetRawText(), attachments);
        }
    }

    private static RemoteAttachmentWireMetadata ParseMetadata(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("path", out var path)
            || path.ValueKind != JsonValueKind.Array
            || !item.TryGetProperty("codec", out var codec)
            || codec.ValueKind != JsonValueKind.String
            || !string.Equals(codec.GetString(), RemoteAttachmentRef.Codec, StringComparison.Ordinal)
            || !item.TryGetProperty("part", out var part)
            || part.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(part.GetString())
            || item.EnumerateObject().Count() != 3)
        {
            throw new RemoteAttachmentException(
                "gateway/input-invalid", "invalid attachment metadata entry");
        }

        var steps = new List<RemoteAttachmentPathStep>();
        foreach (var step in path.EnumerateArray())
        {
            steps.Add(step.ValueKind switch
            {
                JsonValueKind.String when !string.IsNullOrEmpty(step.GetString()) =>
                    RemoteAttachmentPathStep.OfField(step.GetString()!),
                JsonValueKind.Number when step.TryGetInt32(out var index) && index >= 0 =>
                    RemoteAttachmentPathStep.OfIndex(index),
                _ => throw new RemoteAttachmentException(
                    "gateway/input-invalid", "attachment path segment must be a field name or a non-negative index"),
            });
        }

        return new RemoteAttachmentWireMetadata(steps, codec.GetString()!, part.GetString()!);
    }

    private static bool Overlaps(
        IReadOnlyList<RemoteAttachmentPathStep> left,
        IReadOnlyList<RemoteAttachmentPathStep> right)
    {
        var shared = Math.Min(left.Count, right.Count);
        for (var i = 0; i < shared; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }
}
