namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Desktop.Host;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// N037 原生设置卡片 headless 判据（对齐上游 limits／model-selection 卡片交互）：
/// 上限编辑与错误提示、独立重置、开关与候选勾选、目录重试、保存卡片与放弃草稿。
/// </summary>
public sealed class DesktopSubagentSettingsCardViewTests
{
    [AvaloniaFact]
    public void T3168CardControlsHiddenWhenOnlyPlainSettingsService()
    {
        var settings = new InMemorySettings(["sdk-child"]);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settings: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.True(window.FindControl<Button>("SettingsSavePresetButton")!.IsVisible);
        Assert.False(window.FindControl<TextBox>("SettingsMaxDepthInput")!.IsVisible);
        Assert.False(window.FindControl<CheckBox>("SettingsModelSelectionToggle")!.IsVisible);
        Assert.False(window.FindControl<Button>("SettingsSaveCardButton")!.IsVisible);
    }

    [AvaloniaFact]
    public void T3169EditsLimitsThroughUiAndShowsValidationError()
    {
        using var files = FileSystemFixture.Create("desktop-view-card-limits");
        var settings = new InMemoryCardSettings(files.PathOf("config.json"));

        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settingsCard: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var depth = window.FindControl<TextBox>("SettingsMaxDepthInput")!;
        var active = window.FindControl<TextBox>("SettingsMaxActiveInput")!;
        Assert.Equal("3", depth.Text);
        Assert.Equal("8", active.Text);

        depth.Text = "-0";
        Assert.True(settings.Card.Limits.State().MaxDepth.Invalid);
        Assert.Contains("maxDepth", window.FindControl<TextBlock>("SettingsErrorText")!.Text!, StringComparison.Ordinal);
        window.FindControl<Button>("SettingsSaveCardButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(File.Exists(files.PathOf("config.json")));

        depth.Text = "0";
        active.Text = "1";
        Assert.False(window.FindControl<TextBlock>("SettingsErrorText")!.IsVisible);
        window.FindControl<Button>("SettingsSaveCardButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(new SubagentLimitsSettings(0, 1), DesktopSubagentLimitsCard.Read(files.PathOf("config.json")));
        Assert.DoesNotContain("卡片有未保存草稿", window.FindControl<TextBlock>("SettingsStatusText")!.Text!, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void T3170ResetLimitsThroughUiRestoresDefaultsAndStagesClear()
    {
        using var files = FileSystemFixture.Create("desktop-view-card-reset");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [{"name":"desktop-subagent-limits","config":{"maxDepth":5,"maxActiveSubagents":12}}]
            """);
        var settings = new InMemoryCardSettings(path);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settingsCard: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        window.FindControl<TextBox>("SettingsMaxDepthInput")!.Text = "7";
        window.FindControl<Button>("SettingsResetLimitsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal("3", window.FindControl<TextBox>("SettingsMaxDepthInput")!.Text);
        Assert.Equal("8", window.FindControl<TextBox>("SettingsMaxActiveInput")!.Text);
        Assert.Equal(5, DesktopSubagentLimitsCard.Read(path).MaxDepth);

        window.FindControl<Button>("SettingsSaveCardButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(SubagentLimitsSettings.Defaults, DesktopSubagentLimitsCard.Read(path));
    }

    [AvaloniaFact]
    public void T3171ToggleModelSelectionAndCandidateThroughUiSavesCard()
    {
        using var files = FileSystemFixture.Create("desktop-view-card-model");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [{"name":"desktop-subagent-providers","config":{"providers":[
              {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh","model":"m1"}
            ]}}]
            """);
        var settings = new InMemoryCardSettings(path);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settingsCard: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var toggle = window.FindControl<CheckBox>("SettingsModelSelectionToggle")!;
        Assert.False(toggle.IsChecked);
        Assert.Contains("目录：ready（候选 1）", window.FindControl<TextBlock>("SettingsCatalogStatusText")!.Text!, StringComparison.Ordinal);

        toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Assert.True(toggle.IsChecked);
        Assert.Contains("启用模型选择需至少一条授权路由", window.FindControl<TextBlock>("SettingsStatusText")!.Text!, StringComparison.Ordinal);

        var candidates = window.FindControl<StackPanel>("SettingsModelCandidates")!;
        Assert.Single(candidates.Children.OfType<CheckBox>());
        candidates.Children.OfType<CheckBox>().Single().RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        window.FindControl<Button>("SettingsSaveCardButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var accepted = DesktopSubagentModelSelectionCard.Read(path);
        Assert.True(accepted.Enabled);
        Assert.Equal([new AllowedSubagentModel("sdk-child", "m1")], accepted.AllowedModels);
    }

    [AvaloniaFact]
    public void T3172RetryCatalogThroughUiReloadsConfiguredProviders()
    {
        using var files = FileSystemFixture.Create("desktop-view-card-catalog");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, "[]");
        var settings = new InMemoryCardSettings(path);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settingsCard: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("候选 0", window.FindControl<TextBlock>("SettingsCatalogStatusText")!.Text!, StringComparison.Ordinal);

        File.WriteAllText(path, """
            [{"name":"desktop-subagent-providers","config":{"providers":[
              {"backend":"codex","providerName":"codex-child","codexHome":"C:/codex","model":"codex-mini"}
            ]}}]
            """);
        window.FindControl<Button>("SettingsRetryCatalogButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Contains("候选 1", window.FindControl<TextBlock>("SettingsCatalogStatusText")!.Text!, StringComparison.Ordinal);
        Assert.Contains("codex-child / codex-mini",
            ((CheckBox)window.FindControl<StackPanel>("SettingsModelCandidates")!.Children[0]).Content!.ToString()!,
            StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void T3173DiscardCardThroughUiClearsDraftAndRestoresFields()
    {
        using var files = FileSystemFixture.Create("desktop-view-card-discard");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [{"name":"desktop-subagent-limits","config":{"maxDepth":4,"maxActiveSubagents":9}}]
            """);
        var settings = new InMemoryCardSettings(path);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settingsCard: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        window.FindControl<TextBox>("SettingsMaxDepthInput")!.Text = "42";
        window.FindControl<Button>("SettingsDiscardCardButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal("4", window.FindControl<TextBox>("SettingsMaxDepthInput")!.Text);
        Assert.Equal(new SubagentLimitsSettings(4, 9), settings.Card.Limits.Accepted);
        Assert.DoesNotContain("未保存草稿", window.FindControl<TextBlock>("SettingsStatusText")!.Text!, StringComparison.Ordinal);
    }

    private sealed class InMemoryCardSettings(string configPath) : IDesktopSubagentSettingsCard
    {
        private DesktopSubagentPresetDocument _document = new([], null);

        public DesktopSubagentCard Card { get; } = new(configPath);

        public DesktopSubagentPresetDocument Snapshot() => _document;

        public IReadOnlyList<string> ProviderNames() => [];

        public void SavePreset(SubagentPreset preset) => _document = _document.Upsert(preset);

        public void DeletePreset(string id) => _document = _document.Delete(id);

        public void SelectPreset(string id) => _document = _document.Select(id);
    }

    private sealed class InMemorySettings(IReadOnlyList<string> providers) : IDesktopSubagentSettings
    {
        private DesktopSubagentPresetDocument _document = new([], null);

        public DesktopSubagentPresetDocument Snapshot() => _document;

        public IReadOnlyList<string> ProviderNames() => providers;

        public void SavePreset(SubagentPreset preset) => _document = _document.Upsert(preset);

        public void DeletePreset(string id) => _document = _document.Delete(id);

        public void SelectPreset(string id) => _document = _document.Select(id);
    }
}
