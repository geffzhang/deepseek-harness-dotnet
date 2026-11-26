namespace Dsh.Tools.Fs;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Tools;

/// <summary>
/// `write` 工具的定义装配（上游 <c>write.ts</c> 的 <c>defineTool({…})</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"可执行的函数"与"模型能调用的工具"之间那一步。</b> 执行路径（<see cref="FsWriteTool"/>）
/// 已经跑通整条链，但注册表要的是 <see cref="ToolDefinition"/>：参数的作者面 schema、
/// 输出的规范 schema 与两种投影、待执行／完成的两张卡片。
/// </para>
/// <para>
/// <b>本片只造定义，不注册。</b> 注册面在 <see cref="ToolRuntime"/>／注册表，装配由更上层做
/// （`Dsh.Tools` 不能反向引本工程）。这与上游一致：`tool-fs` 导出 `apply(ctx)`，
/// 由组合层决定装不装。
/// </para>
/// </remarks>
public static class FsWriteToolDefinition
{
    /// <summary>造一份挂在这个上下文与沙箱面上的 `write` 定义。</summary>
    /// <param name="ctx">上下文（执行期要用它的 <c>fs</c> 与事件）。</param>
    /// <param name="sandbox">插件装载时造好的沙箱升级面。</param>
    /// <returns>注册表能用的定义。</returns>
    /// <exception cref="InvalidOperationException">作者面 schema 编译失败（配置/代码写错）。</exception>
    public static ToolDefinition Create(Context ctx, FsSandboxController sandbox)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sandbox);

        return DefineTool.Create(new DefineToolOptions
        {
            Name = FsWriteTool.Name,
            Description = "Create or fully replace a UTF-8 text file.",
            Parameters = FsToolSchemas.Parameters(
                ("file_path", "string", true, "Path to write, resolved by the filesystem backend. "
                    + "Provide `file_path` before `content` in the arguments."),
                ("content", "string", true, "Full UTF-8 text content to write.")),
            Output = new ToolOutputSpec(
                FsToolSchemas.OutputSchema(),
                static (_, value) =>
                {
                    var result = (FsWriteToolResult)value!;
                    return [new TextBlock(FsWriteToolArgs.FormatOutput(result.Path, result.Operation))];
                },
                static (_, value) =>
                {
                    var result = (FsWriteToolResult)value!;

                    // ⚠️ 没有旧内容就**不算差异**（创建、或旧文件是二进制／超限）：给一张空表，
                    //    而不是把整份新内容当成"全新增"。后者在 UI 上看着像"文件被重写了"。
                    return FsToolSchemas.PresentationMeta(
                        result.Path,
                        result.Operation,
                        result.Before is null
                            ? null
                            : FsResultDiff.ComputeHunkDiffs(result.Path, result.Before, result.After));
                }),
            Execute = async (args, runCtx) =>
            {
                var (path, content) = FsToolSchemas.ReadWriteArgs(args);
                return await FsWriteTool.ExecuteAsync(
                    ctx,
                    sandbox,
                    runCtx.Execution,
                    path,
                    content).ConfigureAwait(false);
            },
            PresentCall = static args =>
            {
                var (path, content) = FsToolSchemas.ReadWriteArgs(args);
                return new ToolCallView.DiffCard(
                    $"Write {path}",
                    [new FileDiff(path, null, content)],
                    [new FileLocation(path)]);
            },
            PresentResult = static (args, result) =>
            {
                if (result.IsError)
                {
                    return null;
                }

                var (path, content) = FsToolSchemas.ReadWriteArgs(args);
                var diffs = FsResultDiff.DiffsFromMeta(result.Meta)
                    ?? [new FileDiff(FsResultDiff.PathFromMeta(result.Meta) ?? path, null, content)];

                return new ToolResultView.DiffCard(diffs, $"Write {path}");
            },
        });
    }
}
