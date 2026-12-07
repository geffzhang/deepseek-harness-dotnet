namespace Dsh.Infra.Tests;

public sealed class TodoToolRulesTests
{
    [Fact]
    public void T525DescriptionOnlyChangesTheActiveStatusClause()
    {
        var single = TodoToolRules.Describe(false);
        var parallel = TodoToolRules.Describe(true);

        Assert.StartsWith(
            "Record and update a task list to plan multi-step work and show progress; skip it for trivial single-step tasks. Add one todo per concrete step before you start. ",
            single);
        Assert.EndsWith("Mark each todo `completed` as soon as it is done.", single);
        Assert.Contains("keep exactly one todo `in_progress`.", single);
        Assert.Contains("several only when work runs in parallel.", parallel);
        Assert.DoesNotContain("exactly one", parallel);
    }

    [Fact]
    public void T526TodoListTrimsContentAndRejectsEmptyDuplicateOrParallel()
    {
        var canonical = TodoToolRules.ToTodoList(
        [
            new TodoItem("  first  ", "pending"),
            new TodoItem("second", "in_progress"),
        ], false);
        Assert.Equal([new TodoItem("first", "pending"), new TodoItem("second", "in_progress")], canonical);

        Assert.Throws<ArgumentException>(() => TodoToolRules.ToTodoList(
            [new TodoItem("   ", "pending")], false));
        Assert.Throws<ArgumentException>(() => TodoToolRules.ToTodoList(
            [new TodoItem("same", "pending"), new TodoItem(" same ", "completed")], false));
        Assert.Throws<ArgumentException>(() => TodoToolRules.ToTodoList(
            [new TodoItem("a", "in_progress"), new TodoItem("b", "in_progress")], false));
        Assert.Equal(2, TodoToolRules.ToTodoList(
            [new TodoItem("a", "in_progress"), new TodoItem("b", "in_progress")], true).Count);
    }

    [Fact]
    public void T527ProjectionIsLastWriteWinsAndClearsOnlyOnTurnStart()
    {
        var first = new[] { new TodoItem("a", "pending") };
        var second = new[] { new TodoItem("b", "completed") };

        Assert.Null(TodoToolRules.Fold(null, "turn/start", first));
        Assert.Same(first, TodoToolRules.Fold(null, "todo/write", first));
        Assert.Same(second, TodoToolRules.Fold(first, "todo/write", second));
        Assert.Same(second, TodoToolRules.Fold(second, "turn/end", null));
        Assert.Same(second, TodoToolRules.Fold(second, "user/message", null));
    }

    [Fact]
    public void T528CountsAndRenderedOutputAreStable()
    {
        var counts = TodoToolRules.Count([
            new TodoItem("a", "pending"),
            new TodoItem("b", "in_progress"),
            new TodoItem("c", "completed"),
            new TodoItem("d", "pending"),
        ]);

        Assert.Equal(new TodoCounts(2, 1, 1), counts);
        Assert.Equal(
            "Updated todo list: 2 pending, 1 in progress, 1 completed.",
            TodoToolRules.Render(counts));
    }
}
