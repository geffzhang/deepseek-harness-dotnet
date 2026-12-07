namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class SettingsFormRulesTests
{
    private static readonly ConfigSchemaNode Schema = new(
        Dict: new Dictionary<string, ConfigSchemaNode>
        {
            ["plain"] = new(Type: "string"),
            ["nested"] = new(Dict: new Dictionary<string, ConfigSchemaNode>
            {
                ["live"] = new(Volatile: true, Type: "string"),
                ["cold"] = new(Type: "string"),
            }),
        });

    [Fact]
    public void T605PathIsLiveOnlyBeneathAVolatileDeclaration()
    {
        Assert.True(SettingsFormRules.IsVolatilePath(Schema, ["nested", "live"]));
        Assert.False(SettingsFormRules.IsVolatilePath(Schema, ["nested", "cold"]));
        Assert.False(SettingsFormRules.IsVolatilePath(Schema, ["plain"]));
        Assert.True(SettingsFormRules.IsVolatilePath(new ConfigSchemaNode(Volatile: true), []));
    }

    [Fact]
    public void T606ProjectionKeepsOnlyDeclaredFields()
    {
        var source = JsonNode.Parse("""
            {"plain":"a","nested":{"live":"b","cold":"c","extra":1},"extra":2}
            """);
        var projected = SettingsFormRules.ProjectForm(Schema, source);
        Assert.Equal("""
            {"plain":"a","nested":{"live":"b","cold":"c"}}
            """, projected!.ToJsonString());
    }

    [Fact]
    public void T607UnevaluatedExpressionIsProjectedWhole()
    {
        var expression = JsonNode.Parse("{\"__jsExpr\":\"process.env.X\"}")!;
        var projected = SettingsFormRules.ProjectForm(Schema, expression);
        Assert.Equal(expression.ToJsonString(), projected!.ToJsonString());

        var nested = JsonNode.Parse("{\"nested\":{\"__jsExpr\":\"a.b\"}}")!;
        Assert.Equal("{\"nested\":{\"__jsExpr\":\"a.b\"}}",
            SettingsFormRules.ProjectForm(Schema, nested)!.ToJsonString());
    }

    [Fact]
    public void T608PlainConfigUnwrapsVolatileAndDetachesContainers()
    {
        var wrapper = new VolatileConfig(new Dictionary<string, object?>
        {
            ["items"] = new object?[] { 1, new VolatileConfig(2) },
        });
        var plain = Assert.IsType<Dictionary<string, object?>>(SettingsFormRules.PlainConfig(wrapper));
        var items = Assert.IsType<object?[]>(plain["items"]);
        Assert.Equal(1, items[0]);
        Assert.Equal(2, items[1]);
    }
}
