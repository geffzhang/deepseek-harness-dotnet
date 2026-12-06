namespace Dsh.SessionQuery;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;

public sealed record SessionHistorySnapshot(
    SessionHeader Header,
    SessionLogOffset InheritedEventCount,
    SessionObservationSource Source,
    IReadOnlyList<SessionEvent> Events);

public sealed class SessionHistoryReader
{
    public const string ServiceName = "sessionQuery.historyReader";

    public static readonly Plugin Plugin = new(
        static (context, _) =>
        {
            _ = new SessionHistoryReader(context);
            return Effect.None.Instance;
        },
        ServiceName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SessionStore.ServiceName] = null,
            [SessionPersistence.ServiceName] = null,
        });

    private readonly Context _context;

    public SessionHistoryReader(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _ = context.Provide(ServiceName, this);
    }

    public async Task<SessionHistorySnapshot> ReadAsync(
        SessionId sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var store = _context.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException($"session history requires the {SessionStore.ServiceName} service");
        if (store.Get(sessionId) is { } live)
        {
            return Snapshot(live);
        }

        var persistence = _context.Get<SessionPersistence>(SessionPersistence.ServiceName)
            ?? throw new InvalidOperationException($"cold session history requires the {SessionPersistence.ServiceName} service");
        var cold = await ReadPersistedAsync(persistence, sessionId, cancellationToken).ConfigureAwait(false);
        return store.Get(sessionId) is { } current ? Snapshot(current) : cold;
    }

    internal static async Task<SessionHistorySnapshot> ReadPersistedAsync(
        SessionPersistence persistence, SessionId id, CancellationToken token)
    {
        var handle = await persistence.OpenAsync(id, SessionAccess.Read, token).ConfigureAwait(false);
        SessionHistorySnapshot snapshot;
        try
        {
            var read = await handle.ReadAsync(cancellationToken: token).ConfigureAwait(false);
            snapshot = new(handle.Header, handle.InheritedEventCount, SessionObservationSource.Persisted, read.Events);
        }
        catch (Exception readError)
        {
            try
            {
                await handle.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception closeError)
            {
                throw new AggregateException("session read and handle close both failed", readError, closeError);
            }

            throw;
        }

        await handle.CloseAsync().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return snapshot;
    }

    private static SessionHistorySnapshot Snapshot(Session session) =>
        new(session.Header, session.InheritedEventCount, SessionObservationSource.Live, session.SnapshotEvents());
}
