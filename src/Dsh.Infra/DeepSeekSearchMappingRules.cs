namespace Dsh.Infra;

/// <summary>Anthropic 响应中的一个引用。</summary>
public sealed record DeepSeekCitation(string? Url, string? CitedText);

/// <summary>Anthropic 响应中的一个原生搜索结果项。</summary>
public sealed record DeepSeekSearchItem(
    string Type,
    string Url,
    string? Title = null,
    string? PageAge = null);

/// <summary>Anthropic 响应中的一个 content block。</summary>
public sealed record DeepSeekContentBlock(
    string Type,
    IReadOnlyList<DeepSeekCitation>? Citations = null,
    IReadOnlyList<DeepSeekSearchItem>? Content = null);

/// <summary>Anthropic Messages 响应体。</summary>
public sealed record DeepSeekAnthropicResponse(
    IReadOnlyList<DeepSeekContentBlock>? Content = null);

/// <summary>DeepSeek 原生搜索的引用拼接与归一化。</summary>
public static class DeepSeekSearchMappingRules
{
    /// <summary>从 text block 的 citations 建 url → cited_text；首次出现获胜。</summary>
    public static IReadOnlyDictionary<string, string> CitationSnippets(
        IReadOnlyList<DeepSeekContentBlock>? blocks)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in blocks ?? [])
        {
            if (block.Type != "text") continue;
            foreach (var cite in block.Citations ?? [])
            {
                if (string.IsNullOrEmpty(cite.Url) || string.IsNullOrEmpty(cite.CitedText)) continue;
                if (!map.ContainsKey(cite.Url)) map[cite.Url] = cite.CitedText;
            }
        }
        return map;
    }

    /// <summary>把搜索结果块接到引用片段上，按 url 去重。</summary>
    public static WebSearchResult MapAnthropicResponse(DeepSeekAnthropicResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var blocks = response.Content ?? [];
        var resultBlocks = blocks.Where(block => block.Type == "web_search_tool_result").ToArray();
        if (resultBlocks.Length == 0)
            throw new ArgumentException("DeepSeek returned no web_search_tool_result blocks");

        var snippets = CitationSnippets(blocks);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sources = new List<WebSearchSource>();
        foreach (var block in resultBlocks)
        {
            foreach (var item in block.Content ?? [])
            {
                if (item.Type != "web_search_result" || string.IsNullOrEmpty(item.Url)) continue;
                if (!seen.Add(item.Url)) continue;
                snippets.TryGetValue(item.Url, out var snippet);
                sources.Add(new WebSearchSource(
                    item.Url,
                    string.IsNullOrEmpty(item.Title) ? null : item.Title,
                    string.IsNullOrEmpty(snippet) ? null : snippet,
                    string.IsNullOrEmpty(item.PageAge) ? null : item.PageAge));
            }
        }
        return new WebSearchResult(sources, false);
    }
}
