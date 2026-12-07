namespace Dsh.Session.Tests;

using System.Text.Json.Nodes;

public sealed class SessionTitleRenameTests
{
    private static SessionTitleBudgets Budgets(int maxBytes = 256) => new(8, 64, maxBytes);

    [Fact]
    public void T437RenameIsNormalizedAndAttributedToTheUser()
    {
        var data = SessionTitleRename.Create("  Hand\tpicked   name  ", Budgets());

        Assert.Equal("Hand picked name", data.Title);
        Assert.Empty(data.MessageSeqs);
        Assert.IsType<SessionTitleSource.User>(data.Source);
    }

    [Fact]
    public void T438ATitleWithoutVisibleCharactersIsRejected()
    {
        var error = Assert.Throws<SessionTitleInvalidException>(
            () => SessionTitleRename.Create("   \t\n ", Budgets()));

        Assert.Contains("visible characters", error.Message);
    }

    [Fact]
    public void T439RenameHonorsTheAcceptedTitleByteCap()
    {
        Assert.Equal("a", SessionTitleRename.Create("a😀b", Budgets(4)).Title);
        Assert.Equal("a😀", SessionTitleRename.Create("a😀b", Budgets(5)).Title);
    }

    [Fact]
    public void T440FoldRoundTripsTheUserSource()
    {
        var data = SessionTitleRename.Create("Picked", Budgets());
        var events = new[]
        {
            new JsonObject
            {
                ["type"] = "session/title",
                ["seq"] = JsonValue.Create(3d),
                ["time"] = 30L,
                ["data"] = new JsonObject
                {
                    ["title"] = data.Title,
                    ["messageSeqs"] = new JsonArray(),
                    ["source"] = new JsonObject { ["kind"] = "user" },
                },
            },
        };

        var folded = SessionTitleFold.Fold(events);
        Assert.NotNull(folded);
        Assert.Equal("Picked", folded.Title);
        Assert.IsType<SessionTitleSource.User>(folded.Source);
    }
}
