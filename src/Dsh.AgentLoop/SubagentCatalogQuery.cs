namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.SessionQuery;

public enum SubagentCatalogMode
{
    OneShot,
    Continuable,
    Unknown,
    External,
}

public sealed record SubagentCatalogEntry(
    SessionId Id,
    long CreatedAt,
    SubagentCatalogMode Mode,
    string? Label = null);

public enum SubagentCatalogActivity
{
    Running,
    Inactive,
}

public enum SubagentCatalogDiagnosticReason
{
    Corrupt,
    Unsupported,
    Unavailable,
}

public abstract record SubagentDescendantEntry(SessionId Id, SessionId ParentId, int Depth);

public sealed record SubagentDescendantChild(
    SessionId Id,
    long CreatedAt,
    SessionId ParentId,
    int Depth,
    SubagentCatalogMode Mode,
    string? Label,
    SubagentCatalogActivity Activity,
    bool HasChildren)
    : SubagentDescendantEntry(Id, ParentId, Depth);

public sealed record SubagentDescendantDiagnostic(
    SessionId Id,
    SessionId ParentId,
    int Depth,
    SubagentCatalogDiagnosticReason Reason,
    long? CreatedAt = null,
    SubagentCatalogMode? Mode = null)
    : SubagentDescendantEntry(Id, ParentId, Depth);

public interface ISubagentCatalogQuery
{
    Task<IReadOnlyList<SubagentCatalogEntry>> ListChildrenAsync(
        SessionId parentId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SubagentDescendantEntry>> ListDescendantsAsync(
        SessionId rootId,
        CancellationToken cancellationToken = default);
}

public sealed class SubagentCatalogQuery : ISubagentCatalogQuery
{
    public const string ServiceName = "subagents.catalogQuery";

    public static readonly Plugin Plugin = new(
        static (context, _) =>
        {
            var projections = context.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
                ?? throw new InvalidOperationException(
                    $"subagent catalog query requires the {SessionProjectionRegistry.ServiceName} service");
            _ = projections.Register(SubagentCatalogProjectionUnit.Instance, context);
            _ = context.Provide(ServiceName, new SubagentCatalogQuery(context));
            return Effect.None.Instance;
        },
        ServiceName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SessionObservationReader.ServiceName] = null,
            [SessionProjectionRegistry.ServiceName] = null,
        });

    private readonly Context _context;

    public SubagentCatalogQuery(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public async Task<IReadOnlyList<SubagentCatalogEntry>> ListChildrenAsync(
        SessionId parentId,
        CancellationToken cancellationToken = default)
    {
        var reader = _context.Get<SessionObservationReader>(SessionObservationReader.ServiceName)
            ?? throw new InvalidOperationException(
                $"subagent catalog query requires the {SessionObservationReader.ServiceName} service");
        var observation = await reader.ObserveAsync(parentId, cancellationToken).ConfigureAwait(false);
        if (!observation.Projections.Values.TryGetValue(
                SubagentCatalogProjectionUnit.ProjectionKey,
                out var catalog))
        {
            throw new InvalidOperationException(
                $"subagent catalog query requires the registered {SubagentCatalogProjectionUnit.ProjectionKey} projection");
        }

        return SubagentCatalogProjectionUnit.ReadEntries(catalog);
    }

    public async Task<IReadOnlyList<SubagentDescendantEntry>> ListDescendantsAsync(
        SessionId rootId,
        CancellationToken cancellationToken = default)
    {
        var sessions = _context.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException(
                $"subagent catalog query requires the {SessionStore.ServiceName} service");
        var rootChildren = await ListChildrenAsync(rootId, cancellationToken).ConfigureAwait(false);
        var pending = new Stack<(SubagentCatalogEntry Entry, SessionId ParentId, int Depth)>();
        for (var index = rootChildren.Count - 1; index >= 0; index--)
        {
            pending.Push((rootChildren[index], rootId, 1));
        }

        var visited = new HashSet<SessionId> { rootId };
        var result = new List<SubagentDescendantEntry>();
        while (pending.TryPop(out var position))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (entry, parentId, depth) = position;
            if (!visited.Add(entry.Id))
            {
                continue;
            }

            IReadOnlyList<SubagentCatalogEntry> children;
            if (entry.Mode == SubagentCatalogMode.External)
            {
                children = [];
            }
            else
            {
                try
                {
                    children = await ListChildrenAsync(entry.Id, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (SessionPersistenceNotFoundException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Add(new SubagentDescendantDiagnostic(
                        entry.Id,
                        parentId,
                        depth,
                        SubagentCatalogDiagnosticReason.Unavailable,
                        entry.CreatedAt,
                        entry.Mode));
                    continue;
                }
                catch (SessionPersistenceCorruptionException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Add(new SubagentDescendantDiagnostic(
                        entry.Id,
                        parentId,
                        depth,
                        SubagentCatalogDiagnosticReason.Corrupt,
                        entry.CreatedAt,
                        entry.Mode));
                    continue;
                }
                catch (SessionFormatUnsupportedException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Add(new SubagentDescendantDiagnostic(
                        entry.Id,
                        parentId,
                        depth,
                        SubagentCatalogDiagnosticReason.Unavailable,
                        entry.CreatedAt,
                        entry.Mode));
                    continue;
                }
                catch (IOException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Add(new SubagentDescendantDiagnostic(
                        entry.Id,
                        parentId,
                        depth,
                        SubagentCatalogDiagnosticReason.Unavailable,
                        entry.CreatedAt,
                        entry.Mode));
                    continue;
                }
                catch (InvalidOperationException error) when (IsQuerySetupFailure(error))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw;
                }
                catch (InvalidOperationException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Add(new SubagentDescendantDiagnostic(
                        entry.Id,
                        parentId,
                        depth,
                        SubagentCatalogDiagnosticReason.Corrupt,
                        entry.CreatedAt,
                        entry.Mode));
                    continue;
                }
            }

            if (entry.Mode == SubagentCatalogMode.Unknown)
            {
                result.Add(new SubagentDescendantDiagnostic(
                    entry.Id,
                    parentId,
                    depth,
                    SubagentCatalogDiagnosticReason.Unsupported,
                    entry.CreatedAt,
                    entry.Mode));
            }
            else
            {
                result.Add(new SubagentDescendantChild(
                    entry.Id,
                    entry.CreatedAt,
                    parentId,
                    depth,
                    entry.Mode,
                    entry.Label,
                    sessions.Get(entry.Id) is null
                        ? SubagentCatalogActivity.Inactive
                        : SubagentCatalogActivity.Running,
                    children.Count > 0));
            }

            for (var index = children.Count - 1; index >= 0; index--)
            {
                pending.Push((children[index], entry.Id, depth + 1));
            }
        }

        return result;
    }

    private static bool IsQuerySetupFailure(InvalidOperationException error) =>
        error.Message.Contains("session observation requires", StringComparison.Ordinal)
        || error.Message.Contains("subagent catalog query requires", StringComparison.Ordinal);
}
