namespace Dsh.Infra;

/// <summary>web_search / web_fetch 两种卡片。</summary>
public enum WebBlockKind
{
    Search,
    Fetch,
}

/// <summary>search 卡片在给定 answer/sources/truncated 下的结构投影。</summary>
public sealed record WebSearchView(
    string DataWeb,
    bool Empty,
    bool AnswerVisible,
    bool SourcesVisible,
    bool TruncatedVisible);

/// <summary>fetch 卡片在给定 status/truncated 下的结构投影。</summary>
public sealed record WebFetchView(
    string DataWeb,
    string StatusText,
    bool TruncatedVisible);

/// <summary>
/// WebBlock 的纯规则：search/fetch 分支与 data-web 协议串、空卡片判定、
/// answer/snippet/published 的非空串显示、1-based 引用序号、截断标记与
/// HTTP 状态文本。safeHref/linkLabel 在 §969 已落库，本片不重实现。
/// 不含 React、Markdown 渲染、SafeLink 与 CSS 模块。
/// </summary>
public static class WebBlockRules
{
    /// <summary>search 卡片的 data-web 值。</summary>
    public const string SearchDataWeb = "search";

    /// <summary>fetch 卡片的 data-web 值。</summary>
    public const string FetchDataWeb = "fetch";

    /// <summary>kind 决定 data-web 协议串。</summary>
    public static string DataWeb(WebBlockKind kind) =>
        kind == WebBlockKind.Search ? SearchDataWeb : FetchDataWeb;

    /// <summary>answer 只有非 null/空串才算有内容；空白串仍显示。</summary>
    public static bool HasAnswer(string? answer) => !string.IsNullOrEmpty(answer);

    /// <summary>sources 数量大于 0 才有来源列表。</summary>
    public static bool HasSources(int sourceCount) => sourceCount > 0;

    /// <summary>没有 answer 且没有 sources 时渲染 no-results 卡片。</summary>
    public static bool EmptySearch(string? answer, int sourceCount) =>
        !HasAnswer(answer) && !HasSources(sourceCount);

    /// <summary>引用序号是 1-based 的列表位置。</summary>
    public static int SourceOrdinal(int index) => index + 1;

    /// <summary>snippet 只有非 null/空串才显示；空白串仍显示。</summary>
    public static bool SnippetVisible(string? snippet) => !string.IsNullOrEmpty(snippet);

    /// <summary>publishedAt 只有非 null/空串才显示；空白串仍显示。</summary>
    public static bool PublishedVisible(string? publishedAt) => !string.IsNullOrEmpty(publishedAt);

    /// <summary>truncated 标记原样透传。</summary>
    public static bool TruncatedVisible(bool truncated) => truncated;

    /// <summary>fetch 状态行是本地化 http 标签 + 空格 + 状态码。</summary>
    public static string StatusText(string httpLabel, int statusCode) => $"{httpLabel} {statusCode}";

    /// <summary>search 卡片投影。</summary>
    public static WebSearchView ProjectSearch(string? answer, int sourceCount, bool truncated)
    {
        var empty = EmptySearch(answer, sourceCount);
        return new WebSearchView(
            DataWeb(WebBlockKind.Search),
            empty,
            HasAnswer(answer),
            !empty,
            TruncatedVisible(truncated));
    }

    /// <summary>fetch 卡片投影。</summary>
    public static WebFetchView ProjectFetch(string httpLabel, int statusCode, bool truncated) =>
        new WebFetchView(
            DataWeb(WebBlockKind.Fetch),
            StatusText(httpLabel, statusCode),
            TruncatedVisible(truncated));
}
