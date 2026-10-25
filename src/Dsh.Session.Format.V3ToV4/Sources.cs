namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>已发布 v3 的插件来源改写，以及"声明的消息槽"遍历（上游 <c>sources.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v3 把生产者身份塞在 <c>source.kind = 'plugin'</c> + <c>source.plugin = '名字'</c> 里。</b>
/// v4 要求 <c>source.kind</c> 直接就是生产者自己的名字。于是这一代要回答的问题是
/// "这个旧插件名现在叫什么"，而答案分三类：改名、同名、以及"不认识，于是进命名空间"。
/// </para>
/// <para>
/// <b>同一份名字表里有一个按角色分叉的例外。</b> <c>@deepseek-ai/dsh-system-prompt</c>
/// 在 <c>system</c> 角色下叫 <c>system-prompt</c>，在别的角色下叫 <c>runtime-context</c>
/// ——同一个插件既写系统提示词也写运行时上下文，两种身份不能混。
/// </para>
/// <para>
/// <b><see cref="MapEventMessages"/> 只走"声明的"消息槽。</b> 上游的注释强调 only：
/// <c>tool/call</c> 的 <c>arguments</c>、<c>request/header</c> 的 <c>parameters</c>、
/// <c>assistant/*</c> 的 <c>replayState</c> 都可能**长得像**消息，但它们不是消息槽，
/// 里面的 <c>source</c> 是历史载荷的一部分，不能改写。这条规则在 v4 的每一道校验里
/// 都复用了同一个遍历器——所以它必须只认那张表。
/// </para>
/// </remarks>
public static class V4Sources
{
    /// <summary>旧插件名 → 现在的生产者名。</summary>
    private static readonly Dictionary<string, string> RenamedProducers = new(StringComparer.Ordinal)
    {
        ["compact"] = "compact-checkpoint",
        ["tools-code-mode"] = "ptc-mode",
        ["tools-ptc"] = "ptc-mode",
        ["dsh-compaction-basic"] = "compact-basic",
        ["@deepseek-ai/dsh-system-prompt"] = "runtime-context",
    };

    /// <summary>旧插件名 → 与现在同名的一等生产者。</summary>
    private static readonly HashSet<string> ReleasedSameNameProducers = new(StringComparer.Ordinal)
    {
        "agent-instructions", "session-reference", "team-message", "goal",
        "skill-invocation", "skill-catalog", "coordinator", "subagent-report",
        "subagent-settled", "webhook", "agent-message", "model-selection",
        "plan-mode", "time-context", "tmux-context", "user-approval",
        "repeat-tool-reminder", "tool-cordis", "cordis-host-runner", "tool-goal",
        "tool-jobs", "hooks-codex", "hooks-claude-code", "schedule",
        "dsh-session-title-llm",
    };

    /// <summary>遍历一条事件里**声明过的**消息槽。</summary>
    /// <param name="event">源事件或目标事件。</param>
    /// <param name="transform">消息变换；返回同一实例表示没改。</param>
    /// <returns>共享所有未改动载荷的事件。</returns>
    /// <exception cref="SessionFormatException">声明的槽形状不对。</exception>
    public static SessionFormatEvent MapEventMessages(
        SessionFormatEvent @event,
        Func<SessionJsonObject, SessionJsonObject> transform)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(transform);
        if (@event.Data is not SessionJsonObject data)
        {
            return @event;
        }

        if (@event.Type == "user/message")
        {
            var message = transform(data);
            return ReferenceEquals(message, data) ? @event : @event.WithData(message);
        }

        if (@event.Type is "developer/message" or "system/message" or "assistant/message" or "tool/result")
        {
            var carried = data.Get("message") as SessionJsonObject
                ?? throw new SessionFormatException(@event.Type + " requires a message");
            var message = transform(carried);
            return ReferenceEquals(message, carried) ? @event : @event.WithData(data.With("message", message));
        }

        var key = @event.Type == "agent/inbox/spliced" ? "inserted"
            : @event.Type == "session/title-llm-request" ? "messages"
            : null;
        if (key is null)
        {
            return @event;
        }

        if (data.Get(key) is not SessionJsonArray messages)
        {
            throw new SessionFormatException(@event.Type + " requires message array");
        }

        var mapped = new List<SessionJsonValue>(messages.Items.Count);
        var changed = false;
        for (var index = 0; index < messages.Items.Count; index++)
        {
            if (messages.Items[index] is not SessionJsonObject message)
            {
                throw new SessionFormatException(@event.Type + " requires message objects");
            }

            var result = transform(message);
            changed |= !ReferenceEquals(result, messages.Items[index]);
            mapped.Add(result);
        }

        return changed ? @event.WithData(data.With(key, new SessionJsonArray(mapped))) : @event;
    }

    /// <summary>把一个旧插件来源提升成当前生产者自己的形状。</summary>
    /// <param name="source"><c>kind</c> 为 <c>plugin</c> 的来源。</param>
    /// <param name="seq">诊断用的序号。</param>
    /// <param name="role">承载消息的角色（有一个改名要看它）。</param>
    /// <returns>换过 <c>kind</c> 且去掉 <c>plugin</c> 的副本。</returns>
    /// <exception cref="SessionFormatException"><c>plugin</c> 不是字符串。</exception>
    public static SessionJsonObject RewritePluginSource(
        SessionJsonObject source,
        long seq,
        SessionJsonValue? role)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Get("plugin") is not SessionJsonString plugin)
        {
            throw new SessionFormatException(
                $"plugin source at seq {seq} is not canonical: plugin requires a string");
        }

        var kind = ProducerKind(plugin.Value, role);
        if (source.Count == 2)
        {
            return new SessionJsonObject([new("kind", new SessionJsonString(kind))]);
        }

        var entries = new List<KeyValuePair<string, SessionJsonValue>>(source.Count - 1);
        foreach (var (key, value) in source.Entries)
        {
            if (key == "plugin")
            {
                continue;
            }

            entries.Add(new(key, key == "kind" ? new SessionJsonString(kind) : value));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>改写 v3 的消息来源：插件包装要拆，已经是生产者自己的身份原样保留。</summary>
    /// <param name="source">解出来的 v3 消息来源。</param>
    /// <param name="seq">诊断用的序号。</param>
    /// <param name="role">承载消息的角色。</param>
    /// <returns>改写后的来源；不需要改写时返回同一实例。</returns>
    /// <exception cref="SessionFormatException"><c>kind</c> 不是非空字符串。</exception>
    public static SessionJsonObject RewriteV3MessageSource(
        SessionJsonObject source,
        long seq,
        SessionJsonValue? role)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Get("kind") is not SessionJsonString kind || kind.Value.Length == 0)
        {
            throw new SessionFormatException($"message source at seq {seq} requires a nonempty kind");
        }

        return kind.Value == "plugin" ? RewritePluginSource(source, seq, role) : source;
    }

    /// <summary>一个旧插件名现在对应的生产者名。</summary>
    /// <param name="plugin">旧插件名。</param>
    /// <param name="role">承载消息的角色。</param>
    /// <returns>生产者名。</returns>
    private static string ProducerKind(string plugin, SessionJsonValue? role)
    {
        if (plugin == "@deepseek-ai/dsh-system-prompt" && role is SessionJsonString { Value: "system" })
        {
            return "system-prompt";
        }

        if (RenamedProducers.TryGetValue(plugin, out var renamed))
        {
            return renamed;
        }

        if (ReleasedSameNameProducers.Contains(plugin))
        {
            return plugin;
        }

        return "plugin:" + plugin;
    }
}
