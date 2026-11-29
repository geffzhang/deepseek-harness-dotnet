namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Tools;
using Dsh.WorkingDirectory;

/// <summary>
/// 把真 working-directory 服务接到工具层的 <see cref="IWorkingDirectorySeam"/>（`C315`）。
/// </summary>
/// <remarks>
/// <b>它是适配层，不另造第二份目录状态。</b> 解析、存在性校验、恢复、耐久提交与
/// 逐会话串行都在 <see cref="WorkingDirectoryService"/> 里；这里只做两件上层才知道的事：
/// 把作用域键还原成代理／会话，并把通知投进代理的 inbox。
/// <para>
/// <b>为什么是第二个服务名。</b> `workingDirectory` 这个名字已经被
/// <see cref="WorkingDirectoryService"/> 占用（SDK reader 按它取强类型服务），
/// 而接缝是另一个接口；用 `workingDirectory.seam` 分开，不把同名服务做成两个类型。
/// 工具层两处消费点先读新名字，缺席退回旧名字——旧部署形状不变。
/// </para>
/// </remarks>
public sealed class AgentWorkingDirectorySeam(IWorkingDirectoryAgentSubject subject)
    : IWorkingDirectorySeam, IWorkingDirectoryNoticeSeam
{
    /// <summary>接缝的服务名（与强类型服务分开）。</summary>
    public const string ServiceName = "workingDirectory.seam";

    /// <inheritdoc />
    public Task<string> EnsureAsync(object agent, AbortSignal signal)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(signal);

        signal.ThrowIfAborted();
        var path = subject.Ensure(agent, signal, text => Notify(agent, text));
        return Task.FromResult(path);
    }

    /// <inheritdoc />
    public void Notify(object agent, string text)
    {
        if (agent is not IAgent typed)
        {
            throw new InvalidOperationException("workingDirectory.ensure requires an agent");
        }

        // 上游 commit 用 createUserMessage + agent.inject；本仓的等价投法是 Followup。
        // 来源必须是 working-directory，不能退化成普通 user 消息——否则重放后
        // 「这是目录切换通知」这个判别就丢了。
        typed.Followup(WorkingDirectoryMessageSource.Notice(text));
    }
}

/// <summary>把工具层的作用域键还原成会话，并委托给真目录服务。</summary>
public interface IWorkingDirectoryAgentSubject
{
    /// <summary>确认目录存在；真发生恢复时把通知正文交给 <paramref name="notify"/>。</summary>
    string Ensure(object agent, AbortSignal signal, Action<string> notify);
}

/// <summary>用真目录服务与真文件系统实现代理 → 会话的解析。</summary>
public sealed class WorkingDirectoryAgentSubject(
    WorkingDirectoryService directories,
    IFileSystem fileSystem,
    IAgentSessionSeam? sessions = null) : IWorkingDirectoryAgentSubject
{
    /// <inheritdoc />
    public string Ensure(object agent, AbortSignal signal, Action<string> notify)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(notify);

        if (agent is not IAgent typed)
        {
            throw new InvalidOperationException("workingDirectory.ensure requires an agent");
        }

        var session = sessions?.SessionOf(agent) ?? typed.Session;
        return directories.Ensure(session, fileSystem, signal, notify);
    }
}
