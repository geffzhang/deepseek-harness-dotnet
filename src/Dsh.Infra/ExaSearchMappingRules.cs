namespace Dsh.Infra;

/// <summary>Exa 响应里的一条结果。</summary>
public sealed record ExaResult(
    string Url,
    string? Title = null,
    string? PublishedDate = null,
    IReadOnlyList<string>? Highlights = null);

/// <summary>归一化后的一个来源。</summary>
public sealed record WebSearchSource(
    string Url,
    string? Title,
    string? Snippet,
    string? PublishedAt);

/// <summary>归一化后的搜索结果。</summary>
public sealed record WebSearchResult(
    IReadOnlyList<WebSearchSource> Sources,
    bool Truncated,
    string? Content = null);

/// <summary>Exa 搜索的映射可用性与纯映射。</summary>
public static class ExaSearchMappingRules
{
    /// <summary>把一条 Exa 结果映射成来源；没有可用摘要就丢弃。</summary>
    public static WebSearchSource? MapResult(ExaResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var snippet = result.Highlights?.FirstOrDefault(
            highlight => !string.IsNullOrWhiteSpace(highlight));
        if (snippet is null) return null;
        return new WebSearchSource(
            result.Url,
            string.IsNullOrEmpty(result.Title) ? null : result.Title,
            snippet,
            string.IsNullOrEmpty(result.PublishedDate) ? null : result.PublishedDate);
    }

    /// <summary>把 Exa 响应映射成搜索结果；无摘要条目被过滤掉。</summary>
    public static WebSearchResult MapResponse(IReadOnlyList<ExaResult>? results)
    {
        var sources = (results ?? [])
            .Select(MapResult)
            .Where(source => source is not null)
            .Cast<WebSearchSource>()
            .ToArray();
        return new WebSearchResult(sources, false);
    }

    /// <summary>凭据与数值配置都能被 Exa 请求接受。</summary>
    public static bool IsAvailable(
        string? apiKey,
        string? baseUrl,
        long highlightsPerResult,
        long? numResults = null)
    {
        if (string.IsNullOrEmpty(apiKey)) return false;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Scheme)) return false;
        return IsPositiveInteger(highlightsPerResult)
            && (numResults is null || IsPositiveInteger(numResults.Value));
    }

    private static bool IsPositiveInteger(long value) => value > 0;
}
