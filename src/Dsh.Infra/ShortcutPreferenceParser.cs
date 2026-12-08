namespace Dsh.Infra;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>偏好文档解析结果。</summary>
public enum ShortcutDocumentStatus
{
    /// <summary>已接受。</summary>
    Accepted,
    /// <summary>内容非法，保留原文档。</summary>
    Invalid,
    /// <summary>来自未来版本。</summary>
    Future,
}

/// <summary>解析结果与状态。</summary>
public sealed record ShortcutDocumentParseResult(
    ShortcutDocumentStatus Status,
    ShortcutDocument? Document);

/// <summary>快捷键偏好文档的 JSON 门禁；拒绝时保留原文档。</summary>
public static partial class ShortcutPreferenceParser
{
    private static readonly string[] AllowedBindingKeys = ["code", "secondCode", "modifiers"];
    private static readonly string[] AllowedModifierNames = ["primary", "control", "alt", "shift", "meta"];
    private static readonly string[] AllowedTopKeys = ["schemaVersion", "profiles"];

    [GeneratedRegex(@"^(desktop|web):(macos|windows|linux)$", RegexOptions.CultureInvariant)]
    private static partial Regex ProfilePattern();

    [GeneratedRegex(@"^[a-z][a-zA-Z0-9-]*(?:\.[a-zA-Z][a-zA-Z0-9-]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex CommandPattern();

    /// <summary>缺失文档等价于 schemaVersion 1 的空偏好。</summary>
    public static ShortcutDocumentParseResult ParseDocument(string? raw)
    {
        if (raw is null) return Accepted(new ShortcutDocument(1, []));

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(raw);
        }
        catch (JsonException)
        {
            return Invalid();
        }
        if (root is not JsonObject top || top.Count != 2
            || top.Any(property => !AllowedTopKeys.Contains(property.Key, StringComparer.Ordinal)))
            return Invalid();

        if (top["schemaVersion"] is JsonValue versionNode
            && versionNode.TryGetValue<int>(out var version)
            && version > 2) return Future();
        if (top["schemaVersion"] is not JsonValue versionValue
            || !versionValue.TryGetValue<int>(out var schemaVersion)
            || schemaVersion is < 1 or > 2
            || top["profiles"] is not JsonObject profilesNode) return Invalid();

        var profiles = new Dictionary<string, Dictionary<string, NormalizedShortcutBinding?>>(StringComparer.Ordinal);
        foreach (var (profileName, overridesNode) in profilesNode)
        {
            if (!ProfilePattern().IsMatch(profileName) || overridesNode is not JsonObject overrides)
                return Invalid();
            var bindings = new Dictionary<string, NormalizedShortcutBinding?>(StringComparer.Ordinal);
            foreach (var (id, bindingNode) in overrides)
            {
                if (!CommandPattern().IsMatch(id)) return Invalid();
                var parsed = ParseBinding(bindingNode);
                if (schemaVersion == 1 && parsed?.SecondCode is not null) return Invalid();
                bindings[id] = parsed is null ? null : ShortcutBindingRules.Normalize(parsed, ShortcutPlatform.Windows);
            }
            profiles[profileName] = bindings;
        }
        return Accepted(new ShortcutDocument(schemaVersion, profiles));
    }

    /// <summary>解析单条绑定：null 是显式解绑，未知字段与非法 code 都拒绝。</summary>
    public static ShortcutBinding? ParseBinding(JsonNode? node)
    {
        if (node is null) return null;
        if (node is not JsonObject value
            || value.Any(property => !AllowedBindingKeys.Contains(property.Key, StringComparer.Ordinal))
            || value["code"] is not JsonValue codeNode
            || !codeNode.TryGetValue<string>(out var code)
            || value["modifiers"] is not JsonArray modifierArray
            || (value.ContainsKey("secondCode")
                && (value["secondCode"] is not JsonValue secondNode
                    || !secondNode.TryGetValue<string>(out _))))
            throw new InvalidDataException("Invalid shortcut binding");

        var modifiers = new List<ShortcutModifier>();
        foreach (var item in modifierArray)
        {
            if (item is not JsonValue modifierNode
                || !modifierNode.TryGetValue<string>(out var modifierName)
                || !AllowedModifierNames.Contains(modifierName, StringComparer.Ordinal))
                throw new InvalidDataException("Invalid shortcut binding");
            modifiers.Add(modifierName switch
            {
                "primary" => ShortcutModifier.Primary,
                "control" => ShortcutModifier.Control,
                "alt" => ShortcutModifier.Alt,
                "shift" => ShortcutModifier.Shift,
                _ => ShortcutModifier.Meta,
            });
        }

        var secondCode = value.ContainsKey("secondCode")
            && value["secondCode"] is JsonValue second && second.TryGetValue<string>(out var secondText)
                ? secondText
                : null;
        var binding = new ShortcutBinding(code, secondCode, modifiers);
        ShortcutBindingRules.Normalize(binding, ShortcutPlatform.Windows);
        return binding;
    }

    private static ShortcutDocumentParseResult Accepted(ShortcutDocument document) =>
        new(ShortcutDocumentStatus.Accepted, document);

    private static ShortcutDocumentParseResult Invalid() =>
        new(ShortcutDocumentStatus.Invalid, null);

    private static ShortcutDocumentParseResult Future() =>
        new(ShortcutDocumentStatus.Future, null);
}
