namespace Dsh.Tools.Fs.Tests;

using Dsh.Cordis;
using Dsh.Fs.Local;
using Dsh.Tools;
using Dsh.Tools.Fs;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// `read` 的定义装配（上游 <c>read.ts</c> 的 <c>defineTool({…})</c>）。
/// </summary>
/// <remarks>
/// <b>它是三个工具里唯一带呈现元数据的一个</b>：扫描窗口（行号＋文本）要进 <c>meta</c>，
/// 因为模型看到的只有那段文本信封——回放时从信封里恢复不出行号。
/// </remarks>
public sealed class FsReadToolDefinitionTests
{
    private static readonly ReadToolCaps Caps = new(
        Limit: FsReadToolArgs.DefaultLimit,
        MaxLineLength: FsReadRender.DefaultMaxLineLength,
        MaxBytes: FsReadRender.DefaultMaxBytes,
        StreamMinSize: FsReadToolArgs.DefaultStreamMinSize);

    private static async Task<ToolDefinition> BuildAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(LocalFileSystem.Plugin, new LocalFileSystemConfig(fixture.Root)).AwaitAsync();
        return FsReadToolDefinition.Create(ctx, Caps);
    }

    [Fact]
    public async Task T2363TheDefinitionHasThreeParametersWithOnlyThePathRequired()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var tool = await BuildAsync(fixture);

        Assert.Equal("read", tool.Name);

        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            tool.Schema.Parameters["properties"]);
        Assert.Equal(
            ["file_path", "limit", "offset"],
            properties.Keys.Order(StringComparer.Ordinal));

        // ⚠️ `offset`／`limit` 可选：漏了就用默认值，不该让调用失败。
        var required = Assert.IsAssignableFrom<IEnumerable<object?>>(tool.Schema.Parameters["required"])
            .Cast<string>();
        Assert.Equal(["file_path"], required);
    }

    [Fact]
    public async Task T2364TheRenderDerivesByteCapTruncationAndProducesTheFooter()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var tool = await BuildAsync(fixture);

        // 窗口比要的少（2 < 5）而文件还没到头（3 > 2）⇒ 只可能是字节上限拦的。
        var capped = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(tool.Output.Render(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["file_path"] = "/ws/a.txt",
                ["limit"] = 5,
            },
            new FsReadToolResult("/ws/a.txt", 1, [new FileTextLine(1, "a"), new FileTextLine(2, "b")], 3))));
        Assert.Contains("(Output capped.", capped.Text, StringComparison.Ordinal);

        // 要到的最少、且文件到头 ⇒ 正常的"到头"页脚。
        var done = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(tool.Output.Render(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["file_path"] = "/ws/a.txt" },
            new FsReadToolResult("/ws/a.txt", 1, [new FileTextLine(1, "a")], 1))));
        Assert.Contains("(End of file - total 1 lines)", done.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T2365ThePresentationMetaCarriesTheWindowAndNarrowsBack()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var tool = await BuildAsync(fixture);
        var result = new FsReadToolResult("/ws/a.txt", 2, [new FileTextLine(2, "b")], 7);

        var meta = tool.Output.PresentationMeta!(null, result);

        // ⚠️ 窗口必须单独进 meta：模型看到的只是文本信封，回放时从里面恢复不出行号。
        var narrowed = Assert.IsType<FsReadMeta>(FsReadRender.ReadMetaFromMeta(meta));
        Assert.Equal("/ws/a.txt", narrowed.Path);
        Assert.Equal(2, narrowed.Offset);
        Assert.Equal(7, narrowed.TotalLines);
        Assert.Equal([2L], narrowed.Lines.Select(line => line.Number));

        // 卡片从 meta 重建（回放安全）。
        // ⚠️ 传**合法参数**：参数不合法时三个软回调（PresentCall/PresentResult/IsConcurrencySafe）
        //    按契约退化成没有呈现意图——第一版传 null，于是卡片恒为 null（实测）。
        // ⚠️ `ToolResultView` 是 union：返回的是**它的一个 case**（运行时类型是 union 本身），
        //    所以要按 case 抽样而不是 `IsType<ReadCard>`（第一版这么写，红在类型上）。
        var view = tool.PresentResult!(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["file_path"] = "/ws/a.txt" },
            new ToolResult([], IsError: false, meta));
        // union 的运行时类型就是 union 本身，case 要用**模式匹配**取出来（`IsType` 取不到）。
        if (view is not ToolResultView.ReadCard card)
        {
            Assert.Fail("the completed view must be a read card");
            return;
        }

        Assert.Equal("/ws/a.txt", card.Path);
        Assert.Equal(2, card.Offset);
        Assert.Equal(7, card.TotalLines);
    }
}
