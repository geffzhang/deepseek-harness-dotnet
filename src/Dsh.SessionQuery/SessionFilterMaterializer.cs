namespace Dsh.SessionQuery;

/// <summary>
/// 把调用方给的过滤条件**拷一份并校验**（上游 <c>filters.ts</c> 的 <c>materialize*</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这两个函数存在的理由是"跨异步边界"。</b> 上游注释：*"Copy and validate … filters
/// before an asynchronous boundary"*。调用方传进来的数组与其中的 <c>values</c> 都是**它的**；
/// 异步期间它可能改动（push 一项、清空、换成别的实例），而查询执行时读到的是**改动后**的内容。
/// </para>
/// <para>
/// <b>⚠️ 那种错的症状是"查询结果与调用时给的参数不符"，而日志里全是对的。</b>
/// 因为日志记的是调用时刻的参数，执行时读的却是改过的那份。
/// </para>
/// <para>
/// <b>⚠️ 拷贝与校验必须一起做。</b> 只拷贝不校验 ⇒ 非法值进到执行层，在那里才炸（错误更远）；
/// 只校验不拷贝 ⇒ 校验通过之后数组仍可能被改（校验形同虚设）。
/// </para>
/// </remarks>
public static class SessionFilterMaterializer
{
    /// <summary>把逻辑会话条件拷一份并校验。</summary>
    /// <param name="filters">调用方持有的条件。</param>
    /// <returns>脱钩的、已校验的条件。</returns>
    /// <exception cref="SessionQueryException">当某个条件的值非法。</exception>
    public static IReadOnlyList<SessionResultFilter> MaterializeSessionResultFilters(
        IReadOnlyList<SessionResultFilter> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);

        var copied = new List<SessionResultFilter>(filters.Count);
        foreach (var filter in filters)
        {
            copied.Add(filter switch
            {
                SessionIdFilter id => new SessionIdFilter(CopyValues(id.Kind, id.Values)),
                SessionCwdFilter cwd => new SessionCwdFilter(CopyNullableReferences(cwd.Kind, cwd.Values)),
                SessionCreatedAtFilter createdAt => new SessionCreatedAtFilter(CopyRange(createdAt.Kind, createdAt.Range)),
                SessionParentFilter parent => new SessionParentFilter(CopyNullableValues(parent.Kind, parent.Values)),
                SessionAvailabilityFilter availability => new SessionAvailabilityFilter(
                    CopyAllowedValues(availability.Kind, availability.Values)),
                _ => throw UnknownFilter(filter.Kind),
            });
        }

        return copied;
    }

    /// <summary>把事件条件拷一份并校验。</summary>
    /// <param name="filters">调用方持有的条件。</param>
    /// <returns>脱钩的、已校验的条件。</returns>
    /// <exception cref="SessionQueryException">当某个条件的值非法。</exception>
    public static IReadOnlyList<SessionEventResultFilter> MaterializeSessionEventResultFilters(
        IReadOnlyList<SessionEventResultFilter> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);

        var copied = new List<SessionEventResultFilter>(filters.Count);
        foreach (var filter in filters)
        {
            copied.Add(filter switch
            {
                SessionSeqFilter seq => new SessionSeqFilter(CopyRange(seq.Kind, seq.Range)),
                SessionTimeFilter time => new SessionTimeFilter(CopyRange(time.Kind, time.Range)),
                SessionEventTypeFilter type => new SessionEventTypeFilter(CopyValues(type.Kind, type.Values)),
                SessionSurfaceFilter surface => new SessionSurfaceFilter(
                    CopyAllowedSurfaces(surface.Kind, surface.Values)),
                // ⚠️ 文本条件也要拷：调用方随时可以把那个字符串换掉。
                SessionTextFilter text => new SessionTextFilter(text.Text),
                _ => throw UnknownFilter(filter.Kind),
            });
        }

        return copied;
    }

    /// <summary>拷贝一组非空值。</summary>
    /// <param name="kind">条件类别（只用于错误消息）。</param>
    /// <param name="values">值。</param>
    /// <returns>新的独立数组。</returns>
    /// <remarks>
    /// <b>⚠️ 值为空也要允许。</b> 一个空的 <c>values</c> 意味着"这个条件不接受任何值"——
    /// 逻辑上返回零条，但那是**合法的语义**，不是参数错误。把它当错误抛会让
    /// "刻意查一个不可能的值"变成异常。
    /// </remarks>
    private static IReadOnlyList<T> CopyValues<T>(string kind, IReadOnlyList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values, $"session {kind} filter values");
        return [.. values];
    }

    /// <summary>拷贝一组可空**引用**值（如 <c>string?</c> 的工作目录）。</summary>
    /// <typeparam name="T">值的类型（引用类型）。</typeparam>
    /// <param name="kind">条件类别。</param>
    /// <param name="values">值（可含 <see langword="null"/>）。</param>
    /// <returns>新的独立数组。</returns>
    /// <remarks>
    /// <b>⚠️ 为什么拆成两个方法：`SessionId` 是 struct，`string` 是 class。</b>
    /// `IReadOnlyList<T?>` 在一个方法里同时接受两者需要不同的泛型约束
    /// （`where T : struct` 与 `where T : class`），而一个方法只能有一种约束。
    /// 这不是为了好看——硬要合成一个会让其中一个调用点编译不过。
    /// </remarks>
    private static IReadOnlyList<T?> CopyNullableReferences<T>(string kind, IReadOnlyList<T?> values)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(values, $"session {kind} filter values");
        return [.. values];
    }

    /// <summary>拷贝一组可空**值**类型（如 <c>SessionId?</c> 的父会话）。</summary>
    /// <typeparam name="T">值的类型（值类型）。</typeparam>
    /// <param name="kind">条件类别。</param>
    /// <param name="values">值（可含 <see langword="null"/>）。</param>
    /// <returns>新的独立数组。</returns>
    private static IReadOnlyList<T?> CopyNullableValues<T>(string kind, IReadOnlyList<T?> values)
        where T : struct
    {
        ArgumentNullException.ThrowIfNull(values, $"session {kind} filter values");
        return [.. values];
    }

    /// <summary>拷贝一组可用性值，并校验只含两个合法成员。</summary>
    /// <param name="kind">条件类别。</param>
    /// <param name="values">值。</param>
    /// <returns>新的独立数组。</returns>
    /// <remarks>
    /// <b>⚠️ 校验要在**拷贝后**对拷贝做，而不是对原数组做。</b> 对原数组校验完再拷贝，
    /// 中间那段窗口里调用方仍可能改——虽然在实际代码里很难发生，但校验的语义应该是
    /// "我手里这一份是合法的"，不是"刚才那一份是合法的"。
    /// </remarks>
    private static IReadOnlyList<SessionAvailability> CopyAllowedValues(
        string kind,
        IReadOnlyList<SessionAvailability> values)
    {
        ArgumentNullException.ThrowIfNull(values, $"session {kind} filter values");
        var copy = new List<SessionAvailability>(values.Count);
        foreach (var value in values)
        {
            if (!Enum.IsDefined(value))
            {
                throw InvalidFilter($"session {kind} filter contains unknown value \"{value}\"");
            }

            copy.Add(value);
        }

        return copy;
    }

    /// <summary>拷贝一组表面状态，并校验只含三个合法成员。</summary>
    /// <param name="kind">条件类别。</param>
    /// <param name="values">值。</param>
    /// <returns>新的独立数组。</returns>
    private static IReadOnlyList<SessionEventSurface> CopyAllowedSurfaces(
        string kind,
        IReadOnlyList<SessionEventSurface> values)
    {
        ArgumentNullException.ThrowIfNull(values, $"session {kind} filter values");
        var copy = new List<SessionEventSurface>(values.Count);
        foreach (var value in values)
        {
            if (!Enum.IsDefined(value))
            {
                throw InvalidFilter($"session {kind} filter contains unknown value \"{value}\"");
            }

            copy.Add(value);
        }

        return copy;
    }

    /// <summary>拷贝并校验一个区间。</summary>
    /// <param name="kind">条件类别。</param>
    /// <param name="range">区间。</param>
    /// <returns>新的区间值（值类型，天然独立）。</returns>
    /// <remarks>
    /// <b>⚠️ 区间是值类型，拷贝是天然的；但校验不是。</b> <c>From &gt; To</c> 必须在这里抛，
    /// 而不是等到判定时才"返回空"。
    /// </remarks>
    private static SessionResultRange CopyRange(string kind, SessionResultRange range)
    {
        if (range.From is not null && range.To is not null && range.From.Value > range.To.Value)
        {
            throw InvalidFilter($"session {kind} filter from must be less than or equal to to");
        }

        return range;
    }

    /// <summary>构造一条"不认识的条件"的失败。</summary>
    /// <param name="kind">条件的 kind 标签。</param>
    /// <returns>异常。</returns>
    private static SessionQueryException UnknownFilter(string kind) =>
        InvalidFilter($"unknown filter kind \"{kind}\"");

    /// <summary>构造一条过滤条件非法的失败。</summary>
    /// <param name="detail">细节。</param>
    /// <returns>异常。</returns>
    private static SessionQueryException InvalidFilter(string detail) =>
        new(detail, SessionQueryErrorCode.InvalidFilter);
}
