namespace Dsh.Session.Tests;

using System.Text.Json.Nodes;

public sealed class SessionTitleCheckpointTests
{
    private static JsonObject Row(int version, JsonNode? value) => new()
    {
        ["ver"] = version,
        ["seq"] = JsonValue.Create(8d),
        ["val"] = value,
    };

    [Fact]
    public void T441ReadsTheVersionOneStringCheckpoint()
    {
        Assert.True(SessionTitleCheckpoint.TryReadTitle(Row(1, JsonValue.Create("Cached title")), out var title));
        Assert.Equal("Cached title", title);
        Assert.Equal("Cached title", SessionTitleCheckpoint.View(title)!.GetValue<string>());
    }

    [Fact]
    public void T442ANullCheckpointValueViewsAsNull()
    {
        Assert.True(SessionTitleCheckpoint.TryReadTitle(Row(1, null), out var title));
        Assert.Null(title);
        Assert.Null(SessionTitleCheckpoint.View(title));
    }

    [Fact]
    public void T443EmptyStringsAndForeignVersionsAreSkipped()
    {
        Assert.False(SessionTitleCheckpoint.TryReadTitle(Row(1, JsonValue.Create("")), out _));
        Assert.False(SessionTitleCheckpoint.TryReadTitle(Row(2, JsonValue.Create("Cached title")), out _));
        Assert.False(SessionTitleCheckpoint.TryReadTitle(new JsonObject { ["ver"] = 1 }, out _));
    }

    [Fact]
    public void T444NonStringValuesAreSkipped()
    {
        Assert.False(SessionTitleCheckpoint.TryReadTitle(Row(1, JsonValue.Create(42)), out _));
        Assert.False(SessionTitleCheckpoint.TryReadTitle(Row(1, new JsonObject()), out _));
        Assert.False(SessionTitleCheckpoint.TryReadTitle(new JsonArray(), out _));
    }
}
