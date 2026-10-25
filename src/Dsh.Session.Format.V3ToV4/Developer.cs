namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>v4 的 developer 消息、工具变更块与延迟加载声明（上游 <c>developer.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v4 新增的不是一个事件，而是一条"角色与类型必须同时出现"的不变式。</b>
/// <c>developer/message</c> 的 <c>message.role</c> 必须是 <c>developer</c>；反过来
/// 任何别的消息槽里出现 <c>role: 'developer'</c> 都要拒收。两侧都查，中间那条缝隙
/// ——"消息写着 developer 但事件不是 developer/message"——才关得上。
/// </para>
/// <para>
/// <b><c>headerSeq</c> 与 <c>tool-addition</c> 是一对。</b> 有新增工具的 developer 消息
/// 必须指回一条更早的 <c>request/header</c>，好让"这个工具当时确实被声明过"能被验证；
/// 只有删除的消息则**必须不带** <c>headerSeq</c>——带了就说明写方对这条关系有误解。
/// 这条对称性是关系层（<c>relationships.ts</c>）里那两个 <c>throw</c> 的前提。
/// </para>
/// <para>
/// <b><c>tool-addition</c> 不许内联定义。</b> 定义只能在上游的头里；消息里再带一份
/// <c>tool</c> 会造成"同一个工具两处定义、以哪个为准"的问题，所以直接拒。
/// </para>
/// <para>
/// <b><c>deferLoading</c> 只认 <c>true</c>。</b> 三个值（真/假/缺）里，"假"没有意义——
/// 缺省就是假。所以写成 <c>false</c> 与写成 <c>"true"</c> 得到同一个结果：拒收。
/// </para>
/// </remarks>
public static class V4Developer
{
    /// <summary>校验 developer 消息、工具变更块与延迟工具声明。</summary>
    /// <param name="row">逻辑事件，或源事件范围解码之前的物理行。</param>
    /// <exception cref="SessionFormatException">形状或角色不对。</exception>
    public static void AssertV4DeveloperData(SessionJsonValue? row)
    {
        if (row is not SessionJsonObject record)
        {
            return;
        }

        var type = (record.Get("type") as SessionJsonString)?.Value;
        var data = record.Get("data");
        if (data is not SessionJsonObject payload)
        {
            if (type == "developer/message")
            {
                throw new SessionFormatException("format v4 developer/message data must be an object");
            }

            return;
        }

        if (type == "developer/message")
        {
            AssertDeveloperEvent(payload);
        }
        else
        {
            switch (type)
            {
                case "user/message":
                    AssertOrdinaryMessage(payload);
                    break;
                case "system/message":
                case "assistant/message":
                case "tool/result":
                    AssertOrdinaryMessage(payload.Get("message"));
                    break;
                case "agent/inbox/spliced":
                case "session/title-llm-request":
                {
                    var messages = payload.Get(type == "agent/inbox/spliced" ? "inserted" : "messages");
                    if (messages is SessionJsonArray list)
                    {
                        foreach (var message in list.Items)
                        {
                            AssertOrdinaryMessage(message);
                        }
                    }

                    break;
                }
            }
        }

        if (type == "compaction/summary")
        {
            AssertContent(payload.Get("summary"));
            AssertContent(payload.Get("rawOutput"));
        }

        if (type is "assistant/message" or "assistant/attempt" && payload.Get("stream") is SessionJsonArray stream)
        {
            foreach (var entry in stream.Items)
            {
                if (entry is not SessionJsonObject wrapper
                    || wrapper.Get("type") is not SessionJsonString { Value: "chunk" }
                    || wrapper.Get("chunk") is not SessionJsonObject chunk)
                {
                    continue;
                }

                var kind = (chunk.Get("type") as SessionJsonString)?.Value;
                if (kind == "block-end")
                {
                    AssertToolChange(chunk.Get("block"), developer: false);
                }

                if (kind == "block-start"
                    && chunk.Get("blockType") is SessionJsonString { Value: "tool-addition" or "tool-removal" })
                {
                    throw new SessionFormatException("format v4 tool-change blocks require developer role");
                }
            }
        }

        if (type == "request/header" && payload.Get("header") is SessionJsonObject header
            && header.Get("tools") is SessionJsonArray tools)
        {
            foreach (var tool in tools.Items)
            {
                if (tool is not SessionJsonObject definition || !definition.ContainsKey("deferLoading"))
                {
                    continue;
                }

                if (definition.Get("deferLoading") is not SessionJsonBoolean { Value: true })
                {
                    throw new SessionFormatException("format v4 tool deferLoading must be true when present");
                }
            }
        }
    }

    private static void AssertDeveloperEvent(SessionJsonObject data)
    {
        if (data.Get("message") is not SessionJsonObject message
            || message.Get("role") is not SessionJsonString { Value: "developer" })
        {
            throw new SessionFormatException(
                "format v4 developer/message requires turn, step, and a developer message");
        }

        foreach (var field in new[] { "turn", "step" })
        {
            if (SessionFormatJson.Count(data.Get(field), $"developer/message {field}") == 0)
            {
                throw new SessionFormatException($"developer/message {field} must be positive");
            }
        }

        AssertDeveloperMessage(message);
        if (message.Get("content") is not SessionJsonArray content)
        {
            return;
        }

        var hasAdditions = false;
        foreach (var block in content.Items)
        {
            hasAdditions |= block is SessionJsonObject entry
                && entry.Get("type") is SessionJsonString { Value: "tool-addition" };
        }

        if (hasAdditions)
        {
            SessionFormatJson.Count(data.Get("headerSeq"), "developer/message headerSeq");
        }
        else if (data.ContainsKey("headerSeq"))
        {
            throw new SessionFormatException(
                "format v4 developer/message must omit headerSeq without tool additions");
        }
    }

    private static void AssertDeveloperMessage(SessionJsonObject message)
    {
        AssertContent(message.Get("content"), developer: true);
        if (message.Get("id") is not SessionJsonString { Value.Length: > 0 }
            || message.Get("content") is not SessionJsonArray
            || message.Get("source") is not SessionJsonObject source
            || source.Get("kind") is not SessionJsonString kind
            || kind.Value.Length == 0
            || kind.Value == "plugin")
        {
            throw new SessionFormatException(
                "format v4 developer message requires id, role, content, and a producer-owned source");
        }
    }

    private static void AssertOrdinaryMessage(SessionJsonValue? value)
    {
        if (value is not SessionJsonObject message)
        {
            return;
        }

        if (message.Get("role") is SessionJsonString { Value: "developer" })
        {
            throw new SessionFormatException("format v4 developer/message and developer role must occur together");
        }

        AssertContent(message.Get("content"));
    }

    private static void AssertContent(SessionJsonValue? value, bool developer = false)
    {
        if (value is not SessionJsonArray content)
        {
            return;
        }

        foreach (var block in content.Items)
        {
            AssertToolChange(block, developer);
        }
    }

    private static void AssertToolChange(SessionJsonValue? value, bool developer)
    {
        if (value is not SessionJsonObject block || block.Get("type") is not SessionJsonString blockType)
        {
            return;
        }

        var type = blockType.Value;
        if (type is not ("tool-addition" or "tool-removal"))
        {
            return;
        }

        if (!developer)
        {
            throw new SessionFormatException($"format v4 {type} requires developer role");
        }

        if (block.Get("toolName") is not SessionJsonString name || name.Value.Length == 0)
        {
            throw new SessionFormatException($"format v4 {type} requires a nonempty toolName");
        }

        if (type == "tool-addition" && block.ContainsKey("tool"))
        {
            throw new SessionFormatException("format v4 tool-addition must omit inline tool definitions");
        }
    }
}
