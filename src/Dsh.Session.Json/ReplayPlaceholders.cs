namespace Dsh.Session.Json;

using System.Text;
using System.Text.RegularExpressions;

using Dsh.Ai;

/// <summary>
/// 回放脚本里的 <c>{{fromRequest:…}}</c> 占位符（上游 <c>resolveScriptedEntry</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它解决一个具体问题：</b>有些脚本参数**静态文件写不出来**——比如模型必须回显的那个
/// 随机生成的目标 id。占位符让脚本在重放时去**活的请求消息**里把值捞出来。
/// </para>
/// <para>
/// <b>语料 = 请求消息里全部字符串叶子，按遍历顺序用换行连接。</b> 上游的做法是
/// <c>collectStrings(messages)</c> 然后 <c>join('\n')</c>；本仓走"先编码成 JSON、再收集叶子"，
/// 因为消息是强类型 record，没有"任意字符串叶子"这种说法。
/// </para>
/// <para>
/// <b>⚠️ 三条规则，每条都有非平凡的后果：</b>
/// </para>
/// <list type="number">
/// <item><b>同一个模式在语料里出现多次时，取<em>最后</em>一次匹配。</b> 不是第一次——
/// 会话里同一个 id 可能在很早的轮次出现过一次、在最近的请求里又出现一次，
/// 而重放要的是**最近那次**（那是模型刚刚看到的）。</item>
/// <item><b>有捕获组就取第一组，没有就取整段匹配。</b> 这让"从一段已知文本里抠出一个值"
/// 成为可能，而不必让模式本身只匹配那个值。</item>
/// <item><b>占位符以连续的 <c>}</c> 之后最后两个结尾。</b> 因为正则可以以花括号量词结尾
/// （<c>[0-9a-f]{4}</c>）——按"第一个 <c>}}</c>" 找会在量词那里提前截断，
/// 切出一个残缺的模式。</item>
/// </list>
/// <para>
/// <b>⚠️ 三种失败都 fail-loud：</b>模式非法、模式在语料里没匹配到、占位符没闭合。
/// 静默跳过会让脚本带着字面量 <c>{{fromRequest:…}}</c> 进入重放，而那在会话日志里
/// 看起来像一条正常消息——**错误会被推迟到很久以后才显形**。
/// </para>
/// </remarks>
public static partial class ReplayPlaceholders
{
    /// <summary>占位符开头。</summary>
    public const string Open = "{{fromRequest:";

    /// <summary>占位符结尾。</summary>
    public const string Close = "}}";

    /// <summary>把请求消息的字符串叶子收集成语料。</summary>
    /// <param name="messages">活的请求消息。</param>
    /// <returns>按遍历顺序用换行连接的语料。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messages"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 走"编码成 JSON 再收集叶子"这条路，是为了与上游等价。</b> 上游对消息对象
    /// 直接递归 <c>Object.values</c>；本仓的消息是强类型 record，没有等价的可枚举成员，
    /// 而它的 <b>JSON 形态</b>恰好就是上游看到的那个对象。
    /// </remarks>
    public static string CollectCorpus(IReadOnlyList<Message> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var leaves = new List<string>();
        foreach (var message in messages)
        {
            CollectLeaves(MessageJson.Encode(message), leaves);
        }

        return string.Join('\n', leaves);
    }

    /// <summary>解析一条脚本条目里的全部占位符。</summary>
    /// <param name="entry">要重放的条目（chunk 序列）。</param>
    /// <param name="corpus">语料。</param>
    /// <returns>解析后的 chunk 序列。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 模式非法、模式没匹配到、或占位符没闭合。
    /// </exception>
    public static IReadOnlyList<StreamChunk> Resolve(IReadOnlyList<StreamChunk> entry, string corpus)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(corpus);

        var resolved = new List<StreamChunk>(entry.Count);
        foreach (var chunk in entry)
        {
            resolved.Add(SubstituteChunk(chunk, corpus));
        }

        return resolved;
    }

    /// <summary>判断一条条目里有没有占位符。</summary>
    /// <param name="entry">chunk 序列。</param>
    /// <returns>有占位符时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 只看文本/参数增量与工具名</b>——那些是脚本里唯一可能承载占位符的字段。
    /// 把每个 chunk 整个 `ToString()` 一遍去搜子串，会在内存里造出一堆无用字符串，
    /// 而且对不上"占位符只可能出现在字符串字段里"这件事。
    /// </remarks>
    public static bool ContainsPlaceholder(IReadOnlyList<StreamChunk> entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        foreach (var chunk in entry)
        {
            if (chunk switch
            {
                TextDeltaChunk text => text.Text.Contains(Open, StringComparison.Ordinal),
                ReasoningDeltaChunk reasoning => reasoning.Text.Contains(Open, StringComparison.Ordinal),
                ToolCallDeltaChunk tool => tool.ArgumentsDelta.Contains(Open, StringComparison.Ordinal)
                    || (tool.Name?.Contains(Open, StringComparison.Ordinal) ?? false),
                _ => false,
            })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>替换一个 chunk 里的占位符。</summary>
    /// <param name="chunk">原 chunk。</param>
    /// <param name="corpus">语料。</param>
    /// <returns>替换后的 chunk；没有占位符时返回原对象。</returns>
    private static StreamChunk SubstituteChunk(StreamChunk chunk, string corpus) => chunk switch
    {
        TextDeltaChunk text when text.Text.Contains(Open, StringComparison.Ordinal) =>
            text with { Text = Substitute(text.Text, corpus) },
        ReasoningDeltaChunk reasoning when reasoning.Text.Contains(Open, StringComparison.Ordinal) =>
            reasoning with { Text = Substitute(reasoning.Text, corpus) },
        ToolCallDeltaChunk tool when tool.ArgumentsDelta.Contains(Open, StringComparison.Ordinal)
            || (tool.Name?.Contains(Open, StringComparison.Ordinal) ?? false) =>
            tool with
            {
                ArgumentsDelta = tool.ArgumentsDelta.Contains(Open, StringComparison.Ordinal)
                    ? Substitute(tool.ArgumentsDelta, corpus)
                    : tool.ArgumentsDelta,
                Name = tool.Name?.Contains(Open, StringComparison.Ordinal) ?? false
                    ? Substitute(tool.Name!, corpus)
                    : tool.Name,
            },
        _ => chunk,
    };

    /// <summary>替换一个字符串里的全部占位符。</summary>
    /// <param name="text">原文。</param>
    /// <param name="corpus">语料。</param>
    /// <returns>替换后的文本。</returns>
    /// <exception cref="InvalidOperationException">占位符没闭合。</exception>
    private static string Substitute(string text, string corpus)
    {
        var result = new StringBuilder(text.Length);
        var cursor = 0;

        while (true)
        {
            var open = text.IndexOf(Open, cursor, StringComparison.Ordinal);
            if (open < 0)
            {
                result.Append(text, cursor, text.Length - cursor);
                return result.ToString();
            }

            var close = text.IndexOf(Close, open + Open.Length, StringComparison.Ordinal);
            if (close < 0)
            {
                throw new InvalidOperationException(
                    $"llm-replay: fromRequest placeholder is unterminated in {Quote(text)}");
            }

            // ⚠️ **连续的 `}` 之后最后两个才是结尾。** 模式可以以花括号量词结尾
            //    （`[0-9a-f]{4}`），按"第一个 `}}`" 找会在量词那里提前截断，
            //    切出一个残缺的模式——那会让匹配失败，而失败信息指向的是"没匹配到"，
            //    **根本看不出是切错了**。
            while (close + Close.Length < text.Length && text[close + Close.Length] == '}')
            {
                close += 1;
            }

            var pattern = text[(open + Open.Length)..close];
            result.Append(text, cursor, open - cursor);
            result.Append(ResolveFromRequest(pattern, corpus));
            cursor = close + Close.Length;
        }
    }

    /// <summary>用一条模式在语料里取值；**最后一次匹配**胜出。</summary>
    /// <param name="pattern">正则模式。</param>
    /// <param name="corpus">语料。</param>
    /// <returns>第一捕获组，或（没有捕获组时）整段匹配。</returns>
    /// <exception cref="InvalidOperationException">模式非法或没匹配到。</exception>
    private static string ResolveFromRequest(string pattern, string corpus)
    {
        Regex regex;
        try
        {
            // ⚠️ `CultureInvariant`：模式来自数据文件，不该受当前区域设置影响。
            regex = new Regex(pattern, RegexOptions.CultureInvariant);
        }
        catch (ArgumentException error)
        {
            throw new InvalidOperationException(
                $"llm-replay: fromRequest has an invalid pattern {Quote(pattern)}: {error.Message}", error);
        }

        Match? last = null;
        foreach (Match match in regex.Matches(corpus))
        {
            last = match;
        }

        if (last is null)
        {
            throw new InvalidOperationException(
                $"llm-replay: fromRequest pattern {Quote(pattern)} matched nothing in the request");
        }

        // ⚠️ 有捕获组取第一组，没有取整段。空捕获组（组存在但没参与匹配）按整段处理——
        //    上游写的是 `last[1] ?? last[0]`，而 JS 里"组没参与匹配"是 `undefined`。
        return last.Groups.Count > 1 && last.Groups[1].Success
            ? last.Groups[1].Value
            : last.Value;
    }

    /// <summary>收集一个 JSON 值的全部字符串叶子，按遍历顺序。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="leaves">收集目标。</param>
    private static void CollectLeaves(Format.SessionJsonValue value, List<string> leaves)
    {
        switch (value)
        {
            case Format.SessionJsonString text:
                leaves.Add(text.Value);
                break;
            case Format.SessionJsonArray array:
                foreach (var item in array.Items)
                {
                    CollectLeaves(item, leaves);
                }

                break;
            case Format.SessionJsonObject @object:
                foreach (var entry in @object.Entries)
                {
                    CollectLeaves(entry.Value, leaves);
                }

                break;
            default:
                break;
        }
    }

    /// <summary>给诊断里的模式加引号（上游用 <c>JSON.stringify</c>）。</summary>
    /// <param name="text">文本。</param>
    /// <returns>带引号的文本。</returns>
    private static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
