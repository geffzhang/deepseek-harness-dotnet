namespace Dsh.Config;

using Dsh.Infra;

/// <summary>api-key 记录在写盘之前的可存储性门禁。</summary>
public static class CredentialRecordValidation
{
    /// <summary>
    /// 拒绝会被下一次 parseRecord 拒绝的记录：key 不能空串，env 名必须可寻址，值必须非空。
    /// </summary>
    public static void AssertStorableApiKey(string key, ApiKeyCredentialRecord record)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);

        if (record.Key is { Length: 0 })
            throw new InvalidDataException($"credentials-local: record \"{key}\" has an empty key; omit the field instead");

        if (record.Env is null) return;
        foreach (var (name, value) in record.Env)
        {
            CredentialGrammar.Ref(name);
            if (value.Length == 0)
                throw new InvalidDataException($"credentials-local: record \"{key}\" env \"{name}\" must be a non-empty string");
        }
    }
}
