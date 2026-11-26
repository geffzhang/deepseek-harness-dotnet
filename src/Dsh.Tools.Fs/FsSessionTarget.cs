namespace Dsh.Tools.Fs;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.WorkingDirectory;

/// <summary>
/// 面向模型的文件工具的两个底座：按会话当前目录解析路径，以及"读必须有常规文件"这条前置
/// （上游 <c>tool-fs/src/session-cwd.ts</c> 25 行 ＋ <c>src/read-target.ts</c> 34 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这两件事必须在一起。</b> <c>read-target</c> 的第一步就是 resolve，而 resolve 的
/// <c>cwd</c> 来自会话的当前目录。把 cwd 交给每个工具各算一遍的后果是"<c>read</c> 用会话目录、
/// <c>edit</c> 用进程目录"——同一个相对路径在两个工具里指向不同文件，而这种错在单测里看不见。
/// </para>
/// <para>
/// <b>观测只在"确认缺席"时发。</b> 上游在 <c>stat</c> 返回 undefined 之后 <c>emit('fs/observed', absent)</c>
/// 再抛 <c>FS_NOT_FOUND</c>：这条记录让后续的写入拿到 <c>createIfAbsent</c>（"我知道它不在"），
/// 而不是落进"从没见过"那一支。反过来，<c>not a regular file</c> **不发**观测——
/// 目录被看见不等于"这个路径上有个可写的目标"。
/// </para>
/// </remarks>
public static class FsSessionTarget
{
    /// <summary>按这次调用的会话当前目录解析一个模型给的路径（上游 <c>sessionResolveOptions</c>）。</summary>
    /// <param name="ctx">上下文（工作目录服务与 agent→session 桥都在这里）。</param>
    /// <param name="exec">当前工具执行：有没有主体决定要不要读会话目录。</param>
    /// <returns>这次 resolve 用的 <c>cwd</c> 与取消信号。</returns>
    /// <exception cref="InvalidOperationException">
    /// 有主体，但 <c>workingDirectory</c> 或 <c>agentSession</c> 服务不在场。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>没有主体就不给 cwd。</b> 上游：*"Non-agent calls leave directory defaults to the
    /// filesystem provider."* 给一个进程当前目录会**覆盖**后端自己的配置默认值，
    /// 而那正是无代理调用唯一的基准来源。
    /// </para>
    /// <para>
    /// <b>缺席时响亮失败，不退回"没有 cwd"。</b> 与 <see cref="IAgentSessionSeam"/> 同一族：
    /// 一次有主体的调用读不到会话目录，说明部署少装了一件东西，而不是"这次不必知道"。
    /// </para>
    /// </remarks>
    public static FsResolveOptions SessionResolveOptions(Context ctx, ToolExecution exec)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(exec);

        if (exec.Agent is not { } agent)
        {
            return new FsResolveOptions(null, exec.Signal);
        }

        var seam = ctx.Get<IAgentSessionSeam>(ToolRuntime.AgentSessionServiceName)
            ?? throw new InvalidOperationException(
                "the agentSession service is not mounted; a filesystem call with an agent cannot resolve its session directory");

        var directories = ctx.Get<WorkingDirectoryService>(WorkingDirectoryService.ServiceName)
            ?? throw new InvalidOperationException(
                "the workingDirectory service is not mounted; a filesystem call with an agent cannot resolve its session directory");

        return new FsResolveOptions(directories.Get(seam.SessionOf(agent)), exec.Signal);
    }

    /// <summary>解析一个模型给的路径，并在缺席时记一次"确认缺席"（上游 <c>resolveRegularReadTarget</c>）。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="exec">当前工具执行（观测事件的 actor）。</param>
    /// <param name="requestedPath">模型给的原始路径。</param>
    /// <returns>已解析目标与它的那一次 stat 结果。</returns>
    /// <exception cref="FsError">
    /// 缺席（<c>FS_NOT_FOUND</c>，**同时发一条 absent 观测**）或不是常规文件（<c>FS_NOT_REGULAR_FILE</c>）。
    /// </exception>
    public static async Task<(FsTarget Target, FsInfo Info)> ResolveRegularReadTargetAsync(
        Context ctx,
        ToolExecution exec,
        string requestedPath)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(exec);
        ArgumentNullException.ThrowIfNull(requestedPath);

        var fileSystem = ctx.Get<FileSystem>(FileSystem.ServiceName)
            ?? throw new InvalidOperationException("the fs service is not mounted");

        var target = await fileSystem
            .ResolveAsync(requestedPath, SessionResolveOptions(ctx, exec))
            .ConfigureAwait(false);

        var info = await fileSystem.StatAsync(target, exec.Signal).ConfigureAwait(false);
        if (info is null)
        {
            // ⚠️ 先记账再抛：这条记录让后续的写入拿到 createIfAbsent（"我知道它不在"），
            //    而不是落进"从没见过"那一支（那会让写入变成盲创建并被策略拒）。
            ctx.Emit(FsEvents.Observed, target, FsObservation.Absent.Instance, exec);
            throw new FsError($"cannot read \"{target.DisplayPath}\": not found", FsErrorCodes.NotFound);
        }

        return info.Type != FsEntryType.File
            ? throw new FsError(
                $"cannot read \"{target.DisplayPath}\": not a regular file",
                FsErrorCodes.NotRegularFile)
            : (target, info);
    }
}
