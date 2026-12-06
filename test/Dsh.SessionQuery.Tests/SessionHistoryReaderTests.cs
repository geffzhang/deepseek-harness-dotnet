namespace Dsh.SessionQuery.Tests;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;
using static SessionObservationReaderTests;

public sealed class SessionHistoryReaderTests
{
    private static async Task<(Context Context, SessionStore Store)> Setup()
    {
        var context = new Context();
        await context.Plugin(SessionStore.Plugin).AwaitAsync();
        return (context, context.Get<SessionStore>(SessionStore.ServiceName)!);
    }

    private static SessionHeader Header() => new()
    {
        Id = new SessionId("history"), Cwd = "/work", CreatedAt = 100, IsSeeded = false,
    };

    [Fact]
    public async Task LiveSessionIsReadWithoutOpeningPersistence()
    {
        var (context, store) = await Setup();
        var session = store.Create(id: Header().Id);
        var snapshot = await new SessionHistoryReader(context).ReadAsync(session.Header.Id);
        Assert.Equal(SessionObservationSource.Live, snapshot.Source);
        Assert.Equal(session.Header, snapshot.Header);
        Assert.Equal(session.SnapshotEvents(), snapshot.Events);
    }

    [Fact]
    public async Task ColdSessionReadsCompleteEventsThroughReadOnlyHandle()
    {
        var (context, store) = await Setup();
        SessionEvent[] events = [new UnknownSessionEvent("history/first", null) { Seq = new(0), Time = 100 },
            new UnknownSessionEvent("history/second", null) { Seq = new(1), Time = 101 }];
        var handle = new ProbeSessionHandle(Header(), events) { InheritedEventCount = new(1) };
        _ = new ProbePersistence(context, handle);
        var fiber = await context.Plugin(SessionHistoryReader.Plugin).AwaitAsync();
        var snapshot = await fiber.Ctx.Get<SessionHistoryReader>(SessionHistoryReader.ServiceName)!.ReadAsync(handle.Id);
        Assert.Equal(SessionObservationSource.Persisted, snapshot.Source);
        Assert.Equal(handle.Header, snapshot.Header);
        Assert.Equal(handle.InheritedEventCount, snapshot.InheritedEventCount);
        Assert.Equal(events, snapshot.Events);
        Assert.Null(store.Get(handle.Id));
        Assert.Equal(SessionAccess.Read, handle.Access);
        Assert.Equal(1, handle.CloseCount);
    }

    [Fact]
    public async Task CancelledOpenDoesNotAcquireAHandle()
    {
        var (context, _) = await Setup();
        using var cts = new CancellationTokenSource();
        var handle = new ProbeSessionHandle(Header(), []);
        var persistence = new ProbePersistence(context, handle) { OnOpen = cts.Cancel };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SessionHistoryReader(context).ReadAsync(handle.Id, cts.Token));
        Assert.Equal(cts.Token, error.CancellationToken);
        Assert.Equal(cts.Token, persistence.OpenToken);
        Assert.Equal(0, handle.CloseCount);
    }

    [Fact]
    public async Task CancellationClosesReadHandle()
    {
        var (context, _) = await Setup();
        using var cts = new CancellationTokenSource();
        var handle = new ProbeSessionHandle(Header(), []) { OnRead = cts.Cancel };
        var persistence = new ProbePersistence(context, handle);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SessionHistoryReader(context).ReadAsync(handle.Id, cts.Token));
        Assert.Equal(cts.Token, persistence.OpenToken);
        Assert.Equal(cts.Token, handle.ReadToken);
        Assert.Equal(1, handle.CloseCount);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReadFailureClosesHandleAndPreservesFailure(bool read, bool close)
    {
        var (context, _) = await Setup();
        var handle = new ProbeSessionHandle(Header(), [])
        {
            ReadFailure = read ? new IOException("read") : null,
            CloseFailure = close ? new IOException("close") : null,
        };
        _ = new ProbePersistence(context, handle);
        var error = await Record.ExceptionAsync(() => new SessionHistoryReader(context).ReadAsync(handle.Id));
        if (read && close)
            Assert.Collection(Assert.IsType<AggregateException>(error).InnerExceptions,
                first => Assert.Same(handle.ReadFailure, first), second => Assert.Same(handle.CloseFailure, second));
        else
            Assert.Same(handle.ReadFailure ?? handle.CloseFailure, error);
        Assert.Equal(1, handle.CloseCount);
    }

    [Fact]
    public async Task LiveRegistrationDuringReadWins()
    {
        var (context, store) = await Setup();
        var header = Header();
        var handle = new ProbeSessionHandle(header, []) { OnRead = () => store.Create(id: header.Id) };
        _ = new ProbePersistence(context, handle);
        var snapshot = await new SessionHistoryReader(context).ReadAsync(header.Id);
        Assert.Equal(SessionObservationSource.Live, snapshot.Source);
        Assert.Equal(store.Get(header.Id)!.Header, snapshot.Header);
        Assert.Equal(1, handle.CloseCount);
    }
}
