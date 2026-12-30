namespace Dsh.Desktop.Host.Tests;

using System.Text.Json.Nodes;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// N037 原生设置卡片判据（对齐上游 React/Electron limits 与 model-selection 控制器）：
/// 分段编辑、安全整数校验、空草稿清除覆盖、活目录与已存路由合并、基线冲突与只写脏分段。
/// </summary>
public sealed class DesktopSubagentCardTests
{
    [Fact]
    public void T3144LimitsReadDefaultsWhenEntryAbsent()
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-default");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [{"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn"}}]
            """);

        var card = new DesktopSubagentLimitsCard(path);
        Assert.Equal(SubagentLimitsSettings.Defaults, card.Accepted);
        Assert.Equal(3, card.Accepted.MaxDepth);
        Assert.Equal(8, card.Accepted.MaxActiveSubagents);
        var state = card.State();
        Assert.True(state.Shell.Available);
        Assert.True(state.Shell.Writable);
        Assert.False(state.Shell.Dirty);
        Assert.False(state.Shell.Invalid);
        Assert.Equal("3", state.MaxDepth.Text);
        Assert.Equal("8", state.MaxActiveSubagents.Text);
    }

    [Theory]
    [InlineData("0", "1")]
    [InlineData("5", "12")]
    [InlineData("2147483647", "2147483647")]
    public void T3145LimitsReadsConfiguredValues(string depth, string active)
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-read");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, LimitsEntry(depth, active));

        var card = new DesktopSubagentLimitsCard(path);
        Assert.Equal(int.Parse(depth), card.Accepted.MaxDepth);
        Assert.Equal(int.Parse(active), card.Accepted.MaxActiveSubagents);
    }

    [Theory]
    [InlineData("""[{"name":"desktop-subagent-limits","config":{"maxDepth":-1}}]""", "maxDepth")]
    [InlineData("""[{"name":"desktop-subagent-limits","config":{"maxActiveSubagents":0}}]""", "maxActiveSubagents")]
    [InlineData("""[{"name":"desktop-subagent-limits","config":{"maxDepth":"3"}}]""", "maxDepth")]
    [InlineData("""[{"name":"desktop-subagent-limits","config":{"maxActiveSubagents":1.5}}]""", "maxActiveSubagents")]
    [InlineData("not json", "not valid JSON")]
    public void T3146LimitsRejectsMalformedConfig(string document, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-bad");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, document);

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentLimitsCard.Read(path));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("maxDepth", "-0")]
    [InlineData("maxDepth", "+0")]
    [InlineData("maxDepth", "-1")]
    [InlineData("maxDepth", "1.5")]
    [InlineData("maxDepth", "9007199254740993")]
    [InlineData("maxDepth", "NaN")]
    [InlineData("maxDepth", "Infinity")]
    [InlineData("maxDepth", "abc")]
    [InlineData("maxActiveSubagents", "0")]
    [InlineData("maxActiveSubagents", "-0")]
    [InlineData("maxActiveSubagents", "2.0")]
    public void T3147LimitsDraftRejectsInvalidSafeIntegers(string field, string draft)
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-draft-bad");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, "[]");
        var card = new DesktopSubagentLimitsCard(path);

        card.Edit(field, draft);
        var state = card.State();
        Assert.True(state.Shell.Invalid);
        Assert.Equal(draft, field == "maxDepth" ? state.MaxDepth.Text : state.MaxActiveSubagents.Text);
        Assert.True(field == "maxDepth" ? state.MaxDepth.Invalid : state.MaxActiveSubagents.Invalid);

        card.Save();
        Assert.Equal("[]", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("maxDepth", "0")]
    [InlineData("maxDepth", "2147483647")]
    [InlineData("maxActiveSubagents", "1")]
    [InlineData("maxActiveSubagents", " 16 ")]
    public void T3148LimitsAcceptsBoundaryDraftValues(string field, string draft)
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-draft-ok");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, "[]");
        var card = new DesktopSubagentLimitsCard(path);

        card.Edit(field, draft);
        var state = card.State();
        Assert.False(state.Shell.Invalid);
        Assert.True(state.Shell.Dirty);
        Assert.True(field == "maxDepth" ? state.MaxDepth.Overridden : state.MaxActiveSubagents.Overridden);
    }

    [Fact]
    public void T3149LimitsEditAndResetFieldAreIndependent()
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-reset");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, LimitsEntry("5", "12"));
        var card = new DesktopSubagentLimitsCard(path);

        card.Edit("maxDepth", "6");
        card.ResetField("maxActiveSubagents");
        var state = card.State();
        Assert.Equal("6", state.MaxDepth.Text);
        Assert.Equal("8", state.MaxActiveSubagents.Text);
        Assert.True(state.MaxDepth.Overridden);
        Assert.False(state.MaxActiveSubagents.Overridden);
        Assert.False(state.Shell.Invalid);
        Assert.True(state.Shell.Dirty);

        card.Save();
        var saved = DesktopSubagentLimitsCard.Read(path);
        Assert.Equal(6, saved.MaxDepth);
        Assert.Equal(8, saved.MaxActiveSubagents);
    }

    [Fact]
    public void T3150LimitsEmptyDraftClearsOverrideWithoutWriting()
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-empty");
        var path = files.PathOf("config.json");
        var original = LimitsEntry("5", "12");
        File.WriteAllText(path, original);
        var card = new DesktopSubagentLimitsCard(path);

        card.Edit("maxDepth", "  ");
        var state = card.State();
        Assert.False(state.Shell.Dirty);
        Assert.False(state.Shell.Invalid);
        Assert.False(state.MaxDepth.Overridden);

        card.Save();
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void T3151LimitsSaveWritesEntryAndPreservesOtherCordisEntries()
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-write");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [
              {"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn"}},
              {"id":"presets","name":"desktop-subagent-presets","config":{"presets":[]}}
            ]
            """);
        var card = new DesktopSubagentLimitsCard(path);
        card.Edit("maxDepth", "4");
        card.Edit("maxActiveSubagents", "2");

        card.Save();

        Assert.False(card.State().Shell.Dirty);
        Assert.Equal(new SubagentLimitsSettings(4, 2), card.Accepted);
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        Assert.Equal(3, root.Count);
        Assert.Equal("desktop-subagent", DesktopConfigEntries.NameOf(root[0]));
        Assert.Equal("desktop-subagent-presets", DesktopConfigEntries.NameOf(root[1]));
        Assert.Equal("desktop-subagent-limits", DesktopConfigEntries.NameOf(root[2]));
        Assert.Equal(4, DesktopConfigEntries.ConfigOf(root, "desktop-subagent-limits")!["maxDepth"]!.GetValue<int>());
        Assert.Equal(2, DesktopConfigEntries.ConfigOf(root, "desktop-subagent-limits")!["maxActiveSubagents"]!.GetValue<int>());
    }

    [Fact]
    public void T3152LimitsSaveRejectsBaselineConflict()
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-conflict");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, LimitsEntry("5", "12"));
        var card = new DesktopSubagentLimitsCard(path);

        card.Edit("maxDepth", "7");
        File.WriteAllText(path, LimitsEntry("9", "12"));
        card.Save();

        Assert.Equal(5, card.Accepted.MaxDepth);
        Assert.Equal(9, DesktopSubagentLimitsCard.Read(path).MaxDepth);
        Assert.Equal("7", card.State().MaxDepth.Text);
    }

    [Fact]
    public void T3153LimitsDiscardClearsDraftAndRestoresAcceptedFields()
    {
        using var files = FileSystemFixture.Create("desktop-card-limits-discard");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, LimitsEntry("4", "9"));
        var card = new DesktopSubagentLimitsCard(path);

        card.Edit("maxDepth", "100");
        card.Discard();

        var state = card.State();
        Assert.False(state.Shell.Dirty);
        Assert.Equal("4", state.MaxDepth.Text);
        Assert.Equal("9", state.MaxActiveSubagents.Text);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"name":"desktop-subagent","config":{"provider":"spawn"}}]""")]
    [InlineData("""[{"name":"desktop-subagent","config":{"provider":"spawn","modelSelection":{"enabled":false}}}]""")]
    public void T3154ModelSelectionReadDefaultsWhenAbsentOrDisabled(string document)
    {
        using var files = FileSystemFixture.Create("desktop-card-model-default");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, document);

        var settings = DesktopSubagentModelSelectionCard.Read(path);
        Assert.False(settings.Enabled);
        Assert.Empty(settings.AllowedModels);
    }

    [Fact]
    public void T3155ModelSelectionReadsEnabledRoutes()
    {
        using var files = FileSystemFixture.Create("desktop-card-model-read");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, ModelSelectionEntry("""
            {"enabled":true,"allowedModels":[
              {"provider":"sdk-child","model":"deepseek-v4-flash"},
              {"provider":"codex-child","model":"codex-mini"}
            ]}
            """));

        var settings = DesktopSubagentModelSelectionCard.Read(path);
        Assert.True(settings.Enabled);
        Assert.Equal(2, settings.AllowedModels.Count);
        Assert.Equal("sdk-child\0deepseek-v4-flash", settings.AllowedModels[0].Key);
        Assert.Equal("codex-child\0codex-mini", settings.AllowedModels[1].Key);
    }

    [Theory]
    [InlineData("""{"enabled":"true","allowedModels":[]}""", "enabled to be a boolean")]
    [InlineData("""{"enabled":true,"allowedModels":[]}""", "requires allowedModels")]
    [InlineData("""{"enabled":true,"allowedModels":[1]}""", "route object")]
    [InlineData("""{"enabled":true,"allowedModels":[{"provider":"sdk-child","model":"  "}]}""", "expected nonempty 'model'")]
    [InlineData("""{"enabled":true,"allowedModels":[{"provider":"p","model":"m"},{"provider":"p","model":"m"}]}""", "duplicate allowed model")]
    [InlineData("[]", "expected modelSelection to be an object")]
    public void T3156ModelSelectionRejectsMalformedDocument(string section, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-card-model-bad");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, ModelSelectionEntry(section));

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentModelSelectionCard.Read(path));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T3157CandidatesMergeLiveCatalogAndRetainStaleStoredRoutes()
    {
        var groups = new[]
        {
            new ModelProviderGroup("sdk-child", "SDK", [new ModelCatalogEntry("m1", "Model One")]),
        };
        var stored = new[]
        {
            new AllowedSubagentModel("sdk-child", "m1"),
            new AllowedSubagentModel("gone-child", "old-model"),
        };
        var selected = new HashSet<string>([new AllowedSubagentModel("gone-child", "old-model").Key], StringComparer.Ordinal);

        var candidates = DesktopSubagentModelSelectionCard.Candidates(groups, stored, selected);

        Assert.Equal(2, candidates.Count);
        Assert.True(candidates[0].Available);
        Assert.Equal("SDK", candidates[0].ProviderName);
        Assert.Equal("Model One", candidates[0].ModelName);
        Assert.False(candidates[0].Selected);
        Assert.False(candidates[1].Available);
        Assert.Equal("gone-child", candidates[1].Provider);
        Assert.Equal("old-model", candidates[1].Model);
        Assert.True(candidates[1].Selected);
    }

    [Fact]
    public void T3158CatalogDerivesModelsFromConfiguredProviders()
    {
        using var files = FileSystemFixture.Create("desktop-card-catalog");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [{"name":"desktop-subagent-providers","config":{"providers":[
              {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh","model":"deepseek-v4-flash"},
              {"backend":"codex","providerName":"codex-child","codexHome":"C:/codex","model":"codex-mini"},
              {"backend":"claude-code","providerName":"claude-child","claudeHome":"C:/claude"},
              {"backend":"acp","providerName":"acp-child","command":"node"}
            ]}}]
            """);

        var card = new DesktopSubagentModelSelectionCard(path);
        var groups = card.Catalog();

        Assert.Equal(4, groups.Count);
        Assert.Equal(["deepseek-v4-flash"], groups[0].Models.Select(item => item.Id).ToArray());
        Assert.Equal(["codex-mini"], groups[1].Models.Select(item => item.Id).ToArray());
        Assert.Empty(groups[2].Models);
        Assert.Empty(groups[3].Models);
        Assert.Equal("ready", card.State().CatalogStatus);
    }

    [Fact]
    public void T3159ToggleEnabledAndToggleModelStageDraftAndSave()
    {
        using var files = FileSystemFixture.Create("desktop-card-model-save");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [
              {"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn"}},
              {"name":"desktop-subagent-providers","config":{"providers":[
                {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh","model":"m1"}
              ]}}
            ]
            """);
        var card = new DesktopSubagentModelSelectionCard(path);

        card.ToggleEnabled();
        Assert.True(card.State().Shell.Invalid);
        Assert.True(card.State().Shell.Dirty);
        card.Save();
        Assert.False(card.Accepted.Enabled);

        var key = new AllowedSubagentModel("sdk-child", "m1").Key;
        card.ToggleModel(key);
        var state = card.State();
        Assert.False(state.Shell.Invalid);
        Assert.True(state.Enabled);
        Assert.True(state.Shell.Dirty);
        Assert.Single(state.Candidates, item => item.Available && item.Selected);

        card.Save();
        Assert.True(card.Accepted.Enabled);
        Assert.Equal([new AllowedSubagentModel("sdk-child", "m1")], card.Accepted.AllowedModels);
        var config = DesktopConfigEntries.ConfigOf(DesktopConfigEntries.ReadRoot(path), "desktop-subagent")!;
        Assert.Equal("spawn", config["provider"]!.GetValue<string>());
    }

    [Fact]
    public void T3160ToggleModelIgnoredWhenDisabled()
    {
        using var files = FileSystemFixture.Create("desktop-card-model-disabled");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [{"name":"desktop-subagent-providers","config":{"providers":[
              {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh","model":"m1"}
            ]}}]
            """);
        var card = new DesktopSubagentModelSelectionCard(path);

        card.ToggleModel(new AllowedSubagentModel("sdk-child", "m1").Key);
        Assert.False(card.State().Shell.Dirty);
        Assert.False(card.Accepted.Enabled);
    }

    [Fact]
    public void T3161ModelSelectionSaveRejectsEnabledWithZeroRoutes()
    {
        using var files = FileSystemFixture.Create("desktop-card-model-zero");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, "[]");
        var card = new DesktopSubagentModelSelectionCard(path);

        card.ToggleEnabled();
        Assert.True(card.State().Shell.Invalid);
        card.Save();

        Assert.False(card.Accepted.Enabled);
        Assert.Equal("[]", File.ReadAllText(path).Trim());
    }

    [Fact]
    public void T3162ModelSelectionDiscardClearsDraftAndConflict()
    {
        using var files = FileSystemFixture.Create("desktop-card-model-discard");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, ModelSelectionEntry("""
            {"enabled":true,"allowedModels":[{"provider":"sdk-child","model":"m1"}]}
            """));
        var card = new DesktopSubagentModelSelectionCard(path);

        card.ToggleEnabled();
        File.WriteAllText(path, ModelSelectionEntry("""
            {"enabled":true,"allowedModels":[{"provider":"sdk-child","model":"m2"}]}
            """));
        Assert.True(card.State().Conflicted);
        card.Discard();

        var state = card.State();
        Assert.False(state.Conflicted);
        Assert.False(state.Shell.Dirty);
        Assert.True(state.Enabled);
        Assert.Equal([new AllowedSubagentModel("sdk-child", "m1")], state.Candidates.Select(
            item => new AllowedSubagentModel(item.Provider, item.Model)).ToArray());
    }

    [Fact]
    public void T3163CombinedCardSaveOnlyWritesDirtySections()
    {
        using var files = FileSystemFixture.Create("desktop-card-combined");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [
              {"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn","modelSelection":{
                "enabled":true,"allowedModels":[{"provider":"sdk-child","model":"m1"}]
              }}},
              {"name":"desktop-subagent-providers","config":{"providers":[
                {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh","model":"m1"}
              ]}}
            ]
            """);
        var card = new DesktopSubagentCard(path);
        var before = DesktopConfigEntries.ConfigOf(DesktopConfigEntries.ReadRoot(path), "desktop-subagent")!.ToJsonString();

        card.Limits.Edit("maxDepth", "6");
        Assert.True(card.State().Shell.Dirty);
        card.Save();

        Assert.Equal(6, card.Limits.Accepted.MaxDepth);
        Assert.True(card.Models.Accepted.Enabled);
        Assert.Equal(before, DesktopConfigEntries.ConfigOf(DesktopConfigEntries.ReadRoot(path), "desktop-subagent")!.ToJsonString());
    }

    [Fact]
    public void T3164CombinedCardSaveRejectsWhenAnySectionInvalid()
    {
        using var files = FileSystemFixture.Create("desktop-card-combined-invalid");
        var path = files.PathOf("config.json");
        var original = LimitsEntry("4", "9");
        File.WriteAllText(path, original);
        var card = new DesktopSubagentCard(path);

        card.Limits.Edit("maxDepth", "5");
        card.Models.ToggleEnabled();
        Assert.True(card.State().Shell.Invalid);

        card.Save();
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void T3165CombinedCardConflictMarksShellInvalidAndBlocksSave()
    {
        using var files = FileSystemFixture.Create("desktop-card-combined-conflict");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [
              {"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn","modelSelection":{
                "enabled":true,"allowedModels":[{"provider":"sdk-child","model":"m1"}]
              }}},
              {"name":"desktop-subagent-providers","config":{"providers":[
                {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh","model":"m1"}
              ]}}
            ]
            """);
        var card = new DesktopSubagentCard(path);
        card.Models.ToggleModel(new AllowedSubagentModel("sdk-child", "m1").Key);
        File.WriteAllText(path, ModelSelectionEntry("""
            {"enabled":true,"allowedModels":[{"provider":"sdk-child","model":"m2"}]}
            """));

        Assert.True(card.State().Shell.Invalid);
        Assert.True(card.State().Models.Conflicted);
        card.Save();
        Assert.True(DesktopSubagentModelSelectionCard.Read(path).AllowedModels[0].Model == "m2");
    }

    [Fact]
    public void T3166DesktopConfigEntriesWriteEntryPreservesOrderAndReplacesDuplicates()
    {
        using var files = FileSystemFixture.Create("desktop-card-entries");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, """
            [
              {"id":"a","name":"entry-a","config":{"v":1}},
              {"id":"b","name":"entry-b","config":{"v":2}},
              {"id":"c","name":"entry-a","config":{"v":3}}
            ]
            """);

        DesktopConfigEntries.WriteEntry(path, "entry-a", new JsonObject
        {
            ["id"] = "a2",
            ["name"] = "entry-a",
            ["config"] = new JsonObject { ["v"] = 4 },
        });

        var root = DesktopConfigEntries.ReadRoot(path);
        Assert.Equal(2, root.Count);
        Assert.Equal("entry-b", DesktopConfigEntries.NameOf(root[0]));
        Assert.Equal("entry-a", DesktopConfigEntries.NameOf(root[1]));
        Assert.Equal(4, DesktopConfigEntries.ConfigOf(root, "entry-a")!["v"]!.GetValue<int>());
    }

    [Fact]
    public void T3167DesktopConfigEntriesRejectsMismatchedEntryName()
    {
        using var files = FileSystemFixture.Create("desktop-card-entries-bad");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, "[]");

        var error = Assert.Throws<InvalidOperationException>(() =>
            DesktopConfigEntries.WriteEntry(path, "expected", new JsonObject { ["name"] = "other" }));
        Assert.Contains("expected", error.Message, StringComparison.Ordinal);
        Assert.Equal("[]", File.ReadAllText(path).Trim());
    }

    private static string LimitsEntry(string depth, string active) =>
        "[{\"name\":\"desktop-subagent-limits\",\"config\":{\"maxDepth\":" + depth +
        ",\"maxActiveSubagents\":" + active + "}}]";

    private static string ModelSelectionEntry(string section) =>
        "[{\"id\":\"delegation\",\"name\":\"desktop-subagent\",\"config\":{\"provider\":\"spawn\"," +
        "\"modelSelection\":" + section + "}}]";
}
