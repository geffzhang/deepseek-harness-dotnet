namespace Dsh.AgentLoop;

using Dsh.Cordis;

/// <summary>Deployment-owned preset choices for one delegation tool
/// （对齐上游 <c>packages/subagent/tool-subagent/src/preset-selection.ts</c>）。</summary>
/// <param name="AgentPreset">Default independent preset; omission inherits the parent when the model makes no selection.</param>
/// <param name="AllowedAgentPresets">Non-empty allowlist exposing <c>agent_preset</c> to the model; omission disables model selection.</param>
public sealed record SubagentPresetSelectionConfig(
    string? AgentPreset = null,
    IReadOnlyList<string>? AllowedAgentPresets = null);

/// <summary>
/// Validates configured preset references and resolves untrusted <c>agent_preset</c> tool arguments
/// against the allowlist before starting an activation.
/// </summary>
/// <remarks>
/// 上游 <c>validate(ctx)</c> 是异步的（远程读取 preset 文档）；本仓注册表的
/// <see cref="AgentPresetComposition.ReadDocument"/> 是本地同步读，因此 <see cref="Validate"/>
/// 同步完成并能在工具发布前响亮失败。
/// </remarks>
public sealed class SubagentPresetSelection
{
    private readonly SubagentPresetSelectionConfig _config;
    private readonly string[] _choices;
    private string[] _descriptions = [];

    public SubagentPresetSelection(SubagentPresetSelectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.AgentPreset is { } fallback && string.IsNullOrWhiteSpace(fallback))
            throw new InvalidOperationException("tool-subagent: agentPreset must be non-empty");

        var allowed = config.AllowedAgentPresets;
        if (allowed is not null)
        {
            if (allowed.Count == 0 || allowed.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("tool-subagent: allowedAgentPresets must be a non-empty list of preset ids");
            if (allowed.Distinct(StringComparer.Ordinal).Count() != allowed.Count)
                throw new InvalidOperationException("tool-subagent: allowedAgentPresets contains duplicate preset ids");
            if (config.AgentPreset is { } selected && !allowed.Contains(selected, StringComparer.Ordinal))
                throw new InvalidOperationException("tool-subagent: agentPreset must be included in allowedAgentPresets");
        }

        _config = config;
        _choices = allowed?.ToArray() ?? [];
    }

    /// <summary>Whether this tool requires the preset service and an independently composing provider.</summary>
    public bool Configured => _config.AgentPreset is not null || _config.AllowedAgentPresets is not null;

    /// <summary>Preset ids advertised in the model parameter; null disables the selector.</summary>
    public IReadOnlyList<string>? Choices => _config.AllowedAgentPresets is null ? null : _choices;

    /// <summary>Model-visible selection guidance and configured preset descriptions.</summary>
    public string Description
    {
        get
        {
            var fallback = _config.AgentPreset is null
                ? "Omit to inherit the parent agent's current preset."
                : $"Omit to use {_config.AgentPreset}.";
            return "Agent preset for this child. " + fallback
                + (_descriptions.Length == 0 ? "" : " Available presets: " + string.Join("; ", _descriptions));
        }
    }

    /// <summary>Reads declared preset documents before publishing the tool.</summary>
    public void Validate(AgentPresetComposition? presets)
    {
        if (!Configured) return;
        if (presets is null)
            throw new InvalidOperationException("tool-subagent: agent preset selection requires the agent-presets service");

        var ids = new List<string>();
        if (_config.AgentPreset is { } fallback && !ids.Contains(fallback, StringComparer.Ordinal))
            ids.Add(fallback);
        foreach (var choice in _choices)
            if (!ids.Contains(choice, StringComparer.Ordinal)) ids.Add(choice);

        var descriptions = new List<string>();
        foreach (var id in ids)
        {
            var document = presets.ReadDocument(id);
            if (Choices is not null && Choices.Contains(id, StringComparer.Ordinal) && document.Description is { } text)
                descriptions.Add($"{id}: {text}");
        }
        _descriptions = descriptions.ToArray();
    }

    /// <summary>Rejects providers that inherit conversation history or lack independent preset support.</summary>
    public void AssertProvider(ISubagentProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (Configured && (!provider.Capabilities.SupportsAgentPreset || provider.InheritsParentContext))
            throw new InvalidOperationException(
                $"tool-subagent: provider \"{provider.Name}\" does not support independent agent preset selection");
    }

    /// <summary>Validates model input and applies the deployment default.</summary>
    public string? Resolve(IReadOnlyDictionary<string, object?> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!args.TryGetValue("agent_preset", out var value) || value is null)
            return _config.AgentPreset;
        var choices = Choices
            ?? throw new InvalidOperationException("agent_preset selection is disabled for this tool instance");
        if (value is not string text || !choices.Contains(text, StringComparer.Ordinal))
            throw new InvalidOperationException($"agent_preset must be one of: {string.Join(", ", choices)}");
        return text;
    }
}
