namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class ShortcutPreferenceParserTests
{
    [Fact]
    public void T761MissingDocumentBecomesEmptyVersionOne()
    {
        var result = ShortcutPreferenceParser.ParseDocument(null);
        Assert.Equal(ShortcutDocumentStatus.Accepted, result.Status);
        Assert.NotNull(result.Document);
        Assert.Equal(1, result.Document.SchemaVersion);
        Assert.Empty(result.Document.Profiles);
    }

    [Fact]
    public void T762VersionTwoKeepsDormantProfilesAndExplicitUnbind()
    {
        const string raw = """
            {
              "schemaVersion": 2,
              "profiles": {
                "desktop:macos": {
                  "a.toggle": { "code": "KeyB", "secondCode": "KeyJ", "modifiers": ["primary"] },
                  "b.toggle": null
                },
                "web:linux": {
                  "c.toggle": { "code": "Slash", "modifiers": ["primary"] }
                }
              }
            }
            """;
        var result = ShortcutPreferenceParser.ParseDocument(raw);
        Assert.Equal(ShortcutDocumentStatus.Accepted, result.Status);
        Assert.NotNull(result.Document);
        Assert.Equal(2, result.Document.SchemaVersion);
        Assert.Equal("KeyJ", result.Document.Profiles["desktop:macos"]["a.toggle"]!.SecondCode);
        Assert.Null(result.Document.Profiles["desktop:macos"]["b.toggle"]);
        Assert.Equal("Slash", result.Document.Profiles["web:linux"]["c.toggle"]!.Code);
    }

    [Fact]
    public void T763RejectsVersionOneChordsAndMarksFutureVersions()
    {
        const string chord = """
            {
              "schemaVersion": 1,
              "profiles": {
                "desktop:windows": {
                  "a.toggle": { "code": "KeyB", "secondCode": "KeyJ", "modifiers": [] }
                }
              }
            }
            """;
        Assert.Equal(ShortcutDocumentStatus.Invalid, ShortcutPreferenceParser.ParseDocument(chord).Status);

        const string future = """
            { "schemaVersion": 3, "profiles": {} }
            """;
        Assert.Equal(ShortcutDocumentStatus.Future, ShortcutPreferenceParser.ParseDocument(future).Status);
    }

    [Fact]
    public void T764RejectsUnknownFieldsInvalidProfilesAndMalformedCommands()
    {
        const string extra = """
            { "schemaVersion": 2, "profiles": {}, "note": "x" }
            """;
        const string profile = """
            { "schemaVersion": 2, "profiles": { "desktop:mac": {} } }
            """;
        const string command = """
            { "schemaVersion": 2, "profiles": { "desktop:macos": { "Bad.Id": null } } }
            """;
        const string unknownBindingField = """
            { "code": "KeyB", "modifiers": [], "extra": true }
            """;

        Assert.Equal(ShortcutDocumentStatus.Invalid, ShortcutPreferenceParser.ParseDocument(extra).Status);
        Assert.Equal(ShortcutDocumentStatus.Invalid, ShortcutPreferenceParser.ParseDocument(profile).Status);
        Assert.Equal(ShortcutDocumentStatus.Invalid, ShortcutPreferenceParser.ParseDocument(command).Status);
        Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseBinding(
            JsonNode.Parse(unknownBindingField)));
    }
}
