namespace Dsh.Config.Tests;

public sealed class CredentialMigrationRulesTests
{
    private const string Flat = """
        # keys stored before the versioned layout
        DSH_CRED_TEST: stored

        # annotates the quoted entry
        DSH_CRED_OTHER: 'quoted value'
        DSH_CRED_BLOCK: |
          first line
          second line
        records: tricky
        """ + "\n";

    private const string Migrated = """
        version: 1
        refs:
          # keys stored before the versioned layout
          DSH_CRED_TEST: stored

          # annotates the quoted entry
          DSH_CRED_OTHER: 'quoted value'
          DSH_CRED_BLOCK: |
            first line
            second line
          records: tricky
        """ + "\n";

    [Fact]
    public void T721MigratesRecognizedFlatLayoutVerbatim()
    {
        Assert.Equal(Migrated, CredentialMigrationRules.RenderFlatLayoutMigration(Flat));
    }

    [Fact]
    public void T722DeclinesVersionDirectivesEmptyAndNonMappingDocuments()
    {
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration(
            "version: 1\nrefs:\n  DSH_CRED_TEST: stored\n"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("%YAML 1.2\nDSH_CRED_TEST: stored\n"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("---\nDSH_CRED_TEST: stored\n"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("...\nDSH_CRED_TEST: stored\n"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("{}"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("# only a comment\n"));
    }

    [Fact]
    public void T723DeclaresOnlyAddressableNonEmptyStringEntries()
    {
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("not-an-identifier: stored\n"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("DSH_CRED_TEST: 42\n"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("DSH_CRED_TEST: ''\n"));
        Assert.Null(CredentialMigrationRules.RenderFlatLayoutMigration("version: 1\n"));
    }

    [Fact]
    public void T724PreservesTrailingNewlineShape()
    {
        Assert.Equal("version: 1\nrefs:\n  DSH_CRED_TEST: bare\n",
            CredentialMigrationRules.RenderFlatLayoutMigration("DSH_CRED_TEST: bare"));
        Assert.Equal("version: 1\nrefs:\n  DSH_CRED_TEST: bare\n",
            CredentialMigrationRules.RenderFlatLayoutMigration("DSH_CRED_TEST: bare\n"));
    }
}
