namespace Dsh.Rpc;

using System.Text.Json;

/// <summary>
/// 上行帧解析（上游 <c>parseRemoteStreamClientMessage</c>）。
/// </summary>
/// <remarks>
/// <b>只认四种 type，值保持原样 JSON 文本。</b> 这里不解码业务载荷——
/// 上游同样把 <c>value</c> 留给 codec；提前反序列化会把本该被拒绝的值变成一次本地异常。
/// </remarks>
public static class RemoteStreamFrames
{
    /// <summary>解析一条上行帧。</summary>
    /// <exception cref="RemoteStreamFrameException">形状不对或 type 未知。</exception>
    public static RemoteFrame ParseClient(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException error)
        {
            throw new RemoteStreamFrameException("gateway/protocol", $"uplink frame is not JSON: {error.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var kind)
                || kind.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("streamId", out var id)
                || id.ValueKind != JsonValueKind.String
                || string.IsNullOrEmpty(id.GetString()))
            {
                throw new RemoteStreamFrameException(
                    "gateway/protocol", "uplink frame needs string type and streamId");
            }

            var streamId = id.GetString()!;
            return kind.GetString() switch
            {
                "open" => new OpenStreamFrame
                {
                    StreamId = streamId,
                    Endpoint = StringOf(root, "endpoint"),
                    PayloadJson = StringOf(root, "payload"),
                },
                "item" => new UplinkItemFrame
                {
                    StreamId = streamId,
                    ValueJson = ValueOf(root, "value"),
                },
                "end" => new UplinkEndFrame { StreamId = streamId },
                "cancel" => new CancelStreamFrame { StreamId = streamId },
                _ => throw new RemoteStreamFrameException(
                    "gateway/protocol", $"unknown uplink frame type \"{kind.GetString()}\""),
            };
        }
    }

    /// <summary>把 open 的 payload 解析成线上参数字典。</summary>
    public static Dictionary<string, JsonElement> ParseArguments(string payloadJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payloadJson);
        }
        catch (JsonException error)
        {
            throw new RemoteStreamFrameException("gateway/arguments-invalid", $"payload is not JSON: {error.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new RemoteStreamFrameException("gateway/arguments-invalid", "payload must be an object");
            }

            var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                result[property.Name] = property.Value.Clone();
            }

            return result;
        }
    }

    private static string StringOf(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new RemoteStreamFrameException("gateway/protocol", $"uplink frame needs string {name}");
        }

        return value.GetString() ?? string.Empty;
    }

    private static string ValueOf(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Undefined)
        {
            throw new RemoteStreamFrameException("gateway/protocol", $"uplink frame needs {name}");
        }

        return value.GetRawText();
    }
}

/// <summary>上行帧形状错误（上游把这类错误接到关闭连接上）。</summary>
public sealed class RemoteStreamFrameException(string code, string problem)
    : Exception($"Invalid Remote stream frame: {problem}")
{
    /// <summary>稳定 wire 码。</summary>
    public string Code { get; } = code;
}
