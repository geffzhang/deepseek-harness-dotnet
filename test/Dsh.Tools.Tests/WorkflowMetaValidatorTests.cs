using System.Text.Json.Nodes;

namespace Dsh.Tools.Tests;

/// <summary>
/// 工作流元数据校验判据（上游 <c>workflow/workflow-ptc/tests/meta.spec.ts</c> 7 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 一次抛出要列全所有违规。</b> 作者改一次就该看到全部问题，不是修一条再撞下一条。
/// </remarks>
public sealed class WorkflowMetaValidatorTests
{
    private static void ExpectInvalid(JsonNode? value, params string[] fragments)
    {
        WorkflowError? thrown = null;
        try
        {
            WorkflowMetaValidator.Validate(value);
        }
        catch (WorkflowError error)
        {
            thrown = error;
        }

        Assert.NotNull(thrown);
        Assert.Equal("META_INVALID", thrown.Code);
        foreach (var fragment in fragments)
        {
            Assert.Contains(fragment, thrown.Message, StringComparison.Ordinal);
        }
    }

    private static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void AcceptsAMinimalMetaAndReturnsANormalizedCopy()
    {
        var input = Parse("""{"name":"audit","description":"audit the repo"}""");
        var meta = WorkflowMetaValidator.Validate(input);

        Assert.Equal("audit", meta.Name);
        Assert.Equal("audit the repo", meta.Description);
        Assert.Null(meta.WhenToUse);
        Assert.Null(meta.Phases);
        Assert.NotSame(input, meta); // 规范化副本，不别名调用方对象

        // 改输入不影响结果（上游判据的核心断言）
        ((JsonObject)input)["name"] = "mutated";
        Assert.Equal("audit", meta.Name);
    }

    [Fact]
    public void AcceptsTheFullShapeAndRebuildsPhasesEntryByEntry()
    {
        var meta = WorkflowMetaValidator.Validate(Parse("""
            {"name":"migrate","description":"migrate call sites","whenToUse":"large mechanical sweeps",
             "phases":[{"title":"Discover","provider":"openai"},
                       {"title":"Transform","detail":"one agent per file","model":"deepseek-v4-pro"}]}
            """));

        Assert.Equal("migrate", meta.Name);
        Assert.Equal("migrate call sites", meta.Description);
        Assert.Equal("large mechanical sweeps", meta.WhenToUse);
        Assert.Equal(
            [
                new WorkflowPhase("Discover", Provider: "openai"),
                new WorkflowPhase("Transform", "one agent per file", Model: "deepseek-v4-pro"),
            ],
            meta.Phases);
    }

    [Fact]
    public void RejectsNonObjectValuesLoud()
    {
        ExpectInvalid(null, "meta must be an object");
        ExpectInvalid(Parse("\"a string\""), "meta must be an object");
        ExpectInvalid(Parse("""[{"name":"x","description":"d"}]"""), "meta must be an object");
    }

    [Fact]
    public void RejectsUnknownFieldsByName()
    {
        ExpectInvalid(Parse("""{"name":"x","description":"d","color":"red"}"""), "meta.color is not a recognized field");
    }

    [Fact]
    public void RejectsMissingOrMistypedNameDescriptionWhenToUse()
    {
        ExpectInvalid(Parse("""{"description":"d"}"""), "meta.name must be a non-empty string");
        ExpectInvalid(Parse("""{"name":"","description":"d"}"""), "meta.name must be a non-empty string");
        ExpectInvalid(Parse("""{"name":"x"}"""), "meta.description must be a non-empty string");
        ExpectInvalid(Parse("""{"name":"x","description":42}"""), "meta.description must be a non-empty string");
        ExpectInvalid(Parse("""{"name":"x","description":"d","whenToUse":3}"""), "meta.whenToUse must be a string");
    }

    [Fact]
    public void RejectsMalformedPhasesEntryByEntry()
    {
        ExpectInvalid(Parse("""{"name":"x","description":"d","phases":"Scan"}"""), "meta.phases must be an array");
        ExpectInvalid(Parse("""{"name":"x","description":"d","phases":["Scan"]}"""), "meta.phases[0] must be an object");
        ExpectInvalid(Parse("""{"name":"x","description":"d","phases":[{"title":""}]}"""), "meta.phases[0].title must be a non-empty string");
        ExpectInvalid(Parse("""{"name":"x","description":"d","phases":[{"title":"Scan","order":1}]}"""), "meta.phases[0].order is not a recognized field");
        ExpectInvalid(Parse("""{"name":"x","description":"d","phases":[{"title":"Scan","detail":9}]}"""), "meta.phases[0].detail must be a string");
        ExpectInvalid(Parse("""{"name":"x","description":"d","phases":[{"title":"Scan","provider":9}]}"""), "meta.phases[0].provider must be a string");
        ExpectInvalid(Parse("""{"name":"x","description":"d","phases":[{"title":"Scan","model":9}]}"""), "meta.phases[0].model must be a string");
    }

    [Fact]
    public void NamesEveryViolationInOneThrow()
    {
        ExpectInvalid(
            Parse("""{"description":7,"extra":true,"phases":[{"title":"Scan"},"bad"]}"""),
            "meta.extra is not a recognized field",
            "meta.name must be a non-empty string",
            "meta.description must be a non-empty string",
            "meta.phases[1] must be an object");
    }
}
