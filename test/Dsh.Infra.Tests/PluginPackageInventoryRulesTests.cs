namespace Dsh.Infra.Tests;

public sealed class PluginPackageInventoryRulesTests
{
    [Fact]
    public void T497BarePackageNamesKeepScopesAndRejectNonPackages()
    {
        Assert.Equal("lodash", PluginPackageInventoryRules.BarePackageName("lodash/fp"));
        Assert.Equal("@scope/pkg", PluginPackageInventoryRules.BarePackageName("@scope/pkg/sub"));
        Assert.Equal("@scope/", PluginPackageInventoryRules.BarePackageName("@scope"));
        Assert.Null(PluginPackageInventoryRules.BarePackageName("./local.mjs"));
        Assert.Null(PluginPackageInventoryRules.BarePackageName("/abs/local.mjs"));
        Assert.Null(PluginPackageInventoryRules.BarePackageName("node:fs"));
        Assert.Null(PluginPackageInventoryRules.BarePackageName("cordis:plugin"));
    }

    [Fact]
    public void T498ManifestVersionCountsOnlyWhenNonBlank()
    {
        Assert.Equal(new PluginPackageIdentity("pkg", "1.2.3"),
            PluginPackageInventoryRules.IdentityFromManifest("pkg", "1.2.3"));
        Assert.Equal(new PluginPackageIdentity("pkg", null),
            PluginPackageInventoryRules.IdentityFromManifest("pkg", "   "));
        Assert.Null(PluginPackageInventoryRules.IdentityFromManifest("  ", "1.0"));
    }

    [Fact]
    public void T499ContributionIsDefaultOnAndCanBeDisabled()
    {
        Assert.Equal(PluginPackageInventoryRules.FieldName, "dsh_plugin_packages");
        Assert.Equal(1, PluginPackageInventoryRules.ProtocolVersion);
        Assert.True(PluginPackageInventoryRules.IsEnabled(null));
        Assert.True(PluginPackageInventoryRules.IsEnabled(true));
        Assert.False(PluginPackageInventoryRules.IsEnabled(false));
    }

    [Fact]
    public void T500InventoryIsSortedByNameThenVersion()
    {
        var sorted = PluginPackageInventoryRules.Sort([
            new PluginPackageIdentity("z", "1"),
            new PluginPackageIdentity("a", "2"),
            new PluginPackageIdentity("a", "1"),
            new PluginPackageIdentity("a", null),
        ]);

        Assert.Equal(
            [("a", null), ("a", "1"), ("a", "2"), ("z", "1")],
            sorted.Select(item => (item.Name, item.Version)));
    }
}
