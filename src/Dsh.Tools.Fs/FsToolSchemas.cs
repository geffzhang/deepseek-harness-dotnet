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
            var field = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = type,
                ["description"] = description,
            };

            // ⚠️ **可选参数必须「不写 required」，不能写 `required: false`。**
            //    作者面 schema 把它当**存在性标记**（上游 `required?: true`）：写了就必须是 true，
            //    否则编译器抛 `unsupported JSON schema: …required must be true when present`（实测）。
            //    这与 JSON Schema 的习惯相反，所以在这里写死，别让每个工具各记一遍。
            if (required)
            {
                field["required"] = true;
            }

            parameters[name] = field;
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

    /// <summary>`edit` 的输出规范（三格：路径 ＋ 两侧 LF 文本）。</summary>
    /// <returns>输出 schema 树。</returns>
    /// <remarks>
    /// <b>没有 <c>operation</c>、<c>before</c> 也不可空。</b> 编辑的前提是"文件存在且读得成文本"，
    /// 没有"创建"那一支——所以这两格在这里不存在，而不是留个 null 占位。
    /// </remarks>
    public static Dictionary<string, object?> EditOutputSchema() => new(StringComparer.Ordinal)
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
            ["before"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "string",
                ["required"] = true,
            },
            ["after"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "string",
                ["required"] = true,
            },
        },
    };

    /// <summary>`read` 的输出规范（路径 ＋ 1 基首行 ＋ 行数组 ＋ 总数）。</summary>
    /// <returns>输出 schema 树。</returns>
    public static Dictionary<string, object?> ReadOutputSchema() => new(StringComparer.Ordinal)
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
            ["offset"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "integer",
                ["required"] = true,
            },
            ["lines"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "array",
                ["required"] = true,
                ["items"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["number"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["type"] = "integer",
                            ["required"] = true,
                        },
                        ["text"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["type"] = "string",
                            ["required"] = true,
                        },
                    },
                },
            },
            ["totalLines"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "integer",
                ["required"] = true,
            },
        },
    };

    /// <summary>从模型参数里读 `read` 的三格（<c>offset</c>／<c>limit</c> 可空）。</summary>
    /// <param name="args">已校验的参数对象。</param>
    /// <param name="maxLimit">部署的每调用行数上限。</param>
    /// <returns>路径、1 基首行与行数（都已套过默认值）。</returns>
    /// <exception cref="InvalidOperationException">形状不对或缺少路径。</exception>
    /// <exception cref="ArgumentException">offset／limit 不是正整数，或 limit 超上限。</exception>
    public static (string Path, int Offset, int Limit) ReadReadArgs(object? args, int maxLimit)
    {
        if (args is not IReadOnlyDictionary<string, object?> map
            || (map.TryGetValue("file_path", out var rawPath) ? rawPath as string : null) is not { } path)
        {
            throw new InvalidOperationException("read requires file_path");
        }

        return FsReadToolArgs.Parse(path, OptionalInt(map, "offset"), OptionalInt(map, "limit"), maxLimit);
    }

    /// <summary>读一个可空整数参数。</summary>
    /// <param name="map">参数对象。</param>
    /// <param name="key">键。</param>
    /// <returns>值；缺席或为 null 时是 <see langword="null"/>。</returns>
    private static int? OptionalInt(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var raw)
            ? raw switch
            {
                int i => i,
                long l => (int)l,
                double d when double.IsInteger(d) => (int)d,
                null => null,
                _ => null,
            }
            : null;

    /// <summary>从模型参数里读 `edit` 的四格（<c>replace_all</c> 缺省 false）。</summary>
    /// <param name="args">已校验的参数对象。</param>
    /// <returns>路径、两侧文本与是否全部替换。</returns>
    /// <exception cref="InvalidOperationException">形状不对或缺少必需键。</exception>
    public static (string Path, string OldString, string NewString, bool ReplaceAll) ReadEditArgs(object? args)
    {
        if (args is not IReadOnlyDictionary<string, object?> map)
        {
            throw new InvalidOperationException("edit arguments must be an object");
        }

        if ((map.TryGetValue("file_path", out var path) ? path as string : null) is not { } filePath
            || (map.TryGetValue("old_string", out var oldText) ? oldText as string : null) is not { } oldString
            || (map.TryGetValue("new_string", out var newText) ? newText as string : null) is not { } newString)
        {
            throw new InvalidOperationException("edit requires file_path, old_string and new_string");
        }

        return (filePath, oldString, newString, map.TryGetValue("replace_all", out var all) && all is true);
    }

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
            // ⚠️ **必须落成字典树（`C400`）。** `FileDiff` 是 C# 记录，过不了
            //    `ToolRuntime` 对 `PresentationMeta` 的 `JsonValues.TrySnapshot`；
            //    而 `FsResultDiff.DiffsFromMeta` 本来就按字典读，所以这里换形状不丢信息。
            ["diffs"] = (diffs ?? [])
                .Select(diff => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["path"] = diff.Path,
                    ["oldText"] = diff.OldText,
                    ["newText"] = diff.NewText,
                })
                .ToList(),
        };
}
