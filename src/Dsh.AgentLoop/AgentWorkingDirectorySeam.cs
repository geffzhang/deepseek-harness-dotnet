namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Tools;
using Dsh.WorkingDirectory;

/// <summary>
/// 把本仓已有的 <see cref="WorkingDirectoryService"/> 接到工具层的
/// <see cref="IWorkingDirectorySeam"/>（`C315` 的 `ensure` 一格）。
/// </summary>
/// <remarks>
/// <b>它是适配层，不另造第二份目录状态。</b> 目录的归属仍由会话投影决定，
/// 这里只把"代理 → 会话"这一格补上，并把目录真的建出来——上游 `ensure` 返回前
/// 就保证路径存在，调用方拿到后可以直接在里面跑程序。
/// <para>
/// <b>为什么是第二个服务名。</b> `workingDirectory` 这个名字已经被
/// <see cref="WorkingDirectoryService"/> 占用（SDK 的 reader 按它取强类型服务），
/// 而接缝是另一个接口；用 `workingDirectory.seam` 分开，不把同名服务做成两个类型。
/// 工具层两处消费点先读新名字，缺席时退回旧名字——旧部署形状不变。
/// </para>
/// </remarks>
public sealed class AgentWorkingDirectorySeam(IWorkingDirectoryAgentSubject subject) : IWorkingDirectorySeam
{
    /// <summary>接缝的服务名（与强类型服务分开）。</summary>
    public const string ServiceName = "workingDirectory.seam";

    /// <inheritdoc />
    public Task<string> EnsureAsync(object agent, AbortSignal signal)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(signal);

        signal.ThrowIfAborted();
        var path = subject.DirectoryOf(agent);
        Directory.CreateDirectory(path);
        return Task.FromResult(path);
    }
}

/// <summary>代理的"会话 → 目录"读取面（由宿主用真 <see cref="WorkingDirectoryService"/> 实现）。</summary>
/// <remarks>收窄成这一格，是为了让接缝只依赖目录读取，不需要知道代理的完整生命周期。</remarks>
public interface IWorkingDirectoryAgentSubject
{
    /// <summary>按代理取它当前的有效目录（绝对路径）。</summary>
    string DirectoryOf(object agent);
}

/// <summary>用真目录服务把代理解析成目录。</summary>
public sealed class WorkingDirectoryAgentSubject(WorkingDirectoryService directories) : IWorkingDirectoryAgentSubject
{
    /// <inheritdoc />
    public string DirectoryOf(object agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return agent is not IAgent typed
            ? throw new InvalidOperationException("workingDirectory.ensure requires an agent")
            : directories.Get(typed.Session);
    }
}
