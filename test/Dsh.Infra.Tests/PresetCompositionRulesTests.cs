namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class PresetCompositionRulesTests
{
    private static JsonNode Parse(string text) => JsonNode.Parse(text)!;

    private static JsonNode? Evaluate(string expression) => expression switch
    {
        "false" => JsonValue.Create(false),
        "true" => JsonValue.Create(true),
        _ => throw new InvalidOperationException("unknown expression"),
    };

    [Fact]
    public void T601EntryListReportsFirstShapeProblem()
    {
        Assert.Equal("the composition must be a top-level list of plugin rows",
            PresetCompositionRules.EntryListProblem(Parse("{}")));
        Assert.Equal("row 1 is not a plugin row (expected a map with a \"name\")",
            PresetCompositionRules.EntryListProblem(Parse("[1]")));
        Assert.Equal("row 1 names no plugin (a \"name\" string is required)",
            PresetCompositionRules.EntryListProblem(Parse("[{}]")));
        Assert.Equal("group row 2 must hold a list of plugin rows",
            PresetCompositionRules.EntryListProblem(Parse("[{\"name\":\"a\"},{\"name\":\"g\",\"group\":true}]")));
    }

    [Fact]
    public void T602DefinitionFlattensGroupsAndReportsConditions()
    {
        var rows = Parse("""
            [
              {"name":"enabled","id":"enabled-id"},
              {"name":"off","disabled":true},
              {"name":"on","disabled":{"__jsExpr":"false"}},
              {"name":"conditional","disabled":{"__jsExpr":"unknownVariable"}},
              {"name":"group","group":true,"disabled":{"__jsExpr":"unknownVariable"},"config":[
                {"name":"child"},{"name":"disabled-child","disabled":true}
              ]},
              {"name":"off-group","group":true,"disabled":true,"config":[{"name":"buried"}]}
            ]
            """);

        var result = PresetCompositionRules.DefinitionComposition(rows, Evaluate);
        Assert.Null(result.Broken);
        Assert.Equal(
        [
            new CompositionRow("enabled-id", "enabled", CompositionEnablement.Enabled, null),
            new CompositionRow(null, "off", CompositionEnablement.Disabled, null),
            new CompositionRow(null, "on", CompositionEnablement.Enabled, "false"),
            new CompositionRow(null, "conditional", CompositionEnablement.Conditional, "unknownVariable"),
            new CompositionRow(null, "child", CompositionEnablement.Conditional, null),
            new CompositionRow(null, "disabled-child", CompositionEnablement.Disabled, null),
            new CompositionRow(null, "buried", CompositionEnablement.Disabled, null),
        ], result.Rows);
    }

    [Fact]
    public void T603LiteralDisabledOverridesConditionalAncestor()
    {
        var rows = Parse("""
            [{"name":"g","group":true,"disabled":{"__jsExpr":"unknownVariable"},"config":[
              {"name":"child","disabled":true}
            ]}]
            """);
        var result = PresetCompositionRules.DefinitionComposition(rows, Evaluate);
        Assert.Equal(CompositionEnablement.Disabled, Assert.Single(result.Rows).Enabled);
    }

    [Fact]
    public void T604BrokenListYieldsNoRows()
    {
        var result = PresetCompositionRules.DefinitionComposition(
            Parse("[{\"name\":\"g\",\"group\":true}]"), Evaluate);
        Assert.Equal("group row 1 must hold a list of plugin rows", result.Broken);
        Assert.Empty(result.Rows);
    }
}
