namespace Dsh.Session;

/// <summary>模型声明的一种推理强度。</summary>
public sealed record SessionTitleReasoningEffort(string Id);

/// <summary>标题调用需要看到的模型推理能力。</summary>
public sealed record SessionTitleModelReasoning(
    IReadOnlyList<SessionTitleReasoningEffort> Efforts);

/// <summary>标题调用需要看到的模型信息。</summary>
public sealed record SessionTitleModelInfo(SessionTitleModelReasoning? Reasoning);

/// <summary>first-prompt provider 的提示词、推理选择与请求边界。</summary>
public static class SessionTitleFirstPromptPolicy
{
    /// <summary>上游逐字系统提示：两个目标分别落在非 CJK 词数和 CJK 字符数上。</summary>
    public static string SystemPrompt(SessionTitleFirstPromptConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return string.Join('\n',
            "Create a concise title for an AI coding-assistant session from the supplied human messages.",
            "Return only the title on one line, **in plain text of natural language**, with no quotes, prefix, explanation, Markdown, XML, or terminal control codes. No code is allowed.",
            "Use the language of the messages.",
            $"Aim for about {config.TargetWords} words in non-CJK languages or {config.TargetCjkCharacters} CJK characters.",
            "If the messages give little to name, still return a short best-effort title, such as Greeting, instead of explaining.");
    }

    /// <summary>标题调用选路由声明的最弱推理强度；没有声明则不覆盖。</summary>
    public static string? SelectReasoningEffort(SessionTitleModelInfo model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.Reasoning?.Efforts.FirstOrDefault()?.Id;
    }

    /// <summary>first-prompt provider 只接受一条已选中的人类消息。</summary>
    public static SessionTitleUserMessage RequireFirstMessage(IReadOnlyList<SessionTitleUserMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
            throw new InvalidOperationException("first-prompt title provider requires one human message");
        return messages[0];
    }
}
