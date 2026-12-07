namespace Dsh.Infra;

/// <summary>一条已落盘的消息反馈。</summary>
public sealed record MessageFeedbackItem(
    string MessageId,
    string Rating,
    string? Note,
    string? Category,
    string Version,
    long CreatedAt,
    long UpdatedAt);

/// <summary>笔记校验结果。</summary>
public sealed record NoteResolution(bool Ok, string? Note, string? Code, int? MaxBytes, int? ActualBytes);

/// <summary>反馈日志折叠与写入前校验的纯规则。</summary>
public static class MessageFeedbackRules
{
    private static readonly string[] Categories =
    [
        "task-result", "instruction-following", "product-interaction", "service-stability",
        "resource-cost", "security-privacy-permission", "other",
    ];

    /// <summary>maxNoteBytes 必须是正数安全整数。</summary>
    public static void ValidateMaxNoteBytes(long? maxNoteBytes)
    {
        if (maxNoteBytes is null or < 1 or > 9_007_199_254_740_807)
        {
            throw new ArgumentOutOfRangeException(nameof(maxNoteBytes),
                "message-feedback: maxNoteBytes must be a positive safe integer");
        }
    }

    /// <summary>缺席的笔记合法；空白与超 UTF-8 字节上限的笔记被拒。</summary>
    public static NoteResolution ResolveNote(string? note, long maxNoteBytes)
    {
        if (note is null) return new NoteResolution(true, null, null, null, null);
        if (note.Trim().Length == 0) return new NoteResolution(false, null, "note-blank", null, null);
        var actual = System.Text.Encoding.UTF8.GetByteCount(note);
        if (actual > maxNoteBytes)
        {
            return new NoteResolution(false, null, "note-too-large", (int)maxNoteBytes, actual);
        }
        return new NoteResolution(true, note, null, null, null);
    }

    /// <summary>校验已落盘条目的形状；非法前缀让整份日志不可信。</summary>
    public static void ValidateItem(MessageFeedbackItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.MessageId.Length == 0 || item.Rating is not ("positive" or "negative")
            || (item.Note is not null && item.Note.Trim().Length == 0)
            || (item.Category is not null && !Categories.Contains(item.Category, StringComparer.Ordinal))
            || !Guid.TryParseExact(item.Version, "D", out _)
            || item.CreatedAt < 0 || item.UpdatedAt < item.CreatedAt)
        {
            throw new ArgumentException("message-feedback: invalid persisted feedback item");
        }
    }

    /// <summary>按会话过滤 put/delete，最后一条写入胜出。</summary>
    public static IReadOnlyList<MessageFeedbackItem> CurrentItems(
        string sessionId,
        IEnumerable<FeedbackLogEntry> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var items = new Dictionary<string, MessageFeedbackItem>(StringComparer.Ordinal);
        foreach (var entry in events)
        {
            if (entry.SessionId != sessionId) continue;
            if (entry.Kind == "put")
            {
                ValidateItem(entry.Item!);
                items[entry.Item!.MessageId] = entry.Item;
            }
            else if (entry.Kind == "delete")
            {
                if (entry.MessageId.Length == 0)
                {
                    throw new ArgumentException("message-feedback: invalid delete payload");
                }
                items.Remove(entry.MessageId);
            }
        }
        return items.Values.ToArray();
    }

    /// <summary>版本不匹配时报告当前版本；缺席时 current 为 null。</summary>
    public static MessageFeedbackItem? VersionConflict(string? ifVersion, MessageFeedbackItem? current) =>
        ifVersion == current?.Version ? null : current;

    /// <summary>评分、笔记与分类全同即无实质变化。</summary>
    public static bool IsNoOp(
        MessageFeedbackItem? existing,
        string rating,
        string? note,
        string? category) =>
        existing is not null
        && existing.Rating == rating
        && existing.Note == note
        && existing.Category == category;

    /// <summary>更新保留 createdAt，updatedAt 取时钟与旧值的较大者。</summary>
    public static MessageFeedbackItem BuildItem(
        MessageFeedbackItem? existing,
        string messageId,
        string rating,
        string? note,
        string? category,
        string version,
        long now) => new(
        messageId,
        rating,
        note,
        category,
        version,
        existing?.CreatedAt ?? now,
        existing is null ? now : Math.Max(now, existing.UpdatedAt));
}

/// <summary>一条与反馈有关的日志事件（会话 id 由调用方从原事件取出）。</summary>
public sealed record FeedbackLogEntry(
    string Kind,
    string SessionId,
    MessageFeedbackItem? Item,
    string MessageId);
