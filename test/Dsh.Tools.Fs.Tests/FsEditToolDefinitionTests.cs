namespace Dsh.Tools.Fs.Tests;

using Dsh.Cordis;
using Dsh.Fs.Local;
using Dsh.Tools;
using Dsh.Tools.Fs;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// `edit` 的定义装配（上游 <c>edit.ts</c> 的 <c>defineTool({…})</c>）。
/// </summary>
/// <remarks>
/// <b>与 <c>write</c> 的三处不同就是这三条判据要钉的东西</b>：参数四格（三必填一可选）、
/// 输出**三格且 `before` 不可空**（编辑没有"创建"那一支）、回执措辞由**参数**里的
/// <c>replace_all</c> 决定而不是结果。
/// </remarks>
public sealed class FsEditToolDefinitionTests
{
    private static async Task<ToolDefinition> BuildAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(LocalFileSystem.Plugin, new LocalFileSystemConfig(fixture.Root)).AwaitAsync();
        return FsEditToolDefinition.Create(ctx, new FsSandboxController(ctx));
    }

    [Fact]
    public async Task T2346TheDefinitionCarriesFourParametersWithOnlyThreeRequired()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var tool = await BuildAsync(fixture);

        Assert.Equal("edit", tool.Name);

        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            tool.Schema.Parameters["properties"]);
        Assert.Equal(
            ["file_path", "new_string", "old_string", "replace_all"],
            properties.Keys.Order(StringComparer.Ordinal));

        // ⚠️ `replace_all` 是**可选**的（上游 `replace_all?: boolean`）：漏了它不该让调用失败。
        var required = Assert.IsAssignableFrom<IEnumerable<object?>>(tool.Schema.Parameters["required"])
            .Cast<string>();
        Assert.Equal(["file_path", "new_string", "old_string"], required.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task T2347TheOutputHasThreeFieldsAndNoNullableBefore()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var tool = await BuildAsync(fixture);

        var root = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(tool.Output.Schema.Raw);
        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(root["properties"]);
        Assert.Equal(["after", "before", "path"], properties.Keys.Order(StringComparer.Ordinal));

        // ⚠️ **没有 operation，before 也不可空**：编辑的前提是"文件存在且读得成文本"，
        //    没有"创建"那一支——留个 null 占位会让消费者以为"有时可空"。
        Assert.DoesNotContain("operation", properties.Keys);

        var before = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(properties["before"]);
        Assert.Equal("string", before["type"]);
        Assert.False(before.ContainsKey("oneOf"));
    }

    [Fact]
    public async Task T2348TheEnvelopeWordingComesFromTheArgumentNotTheResult()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var tool = await BuildAsync(fixture);
        var result = new FsEditToolResult("/ws/a.txt", "x", "y");

        // 单次替换。
        var single = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(tool.Output.Render(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["file_path"] = "/ws/a.txt",
                ["old_string"] = "x",
                ["new_string"] = "y",
            },
            result)));
        Assert.Equal("The file /ws/a.txt has been updated successfully.", single.Text);

        // ⚠️ 全部替换的措辞由**参数**决定：结果是同一个 `FsEditToolResult`，换的只是 args。
        var all = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(tool.Output.Render(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["file_path"] = "/ws/a.txt",
                ["old_string"] = "x",
                ["new_string"] = "y",
                ["replace_all"] = true,
            },
            result)));
        Assert.Contains("All occurrences", all.Text, StringComparison.Ordinal);
    }
}
