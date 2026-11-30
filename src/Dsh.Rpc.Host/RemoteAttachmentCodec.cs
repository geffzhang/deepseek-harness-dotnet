namespace Dsh.Rpc.Host;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Rpc;

/// <summary>一个附件在 wire 上的元数据（上游 metadata 表的一项）。</summary>
public sealed record RemoteAttachmentEnvelope(
    RemoteAttachmentRef Reference,
    RemoteAttachment Attachment);

/// <summary>一次带附件的结果投影。</summary>
public sealed record RemoteEncodedResult(
    string ValueJson,
    IReadOnlyList<RemoteAttachmentEnvelope> Attachments,
    IRemoteAttachmentStore Store);

/// <summary>
/// strict codec 的二进制附件通道（上游 <c>writeBytes</c> + path/null 占位 + decode 还原）。
/// </summary>
/// <remarks>
/// <b>占位符是 <c>null</c>，不是自定义对象。</b> 上游生成的 encode 把 <c>Uint8Array</c> 叶子
/// 写成 <c>null</c>，把 <c>{ path, bytes }</c> 塞进平行的 attachments 数组；客户端按 path
/// 找到占位符、确认它还是 <c>null</c>，再换成原生字节视图（一引用一取）。
/// <para>
/// <b>路径区分字段名与数组下标。</b> 对象键 <c>"0"</c> 与数组下标 0 不是同一段；
/// 这里用 <see cref="RemoteAttachmentPathStep"/> 分开存，避免拼字符串后撞车。
/// </para>
/// <para>
/// <b>只用白名单，不复用 ContainerJson。</b> 后者会把 <c>byte[]</c> 当 IEnumerable 写成
/// 数字数组——那正好是这里要挡的静默错误。
/// </para>
/// </remarks>
public static class RemoteAttachmentCodec
{
    /// <summary>把一次一元结果投影成 JSON 值 + 附件表。</summary>
    /// <exception cref="RemoteAttachmentException">遇到不支持的形状或循环引用。</exception>
    public static RemoteEncodedResult Encode(object? value)
    {
        var attachments = new List<RemoteAttachmentEnvelope>();
        var store = new RemoteAttachmentTable();
        var path = new List<RemoteAttachmentPathStep>();
        var ancestors = new HashSet<object>(ReferenceEqualityComparer.Instance);

        var node = EncodeValue(value, attachments, store, path, ancestors);
        var json = node?.ToJsonString(new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) ?? "null";

        return new RemoteEncodedResult(json, attachments, store);
    }

    /// <summary>
    /// 拒绝流项/参数里的二进制（上游生成器：binary 只支持 unary result）。
    /// </summary>
    /// <exception cref="RemoteAttachmentException">任意路径上出现二进制。</exception>
    public static void EnsureNoBinary(object? value)
    {
        var path = new List<RemoteAttachmentPathStep>();
        var ancestors = new HashSet<object>(ReferenceEqualityComparer.Instance);
        EnsureNoBinary(value, path, ancestors);
    }

    private static void EnsureNoBinary(
        object? value,
        List<RemoteAttachmentPathStep> path,
        HashSet<object> ancestors)
    {
        switch (value)
        {
            case byte[] or ReadOnlyMemory<byte> or Stream:
                throw new RemoteAttachmentException(
                    "gateway/internal",
                    $"binary is only supported in unary results (at {Describe(path)})");

            case IReadOnlyDictionary<string, object?> dictionary:
                Enter(dictionary, ancestors);
                try
                {
                    foreach (var pair in dictionary)
                    {
                        path.Add(RemoteAttachmentPathStep.OfField(pair.Key));
                        EnsureNoBinary(pair.Value, path, ancestors);
                        path.RemoveAt(path.Count - 1);
                    }
                }
                finally
                {
                    ancestors.Remove(dictionary);
                }

                break;

            case IReadOnlyList<object?> list:
                Enter(list, ancestors);
                try
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        path.Add(RemoteAttachmentPathStep.OfIndex(i));
                        EnsureNoBinary(list[i], path, ancestors);
                        path.RemoveAt(path.Count - 1);
                    }
                }
                finally
                {
                    ancestors.Remove(list);
                }

                break;
        }
    }

    /// <summary>把 JSON 值 + 附件表还原成业务可见的对象图。</summary>
    /// <exception cref="RemoteAttachmentException">path 不存在、占位符被占或附件重复。</exception>
    public static object? Decode(string valueJson, IReadOnlyList<RemoteAttachment> attachments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueJson);
        ArgumentNullException.ThrowIfNull(attachments);

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(valueJson);
        }
        catch (JsonException error)
        {
            throw new RemoteAttachmentException("gateway/input-invalid", $"result is not JSON: {error.Message}");
        }

        var value = ToObject(root);
        foreach (var attachment in attachments)
        {
            if (attachment.Path.Count == 0)
            {
                if (value is not null)
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", "root attachment placeholder is not null");
                }

                value = attachment.Bytes;
                continue;
            }

            Place(value, attachment);
        }

        return value;
    }

    private static JsonNode? EncodeValue(
        object? value,
        List<RemoteAttachmentEnvelope> attachments,
        IRemoteAttachmentStore store,
        List<RemoteAttachmentPathStep> path,
        HashSet<object> ancestors)
    {
        switch (value)
        {
            case null:
                return null;

            case byte[] bytes:
            {
                var reference = store.Put(bytes);
                attachments.Add(new RemoteAttachmentEnvelope(
                    reference,
                    new RemoteAttachment([.. path], bytes)));
                return null; // JSON 里的占位符。
            }

            case JsonElement element:
                return JsonNode.Parse(element.GetRawText());

            case string text:
                return JsonValue.Create(text);

            case bool flag:
                return JsonValue.Create(flag);

            case int number:
                return JsonValue.Create(number);

            case long number:
                return JsonValue.Create(number);

            case double number when double.IsFinite(number):
                return JsonValue.Create(number);

            case decimal number:
                return JsonValue.Create(number);

            case IReadOnlyDictionary<string, object?> dictionary:
                return EncodeObject(dictionary, attachments, store, path, ancestors);

            case IReadOnlyList<object?> list:
                return EncodeArray(list, attachments, store, path, ancestors);

            default:
                throw new RemoteAttachmentException(
                    "gateway/internal",
                    $"unsupported remote result value of type {value.GetType().Name}");
        }
    }

    private static JsonObject EncodeObject(
        IReadOnlyDictionary<string, object?> dictionary,
        List<RemoteAttachmentEnvelope> attachments,
        IRemoteAttachmentStore store,
        List<RemoteAttachmentPathStep> path,
        HashSet<object> ancestors)
    {
        Enter(dictionary, ancestors);
        try
        {
            var result = new JsonObject();
            foreach (var pair in dictionary)
            {
                path.Add(RemoteAttachmentPathStep.OfField(pair.Key));
                result[pair.Key] = EncodeValue(pair.Value, attachments, store, path, ancestors);
                path.RemoveAt(path.Count - 1);
            }

            return result;
        }
        finally
        {
            ancestors.Remove(dictionary);
        }
    }

    private static JsonArray EncodeArray(
        IReadOnlyList<object?> list,
        List<RemoteAttachmentEnvelope> attachments,
        IRemoteAttachmentStore store,
        List<RemoteAttachmentPathStep> path,
        HashSet<object> ancestors)
    {
        Enter(list, ancestors);
        try
        {
            var result = new JsonArray();
            for (var i = 0; i < list.Count; i++)
            {
                path.Add(RemoteAttachmentPathStep.OfIndex(i));
                result.Add(EncodeValue(list[i], attachments, store, path, ancestors));
                path.RemoveAt(path.Count - 1);
            }

            return result;
        }
        finally
        {
            ancestors.Remove(list);
        }
    }

    private static void Enter(object value, HashSet<object> ancestors)
    {
        if (!ancestors.Add(value))
        {
            throw new RemoteAttachmentException("gateway/internal", "remote result contains a circular reference");
        }
    }

    private static object? ToObject(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;

            case JsonObject obj:
            {
                var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var pair in obj)
                {
                    result[pair.Key] = ToObject(pair.Value);
                }

                return result;
            }

            case JsonArray array:
            {
                var result = new List<object?>(array.Count);
                foreach (var item in array)
                {
                    result.Add(ToObject(item));
                }

                return result;
            }

            case JsonValue scalar:
                if (scalar.TryGetValue<string>(out var text)) return text;
                if (scalar.TryGetValue<bool>(out var flag)) return flag;
                if (scalar.TryGetValue<int>(out var number)) return number;
                if (scalar.TryGetValue<long>(out var longNumber)) return longNumber;
                if (scalar.TryGetValue<double>(out var doubleNumber)) return doubleNumber;
                if (scalar.TryGetValue<decimal>(out var decimalNumber)) return decimalNumber;
                return JsonDocument.Parse(scalar.ToJsonString()).RootElement.Clone();

            default:
                throw new RemoteAttachmentException("gateway/internal", "unsupported JSON node in remote result");
        }
    }

    private static void Place(object? root, RemoteAttachment attachment)
    {
        if (attachment.Path.Count == 0)
        {
            if (root is not null)
            {
                throw new RemoteAttachmentException(
                    "gateway/input-invalid", "root attachment placeholder is not null");
            }

            return;
        }

        object? current = root;
        for (var i = 0; i < attachment.Path.Count - 1; i++)
        {
            current = Descend(current, attachment.Path[i]);
        }

        var last = attachment.Path[^1];
        if (last.Field is { } field
            && current is Dictionary<string, object?> dictionary
            && dictionary.TryGetValue(field, out var existing))
        {
            if (existing is not null)
            {
                throw new RemoteAttachmentException(
                    "gateway/input-invalid", $"attachment placeholder \"{field}\" is occupied");
            }

            dictionary[field] = attachment.Bytes;
            return;
        }

        if (last.Index is { } index
            && current is List<object?> list
            && index < list.Count)
        {
            if (list[index] is not null)
            {
                throw new RemoteAttachmentException(
                    "gateway/input-invalid", $"attachment placeholder [{index}] is occupied");
            }

            list[index] = attachment.Bytes;
            return;
        }

        throw new RemoteAttachmentException(
            "gateway/input-invalid", $"attachment path {Describe(attachment.Path)} does not exist");
    }

    private static object? Descend(object? current, RemoteAttachmentPathStep step)
    {
        if (step.Field is { } field
            && current is Dictionary<string, object?> dictionary
            && dictionary.TryGetValue(field, out var next))
        {
            return next;
        }

        if (step.Index is { } index && current is List<object?> list && index < list.Count)
        {
            return list[index];
        }

        throw new RemoteAttachmentException(
            "gateway/input-invalid", $"attachment path segment {step} does not exist");
    }

    private static string Describe(IReadOnlyList<RemoteAttachmentPathStep> path) =>
        string.Join(".", path.Select(step => step.ToString()));
}
