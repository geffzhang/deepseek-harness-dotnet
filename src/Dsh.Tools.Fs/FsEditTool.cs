namespace Dsh.Tools.Fs;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;

/// <summary>
/// `edit` 工具的参数校验、回执与执行路径（上游 <c>tool-fs/src/edit.ts</c> 169 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>与 <see cref="FsWriteTool"/> 同构，只差三格：</b>参数里多了 <c>old_string</c>／<c>new_string</c>／
/// <c>replace_all</c>，守卫用 <c>fs/edit-intent</c>（版本而非写意图），结果是编辑结果。
/// </para>
/// <para>
/// <b>三条 schema 表达不了的约束都在 <see cref="Parse"/></b>：路径非空、<c>old_string</c> 非空、
/// 且 <c>old_string ≠ new_string</c>——最后一格是"这次编辑必然什么都不改"的拒绝：
/// 放过去会让模型以为改成功了，而文件一个字节都没动。
/// </para>
/// </remarks>
public static class FsEditTool
{
    /// <summary>工具名。</summary>
    public const string Name = "edit";

    /// <summary>校验并归一一次 <c>edit</c> 的参数（上游 <c>parseEditArgs</c>）。</summary>
    /// <param name="filePath">模型给的路径（**不修剪**）。</param>
    /// <param name="oldString">要替换的字面量。</param>
    /// <param name="newString">替换文本（空串表示删除）。</param>
    /// <param name="replaceAll">是否替换全部匹配。</param>
    /// <returns>归一后的参数。</returns>
    /// <exception cref="ArgumentException">路径全空白、<paramref name="oldString"/> 为空、或两者相等。</exception>
    public static (string FilePath, string OldString, string NewString, bool ReplaceAll) Parse(
        string filePath,
        string oldString,
        string newString,
        bool replaceAll = false)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(oldString);
        ArgumentNullException.ThrowIfNull(newString);

        if (filePath.Trim().Length == 0)
        {
            throw new ArgumentException("file_path must be a non-empty string", nameof(filePath));
        }

        if (oldString.Length == 0)
        {
            throw new ArgumentException("old_string must be a non-empty string", nameof(oldString));
        }

        // ⚠️ 相等对是**必然的空操作**：放过去模型会以为改成功了，而文件一个字节都没动。
        return string.Equals(oldString, newString, StringComparison.Ordinal)
            ? throw new ArgumentException("old_string and new_string must differ", nameof(newString))
            : (filePath, oldString, newString, replaceAll);
    }

    /// <summary>把一次成功编辑渲染成模型可见的一句话（上游 <c>formatEditOutput</c>）。</summary>
    /// <param name="displayPath">后端解析出来的展示路径。</param>
    /// <param name="replaceAll">是不是"全部替换"。</param>
    /// <returns>回执句子。</returns>
    public static string FormatOutput(string displayPath, bool replaceAll)
    {
        ArgumentNullException.ThrowIfNull(displayPath);

        return replaceAll
            ? $"The file {displayPath} has been updated. All occurrences were successfully replaced."
            : $"The file {displayPath} has been updated successfully.";
    }

    /// <summary>执行一次 <c>edit</c>（上游 <c>execute</c>）。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="sandbox">插件装载时造好的沙箱升级面。</param>
    /// <param name="exec">当前工具执行。</param>
    /// <param name="filePath">模型给的路径。</param>
    /// <param name="oldString">要替换的字面量。</param>
    /// <param name="newString">替换文本。</param>
    /// <param name="replaceAll">是否替换全部。</param>
    /// <param name="sandboxPermissions">升级目标（可空）。</param>
    /// <param name="justification">升级理由（成对）。</param>
    /// <returns>规范路径与两侧的 LF 基准。</returns>
    /// <exception cref="FsError">被拒（沙箱标记或受保护变更的稳定诊断）／字面量不匹配或匹配多处（后端原码）。</exception>
    public static async Task<FsEditToolResult> ExecuteAsync(
        Context ctx,
        FsSandboxController sandbox,
        ToolExecution exec,
        string filePath,
        string oldString,
        string newString,
        bool replaceAll = false,
        string? sandboxPermissions = null,
        string? justification = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(exec);

        var (path, oldText, newText, all) = Parse(filePath, oldString, newString, replaceAll);

        var fileSystem = ctx.Get<FileSystem>(FileSystem.ServiceName)
            ?? throw new InvalidOperationException("the fs service is not mounted");

        var policy = await sandbox.ResolvePolicyAsync(Name, sandboxPermissions, justification, exec)
            .ConfigureAwait(false);

        var target = await fileSystem
            .ResolveAsync(path, FsSessionTarget.SessionResolveOptions(ctx, exec))
            .ConfigureAwait(false);

        // 单槽决策：策略插件给版本守卫；没有插件则"无条件编辑"。
        var guard = SettleGuard(ctx.Waterfall(
            FsEvents.EditIntent,
            [target, exec],
            static () => Task.FromResult<object?>(null)));

        FsEditOutcome outcome;
        try
        {
            outcome = await fileSystem
                .EditTextAsync(target, new FsEditRequest(oldText, newText, all), guard, exec.Signal, policy)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var mapped = sandbox.MapError(error, policy);
            throw FsDiagnostics.RemediateFsError(mapped, target.DisplayPath) as Exception ?? mapped;
        }

        var canonical = FsMutationResult.ObserveAndPath(ctx, target, outcome.Version, exec);
        return new FsEditToolResult(canonical, outcome.Before, outcome.After);
    }

    /// <summary>结算瀑布返回值（值或任务两种形状都吃）。</summary>
    /// <param name="value">瀑布的返回值。</param>
    /// <returns>版本守卫；"没有决定"为 <see langword="null"/>。</returns>
    private static FsVersionGuard? SettleGuard(object? value) => value switch
    {
        FsVersionGuard guard => guard,
        Task<object?> task => (FsVersionGuard?)task.GetAwaiter().GetResult(),
        null => null,
        _ => throw new InvalidOperationException(
            $"unexpected fs/edit-intent payload {value.GetType().Name}"),
    };
}

/// <summary>一次 `edit` 的模型可见结果。</summary>
/// <param name="Path">规范绝对路径。</param>
/// <param name="Before">编辑之前的 LF 文本（应用补丁的基准）。</param>
/// <param name="After">编辑之后的 LF 文本。</param>
public sealed record FsEditToolResult(string Path, string Before, string After);
