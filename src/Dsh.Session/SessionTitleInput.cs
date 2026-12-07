namespace Dsh.Session;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>可用于标题生成的一条人类文本消息。</summary>
public sealed record SessionTitleUserMessage(SessionSeq Seq, string Text);

/// <summary>标题输入的有界聚合：最早一条、总数、最新序号。</summary>
public sealed record SessionTitleInputState(
    SessionTitleUserMessage? First,
    int Count,
    SessionSeq? LastSeq);

/// <summary>从会话日志折叠标题输入（上游 <c>titleInput</c> 投影的纯逻辑）。</summary>
public static class SessionTitleInput
{
    public static readonly SessionTitleInputState Empty = new(null, 0, null);

    /// <summary>只收 source.kind 为 user 且有非空文本块的人类消息。</summary>
    public static SessionTitleInputState Fold(IEnumerable<JsonObject> events)
    {
        var messages = Collect(events);
        return messages.Count == 0
            ? Empty
            : new SessionTitleInputState(messages[0], messages.Count, messages[^1].Seq);
    }

    /// <summary>
    /// 取 eligible 人类文本消息，文本块按原顺序以换行连接；throughSeq 是包含上界。
    /// </summary>
    public static IReadOnlyList<SessionTitleUserMessage> Collect(
        IEnumerable<JsonObject> events,
        SessionSeq? throughSeq = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        var messages = new List<SessionTitleUserMessage>();

        foreach (var entry in events)
        {
            if (entry["seq"] is not JsonValue seqNode) continue;
            var seq = SessionSeq.FromJsonNumber(seqNode.GetValue<double>());
            if (throughSeq is not null && seq > throughSeq.Value) break;

            if (entry["type"] is not JsonValue type
                || type.GetValueKind() != JsonValueKind.String
                || type.GetValue<string>() != "user/message"
                || entry["data"] is not JsonObject data
                || data["source"] is not JsonObject source
                || source["kind"] is not JsonValue kind
                || kind.GetValueKind() != JsonValueKind.String
                || kind.GetValue<string>() != "user"
                || data["content"] is not JsonArray content)
            {
                continue;
            }

            var text = string.Join('\n', content
                .OfType<JsonObject>()
                .Where(block => block["type"] is JsonValue blockType
                    && blockType.GetValueKind() == JsonValueKind.String
                    && blockType.GetValue<string>() == "text"
                    && block["text"] is JsonValue textNode
                    && textNode.GetValueKind() == JsonValueKind.String)
                .Select(block => block["text"]!.GetValue<string>()));
            if (SessionTitleText.Normalize(text, int.MaxValue).Length == 0) continue;

            messages.Add(new SessionTitleUserMessage(seq, text));
        }

        return messages;
    }

    /// <summary>checkpoint 进来时的形状门：空态或 first/count/lastSeq 必须成对。</summary>
    public static void Validate(SessionTitleInputState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        const string message = "title input state must pair its count with first and last message seqs";
        var empty = state.First is null && state.LastSeq is null && state.Count == 0;
        var populated = state.First is not null
            && state.LastSeq is not null
            && state.Count > 0
            && state.First.Seq <= state.LastSeq.Value;
        if (!empty && !populated) throw new FormatException(message);
    }
}
