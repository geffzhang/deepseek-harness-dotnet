namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>已退役的语法在 v4 里是硬拒收，连可恢复模式也不许放行（上游 <c>retired-syntax.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么"退役语法"要单独一个文件。</b> 它是**解释过**的槽位里出现的旧形状，而不是
/// 不认识的扩展：<c>request/header.data.header.system</c> 是 v2 把系统提示词塞进请求快照
/// 的那个位置，v3 已经把它提成独立事件；<c>tool/code-dispatch*</c> 是 PTC 的旧名字；
/// 内容数组里的 <c>{type:'tool-result'}</c> 是 v3 的包装块。三样在 v4 里都不该再出现。
/// </para>
/// <para>
/// <b>只查"解释过的"槽位。</b> 工具参数、replay 状态、schema 参数、扩展值里的同名结构
/// 一律不动——它们本来就是不透明载荷。这跟"内容标签要加命名空间"是同一条边界的两面：
/// 声明过的槽位要按语义检查，没声明的一个字节都不碰。
/// </para>
/// <para>
/// <b>可忽略的旧 PTC 标签放行。</b> <c>ignorable: true</c> 的 <c>tool/code-dispatch</c>
/// 是"v3 就已经不认识、只是留着"的记录，v4 没理由比 v3 更严格。
/// </para>
/// </remarks>
public static class V4RetiredSyntax
{
    /// <summary>拒收已退役的头字段、PTC 标签与 <c>tool-result</c> 包装块。</summary>
    /// <param name="row">解析出来的物理行，或一条完整的逻辑事件。</param>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了没有 <c>ignorable</c> 的退役事件类型。</exception>
    /// <exception cref="SessionFormatException">退役的头字段或包装块出现在解释过的槽位里。</exception>
    public static void AssertV4RetiredSyntax(SessionJsonValue? row)
    {
        if (row is not SessionJsonObject record)
        {
            return;
        }

        var type = (record.Get("type") as SessionJsonString)?.Value;
        if (type is "tool/code-dispatch-start" or "tool/code-dispatch"
            && record.Get("ignorable") is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"format v4 rejects retired event type {type}");
        }

        var data = record.Get("data");
        if (type == "request/header")
        {
            if (data is not SessionJsonObject payload || payload.Get("header") is not SessionJsonObject header)
            {
                throw new SessionFormatException("format v4 request/header requires data and header objects");
            }

            if (header.ContainsKey("system"))
            {
                throw new SessionFormatException("format v4 request/header rejects retired header.system");
            }

            return;
        }

        if (data is not SessionJsonObject body)
        {
            return;
        }

        var subject = $"format v4 {ReleasedV0Js.JsString(record.Get("type"))} at seq {ReleasedV0Js.JsString(record.Get("seq"))} content";
        switch (type)
        {
            case "user/message":
                AssertContent(body.Get("content"), subject);
                break;
            case "developer/message":
            case "assistant/message":
            case "team/message/queued":
                AssertMessageContent(body.Get("message"), subject);
                break;
            case "agent/inbox/spliced":
            case "session/title-llm-request":
            {
                var messages = body.Get(type == "agent/inbox/spliced" ? "inserted" : "messages");
                if (messages is SessionJsonArray list)
                {
                    foreach (var message in list.Items)
                    {
                        AssertMessageContent(message, subject);
                    }
                }

                break;
            }

            case "compaction/summary":
                AssertContent(body.Get("summary"), subject);
                AssertContent(body.Get("rawOutput"), subject);
                break;
            case "tool/ptc-dispatch":
                AssertContent(body.Get("content"), subject);
                break;
        }

        if (type is "assistant/message" or "assistant/attempt" && body.Get("stream") is SessionJsonArray stream)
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
                    AssertBlock(chunk.Get("block"), subject);
                }

                if (kind == "block-start" && chunk.Get("blockType") is SessionJsonString { Value: "tool-result" })
                {
                    throw new SessionFormatException($"{subject} must not contain a released tool-result wrapper");
                }
            }
        }
    }

    private static void AssertBlock(SessionJsonValue? block, string subject)
    {
        if (block is SessionJsonObject entry && entry.Get("type") is SessionJsonString { Value: "tool-result" })
        {
            throw new SessionFormatException($"{subject} must not contain a released tool-result wrapper");
        }
    }

    private static void AssertContent(SessionJsonValue? content, string subject)
    {
        if (content is not SessionJsonArray list)
        {
            return;
        }

        foreach (var block in list.Items)
        {
            AssertBlock(block, subject);
        }
    }

    private static void AssertMessageContent(SessionJsonValue? message, string subject)
    {
        if (message is SessionJsonObject body)
        {
            AssertContent(body.Get("content"), subject);
        }
    }
}
