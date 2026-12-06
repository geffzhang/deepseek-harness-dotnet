namespace Dsh.SessionQuery;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;

public enum SessionObservationSource
{
    Live,
    Persisted,
}

public sealed record SessionObservationSnapshot(
    SessionHeader Header,
    SessionLogOffset InheritedEventCount,
    SessionObservationSource Source,
    ProjectionSnapshot Projections);

public sealed class SessionObservationReader
{
    public const string ServiceName = "sessionQuery.observationReader";

    public static readonly Plugin Plugin = new(
        static (context, _) =>
        {
            _ = new SessionObservationReader(context);
            return Effect.None.Instance;
        },
        ServiceName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SessionStore.ServiceName] = null,
            [SessionProjectionRegistry.ServiceName] = null,
        });

    private readonly Context _context;

    public SessionObservationReader(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _ = context.Provide(ServiceName, this);
    }

    public async Task<SessionObservationSnapshot> ObserveAsync(
        SessionId sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sessions = _context.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException(
                $"session observation requires the {SessionStore.ServiceName} service");
        var projections = _context.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException(
                $"session observation requires the {SessionProjectionRegistry.ServiceName} service");

        var liveSession = sessions.Get(sessionId);
        if (liveSession is not null)
        {
            return Snapshot(liveSession, projections, SessionObservationSource.Live);
        }

        var persistence = _context.Get<SessionPersistence>(SessionPersistence.ServiceName)
            ?? throw new InvalidOperationException(
                $"session observation requires the {SessionPersistence.ServiceName} service for a cold session");
        var history = await SessionHistoryReader.ReadPersistedAsync(persistence, sessionId, cancellationToken, "session observation")
            .ConfigureAwait(false);

        liveSession = sessions.Get(sessionId);
        if (liveSession is not null)
        {
            return Snapshot(liveSession, projections, SessionObservationSource.Live);
        }

        var restored = projections.Restore(
            ProjectionCheckpoint.Empty,
            history.Events,
            SessionLogOffset.Zero,
            history.Header,
            history.InheritedEventCount);

        return new SessionObservationSnapshot(
            history.Header,
            history.InheritedEventCount,
            SessionObservationSource.Persisted,
            restored.Snapshot);
    }

    private static SessionObservationSnapshot Snapshot(
        Session session,
        SessionProjectionRegistry projections,
        SessionObservationSource source) =>
        new(
            session.Header,
            session.InheritedEventCount,
            source,
            projections.Snapshot(session, keys: null));
}
