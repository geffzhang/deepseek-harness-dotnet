namespace Dsh.Tools.Fs;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Tools;

/// <summary>
/// `read` 工具的定义装配（上游 <c>read.ts</c> 的 <c>defineTool({…})</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是三个工具里唯一带"呈现元数据"的一个。</b> 读的结构化窗口（行号 ＋ 文本）在屏幕上要
/// 渲染成代码视图，而**模型看到的只有那段文本信封**——回放时从信封里恢复不出行号。
/// 所以窗口必须单独进 <c>meta</c>（`PresentationMeta`），`PresentResult` 再从 meta 重建卡片。
/// </para>
/// <para>
/// <b>`truncatedByBytes` 在 <c>Render</c> 里是**推出来的**，不是结果里带的。</b> 上游用
/// `lines.length &lt; limit &amp;&amp; endLine &lt; totalLines`：窗口比要的少、而文件还没到头，
/// 那就只可能是字节上限拦的。这条推理只在 <c>Render</c> 里成立——那里同时拿得到 args 与 value。
/// </para>
/// </remarks>
public static class FsReadToolDefinition
{
    /// <summary>造一份挂在这个上下文上的 `read` 定义。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="caps">这次部署的读上限。</param>
    /// <returns>注册表能用的定义。</returns>
    public static ToolDefinition Create(Context ctx, ReadToolCaps caps)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(caps);

        return DefineTool.Create(new DefineToolOptions
        {
            Name = FsReadTool.Name,
            Description = "Read a UTF-8 text file and return line-numbered content.",
            Parameters = FsToolSchemas.Parameters(
                ("file_path", "string", true, "Path to read, resolved by the filesystem backend."),
                ("offset", "number", false, "1-based first line to return. Defaults to 1."),
                ("limit", "number", false, $"Maximum number of lines to return. Defaults to {caps.Limit}.")),
            Output = new ToolOutputSpec(
                FsToolSchemas.ReadOutputSchema(),
                (args, value) =>
                {
                    // ⚠️ 执行路径送进来的是**过无损 JSON 快照之后的字典**，不是 `FsReadToolResult`
                    //    （见下面的 `ToJson`）。判据直接喂记录时也要能读——两种形状都认。
                    var result = AsView(value);
                    var (_, offset, limit) = FsToolSchemas.ReadReadArgs(args, caps.Limit);
                    var endLine = result.Lines.Count > 0 ? result.Lines[^1].Number : Math.Max(0, result.Offset - 1);

                    // 窗口比要的少、而文件还没到头 ⇒ 只可能是字节上限拦的。
                    var truncatedByBytes = result.Lines.Count < limit && endLine < result.TotalLines;

                    return
                    [
                        new TextBlock(FsReadRender.FormatReadOutput(
                            result.Path,
                            new FileReadOutcome(result.Offset, result.Lines, result.TotalLines, truncatedByBytes))),
                    ];
                },
                static (_, value) => ToJson(AsView(value))),
            // 读之间互不干扰：没有"读到的旧版本"会让后续受保护的变更写错东西。
            IsConcurrencySafe = static _ => true,
            Execute = async (args, runCtx) =>
            {
                var (path, offset, limit) = FsToolSchemas.ReadReadArgs(args, caps.Limit);
                var result = await FsReadTool.ExecuteAsync(ctx, caps, runCtx.Execution, path, offset, limit)
                    .ConfigureAwait(false);

                // ⚠️ **这里必须过 JSON 纯值。** `ToolRuntime.CreateSuccessResult` 对工具返回值做
                //    `JsonValues.TrySnapshot`，而 `FsReadToolResult` 是一条 C# 记录——过不了那道门，
                //    整个调用会变成 `INVALID_TOOL_OUTPUT: value is not lossless JSON`。
                //    §679 的判据直接调 `FsReadTool.ExecuteAsync`，所以从来没撞上这一格；
                //    P2.2b 第一次让真注册表执行 `read` 才把它揪出来。
                return ToJson(result);
            },
            PresentCall = static args =>
            {
                var offset = args is IReadOnlyDictionary<string, object?> map
                    && map.TryGetValue("offset", out var raw)
                    && raw is int value
                        ? value
                        : 1;
                var path = args is IReadOnlyDictionary<string, object?> arguments
                    && arguments.TryGetValue("file_path", out var rawPath)
                        ? rawPath as string ?? string.Empty
                        : string.Empty;

                return new ToolCallView.GenericCard(
                    $"Read {path}",
                    ToolCallKind.Read,
                    Locations: [new FileLocation(path, offset)]);
            },
            PresentResult = static (_, result) =>
            {
                if (result.IsError || FsReadRender.ReadMetaFromMeta(result.Meta) is not { } meta)
                {
                    return null;
                }

                return new ToolResultView.ReadCard(
                    meta.Path,
                    (int)meta.Offset,
                    meta.Lines.Select(line => new ReadFileLine((int)line.Number, line.Text)).ToList(),
                    (int)meta.TotalLines);
            },
        });
    }

    /// <summary>把读窗口收成输出 schema 那一份纯 JSON 形状。</summary>
    /// <param name="result">读窗口。</param>
    /// <returns>字典树（只含 string / long / 字典 / 列表）。</returns>
    private static Dictionary<string, object?> ToJson(FsReadToolResult result) => new(StringComparer.Ordinal)
    {
        ["path"] = result.Path,
        ["offset"] = result.Offset,
        ["lines"] = result.Lines
            .Select(line => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["number"] = line.Number,
                ["text"] = line.Text,
            })
            .ToList(),
        ["totalLines"] = result.TotalLines,
    };

    /// <summary>读两种形状：判据直接喂的记录，与执行路径送来的快照字典。</summary>
    /// <param name="value">工具返回值（已快照或未快照）。</param>
    /// <returns>同一份读窗口。</returns>
    /// <exception cref="InvalidOperationException">形状不认识。</exception>
    private static FsReadToolResult AsView(object? value)
    {
        if (value is FsReadToolResult typed)
        {
            return typed;
        }

        if (value is not IReadOnlyDictionary<string, object?> map)
        {
            throw new InvalidOperationException(
                $"read output must be a tool result or a JSON object, got {value?.GetType().Name ?? "null"}");
        }

        var lines = map["lines"] as IEnumerable<object?> ?? [];
        return new FsReadToolResult(
            map["path"] as string ?? string.Empty,
            map["offset"] is long offset ? offset : 0,
            lines.Select(line => line is IReadOnlyDictionary<string, object?> item
                ? new FileTextLine(
                    item["number"] is long number ? number : 0,
                    item["text"] as string ?? string.Empty)
                : throw new InvalidOperationException("read output line is not a JSON object"))
                .ToList(),
            map["totalLines"] is long total ? total : 0);
    }
}
