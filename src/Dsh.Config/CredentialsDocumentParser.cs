namespace Dsh.Config;

using System.Globalization;
using Dsh.Infra;

/// <summary>解析 versioned credentials 文档：两个 key space 逐项拒绝，顶层外来键只报告。</summary>
public static class CredentialsDocumentParser
{
    /// <summary>本构建读取的文档版本。</summary>
    public const int DocumentVersion = 1;

    /// <summary>空（或仅注释）的文档是空 store，不需要 version。</summary>
    public static ParsedCredentialsDocument Parse(string text, string filename)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(filename);
        object? document;
        try
        {
            document = YamlConfig.Load(text);
        }
        catch (InvalidOperationException error)
        {
            throw new FormatException($"credentials-local: invalid document at {filename}", error);
        }

        if (document is null) return ParsedCredentialsDocument.Empty;
        if (document is not IDictionary<string, object?> root)
            throw new InvalidDataException($"credentials-local: {filename} must be a mapping");
        if (root.Count == 0) return ParsedCredentialsDocument.Empty;

        if (!root.ContainsKey("version"))
        {
            var count = root.Count;
            var noun = count == 1 ? "entry" : "entries";
            throw new InvalidDataException(
                $"credentials-local: {filename} uses the pre-release flat layout. Add `version: {DocumentVersion}`"
                + $" and nest the existing {count} {noun} under `refs:`. No values need to change.");
        }
        if (!VersionEquals(root["version"], DocumentVersion))
        {
            throw new InvalidDataException(
                $"credentials-local: {filename} declares version {Wire(root["version"])};"
                + $" this build reads version {DocumentVersion}");
        }

        var refs = ParseRefs(Field(root, "refs"), filename);
        var records = ParseRecords(Field(root, "records"), filename);
        var ignored = root.Keys
            .Where(key => key is not ("version" or "refs" or "records"))
            .ToArray();
        return new ParsedCredentialsDocument(refs, records, ignored);
    }

    private static Dictionary<string, string> ParseRefs(object? section, string filename)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in AsSection(section, "refs", filename))
        {
            if (!CredentialGrammar.IsReferenceName(key))
                throw new InvalidDataException($"credentials-local: invalid ref \"{key}\" in {filename}");
            if (value is not string scalar)
                throw new InvalidDataException($"credentials-local: the value for \"{key}\" in {filename} must be a string");
            if (scalar.Length == 0)
                throw new InvalidDataException($"credentials-local: the value for \"{key}\" in {filename} is empty; remove the key instead");
            result[key] = scalar;
        }
        return result;
    }

    private static Dictionary<string, CredentialRecord> ParseRecords(object? section, string filename)
    {
        var result = new Dictionary<string, CredentialRecord>(StringComparer.Ordinal);
        foreach (var (key, value) in AsSection(section, "records", filename))
        {
            if (!IsCredentialKey(key))
                throw new InvalidDataException($"credentials-local: invalid credential key \"{key}\" in {filename}");
            result[key] = ParseRecord(key, value, filename);
        }
        return result;
    }

    private static CredentialRecord ParseRecord(string key, object? value, string filename)
    {
        if (value is not IDictionary<string, object?> fields)
            throw new InvalidDataException($"credentials-local: record \"{key}\" in {filename} must be a mapping");

        var kind = Field(fields, "kind");
        if (Equals(kind, "api-key"))
        {
            AssertFields(key, fields, ["kind", "key", "env"], filename);
            var apiKey = Field(fields, "key");
            if (apiKey is not null && (apiKey is not string scalar || scalar.Length == 0))
                throw new InvalidDataException($"credentials-local: record \"{key}\" in {filename} has a non-string or empty key");
            return new ApiKeyCredentialRecord(apiKey as string, ParseRecordEnv(key, Field(fields, "env"), filename));
        }
        if (Equals(kind, "grant"))
        {
            AssertFields(key, fields, ["kind", "payload"], filename);
            if (!fields.ContainsKey("payload"))
                throw new InvalidDataException($"credentials-local: record \"{key}\" in {filename} has no payload");
            try
            {
                SettingsShapeRules.CloneJsonShaped(new Dictionary<string, object?> { ["payload"] = fields["payload"] });
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"credentials-local: record \"{key}\" payload in {filename} is not JSON-shaped", error);
            }
            return new GrantCredentialRecord(fields["payload"]);
        }
        if (kind is null)
            throw new InvalidDataException($"credentials-local: record \"{key}\" in {filename} has no kind");
        throw new InvalidDataException($"credentials-local: record \"{key}\" in {filename} has unknown kind {Wire(kind)}");
    }

    private static Dictionary<string, string>? ParseRecordEnv(string key, object? env, string filename)
    {
        if (env is null) return null;
        if (env is not IDictionary<string, object?> fields)
            throw new InvalidDataException($"credentials-local: record \"{key}\" in {filename} has a non-mapping env");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in fields)
        {
            if (!CredentialGrammar.IsReferenceName(name))
                throw new InvalidDataException($"credentials-local: invalid env name \"{name}\" in {filename}");
            if (value is not string scalar || scalar.Length == 0)
                throw new InvalidDataException($"credentials-local: record \"{key}\" env \"{name}\" in {filename} must be a non-empty string");
            result[name] = scalar;
        }
        return result;
    }

    private static Dictionary<string, object?> AsSection(object? section, string name, string filename)
    {
        if (section is null) return [];
        if (section is not IDictionary<string, object?> map)
            throw new InvalidDataException($"credentials-local: \"{name}\" in {filename} must be a mapping");
        return new Dictionary<string, object?>(map, StringComparer.Ordinal);
    }

    private static void AssertFields(string key, IDictionary<string, object?> fields, string[] allowed, string filename)
    {
        foreach (var field in fields.Keys)
        {
            if (!allowed.Contains(field, StringComparer.Ordinal))
                throw new InvalidDataException($"credentials-local: record \"{key}\" in {filename} has unknown field \"{field}\"");
        }
    }

    private static object? Field(IDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value) ? value : null;

    private static bool IsCredentialKey(string key)
    {
        var parts = key.Split('/');
        return parts.Length == 2 && CredentialGrammar.IsKeySegment(parts[0]) && CredentialGrammar.IsKeySegment(parts[1]);
    }

    private static bool VersionEquals(object? declared, int version) =>
        declared is int number && number == version
        || declared is long longNumber && longNumber == version
        || declared is double value && value == version;

    private static string Wire(object? value) => value switch
    {
        null => "null",
        string text => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"",
        bool flag => flag ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}

/// <summary>解析后的 credentials 文档。</summary>
public sealed record ParsedCredentialsDocument(
    IReadOnlyDictionary<string, string> Refs,
    IReadOnlyDictionary<string, CredentialRecord> Records,
    IReadOnlyList<string> IgnoredKeys)
{
    /// <summary>空 store。</summary>
    public static ParsedCredentialsDocument Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, CredentialRecord>(StringComparer.Ordinal),
        []);
}

/// <summary>一条凭据记录。</summary>
public abstract record CredentialRecord;

/// <summary>api-key 记录：key 与 provider env 都可缺席。</summary>
public sealed record ApiKeyCredentialRecord(string? Key, IReadOnlyDictionary<string, string>? Env) : CredentialRecord;

/// <summary>grant 记录：payload 必须能无损 JSON 往返。</summary>
public sealed record GrantCredentialRecord(object? Payload) : CredentialRecord;
