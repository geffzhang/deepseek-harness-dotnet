namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Desktop.Host;

/// <summary>
/// N037 设置 UI 与 preset 操作面判据（headless，不吃 <c>Context</c>）：
/// 窗口给出 provider 列表、preset 增删改与切换，非法输入就地显示错误。
/// </summary>
public sealed class DesktopSubagentSettingsViewTests
{
    [AvaloniaFact]
    public void T3138SettingsToggleShowsProvidersAndPresets()
    {
        var settings = new InMemorySettings(["sdk-child", "claude-child"]);
        settings.SavePreset(SubagentPreset.Create("fast", "快速", "sdk-child"));
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settings: settings);

        var toggle = window.FindControl<Button>("SettingsToggleButton")!;
        var panel = window.FindControl<Border>("SettingsPanel")!;
        Assert.True(toggle.IsVisible);
        Assert.False(panel.IsVisible);

        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(panel.IsVisible);
        Assert.Contains("sdk-child", window.FindControl<TextBlock>("SettingsProvidersText")!.Text!, StringComparison.Ordinal);
        Assert.Contains("claude-child", window.FindControl<TextBlock>("SettingsProvidersText")!.Text!, StringComparison.Ordinal);
        Assert.Contains("fast", window.FindControl<TextBlock>("SettingsStatusText")!.Text!, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void T3139SavePresetThroughUiUpdatesSettingsAndClearsInputs()
    {
        var settings = new InMemorySettings(["sdk-child"]);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settings: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        window.FindControl<TextBox>("SettingsPresetIdInput")!.Text = "safe";
        window.FindControl<TextBox>("SettingsPresetNameInput")!.Text = "保守";
        window.FindControl<ComboBox>("SettingsProviderPicker")!.SelectedItem = "sdk-child";
        window.FindControl<TextBox>("SettingsPresetModelInput")!.Text = "deepseek-v4-flash";
        window.FindControl<TextBox>("SettingsPresetDescriptionInput")!.Text = "说明";
        window.FindControl<Button>("SettingsSavePresetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var preset = Assert.Single(settings.Snapshot().Presets);
        Assert.Equal("safe", preset.Id);
        Assert.Equal("保守", preset.Name);
        Assert.Equal("deepseek-v4-flash", preset.Model);
        Assert.Equal("说明", preset.Description);
        Assert.Equal("safe", settings.Snapshot().ActivePresetId);
        Assert.Equal(string.Empty, window.FindControl<TextBox>("SettingsPresetIdInput")!.Text);
        Assert.False(window.FindControl<TextBlock>("SettingsErrorText")!.IsVisible);
    }

    [AvaloniaFact]
    public void T3140ActivatePresetThroughUiSelectsIt()
    {
        var settings = new InMemorySettings(["sdk-child", "claude-child"]);
        settings.SavePreset(SubagentPreset.Create("a", "A", "sdk-child"));
        settings.SavePreset(SubagentPreset.Create("b", "B", "claude-child"));
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settings: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        window.FindControl<ComboBox>("SettingsPresetPicker")!.SelectedItem = "b";
        window.FindControl<Button>("SettingsActivateButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal("b", settings.Snapshot().ActivePresetId);
        Assert.Contains("当前：b", window.FindControl<TextBlock>("SettingsStatusText")!.Text!, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void T3141DeletePresetThroughUiRemovesItAndClearsActive()
    {
        var settings = new InMemorySettings(["sdk-child"]);
        settings.SavePreset(SubagentPreset.Create("a", "A", "sdk-child"));
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settings: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        window.FindControl<ComboBox>("SettingsPresetPicker")!.SelectedItem = "a";
        window.FindControl<Button>("SettingsDeleteButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Empty(settings.Snapshot().Presets);
        Assert.Null(settings.Snapshot().ActivePresetId);
        Assert.Contains("未选中", window.FindControl<TextBlock>("SettingsStatusText")!.Text!, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void T3142InvalidPresetInputShowsErrorWithoutMutatingSettings()
    {
        var settings = new InMemorySettings(["sdk-child"]);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settings: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        window.FindControl<TextBox>("SettingsPresetIdInput")!.Text = "bad id";
        window.FindControl<TextBox>("SettingsPresetNameInput")!.Text = "非法";
        window.FindControl<ComboBox>("SettingsProviderPicker")!.SelectedItem = "sdk-child";
        window.FindControl<Button>("SettingsSavePresetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Empty(settings.Snapshot().Presets);
        var error = window.FindControl<TextBlock>("SettingsErrorText")!;
        Assert.True(error.IsVisible);
        Assert.Contains("without whitespace", error.Text!, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void T3143SettingsButtonHiddenWithoutSettingsServiceAndCloseHidesPanel()
    {
        var plain = new MainWindow(DesktopStatus.Failed("preview"));
        Assert.False(plain.FindControl<Button>("SettingsToggleButton")!.IsVisible);

        var settings = new InMemorySettings(["sdk-child"]);
        var window = new MainWindow(DesktopStatus.Failed("preview"), null, null, null, settings: settings);
        window.FindControl<Button>("SettingsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(window.FindControl<Border>("SettingsPanel")!.IsVisible);
        window.FindControl<Button>("SettingsCloseButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(window.FindControl<Border>("SettingsPanel")!.IsVisible);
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
