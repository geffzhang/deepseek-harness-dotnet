namespace Dsh.Tools.Fs;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;

/// <summary>
/// `write` 工具的执行路径（上游 <c>tool-fs/src/write.ts</c> 的 <c>execute</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是这套基础设施第一次以"工具调用"的形状跑通整条链：</b>
/// 解析目标 → <c>fs/write-intent</c> 单槽决策 → 原子写 → 记观测 → 出回执。
/// §662 的观测策略从此不再是"手工派发事件的判据"，而是这条路径上的一个真实环节。
/// </para>
/// <para>
/// <b>注意这里**没有 stat**。</b> 上游注释：*"calls <c>ctx.fs.writeText</c> without a stat"*——
/// 守卫来自策略层（它按 <c>(owner, targetKey)</c> 的先验观测决定是创建还是带版本替换），
/// 工具层再 stat 一次只会多一个竞态窗口：两次 stat 之间文件可能已经变了，
/// 而工具层手上那个结果没有任何人会再用它做判断。
/// </para>
/// </remarks>
public static class FsWriteTool
{
    /// <summary>工具名。</summary>
    public const string Name = "write";

    /// <summary>执行一次 <c>write</c>。</summary>
    /// <param name="ctx">上下文（<c>fs</c>、事件与策略都在这里）。</param>
    /// <param name="sandbox">插件装载时造好的那份沙箱升级面。</param>
    /// <param name="exec">当前工具执行。</param>
    /// <param name="filePath">模型给的路径。</param>
    /// <param name="content">完整的新内容。</param>
    /// <param name="sandboxPermissions">模型请求的升级目标（可空）。</param>
    /// <param name="justification">升级理由（与上面成对）。</param>
    /// <returns>规范路径、操作种类与两侧的文本基准。</returns>
    /// <exception cref="FsError">被沙箱拒绝（换成模型可见标记）或受保护变更失败（换成稳定诊断）。</exception>
    public static async Task<FsWriteToolResult> ExecuteAsync(
        Context ctx,
        FsSandboxController sandbox,
        ToolExecution exec,
        string filePath,
        string content,
        string? sandboxPermissions = null,
        string? justification = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(exec);

        var (path, body) = FsWriteToolArgs.Parse(filePath, content);

        var fileSystem = ctx.Get<FileSystem>(FileSystem.ServiceName)
            ?? throw new InvalidOperationException("the fs service is not mounted");

        // ① 策略先解析：升级请求要在**任何执行之前**走完审批（上游同序）。
        var policy = await sandbox.ResolvePolicyAsync(Name, sandboxPermissions, justification, exec)
            .ConfigureAwait(false);

        var target = await fileSystem
            .ResolveAsync(path, FsSessionTarget.SessionResolveOptions(ctx, exec))
            .ConfigureAwait(false);

        // ② 单槽决策：策略插件给 createIfAbsent／replaceIfVersion；没有插件则"无条件"。
        var intent = SettleIntent(ctx.Waterfall(
            FsEvents.WriteIntent,
            [target, exec],
            static () => Task.FromResult<object?>(null)));

        FsWriteOutcome outcome;
        try
        {
            outcome = await fileSystem
                .WriteTextAsync(target, body, intent, exec.Signal, policy)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // ③ 拒绝先换成与 bash 逐字相同的标记，再交给受保护变更的稳定诊断。
            var mapped = sandbox.MapError(error, policy);
            throw FsDiagnostics.RemediateFsError(mapped, target.DisplayPath) as Exception ?? mapped;
        }

        // ④ 记观测（写后版本）并取规范路径。
        var canonical = FsMutationResult.ObserveAndPath(ctx, target, outcome.Version, exec);
        return new FsWriteToolResult(canonical, outcome.Operation, outcome.Before, outcome.After);
    }

    /// <summary>结算瀑布返回值（值或任务两种形状都吃）。</summary>
    /// <param name="value">瀑布的返回值。</param>
    /// <returns>写意图；"没有决定"为 <see langword="null"/>。</returns>
    private static FsWriteIntent? SettleIntent(object? value) => value switch
    {
        FsWriteIntent intent => intent,
        Task<object?> task => (FsWriteIntent?)task.GetAwaiter().GetResult(),
        null => null,
        _ => throw new InvalidOperationException(
            $"unexpected fs/write-intent payload {value.GetType().Name}"),
    };
}

/// <summary>一次 `write` 的模型可见结果（上游输出 schema 的四格）。</summary>
/// <param name="Path">规范绝对路径。</param>
/// <param name="Operation">创建还是替换。</param>
/// <param name="Before">写入之前的内容；创建或拿不到基线时为 <see langword="null"/>。</param>
/// <param name="After">写入之后的内容（已按 LF 归一）。</param>
public sealed record FsWriteToolResult(
    string Path,
    FsWriteOperation Operation,
    string? Before,
    string After);
