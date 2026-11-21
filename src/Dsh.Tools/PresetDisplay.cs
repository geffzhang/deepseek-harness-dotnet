namespace Dsh.Tools;

/// <summary>一条内置预设的显示文案对应的字典键（上游 <c>BuiltInPresetCopyKey</c>）。</summary>
public enum BuiltInPresetCopyKey
{
    /// <summary>standard 的名称。</summary>
    PresetStandardName,

    /// <summary>standard 的描述。</summary>
    PresetStandardDescription,

    /// <summary>ptc 的名称。</summary>
    PresetPtcName,

    /// <summary>ptc 的描述。</summary>
    PresetPtcDescription,

    /// <summary>minimal 的名称。</summary>
    PresetMinimalName,

    /// <summary>minimal 的描述。</summary>
    PresetMinimalDescription,

    /// <summary>cordis 的名称。</summary>
    PresetCordisName,

    /// <summary>cordis 的描述。</summary>
    PresetCordisDescription,
}

/// <summary>解析显示文案所需的预设名册字段（上游 <c>PresetDisplaySource</c>）。</summary>
/// <param name="Id">稳定的预设 id。</param>
/// <param name="Name">预设自己公布的未本地化名称；<see langword="null"/> 表示没有公布。</param>
/// <param name="Description">预设自己公布的未本地化描述；<see langword="null"/> 表示没有。</param>
public sealed record PresetDisplaySource(string Id, string? Name = null, string? Description = null);

/// <summary>给定语言下解析出的显示文案（上游 <c>PresetDisplayText</c>）。</summary>
/// <param name="Name">本地化的内置名，或预设自己的兜底名。</param>
/// <param name="Description">本地化的内置描述，或预设自己的描述；<see langword="null"/> 表示不带这一项。</param>
public sealed record PresetDisplayText(string Name, string? Description);

/// <summary>
/// 名册预设的显示文案解析（上游
/// <c>preset/agent-preset-registry/src/display.ts</c>）：内置预设定 id 走字典键，
/// 用户自定义的元数据**永不翻译**。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么"用户自定义不翻译"是硬规则。</b> 用户给自己的模式起的名字是他自己写的字，
/// 翻成别的语言等于改写了他说的话。所以只有"**内置且未公布名称**"的预设才走字典。
/// <para>
/// <b>⚠️ <c>name</c> 缺席与空串是两个不同分支。</b> 缺席（<see langword="null"/>）才可能命中内置；
/// 空串是"公布了、但内容为空"，属于用户自定义，照原样用。C# 必须用 <c>string?</c> 而不是
/// <c>IsNullOrEmpty</c> 判断。
/// </para>
/// <para>
/// <b>⚠️ 描述缺席时不带这一项。</b> 上游用展开语法省略字段；C# 用 <see langword="null"/> 表达
/// "这一项不存在"，判据按"描述为 null"钉。
/// </para>
/// </remarks>
public static class PresetDisplay
{
    private sealed record LocaleKeys(BuiltInPresetCopyKey Name, BuiltInPresetCopyKey Description);

    private static readonly Dictionary<string, LocaleKeys> BuiltInPresetKeys = new(StringComparer.Ordinal)
    {
        ["standard"] = new(BuiltInPresetCopyKey.PresetStandardName, BuiltInPresetCopyKey.PresetStandardDescription),
        ["ptc"] = new(BuiltInPresetCopyKey.PresetPtcName, BuiltInPresetCopyKey.PresetPtcDescription),
        ["minimal"] = new(BuiltInPresetCopyKey.PresetMinimalName, BuiltInPresetCopyKey.PresetMinimalDescription),
        ["cordis"] = new(BuiltInPresetCopyKey.PresetCordisName, BuiltInPresetCopyKey.PresetCordisDescription),
    };

    /// <summary>
    /// 该名册行是否属于"字典承载其文案"的内置预设定。
    /// 内置预设不公布 <c>name</c>；自己命名的声明拥有自己的文案。
    /// </summary>
    public static bool IsBuiltInPreset(PresetDisplaySource preset) =>
        preset.Name is null && BuiltInPresetKeys.ContainsKey(preset.Id);

    /// <summary>解析预设显示文案，且不把用户自定义元数据变成可翻译的。</summary>
    /// <param name="preset">要渲染文案的名册行。</param>
    /// <param name="t">覆盖 <see cref="BuiltInPresetCopyKey"/> 的当前语言查表函数。</param>
    public static PresetDisplayText Text(PresetDisplaySource preset, Func<BuiltInPresetCopyKey, string> t)
    {
        if (IsBuiltInPreset(preset) && BuiltInPresetKeys.TryGetValue(preset.Id, out var keys))
        {
            return new PresetDisplayText(t(keys.Name), t(keys.Description));
        }

        return new PresetDisplayText(preset.Name ?? preset.Id, preset.Description);
    }
}
