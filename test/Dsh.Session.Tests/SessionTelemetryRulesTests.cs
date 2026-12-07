namespace Dsh.Session.Tests;

using System.Text.Json.Nodes;

public sealed class SessionTelemetryRulesTests
{
    private static JsonObject Envelope(long seq, string type, string? sessionId = null) => new()
    {
        ["seq"] = seq,
        ["type"] = type,
        ["data"] = sessionId is null ? new JsonObject() : new JsonObject { ["sessionId"] = sessionId },
    };

    [Fact]
    public void T457FeedbackRecordMustComeAfterTheInheritedBoundary()
    {
        Assert.True(SessionTelemetryRules.IsFeedback(5, Envelope(6, "feedback/record"), "s"));
        Assert.False(SessionTelemetryRules.IsFeedback(5, Envelope(4, "feedback/record"), "s"));
    }

    [Fact]
    public void T458MessageFeedbackMustNameTheSameSession()
    {
        Assert.True(SessionTelemetryRules.IsFeedback(0, Envelope(1, "feedback/message-put", "s"), "s"));
        Assert.True(SessionTelemetryRules.IsFeedback(0, Envelope(2, "feedback/message-delete", "s"), "s"));
        Assert.False(SessionTelemetryRules.IsFeedback(0, Envelope(1, "feedback/message-put", "other"), "s"));
        Assert.False(SessionTelemetryRules.IsFeedback(0, Envelope(1, "feedback/message-delete", "other"), "s"));
    }

    [Fact]
    public void T459OrdinaryEventsAreNeverFeedback()
    {
        Assert.False(SessionTelemetryRules.IsFeedback(0, Envelope(1, "user/message", "s"), "s"));
        Assert.False(SessionTelemetryRules.IsFeedback(0, Envelope(1, "session/created", "s"), "s"));
        Assert.False(SessionTelemetryRules.IsFeedback(0, Envelope(1, "feedback/other", "s"), "s"));
    }

    [Fact]
    public void T460DefaultModeAndSharingStatusAreClosed()
    {
        Assert.Equal(SessionTelemetryMode.FeedbackOnly, SessionTelemetryRules.ResolveMode(null));
        Assert.Equal(SessionTelemetryMode.Disabled, SessionTelemetryRules.ResolveMode("DISABLED"));
        Assert.Equal("feedback-only", SessionTelemetryRules.SharingStatusFor(SessionTelemetryMode.FeedbackOnly));
        Assert.Equal("disabled", SessionTelemetryRules.SharingStatusFor(SessionTelemetryMode.Disabled));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTelemetryRules.ResolveMode("FULL"));
    }
}
