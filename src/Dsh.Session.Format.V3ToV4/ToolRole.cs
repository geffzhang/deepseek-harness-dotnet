namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>v3 的"用户角色 + 工具结果包装块"提升成 v4 的一等 tool 角色消息（上游 <c>tool-role.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这是这一代唯一一处"形状变了"的改写。</b> v3 的工具结果长这样：
/// <c>{id, role:'user', source:{kind:'tool',callId}, content:[{type:'tool-result', toolCallId, isError, content}]}</c>
/// —— 一个用户消息里塞了一个包装块。v4 直接把它摊平：
/// <c>{role:'tool', source, toolCallId, content, [isError], id}</c>。
/// </para>
/// <para>
/// <b>摊平之前必须把包装校验完。</b> 上游的注释说明了原因：先拆再校验，一份坏的历史内容
/// 会被悄悄截断成"没有内容"而不是报错——那是最难发现的那类数据丢失。所以
/// id / source / callId / 恰好一个块 / 块的 <c>toolCallId</c> 匹配 / <c>isError</c> 是布尔，
/// 六条全过才动手。
/// </para>
/// <para>
/// <b>两边的未知字段不能合并。</b> 外层消息与内层块各有一批不认识的键，它们原本属于
/// 两个不同的所有者，摊平后放同一个对象里会撞名。所以各自加前缀：
/// <c>plugin:message:*</c> 与 <c>plugin:result:*</c>。**核心字段名被"激活"是不允许的**——
/// 外层消息里的 <c>toolCallId</c>/<c>isError</c> 是历史的残留，摊平后必须变成
/// <c>plugin:message:toolCallId</c>，绝不能冒充新形状的字段。
/// </para>
/// <para>
/// <b>字段顺序是写出口径的一部分。</b> 目标消息按 <c>role, source, toolCallId, content,
/// [isError], id</c> 排，后面才是两批扩展字段——与当前写出的
/// <c>createToolResultMessage</c> 逐字节一致。测试里那条 <c>JSON.stringify</c> 相等
/// 断言守的就是这个。
/// </para>
/// </remarks>
public static class V4ToolRole
{
    private static readonly HashSet<string> WrapperFields = new(StringComparer.Ordinal)
    {
        "type", "toolCallId", "content", "isError",
    };

    private static readonly HashSet<string> MessageFields = new(StringComparer.Ordinal)
    {
        "id", "role", "source", "content",
    };

    /// <summary>把一条已发布 v3 的包装式 <c>tool/result</c> 提升成一等消息。</summary>
    /// <param name="event">v3 的包装式事件。</param>
    /// <returns>同一个事件或换了消息形状的事件。</returns>
    /// <exception cref="SessionFormatException">包装、工具来源、内容或错误标志不合法。</exception>
    /// <exception cref="SessionFormatUnsupportedMigrationException">结果里还套着一个结果。</exception>
    public static SessionFormatEvent LiftToolResult(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.Type != "tool/result" || @event.Data is not SessionJsonObject data)
        {
            return @event;
        }

        if (data.Get("message") is not SessionJsonObject message
            || message.Get("role") is not SessionJsonString { Value: "user" })
        {
            return @event;
        }

        var subject = $"format v3 {@event.Type} at seq {@event.Seq}";
        var source = message.Get("source");
        var callId = (source as SessionJsonObject)?.Get("callId");
        var content = message.Get("content");
        var block = content is SessionJsonArray { Items.Count: 1 } single ? single.Items[0] : null;
        var wrapper = block as SessionJsonObject;
        var id = message.Get("id");
        if (id is not SessionJsonString { Value.Length: > 0 }
            || source is not SessionJsonObject tool
            || tool.Get("kind") is not SessionJsonString { Value: "tool" }
            || callId is not SessionJsonString { Value.Length: > 0 }
            || wrapper is null
            || wrapper.Get("type") is not SessionJsonString { Value: "tool-result" }
            || !V4Js.SameValue(wrapper.Get("toolCallId"), callId))
        {
            throw new SessionFormatException(
                $"{subject} requires exactly one tool-result wrapper matching its tool source");
        }

        var isError = wrapper.Get("isError");
        if (isError is not null && isError is not SessionJsonBoolean)
        {
            throw new SessionFormatException($"{subject} tool-result isError must be boolean");
        }

        var target = new List<KeyValuePair<string, SessionJsonValue>>(16)
        {
            new("role", new SessionJsonString("tool")),
            new("source", source),
            new("toolCallId", callId),
            new("content", ResultContent(wrapper.Get("content"), subject)),
        };
        if (isError is not null)
        {
            target.Add(new("isError", isError));
        }

        target.Add(new("id", id));
        AppendExtensionFields(target, message, MessageFields, "message");
        AppendExtensionFields(target, wrapper, WrapperFields, "result");
        return @event.WithData(data.With("message", new SessionJsonObject(target)));
    }

    /// <summary>校验一条 v4 <c>tool/result</c> 的一等 tool 角色消息。</summary>
    /// <param name="row">目标格式事件，或还没分类的物理行。</param>
    /// <exception cref="SessionFormatException">不是恰好一条一等工具结果。</exception>
    public static void AssertV4ToolResultMessage(SessionJsonValue? row)
    {
        if (row is not SessionJsonObject record || record.Get("type") is not SessionJsonString { Value: "tool/result" })
        {
            return;
        }

        var subject = $"format v4 tool/result at seq {ReleasedV0Js.JsString(record.Get("seq"))}";
        if (record.Get("data") is not SessionJsonObject data)
        {
            throw new SessionFormatException($"{subject} data must be an object");
        }

        if (data.Get("message") is not SessionJsonObject message)
        {
            throw new SessionFormatException($"{subject} message must be an object");
        }

        var id = message.Get("id");
        var role = message.Get("role");
        var toolCallId = message.Get("toolCallId");
        var source = message.Get("source");
        var isError = message.Get("isError");
        var sourceCallId = (source as SessionJsonObject)?.Get("callId");
        if (id is not SessionJsonString { Value.Length: > 0 })
        {
            throw new SessionFormatException($"{subject} requires a first-class message with a string id");
        }

        if (role is not SessionJsonString { Value: "tool" })
        {
            throw new SessionFormatException($"{subject} requires a tool-role message");
        }

        if (toolCallId is not SessionJsonString { Value.Length: > 0 } || !V4Js.SameValue(sourceCallId, toolCallId))
        {
            throw new SessionFormatException($"{subject} requires toolCallId matching its tool source");
        }

        if (source is not SessionJsonObject tool || tool.Get("kind") is not SessionJsonString { Value: "tool" })
        {
            throw new SessionFormatException($"{subject} requires a tool source");
        }

        if (message.Get("content") is not SessionJsonArray content)
        {
            throw new SessionFormatException($"{subject} requires array content");
        }

        foreach (var block in content.Items)
        {
            if (block is SessionJsonObject entry && entry.Get("type") is SessionJsonString { Value: "tool-result" })
            {
                throw new SessionFormatException($"{subject} content must not contain a released tool-result wrapper");
            }
        }

        if (isError is not null && isError is not SessionJsonBoolean)
        {
            throw new SessionFormatException($"{subject} isError must be boolean when present");
        }

        if (data.Get("error") is not null && isError is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatException($"{subject} carries error metadata for a non-error tool result");
        }
    }

    private static SessionJsonArray ResultContent(SessionJsonValue? value, string subject)
    {
        if (value is not SessionJsonArray content)
        {
            throw new SessionFormatException($"{subject} tool-result content must be an array");
        }

        foreach (var block in content.Items)
        {
            if (block is SessionJsonObject entry && entry.Get("type") is SessionJsonString { Value: "tool-result" })
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"{subject} contains a nested tool-result unsupported by this converter");
            }
        }

        return content;
    }

    private static void AppendExtensionFields(
        List<KeyValuePair<string, SessionJsonValue>> target,
        SessionJsonObject source,
        IReadOnlySet<string> fields,
        string owner)
    {
        foreach (var (key, value) in source.Entries)
        {
            if (!fields.Contains(key))
            {
                target.Add(new($"plugin:{owner}:{key}", value));
            }
        }
    }
}
