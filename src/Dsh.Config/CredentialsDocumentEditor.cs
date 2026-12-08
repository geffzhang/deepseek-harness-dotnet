namespace Dsh.Config;

using Dsh.Infra;

/// <summary>一次 ref/record 写入后的下一份文档文本。</summary>
public static class CredentialsDocumentEditor
{
    /// <summary>写一个引用，value 为 null 时删除该 key。</summary>
    public static string RenderRef(string? text, string reference, string? value)
    {
        if (!CredentialGrammar.IsReferenceName(reference))
            throw new ArgumentException($"invalid credential ref \"{reference}\"", nameof(reference));
        var root = MutableDocument(text);
        var refs = Section(root, "refs");
        if (value is null) refs.Remove(reference);
        else refs[reference] = value;
        root["refs"] = refs;
        return YamlConfig.Dump(root);
    }

    /// <summary>整条替换一条记录，record 为 null 时删除该 key。</summary>
    public static string RenderRecord(string? text, string key, CredentialRecord? record)
    {
        if (!IsCredentialKey(key))
            throw new ArgumentException($"invalid credential key \"{key}\"", nameof(key));
        var root = MutableDocument(text);
        var records = Section(root, "records");
        if (record is null) records.Remove(key);
        else records[key] = ToDocumentValue(record);
        root["records"] = records;
        return YamlConfig.Dump(root);
    }

    private static Dictionary<string, object?> MutableDocument(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new Dictionary<string, object?> { ["version"] = CredentialsDocumentParser.DocumentVersion };
        object? document;
        try
        {
            document = YamlConfig.Load(text);
        }
        catch (InvalidOperationException error)
        {
            throw new FormatException("credentials-local: invalid document", error);
        }
        if (document is not IDictionary<string, object?> map)
            throw new InvalidDataException("credentials-local: document must be a mapping");
        var root = new Dictionary<string, object?>(map, StringComparer.Ordinal);
        root["version"] = CredentialsDocumentParser.DocumentVersion;
        return root;
    }

    private static Dictionary<string, object?> Section(Dictionary<string, object?> root, string name)
    {
        if (!root.TryGetValue(name, out var section) || section is null)
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        if (section is not IDictionary<string, object?> map)
            throw new InvalidDataException($"credentials-local: \"{name}\" must be a mapping");
        return new Dictionary<string, object?>(map, StringComparer.Ordinal);
    }

    private static object ToDocumentValue(CredentialRecord record) => record switch
    {
        ApiKeyCredentialRecord api =>
            Build("api-key", ("key", api.Key), ("env", api.Env is null
                ? null
                : new Dictionary<string, object?>(api.Env.ToDictionary(
                    entry => entry.Key,
                    entry => (object?)entry.Value,
                    StringComparer.Ordinal), StringComparer.Ordinal))),
        GrantCredentialRecord grant => Build("grant", ("payload", grant.Payload)),
        _ => throw new ArgumentOutOfRangeException(nameof(record)),
    };

    private static Dictionary<string, object?> Build(string kind, params (string Key, object? Value)[] fields)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal) { ["kind"] = kind };
        foreach (var (key, value) in fields)
        {
            if (value is null) continue;
            result[key] = value;
        }
        return result;
    }

    private static bool IsCredentialKey(string key)
    {
        var parts = key.Split('/');
        return parts.Length == 2
            && CredentialGrammar.IsKeySegment(parts[0])
            && CredentialGrammar.IsKeySegment(parts[1]);
    }
}
