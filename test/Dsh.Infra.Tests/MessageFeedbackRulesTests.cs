namespace Dsh.Infra.Tests;

public sealed class MessageFeedbackRulesTests
{
    private static MessageFeedbackItem Item(string id = "m1", string version = "11111111-1111-1111-1111-111111111111", long created = 10, long updated = 20) =>
        new(id, "positive", "good", "task-result", version, created, updated);

    [Fact]
    public void T553NotePolicyCountsUtf8BytesAndRejectsBlank()
    {
        MessageFeedbackRules.ValidateMaxNoteBytes(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => MessageFeedbackRules.ValidateMaxNoteBytes(0));

        Assert.True(MessageFeedbackRules.ResolveNote(null, 5).Ok);
        Assert.Equal("note-blank", MessageFeedbackRules.ResolveNote("   ", 5).Code);
        Assert.Equal("note-too-large", MessageFeedbackRules.ResolveNote("你好", 5).Code);
        Assert.Equal(6, MessageFeedbackRules.ResolveNote("你好", 5).ActualBytes);
        Assert.Equal("你好", MessageFeedbackRules.ResolveNote("你好", 6).Note);
    }

    [Fact]
    public void T554LogFoldFiltersSessionsAndLastWriteWins()
    {
        var other = Item("m2", "22222222-2222-2222-2222-222222222222");
        var events = new[]
        {
            new FeedbackLogEntry("put", "s1", Item(), ""),
            new FeedbackLogEntry("put", "s2", other, ""),
            new FeedbackLogEntry("delete", "s2", null, "m2"),
            new FeedbackLogEntry("put", "s2", Item("m3", "66666666-6666-6666-6666-666666666666"), ""),
            new FeedbackLogEntry("delete", "s2", null, "m1"),
        };
        var items = MessageFeedbackRules.CurrentItems("s1", events);
        Assert.Single(items);
        Assert.Equal("m1", items[0].MessageId);

        var empty = MessageFeedbackRules.CurrentItems("s1",
        [
            new FeedbackLogEntry("put", "s1", Item(), ""),
            new FeedbackLogEntry("delete", "s1", null, "m1"),
        ]);
        Assert.Empty(empty);

        Assert.Throws<ArgumentException>(() => MessageFeedbackRules.CurrentItems("s1",
            [new FeedbackLogEntry("put", "s1", Item(created: 30, updated: 20), "")]));
    }

    [Fact]
    public void T555VersionConflictAndNoOpAreDistinct()
    {
        var existing = Item();
        Assert.Null(MessageFeedbackRules.VersionConflict(existing.Version, existing));
        Assert.Same(existing, MessageFeedbackRules.VersionConflict("stale", existing));
        Assert.Null(MessageFeedbackRules.VersionConflict(null, null));

        Assert.True(MessageFeedbackRules.IsNoOp(existing, "positive", "good", "task-result"));
        Assert.False(MessageFeedbackRules.IsNoOp(existing, "negative", "good", "task-result"));
        Assert.False(MessageFeedbackRules.IsNoOp(null, "positive", "good", "task-result"));
    }

    [Fact]
    public void T556UpdatedItemKeepsOriginAndMonotonicTime()
    {
        var existing = Item();
        var updated = MessageFeedbackRules.BuildItem(
            existing, "m1", "negative", "bad", "other", "33333333-3333-3333-3333-333333333333", 15);
        Assert.Equal(10, updated.CreatedAt);
        Assert.Equal(20, updated.UpdatedAt);
        Assert.Equal("other", updated.Category);

        var later = MessageFeedbackRules.BuildItem(
            existing, "m1", "negative", null, null, "44444444-4444-4444-4444-444444444444", 99);
        Assert.Equal(10, later.CreatedAt);
        Assert.Equal(99, later.UpdatedAt);

        var created = MessageFeedbackRules.BuildItem(
            null, "m1", "positive", null, null, "55555555-5555-5555-5555-555555555555", 42);
        Assert.Equal(42, created.CreatedAt);
        Assert.Equal(42, created.UpdatedAt);
    }
}
