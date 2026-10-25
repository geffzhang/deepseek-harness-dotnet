namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>v3 的扩展内容标签，以及"V4 才有的字段出现在 V3 里"这一条拒收（上游 <c>content.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v3 允许任意内容块类型，v4 只认六个名字。</b> 未知的那些不拒收——它们变成
/// <c>plugin:&lt;原名字&gt;</c> 继续存在。这样一来"这一块是插件提供的"这件事在 v4 里
/// 依旧可读，而"这个名字是一个一等类型"不再被冒充（比如 v3 日志里恰好有个叫
/// <c>message</c> 的块，v4 不会把它当成消息块）。
/// </para>
/// <para>
/// <b>但 <c>deferLoading</c> 是反方向的例外。</b> 它是 v4 才定义的**顶层工具字段**，
/// v3 里出现只可能是"有人用 v4 的写法写了 v3 日志"或"数据被改坏了"。这两种情况都
/// 不能当成扩展字段放过去——上游坚决拒收，且**不管它的值是什么**（连 <c>false</c> 也拒）。
/// </para>
/// <para>
/// <b>改写必须"没改就返回同一实例"。</b> 上面两条迁移判据里都有 <c>toBe</c> 断言，
/// 而它们的含义不是"值相等"，是"这条路径没有碰它"。照抄成"总是造新对象"会让
/// 那些断言变成恒假。
/// </para>
/// </remarks>
public static class V4Content
{
    private static readonly HashSet<string> V3BlockTypes = new(StringComparer.Ordinal)
    {
        "text", "reasoning", "image", "file", "tool-call", "tool-result",
    };

    /// <summary>把一段声明的 v3 内容里的扩展标签加命名空间。</summary>
    /// <param name="value">v3 的内容数组。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>同一个数组，或一份换过标签的新数组。</returns>
    /// <exception cref="SessionFormatException">不是数组，或有块缺字符串 <c>type</c>。</exception>
    public static SessionJsonArray MigrateV3Content(SessionJsonValue? value, string subject)
    {
        if (value is not SessionJsonArray content)
        {
            throw new SessionFormatException($"{subject} content must be an array");
        }

        List<SessionJsonValue>? mapped = null;
        for (var index = 0; index < content.Items.Count; index++)
        {
            var block = MigrateBlock(content.Items[index], $"{subject}[{index}]");
            if (ReferenceEquals(block, content.Items[index]))
            {
                mapped?.Add(block);
                continue;
            }

            if (mapped is null)
            {
                mapped = new List<SessionJsonValue>(content.Items.Count);
                for (var before = 0; before < index; before++)
                {
                    mapped.Add(content.Items[before]);
                }
            }

            mapped.Add(block);
        }

        return mapped is null ? content : new SessionJsonArray(mapped);
    }

    /// <summary>把一条事件里的全部声明内容槽改名。</summary>
    /// <param name="event">已经过生产者归属转换的事件。</param>
    /// <returns>坐标与其他字段原样保留的事件。</returns>
    /// <exception cref="SessionFormatUnsupportedMigrationException">v3 的工具定义里带了 v4 才有的 <c>deferLoading</c>。</exception>
    public static SessionFormatEvent MigrateV3EventContent(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var subject = $"format v3 {@event.Type} at seq {@event.Seq}";
        var mapped = V4Sources.MapEventMessages(@event, message => MigrateMessage(message, subject));
        if (mapped.Data is not SessionJsonObject data)
        {
            return mapped;
        }

        var original = data;
        void ContentField(string key)
        {
            var content = MigrateV3Content(data.Get(key), $"{subject}.{key}");
            if (!ReferenceEquals(content, data.Get(key)))
            {
                data = data.With(key, content);
            }
        }

        if (@event.Type == "compaction/summary")
        {
            ContentField("summary");
            if (data.Get("rawOutput") is not null)
            {
                ContentField("rawOutput");
            }
        }
        else if (@event.Type == "tool/ptc-dispatch")
        {
            ContentField("content");
        }
        else if (@event.Type == "team/message/queued" && data.Get("message") is SessionJsonObject queued)
        {
            var message = MigrateMessage(queued, subject);
            if (!ReferenceEquals(message, queued))
            {
                data = data.With("message", message);
            }
        }

        if (@event.Type == "request/header" && data.Get("header") is SessionJsonObject header)
        {
            if (header.Get("tools") is SessionJsonArray tools)
            {
                for (var index = 0; index < tools.Items.Count; index++)
                {
                    if (tools.Items[index] is SessionJsonObject tool && tool.ContainsKey("deferLoading"))
                    {
                        throw new SessionFormatUnsupportedMigrationException(
                            $"{subject}.header.tools[{index}] contains deferLoading, which is only defined in V4");
                    }
                }
            }
        }

        if (@event.Type is "assistant/message" or "assistant/attempt" && data.Get("stream") is SessionJsonArray stream)
        {
            List<SessionJsonValue>? converted = null;
            for (var index = 0; index < stream.Items.Count; index++)
            {
                var entry = stream.Items[index];
                var replaced = MigrateEntry(entry, $"{subject}.stream[{index}]");
                if (ReferenceEquals(replaced, entry))
                {
                    converted?.Add(entry);
                    continue;
                }

                if (converted is null)
                {
                    converted = new List<SessionJsonValue>(stream.Items.Count);
                    for (var before = 0; before < index; before++)
                    {
                        converted.Add(stream.Items[before]);
                    }
                }

                converted.Add(replaced);
            }

            if (converted is not null)
            {
                data = data.With("stream", new SessionJsonArray(converted));
            }
        }

        return ReferenceEquals(data, original) ? mapped : mapped.WithData(data);
    }

    private static SessionJsonValue MigrateBlock(SessionJsonValue? value, string subject)
    {
        if (value is not SessionJsonObject block || block.Get("type") is not SessionJsonString type)
        {
            throw new SessionFormatException($"{subject} requires content blocks with string type tags");
        }

        return V3BlockTypes.Contains(type.Value)
            ? block
            : block.With("type", new SessionJsonString("plugin:" + type.Value));
    }

    private static SessionJsonObject MigrateMessage(SessionJsonObject message, string subject)
    {
        var content = MigrateV3Content(message.Get("content"), subject);
        return ReferenceEquals(content, message.Get("content")) ? message : message.With("content", content);
    }

    private static SessionJsonValue MigrateEntry(SessionJsonValue entry, string subject)
    {
        if (entry is not SessionJsonObject wrapper || wrapper.Get("type") is not SessionJsonString { Value: "chunk" })
        {
            return entry;
        }

        var chunk = MigrateChunk(wrapper.Get("chunk"), subject);
        return ReferenceEquals(chunk, wrapper.Get("chunk")) ? entry : wrapper.With("chunk", chunk);
    }

    private static SessionJsonValue MigrateChunk(SessionJsonValue? value, string subject)
    {
        if (value is not SessionJsonObject chunk)
        {
            return value!;
        }

        var type = (chunk.Get("type") as SessionJsonString)?.Value;
        if (type == "block-end")
        {
            var block = MigrateBlock(chunk.Get("block"), $"{subject}.block");
            return ReferenceEquals(block, chunk.Get("block")) ? chunk : chunk.With("block", block);
        }

        if (type != "block-start")
        {
            return chunk;
        }

        if (chunk.Get("blockType") is not SessionJsonString original)
        {
            throw new SessionFormatException($"{subject} blockType must be a string");
        }

        return V3BlockTypes.Contains(original.Value)
            ? chunk
            : chunk.With("blockType", new SessionJsonString("plugin:" + original.Value));
    }
}
