namespace Dsh.Session;

using System.Text.Json.Nodes;

/// <summary>日志里最新一条 <c>session/title</c> 的不可变快照。</summary>
public sealed record SessionTitleSnapshot(
    string Title,
    IReadOnlyList<SessionSeq> MessageSeqs,
    SessionTitleSource Source,
    SessionSeq EventSeq,
    long UpdatedAt);

/// <summary>标题归属：确定性 fallback、注册 provider 或显式用户改名。</summary>
public abstract record SessionTitleSource
{
    public sealed record Fallback : SessionTitleSource;

    public sealed record User : SessionTitleSource;

    public sealed record Registered(string Provider, SessionTitleModelIdentity? Model) : SessionTitleSource;
}

/// <summary>provider 生成标题时使用的辅助模型路由。</summary>
public sealed record SessionTitleModelIdentity(string Provider, string Model);

/// <summary>从会话日志折叠最新标题（上游 <c>foldSessionTitle</c>）。</summary>
public static class SessionTitleFold
{
    /// <summary>取最后一条 title 事件；没有则 null。序列、时间和载荷都从日志读，不读可变元数据。</summary>
    public static SessionTitleSnapshot? Fold(IEnumerable<JsonObject> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        JsonObject? last = null;
        foreach (var candidate in events)
        {
            if (candidate["type"] is JsonValue type
                && type.GetValueKind() == System.Text.Json.JsonValueKind.String
                && type.GetValue<string>() == "session/title")
            {
                last = candidate;
            }
        }
        if (last is null) return null;

        var data = last["data"] as JsonObject
            ?? throw new FormatException("session/title data must be an object");
        var title = RequireString(data, "title");
        var seqs = data["messageSeqs"] as JsonArray
            ?? throw new FormatException("session/title messageSeqs must be an array");
        var messageSeqs = seqs.Select(node => SessionSeq.FromJsonNumber(
            node!.GetValue<double>())).ToArray();
        var eventSeq = last["seq"] is JsonValue eventSeqNode
            ? SessionSeq.FromJsonNumber(eventSeqNode.GetValue<double>())
            : throw new FormatException("session/title seq must be a number");
        var updatedAt = last["time"] is JsonValue timeNode
            ? timeNode.GetValue<long>()
            : throw new FormatException("session/title time must be a number");

        return new SessionTitleSnapshot(
            title,
            messageSeqs.ToArray(),
            ReadSource(data["source"] as JsonObject
                ?? throw new FormatException("session/title source must be an object")),
            eventSeq,
            updatedAt);
    }

    private static string RequireString(JsonObject data, string key) =>
        data[key] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : throw new FormatException($"session/title {key} must be a string");

    private static SessionTitleSource ReadSource(JsonObject source)
    {
        var kind = RequireString(source, "kind");
        return kind switch
        {
            "fallback" => new SessionTitleSource.Fallback(),
            "user" => new SessionTitleSource.User(),
            "provider" => new SessionTitleSource.Registered(
                RequireString(source, "provider"),
                source["model"] is JsonObject model
                    ? new SessionTitleModelIdentity(
                        RequireString(model, "provider"), RequireString(model, "model"))
                    : null),
            _ => throw new FormatException($"unsupported session/title source kind: {kind}"),
        };
    }
}
