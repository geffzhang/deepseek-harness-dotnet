namespace Dsh.Tools.Fs;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Tools;

/// <summary>
/// `edit` 工具的定义装配（上游 <c>edit.ts</c> 的 <c>defineTool({…})</c>）。
/// </summary>
/// <remarks>
/// <b>与 <c>write</c> 同构，三处不同</b>：① 参数多三格（<c>old_string</c>／<c>new_string</c>／
/// <c>replace_all</c>）；② 输出没有 <c>operation</c>、<c>before</c> 不可空（编辑没有"创建"那一支）；
/// ③ 回执措辞取决于**参数**里的 <c>replace_all</c>，不是结果——所以 <c>Render</c> 要读 args。
/// </remarks>
public static class FsEditToolDefinition
{
    /// <summary>造一份挂在这个上下文与沙箱面上的 `edit` 定义。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="sandbox">插件装载时造好的沙箱升级面。</param>
    /// <returns>注册表能用的定义。</returns>
    public static ToolDefinition Create(Context ctx, FsSandboxController sandbox)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sandbox);

        return DefineTool.Create(new DefineToolOptions
        {
            Name = FsEditTool.Name,
            Description = "Replace an exact literal string in a UTF-8 text file. "
                + "By default the string must match exactly once; set replace_all to replace every occurrence.",
            Parameters = FsToolSchemas.Parameters(
                ("file_path", "string", true, "Path to edit, resolved by the filesystem backend."),
                ("old_string", "string", true, "Exact literal text to replace (must differ from new_string)."),
                ("new_string", "string", true, "Replacement text; an empty string deletes the match."),
                ("replace_all", "boolean", false, "Replace every occurrence instead of requiring exactly one.")),
            Output = new ToolOutputSpec(
                FsToolSchemas.EditOutputSchema(),
                // 执行路径送进来的是过无损 JSON 快照的字典；判据直接喂的仍是记录——两种都认。
                static (args, value) =>
                {
                    var result = AsView(value);
                    var (_, _, _, replaceAll) = FsToolSchemas.ReadEditArgs(args);
                    return [new TextBlock(FsEditTool.FormatOutput(result.Path, replaceAll))];
                },
                static (_, value) =>
                {
                    var result = AsView(value);
                    return FsToolSchemas.PresentationMeta(
                        result.Path,
                        FsWriteOperation.Update,
                        FsResultDiff.ComputeHunkDiffs(result.Path, result.Before, result.After));
                }),
            Execute = async (args, runCtx) =>
            {
                var (path, oldString, newString, replaceAll) = FsToolSchemas.ReadEditArgs(args);
                var result = await FsEditTool.ExecuteAsync(
                    ctx,
                    sandbox,
                    runCtx.Execution,
                    path,
                    oldString,
                    newString,
                    replaceAll).ConfigureAwait(false);

                // ⚠️ 与 read/write 同一道门（`C400`）：C# 记录过不了 `JsonValues.TrySnapshot`。
                return ToJson(result);
            },
            PresentCall = static args =>
            {
                var (path, oldString, newString, _) = FsToolSchemas.ReadEditArgs(args);
                return new ToolCallView.DiffCard(
                    $"Edit {path}",
                    [new FileDiff(path, oldString, newString)],
                    [new FileLocation(path)]);
            },
            PresentResult = static (args, result) =>
            {
                if (result.IsError)
                {
                    return null;
                }

                var (path, _, newString, _) = FsToolSchemas.ReadEditArgs(args);
                var diffs = FsResultDiff.DiffsFromMeta(result.Meta)
                    ?? [new FileDiff(FsResultDiff.PathFromMeta(result.Meta) ?? path, null, newString)];

                return new ToolResultView.DiffCard(diffs, $"Edit {path}");
            },
        });
    }

    /// <summary>把编辑结果收成输出 schema 那份纯 JSON 形状（三格、两侧都是 LF 文本）。</summary>
    private static Dictionary<string, object?> ToJson(FsEditToolResult result) => new(StringComparer.Ordinal)
    {
        ["path"] = result.Path,
        ["before"] = result.Before,
        ["after"] = result.After,
    };

    /// <summary>读两种形状：判据直接喂的记录，与真注册表执行后送来的快照字典。</summary>
    private static FsEditToolResult AsView(object? value)
    {
        if (value is FsEditToolResult typed)
        {
            return typed;
        }

        if (value is not IReadOnlyDictionary<string, object?> map)
        {
            throw new InvalidOperationException(
                $"edit output must be a tool result or a JSON object, got {value?.GetType().Name ?? "null"}");
        }

        return new FsEditToolResult(
            map["path"] as string ?? string.Empty,
            map["before"] as string ?? string.Empty,
            map["after"] as string ?? string.Empty);
    }
}
