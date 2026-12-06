namespace Dsh.SessionQuery.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.SessionQuery;

public sealed class SessionObservationReaderTests
{
    [Fact]
    public async Task PluginRegistersReaderWithoutRequiringPersistence()
    {
        var (context, _, _) = await CreateContextAsync();

        var fiber = await context.Plugin(SessionObservationReader.Plugin).AwaitAsync();

        Assert.NotNull(fiber.Ctx.Get<SessionObservationReader>(SessionObservationReader.ServiceName));
        Assert.Null(fiber.Ctx.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false));
    }

    [Fact]
    public async Task LiveSessionIsObservedWithoutOpeningPersistence()
    {
        var (context, store, projections) = await CreateContextAsync();
        projections.Register(new ProbeProjectionUnit());
        var id = new SessionId("observation-live");
        var session = store.Create(id: id);

        var result = await new SessionObservationReader(context).ObserveAsync(id);

        Assert.Equal(SessionObservationSource.Live, result.Source);
        Assert.Equal(session.Header, result.Header);
        Assert.Contains("observationProbe", result.Projections.Values.Keys);
        Assert.Null(context.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false));
    }

    [Fact]
    public async Task MissingLiveSessionIsReadThroughAReadOnlyPersistenceHandle()
    {
        var (context, store, projections) = await CreateContextAsync();
        projections.Register(new ProbeProjectionUnit());
        var id = new SessionId("observation-persisted");
        var header = new SessionHeader
        {
            Id = id,
            CreatedAt = 1_700_000_000_000,
            Cwd = "/work",
            IsSeeded = false,
        };
        var persistedEvent = new UnknownSessionEvent("observation/probe", JsonValue.Create("seen"))
        {
            Seq = new SessionSeq(0),
            Time = 1_700_000_000_001,
            Ignorable = true,
        };
        var handle = new ProbeSessionHandle(header, [persistedEvent]);
        _ = new ProbePersistence(context, handle);

        var result = await new SessionObservationReader(context).ObserveAsync(id);

        Assert.Equal(SessionObservationSource.Persisted, result.Source);
        Assert.Equal(header, result.Header);
        Assert.Equal("\"seen\"", result.Projections.Values["observationProbe"]?.ToJsonString());
        Assert.Equal(SessionAccess.Read, handle.Access);
        Assert.Equal(1, handle.CloseCount);
        Assert.Null(store.Get(id));
    }

    [Fact]
    public async Task MissingPersistenceFailsInsteadOfReturningAnEmptyProjection()
    {
        var (context, _, _) = await CreateContextAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new SessionObservationReader(context).ObserveAsync(new SessionId("observation-no-persistence")));

        Assert.Contains(SessionPersistence.ServiceName, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingProjectionRegistryFailsExplicitly()
    {
        var context = new Context();
        await context.Plugin(SessionStore.Plugin).AwaitAsync();
        var id = new SessionId("observation-no-projection");
        var header = Header(id);
        _ = new ProbePersistence(context, new ProbeSessionHandle(header, []));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new SessionObservationReader(context).ObserveAsync(id));

        Assert.Contains(SessionProjectionRegistry.ServiceName, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadFailureRemainsTheObservedFailureAndStillClosesTheHandle()
    {
        var (context, _, _) = await CreateContextAsync();
        var error = new IOException("read failed");
        var handle = new ProbeSessionHandle(Header(new SessionId("observation-read-failure")), [])
        {
            ReadFailure = error,
        };
        _ = new ProbePersistence(context, handle);

        var observed = await Assert.ThrowsAsync<IOException>(
            () => new SessionObservationReader(context).ObserveAsync(handle.Id));

        Assert.Same(error, observed);
        Assert.Equal(1, handle.CloseCount);
    }

    [Fact]
    public async Task ReadAndCloseFailuresAreBothReported()
    {
        var (context, _, _) = await CreateContextAsync();
        var readError = new IOException("read failed");
        var closeError = new IOException("close failed");
        var handle = new ProbeSessionHandle(Header(new SessionId("observation-read-close-failure")), [])
        {
            ReadFailure = readError,
            CloseFailure = closeError,
        };
        _ = new ProbePersistence(context, handle);

        var observed = await Assert.ThrowsAsync<AggregateException>(
            () => new SessionObservationReader(context).ObserveAsync(handle.Id));

        Assert.Equal([readError, closeError], observed.InnerExceptions);
        Assert.Equal(1, handle.CloseCount);
    }

    [Fact]
    public async Task CloseFailureIsPropagatedWhenReadSucceeds()
    {
        var (context, _, _) = await CreateContextAsync();
        var error = new IOException("close failed");
        var handle = new ProbeSessionHandle(Header(new SessionId("observation-close-failure")), [])
        {
            CloseFailure = error,
        };
        _ = new ProbePersistence(context, handle);

        var observed = await Assert.ThrowsAsync<IOException>(
            () => new SessionObservationReader(context).ObserveAsync(handle.Id));

        Assert.Same(error, observed);
        Assert.Equal(1, handle.CloseCount);
    }

    [Fact]
    public async Task CancellationIsForwardedToOpenAndReadAndClosesTheHandle()
    {
        var (context, _, _) = await CreateContextAsync();
        using var cancellation = new CancellationTokenSource();
        var handle = new ProbeSessionHandle(Header(new SessionId("observation-cancel")), [])
        {
            OnRead = cancellation.Cancel,
        };
        var persistence = new ProbePersistence(context, handle);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SessionObservationReader(context).ObserveAsync(handle.Id, cancellation.Token));

        Assert.Equal(cancellation.Token, persistence.OpenToken);
        Assert.Equal(cancellation.Token, handle.ReadToken);
        Assert.Equal(1, handle.CloseCount);
    }

    [Fact]
    public async Task SessionThatBecomesLiveDuringColdReadUsesTheLiveSnapshot()
    {
        var (context, store, projections) = await CreateContextAsync();
        projections.Register(new ProbeProjectionUnit());
        var id = new SessionId("observation-becomes-live");
        var handle = new ProbeSessionHandle(Header(id), [])
        {
            OnRead = () => store.Create(id: id),
        };
        _ = new ProbePersistence(context, handle);

        var result = await new SessionObservationReader(context).ObserveAsync(id);

        Assert.Equal(SessionObservationSource.Live, result.Source);
        Assert.Equal(store.Get(id)!.Header, result.Header);
        Assert.Equal(1, handle.CloseCount);
    }

    private static async Task<(Context Context, SessionStore Store, SessionProjectionRegistry Projections)> CreateContextAsync()
    {
        var context = new Context();
        await context.Plugin(SessionStore.Plugin).AwaitAsync();
        await context.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        return (
            context,
            context.Get<SessionStore>(SessionStore.ServiceName)!,
            context.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!);
    }

    private static SessionHeader Header(SessionId id) => new()
    {
            Id = id,
            CreatedAt = 1_700_000_000_000,
            Cwd = "/work",
            IsSeeded = false,
    };

    private sealed class ProbeProjectionUnit : ProjectionUnit
    {
        private static readonly IConfigSchema AnyJson = new AnyJsonSchema();

        public override string Key => "observationProbe";

        public override IConfigSchema StateSchema => AnyJson;

        public override int StateVersion => 1;

        public override ProjectionWire Wire { get; } = new(AnyJson, static state => state);

        public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => null;

        public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) =>
            sessionEvent is UnknownSessionEvent { EventType: "observation/probe", Data: JsonNode value }
                ? value.DeepClone()
                : state;
    }

    private sealed class AnyJsonSchema : IConfigSchema
    {
        public ConfigValidationResult Validate(object? value) => ConfigValidationResult.Ok(value);
    }

    internal sealed class ProbePersistence(Context context, ProbeSessionHandle handle) : SessionPersistence(context)
    {
        public CancellationToken OpenToken { get; private set; }

        public Action? OnOpen { get; init; }

        public override Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public override Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default)
        {
            OpenToken = cancellationToken;
            OnOpen?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            handle.OpenAs(access);
            return Task.FromResult<ISessionHandle>(handle);
        }

        public override Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<SessionPersistenceSnapshot?>(null);

        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionPersistenceSnapshot>>([]);
    }

    internal sealed class ProbeSessionHandle(SessionHeader header, IReadOnlyList<SessionEvent> events) : ISessionHandle
    {
        public int CloseCount { get; private set; }

        public Exception? ReadFailure { get; init; }

        public Exception? CloseFailure { get; init; }

        public Action? OnRead { get; init; }

        public CancellationToken ReadToken { get; private set; }

        public SessionId Id => header.Id;

        public SessionHeader Header => header;

        public SessionLogOffset InheritedEventCount { get; init; } = SessionLogOffset.Zero;

        public SessionAccess Access { get; private set; }

        public void OpenAs(SessionAccess access) => Access = access;

        public Task<SessionHandleReadResult> ReadAsync(
            long offset = 0,
            long? length = null,
            CancellationToken cancellationToken = default)
        {
            ReadToken = cancellationToken;
            OnRead?.Invoke();
            return ReadFailure is null
                ? Task.FromResult(new SessionHandleReadResult(SessionSeedEventState.Detached, events))
                : Task.FromException<SessionHandleReadResult>(ReadFailure);
        }

        public Task AppendAsync(
            IReadOnlyList<SessionEvent> appended,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task FlushAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CloseAsync()
        {
            CloseCount++;
            return CloseFailure is null
                ? Task.CompletedTask
                : Task.FromException(CloseFailure);
        }

        public ValueTask DisposeAsync() => new(CloseAsync());
    }
}
