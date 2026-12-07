namespace Dsh.Infra;

using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>session-reference URI 非法。</summary>
public sealed class SessionReferenceUriException(string message, string code = "SESSION_REFERENCE_INVALID_REFERENCE")
    : Exception(message)
{
    /// <summary>机器可读错误码。</summary>
    public string Code { get; } = code;
}

/// <summary>从文本中抽出的一条结构化引用。</summary>
public sealed record ParsedSessionReference(string SessionId, string Label);

/// <summary>从文本中抽出引用后的可读文本与引用列表。</summary>
public sealed record ParsedSessionReferenceText(string Text, IReadOnlyList<ParsedSessionReference> References);

/// <summary>session-reference 的 base64url URI、Markdown 提及与 tag-safe JSON。</summary>
public static class SessionReferenceUriRules
{
    /// <summary>session 快照 URI 的保留 scheme。</summary>
    public const string Scheme = "dsh-session:";

    private static readonly System.Text.RegularExpressions.Regex PayloadPattern = new(
        "^[A-Za-z0-9_-]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex MentionPattern = new(
        @"@\[((?:\\.|[^\\\]])*)\]\((dsh-session:[^\s)]*)\)|(dsh-session:[A-Za-z0-9_-]+)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex EscapePattern = new(
        @"\\(.)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>把任意 session id 编码成无损规范 URI。</summary>
    public static string Encode(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return Scheme + ToBase64Url(Encoding.UTF8.GetBytes(QuoteJsonString(sessionId)));
    }

    /// <summary>解码并校验一个规范 session-reference URI。</summary>
    public static string Decode(string uri)
    {
        if (uri is null || !uri.StartsWith(Scheme, StringComparison.Ordinal)) throw Invalid(uri);
        var payload = uri[Scheme.Length..];
        if (!PayloadPattern.IsMatch(payload)) throw Invalid(uri);
        try
        {
            var bytes = FromBase64Url(payload);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.String) throw new FormatException("decoded session id is not a string");
            var sessionId = document.RootElement.GetString()!;
            if (Encode(sessionId) != uri) throw new FormatException("URI is not canonical");
            return sessionId;
        }
        catch (Exception error) when (error is FormatException or JsonException or DecoderFallbackException)
        {
            throw Invalid(uri);
        }
    }

    /// <summary>渲染一个可转义的 `@[label](uri)` 提及。</summary>
    public static string FormatMention(string sessionId, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return $"@[{EscapeLabel(label ?? sessionId)}]({Encode(sessionId)})";
    }

    /// <summary>把 Markdown 提及与裸 URI 抽成可读文本与结构化引用。</summary>
    public static ParsedSessionReferenceText ParseText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var references = new List<ParsedSessionReference>();
        var rendered = MentionPattern.Replace(text, match =>
        {
            var uri = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
            var sessionId = Decode(uri);
            var label = match.Groups[1].Success ? EscapePattern.Replace(match.Groups[1].Value, "$1") : sessionId;
            references.Add(new ParsedSessionReference(sessionId, label));
            return $"@{label}";
        });
        return new ParsedSessionReferenceText(rendered, references);
    }

    /// <summary>序列化 JSON，并把字面 `&lt;` 写成 `\u003c` 以避开 XML 风格的开标签。</summary>
    public static string StringifyTagSafeJson(JsonNode value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            value.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan).Replace("<", "\\u003c", StringComparison.Ordinal);
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string payload)
    {
        var padded = payload.Replace('-', '+').Replace('_', '/');
        padded += (payload.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(padded);
    }

    private static string QuoteJsonString(string value)
    {
        var builder = new StringBuilder(value.Length + 2).Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20) builder.Append("\\u").Append(((int)character).ToString("x4"));
                    else builder.Append(character);
                    break;
            }
        }
        return builder.Append('"').ToString();
    }

    private static string EscapeLabel(string label) =>
        System.Text.RegularExpressions.Regex.Replace(label, @"[\\\]]", match => "\\" + match.Value);

    private static SessionReferenceUriException Invalid(string? uri) =>
        new($"invalid session reference URI {QuoteJsonString(uri ?? "null")}");
}
