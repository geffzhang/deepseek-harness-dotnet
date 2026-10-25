namespace Dsh.TestSupport.SessionSnapshot;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.TestSupport.Normalization;

/// <summary>
/// 会话快照比对前的规范化（上游 <c>normalizeSessionSnapshots</c> 及其两段前置）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它做的是"把两段不同年代的日志变成可比的形状"：</b> 先按各自的格式代把日志迁移到当前代，
/// 再把头部版本抹掉（否则 v2 与 v4 的产物永远不相等），最后才走文本层的规范化与身份脱敏。
/// </para>
/// <para>
/// <b>为什么顺序不能换。</b> 头部版本必须在**迁移之后**才抹：迁移前抹掉，迁移器就失去了
/// "这份日志是哪一代"的信息；而身份脱敏必须在**整批**上做（`RedactSessionSnapshotIds` 收的是数组），
/// 逐条做会让"同一条会话在不同日志里被换成不同占位符"。
/// </para>
/// <para>
/// <b>文本层那三段不在这里重写。</b> <see cref="SessionNormalizer.NormalizeSessionFormatMetadata"/>、
/// <see cref="SessionIdentityRedactor.RedactSessionSnapshotIds"/> 与
/// <see cref="SessionNormalizer.NormalizeSessionLog"/> 都已在纯文本层实现，这里只负责**串联**。
/// </para>
/// </remarks>
public static class SessionSnapshotComparison
{
    /// <summary>这份日志是否声明了已发布的会话格式版本（即是否需要参与迁移）。</summary>
    /// <param name="rawLog">会话记录或事件，逐行紧凑 JSON。</param>
    /// <returns>头部是否**带** <c>version</c> 键。</returns>
    /// <exception cref="InvalidOperationException">首行不是会话头。</exception>
    /// <remarks>
    /// <b>"带这个键"与"值是当前版本"是两件事。</b> 上游判的是**有无**：带键的日志要迁移，
    /// 不带键的是"已经很当前的产物"或"根本不是格式产物"。用值去判会把 v0 的日志当成不需要迁移。
    /// </remarks>
    public static bool HasSessionFormatVersion(string rawLog)
    {
        ArgumentNullException.ThrowIfNull(rawLog);
        return HeaderOf(rawLog) is SessionJsonObject header && header.ContainsKey("version");
    }

    /// <summary>把一段日志迁移到当前格式代，并返回紧凑 JSON 行。</summary>
    /// <param name="rawLog">原始日志。</param>
    /// <returns>迁移后的日志（行数与事件数可能变化）。</returns>
    /// <exception cref="InvalidOperationException">首行不是会话头。</exception>
    /// <exception cref="SessionFormatException">迁移或校验拒绝这份日志。</exception>
    public static string PrepareForComparison(
        string rawLog,
        IReadOnlyList<SessionJsonValue>? children = null)
    {
        ArgumentNullException.ThrowIfNull(rawLog);

        var lines = rawLog.Split('\n');
        var headerIndex = FirstNonBlank(lines)
            ?? throw new InvalidOperationException("session snapshot must start with a session header");
        var header = HeaderOf(rawLog);

        // **v3→v4 的迁移要求"子会话事实"必须显式声明**（`SessionFormatUnsupportedMigrationException`）。
        // `null` 在这里**声明"没有子会话"**，不是"不知道"——上游把 `[]` 与"没传"当成两件事：
        // 前者可以写一条空的 `subagent/catalog`，后者只能拒。调用方有子会话时必须显式传进来。
        var catalog = children is null
            ? ChildrenCatalog.Create([])
            : ChildrenCatalog.Create(children);
        var restore = catalog.CreateRestore(
            header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));

        for (var index = headerIndex + 1; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.Trim().Length == 0)
            {
                continue;
            }

            restore.DecodeRow(SessionJsonText.Parse(line.TrimEnd('\r')));
        }

        var artifact = restore.Finish();
        var output = new List<string>(artifact.Events.Count + 1)
        {
            SessionJsonText.Render(
                SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(artifact.Header, artifact.InheritedEventCount)),
        };

        foreach (var @event in artifact.Events)
        {
            output.Add(SessionJsonText.Render(SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event)));
        }

        return string.Join('\n', output);
    }

    /// <summary>把一批会话快照规范化成可比较的形状（上游 <c>normalizeSessionSnapshots</c>）。</summary>
    /// <param name="rawLogs">原始日志。</param>
    /// <param name="context">规范化上下文。</param>
    /// <returns>与输入等长的规范化日志。</returns>
    /// <remarks>
    /// <b>五段的顺序即契约：</b> 有版本先迁移 → 抹头部版本（可带源版本口径）→ **整批**脱敏身份
    /// → 逐条走文本规范化（身份模式保持）→ 投影。任一段错位都会让"两份本该相等的快照"不相等，
    /// 而这种不等会被读成"实现有 bug"。
    /// </remarks>
    public static IReadOnlyList<string> NormalizeSessionSnapshots(
        IReadOnlyList<string> rawLogs,
        NormalizeContext context)
    {
        ArgumentNullException.ThrowIfNull(rawLogs);
        ArgumentNullException.ThrowIfNull(context);

        var prepared = new List<string>(rawLogs.Count);
        foreach (var rawLog in rawLogs)
        {
            prepared.Add(HasSessionFormatVersion(rawLog)
                ? SessionNormalizer.NormalizeSessionFormatMetadata(PrepareForComparison(rawLog))
                : SessionNormalizer.NormalizeSessionFormatMetadata(rawLog));
        }

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds(prepared);
        var projected = new List<string>(redacted.Length);
        foreach (var log in redacted)
        {
            projected.Add(SessionNormalizer.NormalizeSessionSnapshot(log, context));
        }

        return projected;
    }

    private static SessionJsonValue HeaderOf(string rawLog)
    {
        var lines = rawLog.Split('\n');
        var index = FirstNonBlank(lines)
            ?? throw new InvalidOperationException("session snapshot must start with a session header");
        var parsed = SessionJsonText.Parse(lines[index].TrimEnd('\r'));
        if (parsed is not SessionJsonObject header
            || header.Get("type") is not SessionJsonString type
            || type.Value != "session")
        {
            throw new InvalidOperationException("session snapshot must start with a session header");
        }

        return header;
    }

    private static int? FirstNonBlank(string[] lines)
    {
        for (var index = 0; index < lines.Length; index++)
        {
            if (lines[index].Trim().Length > 0)
            {
                return index;
            }
        }

        return null;
    }
}
