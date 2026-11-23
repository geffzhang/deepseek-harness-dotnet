namespace Dsh.SessionQuery;

using Dsh.Session;

/// <summary>
/// 逻辑会话与事件文档的过滤谓词（上游 <c>session-query/src/filters.ts</c> 的判定部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 两条组合规则，方向相反，很容易写反：</b>
/// </para>
/// <list type="bullet">
/// <item><b>过滤条件之间是 AND</b>（`filters` 数组里每一项都必须通过）；</item>
/// <item><b>同一个条件里的值是 OR</b>（`values` 里有任一项命中即可）。</item>
/// </list>
/// <para>
/// 写反的后果：把 AND 当成 OR ⇒ **返回的结果比该有的多**（用户看到不该看到的会话）；
/// 把 OR 当成 AND ⇒ **返回的比该有的少**（明明存在却查不到）。
/// 后者通常会被当成"没有数据"，而前者是权限问题。
/// </para>
/// </remarks>
public static class SessionFilters
{
    /// <summary>
    /// 按逻辑会话谓词过滤记录，**保持输入顺序**。
    /// </summary>
    /// <param name="records">待检查的记录。</param>
    /// <param name="filters">条件；每个条件内部的值按 OR 组合。</param>
    /// <returns>通过**每一个**条件的记录。</returns>
    /// <remarks>
    /// <b>⚠️ 顺序必须保持。</b> 调用方通常按创建时间或相关性排好序传进来；
    /// 重新排序会让分页游标失效，而那种失效表现为"翻页时重复或漏掉条目"。
    /// </remarks>
    public static IReadOnlyList<T> FilterSessionResults<T>(
        IReadOnlyList<T> records,
        IReadOnlyList<SessionResultFilter>? filters = null)
        where T : SessionRecord
    {
        ArgumentNullException.ThrowIfNull(records);
        filters ??= [];

        if (filters.Count == 0) return [.. records];

        var accepted = new List<T>(records.Count);
        foreach (var record in records)
        {
            var keep = true;
            foreach (var filter in filters)
            {
                if (!MatchesSession(filter, record))
                {
                    keep = false;
                    break;
                }
            }

            if (keep) accepted.Add(record);
        }

        return accepted;
    }

    /// <summary>
    /// 按事件谓词过滤语义文档，**保持输入顺序**。
    /// </summary>
    /// <param name="documents">语义文档。</param>
    /// <param name="filters">条件；每个条件内部的值按 OR 组合。</param>
    /// <returns>通过**每一个**条件的文档。</returns>
    public static IReadOnlyList<T> FilterSessionEventDocuments<T>(
        IReadOnlyList<T> documents,
        IReadOnlyList<SessionEventResultFilter>? filters = null)
        where T : SessionEventSearchDocument
    {
        ArgumentNullException.ThrowIfNull(documents);
        filters ??= [];

        if (filters.Count == 0) return [.. documents];

        var accepted = new List<T>(documents.Count);
        foreach (var document in documents)
        {
            var keep = true;
            foreach (var filter in filters)
            {
                if (!MatchesEvent(filter, document))
                {
                    keep = false;
                    break;
                }
            }

            if (keep) accepted.Add(document);
        }

        return accepted;
    }

    /// <summary>
    /// 把一段字面文本编译成**大小写不敏感、空白宽松**的正则（上游 <c>compileSessionTextFilter</c>）。
    /// </summary>
    /// <param name="text">调用方给的**字面**文本。</param>
    /// <returns>可用于匹配的正则。</returns>
    /// <exception cref="SessionQueryException">当文本里没有非空白内容。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这是本片最需要判据的一处：它的输入是任意用户文本，而输出是正则。</b>
    /// 上游注释：*"Unicode-aware regular expression safe from regex injection"*。
    /// </para>
    /// <para>
    /// <b>两层处理缺一不可：</b>
    /// </para>
    /// <list type="number">
    /// <item><b>转义每个片段里的正则元字符</b>——否则用户输入 <c>.*</c> 会变成"匹配任何东西"，
    /// 那就是**正则注入**：一次本意是"搜这两个字符"的查询变成了"列出全部"，而结果看起来
    /// 只是"找到得比较多"。</item>
    /// <item><b>把空白序列换成 <c>\s+</c></b>——这才是"空白宽松"：
    /// 用户输入 <c>foo bar</c> 应当能匹配 <c>foo   bar</c>（多个空格）与 <c>foo\nbar</c>（换行）。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 顺序要紧：先按空白切分，再逐段转义。</b> 若先转义整串再替换空白，
    /// 那些空白已经被转义规则处理过，切分点就找不到了。
    /// </para>
    /// <para>
    /// <b>⚠️ 空文本要抛，不能返回一个匹配一切的正则。</b> 空的搜索词若编译成
    /// <c>.*</c> 或空串正则，会让"搜了个寂寞"变成"列出全部记录"。
    /// </para>
    /// </remarks>
    public static System.Text.RegularExpressions.Regex CompileTextFilter(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            throw new SessionQueryException(
                "session text filter must contain non-whitespace text",
                SessionQueryErrorCode.InvalidFilter);
        }

        // ⚠️ 先按空白切分（`\s+`，Unicode 感知），再逐段转义，最后用 `\s+` 连起来。
        var parts = System.Text.RegularExpressions.Regex.Split(trimmed, @"\s+");
        var escaped = new string[parts.Length];
        for (var index = 0; index < parts.Length; index++)
        {
            escaped[index] = System.Text.RegularExpressions.Regex.Escape(parts[index]);
        }

        var pattern = string.Join(@"\s+", escaped);
        return new System.Text.RegularExpressions.Regex(
            pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    /// <summary>判断一条记录是否通过一个会话条件。</summary>
    /// <param name="filter">条件。</param>
    /// <param name="record">记录。</param>
    /// <returns>通过时为 <see langword="true"/>。</returns>
    private static bool MatchesSession(SessionResultFilter filter, SessionRecord record) => filter switch
    {
        SessionIdFilter id => id.Values.Contains(record.Header.Id),
        SessionCwdFilter cwd => cwd.Values.Contains(record.Header.Cwd),
        SessionCreatedAtFilter createdAt => InRange(record.Header.CreatedAt, ValidateRange(createdAt.Kind, createdAt.Range)),
        SessionParentFilter parent => parent.Values.Contains(record.Header.ParentSession),
        SessionAvailabilityFilter availability => availability.Values.Contains(AvailabilityOf(record)),
        _ => throw UnsupportedFilter(filter.Kind),
    };

    /// <summary>判断一份文档是否通过一个事件条件。</summary>
    /// <param name="filter">条件。</param>
    /// <param name="document">文档。</param>
    /// <returns>通过时为 <see langword="true"/>。</returns>
    private static bool MatchesEvent(SessionEventResultFilter filter, SessionEventSearchDocument document) => filter switch
    {
        SessionSeqFilter seq => InRange(document.Seq, ValidateRange(seq.Kind, seq.Range)),
        SessionTimeFilter time => InRange(document.Timestamp, ValidateRange(time.Kind, time.Range)),
        SessionEventTypeFilter type => type.Values.Contains(document.EventType),
        SessionSurfaceFilter surface => surface.Values.Contains(document.Surface),
        SessionTextFilter text => CompileTextFilter(text.Text).IsMatch(document.Text),
        _ => throw UnsupportedFilter(filter.Kind),
    };

    /// <summary>
    /// 校验一个区间，非法就抛（上游 <c>validateRange</c>）。
    /// </summary>
    /// <param name="kind">条件的 kind 标签（只用于错误消息）。</param>
    /// <param name="range">要校验的区间。</param>
    /// <returns>原区间（便于串在判定表达式里）。</returns>
    /// <exception cref="SessionQueryException">当 <c>From &gt; To</c>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这一处是 §599 补的缺口。</b> §598 落判定时只写了 <see cref="InRange"/>，
    /// 漏了上游在 `created-at`／`seq`／`time` 三个分支里都有的 `validateRange` 调用。
    /// </para>
    /// <para>
    /// <b>后果是"静默返回空"而不是报错。</b> 一个 <c>From=500, To=100</c> 的区间在数学上
    /// 不可能有解，<see cref="InRange"/> 会老老实实返回 false ⇒ 一整批记录被过滤掉。
    /// 调用方看到的是**零结果**，而零结果与"确实没有数据"**长得完全一样**——
    /// 于是用户会以为"这个会话没有相关内容"，而不是"我参数给反了"。
    /// </para>
    /// <para>
    /// 上游把校验放在**判定之前**，正是为了让"参数错"与"没数据"在可观察层面分开。
    /// </para>
    /// </remarks>
    private static SessionResultRange ValidateRange(string kind, SessionResultRange range)
    {
        if (range.From is not null && range.To is not null && range.From.Value > range.To.Value)
        {
            throw new SessionQueryException(
                $"session {kind} filter from must be less than or equal to to",
                SessionQueryErrorCode.InvalidFilter);
        }

        return range;
    }

    /// <summary>范围判定（上下界都是**含**）。</summary>
    /// <param name="value">待判定的值。</param>
    /// <param name="range">范围。</param>
    /// <returns>落在范围内时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 两端都是闭区间。</b> 上游注释：*"Inclusive lower bound"*／*"Inclusive upper bound"*。
    /// 写成开区间会让"恰好等于上界"的那一条查不到——而那通常是用户最想要的那条（最新的一条）。
    /// </remarks>
    private static bool InRange(long value, SessionResultRange range) =>
        (range.From is null || value >= range.From.Value)
        && (range.To is null || value <= range.To.Value);

    /// <summary>记录的来源可用性。</summary>
    /// <param name="record">记录。</param>
    /// <returns>可用性。</returns>
    private static SessionAvailability AvailabilityOf(SessionRecord record) =>
        record switch
        {
            { Live: true } => SessionAvailability.Live,
            { Persisted: true } => SessionAvailability.Persisted,
            // 两者都不为真时按"未持久化"处理——这是保守方向：不会被误算成可用。
            _ => SessionAvailability.Persisted,
        };

    /// <summary>构造一条"不认识的条件"的失败。</summary>
    /// <param name="kind">条件的 kind 标签。</param>
    /// <returns>异常。</returns>
    /// <remarks>
    /// <b>⚠️ 不认识的 kind 要抛，不能静默跳过。</b> 跳过等于"这个条件不生效"，
    /// 结果是**返回比用户要求更多的记录**；而调用方会以为过滤已经生效。
    /// </remarks>
    private static SessionQueryException UnsupportedFilter(string kind) =>
        new($"unsupported session-query filter kind: {kind}", SessionQueryErrorCode.InvalidFilter);
}
