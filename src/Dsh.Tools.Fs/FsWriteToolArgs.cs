namespace Dsh.Tools.Fs;

using Dsh.Tools;

using Dsh.Fs;

/// <summary>
/// `write` 工具的参数把戏与模型可见回执（上游 <c>tool-fs/src/write.ts</c> 的两段纯函数）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它们被单独拎出来，是因为这两段是"schema 表达不了、又不该进工具体"的规则。</b>
/// 上游注释写得很直白：*"Validate value constraints the schema DSL can't express"*。
/// 参数 schema 能说"这是字符串"，说不了"这个字符串不能全是空白"。
/// </para>
/// <para>
/// <b>空 <c>content</c> 是合法的。</b> 它写的就是一个空文件——把空串当"没给内容"拒掉，
/// 会让"清空一个文件"这件事没有工具能做（而它是最常见的操作之一）。
/// </para>
/// </remarks>
public static class FsWriteToolArgs
{
    /// <summary>校验并归一一次 <c>write</c> 的参数（上游 <c>parseWriteArgs</c>）。</summary>
    /// <param name="filePath">模型给的路径。</param>
    /// <param name="content">完整的新内容。</param>
    /// <returns>归一后的参数（路径保持原样、内容原样透传）。</returns>
    /// <exception cref="ArgumentException"><paramref name="filePath"/> 全是空白。</exception>
    /// <remarks>
    /// <b>路径**不**做空白修剪。</b> 上游返回的是 <c>args.file_path</c> 原值：
    /// 一个带前后空格的路径在 POSIX 上是**另一个文件**，替模型修剪等于替它改目标。
    /// </remarks>
    public static (string FilePath, string Content) Parse(string filePath, string content)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(content);

        return filePath.Trim().Length == 0
            ? throw new ArgumentException("file_path must be a non-empty string", nameof(filePath))
            : (filePath, content);
    }

    /// <summary>把一次写入结果渲染成模型可见的那段回执（上游 <c>formatWriteOutput</c>）。</summary>
    /// <param name="displayPath">后端解析出来的展示路径（回执里 <c>&lt;path&gt;</c> 那一格）。</param>
    /// <param name="operation">这次是创建还是替换。</param>
    /// <returns>回执正文；**不回显文件内容**。</returns>
    /// <remarks>
    /// <b>不回显内容，是因为模型刚写过它。</b> 回显一次会把上下文白烧一遍，而且大文件直接爆预算——
    /// 回执要说清的只有"哪个文件、发生了什么"。
    /// </remarks>
    public static string FormatOutput(string displayPath, FsWriteOperation operation)
    {
        ArgumentNullException.ThrowIfNull(displayPath);

        var verb = operation == FsWriteOperation.Create ? "Created" : "Updated";
        return $"<path>{displayPath}</path>\n<type>file</type>\n<content>\n{verb} file\n</content>";
    }
}
