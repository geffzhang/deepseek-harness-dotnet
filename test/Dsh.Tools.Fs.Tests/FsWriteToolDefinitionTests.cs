namespace Dsh.Tools.Fs.Tests;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Tools;
using Dsh.Tools.Fs;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// `write` 的定义装配（上游 <c>write.ts</c> 的 <c>defineTool({…})</c>）。
/// </summary>
/// <remarks>
/// <b>只判"装上去的那几格长什么样"，不判执行</b>——执行路径另有 3 条判据
/// （<c>FsWriteToolTests</c>）。这里要钉的是：名字与两格必填参数、输出的规范 schema 四格、
/// 以及渲染出来的是不是那段回执。
/// </remarks>
public sealed class FsWriteToolDefinitionTests
{
    private static async Task<(Context Ctx, ToolDefinition Tool)> BuildAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(LocalFileSystem.Plugin, new LocalFileSystemConfig(fixture.Root)).AwaitAsync();
        return (ctx, FsWriteToolDefinition.Create(ctx, new FsSandboxController(ctx)));
    }

    [Fact]
    public async Task T2343TheDefinitionCarriesTheNameAndBothRequiredParameters()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (_, tool) = await BuildAsync(fixture);

        Assert.Equal("write", tool.Name);
        Assert.Contains("fully replace", tool.Schema.Description, StringComparison.Ordinal);

        // ⚠️ 编译后的参数表里除了两个属性还有 schema 自己的键（根上的 `type`／`additionalProperties`），
        //    所以**不断言总数**——断言"这两格在、且都是必填的字符串"。
        // ⚠️ 作者面那棵"逐属性"的树编译之后被包成 JSON Schema 的根：
        //    属性在 `properties` 下、必填名字在根上的 `required` 数组里。第一版直接在根上找
        //    `file_path`，红得很干脆（根只有 type／properties／required 三格）。
        var parameters = tool.Schema.Parameters;
        Assert.Equal("object", parameters["type"]);

        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(parameters["properties"]);
        Assert.Equal(["content", "file_path"], properties.Keys.Order(StringComparer.Ordinal));

        var path = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(properties["file_path"]);
        Assert.Equal("string", path["type"]);

        var required = Assert.IsAssignableFrom<IEnumerable<object?>>(parameters["required"]).Cast<string>();
        Assert.Equal(["content", "file_path"], required.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task T2344TheOutputSchemaPinsTheFourFieldsIncludingANullableBefore()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (_, tool) = await BuildAsync(fixture);

        var schema = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(tool.Output.Schema.Raw);
        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(schema["properties"]);

        Assert.Equal(
            ["after", "before", "operation", "path"],
            properties.Keys.Order(StringComparer.Ordinal));

        // ⚠️ `before` 是 **required 且可为 null**：缺这一格与"没有旧内容"是两件事——
        //    前者是装配漏了，后者才是"创建 / 拿不到基线"。
        // ⚠️ 编译之后 `required` 移到**根上那个数组**（JSON Schema 的写法），不再挂在属性节点上：
        //    在属性节点上找 `required` 会 KeyNotFound——第一版就是这么红的。
        var required = schema["required"] as IEnumerable<object?>
            ?? throw new InvalidOperationException("the compiled output schema has no required list");
        Assert.Equal(
            ["after", "before", "operation", "path"],
            required.Cast<string>().Order(StringComparer.Ordinal));

        // `before` 可为 null 是两格 `oneOf`（string ／ null）：缺这一格与"没有旧内容"是两件事。
        var before = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(properties["before"]);
        Assert.Equal(2, Assert.IsAssignableFrom<IEnumerable<object?>>(before["oneOf"]).Count());
    }

    [Fact]
    public async Task T2345RenderingProducesTheModelFacingEnvelope()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (_, tool) = await BuildAsync(fixture);

        var blocks = tool.Output.Render(
            null,
            new FsWriteToolResult("/ws/a.txt", FsWriteOperation.Update, "old", "new"));

        var text = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(blocks));
        Assert.Equal(
            "<path>/ws/a.txt</path>\n<type>file</type>\n<content>\nUpdated file\n</content>",
            text.Text);
    }
}
