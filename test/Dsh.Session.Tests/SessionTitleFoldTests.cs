namespace Dsh.Session.Tests;

using System.Text.Json.Nodes;

/// <summary>上游 <c>foldSessionTitle</c> 的日志折叠判据。</summary>
public sealed class SessionTitleFoldTests
{
    private static JsonObject Event(long seq, long time, string type, JsonObject data) => new()
    {
        ["type"] = type,
        ["seq"] = JsonValue.Create((double)seq),
        ["time"] = time,
        ["data"] = data,
    };

    private static JsonObject Title(string title, JsonArray seqs, JsonObject source) => new()
    {
        ["title"] = title,
        ["messageSeqs"] = seqs,
        ["source"] = source,
    };

    [Fact]
    public void T421NoTitleEventFoldsToNull()
    {
        var events = new[]
        {
            Event(0, 10, "turn/start", new JsonObject { ["turn"] = 1 }),
            Event(1, 11, "user/message", new JsonObject()),
        };

        Assert.Null(SessionTitleFold.Fold(events));
    }

    [Fact]
    public void T422TheLastTitleWinsWithLogEnvelopeFacts()
    {
        var events = new[]
        {
            Event(0, 10, "session/title", Title("First", [JsonValue.Create(0d)],
                new JsonObject { ["kind"] = "fallback" })),
            Event(1, 11, "user/message", new JsonObject()),
            Event(2, 22, "session/title", Title("Second", [JsonValue.Create(0d), JsonValue.Create(1d)],
                new JsonObject { ["kind"] = "user" })),
        };

        var folded = SessionTitleFold.Fold(events);
        Assert.NotNull(folded);
        var snapshot = folded;

        Assert.Equal("Second", snapshot.Title);
        Assert.Equal([0L, 1L], snapshot.MessageSeqs.Select(seq => seq.Value));
        Assert.Equal(2L, snapshot.EventSeq.Value);
        Assert.Equal(22L, snapshot.UpdatedAt);
        Assert.IsType<SessionTitleSource.User>(snapshot.Source);
    }

    [Fact]
    public void T423ProviderSourceCarriesItsExactModelRoute()
    {
        var events = new[]
        {
            Event(3, 33, "session/title", Title("Provider title", [], new JsonObject
            {
                ["kind"] = "provider",
                ["provider"] = "llm-plugin",
                ["model"] = new JsonObject { ["provider"] = "deepseek", ["model"] = "reasoner" },
            })),
        };

        var folded = SessionTitleFold.Fold(events);
        Assert.NotNull(folded);
        var source = Assert.IsType<SessionTitleSource.Registered>(folded.Source);

        Assert.Equal("llm-plugin", source.Provider);
        Assert.Equal("deepseek", source.Model!.Provider);
        Assert.Equal("reasoner", source.Model!.Model);
    }

    [Fact]
    public void T424TheSnapshotDoesNotAliasTheLogPayload()
    {
        var seqs = new JsonArray(JsonValue.Create(0d));
        var source = new JsonObject { ["kind"] = "fallback" };
        var events = new[] { Event(1, 10, "session/title", Title("Snapshot", seqs, source)) };

        var folded = SessionTitleFold.Fold(events);
        Assert.NotNull(folded);
        var snapshot = folded;
        seqs[0] = JsonValue.Create(9d);
        source["kind"] = "user";

        Assert.Equal(0L, Assert.Single(snapshot.MessageSeqs).Value);
        Assert.IsType<SessionTitleSource.Fallback>(snapshot.Source);
    }
}
