namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Json;
using Dsh.Session.Persistence;
using Dsh.Session.Persistence.Jsonl;
using Dsh.Session.Projection;
using System.Text.Json.Nodes;
using Dsh.SessionQuery;

public sealed class SubagentCatalogQueryTests
{
    [Fact]
    public async Task ListChildrenPreservesCatalogEventOrder()
    {
        var context = new Context();
        try
        {
            await context.Plugin(SessionStore.Plugin).AwaitAsync();
            await context.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            await context.Plugin(SessionObservationReader.Plugin).AwaitAsync();
            await context.Plugin(SubagentCatalogQuery.Plugin).AwaitAsync();

            var store = context.Get<SessionStore>(SessionStore.ServiceName)!;
            var parent = store.Create(id: new SessionId("catalog-order-parent"));
            parent.Append(CatalogFact(0, "first", 10, "one-shot"));
            parent.Append(CatalogFact(1, "second", 20, "continuable", "Second"));
            parent.Append(CatalogFact(1, "third", 30, "unknown"));

            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;
            var children = await query.ListChildrenAsync(parent.Id);

            Assert.Collection(
                children,
                first =>
                {
                    Assert.Equal(new SessionId("first"), first.Id);
                    Assert.Equal(10, first.CreatedAt);
                    Assert.Equal(SubagentCatalogMode.OneShot, first.Mode);
                    Assert.Null(first.Label);
                },
                second =>
                {
                    Assert.Equal(new SessionId("second"), second.Id);
                    Assert.Equal(20, second.CreatedAt);
                    Assert.Equal(SubagentCatalogMode.Continuable, second.Mode);
                    Assert.Equal("Second", second.Label);
                },
                third =>
                {
                    Assert.Equal(new SessionId("third"), third.Id);
                    Assert.Equal(30, third.CreatedAt);
                    Assert.Equal(SubagentCatalogMode.Unknown, third.Mode);
                });
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ProjectionFoldsV0OneShotWithoutLabel()
    {
        var children = await QueryCatalogAsync(CatalogFact(0, "one-shot", 10, "one-shot"));

        var child = Assert.Single(children);
        Assert.Equal(SubagentCatalogMode.OneShot, child.Mode);
        Assert.Null(child.Label);
    }

    [Fact]
    public async Task ProjectionRejectsV0ContinuableWithoutLabel()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => QueryCatalogAsync(CatalogFact(0, "continuable", 10, "continuable")));
    }

    [Fact]
    public async Task ProjectionRejectsCreationTimeAboveSafeIntegerRange()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => QueryCatalogAsync(
                CatalogFact(0, "unsafe-time", SessionPositions.MaxSafeInteger + 1, "one-shot")));
    }

    [Fact]
    public async Task ProjectionRejectsEmptyChildId()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => QueryCatalogAsync(CatalogFact(0, string.Empty, 10, "one-shot")));
    }

    [Fact]
    public async Task ProjectionRejectsDuplicateOwnChildIds()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => QueryCatalogAsync(
                CatalogFact(0, "duplicate-child", 10, "one-shot"),
                CatalogFact(0, "duplicate-child", 11, "one-shot")));
    }

    [Fact]
    public async Task ProjectionFoldsV1UnknownAndV2External()
    {
        var children = await QueryCatalogAsync(
            CatalogFact(1, "unknown", 10, "unknown"),
            CatalogFact(2, "external", 20, "external"));

        Assert.Collection(
            children,
            unknown => Assert.Equal(SubagentCatalogMode.Unknown, unknown.Mode),
            external => Assert.Equal(SubagentCatalogMode.External, external.Mode));
    }

    [Theory]
    [InlineData(9, "one-shot", 10)]
    [InlineData(0, "unknown", 10)]
    [InlineData(0, "one-shot", -1)]
    public async Task ProjectionRejectsMalformedOrUnsupportedVersion(
        int version,
        string mode,
        long createdAt)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => QueryCatalogAsync(CatalogFact(version, "invalid", createdAt, mode)));
    }

    [Fact]
    public void ProjectionIgnoresForkInheritedPrefix()
    {
        var unit = SubagentCatalogProjectionUnit.Instance;
        var header = new SessionHeader
        {
            Id = new SessionId("catalog-fork-child"),
            CreatedAt = 1,
            IsSeeded = true,
        };
        var state = unit.Init(header, new SessionLogOffset(1));
        state = unit.Apply(
            state,
            CatalogFact(0, "inherited", 10, "one-shot") with { Seq = new SessionSeq(0) });
        state = unit.Apply(
            state,
            CatalogFact(0, "own", 20, "one-shot") with { Seq = new SessionSeq(1) });

        var view = Assert.IsType<JsonArray>(unit.Wire!.View(state));
        var child = Assert.Single(view);
        Assert.Equal("own", child?["id"]?.GetValue<string>());
    }

    [Fact]
    public async Task ListChildrenFailsWhenCatalogProjectionIsUnavailable()
    {
        var context = new Context();
        try
        {
            await context.Plugin(SessionStore.Plugin).AwaitAsync();
            await context.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            await context.Plugin(SessionObservationReader.Plugin).AwaitAsync();
            var parent = context.Get<SessionStore>(SessionStore.ServiceName)!
                .Create(id: new SessionId("catalog-no-projection"));
            var query = new SubagentCatalogQuery(context);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => query.ListChildrenAsync(parent.Id));

            Assert.Contains(SubagentCatalogProjectionUnit.ProjectionKey, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListDescendantsUsesStablePreOrderAndCatalogEventOrder()
    {
        var context = new Context();
        try
        {
            await context.Plugin(SessionStore.Plugin).AwaitAsync();
            await context.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            await context.Plugin(SessionObservationReader.Plugin).AwaitAsync();
            await context.Plugin(SubagentCatalogQuery.Plugin).AwaitAsync();

            var store = context.Get<SessionStore>(SessionStore.ServiceName)!;
            var root = store.Create(id: new SessionId("catalog-walk-root"));
            var first = store.Create(id: new SessionId("catalog-walk-first"));
            var grandchild = store.Create(id: new SessionId("catalog-walk-grandchild"));
            root.Append(CatalogFact(0, "catalog-walk-first", 10, "one-shot"));
            root.Append(CatalogFact(2, "catalog-walk-external", 20, "external"));
            first.Append(CatalogFact(0, "catalog-walk-grandchild", 30, "continuable", "Grandchild"));

            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;
            var descendants = await query.ListDescendantsAsync(root.Id);

            Assert.Collection(
                descendants,
                firstRow =>
                {
                    var row = Assert.IsType<SubagentDescendantChild>(firstRow);
                    Assert.Equal(first.Id, row.Id);
                    Assert.Equal(root.Id, row.ParentId);
                    Assert.Equal(1, row.Depth);
                    Assert.True(row.HasChildren);
                    Assert.Equal(SubagentCatalogActivity.Running, row.Activity);
                },
                grandchildRow =>
                {
                    var row = Assert.IsType<SubagentDescendantChild>(grandchildRow);
                    Assert.Equal(grandchild.Id, row.Id);
                    Assert.Equal(first.Id, row.ParentId);
                    Assert.Equal(2, row.Depth);
                    Assert.False(row.HasChildren);
                },
                externalRow =>
                {
                    var row = Assert.IsType<SubagentDescendantChild>(externalRow);
                    Assert.Equal(new SessionId("catalog-walk-external"), row.Id);
                    Assert.Equal(SubagentCatalogMode.External, row.Mode);
                    Assert.False(row.HasChildren);
                    Assert.Equal(SubagentCatalogActivity.Inactive, row.Activity);
                });
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListDescendantsTraversesUnknownCatalogAndReportsUnsupported()
    {
        var context = new Context();
        try
        {
            await InstallCatalogQueryAsync(context);
            var store = context.Get<SessionStore>(SessionStore.ServiceName)!;
            var root = store.Create(id: new SessionId("catalog-unknown-root"));
            var unknown = store.Create(id: new SessionId("catalog-unknown-child"));
            var leaf = store.Create(id: new SessionId("catalog-unknown-leaf"));
            root.Append(CatalogFact(1, unknown.Id.Value, 10, "unknown"));
            unknown.Append(CatalogFact(0, leaf.Id.Value, 20, "one-shot"));

            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;
            var descendants = await query.ListDescendantsAsync(root.Id);

            Assert.Collection(
                descendants,
                diagnostic =>
                {
                    var row = Assert.IsType<SubagentDescendantDiagnostic>(diagnostic);
                    Assert.Equal(unknown.Id, row.Id);
                    Assert.Equal(SubagentCatalogDiagnosticReason.Unsupported, row.Reason);
                    Assert.Equal(1, row.Depth);
                },
                child =>
                {
                    var row = Assert.IsType<SubagentDescendantChild>(child);
                    Assert.Equal(leaf.Id, row.Id);
                    Assert.Equal(unknown.Id, row.ParentId);
                    Assert.Equal(2, row.Depth);
                });
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListDescendantsDeduplicatesRepeatedIdsAndCycles()
    {
        var context = new Context();
        try
        {
            await InstallCatalogQueryAsync(context);
            var store = context.Get<SessionStore>(SessionStore.ServiceName)!;
            var root = store.Create(id: new SessionId("catalog-cycle-root"));
            var child = store.Create(id: new SessionId("catalog-cycle-child"));
            var sibling = store.Create(id: new SessionId("catalog-cycle-sibling"));
            root.Append(CatalogFact(0, child.Id.Value, 10, "one-shot"));
            root.Append(CatalogFact(0, sibling.Id.Value, 11, "one-shot"));
            child.Append(CatalogFact(0, root.Id.Value, 12, "one-shot"));
            child.Append(CatalogFact(0, sibling.Id.Value, 13, "one-shot"));

            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;
            var descendants = await query.ListDescendantsAsync(root.Id);

            var rows = descendants.Cast<SubagentDescendantChild>().ToArray();
            Assert.Equal(new[] { child.Id, sibling.Id }, rows.Select(row => row.Id));
            Assert.Equal(child.Id, rows[1].ParentId);
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListDescendantsReportsUnavailableBranchAndPropagatesRootFailure()
    {
        var context = new Context();
        try
        {
            await InstallCatalogQueryAsync(context);
            _ = new MissingCatalogSessionPersistence(context);
            var root = context.Get<SessionStore>(SessionStore.ServiceName)!
                .Create(id: new SessionId("catalog-unavailable-root"));
            root.Append(CatalogFact(0, "catalog-missing-child", 10, "one-shot"));
            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;

            var descendants = await query.ListDescendantsAsync(root.Id);

            var branch = Assert.IsType<SubagentDescendantDiagnostic>(Assert.Single(descendants));
            Assert.Equal(SubagentCatalogDiagnosticReason.Unavailable, branch.Reason);

            await Assert.ThrowsAsync<SessionPersistenceNotFoundException>(
                () => query.ListDescendantsAsync(new SessionId("catalog-missing-root")));
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListDescendantsReportsCorruptBranchAndContinuesSiblings()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "dsh-catalog-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        var context = new Context();
        try
        {
            await InstallCatalogQueryAsync(context);
            var persistence = new JsonlSessionPersistence(
                context,
                new JsonlBackendConfig(rootPath),
                new CatalogFormat());
            var corruptId = new SessionId("catalog-corrupt-child");
            var corruptHandle = await persistence.CreateAsync(new SessionHeader
            {
                Id = corruptId,
                CreatedAt = 10,
                IsSeeded = false,
            });
            await corruptHandle.AppendAsync(
            [
                new UnknownSessionEvent(
                    SubagentCatalog.EventType,
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["version"] = 9,
                        ["childId"] = "invalid",
                        ["childCreatedAt"] = 10,
                        ["mode"] = "one-shot",
                    })
                {
                    Seq = new SessionSeq(0),
                    Time = 10,
                    Ignorable = true,
                },
            ]);
            await corruptHandle.FlushAsync();
            await corruptHandle.CloseAsync();

            var store = context.Get<SessionStore>(SessionStore.ServiceName)!;
            var root = store.Create(id: new SessionId("catalog-corrupt-root"));
            var sibling = store.Create(id: new SessionId("catalog-corrupt-sibling"));
            root.Append(CatalogFact(0, corruptId.Value, 10, "one-shot"));
            root.Append(CatalogFact(0, sibling.Id.Value, 20, "one-shot"));
            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;

            var descendants = await query.ListDescendantsAsync(root.Id);

            Assert.Collection(
                descendants,
                diagnostic =>
                {
                    var row = Assert.IsType<SubagentDescendantDiagnostic>(diagnostic);
                    Assert.Equal(corruptId, row.Id);
                    Assert.Equal(SubagentCatalogDiagnosticReason.Corrupt, row.Reason);
                },
                child => Assert.Equal(sibling.Id, Assert.IsType<SubagentDescendantChild>(child).Id));
        }
        finally
        {
            await context.Fiber.DisposeAsync();
            try
            {
                Directory.Delete(rootPath, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task ListDescendantsStopsWhenCallerIsAlreadyCancelled()
    {
        var context = new Context();
        try
        {
            await InstallCatalogQueryAsync(context);
            var root = context.Get<SessionStore>(SessionStore.ServiceName)!
                .Create(id: new SessionId("catalog-cancel-root"));
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();
            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => query.ListDescendantsAsync(root.Id, cancellation.Token));
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListDescendantsStopsWhenCallerCancelsDuringBranchRead()
    {
        var context = new Context();
        using var cancellation = new CancellationTokenSource();
        try
        {
            await InstallCatalogQueryAsync(context);
            _ = new MissingCatalogSessionPersistence(context, cancellation.Cancel);
            var root = context.Get<SessionStore>(SessionStore.ServiceName)!
                .Create(id: new SessionId("catalog-cancel-during-root"));
            root.Append(CatalogFact(0, "catalog-cancel-during-child", 10, "one-shot"));
            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => query.ListDescendantsAsync(root.Id, cancellation.Token));
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListChildrenReadsHistoricalParentFromRealPersistenceWithoutLoadingAnAgent()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-catalog-query-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var context = new Context();
        try
        {
            await InstallCatalogQueryAsync(context);
            var id = new SessionId("catalog-historical-parent");
            var persistence = new JsonlSessionPersistence(
                context,
                new JsonlBackendConfig(root),
                new CatalogFormat());
            var handle = await persistence.CreateAsync(new SessionHeader
            {
                Id = id,
                CreatedAt = 1_700_000_000_000,
                IsSeeded = false,
            });
            await handle.AppendAsync([CatalogFact(0, "historical-child", 10, "one-shot") with { Seq = new SessionSeq(0) }]);
            await handle.FlushAsync();
            await handle.CloseAsync();

            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;
            var children = await query.ListChildrenAsync(id);

            var child = Assert.Single(children);
            Assert.Equal(new SessionId("historical-child"), child.Id);
            Assert.Null(context.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false));
            Assert.Null(context.Get<SessionStore>(SessionStore.ServiceName)!.Get(id));
        }
        finally
        {
            await context.Fiber.DisposeAsync();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task InstallCatalogQueryAsync(Context context)
    {
        await context.Plugin(SessionStore.Plugin).AwaitAsync();
        await context.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await context.Plugin(SessionObservationReader.Plugin).AwaitAsync();
        await context.Plugin(SubagentCatalogQuery.Plugin).AwaitAsync();
    }

    private static async Task<IReadOnlyList<SubagentCatalogEntry>> QueryCatalogAsync(
        params UnknownSessionEvent[] events)
    {
        var context = new Context();
        try
        {
            await context.Plugin(SessionStore.Plugin).AwaitAsync();
            await context.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            await context.Plugin(SessionObservationReader.Plugin).AwaitAsync();
            await context.Plugin(SubagentCatalogQuery.Plugin).AwaitAsync();

            var store = context.Get<SessionStore>(SessionStore.ServiceName)!;
            var parent = store.Create(id: new SessionId("catalog-schema-parent"));
            foreach (var catalogEvent in events)
            {
                parent.Append(catalogEvent);
            }

            var query = context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)!;
            return await query.ListChildrenAsync(parent.Id);
        }
        finally
        {
            await context.Fiber.DisposeAsync();
        }
    }

    private static UnknownSessionEvent CatalogFact(
        int version,
        string childId,
        long createdAt,
        string mode,
        string? label = null)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["version"] = version,
            ["childId"] = childId,
            ["childCreatedAt"] = createdAt,
            ["mode"] = mode,
        };
        if (label is not null)
        {
            payload["label"] = label;
        }

        return new UnknownSessionEvent(SubagentCatalog.EventType, payload)
        {
            Ignorable = true,
        };
    }

    private sealed class MissingCatalogSessionPersistence(Context context, Action? onOpen = null) : SessionPersistence(context)
    {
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
            onOpen?.Invoke();
            return Task.FromException<ISessionHandle>(new SessionPersistenceNotFoundException(id));
        }

        public override Task FlushAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<SessionPersistenceSnapshot?>(null);

        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionPersistenceSnapshot>>([]);
    }

    private sealed class CatalogFormat : IJsonlGenerationFormatAdapter
    {
        public int CurrentVersion { get; } = (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;

        public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
            ChildrenCatalog.Create([]).CreateRestore(
                header,
                new SessionFormatRestoreOptions(
                    SessionFormatRecovery.Recoverable,
                    SessionFormatValidation.Transformed));

        public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);

        public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event);
    }
}
