namespace Dsh.TestSupport.Normalization;

using Dsh.TestSupport.Json;

/// <summary>会话头部的读取与代次校验。</summary>
/// <remarks>
/// 移植自 <c>packages/test-support/session-snapshot/src/session-files.ts</c> 的 <c>sessionHeaderVersion</c>。
/// 单独提出来是因为夹具适配器第一件事就是要知道"这是第几代"——没有代次就无法决定走哪条迁移链。
/// </remarks>
public static class SessionHeader
{
    /// <summary>
    /// 读取并校验会话头的格式代次。
    /// </summary>
    /// <param name="content">完整的 UTF-8 JSONL 内容。</param>
    /// <param name="label">出错时指代来源的标签，例如 <c>source Session snapshot</c>。</param>
    /// <returns>非负的代次。</returns>
    /// <exception cref="SessionLogFixtureException">空文件、头部非法 JSON、首条不是会话头、或代次不合法。</exception>
    public static int SessionHeaderVersion(string content, string label)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(label);

        var line = FirstNonBlankLine(content);
        if (line is null)
        {
            throw new SessionLogFixtureException($"{label}: session fixture is empty");
        }

        JsonValue parsed;
        try
        {
            parsed = JsonValue.Parse(line);
        }
        catch (JsonParseException error)
        {
            throw new SessionLogFixtureException(
                $"{label}: session header contains invalid JSON", error);
        }

        if (parsed is not JsonObject header || header.GetString("type") != "session")
        {
            throw new SessionLogFixtureException($"{label}: first record must be a Session header");
        }

        // Object.is(version, -0) 在上游是**拒绝**的：-0 与 0 相等但不是同一个值，
        // 说明写入方用了不认识的数字形态。这里只需盯住拼写。
        if (header.Get("version") is not JsonNumber version
            || !version.TryGetInt64(out var value)
            || value < 0
            || version.RawText is "-0"
            || value > int.MaxValue)
        {
            throw new SessionLogFixtureException(
                $"{label}: Session header version must be a non-negative safe integer");
        }

        return (int)value;
    }

    /// <summary>取第一条非空行（按 <c>/\r?\n/</c> 切）。</summary>
    /// <param name="content">内容。</param>
    /// <returns>第一行非空文本；全为空则返回 <see langword="null"/>。</returns>
    public static string? FirstNonBlankLine(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        foreach (var line in JsText.SplitOnLineBreaks(content))
        {
            if (!JsText.IsBlank(line))
            {
                return line;
            }
        }

        return null;
    }
}
