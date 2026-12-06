namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Persistence.Jsonl;
using Dsh.Session.Projection;
using Dsh.SessionQuery;

public sealed class AgentPresetProjectionTests
{
    [Theory]
    [InlineData(null, false, null)]
    [InlineData("coding", false, "coding")]
    [InlineData("coding", true, "reviewing")]
    public async Task FoldsHeaderAndSelectionsFromLiveHistory(string? header, bool select, string? expected)
    {
        var ctx = new Context();
        try
        {
            var session = new SessionStore(ctx).Create(id: new("preset"), options: new()
            {
                Meta = new() { AgentPreset = header },
            });
            if (select)
            {
                session.Append(Selection("agentPreset", "planning"));
                session.Append(Selection("agentPreset", "reviewing"));
            }

            session.Append(new UnknownSessionEvent("other/selected", new Dictionary<string, object?>
            {
                ["agentPreset"] = "ignored",
            }));
            var history = await new SessionHistoryReader(ctx).ReadAsync(session.Id);
            var result = Restore(ctx, history);
            Assert.Equal(expected, result.Snapshot.Values["agentPreset"]?.GetValue<string>());
            var row = Assert.IsType<ProjectionCheckpointRow>(result.Checkpoint.Row("agentPreset"));
            Assert.Equal(1, row.Ver);
            Assert.Equal(expected, row.Value?.GetValue<string>());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("name", "reviewing")]
    [InlineData("agentPreset", null)]
    [InlineData("agentPreset", 1)]
    public async Task InvalidSelectionCannotSilentlyFallBackToHeader(string key, object? value)
    {
        var ctx = new Context();
        try
        {
            var session = new SessionStore(ctx).Create(id: new("preset"), options: new()
            {
                Meta = new() { AgentPreset = "coding" },
            });
            session.Append(Selection(key, value));
            var history = await new SessionHistoryReader(ctx).ReadAsync(session.Id);
            var error = Assert.Throws<InvalidOperationException>(() => Restore(ctx, history));
            Assert.Contains("agentPreset", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task RestoresSelectionFromClosedJsonlHistory()
    {
        var ctx = new Context();
        var root = Path.Combine(Environment.CurrentDirectory, $"preset-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            _ = new SessionStore(ctx);
            var persistence = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(root), new CatalogFormat());
            var id = new SessionId("preset");
            var handle = await persistence.CreateAsync(new SessionHeader
            {
                Id = id, CreatedAt = 1, IsSeeded = false, AgentPreset = "coding",
            });
            try
            {
                await handle.AppendAsync([Selection("agentPreset", "reviewing") with { Seq = new(0), Time = 2 }]);
            }
            finally
            {
                await handle.CloseAsync();
            }

            var history = await new SessionHistoryReader(ctx).ReadAsync(id);
            Assert.Equal(SessionObservationSource.Persisted, history.Source);
            Assert.Equal("reviewing", Restore(ctx, history).Snapshot.Values["agentPreset"]?.GetValue<string>());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private static UnknownSessionEvent Selection(string key, object? value) =>
        new("agent-preset/selected", new Dictionary<string, object?> { [key] = value });

    private static ProjectionRestoreResult Restore(Context ctx, SessionHistorySnapshot history)
    {
        var registry = new SessionProjectionRegistry(ctx);
        _ = registry.Register(AgentPresetProjectionUnit.Instance, ctx);
        return registry.Restore(ProjectionCheckpoint.Empty, history.Events, SessionLogOffset.Zero,
            history.Header, history.InheritedEventCount);
    }

    internal sealed class CatalogFormat : IJsonlGenerationFormatAdapter
    {
        public int CurrentVersion => (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;
        public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
            ChildrenCatalog.Create([]).CreateRestore(header,
                new(SessionFormatRecovery.Recoverable, SessionFormatValidation.Transformed));
        public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);
        public SessionJsonValue EncodeEvent(SessionFormatEvent entry) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(entry);
    }
}
