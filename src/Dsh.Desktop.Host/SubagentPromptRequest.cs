namespace Dsh.Desktop.Host;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Rpc.Host;
using Dsh.Session;
using Dsh.Tools;

internal sealed record SubagentPromptRequest(SessionId Parent, SessionId Child, string RequestId,
    bool Steer, string? TimeZone, JsonArray Content)
{
    internal const string Endpoint = "subagents/prompt";

    internal static SubagentPromptRequest Parse(IReadOnlyDictionary<string, object?> arguments)
    {
        if (arguments.GetValueOrDefault("request") is not JsonElement { ValueKind: JsonValueKind.Object } raw)
            throw Invalid("request", "Expected a prompt object");

        var issues = new JsonArray();
        foreach (var field in new[] { "parentSessionId", "childSessionId" })
        {
            if (!raw.TryGetProperty(field, out var id) || id.ValueKind != JsonValueKind.String)
            {
                var received = id.ValueKind switch
                {
                    JsonValueKind.True or JsonValueKind.False => "boolean",
                    _ => id.ValueKind.ToString().ToLowerInvariant(),
                };
                issues.Add((JsonNode)new JsonObject
                {
                    ["expected"] = "string", ["code"] = "invalid_type", ["path"] = new JsonArray(field),
                    ["message"] = $"Invalid input: expected string, received {received}",
                });
            }
            else if (id.GetString()!.Length == 0)
                issues.Add((JsonNode)new JsonObject
                {
                    ["origin"] = "string", ["code"] = "too_small", ["minimum"] = 1, ["inclusive"] = true,
                    ["path"] = new JsonArray(field), ["message"] = "Too small: expected string to have >=1 characters",
                });
        }
        var delivery = Text(raw, "delivery");
        if (Text(raw, "mode") != "continuable") issues.Add((JsonNode)Choice("mode", "continuable"));
        if (delivery is not ("queue" or "steer")) issues.Add((JsonNode)Choice("delivery", "queue", "steer"));
        if (issues.Count != 0) throw BadRequest(issues);
        var rpcId = Text(raw, "requestId") ?? throw Invalid("requestId", "Expected a string");

        string? zone = null;
        if (raw.TryGetProperty("clientTimeZone", out var zoneNode))
        {
            if (zoneNode.ValueKind != JsonValueKind.String) throw Invalid("clientTimeZone", "Expected a string");
            var value = zoneNode.GetString()!;
            zone = ClientTimeZone.Canonicalize(value, SystemZone.Instance)
                ?? throw new RemoteInvocationException(Endpoint, "subagent/invalid-time-zone",
                    "clientTimeZone must be UTC or a valid IANA Area/Location name") { Details = new() { ["value"] = value } };
        }
        if (!raw.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            throw Invalid("content", "Expected an array of prompt parts");
        var parts = new JsonArray();
        foreach (var part in content.EnumerateArray())
        {
            if (Text(part, "type") == "text" && Text(part, "text") is { } text)
                parts.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = text });
            else if (Text(part, "type") == "image" && Text(part, "data") is { } data && Text(part, "mediaType") is { } media
                && !part.TryGetProperty("attachment", out _))
            {
                var image = new JsonObject { ["type"] = "image", ["mimeType"] = media, ["data"] = data };
                if (part.TryGetProperty("name", out _))
                    image["name"] = Text(part, "name") ?? throw Invalid("content", "Expected an image name");
                parts.Add((JsonNode)image);
            }
            else throw Invalid("content", "Expected text or an inline image");
        }
        return new(new(Text(raw, "parentSessionId")!), new(Text(raw, "childSessionId")!), rpcId, delivery == "steer", zone, parts);
    }

    private static JsonObject Choice(string field, params string[] choices) => new()
    {
        ["code"] = "invalid_value", ["values"] = new JsonArray(choices.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
        ["path"] = new JsonArray(field), ["message"] = choices.Length == 1 ? $"Invalid input: expected \"{choices[0]}\""
            : $"Invalid option: expected one of {string.Join("|", choices.Select(s => $"\"{s}\""))}",
    };

    private static RemoteInvocationException Invalid(string field, string message) =>
        BadRequest(new JsonArray(new JsonObject { ["path"] = new JsonArray(field), ["message"] = message }));

    private static RemoteInvocationException BadRequest(JsonArray issues) =>
        new(Endpoint, "gateway/bad-request", "invalid payload for subagent.prompt") { Details = new() { ["issues"] = issues } };

    private static string? Text(JsonElement obj, string field) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(field, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed class SystemZone : ITimeZoneCanonicalizer
    {
        internal static readonly SystemZone Instance = new();
        private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

        private SystemZone()
        {
            // Invariant globalization cannot resolve IANA aliases on Windows.
            using var reader = new StreamReader(typeof(SystemZone).Assembly.GetManifestResourceStream("Dsh.Desktop.Host.BrowserZones")
                ?? throw new InvalidOperationException("Missing browser time-zone data"));
            while (reader.ReadLine() is { } line)
            {
                var separator = line.IndexOf('=');
                _names.Add(line[..separator], line[(separator + 1)..]);
            }
        }

        public string? Resolve(string zone) => _names.GetValueOrDefault(zone);
    }
}
