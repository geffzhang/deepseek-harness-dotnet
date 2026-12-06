namespace Dsh.AgentLoop;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>会话自身 catalog facts 的只读投影。</summary>
public sealed class SubagentCatalogProjectionUnit : ProjectionUnit
{
    private const string InheritedEventCountKey = "inheritedEventCount";
    private const string EntriesKey = "entries";

    public const string ProjectionKey = "subagentCatalog";

    public static SubagentCatalogProjectionUnit Instance { get; } = new();

    public override string Key => ProjectionKey;

    public override IConfigSchema StateSchema => SubagentCatalogStateSchema.Instance;

    public override int StateVersion => 1;

    public override ProjectionWire Wire { get; } = new(
        SubagentCatalogStateSchema.ViewSchema,
        static state => state is JsonObject data && data[EntriesKey] is JsonArray entries
            ? entries.DeepClone()
            : throw new InvalidOperationException("invalid subagent catalog projection state"));

    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (inheritedEventCount.Value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inheritedEventCount));
        }

        return new JsonObject
        {
            [InheritedEventCountKey] = JsonValue.Create(inheritedEventCount.Value),
            [EntriesKey] = new JsonArray(),
        };
    }

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        if (sessionEvent is not UnknownSessionEvent catalogEvent
            || !string.Equals(catalogEvent.EventType, SubagentCatalog.EventType, StringComparison.Ordinal))
        {
            return state;
        }

        var parsedState = SubagentCatalogStateSchema.ParseState(state);
        if (catalogEvent.Seq.Value < parsedState.InheritedEventCount)
        {
            return state;
        }

        try
        {
            var entry = ParseEventData(catalogEvent.Data);
            if (parsedState.Entries.Any(existing =>
                    existing is JsonObject item
                    && string.Equals(item["id"]?.GetValue<string>(), entry["id"]?.GetValue<string>(), StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("catalog child id is duplicated");
            }

            parsedState.Entries.Add((JsonNode)entry);
            return parsedState.State;
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidOperationException(
                $"invalid persisted subagent catalog at session seq {catalogEvent.Seq.Value}",
                error);
        }
    }

    private static JsonObject ParseEventData(object? data)
    {
        var node = JsonNodes.To(data);
        if (node is not JsonObject payload
            || !TryReadInteger(payload["version"], out var version)
            || !TryReadString(payload["childId"], out var childId)
            || string.IsNullOrWhiteSpace(childId)
            || !TryReadInteger(payload["childCreatedAt"], out var createdAt)
            || createdAt < 0
            || createdAt > SessionPositions.MaxSafeInteger
            || !TryReadString(payload["mode"], out var mode))
        {
            throw new InvalidOperationException("catalog event has invalid required fields");
        }

        var labelPresent = payload.TryGetPropertyValue("label", out var labelNode);
        var label = labelPresent && labelNode is not null
            ? TryReadString(labelNode, out var labelValue)
                ? labelValue
                : throw new InvalidOperationException("catalog event label must be a string")
            : null;

        var modeIsValid = (version is 0 or 1)
            ? mode switch
            {
                "one-shot" => true,
                "continuable" => label is not null,
                "unknown" => version == 1,
                _ => false,
            }
            : version == 2 && string.Equals(mode, "external", StringComparison.Ordinal);
        if (!modeIsValid
            || (version == 0 && mode == "unknown")
            || (labelPresent && labelNode is null)
            || payload.Any(pair => pair.Key is not "version" and not "childId" and not "childCreatedAt" and not "mode" and not "label"))
        {
            throw new InvalidOperationException("catalog event has an unsupported or malformed schema");
        }

        var entry = new JsonObject
        {
            ["id"] = JsonValue.Create(childId),
            ["createdAt"] = JsonValue.Create(createdAt),
            ["mode"] = JsonValue.Create(mode),
        };
        if (label is not null)
        {
            entry["label"] = JsonValue.Create(label);
        }

        return entry;
    }

    internal static IReadOnlyList<SubagentCatalogEntry> ReadEntries(JsonNode? node)
    {
        if (node is not JsonArray entries)
        {
            throw new InvalidOperationException("subagent catalog projection view must be an array");
        }

        var result = new List<SubagentCatalogEntry>(entries.Count);
        foreach (var item in entries)
        {
            if (item is not JsonObject data
                || !TryReadString(data["id"], out var id)
                || string.IsNullOrWhiteSpace(id)
                || !TryReadInteger(data["createdAt"], out var createdAt)
                || createdAt < 0
                || createdAt > SessionPositions.MaxSafeInteger
                || !TryReadString(data["mode"], out var mode))
            {
                throw new InvalidOperationException("subagent catalog projection entry is malformed");
            }

            var labelPresent = data.TryGetPropertyValue("label", out var labelNode);
            var label = labelPresent && labelNode is not null
                ? TryReadString(labelNode, out var labelValue)
                    ? labelValue
                    : throw new InvalidOperationException("subagent catalog projection label is malformed")
                : null;
            if ((mode == "continuable" && label is null)
                || mode is not "one-shot" and not "continuable" and not "unknown" and not "external"
                || (labelPresent && labelNode is null)
                || data.Any(pair => pair.Key is not "id" and not "createdAt" and not "mode" and not "label"))
            {
                throw new InvalidOperationException("subagent catalog projection entry is malformed");
            }

            result.Add(new SubagentCatalogEntry(
                new SessionId(id),
                createdAt,
                ParseMode(mode),
                label));
        }

        return result;
    }

    internal static SubagentCatalogMode ParseMode(string value) => value switch
    {
        "one-shot" => SubagentCatalogMode.OneShot,
        "continuable" => SubagentCatalogMode.Continuable,
        "unknown" => SubagentCatalogMode.Unknown,
        "external" => SubagentCatalogMode.External,
        _ => throw new InvalidOperationException($"unsupported subagent catalog mode {value}"),
    };

    internal static bool TryReadString(JsonNode? node, out string value)
    {
        value = string.Empty;
        return node is JsonValue json && json.TryGetValue(out value!);
    }

    internal static bool TryReadInteger(JsonNode? node, out long value)
    {
        value = 0;
        if (node is not JsonValue json)
        {
            return false;
        }

        if (json.TryGetValue<long>(out value))
        {
            return true;
        }

        if (json.TryGetValue<int>(out var integer))
        {
            value = integer;
            return true;
        }

        if (json.TryGetValue<double>(out var real)
            && double.IsFinite(real)
            && Math.Truncate(real) == real
            && real >= long.MinValue
            && real <= long.MaxValue)
        {
            value = (long)real;
            return true;
        }

        return json.TryGetValue<JsonElement>(out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt64(out value);
    }
}

internal sealed class SubagentCatalogStateSchema : IConfigSchema
{
    public static SubagentCatalogStateSchema Instance { get; } = new();

    public static IConfigSchema ViewSchema { get; } = new SubagentCatalogViewSchema();

    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonNode node)
        {
            return Invalid("subagent catalog state must be a JSON object");
        }

        try
        {
            var state = ParseState(node);
            return ConfigValidationResult.Ok(state.State);
        }
        catch (InvalidOperationException error)
        {
            return Invalid(error.Message);
        }
    }

    public static (JsonObject State, long InheritedEventCount, JsonArray Entries) ParseState(JsonNode? node)
    {
        if (node is not JsonObject state
            || !state.TryGetPropertyValue("inheritedEventCount", out var inheritedNode)
            || !SubagentCatalogProjectionUnit.TryReadInteger(inheritedNode, out var inheritedEventCount)
            || inheritedEventCount < 0
            || inheritedEventCount > SessionPositions.MaxSafeInteger
            || !state.TryGetPropertyValue("entries", out var entriesNode)
            || entriesNode is not JsonArray entries
            || state.Any(pair => pair.Key is not "inheritedEventCount" and not "entries"))
        {
            throw new InvalidOperationException("subagent catalog state is malformed");
        }

        var normalizedEntries = new JsonArray();
        foreach (var entry in entries)
        {
            var parsed = SubagentCatalogProjectionUnit.ReadEntries(new JsonArray(entry?.DeepClone()));
            var item = parsed.Single();
            var normalized = new JsonObject
            {
                ["id"] = JsonValue.Create(item.Id.Value),
                ["createdAt"] = JsonValue.Create(item.CreatedAt),
                ["mode"] = JsonValue.Create(ModeText(item.Mode)),
            };
            if (item.Label is not null)
            {
                normalized["label"] = JsonValue.Create(item.Label);
            }

            normalizedEntries.Add((JsonNode)normalized);
        }

        return (
            new JsonObject
            {
                ["inheritedEventCount"] = JsonValue.Create(inheritedEventCount),
                ["entries"] = normalizedEntries,
            },
            inheritedEventCount,
            normalizedEntries);
    }

    private static string ModeText(SubagentCatalogMode mode) => mode switch
    {
        SubagentCatalogMode.OneShot => "one-shot",
        SubagentCatalogMode.Continuable => "continuable",
        SubagentCatalogMode.Unknown => "unknown",
        SubagentCatalogMode.External => "external",
        _ => throw new InvalidOperationException("unsupported subagent catalog mode"),
    };

    private static ConfigValidationResult Invalid(string message) =>
        ConfigValidationResult.Invalid(new ConfigIssue(message));
}

internal sealed class SubagentCatalogViewSchema : IConfigSchema
{
    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonNode node)
        {
            return ConfigValidationResult.Invalid(
                new ConfigIssue("subagent catalog view must be a JSON array"));
        }

        try
        {
            var entries = SubagentCatalogProjectionUnit.ReadEntries(node);
            var normalized = new JsonArray();
            foreach (var entry in entries)
            {
                var mode = entry.Mode switch
                {
                    SubagentCatalogMode.OneShot => "one-shot",
                    SubagentCatalogMode.Continuable => "continuable",
                    SubagentCatalogMode.Unknown => "unknown",
                    SubagentCatalogMode.External => "external",
                    _ => throw new InvalidOperationException("unsupported subagent catalog mode"),
                };
                var item = new JsonObject
                {
                    ["id"] = JsonValue.Create(entry.Id.Value),
                    ["createdAt"] = JsonValue.Create(entry.CreatedAt),
                    ["mode"] = JsonValue.Create(mode),
                };
                if (entry.Label is not null)
                {
                    item["label"] = JsonValue.Create(entry.Label);
                }

                normalized.Add((JsonNode)item);
            }

            return ConfigValidationResult.Ok(normalized);
        }
        catch (InvalidOperationException error)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue(error.Message));
        }
    }
}
