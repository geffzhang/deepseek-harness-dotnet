namespace Dsh.Llm.Replay;

using System.Text.RegularExpressions;

using Dsh.Ai;
using Dsh.Session.Json;

/// <summary>
/// 回放脚本里的 <c>{{session:N}}</c> 令牌（上游 <c>materializeSessionTokens</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它解决多会话场景里的 id 传递：</b>父会话的工具调用参数里可能写着"子代理的会话 id"
/// （那个 id 在录制时是真的、重放时是假的）。令牌让脚本写成 <c>started subagent {{session:2}}</c>，
/// 重放时换成**这一轮真实绑定出来的**那个 id。
/// </para>
/// <para>
/// <b>⚠️ 序号是 1 基，且与 <c>liveSessionIds</c> 的下标差一。</b> 上游写的是
/// <c>liveSessionIds[Number(ordinal) - 1]</c>——脚本作者看到的是"第 1 个会话"，
/// 而数组是 0 基。把这两者搞混会让第一个会话永远取不到。
/// </para>
/// <para>
/// <b>⚠️ 序号不能是 0，也不能有前导零。</b> 上游的正则是 <c>\{\{session:([1-9]\d*)\}\}</c>——
/// <c>{{session:0}}</c> 与 <c>{{session:01}}</c> **都不会被替换**。那不是漏了：
/// 0 基序号是脚本作者最可能写错的东西，让它**原样留在脚本里**（进而在会话日志里可见），
/// 比悄悄替换成别的会话安全得多。
/// </para>
/// <para>
/// <b>⚠️ 令牌指向的会话还没绑上时必须抛。</b> 静默跳过会让字面量 <c>{{session:2}}</c>
/// 进到模型内容里——而那看起来像一条正常消息，错误会推迟到很久以后。
/// </para>
/// </remarks>
public static partial class ReplaySessionTokens
{
    /// <summary>令牌前缀。</summary>
    public const string Open = "{{session:";

    /// <summary>判断一条条目里有没有令牌。</summary>
    /// <param name="entry">条目。</param>
    /// <returns>有令牌时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 只看可能承载令牌的字段</b>（增量文本、工具名与参数、块内文本、工具调用身份）。
    /// 把所有 chunk 整个 <c>ToString()</c> 一遍去搜子串会造一堆无用字符串，
    /// 而且它会把"类型名里恰好含 <c>session</c>"这种事也算进去。
    /// </remarks>
    public static bool ContainsToken(ReplayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry switch
        {
            ReplayEntry.ChunksEntry chunks => chunks.Chunks.Any(ChunkHasToken),
            ReplayEntry.ThrowEntry thrown => thrown.Chunks.Any(ChunkHasToken),
            ReplayEntry.HangEntry => false,
            _ => false,
        };
    }

    /// <summary>把一条条目里的令牌换成绑定的会话 id。</summary>
    /// <param name="entry">条目。</param>
    /// <param name="liveSessionIds">已绑定的会话 id（下标 0 对应 <c>{{session:1}}</c>）。</param>
    /// <returns>替换后的条目；没有令牌时返回原对象。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">令牌指向的会话还没绑上。</exception>
    public static ReplayEntry Materialize(ReplayEntry entry, IReadOnlyList<string?> liveSessionIds)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(liveSessionIds);

        return entry switch
        {
            ReplayEntry.ChunksEntry chunks => new ReplayEntry.ChunksEntry(
                [.. chunks.Chunks.Select(chunk => ReplaceChunk(chunk, liveSessionIds))]),
            ReplayEntry.ThrowEntry thrown => new ReplayEntry.ThrowEntry(
                [.. thrown.Chunks.Select(chunk => ReplaceChunk(chunk, liveSessionIds))],
                thrown.Message,
                thrown.Code,
                thrown.Accepted),
            _ => entry,
        };
    }

    /// <summary>替换一个字符串里的全部令牌。</summary>
    /// <param name="text">原文。</param>
    /// <param name="liveSessionIds">已绑定的会话 id。</param>
    /// <returns>替换后的文本。</returns>
    /// <exception cref="InvalidOperationException">令牌指向的会话还没绑上。</exception>
    /// <remarks>
    /// <b>⚠️ 只替换 <c>[1-9]\d*</c>，且序号 1 基。</b> 见类型注释里的两条理由。
    /// </remarks>
    public static string Replace(string text, IReadOnlyList<string?> liveSessionIds)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(liveSessionIds);

        return TokenPattern().Replace(text, match =>
        {
            var ordinal = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var live = ordinal - 1 < liveSessionIds.Count ? liveSessionIds[ordinal - 1] : null;
            if (live is null)
            {
                throw new InvalidOperationException(
                    $"llm-replay: session token {{{{session:{ordinal}}}}} was used before that recorded session bound");
            }

            return live;
        });
    }

    /// <summary>令牌的正则（<c>{{session:N}}</c>，N 为 1 起的正整数）。</summary>
    /// <returns>正则。</returns>
    [GeneratedRegex(@"\{\{session:([1-9]\d*)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    /// <summary>判断一个 chunk 有没有令牌。</summary>
    /// <param name="chunk">chunk。</param>
    /// <returns>有令牌时为 <see langword="true"/>。</returns>
    private static bool ChunkHasToken(StreamChunk chunk) => chunk switch
    {
        TextDeltaChunk text => Has(text.Text),
        ReasoningDeltaChunk reasoning => Has(reasoning.Text),
        ToolCallDeltaChunk tool => Has(tool.ArgumentsDelta) || Has(tool.Name),
        BlockStartChunk start => Has(start.BlockType),
        BlockEndChunk end => HasBlock(end.Block),
        _ => false,
    };

    /// <summary>替换一个 chunk 里的令牌。</summary>
    /// <param name="chunk">chunk。</param>
    /// <param name="liveSessionIds">已绑定的会话 id。</param>
    /// <returns>替换后的 chunk；没有令牌时返回原对象。</returns>
    /// <exception cref="InvalidOperationException">
    /// 认不出的 chunk 类型**且它可能携带字符串**——这里显式报错而不是静默放过。
    /// </exception>
    /// <remarks>
    /// <b>⚠️ 这个 switch 是穷举的，漏一个类型要报错而不是沉默。</b> 静默放过会让
    /// "我加了新 chunk 类型但忘了这里"表现为**令牌没被替换**——而那种错误会一路带到
    /// 会话日志里，看起来像一条正常消息。
    /// </remarks>
    private static StreamChunk ReplaceChunk(StreamChunk chunk, IReadOnlyList<string?> liveSessionIds)
    {
        // ⚠️ **守卫只决定"要不要替换"，不决定"认不认识"。**
        //    第一版把 `when Has(...)` 写进 case，于是"没有令牌的 TextDeltaChunk"
        //    落进 `_` 抛了错——判据当场抓住（§626）。区分这两件事：
        //    · 这几种类型**认识**（它们可有字符串），有令牌就替换、没有就原样；
        //    · 其余类型在下面的 `_` 里报错，那才是"我不认识它，可能藏令牌"。
        return chunk switch
        {
            TextDeltaChunk text => Has(text.Text)
                ? text with { Text = Replace(text.Text, liveSessionIds) }
                : chunk,
            ReasoningDeltaChunk reasoning => Has(reasoning.Text)
                ? reasoning with { Text = Replace(reasoning.Text, liveSessionIds) }
                : chunk,
            ToolCallDeltaChunk tool when Has(tool.ArgumentsDelta) || Has(tool.Name) => tool with
            {
                ArgumentsDelta = Has(tool.ArgumentsDelta)
                    ? Replace(tool.ArgumentsDelta, liveSessionIds)
                    : tool.ArgumentsDelta,
                Name = Has(tool.Name) ? Replace(tool.Name!, liveSessionIds) : tool.Name,
            },
            ToolCallDeltaChunk => chunk,
            BlockStartChunk start => Has(start.BlockType)
                ? start with { BlockType = Replace(start.BlockType, liveSessionIds) }
                : chunk,
            BlockEndChunk end when HasBlock(end.Block) =>
                end with { Block = ReplaceBlock(end.Block, liveSessionIds) },
            BlockEndChunk => chunk,
            UsageChunk or FinishChunk => chunk,
            _ => throw new InvalidOperationException(
                $"replay chunk type \"{chunk.GetType().Name}\" has no session-token replacement; "
                + "add it here rather than letting a token leak into the transcript"),
        };
    }

    /// <summary>替换一个内容块里的令牌。</summary>
    /// <param name="block">内容块。</param>
    /// <param name="liveSessionIds">已绑定的会话 id。</param>
    /// <returns>替换后的块；没有令牌时返回原对象。</returns>
    private static ContentBlock ReplaceBlock(ContentBlock block, IReadOnlyList<string?> liveSessionIds) => block switch
    {
        TextBlock text when Has(text.Text) => text with { Text = Replace(text.Text, liveSessionIds) },
        ReasoningBlock reasoning when Has(reasoning.Text) =>
            reasoning with { Text = Replace(reasoning.Text, liveSessionIds) },
        ToolCallBlock tool => tool with
        {
            Name = Has(tool.Name) ? Replace(tool.Name, liveSessionIds) : tool.Name,
            Arguments = Has(tool.Arguments) ? Replace(tool.Arguments, liveSessionIds) : tool.Arguments,
        },
        ToolAdditionBlock addition when Has(addition.ToolName) =>
            addition with { ToolName = Replace(addition.ToolName, liveSessionIds) },
        ToolRemovalBlock removal when Has(removal.ToolName) =>
            removal with { ToolName = Replace(removal.ToolName, liveSessionIds) },
        _ => block,
    };

    /// <summary>判断一个内容块有没有令牌。</summary>
    /// <param name="block">内容块。</param>
    /// <returns>有令牌时为 <see langword="true"/>。</returns>
    private static bool HasBlock(ContentBlock block) => block switch
    {
        TextBlock text => Has(text.Text),
        ReasoningBlock reasoning => Has(reasoning.Text),
        ToolCallBlock tool => Has(tool.Name) || Has(tool.Arguments),
        ToolAdditionBlock addition => Has(addition.ToolName),
        ToolRemovalBlock removal => Has(removal.ToolName),
        _ => false,
    };

    /// <summary>判断一个字符串里有没有令牌。</summary>
    /// <param name="text">文本。</param>
    /// <returns>有令牌时为 <see langword="true"/>。</returns>
    private static bool Has(string? text) =>
        text is not null && text.Contains(Open, StringComparison.Ordinal);
}
