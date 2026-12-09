namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class ShortcutIngressParserTests
{
    [Fact]
    public void T765ParsesClosedEditUnionAndRejectsExtraFields()
    {
        Assert.IsType<ResetAllShortcutEdit>(ShortcutPreferenceParser.ParseEdit(J("""{"type":"reset-all"}""")));

        var reset = Assert.IsType<ResetShortcutEdit>(ShortcutPreferenceParser.ParseEdit(
            J("""{"type":"reset","id":"a.toggle"}""")));
        Assert.Equal("a.toggle", reset.Id);

        var set = Assert.IsType<SetShortcutEdit>(ShortcutPreferenceParser.ParseEdit(
            J("""{"type":"set","id":"a.toggle","binding":null}""")));
        Assert.Equal("a.toggle", set.Id);
        Assert.Null(set.Binding);

        var badCommand = Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseEdit(
            J("""{"type":"set","id":"Bad","binding":null}""")));
        Assert.Equal("Invalid shortcut command", badCommand.Message);

        Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseEdit(
            J("""{"type":"set","id":"a.toggle","binding":null,"extra":1}""")));
    }

    [Fact]
    public void T766RejectsMalformedCatalogs()
    {
        var duplicate = Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseDefinitions(J("""
            [
              { "id": "a.toggle", "defaults": { "desktop:windows": { "code": "KeyB", "modifiers": ["primary"] } } },
              { "id": "a.toggle", "defaults": { "desktop:windows": { "code": "KeyK", "modifiers": ["primary"] } } }
            ]
            """)));
        Assert.Equal("Invalid shortcut definition", duplicate.Message);

        var profile = Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseDefinitions(J("""
            [
              { "id": "a.toggle", "defaults": { "desktop:mac": { "code": "KeyB", "modifiers": ["primary"] } } }
            ]
            """)));
        Assert.Equal("Invalid shortcut profile", profile.Message);

        var fixedWithDefaults = Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseDefinitions(J("""
            [
              { "id": "f.toggle", "defaults": { "desktop:windows": { "code": "KeyB", "modifiers": ["primary"] } },
                "fixed": [{ "code": "KeyF", "modifiers": ["control"] }] }
            ]
            """)));
        Assert.Equal("Invalid fixed shortcut definition", fixedWithDefaults.Message);

        var nullDefault = Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseDefinitions(J("""
            [ { "id": "a.toggle", "defaults": { "desktop:windows": null } } ]
            """)));
        Assert.Equal("Invalid shortcut default", nullDefault.Message);
    }

    [Fact]
    public void T767RejectsOverlappingAndReservedDefaults()
    {
        var overlapping = Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseDefinitions(J("""
            [
              { "id": "a.toggle", "defaults": { "desktop:windows": { "code": "KeyB", "modifiers": ["primary"] } } },
              { "id": "b.toggle", "defaults": { "desktop:windows": { "code": "KeyB", "modifiers": ["control"] } } }
            ]
            """)));
        Assert.Equal("Conflicting or reserved shortcut default", overlapping.Message);

        var reserved = Assert.Throws<InvalidDataException>(() => ShortcutPreferenceParser.ParseDefinitions(J("""
            [
              { "id": "a.toggle", "defaults": { "web:windows": { "code": "KeyC", "modifiers": ["primary"] } } }
            ]
            """)));
        Assert.Equal("Conflicting or reserved shortcut default", reserved.Message);
    }

    [Fact]
    public void T768AcceptsValidFixedAndDefaultCatalog()
    {
        var definitions = ShortcutPreferenceParser.ParseDefinitions(J("""
            [
              { "id": "f.toggle", "defaults": {}, "fixed": [{ "code": "KeyF", "modifiers": ["control"] }] },
              { "id": "a.toggle", "defaults": { "desktop:windows": { "code": "KeyB", "modifiers": ["primary"] } } }
            ]
            """));

        Assert.Equal(2, definitions.Count);
        Assert.Equal("f.toggle", definitions[0].Id);
        Assert.Single(definitions[0].Fixed!);
        Assert.NotNull(definitions[1].Defaults["desktop:windows"]);
        Assert.Equal("KeyB", definitions[1].Defaults["desktop:windows"].Code);
    }

    private static JsonNode J(string raw) => JsonNode.Parse(raw)!;
}
