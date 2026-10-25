namespace Dsh.TestSupport.Normalization;

using Dsh.TestSupport.Json;

/// <summary>字符串与 JSON 值的脱敏：替换易变值、保留语义载荷。</summary>
/// <remarks>
/// <para>
/// 对应上游 <c>normalize.ts</c> 的 <c>scrubString</c> / <c>scrubValue</c> /
/// <c>replaceCwd</c> / <c>tokenizeFixtureString</c> 一族。顺序**是契约**，不是实现细节：
/// </para>
/// <list type="number">
/// <item><description>先换 cwd（长拼写优先），再塌 <c>/private{{cwd}}</c> 残留；</description></item>
/// <item><description>canonical 模式下才规整 cwd 之下的分隔符；</description></item>
/// <item><description>再换 spill 定位；</description></item>
/// <item><description>事件读出区域的时间与省略字节**只在这段围栏里**替换——邻居、模型、bash 与无关工具文本必须保持可见，它们才是回归信号；</description></item>
/// <item><description>最后才在 legacy 模式换会话 id 与任意 UUID。</description></item>
/// </list>
/// <para>
/// 提前换 UUID 会把 cwd 里的十六进制段先吃掉，整条路径就再也匹配不上 cwd 拼写了。
/// </para>
/// </remarks>
internal static class Scrubber
{
    /// <summary>脱敏一个字符串。</summary>
    /// <param name="value">输入。</param>
    /// <param name="ctx">归一化上下文。</param>
    /// <param name="cwdPathMode">分隔符模式。</param>
    /// <param name="identityMode">身份脱敏模式。</param>
    /// <returns>脱敏后的字符串。</returns>
    public static string ScrubString(
        string value,
        NormalizeContext ctx,
        CwdPathMode cwdPathMode,
        IdentityMode identityMode)
    {
        var output = ReplaceCwd(value, ctx, NormalizationTokens.Cwd);

        // macOS 的 /tmp → /private/tmp、/var → /private/var 是符号链接：会话头的 cwd 可能不带
        // /private 前缀，而 fs 工具解析出来的带。两边都试过之后，还要把残留的前缀形态塌掉。
        output = JsText.ReplaceAll(output, "/private" + NormalizationTokens.Cwd, NormalizationTokens.Cwd);

        if (cwdPathMode == CwdPathMode.Canonical)
        {
            output = JsPatterns.CwdRootedPath.Replace(
                output, static match => match.Value.Replace('\\', '/'));
            output = CanonicalizeEmbeddedPaths(output);
        }

        output = JsPatterns.LocalSpillPath.Replace(
            output, static match => NormalizationTokens.SpillLocator(match.Groups[1].Value));
        output = JsPatterns.SnapshotSpillPath.Replace(
            output, static match => NormalizationTokens.SpillLocator(match.Groups[1].Value));

        if (JsPatterns.EventReadTargetRegion.IsMatch(output))
        {
            // 只替第一个：一次日志里可能出现多个「Session … — …」信封，上游的无 g 标志 replace
            // 只动头部这一个，其余保持原样。
            output = JsPatterns.EventReadTargetRegion.Replace(
                output,
                static target => JsPatterns.EmbeddedEventTime.Replace(
                    target.Value, "${1}" + NormalizationTokens.EventTime),
                count: 1);
            output = JsPatterns.EventReadOmittedBytes.Replace(
                output,
                static match => match.Groups[1].Value + NormalizationTokens.EventOmittedBytes + match.Groups[2].Value);
        }

        if (identityMode == IdentityMode.Legacy)
        {
            foreach (var sessionId in ctx.SessionIds)
            {
                if (sessionId.Length == 0)
                {
                    continue;
                }

                output = JsText.ReplaceAll(output, sessionId, NormalizationTokens.SessionId);
            }

            output = JsPatterns.Uuid.Replace(output, NormalizationTokens.SessionId);
        }

        return output;
    }

    /// <summary>递归脱敏一个已解析的 JSON 值（字符串替换、结构保留）。</summary>
    /// <param name="value">输入值。</param>
    /// <param name="ctx">归一化上下文。</param>
    /// <param name="cwdPathMode">分隔符模式。</param>
    /// <param name="identityMode">身份脱敏模式。</param>
    /// <param name="key">该值在父对象里的键名（根为 <see langword="null"/>）。</param>
    /// <returns>脱敏后的新值；数字、布尔与 <c>null</c> 原样返回。</returns>
    /// <remarks>
    /// 数组元素的递归**不传键名**——上游 <c>value.map(v =&gt; scrubValue(v, ...))</c> 就是这样，
    /// 于是 <c>{a:[{messageId}]}</c> 里的 <c>messageId</c> 仍会被当作普通字符串处理。
    /// 键名只沿对象成员传递一层。
    /// </remarks>
    public static JsonValue ScrubValue(
        JsonValue value,
        NormalizeContext ctx,
        CwdPathMode cwdPathMode,
        IdentityMode identityMode,
        string? key = null)
    {
        switch (value)
        {
            case JsonString text:
            {
                if (identityMode == IdentityMode.Legacy && key == "messageId")
                {
                    return new JsonString(NormalizationTokens.MessageId);
                }

                var scrubbed = ScrubString(text.Value, ctx, cwdPathMode, identityMode);
                return new JsonString(cwdPathMode == CwdPathMode.Canonical && key == "path"
                    ? scrubbed.Replace('\\', '/')
                    : scrubbed);
            }

            case JsonArray array:
            {
                var items = new List<JsonValue>(array.Count);
                foreach (var item in array.Items)
                {
                    items.Add(ScrubValue(item, ctx, cwdPathMode, identityMode));
                }

                return new JsonArray(items);
            }

            case JsonObject instance:
            {
                var output = JsonObject.Create();
                foreach (var member in instance.Members)
                {
                    output.Set(member.Key, ScrubValue(member.Value, ctx, cwdPathMode, identityMode, member.Key));
                }

                // usage_update 的 used 是逐次变化的计数，但只有它是数字时才替换：
                // 若上游已经把这里脱敏成 token，重复运行必须**幂等**（替换结果仍等于自身）。
                if (instance.GetString("sessionUpdate") == "usage_update"
                    && instance.Get("used") is JsonNumber)
                {
                    output.Set("used", new JsonString(NormalizationTokens.UsedTokens));
                }

                return output;
            }

            default:
                return value;
        }
    }

    /// <summary>把每个已知 cwd 拼写替换成同一个稳定记号。</summary>
    /// <param name="value">输入。</param>
    /// <param name="ctx">归一化上下文。</param>
    /// <param name="replacement">替换文本。</param>
    /// <returns>替换结果。</returns>
    public static string ReplaceCwd(string value, NormalizeContext ctx, string replacement)
    {
        var output = value;
        foreach (var spelling in CwdSpellings(ctx))
        {
            output = ReplaceCwdSpelling(output, spelling, replacement);
        }

        return output;
    }

    /// <summary>取出该运行的全部 cwd 拼写，最长优先。</summary>
    /// <param name="ctx">归一化上下文。</param>
    /// <returns>去重后的拼写列表。</returns>
    /// <remarks>
    /// 排序必须**稳定**：等长拼写保持给定顺序，否则同一输入的产出会随排序实现变化。
    /// 所以用 <c>OrderByDescending</c>（稳定）而不是 <c>List.Sort</c>（不稳定）。
    /// </remarks>
    public static IReadOnlyList<string> CwdSpellings(NormalizeContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var spellings = new List<string>();
        foreach (var candidate in new[] { ctx.Cwd }.Concat(ctx.CwdAliases))
        {
            if (candidate.Length > 0 && !spellings.Contains(candidate, StringComparer.Ordinal))
            {
                spellings.Add(candidate);
            }
        }

        var withMacAliases = new List<string>(spellings);
        foreach (var spelling in spellings)
        {
            if (spelling.StartsWith('/') && !spelling.StartsWith("/private/", StringComparison.Ordinal))
            {
                var alias = "/private" + spelling;
                if (!withMacAliases.Contains(alias, StringComparer.Ordinal))
                {
                    withMacAliases.Add(alias);
                }
            }
        }

        return [.. withMacAliases.OrderByDescending(spelling => spelling.Length)];
    }

    /// <summary>对 JSON 值递归替换 cwd 拼写，其余值原样保留。</summary>
    /// <param name="value">输入值。</param>
    /// <param name="ctx">归一化上下文。</param>
    /// <param name="basename">cwd 的最后一段。</param>
    /// <returns>替换后的新值。</returns>
    public static JsonValue TokenizeFixtureValue(JsonValue value, NormalizeContext ctx, string basename)
    {
        switch (value)
        {
            case JsonString text:
                return new JsonString(TokenizeFixtureString(text.Value, ctx, basename));

            case JsonArray array:
            {
                var items = new List<JsonValue>(array.Count);
                foreach (var item in array.Items)
                {
                    items.Add(TokenizeFixtureValue(item, ctx, basename));
                }

                return new JsonArray(items);
            }

            case JsonObject instance:
            {
                var output = JsonObject.Create();
                foreach (var member in instance.Members)
                {
                    output.Set(member.Key, TokenizeFixtureValue(member.Value, ctx, basename));
                }

                return output;
            }

            default:
                return value;
        }
    }

    /// <summary>对单个字符串替换 cwd 拼写，含"任意绝对路径末尾是基名"的宽松形态。</summary>
    /// <param name="value">输入。</param>
    /// <param name="ctx">归一化上下文。</param>
    /// <param name="basename">cwd 的最后一段。</param>
    /// <returns>替换结果。</returns>
    /// <remarks>
    /// 两步：先按已知拼写精确替换；再兜住"同一个工作区被换了个前缀报告"的情况
    /// （同一个 git 工作区经不同挂载点或 junction 访问）。第二步靠基名匹配，
    /// 所以调用方必须显式选择——这条路径只用于夹具记号化，不用于行为比对。
    /// </remarks>
    public static string TokenizeFixtureString(string value, NormalizeContext ctx, string basename)
    {
        var exact = ReplaceCwd(value, ctx, NormalizationTokens.Cwd);
        var absolute = JsPatterns.AbsoluteCwd(basename).Replace(exact, NormalizationTokens.Cwd);
        return JsText.ReplaceAll(absolute, "/private" + NormalizationTokens.Cwd, NormalizationTokens.Cwd);
    }

    /// <summary>只规整生成式路径标记里的分隔符。</summary>
    private static string CanonicalizeEmbeddedPaths(string value)
    {
        var output = JsPatterns.PathTag.Replace(
            value,
            static match => match.Groups[1].Value
                            + match.Groups[2].Value.Replace('\\', '/')
                            + match.Groups[3].Value);
        return JsPatterns.AdditionalInstructionsPath.Replace(
            output,
            static match => match.Groups[1].Value + match.Groups[2].Value.Replace('\\', '/'));
    }

    /// <summary>
    /// 替换一个 cwd 拼写，但不误伤"仅仅共享前缀"的更长路径段。
    /// </summary>
    /// <param name="value">输入。</param>
    /// <param name="spelling">cwd 的一种拼写。</param>
    /// <param name="replacement">替换文本。</param>
    /// <returns>替换结果。</returns>
    private static string ReplaceCwdSpelling(string value, string spelling, string replacement)
    {
        var cursor = 0;
        // 上游用 `out += …` 在循环里拼串，产出一致但要 O(n²) 拷贝；会话日志可达数 MB，
        // 这里换成 StringBuilder——纯拼接，逐字节结果不变。
        var output = new System.Text.StringBuilder(value.Length);
        while (cursor < value.Length)
        {
            var match = value.IndexOf(spelling, cursor, StringComparison.Ordinal);
            if (match < 0)
            {
                output.Append(value, cursor, value.Length - cursor);
                break;
            }

            var end = match + spelling.Length;
            if (IsCwdMatch(value, match, spelling.Length))
            {
                output.Append(value, cursor, match - cursor).Append(replacement);
            }
            else
            {
                output.Append(value, cursor, end - cursor);
            }

            cursor = end;
        }

        return output.ToString();
    }

    /// <summary>一处 cwd 内嵌匹配是否正好落在路径／文本边界上。</summary>
    private static bool IsCwdMatch(string value, int start, int length)
    {
        var before = start > 0 ? value[start - 1] : (char?)null;
        var afterIndex = start + length;
        var after = afterIndex < value.Length ? value[afterIndex] : (char?)null;
        var afterPunctuation = afterIndex + 1 < value.Length ? value[afterIndex + 1] : (char?)null;

        var startsAtBoundary = before is null
                               || JsPatterns.IsPathTextBoundary(before.Value)
                               || JsPatterns.FileUriPathPrefix.IsMatch(value[..start]);

        // 结尾允许 '.'，但要求再下一个字符也是边界（或串尾）——即 "…/work." 收句号可以，
        // "…/work.txt" 这种"更长文件名共享前缀"不行。
        var endsAtBoundary = after is null
                             || after == '/'
                             || after == '\\'
                             || JsPatterns.IsPathTextBoundary(after.Value)
                             || (after == '.' && (afterPunctuation is null
                                                  || JsPatterns.IsPathTextBoundary(afterPunctuation.Value)));

        return startsAtBoundary && endsAtBoundary;
    }
}
