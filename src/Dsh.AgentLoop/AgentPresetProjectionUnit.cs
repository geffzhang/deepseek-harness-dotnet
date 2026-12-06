namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>从创建头和后续选择还原会话当前的 preset，不判断选择是否独立。</summary>
public sealed class AgentPresetProjectionUnit : ProjectionUnit
{
    public const string ProjectionKey = "agentPreset";
    public const string EventType = "agent-preset/selected";

    public static AgentPresetProjectionUnit Instance { get; } = new();

    private AgentPresetProjectionUnit()
    {
        Wire = new(StateSchema, static state => state);
    }

    public override string Key => ProjectionKey;
    public override int StateVersion => 1;
    public override IConfigSchema StateSchema { get; } = new PresetSchema();
    public override ProjectionWire Wire { get; }

    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        JsonValue.Create(header.AgentPreset);

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        if (sessionEvent is not UnknownSessionEvent { EventType: EventType } selected)
        {
            return state;
        }

        if (JsonNodes.To(selected.Data) is not JsonObject data
            || data[ProjectionKey] is not JsonValue value
            || !value.TryGetValue<string>(out var preset))
        {
            throw new InvalidOperationException(
                $"invalid {EventType} at seq {selected.Seq.Value}: data.agentPreset must be a string");
        }

        return JsonValue.Create(preset);
    }

    private sealed class PresetSchema : IConfigSchema
    {
        public ConfigValidationResult Validate(object? value) =>
            value is null || (value is JsonValue json && json.TryGetValue<string>(out _))
                ? ConfigValidationResult.Ok(value)
                : ConfigValidationResult.Invalid(new ConfigIssue("agentPreset must be a string or null"));
    }
}
