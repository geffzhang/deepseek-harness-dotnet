namespace Dsh.Tools.Fs;

using Dsh.Cordis;
using Dsh.Fs;

/// <summary>一次 `read` 的结果（上游输出 schema 的四格）。</summary>
/// <param name="Path">规范绝对路径。</param>
/// <param name="Offset">请求的 1 基首行。</param>
/// <param name="Lines">窗口内的行（保留文件自己的行号）。</param>
/// <param name="TotalLines">精确总行数。</param>
public sealed record FsReadToolResult(
    string Path,
    long Offset,
    IReadOnlyList<FileTextLine> Lines,
    long TotalLines);

/// <summary>
/// `read` 工具的执行路径（上游 <c>tool-fs/src/read.ts</c> 的 <c>execute</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>只 stat 一次。</b> 上游注释：那一次 stat 同时给出三件事——缺席观测、类型检查、
/// 以及大小分流用的尺寸与记观测用的版本。工具层再 stat 一次只会多一个竞态窗口。
/// </para>
/// <para>
/// <b>大文件与"尺寸未知"都走流式。</b> 上游原话：*"Stream when the file is large OR size is unknown,
/// so a size-less backend never buffers an arbitrarily large file."* 尺寸未知时按"大"处理，
/// 是这条分流里唯一安全的方向——反过来（未知按小）等于把无界缓冲留给远端后端。
/// </para>
/// </remarks>
public static class FsReadTool
{
    /// <summary>工具名。</summary>
    public const string Name = "read";

    /// <summary>执行一次 `read`。</summary>
    /// <param name="ctx">上下文（<c>fs</c> 与事件都在这里）。</param>
    /// <param name="caps">这次部署的读上限。</param>
    /// <param name="exec">当前工具执行（观测事件的 actor）。</param>
    /// <param name="filePath">模型给的路径。</param>
    /// <param name="offset">1 基首行；<see langword="null"/> 表示 1。</param>
    /// <param name="limit">最多几行；<see langword="null"/> 表示部署上限。</param>
    /// <returns>规范路径、1 基首行、窗口内的行与总行数。</returns>
    /// <exception cref="FsError">
    /// 缺席（<c>FS_NOT_FOUND</c>，**同时发一条 absent 观测**）／不是常规文件／offset 越界（<c>FS_NOT_FOUND</c>）。
    /// </exception>
    public static async Task<FsReadToolResult> ExecuteAsync(
        Context ctx,
        ReadToolCaps caps,
        ToolExecution exec,
        string filePath,
        int? offset = null,
        int? limit = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(caps);
        ArgumentNullException.ThrowIfNull(exec);

        var (path, first, count) = FsReadToolArgs.Parse(filePath, offset, limit, caps.Limit);

        var fileSystem = ctx.Get<FileSystem>(FileSystem.ServiceName)
            ?? throw new InvalidOperationException("the fs service is not mounted");

        // 一次 stat：缺席观测 ＋ 类型检查 ＋ 尺寸分流 ＋ 记观测用的版本（上游同一条）。
        var (target, info) = await FsSessionTarget
            .ResolveRegularReadTargetAsync(ctx, exec, path)
            .ConfigureAwait(false);

        // ⚠️ 尺寸未知按"大"处理：反过来（未知按小）等于把无界缓冲留给远端后端。
        var chunks = info.Size is null || info.Size >= caps.StreamMinSize
            ? await fileSystem.StreamTextAsync(target, exec.Signal).ConfigureAwait(false)
            : Single(await fileSystem.ReadTextAsync(target, exec.Signal).ConfigureAwait(false));

        var window = await FsReadRender.BuildWindowAsync(
            chunks,
            new ReadWindow(first, count, caps.MaxLineLength, caps.MaxBytes),
            target.DisplayPath).ConfigureAwait(false);

        // 读已经成功；监听器按契约是同步、只记副作用的记录器。
        ctx.Emit(FsEvents.Observed, target, new FsObservation.Present(info.Version), exec);

        return new FsReadToolResult(fileSystem.ProcessPath(target), first, window.Lines, window.TotalLines);
    }

    /// <summary>把一份整文本包成单元素块序列。</summary>
    /// <param name="text">整份文本。</param>
    /// <returns>单块序列。</returns>
    private static async IAsyncEnumerable<string> Single(string text)
    {
        yield return text;
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
