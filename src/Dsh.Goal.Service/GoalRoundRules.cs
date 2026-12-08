namespace Dsh.Goal.Service;

using System.Text;
using Dsh.Ai;
using Dsh.Goal.Domain;

/// <summary>goal-round-driver 的提示渲染与回合身份纯规则。</summary>
public static class GoalRoundRules
{
    /// <summary>渲染写进会话历史的一条续跑提示。</summary>
    public static IReadOnlyList<GoalRoundPromptBlock> RenderPrompt(GoalView goal, int round)
    {
        ArgumentNullException.ThrowIfNull(goal);
        var objective = QuoteObjective(goal.Objective);
        var text = "<goal_round>\n"
            + $"Objective: {objective}\n"
            + $"Round: {round}/{goal.MaxGoalRounds}\n\n"
            + "Continue working toward the objective in this same session. Treat the current workspace, "
            + "tool results, and durable session state as authoritative; inspect them instead of assuming "
            + "earlier narration is still current. Make concrete progress and verify the result. Before "
            + "claiming completion, gather evidence that the whole objective is achieved, read the current "
            + "goal, and mark it complete. If work remains, leave the goal active for the next round. Follow "
            + "the configured goal-tool policy before reporting a blocker.\n"
            + "</goal_round>";
        return [new GoalRoundPromptBlock("text", text)];
    }

    /// <summary>只有 kind=goal 且 round 为正数才是自动续跑消息。</summary>
    public static bool IsGoalRoundSource(MessageSource? source) =>
        source is GoalRoundSource { Round: > 0 };

    /// <summary>来源必须与预留身份逐项相同。</summary>
    public static bool SameRound(GoalRoundSource source, GoalRoundIdentity identity) =>
        source.GoalId == identity.GoalId
        && source.Revision == identity.Revision
        && source.Round == identity.Round;

    /// <summary>排队记录必须与预留身份和完整内容都相同。</summary>
    public static bool SameQueued(
        IReadOnlyList<string> content,
        MessageSource? source,
        GoalRoundAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(attempt);
        return source is GoalRoundSource typed
            && IsGoalRoundSource(typed)
            && SameRound(typed, attempt.Identity)
            && content.SequenceEqual(attempt.Content, StringComparer.Ordinal);
    }

    /// <summary>当前目标的精确引用。</summary>
    public static GoalRef GoalRefOf(GoalView goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        return new GoalRef(goal.Id, goal.Revision);
    }

    /// <summary>日志用的可读异常值。</summary>
    public static string RenderThrown(object? value) =>
        value is Exception error ? error.Message : value?.ToString() ?? string.Empty;

    // AOT-safe JSON string quoting: JSON.stringify 的转义集合，不用反射序列化。
    private static string QuoteObjective(string text)
    {
        var builder = new StringBuilder(text.Length + 2).Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (c < 0x20) builder.Append("\\u").Append(((int)c).ToString("x4"));
                    else builder.Append(c);
                    break;
            }
        }
        return builder.Append('"').ToString();
    }
}

/// <summary>一条模型可见提示块。</summary>
public sealed record GoalRoundPromptBlock(string Type, string Text);

/// <summary>预留的精确回合身份。</summary>
public sealed record GoalRoundIdentity(GoalId GoalId, int Revision, int Round);

/// <summary>一条排队/认领/准入的回合记录。</summary>
public sealed record GoalRoundAttempt(GoalRoundIdentity Identity, IReadOnlyList<string> Content);
