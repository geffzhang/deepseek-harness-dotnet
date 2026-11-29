namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Infra;

/// <summary>
/// `C315`：工具层接缝把作用域键、信号与通知交给真目录服务的那一段。
/// </summary>
/// <remarks>
/// <b>建目录、恢复与耐久提交本身由 `Dsh.WorkingDirectory.Tests` 判。</b> 这里只判适配层：
/// 传错 agent／错信号、或把非代理当会话键，真服务那一侧的判据是看不出来的。
///</remarks>
public sealed class AgentWorkingDirectorySeamTests
{
    [Fact]
    public async Task T2426EnsureDelegatesTheAgentAndSignalAndReturnsTheDirectory()
    {
        var agent = new TestAgent("s");
        var signal = new AbortController().Signal;
        var subject = new RecordingSubject("/work/project");

        var path = await new AgentWorkingDirectorySeam(subject).EnsureAsync(agent, signal);

        Assert.Equal("/work/project", path);
        Assert.Same(agent, subject.Agent);
        Assert.Same(signal, subject.Signal);
    }

    [Fact]
    public void T2428RejectsANonAgentBeforeTouchingTheDirectoryService()
    {
        var subject = new WorkingDirectoryAgentSubject(null!, null!);

        Assert.Throws<InvalidOperationException>(
            () => subject.Ensure(new object(), new AbortController().Signal, _ => { }));
    }

    private sealed class RecordingSubject(string path) : IWorkingDirectoryAgentSubject
    {
        public object? Agent { get; private set; }

        public AbortSignal? Signal { get; private set; }

        public string Ensure(object agent, AbortSignal signal, Action<string> notify)
        {
            Agent = agent;
            Signal = signal;
            notify("The working directory changed from \"a\" to \"b\".");
            return path;
        }
    }
}
