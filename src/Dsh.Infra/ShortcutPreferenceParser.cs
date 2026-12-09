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

    /// <summary>校验 Desktop IPC 收到的一条偏好编辑。</summary>
    public static ShortcutEdit ParseEdit(JsonNode? node)
    {
        if (node is not JsonObject value) throw new InvalidDataException("Invalid shortcut edit");
        if (TryString(value["type"], out var type) && type == "reset-all" && value.Count == 1)
            return new ResetAllShortcutEdit();
        if (!TryString(value["id"], out var id) || !CommandPattern().IsMatch(id))
            throw new InvalidDataException("Invalid shortcut command");
        if (TryString(value["type"], out type) && type == "reset" && value.Count == 2)
            return new ResetShortcutEdit(id);
        if (TryString(value["type"], out type) && type == "set" && value.Count == 3)
            return new SetShortcutEdit(id, ParseBinding(value["binding"]));
        throw new InvalidDataException("Invalid shortcut edit");
    }

    /// <summary>校验产品命令目录：id 唯一、profile 合法、固定绑定与默认不冲突。</summary>
    public static IReadOnlyList<ShortcutDefinition> ParseDefinitions(JsonNode? node)
    {
        if (node is not JsonArray array) throw new InvalidDataException("Invalid shortcut catalog");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var definitions = new List<ShortcutDefinition>();
        foreach (var entry in array)
        {
            if (entry is not JsonObject value
                || value.Any(property => property.Key is not ("id" or "defaults" or "fixed"))
                || !TryString(value["id"], out var id)
                || !CommandPattern().IsMatch(id)
                || !ids.Add(id)
                || value["defaults"] is not JsonObject defaultsNode)
                throw new InvalidDataException("Invalid shortcut definition");

            var defaults = new Dictionary<string, ShortcutBinding>(StringComparer.Ordinal);
            if (value.ContainsKey("fixed"))
            {
                if (value["fixed"] is not JsonArray fixedArray
                    || fixedArray.Count == 0
                    || defaultsNode.Count > 0) throw new InvalidDataException("Invalid fixed shortcut definition");
                var fixedBindings = new List<ShortcutBinding>();
                foreach (var item in fixedArray)
                {
                    var parsed = ParseBinding(item)
                        ?? throw new InvalidDataException("Invalid fixed shortcut binding");
                    fixedBindings.Add(parsed);
                }
                definitions.Add(new ShortcutDefinition(id, defaults, fixedBindings));
                continue;
            }

            foreach (var (profile, candidate) in defaultsNode)
            {
                if (!ProfilePattern().IsMatch(profile))
                    throw new InvalidDataException("Invalid shortcut profile");
                var parsed = ParseBinding(candidate)
                    ?? throw new InvalidDataException("Invalid shortcut default");
                defaults[profile] = parsed;
            }
            definitions.Add(new ShortcutDefinition(id, defaults));
        }

        foreach (var runtime in new[] { ShortcutRuntime.Desktop, ShortcutRuntime.Web })
        {
            foreach (var platform in new[] { ShortcutPlatform.Macos, ShortcutPlatform.Windows, ShortcutPlatform.Linux })
            {
                var bindings = new List<NormalizedShortcutBinding>();
                foreach (var definition in definitions)
                {
                    var declared = ShortcutConfigurationRules.ResolveDefault(definition, runtime, platform);
                    if (declared is null) continue;
                    var normalized = ShortcutBindingRules.Normalize(declared, platform);
                    if (bindings.Any(other => ShortcutConfigurationRules.OverlappingBindings(other, normalized))
                        || ShortcutConfigurationRules.BindingIssueFor(normalized, runtime, platform) is not null)
                        throw new InvalidDataException("Conflicting or reserved shortcut default");
                    bindings.Add(normalized);
                }
            }
        }
        return definitions;
    }

    private static bool TryString(JsonNode? node, out string value)
    {
        if (node is JsonValue text && text.TryGetValue<string>(out var raw))
        {
            value = raw;
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static ShortcutDocumentParseResult Accepted(ShortcutDocument document) =>
        new(ShortcutDocumentStatus.Accepted, document);

    private static ShortcutDocumentParseResult Invalid() =>
        new(ShortcutDocumentStatus.Invalid, null);

    private static ShortcutDocumentParseResult Future() =>
        new(ShortcutDocumentStatus.Future, null);
}
