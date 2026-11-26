namespace Dsh.Tools.Fs;

using Dsh.Fs;

/// <summary>
/// fs 工具族的作者面 schema 与元数据小工具（`write`／`edit` 共用）。
/// </summary>
/// <remarks>
/// <b>参数 schema 在本仓是一棵 <c>Dictionary&lt;string, object?&gt;</c> 树</b>（`C276`）：
/// 没有类型化的作者面 DSL，于是"每个属性一格、值为 <c>{type, required, description}</c>"这件事
/// 只能靠工厂收敛一次。两处各写一遍的后果是某个工具漏了 <c>required</c>，而它只在模型少给参数
/// 时才显形。
/// </remarks>
internal static class FsToolSchemas
{
    /// <summary>拼一棵"逐属性"的参数 schema。</summary>
    /// <param name="fields">(名字, 类型, 必填, 描述)。</param>
    /// <returns>作者面参数树。</returns>
    public static Dictionary<string, object?> Parameters(
        params (string Name, string Type, bool Required, string Description)[] fields)
    {
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, type, required, description) in fields)
        {
            parameters[name] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = type,
                ["required"] = required,
                ["description"] = description,
            };
        }

        return parameters;
    }

    /// <summary>`write` 的输出规范（四格，`before` 可为 null）。</summary>
    /// <returns>输出 schema 树。</returns>
    public static Dictionary<string, object?> OutputSchema() => new(StringComparer.Ordinal)
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["path"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "string",
                ["required"] = true,
                ["description"] = "Canonical absolute path in the filesystem execution world.",
            },
            ["operation"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "string",
                ["required"] = true,
                ["enum"] = new[] { "create", "update" },
            },
            ["before"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["required"] = true,
                ["oneOf"] = new object[]
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "null" },
                },
            },
            ["after"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "string",
                ["required"] = true,
            },
        },
    };

    /// <summary>从模型参数里读 `write` 的两格。</summary>
    /// <param name="args">已校验的参数对象。</param>
    /// <returns>路径与内容。</returns>
    /// <exception cref="InvalidOperationException">形状不对（不是字典或缺少键）。</exception>
    public static (string Path, string Content) ReadWriteArgs(object? args)
    {
        if (args is not IReadOnlyDictionary<string, object?> map)
        {
            throw new InvalidOperationException("write arguments must be an object");
        }

        return (map.TryGetValue("file_path", out var path) ? path as string : null)
                is { } filePath
            && (map.TryGetValue("content", out var content) ? content as string : null) is { } text
            ? (filePath, text)
            : throw new InvalidOperationException("write requires file_path and content");
    }

    /// <summary>造呈现元数据（`operation`／`path`／`diffs` 三格）。</summary>
    /// <param name="path">规范路径。</param>
    /// <param name="operation">创建还是替换。</param>
    /// <param name="diffs">差异；<see langword="null"/> 表示"没有可算的差异"。</param>
    /// <returns>元数据对象。</returns>
    public static object PresentationMeta(string path, FsWriteOperation operation, IReadOnlyList<FileDiff>? diffs) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["operation"] = operation == FsWriteOperation.Create ? "create" : "update",
            ["path"] = path,
            ["diffs"] = diffs ?? [],
        };
}
