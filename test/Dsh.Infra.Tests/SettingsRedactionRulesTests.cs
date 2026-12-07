namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class SettingsRedactionRulesTests
{
    private static readonly SettingsSchemaNode Secret = new(Secret: true);
    private static readonly SettingsSchemaNode Text = new(Type: "string");

    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();

    [Fact]
    public void T577ObjectSecretsAreRemovedWithoutMutatingInput()
    {
        var schema = new SettingsSchemaNode(Type: "object", Properties: new Dictionary<string, SettingsSchemaNode>
        {
            ["token"] = Secret,
            ["name"] = Text,
        });
        var input = Json("{\"token\":\"abc\",\"name\":\"n\",\"other\":1}");

        var result = SettingsRedactionRules.Redact(schema, input);

        Assert.False(result.Value!.AsObject().ContainsKey("token"));
        Assert.Equal("n", result.Value["name"]!.GetValue<string>());
        Assert.Equal(1, result.Value["other"]!.GetValue<int>());
        Assert.Equal("abc", input["token"]!.GetValue<string>());
        Assert.Equal(["token"], result.Secrets[0].Path);
        Assert.True(result.Secrets[0].Set);

        var unset = SettingsRedactionRules.Redact(schema, Json("{\"name\":\"n\"}"));
        Assert.False(unset.Secrets[0].Set);
    }

    [Fact]
    public void T578DictAndArraySecretsUseConcreteKeysAndIndexes()
    {
        var dict = SettingsRedactionRules.Redact(new SettingsSchemaNode(Type: "dict", Inner: Secret),
            Json("{\"a\":\"1\",\"b\":\"2\"}"));
        Assert.Equal("{}", dict.Value!.ToJsonString());
        Assert.Equal([["a"], ["b"]], dict.Secrets.Select(secret => secret.Path.ToArray()).ToArray());
        Assert.All(dict.Secrets, secret => Assert.True(secret.Set));

        var array = SettingsRedactionRules.Redact(new SettingsSchemaNode(Type: "array", Inner: Secret),
            JsonNode.Parse("[\"x\"]"));
        Assert.Equal("[null]", array.Value!.ToJsonString());
        Assert.Equal(["0"], array.Secrets[0].Path);
    }

    [Fact]
    public void T579UnionBranchesAllContributeSecretPositions()
    {
        var schema = new SettingsSchemaNode(Type: "union", Branches:
        [
            new SettingsSchemaNode(Type: "object", Properties: new Dictionary<string, SettingsSchemaNode> { ["a"] = Secret }),
            new SettingsSchemaNode(Type: "object", Properties: new Dictionary<string, SettingsSchemaNode> { ["b"] = Secret }),
        ]);

        var result = SettingsRedactionRules.Redact(schema, Json("{\"a\":\"1\",\"b\":\"2\"}"));

        Assert.Equal("{}", result.Value!.ToJsonString());
        Assert.Equal([["a"], ["b"]], result.Secrets.Select(secret => secret.Path.ToArray()).ToArray());
    }

    [Fact]
    public void T580RepeatedSlotKeepsSetAndMissingValueStillEnumeratesObjectSlots()
    {
        var schema = new SettingsSchemaNode(Type: "object", Properties: new Dictionary<string, SettingsSchemaNode>
        {
            ["token"] = new SettingsSchemaNode(Type: "union", Branches: [Secret, Secret]),
        });

        var result = SettingsRedactionRules.Redact(schema, Json("{\"token\":\"abc\"}"));
        Assert.Single(result.Secrets);
        Assert.True(result.Secrets[0].Set);

        var missing = SettingsRedactionRules.Redact(schema, null);
        Assert.Null(missing.Value);
        Assert.Single(missing.Secrets);
        Assert.False(missing.Secrets[0].Set);
    }
}
