namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;
using System.Collections.Concurrent;

/// <summary>
/// subagents 表的最小边界：空后代集、在世后代收敛，以及 parked inbox 不阻塞完成。
/// </summary>
public sealed class SubagentWaiterTests
{
    [Fact]
    public async Task T2550AnEmptyRegistryReportsNoJoinedChildren()
    {
        var ctx = new Context();
        _ = new AgentRegistry(ctx);
        var waiter = new SubagentWaiter(ctx);

        Assert.False(await waiter.WaitForChildrenAsync(new FakeAgent("p", ctx)));

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2552AParkedOnlyChildDoesNotCountAsJoinedWork()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        factory.SeedCreatedAgents = false;
        await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        var child = factory.BySession["c"];
        child.Inbox.Append(InboxTarget.NextTurn, ParkedMessage("parked"));
        var waiter = new SubagentWaiter(ctx);

        Assert.False(await waiter.WaitForChildrenAsync(parent.Agent));
        Assert.Same(child, registry.Get(new SessionId("c")));
        Assert.Equal(AgentStatus.Idle, child.Status);
        Assert.Single(child.Inbox.NextTurn);

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2564AnIdleChildWithNoInputKeepsTheWaitOpenUntilDetached()
    {
        var (ctx, registry, factory) = CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        var child = await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        var waiter = new SubagentWaiter(ctx);

        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        var remainedPending = !waiting.IsCompleted;
        await child.Dispose();
        var joined = await waiting.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(remainedPending);
        Assert.True(joined);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2565DirectInjectionPokesAnIdleChildWait()
    {
        var (ctx, registry, factory) = CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        var child = await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        var waiter = new SubagentWaiter(ctx);

        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        var remainedPending = !waiting.IsCompleted;
        child.Agent.Inject(ParkedMessage("injected"));
        var joined = await waiting.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(remainedPending);
        Assert.True(joined);
        Assert.Single(child.Agent.Inbox.NextStep);
        Assert.Same(child.Agent, registry.Get(new SessionId("c")));
        await child.Dispose();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2553AChildThatNeverGoesIdleKeepsTheWaitOpen()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        factory.BySession["c"].Status = AgentStatus.Running;
        factory.BySession["c"].IdleGate = new TaskCompletionSource().Task;
        var waiter = new SubagentWaiter(ctx);

        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        Assert.False(waiting.IsCompleted);

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2566AnIdleFailureFromAnActiveChildPropagatesUnwrapped()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        var child = factory.BySession["c"];
        var failure = new InvalidOperationException("idle wait failed");
        child.Status = AgentStatus.Running;
        child.IdleGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        child.IdleFailure = failure;
        var waiter = new SubagentWaiter(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => waiter.WaitForChildrenAsync(parent.Agent).WaitAsync(TimeSpan.FromSeconds(2)));

        Assert.Same(failure, error);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2554WaitJoinsAChildBeforeItIsPublished()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        factory.PauseBeforeEnter = true;
        var creating = registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        await factory.FactoryEntered.Task;
        var waiter = new SubagentWaiter(ctx);
        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        var remainedPending = !waiting.IsCompleted;

        factory.ReleaseFactory.TrySetResult();
        var child = await creating;
        var joined = await waiting;
        await child.Dispose();
        await ctx.Fiber.DisposeAsync();

        Assert.True(remainedPending);
        Assert.True(joined);
    }

    [Fact]
    public async Task T2555WaitFindsALiveGrandchildAfterItsParentDetaches()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        var child = await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        var grandchild = await registry.CreateAsync(ctx, NewOptions("g", child.Agent));
        await child.Dispose();
        var liveGrandchild = factory.BySession["g"];
        liveGrandchild.Status = AgentStatus.Running;
        var idleGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        liveGrandchild.IdleGate = idleGate.Task;
        var waiter = new SubagentWaiter(ctx);

        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        var observedGrandchild = await Task.WhenAny(waiting, liveGrandchild.WhenIdleStarted.Task)
            == liveGrandchild.WhenIdleStarted.Task;
        var remainedPending = !waiting.IsCompleted;
        liveGrandchild.Status = AgentStatus.Idle;
        idleGate.TrySetResult();
        var joined = await waiting;

        Assert.True(observedGrandchild);
        Assert.True(remainedPending);
        Assert.True(joined);
        Assert.Same(grandchild.Agent, registry.Get(new SessionId("g")));
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2567AnIdleOwnerOfParkedDescendantsDoesNotBlockWait()
    {
        var (ctx, registry, factory) = CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        var child = await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        var grandchild = await registry.CreateAsync(ctx, NewOptions("g", child.Agent));
        factory.BySession["g"].Inbox.Append(InboxTarget.NextTurn, ParkedMessage("parked-grandchild"));
        var waiter = new SubagentWaiter(ctx);

        var joined = await waiter.WaitForChildrenAsync(parent.Agent).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(joined);
        Assert.Same(child.Agent, registry.Get(new SessionId("c")));
        Assert.Same(grandchild.Agent, registry.Get(new SessionId("g")));
        await grandchild.Dispose();
        await child.Dispose();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2557WaitTracksAnUnpublishedGrandchildUntilPublishOrRollback()
    {
        await AssertGrandchildMaterializationSettlesAsync(failFactory: false);
        await AssertGrandchildMaterializationSettlesAsync(failFactory: true);
    }

    private static async Task AssertGrandchildMaterializationSettlesAsync(bool failFactory)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        var parkedChild = await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        factory.PauseBeforeEnter = true;
        var failure = failFactory ? new InvalidOperationException("grandchild creation failed") : null;
        factory.CreateFailure = failure;
        var creatingGrandchild = registry.CreateAsync(ctx, NewOptions("g", parkedChild.Agent));
        await factory.FactoryEntered.Task;
        var waiter = new SubagentWaiter(ctx);
        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        var remainedPending = !waiting.IsCompleted;

        factory.ReleaseFactory.TrySetResult();
        AgentHandle? grandchild = null;
        if (failFactory)
        {
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => creatingGrandchild));
        }
        else
        {
            grandchild = await creatingGrandchild;
        }

        var joined = await waiting;

        Assert.True(remainedPending);
        Assert.True(joined);
        Assert.False(await waiter.WaitForChildrenAsync(parent.Agent));
        if (grandchild is not null)
        {
            await grandchild.Dispose();
        }

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2558CreateFailureSettlesItsMaterialization()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        var failure = new InvalidOperationException("create failed");
        factory.PauseBeforeEnter = true;
        factory.CreateFailure = failure;
        var creating = registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        await factory.FactoryEntered.Task;
        var waiter = new SubagentWaiter(ctx);
        var waiting = waiter.WaitForChildrenAsync(parent.Agent);

        factory.ReleaseFactory.TrySetResult();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => creating));
        Assert.True(await waiting);
        Assert.False(await waiter.WaitForChildrenAsync(parent.Agent));
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2559CancellationSettlesItsMaterialization()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        var cancellation = new OperationCanceledException("create cancelled");
        factory.PauseBeforeEnter = true;
        factory.CreateFailure = cancellation;
        var creating = registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        await factory.FactoryEntered.Task;
        var waiter = new SubagentWaiter(ctx);
        var waiting = waiter.WaitForChildrenAsync(parent.Agent);

        factory.ReleaseFactory.TrySetResult();
        Assert.Same(cancellation, await Assert.ThrowsAsync<OperationCanceledException>(() => creating));
        Assert.True(await waiting);
        Assert.False(await waiter.WaitForChildrenAsync(parent.Agent));
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2560WaitJoinsAResumedChildBeforeItIsPublished()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        factory.PauseResumeBeforeEnter = true;
        var resuming = registry.ResumeAsync(ctx, new ResumeAgentOptions
        {
            ResumeSessionId = new SessionId("r"),
            ParentAgent = parent.Agent,
        });
        await factory.ResumeFactoryEntered.Task;
        var waiter = new SubagentWaiter(ctx);
        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        var remainedPending = !waiting.IsCompleted;

        factory.ReleaseResumeFactory.TrySetResult();
        var resumed = await resuming;
        var joined = await waiting;
        await resumed.Dispose();
        await ctx.Fiber.DisposeAsync();

        Assert.True(remainedPending);
        Assert.True(joined);
    }

    [Fact]
    public async Task T2556WaitRechecksARevivedSiblingAfterAnotherChildBecomesIdle()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        await registry.CreateAsync(ctx, NewOptions("c1", parent.Agent));
        await registry.CreateAsync(ctx, NewOptions("c2", parent.Agent));
        var first = factory.BySession["c1"];
        var second = factory.BySession["c2"];
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Status = AgentStatus.Running;
        first.IdleGate = firstGate.Task;
        second.Inbox.Append(InboxTarget.NextTurn, ParkedMessage("second-parked"));
        var waiter = new SubagentWaiter(ctx);

        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        await first.WhenIdleStarted.Task;
        second.Status = AgentStatus.Running;
        second.IdleGate = secondGate.Task;
        first.Status = AgentStatus.Idle;
        firstGate.TrySetResult();
        var progress = await Task.WhenAny(waiting, second.WhenIdleStarted.Task);
        var rechecked = progress == second.WhenIdleStarted.Task;
        var remainedPending = !waiting.IsCompleted;

        second.Status = AgentStatus.Idle;
        secondGate.TrySetResult();
        var joined = await waiting;
        await ctx.Fiber.DisposeAsync();

        Assert.True(rechecked);
        Assert.True(remainedPending);
        Assert.True(joined);
    }

    [Fact]
    public async Task T2561FiberTeardownCancelsAnActiveWait()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        factory.BySession["c"].Status = AgentStatus.Running;
        factory.BySession["c"].IdleGate = new TaskCompletionSource().Task;
        var waiter = new SubagentWaiter(ctx);

        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        await factory.BySession["c"].WhenIdleStarted.Task;
        await ctx.Fiber.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waiting.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task T2563FiberTeardownWaitsForMaterializationRelease()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        factory.PauseBeforeEnter = true;
        var creating = registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        await factory.FactoryEntered.Task;
        var waiter = new SubagentWaiter(ctx);
        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        var teardown = ctx.Fiber.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        var teardownWaited = !teardown.IsCompleted;

        factory.ReleaseFactory.TrySetResult();
        var child = await creating;
        await teardown;
        await child.Dispose();

        Assert.True(teardownWaited);
    }

    [Fact]
    public async Task T2577WaitJoinsAnActivationThroughHandleCleanup()
    {
        var (ctx, registry, factory) = CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.PauseDispose = true;
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(
            ctx,
            parent.Agent,
            NewOptions("child"),
            ParkedMessage("initial"));
        var waiting = new SubagentWaiter(ctx).WaitForChildrenAsync(parent.Agent);

        try
        {
            factory.BySession["child"].CompleteWork();
            await factory.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Null(registry.Get(activation.ChildId));
            Assert.False(waiting.IsCompleted);

            factory.ReleaseDispose.TrySetResult();
            Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            factory.ReleaseDispose.TrySetResult();
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    internal static (Context Ctx, AgentRegistry Registry, FakeFactory Factory) CreateRegistry()
    {
        var ctx = new Context();
        var registry = new AgentRegistry(ctx);
        var factory = new FakeFactory(registry);
        _ = registry.SetFactory(factory);
        return (ctx, registry, factory);
    }

    internal static CreateAgentOptions NewOptions(string id, IAgent? parent = null) =>
        new() { SessionId = new SessionId(id), ParentAgent = parent, AgentOptions = new AgentOptions() };

    internal static UserMessage ParkedMessage(string id) =>
        new(new MessageId(id), [], UserMessageSource.Instance);

    internal sealed class FakeFactory(AgentRegistry registry) : AgentFactory
    {
        public Dictionary<string, FakeAgent> BySession { get; } = new(StringComparer.Ordinal);

        public CreateAgentOptions? LastCreateOptions { get; private set; }

        public TaskCompletionSource FactoryEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseFactory { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? CreateFailure { get; set; }

        public Exception? FollowupFailure { get; set; }

        public Exception? ErrorOnFollowup { get; set; }

        public bool PauseResumeBeforeEnter { get; set; }

        public ConcurrentQueue<ResumeAgentOptions> ResumeCalls { get; } = new();

        public Exception? ResumeFailure { get; set; }

        public Func<FakeAgent, ResumeAgentOptions, Task>? BeforeResumeEnter { get; set; }

        public TaskCompletionSource ResumeFactoryEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseResumeFactory { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool PauseBeforeEnter { get; set; }

        public bool SeedCreatedAgents { get; set; } = true;

        public Session? LoggedInboxSession { get; set; }

        private int _disposeCount;

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public ConcurrentQueue<string> DisposedIds { get; } = new();

        public bool PauseDispose { get; set; }

        public Exception? DisposeFailure { get; set; }

        public TaskCompletionSource DisposeEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseDispose { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options)
        {
            LastCreateOptions = options;

            if (PauseBeforeEnter)
            {
                FactoryEntered.TrySetResult();
                await ReleaseFactory.Task;
            }

            if (CreateFailure is { } failure)
            {
                throw failure;
            }

            var agent = new FakeAgent(options.SessionId.Value, ownerCtx, LoggedInboxSession) { Options = options.AgentOptions ?? new() };
            agent.FollowupFailure = FollowupFailure;
            agent.ErrorOnFollowup = ErrorOnFollowup;
            if (SeedCreatedAgents)
            {
                agent.Inbox.Append(InboxTarget.NextStep, ParkedMessage(options.SessionId.Value + "-queued"));
            }

            var detach = registry.Enter(agent, options.ParentAgent);
            BySession[options.SessionId.Value] = agent;
            return StoreHandle(options.SessionId.Value, agent, detach);
        }

        public Dictionary<string, AgentHandle> Handles { get; } = new(StringComparer.Ordinal);

        public async Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options)
        {
            ResumeCalls.Enqueue(options);
            if (PauseResumeBeforeEnter)
            {
                ResumeFactoryEntered.TrySetResult();
                await ReleaseResumeFactory.Task;
            }

            if (ResumeFailure is { } failure) throw failure;
            var id = options.ResumeSessionId.Value;
            var agent = new FakeAgent(id, ownerCtx, LoggedInboxSession)
            {
                Options = options.AgentOptions ?? new(),
                FollowupFailure = FollowupFailure,
            };
            if (BeforeResumeEnter is not null) await BeforeResumeEnter(agent, options);
            if (SeedCreatedAgents)
            {
                agent.Inbox.Append(InboxTarget.NextStep, ParkedMessage(id + "-queued"));
            }

            var detach = registry.Enter(agent, options.ParentAgent);
            BySession[id] = agent;
            return StoreHandle(id, agent, detach);
        }

        private AgentHandle StoreHandle(string id, FakeAgent agent, Action detach)
        {
            var handle = new AgentHandle(agent, async () =>
            {
                Interlocked.Increment(ref _disposeCount);
                DisposedIds.Enqueue(id);
                detach();
                if (PauseDispose)
                {
                    DisposeEntered.TrySetResult();
                    await ReleaseDispose.Task;
                }

                if (DisposeFailure is { } failure)
                {
                    throw failure;
                }
            });
            Handles[id] = handle;
            return handle;
        }
    }

    private sealed class FakeInbox(IAgentEventDispatch dispatch) : IInbox
    {
        private readonly List<UserMessage> _nextTurn = [];

        private readonly List<UserMessage> _nextStep = [];

        public IReadOnlyList<UserMessage> NextTurn => _nextTurn.ToArray();

        public IReadOnlyList<UserMessage> NextStep => _nextStep.ToArray();

        public bool HasPending => _nextTurn.Count > 0 || _nextStep.Count > 0;

        public void ClearPending()
        {
            _nextTurn.Clear();
            _nextStep.Clear();
        }

        public void RemoveFirst(InboxTarget target)
        {
            var messages = target == InboxTarget.NextTurn ? _nextTurn : _nextStep;
            if (messages.Count > 0)
            {
                messages.RemoveAt(0);
            }
        }

        public void Clear() => throw new NotSupportedException();

        public IReadOnlyList<UserMessage> Splice(
            InboxTarget target,
            int start,
            int deleteCount,
            IReadOnlyList<UserMessage> inserted) =>
            throw new NotSupportedException("wait never splices");

        public IReadOnlyList<UserMessage> Claim(InboxTarget target, long turn) =>
            throw new NotSupportedException("wait never claims");

        public void Append(InboxTarget target, UserMessage message)
        {
            (target == InboxTarget.NextTurn ? _nextTurn : _nextStep).Add(message);
            dispatch.Emit(AgentInboxEvents.Inserted, message);
        }

        public void Prepend(InboxTarget target, UserMessage message) =>
            throw new NotSupportedException("wait never prepends");

        public bool Replace(MessageId messageId, UserMessage newMessage) =>
            throw new NotSupportedException("wait never replaces");

        public bool Remove(MessageId messageId) => throw new NotSupportedException("wait never removes");
    }

    internal sealed class FakeAgent : IAgent
    {
        private readonly AgentEvents _events;
        private readonly FakeInbox _inbox;
        private readonly List<(AgentCancelCause Cause, CancelOptions? Options)> _cancels = [];
        private AgentStatus _status = AgentStatus.Idle;
        private TaskCompletionSource _idleSignal = CompletedIdleSignal();

        public FakeAgent(string id, Context ctx, Session? loggedInboxSession = null)
        {
            Id = new SessionId(id);
            Ctx = ctx;
            Session = loggedInboxSession?.Id == Id ? loggedInboxSession : Session.Create(Id);
            _events = AgentEvents.For(ctx, this);
            var dispatch = new AgentEventDispatch(ctx, this);
            _inbox = new FakeInbox(dispatch);
            Inbox = ReferenceEquals(Session, loggedInboxSession)
                ? new ReactLoopInbox(ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!, Session, dispatch)
                : _inbox;
        }

        public Task? IdleGate { get; set; }

        public Exception? IdleFailure { get; set; }

        public Exception? FollowupFailure { get; set; }

        public Exception? ErrorOnFollowup { get; set; }

        private int _idleFailurePending = 1;

        public TaskCompletionSource WhenIdleStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IInbox Inbox { get; }

        public SessionId Id { get; }

        public AgentOptions Options { get; init; } = new();

        public Session Session { get; }

        public AgentStatus Status
        {
            get => _status;
            set
            {
                if (_status == AgentStatus.Idle && value != AgentStatus.Idle)
                {
                    _idleSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                _status = value;
                if (value == AgentStatus.Idle)
                {
                    _idleSignal.TrySetResult();
                }

                _events.EmitStatus(value);
            }
        }

        public Context Ctx { get; }

        public IReadOnlyList<(AgentCancelCause Cause, CancelOptions? Options)> Cancels => _cancels;

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            _cancels.Add((cause, options));

        public async Task WhenIdleAsync()
        {
            WhenIdleStarted.TrySetResult();
            if (IdleFailure is { } failure && Interlocked.Exchange(ref _idleFailurePending, 0) == 1)
            {
                throw failure;
            }

            await _idleSignal.Task;
            if (IdleGate is not null) await IdleGate;
        }

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException();

        public void Send(UserMessage message, InboxTarget target, bool wakeup)
        {
            Inbox.Append(target, message);
            if (wakeup)
            {
                Status = AgentStatus.Running;
            }
        }

        public void Followup(UserMessage message)
        {
            if (FollowupFailure is { } failure)
            {
                throw failure;
            }

            if (ErrorOnFollowup is { } error)
            {
                _events.EmitError(1, 1, error);
            }

            Send(message, InboxTarget.NextTurn, true);
        }

        public void EmitError(Exception failure) =>
            _events.EmitError(1, 1, failure);

        public SessionEvent AppendAndEmit(SessionEvent candidate)
        {
            var committed = Session.Append(candidate);
            Ctx.Emit(SessionStore.EventEvent, Session, committed);
            return committed;
        }

        public void CompleteWork()
        {
            _inbox.ClearPending();
            Status = AgentStatus.Idle;
        }

        public void FinishInitialWorkAndPark(UserMessage parked)
        {
            _inbox.Append(InboxTarget.NextTurn, parked);
            _inbox.RemoveFirst(InboxTarget.NextTurn);
            Status = AgentStatus.Idle;
        }

        public void Steer(UserMessage message) => Send(message, InboxTarget.NextStep, true);

        public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, false);

        private static TaskCompletionSource CompletedIdleSignal()
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            signal.SetResult();
            return signal;
        }
    }
}
