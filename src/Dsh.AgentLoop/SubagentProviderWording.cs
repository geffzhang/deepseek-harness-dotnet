namespace Dsh.AgentLoop;

/// <summary>
/// 委派工具给模型看的措辞（对齐上游
/// <c>packages/subagent/tool-subagent/src/index.ts</c> 的 <c>providerWording</c>、
/// <c>selectionDescription</c> 与 <c>tool:&lt;toolName&gt;</c> 引导分区）。
/// </summary>
/// <param name="Description">工具级描述。</param>
/// <param name="PromptDescription"><c>prompt</c> 参数描述。</param>
public sealed record SubagentProviderWording(string Description, string PromptDescription)
{
    /// <summary>外部激活均为可续跑子代理，统一告知 <c>send_message</c> 用法。</summary>
    public const string ContinuableSentence =
        " The child reports results with `send_message`; use `send_message` to steer it while running or continue its conversation after it finishes.";

    /// <summary>按「是否继承父会话已完成回合」派生工具与 prompt 描述。</summary>
    /// <remarks>
    /// <b>只说会话内容是否继承，不谈工具、服务、作用域或权限继承。</b>
    /// fork 子代理带着父会话截至最后一个 <c>turn/end</c> 的已完成回合（不含当前进行中的回合），
    /// 因此要求模型「只陈述新增内容」；spawn 子代理完全独立，因此要求 prompt 自包含。
    /// </remarks>
    public static SubagentProviderWording For(bool inheritsParentContext) => inheritsParentContext
        ? new(
            "Delegate a task to a subagent that inherits this conversation: a child agent seeded with all "
            + "completed turns so far (it does not see the current in-flight turn). Use this when the subtask "
            + "builds on this conversation's context — a follow-up analysis, "
            + "a review, a continuation — without consuming this conversation's context for the work itself. "
            + "You receive its result, not its intermediate steps.",
            "The task for the subagent. It already sees this conversation's completed turns, so build on them "
            + "freely and state only what is new.")
        : new(
            "Delegate a self-contained task to a subagent (a separate agent that works in its own context) "
            + "to offload focused, independent work — research, a scoped "
            + "implementation, an analysis — so it does not consume this conversation's context. The subagent "
            + "returns its result, not its intermediate steps.",
            "The complete, self-contained task for the subagent. It does not share this "
            + "conversation's context, so include everything it needs.");

    /// <summary>模型选择开启时追加到工具描述的精确路线说明。</summary>
    /// <param name="hasProviderRouteDefaults">provider 是否自带子代理默认路线。</param>
    /// <param name="inheritsParentContext">是否继承父会话已完成回合。</param>
    public static string SelectionDescription(bool hasProviderRouteDefaults, bool inheritsParentContext) =>
        (hasProviderRouteDefaults
            ? " Child LLM selection is optional. Omit `provider`, `model`, and `reasoning_effort` to use configured child defaults and this provider's route defaults. Supply `provider` and `model` together after using `list_subagent_models` to inspect advertised routes and efforts. Changing the effective route without naming an effort uses the selected model's default effort."
            : " Child LLM selection is optional. Omit `provider`, `model`, and `reasoning_effort` to use configured child defaults and inherit compatible missing values from the parent Agent. Supply `provider` and `model` together after using `list_subagent_models` to inspect advertised routes and efforts. Changing the effective route without naming an effort uses the selected model's default effort.")
        + (inheritsParentContext
            ? " Changing the route can prevent provider-side reuse of the inherited conversation prefix."
            : string.Empty);

    /// <summary>按可见委派工具名（字典序）生成引导分区正文。</summary>
    public static string Guidance(IReadOnlyList<string> visibleToolNames)
    {
        ArgumentNullException.ThrowIfNull(visibleToolNames);
        if (visibleToolNames.Count == 0) return string.Empty;
        var names = string.Join(" or ", visibleToolNames.OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => $"`{name}`"));
        return $"Start independent delegations with {names} together in one assistant message and continue useful work while they run.";
    }
}
