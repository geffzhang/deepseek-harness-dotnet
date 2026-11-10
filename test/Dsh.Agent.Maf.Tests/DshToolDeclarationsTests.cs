namespace Dsh.Agent.Maf.Tests;

using System.Text.Json;
using Dsh.Ai;
using Microsoft.Extensions.AI;

/// <summary>
/// §350 —— B4 装配：`ToolSchema → DshToolAdapter` 的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：§341 只落 `DshToolAdapter` 声明形状、§343 只判「注入声明 →
/// `ChatOptions.Tools`」；「dsh 的 `ToolSchema` 怎么变成那个形状」这一格
/// 此前没人判过。`Dsh.Agent.Maf` 此前只引用 MAF 包，本片第一次加自有工程引用。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉 name/description 与源顺序、
/// T2 只钉参数 schema 的结构逐位（解析后，不看文本长相）、
/// T3 只钉 `DeferLoading` 不泄漏进模型输入；每条配正对照。
/// </para>
/// </remarks>
public sealed class DshToolDeclarationsTests
{
    private static IReadOnlyDictionary<string, object?> Simple() =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["path"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                },
            },
        };

    private static IReadOnlyDictionary<string, object?> Nested() =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["count"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "integer",
                },
                ["tags"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "array",
                },
            },
        };

    [Fact]
    public void ASchemaProjectsItsNameDescriptionAndSourceOrderVerbatim()
    {
        var schemas = new[]
        {
            new ToolSchema("read", "Reads a file", Simple()),
            new ToolSchema("write", "Writes a file", Nested()),
        };

        var functions = DshToolDeclarations.FromSchemas(schemas);

        // 本条**只钉** name/description 与源顺序（不判 schema 内容，留给 T2/T3）。
        Assert.Equal(2, functions.Count);
        Assert.Equal(["read", "write"], functions.Select(f => f.Name));
        Assert.Equal(["Reads a file", "Writes a file"], functions.Select(f => f.Description));

        // 正对照：形状确实是 M.E.AI 的 AIFunction，声明也能被 MAF 读到。
        Assert.IsAssignableFrom<AIFunction>(functions[0]);
        Assert.Equal("read", functions[0].AsDeclarationOnly().Name);
    }

    [Fact]
    public void AParameterSchemaIsDumpedWithoutReflection()
    {
        var schemas = new[]
        {
            new ToolSchema("one", "first", Simple()),
            new ToolSchema("two", "second", Nested()),
        };

        var functions = DshToolDeclarations.FromSchemas(schemas);

        // 本条**只钉**参数 schema 的结构逐位（两档，属性组合 ≠ 固定单点）：
        // 解析后 type 与 properties 的键逐位相等，不依赖 dumper 的空白风格。
        var expectedKeys = new[] { new[] { "path" }, new[] { "count", "tags" } };
        for (var index = 0; index < functions.Count; index++)
        {
            using var document = JsonDocument.Parse(functions[index].JsonSchema.GetRawText());
            Assert.Equal("object", document.RootElement.GetProperty("type").GetString());
            Assert.Equal(
                expectedKeys[index],
                document.RootElement.GetProperty("properties")
                    .EnumerateObject().Select(p => p.Name));
        }
    }

    [Fact]
    public void DeferLoadingNeverLeaksIntoTheModelInput()
    {
        var schemas = new[]
        {
            new ToolSchema("lazy", "Loaded on demand", Simple(), DeferLoading: true),
            new ToolSchema("eager", "Loaded now", Nested()),
        };

        var functions = DshToolDeclarations.FromSchemas(schemas);

        // 本条**只钉**白名单：Schemas() 只给模型 name/description/parameters，
        // DeferLoading 是装配元数据，不许变成请求字节的一部分。
        foreach (var function in functions)
        {
            Assert.DoesNotContain("deferLoading", function.JsonSchema.GetRawText());
            Assert.DoesNotContain("DeferLoading", function.JsonSchema.GetRawText());
        }

        // 正对照：两个声明都在、顺序没被丢（不是「整条被废掉」也全绿）。
        Assert.Equal(["lazy", "eager"], functions.Select(f => f.Name));
    }
}
