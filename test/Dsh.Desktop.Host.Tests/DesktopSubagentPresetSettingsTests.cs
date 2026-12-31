namespace Dsh.Desktop.Host.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// N037 设置 UI／preset 操作面判据：preset 文档读写、校验、原子写盘与运行中 provider 热切换。
/// </summary>
public sealed class DesktopSubagentPresetSettingsTests
{
    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn"}}]""")]
    [InlineData("""[{"name":"desktop-subagent-presets","config":{"presets":[]}}]""")]
    public void T3126AbsentOrEmptyPresetEntryYieldsEmptyDocument(string document)
    {
        using var files = FileSystemFixture.Create("desktop-preset-empty");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, document);

        var result = DesktopSubagentPresetSettings.Read(path);
        Assert.Empty(result.Presets);
        Assert.Null(result.ActivePresetId);
        Assert.Null(result.ActivePreset);
    }

    [Fact]
    public void T3127ReadsPresetsWithOptionalModelAndResolvesActivePreset()
    {
        using var files = FileSystemFixture.Create("desktop-preset-read");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, PresetsEntry(
            """
            {"id":"fast","name":"快速","providerName":"sdk-child","model":"deepseek-v4-flash","description":"keyless"},
            {"id":"safe","name":"保守","providerName":"claude-child"}
            """, active: "fast"));

        var result = DesktopSubagentPresetSettings.Read(path);
        Assert.Equal(2, result.Presets.Count);
        Assert.Equal("fast", result.ActivePresetId);
        Assert.Equal("deepseek-v4-flash", result.ActivePreset!.Model);
        Assert.Equal("keyless", result.ActivePreset.Description);
        Assert.Null(result.Presets[1].Model);
    }

    [Theory]
    [InlineData("not json", "not valid JSON")]
    [InlineData("{}", "top-level array")]
    [InlineData("""[{"name":"desktop-subagent-presets"},{"name":"desktop-subagent-presets"}]""", "duplicate configuration entry")]
    [InlineData("""[{"name":"desktop-subagent-presets","config":[]}]""", "config to be an object")]
    [InlineData("""[{"name":"desktop-subagent-presets","config":{"presets":{}}}]""", "presets to be an array")]
    [InlineData("""[{"name":"desktop-subagent-presets","config":{"presets":[1]}}]""", "each preset to be an object")]
    public void T3128RejectsMalformedPresetDocument(string document, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-preset-malformed");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, document);

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentPresetSettings.Read(path));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"id":"a","name":"A","providerName":"sdk-child"},{"id":"a","name":"B","providerName":"sdk-child"}""", null, "duplicate preset id")]
    [InlineData("""{"id":"a","name":"A","providerName":"sdk-child"}""", "missing", "not declared in presets")]
    [InlineData("""{"id":"a b","name":"A","providerName":"sdk-child"}""", null, "without whitespace")]
    [InlineData("""{"id":"a","name":"A","providerName":"sdk-child","model":"  "}""", null, "expected nonempty 'model'")]
    [InlineData("""{"id":"a","name":"A"}""", null, "expected nonempty 'providerName'")]
    public void T3129RejectsInvalidPresetFields(string presets, string? active, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-preset-invalid");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, PresetsEntry(presets, active: active));

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentPresetSettings.Read(path));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T3130PureUpsertDeleteAndSelectPreserveOtherPresets()
    {
        var doc = new DesktopSubagentPresetDocument([], null);
        var first = SubagentPreset.Create("fast", "快速", "sdk-child", "m1");
        var second = SubagentPreset.Create("safe", "保守", "claude-child");

        doc = doc.Upsert(first).Upsert(second).Select("fast");
        Assert.Equal(2, doc.Presets.Count);
        Assert.Equal("fast", doc.ActivePresetId);

        doc = doc.Upsert(SubagentPreset.Create("fast", "更快", "sdk-child", "m2"));
        Assert.Equal(2, doc.Presets.Count);
        Assert.Equal("更快", doc.ActivePreset!.Name);
        Assert.Equal("m2", doc.ActivePreset.Model);

        doc = doc.Delete("fast");
        Assert.Equal(["safe"], doc.Presets.Select(item => item.Id).ToArray());
        Assert.Null(doc.ActivePresetId);
    }

    [Fact]
    public void T3131WritePreservesOtherCordisEntriesAndRoundTrips()
    {
        using var files = FileSystemFixture.Create("desktop-preset-write");
        var path = files.PathOf("config.json");
        File.WriteAllText(path,
            """
            [
              {"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn","modelSelection":{"enabled":false}}},
              {"id":"providers","name":"desktop-subagent-providers","config":{"providers":[
                {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh-home"}
              ]}}
            ]
            """);

        var doc = new DesktopSubagentPresetDocument(
            [SubagentPreset.Create("fast", "快速", "sdk-child", "m1", "说明")], "fast");
        DesktopSubagentPresetSettings.Write(path, doc, ["sdk-child"]);

        var root = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        Assert.Equal(3, root.Count);
        Assert.Equal("desktop-subagent", root[0]!["name"]!.GetValue<string>());
        Assert.Equal("desktop-subagent-providers", root[1]!["name"]!.GetValue<string>());
        Assert.Equal("desktop-subagent-presets", root[2]!["name"]!.GetValue<string>());
        Assert.Equal("spawn", root[0]!["config"]!["provider"]!.GetValue<string>());
        var reread = DesktopSubagentPresetSettings.Read(path);
        Assert.Equal("fast", reread.ActivePresetId);
        Assert.Equal(doc.Presets, reread.Presets);
    }

    [Theory]
    [InlineData("unknown-child", null, "unconfigured provider")]
    [InlineData("sdk-child", "missing", "not declared in presets")]
    public void T3132WriteRejectsInvalidReferencesWithoutTouchingFile(string provider, string? active, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-preset-write-invalid");
        var path = files.PathOf("config.json");
        var before = """[{"name":"desktop-subagent-providers","config":{"providers":[]}}]""";
        File.WriteAllText(path, before);

        var doc = new DesktopSubagentPresetDocument(
            [SubagentPreset.Create("fast", "快速", provider)], active);
        var error = Assert.Throws<InvalidOperationException>(
            () => DesktopSubagentPresetSettings.Write(path, doc, ["sdk-child"]));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public async Task T3133ControllerHotSwapsProvidersAndActivePresetOnLiveHost()
    {
        using var files = FileSystemFixture.Create("desktop-preset-hotswap");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, ConfigWithProviders(
            """{"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh-home"}""",
            """{"backend":"codex","providerName":"codex-child","permissionMode":"never"}"""));

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var ctx = boot.Context;
            var controller = ctx.Get<DesktopSubagentSettingsController>(
                DesktopSubagentSettingsController.ServiceName)!;
            var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;
            Assert.Equal(["codex-child", "fork", "sdk-child", "spawn"], runtime.ProviderNames);

            controller.SavePreset(SubagentPreset.Create("fast", "快速", "sdk-child"));
            Assert.Equal("fast", controller.Snapshot().ActivePresetId);
            Assert.Equal(["codex-child", "fork", "sdk-child", "spawn"], runtime.ProviderNames);
            Assert.Equal("fast", DesktopSubagentPresetSettings.Read(path).ActivePresetId);

            // 从配置里移除一个 provider 并 Apply：运行中宿主立即反映新的 provider 集合，且无重复注册。
            File.WriteAllText(path, ConfigWithProviders(
                """{"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh-home"}"""));
            controller.Apply();
            Assert.Equal(["fork", "sdk-child", "spawn"], runtime.ProviderNames);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task T3134ControllerSelectAndDeletePresetPersistAndClearActive()
    {
        using var files = FileSystemFixture.Create("desktop-preset-select");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, ConfigWithProviders(
            """{"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh-home"}"""));

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var controller = boot.Context.Get<DesktopSubagentSettingsController>(
                DesktopSubagentSettingsController.ServiceName)!;
            controller.SavePreset(SubagentPreset.Create("a", "A", "sdk-child"));
            controller.SavePreset(SubagentPreset.Create("b", "B", "sdk-child", "m2"));
            controller.SelectPreset("b");
            Assert.Equal("b", controller.Snapshot().ActivePreset!.Id);
            Assert.Equal("m2", controller.Snapshot().ActivePreset!.Model);

            controller.DeletePreset("b");
            Assert.Equal(["a"], controller.Snapshot().Presets.Select(item => item.Id).ToArray());
            Assert.Null(controller.Snapshot().ActivePresetId);
            Assert.Null(DesktopSubagentPresetSettings.Read(path).ActivePresetId);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task T3135ControllerApplyFailureRollsBackConfigAndProviderRegistrations()
    {
        using var files = FileSystemFixture.Create("desktop-preset-rollback");
        var path = files.PathOf("config.json");
        var valid = ConfigWithProviders(
            """{"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh-home"}""");
        File.WriteAllText(path, valid);

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var controller = boot.Context.Get<DesktopSubagentSettingsController>(
                DesktopSubagentSettingsController.ServiceName)!;
            var runtime = boot.Context.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;

            File.WriteAllText(path, """[{"name":"desktop-subagent-providers","config":{"providers":[{"backend":"unknown"}]}}]""");
            Assert.Throws<InvalidOperationException>(() => controller.Apply());

            Assert.Equal(valid, File.ReadAllText(path));
            Assert.Equal(["fork", "sdk-child", "spawn"], runtime.ProviderNames);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Theory]
    [InlineData("", "A", "sdk-child", "without whitespace")]
    [InlineData("a b", "A", "sdk-child", "without whitespace")]
    [InlineData("a", "", "sdk-child", "name must be nonempty")]
    [InlineData("a", "A", "", "providerName must be nonempty")]
    [InlineData("a", "A", "sdk-child", null)]
    public void T3136PresetCreateValidatesUiInput(string id, string name, string provider, string? modelOrExpected)
    {
        if (modelOrExpected is null)
        {
            var preset = SubagentPreset.Create("a", "A", "sdk-child", model: null);
            Assert.Null(preset.Model);
            return;
        }
        var error = Assert.Throws<InvalidOperationException>(
            () => SubagentPreset.Create(id, name, provider));
        Assert.Contains(modelOrExpected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3137ControllerProviderNamesExposeLiveRuntimeNames()
    {
        using var files = FileSystemFixture.Create("desktop-preset-names");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, ConfigWithProviders(
            """{"backend":"acp","providerName":"acp-child","command":"node"}""",
            """{"backend":"claude-code","providerName":"claude-child","permissionMode":"plan"}"""));

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var controller = boot.Context.Get<DesktopSubagentSettingsController>(
                DesktopSubagentSettingsController.ServiceName)!;
            Assert.Equal(["acp-child", "claude-child", "fork", "spawn"], controller.ProviderNames());

            var bad = Assert.Throws<InvalidOperationException>(
                () => controller.SavePreset(SubagentPreset.Create("x", "X", "missing-child")));
            Assert.Contains("unconfigured provider", bad.Message, StringComparison.Ordinal);
            Assert.Empty(controller.Snapshot().Presets);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static string ConfigWithProviders(params string[] providers) =>
        "[{\"id\":\"delegation\",\"name\":\"desktop-subagent\",\"config\":{\"provider\":\"spawn\"}}," +
        "{\"id\":\"providers\",\"name\":\"desktop-subagent-providers\",\"config\":{\"providers\":[" +
        string.Join(",", providers) + "]}}]";

    private static string PresetsEntry(string presets, string? active = null) =>
        active is null
            ? "[{\"name\":\"desktop-subagent-presets\",\"config\":{\"presets\":[" + presets + "]}}]"
            : "[{\"name\":\"desktop-subagent-presets\",\"config\":{\"activePreset\":\"" + active +
              "\",\"presets\":[" + presets + "]}}]";
}
