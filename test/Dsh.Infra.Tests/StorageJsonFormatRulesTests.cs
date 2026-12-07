namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class StorageJsonFormatRulesTests
{
    private static readonly StorageUnitDescriptor Descriptor = new("notes", 2, ["t"]);

    [Fact]
    public void T625WholeUnitRoundTripsWithStableKeyOrder()
    {
        var state = new StorageUnitState(2, JsonNode.Parse("{\"a\":1}"),
            new Dictionary<string, IReadOnlyDictionary<string, JsonNode?>>
            {
                ["t"] = new Dictionary<string, JsonNode?> { ["first"] = JsonValue.Create(true) },
            });
        var text = StorageJsonFormatRules.Serialize("notes", state);
        Assert.Equal("""
            {
              "unit": {
                "name": "notes",
                "version": 2
              },
              "global": {
                "a": 1
              },
              "tables": {
                "t": {
                  "first": true
                }
              }
            }

            """.ReplaceLineEndings("\n"), text);

        var parsed = StorageJsonFormatRules.Parse(text, Descriptor);
        Assert.Equal("{\"a\":1}", parsed.Global!.ToJsonString());
        Assert.Equal("true", parsed.Tables["t"]["first"]!.ToJsonString());
    }

    [Fact]
    public void T626WholeUnitRejectsForeignAndMalformedDocuments()
    {
        Assert.Equal("malformed-medium", Assert.Throws<StorageMediumException>(
            () => StorageJsonFormatRules.Parse("{", Descriptor)).Code);
        Assert.Equal("malformed-medium", Assert.Throws<StorageMediumException>(
            () => StorageJsonFormatRules.Parse("[]", Descriptor)).Code);
        Assert.Equal("malformed-medium", Assert.Throws<StorageMediumException>(
            () => StorageJsonFormatRules.Parse("{\"unit\":{\"name\":\"other\",\"version\":2},\"tables\":{}}", Descriptor)).Code);
        var mismatch = Assert.Throws<StorageMediumException>(
            () => StorageJsonFormatRules.Parse("{\"unit\":{\"name\":\"notes\",\"version\":3},\"tables\":{}}", Descriptor));
        Assert.Equal("version-mismatch", mismatch.Code);
        Assert.Equal("unit 'notes': stored version 3 != expected 2", mismatch.Message);
        Assert.Equal("malformed-medium", Assert.Throws<StorageMediumException>(
            () => StorageJsonFormatRules.Parse("{\"unit\":{\"name\":\"notes\",\"version\":2},\"tables\":[]}", Descriptor)).Code);
    }

    [Fact]
    public void T627MissingTablesAreEmptyAndUndeclaredTablesAreIgnored()
    {
        var parsed = StorageJsonFormatRules.Parse(
            "{\"unit\":{\"name\":\"notes\",\"version\":2},\"global\":null,\"tables\":{\"other\":{\"x\":1}}}",
            Descriptor);
        Assert.Empty(parsed.Tables["t"]);
        Assert.Null(parsed.Global);
        Assert.False(parsed.Tables.ContainsKey("other"));
    }

    [Fact]
    public void T628PerRecordReadTreatsForeignDocumentsAsAbsent()
    {
        var text = StorageJsonFormatRules.SerializeRecord(2, JsonNode.Parse("{\"v\":1}"));
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.Equal("{\"v\":1}", StorageJsonFormatRules.ParseRecord(text, [1, 2])!.ToJsonString());
        Assert.Null(StorageJsonFormatRules.ParseRecord(text, [1]));
        Assert.Null(StorageJsonFormatRules.ParseRecord("{bad", [2]));
    }
}
