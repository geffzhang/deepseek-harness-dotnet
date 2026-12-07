namespace Dsh.Infra;

/// <summary>todo_write 的一项。</summary>
public sealed record TodoItem(string Content, string Status);

/// <summary>todo_write 的输出计数。</summary>
public sealed record TodoCounts(int Pending, int InProgress, int Completed);

/// <summary>todo_write 的列表规范化、描述、投影与输出纯规则。</summary>
public static class TodoToolRules
{
    private const string DescriptionHead =
        "Record and update a task list to plan multi-step work and show progress; skip it for trivial "
        + "single-step tasks. Add one todo per concrete step before you start. ";

    private const string DescriptionParallel =
        "While work remains, keep the todos being worked on `in_progress`, several only when work runs in parallel. ";

    private const string DescriptionSingle =
        "While work remains, keep exactly one todo `in_progress`. ";

    private const string DescriptionTail = "Mark each todo `completed` as soon as it is done.";

    /// <summary>按部署策略拼出模型看到的完整描述。</summary>
    public static string Describe(bool allowParallel) => DescriptionHead
        + (allowParallel ? DescriptionParallel : DescriptionSingle)
        + DescriptionTail;

    /// <summary>把模型参数规范成整表快照；状态枚举已由参数 schema 保证。</summary>
    public static IReadOnlyList<TodoItem> ToTodoList(
        IReadOnlyList<TodoItem> raw,
        bool allowParallel)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var todos = new List<TodoItem>(raw.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var active = 0;
        foreach (var item in raw)
        {
            var content = item.Content.Trim();
            if (content.Length == 0)
            {
                throw new ArgumentException("invalid todo: `content` must be a non-empty string");
            }
            if (!seen.Add(content))
            {
                throw new ArgumentException($"invalid todos: duplicate content \"{content}\"");
            }
            if (item.Status == "in_progress") active += 1;
            todos.Add(new TodoItem(content, item.Status));
        }
        if (!allowParallel && active > 1)
        {
            throw new ArgumentException(
                $"invalid todos: at most one task may be in_progress (got {active})");
        }
        return todos;
    }

    /// <summary>整表快照的 last-write-wins 折叠；下一回合开始清空，回合结束保留。</summary>
    public static IReadOnlyList<TodoItem>? Fold(
        IReadOnlyList<TodoItem>? state,
        string eventType,
        IReadOnlyList<TodoItem>? writtenTodos) => eventType switch
    {
        "todo/write" => writtenTodos,
        "turn/start" => null,
        _ => state,
    };

    /// <summary>按三种状态计数。</summary>
    public static TodoCounts Count(IReadOnlyList<TodoItem> todos)
    {
        ArgumentNullException.ThrowIfNull(todos);
        return new TodoCounts(
            todos.Count(item => item.Status == "pending"),
            todos.Count(item => item.Status == "in_progress"),
            todos.Count(item => item.Status == "completed"));
    }

    /// <summary>工具输出的可读文本。</summary>
    public static string Render(TodoCounts counts) =>
        $"Updated todo list: {counts.Pending} pending, {counts.InProgress} in progress, {counts.Completed} completed.";
}
