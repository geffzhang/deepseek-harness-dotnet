namespace Dsh.Infra;

/// <summary>tool-lsp 的参数校验与结果呈现纯规则（URI 解析留后）。</summary>
public static class LspToolFormatting
{
    /// <summary>工具暴露的四个操作，顺序也是错误消息的一部分。</summary>
    public static IReadOnlyList<string> Operations { get; } =
        ["goToDefinition", "findReferences", "goToImplementation", "hover"];

    /// <summary>校验操作与一based坐标，换算成 seam 的零based位置。</summary>
    public static LspToolInput ParseArgs(string operation, string filePath, double line, double character)
    {
        if (!Operations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"operation must be one of {string.Join(", ", Operations)}");
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("file_path must be a non-empty string");

        return new LspToolInput(
            operation,
            filePath,
            OneBased(line, "line") - 1,
            OneBased(character, "character") - 1);
    }

    /// <summary>无 hover 与短 hover 都原样返回，长文本按总长度封顶。</summary>
    public static string FormatHover(string? contents, int maxResultChars) =>
        BoundResult(contents ?? "No hover information.", maxResultChars, "hover");

    /// <summary>按路径分组渲染零based位置；先按数量截断，再按总字符封顶。</summary>
    public static string FormatLocations(
        IReadOnlyList<LspLocationInput> locations,
        int maxLocations,
        int maxResultChars,
        string workspaceUri = "",
        Func<string, string>? renderPath = null)
    {
        ArgumentNullException.ThrowIfNull(locations);
        if (locations.Count == 0) return BoundResult("No results.", maxResultChars, "locations");

        var shown = locations.Take(maxLocations).ToArray();
        var omitted = locations.Count - shown.Length;
        var groups = new List<(string Path, List<string> Entries)>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var location in shown)
        {
            var path = renderPath is not null ? renderPath(location.Uri) : LspUriRendering.RenderUri(location.Uri, workspaceUri);
            if (!index.TryGetValue(path, out var slot))
            {
                slot = groups.Count;
                index.Add(path, slot);
                groups.Add((path, []));
            }
            groups[slot].Entries.Add($"{path}:{location.Line + 1}:{location.Character + 1}");
        }

        var lines = groups.SelectMany(group => group.Entries).ToList();
        if (omitted > 0)
            lines.Add($"… {omitted} more location{(omitted == 1 ? "" : "s")} omitted (limit {maxLocations}).");
        return BoundResult(string.Join('\n', lines), maxResultChars, "locations");
    }

    /// <summary>调用中的搜索卡：标题保留模型的一based光标，location 只到行。</summary>
    public static LspCallView PresentCall(string operation, string filePath, int line, int character) =>
        new("generic", "search", $"LSP {operation} {filePath}:{line}:{character}",
            [new LspCallLocation(filePath, line)]);

    private static int OneBased(double value, string name)
    {
        if (!double.IsFinite(value) || Math.Floor(value) != value || value < 1)
            throw new ArgumentException($"{name} must be a positive integer (one-based)");
        return (int)value;
    }

    private static string BoundResult(string text, int maxChars, string label)
    {
        if (text.Length <= maxChars) return text;
        var notice = $"\n… {label} truncated (limit {maxChars} characters).";
        if (notice.Length >= maxChars) return notice[..maxChars];
        return string.Concat(text.AsSpan(0, maxChars - notice.Length), notice);
    }
}

/// <summary>校验后的 lsp 输入。</summary>
public sealed record LspToolInput(string Operation, string FilePath, int Line, int Character);

/// <summary>一条位置，坐标是 seam 的零based。</summary>
public sealed record LspLocationInput(string Uri, int Line, int Character);

/// <summary>待调用呈现。</summary>
public sealed record LspCallView(
    string Card,
    string Kind,
    string Title,
    IReadOnlyList<LspCallLocation> Locations);

/// <summary>搜索卡上的位置（没有列）。</summary>
public sealed record LspCallLocation(string Path, int Line);
