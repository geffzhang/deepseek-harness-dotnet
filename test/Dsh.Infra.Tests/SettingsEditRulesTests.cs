namespace Dsh.Infra.Tests;

using System.Collections;

public sealed class SettingsEditRulesTests
{
    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return map;
    }

    private static readonly SettingsEditSchemaNode Schema = new(Dict: new Dictionary<string, SettingsEditSchemaNode>
    {
        ["nested"] = new(Dict: new Dictionary<string, SettingsEditSchemaNode>
        {
            ["live"] = new(Type: "string", Default: "fallback"),
        }),
    });

    [Fact]
    public void T713PlainObjectsMergeRecursivelyAndArraysReplace()
    {
        var merged = Assert.IsType<Dictionary<string, object?>>(SettingsEditRules.MergeLayers(
            Map(("a", 1), ("nested", Map(("x", 1), ("y", 2))), ("list", new ArrayList { 1, 2 })),
            Map(("b", 3), ("nested", Map(("y", 9))), ("list", new ArrayList { 7 }))));

        Assert.Equal(1, merged["a"]);
        Assert.Equal(3, merged["b"]);
        var nested = Assert.IsType<Dictionary<string, object?>>(merged["nested"]);
        Assert.Equal(1, nested["x"]);
        Assert.Equal(9, nested["y"]);
        Assert.Equal(7, Assert.IsType<ArrayList>(merged["list"])[0]);
        Assert.Single(Assert.IsType<ArrayList>(merged["list"]));
    }

    [Fact]
    public void T714PathOpsSetUnsetAndRejectOutOfRangeArrayIndexes()
    {
        var section = Map(("secret", "kept"), ("items", new ArrayList { "a" }));
        var set = Assert.IsType<Dictionary<string, object?>>(SettingsEditRules.ApplyPathOp(
            section, new SettingsSetOp(["items", "1"], "b"), Schema));
        Assert.Equal("kept", set["secret"]);
        Assert.Equal("b", Assert.IsType<ArrayList>(set["items"])[1]);

        var unset = Assert.IsType<Dictionary<string, object?>>(SettingsEditRules.ApplyPathOp(
            set, new SettingsUnsetOp(["secret"]), Schema));
        Assert.False(unset.ContainsKey("secret"));

        var tooFar = Assert.Throws<InvalidDataException>(() => SettingsEditRules.ApplyPathOp(
            section, new SettingsSetOp(["items", "3"], "x"), Schema));
        Assert.Equal("Config array index \"3\" is out of range", tooFar.Message);

        var unsetAtEnd = Assert.Throws<InvalidDataException>(() => SettingsEditRules.ApplyPathOp(
            section, new SettingsUnsetOp(["items", "1"]), Schema));
        Assert.Equal("Config array index \"1\" is out of range", unsetAtEnd.Message);
    }

    [Fact]
    public void T715AbsentIntermediateUsesSchemaDefault()
    {
        var result = Assert.IsType<Dictionary<string, object?>>(SettingsEditRules.ApplyPathOp(
            Map(("secret", "kept")), new SettingsSetOp(["nested", "live"], "explicit"), Schema));
        var nested = Assert.IsType<Dictionary<string, object?>>(result["nested"]);
        Assert.Equal("explicit", nested["live"]);
        Assert.Equal("kept", result["secret"]);

        var fromDefault = Assert.IsType<Dictionary<string, object?>>(SettingsEditRules.ApplyPathOp(
            Map(), new SettingsSetOp(["nested", "other"], "v"),
            new SettingsEditSchemaNode(Dict: new Dictionary<string, SettingsEditSchemaNode>
            {
                ["nested"] = new(
                    Default: Map(("fromDefault", "kept")),
                    Dict: new Dictionary<string, SettingsEditSchemaNode>
                    {
                        ["other"] = new(Type: "string"),
                    }),
            })));
        var nestedFromDefault = Assert.IsType<Dictionary<string, object?>>(fromDefault["nested"]);
        Assert.Equal("v", nestedFromDefault["other"]);
        Assert.Equal("kept", nestedFromDefault["fromDefault"]);
    }

    [Fact]
    public void T716RejectedValueLabelsAndMemberReads()
    {
        Assert.Equal("undefined", SettingsEditRules.DescribeRejected(null));
        Assert.Equal("a string", SettingsEditRules.DescribeRejected("x"));
        Assert.Equal("a DateTime", SettingsEditRules.DescribeRejected(DateTime.UnixEpoch));

        var map = Map(("x", 1));
        Assert.Equal(1, SettingsEditRules.Member(map, "x", own: true));
        Assert.Null(SettingsEditRules.Member(map, "missing"));
        Assert.Equal("b", SettingsEditRules.Member(new ArrayList { "a", "b" }, "1"));
        Assert.Null(SettingsEditRules.Member("not a container", "x"));
    }
}
