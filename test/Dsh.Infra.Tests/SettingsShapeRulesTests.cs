namespace Dsh.Infra.Tests;

using System.Collections;

public sealed class SettingsShapeRulesTests
{
    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return map;
    }

    [Fact]
    public void T717AcceptsJsonDataAndDetachesContainers()
    {
        var source = Map(
            ("nil", null),
            ("text", "x"),
            ("flag", true),
            ("num", 1.5),
            ("list", new ArrayList { 1, "two" }));
        var clone = SettingsShapeRules.CloneJsonShaped(source);

        Assert.Equal("x", clone["text"]);
        Assert.Equal(1.5, clone["num"]);
        var list = Assert.IsType<ArrayList>(clone["list"]);
        Assert.Equal(1, list[0]);
        Assert.NotSame(source["list"], clone["list"]);
    }

    [Fact]
    public void T718RejectsNonFiniteNumbersAndNonPlainValues()
    {
        var nan = Assert.Throws<InvalidDataException>(() =>
            SettingsShapeRules.CloneJsonShaped(Map(("n", double.NaN))));
        Assert.Equal("Config $.n contains a non-finite number", nan.Message);

        var date = Assert.Throws<InvalidDataException>(() =>
            SettingsShapeRules.CloneJsonShaped(Map(("when", DateTime.UnixEpoch))));
        Assert.Equal("Config $.when contains a DateTime", date.Message);

        var root = Assert.Throws<InvalidDataException>(() =>
            SettingsShapeRules.CloneJsonShaped("not a map"));
        Assert.Equal("Config $ contains a non-plain root", root.Message);
    }

    [Fact]
    public void T719RejectsCyclesButAllowsSharedReferences()
    {
        var cyclic = Map();
        cyclic["self"] = cyclic;
        var cycle = Assert.Throws<InvalidDataException>(() => SettingsShapeRules.CloneJsonShaped(cyclic));
        Assert.Equal("Config $.self contains a circular reference", cycle.Message);

        var shared = Map(("v", 1));
        var clone = SettingsShapeRules.CloneJsonShaped(Map(("a", shared), ("b", shared)));
        var first = Assert.IsType<Dictionary<string, object?>>(clone["a"]);
        var second = Assert.IsType<Dictionary<string, object?>>(clone["b"]);
        Assert.Equal(1, first["v"]);
        Assert.Equal(1, second["v"]);
        Assert.NotSame(shared, first);
    }

    [Fact]
    public void T720SkipsUndefinedObjectEntriesButRejectsUndefinedArrayItems()
    {
        var clone = SettingsShapeRules.CloneJsonShaped(Map(
            ("keep", "yes"),
            ("skip", SettingsShapeRules.Undefined)));
        Assert.Equal("yes", clone["keep"]);
        Assert.False(clone.ContainsKey("skip"));

        var rejected = Assert.Throws<InvalidDataException>(() =>
            SettingsShapeRules.CloneJsonShaped(Map(("list", new ArrayList { "a", SettingsShapeRules.Undefined }))));
        Assert.Equal("Config $.list[1] contains undefined", rejected.Message);
    }
}
