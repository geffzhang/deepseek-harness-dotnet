namespace Dsh.SystemPrompt;

using Dsh.Ai;
using Dsh.Session;

/// <summary>Session 已接受的旧版带值提示词段落。</summary>
public sealed record LegacyPromptState(string? Source, string? Web)
{
    /// <summary>初始状态：尚未接受任何段落。</summary>
    public static LegacyPromptState Empty { get; } = new(null, null);
}

/// <summary>harness-dev-context 对旧版系统提示词段落的纯投影规则。</summary>
public static class HarnessDevContextRules
{
    /// <summary>旧版 implementation-checkout 段落的固定前缀。</summary>
    public const string LegacySourcePrefix = "The DeepSeek Harness implementation checkout is at ";

    /// <summary>旧版 implementation-checkout 段落的固定后缀。</summary>
    public const string LegacySourceSuffix = ". The checkout location and current working directory are separate values and may differ; "
        + "never infer the working directory from this path. Use pwd to determine the current working directory. "
        + "Use this checkout only to inspect or extend DSH itself.";

    /// <summary>旧版 Web GUI 段落的固定前缀。</summary>
    public const string LegacyWebPrefix = "You are interacting with the user through the DeepSeek Harness Web GUI at ";

    /// <summary>旧版 Web GUI 段落的固定后缀。</summary>
    public const string LegacyWebSuffix = ". When the user refers to \"this page\", \"this GUI\", or \"this app\" without naming another target, they mean this GUI. "
        + "The browser provides no implicit DOM, route, or screenshot context. "
        + "The client-plugin HMR receiver is active, but client-plugin changes reload without a refresh only while "
        + "`pnpm run dev:web` is also running from this same checkout to rebuild their bundles; verify that watcher before promising automatic updates. "
        + "Every other change — the apps/web shell and plain packages — requires rebuilding the affected Web artifacts and verifying this existing URL after a page refresh. "
        + "Starting another server does not update this GUI. "
        + "The apps/web Vite entry builds the shell but is not a standalone application because only dsh web injects window.__DSH_BOOT__. "
        + "Do not start a replacement server unless the user asks; if one is needed, use a managed background job and verify its exact URL.";

    /// <summary>取前缀与后缀之间的单行完整段落；缺失或跨行返回 null。</summary>
    public static string? LegacyParagraph(string prompt, string prefix, string suffix)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(suffix);

        var start = prompt.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0) return null;
        var end = prompt.IndexOf(suffix, start + prefix.Length, StringComparison.Ordinal);
        if (end < 0) return null;
        var paragraph = prompt[start..(end + suffix.Length)];
        return paragraph.Contains('\n') ? null : paragraph;
    }

    /// <summary>只接受单块非空文本的系统消息作为新的提示词版本。</summary>
    public static LegacyPromptState Fold(LegacyPromptState state, SessionEvent @event)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(@event);

        if (@event is not SystemMessageEvent system) return state;
        var content = system.Message.Content;
        if (content.Count != 1
            || content[0] is not TextBlock block
            || block.Text.Length == 0)
        {
            return state;
        }

        var source = LegacyParagraph(block.Text, LegacySourcePrefix, LegacySourceSuffix);
        var web = LegacyParagraph(block.Text, LegacyWebPrefix, LegacyWebSuffix);
        return source == state.Source && web == state.Web
            ? state
            : new LegacyPromptState(source, web);
    }
}
