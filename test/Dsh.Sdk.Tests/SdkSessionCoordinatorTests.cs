namespace Dsh.Sdk.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;

/// <summary>
/// 上游 <c>packages/sdk/server/tests/server.spec.ts:1204</c>
/// 「coalesces concurrent session creation and retries a failed creation」的落点。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 判据单位＝观察点。</b>本片只判会话表自己的两件事：同 id 并发共享一次创建、
/// 失败清表后下次重试。handler 的 <c>prompt</c> 准入两道检查由
/// <c>SdkPromptLiveAgentTests</c> 判，<c>shutdown</c> 的失败聚合由
/// <c>SdkShutdownTeardownTests</c> 判，这里不重报。
/// </para>
/// <para>
/// <b>⚠️ 形状差：</b>上游 <c>getOrCreateSession</c> 是 server 的私有方法，判据靠 cast
/// 直接调；本仓把它放在 <see cref="SdkSessionCoordinator"/> 上，创建动作经
/// <see cref="ISdkSessionCreator"/> 注入，因此「只调一次」能被直接数出来。
/// </para>
/// </remarks>
public sealed class SdkSessionCoordinatorTests
{
    private static readonly SdkInitializeRoute Route = new(".", "mock", "mock", null, null);

    private sealed class RecordingCreator(Func<int, Task<AgentHandle>> next) : ISdkSessionCreator
    {
        public List<string> Calls { get; } = [];

        public Task<AgentHandle> CreateAsync(string sessionId, SdkInitializeRoute route)
        {
            Calls.Add(sessionId);
            return next(Calls.Count - 1);
        }
    }

    private static AgentHandle Handle(string id) =>
        new(new SilentAgent(id), static () => Task.CompletedTask);

    [Fact]
    public void AttachingTheSameContextTwiceReturnsTheSameTable()
    {
        var ctx = new Context();
        var first = SdkSessionCoordinator.Attach(ctx);
        var second = SdkSessionCoordinator.Attach(ctx);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task ConcurrentCreationsForTheSameIdShareOneTaskAndOneRecord()
    {
        var table = SdkSessionCoordinator.Attach(new Context());
        var gate = new TaskCompletionSource<AgentHandle>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var creator = new RecordingCreator(_ => gate.Task);

        // 两次调用都在第一次创建落定之前发出 ⇒ 第二次必须搭同一班车。
        var first = table.GetOrCreateAsync("shared", Route, creator);
        var second = table.GetOrCreateAsync("shared", Route, creator);
        Assert.Equal(["shared"], creator.Calls);
        Assert.Equal(1, table.PendingCount);

        var handle = Handle("shared");
        gate.SetResult(handle);
        var records = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(records[0], records[1]);
        Assert.Same(handle, records[0].Handle);
        Assert.True(table.Has("shared"));
        Assert.Same(records[0], table.Find("shared"));
        Assert.Equal(0, table.PendingCount);
    }

    [Fact]
    public async Task AFailedCreationIsClearedFromThePendingTableAndRetried()
    {
        var table = SdkSessionCoordinator.Attach(new Context());
        var retry = Handle("retry");
        var creator = new RecordingCreator(call => call == 0
            ? Task.FromException<AgentHandle>(new InvalidOperationException("creation failed"))
            : Task.FromResult(retry));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => table.GetOrCreateAsync("retry", Route, creator));
        Assert.Equal("creation failed", failure.Message);
        Assert.Equal(0, table.PendingCount);
        Assert.False(table.Has("retry"));

        // 同一个 id 再调一次必须真的重试，而不是拿到上次那条 faulted 任务。
        var record = await table.GetOrCreateAsync("retry", Route, creator)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(retry, record.Handle);
        Assert.Equal(["retry", "retry"], creator.Calls);
        Assert.True(table.Has("retry"));
    }

    [Fact]
    public async Task DistinctIdsDoNotShareCreationTasks()
    {
        var table = SdkSessionCoordinator.Attach(new Context());
        var creator = new RecordingCreator(call => Task.FromResult(Handle("id-" + call)));

        await Task.WhenAll(
            table.GetOrCreateAsync("a", Route, creator),
            table.GetOrCreateAsync("b", Route, creator)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["a", "b"], creator.Calls);
        Assert.True(table.Has("a"));
        Assert.True(table.Has("b"));
        Assert.Equal(0, table.PendingCount);
    }

    [Fact]
    public async Task WaitingForCreationsSettlesAllOfThemAndTakingRecordsEmptiesTheTable()
    {
        var table = SdkSessionCoordinator.Attach(new Context());
        var gate = new TaskCompletionSource<AgentHandle>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var failing = new TaskCompletionSource<AgentHandle>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var creator = new RecordingCreator(call => call == 0 ? gate.Task : failing.Task);

        var pending = table.GetOrCreateAsync("one", Route, creator);
        var rejected = table.GetOrCreateAsync("two", Route, creator);
        var wait = table.WaitForCreationsAsync();

        // 一条成功一条失败都得等（allSettled）；失败不许打断另一条的落定。
        Assert.False(wait.IsCompleted);
        gate.SetResult(Handle("one"));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(wait.IsCompleted);
        failing.SetException(new InvalidOperationException("creation failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rejected);
        await wait.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, table.PendingCount);
        var records = table.TakeRecords();
        Assert.Single(records);
        Assert.Equal("one", records[0].Handle.Agent.Id.Value);
        Assert.False(table.Has("one"));
        Assert.Empty(table.TakeRecords());
    }
}
