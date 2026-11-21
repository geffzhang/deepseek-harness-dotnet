namespace Dsh.Tools.Tests;

/// <summary>
/// 预设显示文案解析判据（上游 <c>preset/agent-preset-registry/tests/display.spec.ts</c> 3 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ "用户自定义不翻译"是硬规则。</b> 只有"内置且未公布 name"的预设定才走字典；
/// <c>name</c> 缺席与空串是两个不同分支。
/// </remarks>
public sealed class PresetDisplayTests
{
    /// <summary>把 enum 键还原成上游的 camelCase 键名，让期望串逐字对得上。</summary>
    private static string Lookup(BuiltInPresetCopyKey key) => key switch
    {
        BuiltInPresetCopyKey.PresetStandardName => "t:presetStandardName",
        BuiltInPresetCopyKey.PresetStandardDescription => "t:presetStandardDescription",
        BuiltInPresetCopyKey.PresetPtcName => "t:presetPtcName",
        BuiltInPresetCopyKey.PresetPtcDescription => "t:presetPtcDescription",
        BuiltInPresetCopyKey.PresetMinimalName => "t:presetMinimalName",
        BuiltInPresetCopyKey.PresetMinimalDescription => "t:presetMinimalDescription",
        BuiltInPresetCopyKey.PresetCordisName => "t:presetCordisName",
        BuiltInPresetCopyKey.PresetCordisDescription => "t:presetCordisDescription",
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    [Fact]
    public void ResolvesAShippedPresetThroughItsDictionaryKeys()
    {
        var text = PresetDisplay.Text(new PresetDisplaySource("standard"), Lookup);

        Assert.Equal("t:presetStandardName", text.Name);
        Assert.Equal("t:presetStandardDescription", text.Description);
    }

    [Fact]
    public void KeepsUserAuthoredMetadataUntranslated()
    {
        var text = PresetDisplay.Text(new PresetDisplaySource("mine", "我的模式", "自述"), Lookup);

        Assert.Equal("我的模式", text.Name);
        Assert.Equal("自述", text.Description);
    }

    [Fact]
    public void FallsBackToTheIdForAPresetPublishingNoMetadata()
    {
        // 不在内置集合里的系统 id 与自定义元数据同款：没有字典文案可解析。
        var future = PresetDisplay.Text(new PresetDisplaySource("future"), Lookup);
        Assert.Equal("future", future.Name);
        Assert.Null(future.Description);

        var bare = PresetDisplay.Text(new PresetDisplaySource("bare"), Lookup);
        Assert.Equal("bare", bare.Name);
        Assert.Null(bare.Description);
    }

    [Fact]
    public void AnEmptyPublishedNameIsUserAuthoredNotBuiltIn()
    {
        // 空串是"公布了、内容为空"，属自定义；不能被当成缺席去命中字典。
        Assert.False(PresetDisplay.IsBuiltInPreset(new PresetDisplaySource("standard", string.Empty)));
        Assert.True(PresetDisplay.IsBuiltInPreset(new PresetDisplaySource("standard")));

        var text = PresetDisplay.Text(new PresetDisplaySource("standard", string.Empty), Lookup);
        Assert.Equal(string.Empty, text.Name);
    }
}
