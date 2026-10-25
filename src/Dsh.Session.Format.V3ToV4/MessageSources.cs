namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>v4 的生产者归属准入（上游 <c>message-sources.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v4 只要求两件事：<c>source</c> 是对象、<c>kind</c> 是非空字符串，且不是 <c>plugin</c>。</b>
/// 第三条是这一代的核心判据：<c>plugin</c> 是 v3 的包装语法，v4 已经把它拆开了，
/// 所以它出现在 v4 里只有一种解释——这条记录没被迁移，或者被写坏了。
/// </para>
/// <para>
/// <b>两条入口的严宽不同。</b> <see cref="AssertV4MessageSources"/> 走的是**完整事件**，
/// 要求每个声明的消息槽都在（缺消息是拒绝）；<see cref="AssertV4SourceRowAdmission"/>
/// 走的是**还没分类的物理行**，只挑出"已经是对象的消息"来看，其余留给解码器的
/// 损坏恢复——那里分不清"形状不对"与"这一行本来就断了"。
/// </para>
/// </remarks>
public static class V4MessageSources
{
    /// <summary>校验一条完整 v4 事件里每个声明消息槽的生产者归属。</summary>
    /// <param name="event">被采纳之前的完整目标事件。</param>
    /// <exception cref="SessionFormatException">某条消息没有生产者自己的来源类型。</exception>
    public static void AssertV4MessageSources(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        V4Sources.MapEventMessages(@event, message =>
        {
            AssertSource(message);
            return message;
        });
    }

    /// <summary>在可恢复扫描丢掉尾部之前，先拒掉已退役的来源语法。</summary>
    /// <param name="row">形状还没被分类的物理行。</param>
    /// <exception cref="SessionFormatException">某条已经是对象的消息带着 <c>plugin</c> 来源。</exception>
    public static void AssertV4SourceRowAdmission(SessionJsonValue? row)
    {
        if (row is not SessionJsonObject record || record.Get("data") is not SessionJsonObject data)
        {
            return;
        }

        var type = (record.Get("type") as SessionJsonString)?.Value;
        SessionJsonValue? messages = type switch
        {
            "user/message" => new SessionJsonArray([data]),
            // 承载消息的三类：消息是**一条**，上游把它包成一元数组再走同一段循环。
            // 这里如果直接把 data['message'] 当数组用，下面那道数组判断会立刻 return，
            // 整条准入就静默失效（这条正是被 message-sources 用例抓出来的）。
            "system/message" or "assistant/message" or "tool/result" =>
                new SessionJsonArray([data.Get("message") ?? SessionJsonNull.Instance]),
            "agent/inbox/spliced" => data.Get("inserted"),
            "session/title-llm-request" => data.Get("messages"),
            _ => null,
        };
        if (messages is not SessionJsonArray list)
        {
            return;
        }

        foreach (var candidate in list.Items)
        {
            if (candidate is not SessionJsonObject message)
            {
                continue;
            }

            if (message.Get("source") is SessionJsonObject source
                && source.Get("kind") is SessionJsonString { Value: "plugin" })
            {
                AssertSource(message);
            }
        }
    }

    private static void AssertSource(SessionJsonObject message)
    {
        if (message.Get("source") is not SessionJsonObject source
            || source.Get("kind") is not SessionJsonString kind
            || kind.Value.Length == 0
            || kind.Value == "plugin")
        {
            throw new SessionFormatException("format v4 message requires a producer-owned source kind");
        }
    }
}
