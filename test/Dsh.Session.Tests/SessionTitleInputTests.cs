namespace Dsh.Session.Tests;

using System.Text.Json.Nodes;

/// <summary>上游 <c>titleInput</c> 有界聚合的纯折叠与 checkpoint 形状判据。</summary>
public sealed class SessionTitleInputTests
{
    private static JsonObject Message(long seq, string text, string kind = "user") => new()
    {
        ["type"] = "user/message",
        ["seq"] = JsonValue.Create((double)seq),
        ["data"] = new JsonObject
        {
            ["source"] = new JsonObject { ["kind"] = kind },
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        },
    };

    [Fact]
    public void T425OnlyNonHumanOrBlankMessagesDoNotSeedTheAggregate()
    {
        var events = new[]
        {
            Message(0, "   ", "user"),
            Message(1, "agent note", "model"),
            new JsonObject { ["type"] = "turn/start", ["seq"] = JsonValue.Create(2d) },
        };

        var state = SessionTitleInput.Fold(events);

        Assert.Null(state.First);
        Assert.Equal(0, state.Count);
        Assert.Null(state.LastSeq);
    }

    [Fact]
    public void T426TheAggregateKeepsTheFirstTextAndTheLastSeq()
    {
        var events = new[]
        {
            Message(0, "message 0"),
            Message(1, "message 1"),
            Message(2, "message 2"),
        };

        var state = SessionTitleInput.Fold(events);

        Assert.Equal("message 0", state.First!.Text);
        Assert.Equal(0L, state.First.Seq.Value);
        Assert.Equal(3, state.Count);
        Assert.Equal(2L, state.LastSeq!.Value.Value);
    }

    [Fact]
    public void T427InconsistentCheckpointCountersAreRejected()
    {
        var first = new SessionTitleUserMessage(new SessionSeq(1), "first");
        var invalid = new[]
        {
            new SessionTitleInputState(null, 1, null),
            new SessionTitleInputState(first, 1, null),
            new SessionTitleInputState(first, 0, new SessionSeq(1)),
            new SessionTitleInputState(
                new SessionTitleUserMessage(new SessionSeq(2), "first"), 1, new SessionSeq(1)),
        };

        foreach (var state in invalid)
        {
            var error = Assert.Throws<FormatException>(() => SessionTitleInput.Validate(state));
            Assert.Contains("title input state must pair its count", error.Message);
        }
    }

    [Fact]
    public void T428EmptyAndCoherentCheckpointStatesAreAccepted()
    {
        SessionTitleInput.Validate(SessionTitleInput.Empty);
        SessionTitleInput.Validate(new SessionTitleInputState(
            new SessionTitleUserMessage(new SessionSeq(1), "first"), 3, new SessionSeq(7)));
    }
}
