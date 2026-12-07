namespace Dsh.Session;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>一次标题模型调用的块。</summary>
public abstract record SessionTitleLlmBlock;

/// <summary>模型返回的文本块。</summary>
public sealed record SessionTitleTextLlmBlock(string Text) : SessionTitleLlmBlock;

/// <summary>模型返回的工具调用块；标题输出不接受。</summary>
public sealed record SessionTitleToolCallLlmBlock : SessionTitleLlmBlock;

/// <summary>标题 LLM 的终态与块。</summary>
public sealed record SessionTitleLlmResponse(
    string FinishKind,
    IReadOnlyList<SessionTitleLlmBlock> Blocks);

/// <summary>first-prompt 标题 provider 的纯规则：输入框架、输出行提取与响应准入。</summary>
public static class SessionTitleFirstPromptRules
{
    private static readonly Regex EmphasisWrapper = new(
        @"^(\*{1,3})(\S(?:.*\S)?)\1$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>把选中的人类消息按上游 JSON.stringify 的形状放进输入提示。</summary>
    public static string FrameMessages(IReadOnlyList<SessionTitleUserMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Indented = false,
        }))
        {
            writer.WriteStartArray();
            foreach (var message in messages)
            {
                writer.WriteStartObject();
                writer.WriteNumber("seq", message.Seq.Value);
                writer.WriteString("text", message.Text);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        var json = System.Text.Encoding.UTF8.GetString(buffer.ToArray())
            .Replace("\\u2028", "\u2028", StringComparison.Ordinal)
            .Replace("\\u2029", "\u2029", StringComparison.Ordinal);
        return $"Generate the session title from this JSON array of human messages:\n{json}";
    }

    /// <summary>取第一条非空且去空白后的行，剥掉整行同号星号强调。</summary>
    public static string TitleFromOutput(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var line = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .FirstOrDefault(item => item.Length > 0) ?? "";
        var match = EmphasisWrapper.Match(line);
        if (!match.Success) return line;
        var marker = match.Groups[1].Value;
        var inner = match.Groups[2].Value;
        return inner.Contains(marker, StringComparison.Ordinal) ? line : inner;
    }

    /// <summary>只接受 stop 且只含文本块的响应；文本拼成一行后仍按标题规范化。</summary>
    public static string TitleFromResponse(SessionTitleLlmResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.FinishKind == "tool-calls")
            throw new InvalidOperationException("session-title-llm: title output must contain text only");
        if (response.FinishKind == "max-tokens")
            throw new InvalidOperationException("session-title-llm: title output reached maxOutputTokens");
        if (response.FinishKind != "stop")
            throw new InvalidOperationException("session-title-llm: unsupported finish kind");
        if (response.Blocks.Any(block => block is SessionTitleToolCallLlmBlock))
            throw new InvalidOperationException("session-title-llm: title output must contain text only");

        var text = string.Join(' ', response.Blocks
            .OfType<SessionTitleTextLlmBlock>()
            .Select(block => block.Text));
        var title = SessionTitleText.Normalize(TitleFromOutput(text), int.MaxValue);
        if (title.Length == 0)
            throw new InvalidOperationException("session-title-llm: title model produced no text");
        return title;
    }
}
