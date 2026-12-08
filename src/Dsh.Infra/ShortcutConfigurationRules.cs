namespace Dsh.Infra;

/// <summary>应用外壳。</summary>
public enum ShortcutRuntime
{
    /// <summary>桌面外壳。</summary>
    Desktop,
    /// <summary>浏览器外壳。</summary>
    Web,
}

/// <summary>绑定被拒的分类。</summary>
public enum ShortcutIssue
{
    /// <summary>系统、编辑器或浏览器保留。</summary>
    Reserved,
    /// <summary>浏览器不接受该组合。</summary>
    UnsupportedBrowser,
    /// <summary>缺修饰键。</summary>
    ModifierRequired,
    /// <summary>二键 chord 在目标运行时不可用。</summary>
    UnsupportedKey,
}

/// <summary>命令的按 profile 默认绑定与固定占用。</summary>
public sealed record ShortcutDefinition(
    string Id,
    IReadOnlyDictionary<string, ShortcutBinding> Defaults,
    IReadOnlyList<ShortcutBinding>? Fixed = null);

/// <summary>一条已解析的偏好行。</summary>
public sealed record EffectiveShortcut(
    string Id,
    NormalizedShortcutBinding? Binding,
    bool Modified,
    IReadOnlyList<string> Conflicts,
    ShortcutIssue? Issue);

/// <summary>一条版本化偏好编辑；只作用于当前 profile。</summary>
public abstract record ShortcutEdit;

/// <summary>设置或显式解绑。</summary>
public sealed record SetShortcutEdit(string Id, ShortcutBinding? Binding) : ShortcutEdit;

/// <summary>删除一项覆盖。</summary>
public sealed record ResetShortcutEdit(string Id) : ShortcutEdit;

/// <summary>清空当前 profile 的全部覆盖。</summary>
public sealed record ResetAllShortcutEdit : ShortcutEdit;

/// <summary>一个 revision 下的偏好文档；未激活 profile 的覆盖保持原样。</summary>
public sealed record ShortcutDocument(
    int SchemaVersion,
    Dictionary<string, Dictionary<string, NormalizedShortcutBinding?>> Profiles);

/// <summary>偏好解析、冲突判定与单 profile 编辑；不依赖浏览器或运行时状态。</summary>
public static class ShortcutConfigurationRules
{
    private static readonly string[] ReservedKeys =
        ["Escape", "Tab", "Space", "Backspace", "Delete", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"];

    /// <summary>生成 profile 键。</summary>
    public static string ProfileKey(ShortcutRuntime runtime, ShortcutPlatform platform) =>
        $"{runtime.ToString().ToLowerInvariant()}:{platform.ToString().ToLowerInvariant()}";

    /// <summary>系统/编辑器/浏览器保留位判定，返回 null 表示允许。</summary>
    public static ShortcutIssue? BindingIssueFor(
        NormalizedShortcutBinding binding, ShortcutRuntime runtime, ShortcutPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (runtime == ShortcutRuntime.Desktop && platform is ShortcutPlatform.Windows or ShortcutPlatform.Macos)
            return null;
        if (binding.SecondCode is not null) return ShortcutIssue.UnsupportedKey;
        if (binding.Modifiers.Count == 0 || binding.Modifiers.All(value => value == "shift"))
            return ShortcutIssue.ModifierRequired;
        if (platform is ShortcutPlatform.Windows or ShortcutPlatform.Macos && binding.Modifiers.Count >= 3)
            return null;
        if (runtime == ShortcutRuntime.Web
            && platform is ShortcutPlatform.Windows or ShortcutPlatform.Macos
            && ShortcutBindingRules.IsWebBindingAllowed(binding, platform)) return null;

        var primary = binding.Modifiers.Contains(platform == ShortcutPlatform.Macos ? "meta" : "control");
        if (ReservedKeys.Contains(binding.Code, StringComparer.Ordinal)
            || (binding.Code == "Enter" && !binding.Modifiers.Contains("alt"))
            || (primary && binding.Code is "KeyC" or "KeyV" or "KeyX" or "KeyZ" or "KeyY" or "KeyQ" or "KeyH")
            || (primary && binding.Code == "KeyA" && !binding.Modifiers.Contains("shift"))
            || (platform != ShortcutPlatform.Macos
                && (binding.Modifiers.Contains("meta")
                    || (binding.Modifiers.Contains("alt") && binding.Code is "F4" or "F2")))
            || (platform == ShortcutPlatform.Macos
                && binding.Modifiers.Contains("control") && binding.Modifiers.Contains("meta"))
            || (platform == ShortcutPlatform.Macos
                && binding.Modifiers.Contains("alt") && !primary)) return ShortcutIssue.Reserved;
        if (runtime == ShortcutRuntime.Web && !ShortcutBindingRules.IsWebBindingAllowed(binding, platform))
            return ShortcutIssue.UnsupportedBrowser;
        return null;
    }

    /// <summary>取命令在当前 profile 的默认绑定。</summary>
    public static ShortcutBinding? ResolveDefault(
        ShortcutDefinition definition, ShortcutRuntime runtime, ShortcutPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Defaults.TryGetValue(ProfileKey(runtime, platform), out var binding) ? binding : null;
    }

    /// <summary>同修饰键下，相同组合或单键落在二键 chord 中即冲突。</summary>
    public static bool OverlappingBindings(NormalizedShortcutBinding left, NormalizedShortcutBinding right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (!left.Modifiers.SequenceEqual(right.Modifiers, StringComparer.Ordinal)) return false;
        if (left.SecondCode is not null && right.SecondCode is not null)
            return ShortcutBindingRules.BindingKey(left) == ShortcutBindingRules.BindingKey(right);
        return new[] { left.Code, left.SecondCode }
            .Any(code => code is not null && (code == right.Code || code == right.SecondCode));
    }

    /// <summary>覆盖优先于默认；冲突与注册顺序无关；固定绑定只占用、不生成可编辑行。</summary>
    public static IReadOnlyList<EffectiveShortcut> EffectiveShortcuts(
        IReadOnlyList<ShortcutDefinition> definitions, ShortcutDocument document,
        ShortcutRuntime runtime, ShortcutPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(document);
        var profile = ProfileKey(runtime, platform);
        var overrides = document.Profiles.TryGetValue(profile, out var rows)
            ? rows
            : new Dictionary<string, NormalizedShortcutBinding?>(StringComparer.Ordinal);
        var fixedBindings = definitions
            .Where(definition => definition.Fixed is not null)
            .SelectMany(definition => definition.Fixed!.Select(binding =>
                (definition.Id, Binding: ShortcutBindingRules.Normalize(binding, platform))))
            .ToArray();

        var editable = definitions
            .Where(definition => definition.Fixed is null)
            .Select(definition =>
            {
                var modified = overrides.ContainsKey(definition.Id);
                NormalizedShortcutBinding? binding;
                if (modified)
                {
                    binding = overrides[definition.Id];
                }
                else
                {
                    var declared = ResolveDefault(definition, runtime, platform);
                    binding = declared is null ? null : ShortcutBindingRules.Normalize(declared, platform);
                }
                var issue = binding is null ? null : BindingIssueFor(binding, runtime, platform);
                return new EffectiveShortcut(definition.Id, binding, modified, [], issue);
            })
            .ToArray();

        return editable.Select(row =>
        {
            var conflicts = new List<string>();
            if (row.Binding is not null)
            {
                conflicts.AddRange(editable
                    .Where(other => other.Id != row.Id
                        && other.Binding is not null
                        && other.Issue is null
                        && OverlappingBindings(other.Binding, row.Binding)
                        && (!row.Modified || other.Modified))
                    .Select(other => other.Id));
                conflicts.AddRange(fixedBindings
                    .Where(other => OverlappingBindings(other.Binding, row.Binding))
                    .Select(other => other.Id));
            }
            return row with { Conflicts = conflicts.Distinct(StringComparer.Ordinal).ToArray() };
        }).ToArray();
    }

    /// <summary>按当前 profile 应用编辑；其他 profile 与 schemaVersion 语义不变。</summary>
    public static ShortcutDocument Edit(
        ShortcutDocument document, ShortcutEdit edit, ShortcutRuntime runtime, ShortcutPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(edit);
        var schemaVersion = runtime == ShortcutRuntime.Desktop && platform is ShortcutPlatform.Macos or ShortcutPlatform.Windows
            ? 2
            : document.SchemaVersion;
        var profile = ProfileKey(runtime, platform);
        var profiles = new Dictionary<string, Dictionary<string, NormalizedShortcutBinding?>>(StringComparer.Ordinal);
        foreach (var (key, value) in document.Profiles)
            profiles[key] = new Dictionary<string, NormalizedShortcutBinding?>(value, StringComparer.Ordinal);
        var overrides = profiles.TryGetValue(profile, out var existing)
            ? existing
            : new Dictionary<string, NormalizedShortcutBinding?>(StringComparer.Ordinal);

        switch (edit)
        {
            case SetShortcutEdit set:
                overrides[set.Id] = set.Binding is null
                    ? null
                    : ShortcutBindingRules.Normalize(set.Binding, platform);
                break;
            case ResetShortcutEdit reset:
                overrides.Remove(reset.Id);
                break;
            case ResetAllShortcutEdit:
                overrides.Clear();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(edit));
        }
        profiles[profile] = overrides;
        return new ShortcutDocument(schemaVersion, profiles);
    }
}
