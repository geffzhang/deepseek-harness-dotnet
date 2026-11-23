namespace Dsh.SessionQuery;

/// <summary>
/// 会话查询的失败分类（上游 <c>session-query/src/config.ts</c> 的 <c>SessionQueryErrorCode</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 17 个码，不是一个"查询失败"。</b> 上游注释：*"Stable machine-routable failure taxonomy"*——
/// 它是**机器可路由**的分类，调用方按码决定怎么办：重试、改查询、还是放弃。
/// </para>
/// <para>
/// <b>⚠️ 把两种不同的失败合成一个码，会让人在错误的方向上重试。</b>
/// 例如把 <c>INVALID_FILTER</c>（调用方给错了参数）与 <c>PERSISTENCE_FAILED</c>（后端坏了）
/// 混成一个，调用方就会拿同一个错误请求反复重试一个坏掉的后端。
/// </para>
/// </remarks>
public enum SessionQueryErrorCode
{
    /// <summary>操作被取消。</summary>
    Aborted,

    /// <summary>会话日志损坏。</summary>
    CorruptSession,

    /// <summary>事件不存在。</summary>
    EventNotFound,

    /// <summary>索引构建失败。</summary>
    IndexFailed,

    /// <summary>配置非法。</summary>
    InvalidConfig,

    /// <summary>游标非法。</summary>
    InvalidCursor,

    /// <summary>过滤条件非法。</summary>
    InvalidFilter,

    /// <summary>页大小非法。</summary>
    InvalidLimit,

    /// <summary>查询文本非法。</summary>
    InvalidQuery,

    /// <summary>血缘参数非法。</summary>
    InvalidLineage,

    /// <summary>表面参数非法。</summary>
    InvalidSurface,

    /// <summary>窗口参数非法。</summary>
    InvalidWindow,

    /// <summary>持久化失败。</summary>
    PersistenceFailed,

    /// <summary>搜索能力被禁用。</summary>
    SearchDisabled,

    /// <summary>会话不存在。</summary>
    SessionNotFound,

    /// <summary>游标已过期（请求变了）。</summary>
    StaleCursor,

    /// <summary>来源冲突（同一会话在多个来源里不一致）。</summary>
    SourceConflict,
}

/// <summary>
/// 会话查询的失败（上游 <c>SessionQueryError</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 它带一个**封闭**的分类码。</b> 上游用 TS 的 union 把码钉成闭集，本仓用枚举——
/// 目的相同：**没有"其他"这一类**。让调用方按码分支时能穷尽，不必猜。
/// </remarks>
public sealed class SessionQueryException : Exception
{
    /// <summary>构造一条查询失败。</summary>
    /// <param name="message">给人看的说明。</param>
    /// <param name="code">机器可路由的分类码。</param>
    public SessionQueryException(string message, SessionQueryErrorCode code)
        : base(message)
    {
        Code = code;
    }

    /// <summary>机器可路由的分类码。</summary>
    public SessionQueryErrorCode Code { get; }

    /// <summary>按上游的字母码构造（便于与上游日志对照）。</summary>
    /// <param name="message">给人看的说明。</param>
    /// <param name="wireCode">上游的 <c>SESSION_QUERY_*</c> 码。</param>
    /// <returns>异常。</returns>
    /// <exception cref="ArgumentOutOfRangeException">当码不被认识。</exception>
    /// <remarks>
    /// <b>⚠️ 不认识的码要抛，不能折成默认值。</b> 上游的码表是闭集；一个不认识的码说明
    /// 我们与上游版本对不上——**那时悄悄当成 InvalidQuery 会把版本差异伪装成一个用户错误**。
    /// </remarks>
    public static SessionQueryException FromWireCode(string message, string wireCode) =>
        new(message, ParseWireCode(wireCode));

    /// <summary>把上游的字母码解析成本仓的分类。</summary>
    /// <param name="wireCode">上游的 <c>SESSION_QUERY_*</c> 码。</param>
    /// <returns>分类。</returns>
    /// <exception cref="ArgumentOutOfRangeException">当码不被认识。</exception>
    public static SessionQueryErrorCode ParseWireCode(string wireCode) => wireCode switch
    {
        "SESSION_QUERY_ABORTED" => SessionQueryErrorCode.Aborted,
        "SESSION_QUERY_CORRUPT_SESSION" => SessionQueryErrorCode.CorruptSession,
        "SESSION_QUERY_EVENT_NOT_FOUND" => SessionQueryErrorCode.EventNotFound,
        "SESSION_QUERY_INDEX_FAILED" => SessionQueryErrorCode.IndexFailed,
        "SESSION_QUERY_INVALID_CONFIG" => SessionQueryErrorCode.InvalidConfig,
        "SESSION_QUERY_INVALID_CURSOR" => SessionQueryErrorCode.InvalidCursor,
        "SESSION_QUERY_INVALID_FILTER" => SessionQueryErrorCode.InvalidFilter,
        "SESSION_QUERY_INVALID_LIMIT" => SessionQueryErrorCode.InvalidLimit,
        "SESSION_QUERY_INVALID_QUERY" => SessionQueryErrorCode.InvalidQuery,
        "SESSION_QUERY_INVALID_LINEAGE" => SessionQueryErrorCode.InvalidLineage,
        "SESSION_QUERY_INVALID_SURFACE" => SessionQueryErrorCode.InvalidSurface,
        "SESSION_QUERY_INVALID_WINDOW" => SessionQueryErrorCode.InvalidWindow,
        "SESSION_QUERY_PERSISTENCE_FAILED" => SessionQueryErrorCode.PersistenceFailed,
        "SESSION_QUERY_SEARCH_DISABLED" => SessionQueryErrorCode.SearchDisabled,
        "SESSION_QUERY_SESSION_NOT_FOUND" => SessionQueryErrorCode.SessionNotFound,
        "SESSION_QUERY_STALE_CURSOR" => SessionQueryErrorCode.StaleCursor,
        "SESSION_QUERY_SOURCE_CONFLICT" => SessionQueryErrorCode.SourceConflict,
        _ => throw new ArgumentOutOfRangeException(
            nameof(wireCode), wireCode,
            "unknown session-query code: the local taxonomy is behind the upstream one"),
    };
}
