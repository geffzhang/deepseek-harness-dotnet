namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Cosmokit;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Persistence;

/// <summary>一次头记录解析的结果：逻辑元数据 + 绑定好该头的那条重建流。</summary>
/// <param name="Meta">从物理行翻译出来的逻辑头。</param>
/// <param name="Restore">已按这个头建好的单遍重建流（正文行由它吃）。</param>
/// <remarks>
/// <b>切点不在里面。</b> 上游 <c>parseHeaderRecord</c> 返回的是
/// <c>{ meta, restore }</c> —— <c>fromHeaderLine</c> 明明算出了一个
/// <c>inheritedEventCount: 0</c>，但调用方只取 <c>.meta</c>。切点唯一的真源是
/// 正文里**最后一条带标记的 `session/end-seed`**：头里那个 0 只是"从头开始读"的默认值，
/// 把它当真会让每一份 fork 出来的会话在恢复后都丢掉继承前缀。
/// </remarks>
public sealed record JsonlHeaderRecord(SessionHeader Meta, ISessionFormatRestore Restore);

/// <summary>JSONL 物理头（第一行）的两个方向 —— 上游 <c>format.ts</c> 100–380 行。</summary>
/// <remarks>
/// <para>
/// <b>为什么头要一层自己的校验。</b> 头的形状受两套判据管，而且**两套不一样**：
/// 落盘那一刻由 v4 编解码器校验**逻辑头**（九键白名单，<b>不含</b> <c>type</c>）；
/// 读回来那一刻由 <see cref="IsHeaderLine"/> 校验**物理行**（十键白名单，<b>必须</b>有
/// <c>type: "session"</c>）。上游把这两套写在两个包里，本仓也照办——
/// 合成一套会立刻做错一件事：逻辑头的白名单里没有 <c>type</c>，物理行的白名单里非有不可。
/// </para>
/// <para>
/// <b>六步顺序即行为。</b> <see cref="ParseHeaderRecord"/> 的顺序不是随手排的：
/// 先判"有没有头"、再判"头是不是 JSON"、再判"是不是对象"、**再拒外来版本**、
/// 再拒退役字段、再判形状、最后建重建流。其中"先拒版本"最要紧：一份未来版本的日志
/// **根本不需要**满足这一份构建的结构判据，而它的用户必须看到"去升级 harness"，
/// 永远不该看到"日志损坏"。把这一步挪到形状校验之后，"版本 5 且字段乱写"的日志
/// 会先被报成损坏，用户就会去修一份其实没坏的文件。
/// </para>
/// <para>
/// <b>缺席 ≠ null。</b> 四个可选字段（<c>cwd</c>/<c>parentSession</c>/<c>origin</c>/<c>agentPreset</c>）
/// 在**键不存在**时合法，在**值为 `null`** 时全部非法——上游写的是
/// <c>value.cwd === undefined || (typeof value.cwd === 'string' &amp;&amp; …)</c>，
/// 而 JSON 里的 <c>null</c> 既不是 <c>undefined</c> 也不是 <c>string</c>。
/// 本仓的 <see cref="SessionJsonObject.Get"/> 对"键缺席"和"值是 null"都返回
/// <see langword="null"/>，所以这里必须**先 <see cref="SessionJsonObject.ContainsKey"/> 再取值**。
/// </para>
/// </remarks>
public static class JsonlHeaderLine
{
    /// <summary>物理头里必须出现的六个键。</summary>
    private static readonly string[] RequiredKeys =
        ["type", "version", "id", "createdAt", "isSeeded", "delegationDepth"];

    /// <summary>物理头允许出现的全部十个键（六个必填 + 四个可选）。</summary>
    /// <remarks>
    /// <b>这是白名单，不是"必填项列表"。</b> 上游用的是
    /// <c>Object.keys(value).every(key =&gt; HEADER_KEYS.has(key))</c>：多一个键就整条不认。
    /// 与 <see cref="SessionFormatHeader.Snapshot"/> 那套"允许携带任意键"的判据**刻意相反**——
    /// 后者服务的是迁移链（未知键必须原样穿过），这里服务的是"这一行到底能不能当物理头用"。
    /// </remarks>
    private static readonly HashSet<string> HeaderKeys = new(
        [.. RequiredKeys, "cwd", "parentSession", "origin", "agentPreset"],
        StringComparer.Ordinal);

    /// <summary>把一个逻辑头写成物理头记录（不含末尾换行）。</summary>
    /// <param name="header">逻辑头。</param>
    /// <param name="inheritedEventCount">继承切点；未 seeded 的头必须缺席或为零。</param>
    /// <returns><c>type: "session"</c> 打头的物理记录。</returns>
    /// <exception cref="SessionFormatException">
    /// seeded 头没给切点，或未 seeded 头给了非零切点。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>两条前置是"这个头自相矛盾"的判据，不是参数校验。</b> 一个 <c>isSeeded: true</c>
    /// 却不知道切到哪儿的头，写出去之后读者会从头开始读，于是 fork 出来的会话**多出**一段
    /// 本该属于父会话的历史；反过来，<c>isSeeded: false</c> 带着非零切点，读者会把
    /// 前 N 条当成继承来的、在恢复时跳过。
    /// </para>
    /// <para>
    /// <b><c>delegationDepth</c> 在这里折成 0。</b> 逻辑头里它是 <see langword="long"/>?，
    /// 物理头里它是必填的非负整数——上游写的是 <c>header.delegationDepth ?? 0</c>。
    /// 于是"顶层会话（null）"与"深度 0"在盘上是同一个东西，读回来也回不到 null。
    /// </para>
    /// <para>
    /// <b>键序不在这里。</b> 上游是把逻辑头展开后交给
    /// <c>encodeCurrentHeader</c>，那一步的编码器自己按
    /// <c>type, version, id, createdAt, [cwd], [parentSession], isSeeded, [origin],
    /// delegationDepth, [agentPreset]</c> 重排。本仓照抄：这里只管**喂什么**，
    /// 不管**怎么排**——排一次就够，两处各排一遍迟早分叉。
    /// </para>
    /// </remarks>
    public static SessionJsonObject ToHeaderLine(SessionHeader header, Optional<long> inheritedEventCount)
    {
        ArgumentNullException.ThrowIfNull(header);

        if (header.IsSeeded && !inheritedEventCount.HasValue)
        {
            throw new SessionFormatException("seeded session header requires an inherited event count");
        }

        var cut = inheritedEventCount.HasValue ? inheritedEventCount.Value : 0L;
        if (!header.IsSeeded && cut != 0)
        {
            throw new SessionFormatException("unseeded session header inherited event count must be 0");
        }

        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("version", SessionJsonNumber.Of(SessionFormats.Version)),
            new("id", new SessionJsonString(header.Id.Value)),
            new("createdAt", SessionJsonNumber.Of(header.CreatedAt)),
        };

        if (header.Cwd is { } cwd)
        {
            entries.Add(new KeyValuePair<string, SessionJsonValue>("cwd", new SessionJsonString(cwd)));
        }

        if (header.ParentSession is { } parent)
        {
            entries.Add(new KeyValuePair<string, SessionJsonValue>(
                "parentSession",
                new SessionJsonString(parent.Value)));
        }

        entries.Add(new KeyValuePair<string, SessionJsonValue>("isSeeded", SessionJsonBoolean.Of(header.IsSeeded)));

        if (header.IsSubagentOrigin)
        {
            entries.Add(new KeyValuePair<string, SessionJsonValue>("origin", new SessionJsonString("subagent")));
        }

        entries.Add(new KeyValuePair<string, SessionJsonValue>(
            "delegationDepth",
            SessionJsonNumber.Of(header.DelegationDepth ?? 0)));

        if (header.AgentPreset is { } preset)
        {
            entries.Add(new KeyValuePair<string, SessionJsonValue>("agentPreset", new SessionJsonString(preset)));
        }

        return SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(new SessionFormatHeader(entries), cut);
    }

    /// <summary>这一行能不能当物理头用（上游 <c>isHeaderLine</c>）。</summary>
    /// <param name="value">解析出来的第一行。</param>
    /// <returns>能当物理头用为 <see langword="true"/>。</returns>
    public static bool IsHeaderLine(SessionJsonValue? value)
    {
        if (value is not SessionJsonObject header)
        {
            return false;
        }

        foreach (var entry in header.Entries)
        {
            if (!HeaderKeys.Contains(entry.Key))
            {
                return false;
            }
        }

        foreach (var key in RequiredKeys)
        {
            if (!header.ContainsKey(key))
            {
                return false;
            }
        }

        // type 必须恰好是 "session"，不是"存在即可"。
        if (header.Get("type") is not SessionJsonString { Value: "session" })
        {
            return false;
        }

        // version 只要求"是数字"：等于当前版本这件事已由 refuseForeignFormatVersion 保证，
        // 非数字的那一支它故意放行，由这里拒。
        if (header.Get("version") is not SessionJsonNumber)
        {
            return false;
        }

        if (header.Get("id") is not SessionJsonString)
        {
            return false;
        }

        if (!IsNonNegativeSafeInteger(header.Get("createdAt")) || !IsNonNegativeSafeInteger(header.Get("delegationDepth")))
        {
            return false;
        }

        if (header.Get("isSeeded") is not SessionJsonBoolean)
        {
            return false;
        }

        // 四个可选字段：**键缺席**合法，**值不是期望类型**（含 null）非法。
        if (header.ContainsKey("cwd")
            && (header.Get("cwd") is not SessionJsonString cwd || !SessionFormatPaths.IsAbsolute(cwd.Value)))
        {
            return false;
        }

        if (header.ContainsKey("parentSession") && header.Get("parentSession") is not SessionJsonString)
        {
            return false;
        }

        if (header.ContainsKey("origin") && header.Get("origin") is not SessionJsonString { Value: "subagent" })
        {
            return false;
        }

        if (header.ContainsKey("agentPreset") && header.Get("agentPreset") is not SessionJsonString)
        {
            return false;
        }

        return true;
    }

    /// <summary>解析恰好一条以换行结尾的头记录。</summary>
    /// <param name="record">头的原始字节，含末尾的 <c>0x0A</c>。</param>
    /// <returns>逻辑头与绑定好的重建流。</returns>
    /// <exception cref="SessionFormatUnsupportedException">头里的版本不是这一份构建读的版本。</exception>
    /// <exception cref="SessionFormatException">头缺失、不是 JSON 对象、带退役字段或形状不对。</exception>
    /// <remarks>
    /// <b>顺序见类文档。</b> 另外注意最后一步的 <c>catch</c>：上游写的是裸 <c>catch {}</c>，
    /// 把重建流的任何失败都归成"第一行不是会话头"。本仓保留这个结论、但把原始异常挂在
    /// <see cref="Exception.InnerException"/> 上——上游丢掉它，是因为 JS 的 UI 只显示 message；
    /// C# 这边丢掉它，下一次"编解码器里有个 NullReference"就会伪装成"日志损坏"。
    /// </remarks>
    public static JsonlHeaderRecord ParseHeaderRecord(ReadOnlySpan<byte> record)
    {
        // 恰好一个换行，且必须在末尾：多一个换行就说明这条"头记录"里还夹着正文。
        if (record.Length == 0
            || record[^1] != 0x0A
            || record.IndexOf((byte)0x0A) != record.Length - 1)
        {
            throw new SessionFormatException("empty or header-less session log");
        }

        SessionJsonValue parsed;
        try
        {
            parsed = SessionJsonText.Parse(record[..^1]);
        }
        catch (SessionFormatException error)
        {
            throw new SessionFormatException("corrupt session log: header line is not valid JSON", error);
        }

        if (parsed is not SessionJsonObject header)
        {
            throw new SessionFormatException("corrupt session log: first line is not a JSON object");
        }

        RefuseForeignFormatVersion(header);
        JsonlHeaderPolicy.AssertNoRetiredHeaderFields(header);

        if (!IsHeaderLine(header))
        {
            throw new SessionFormatException("corrupt session log: first line is not a session header");
        }

        ISessionFormatRestore restore;
        try
        {
            restore = SessionFormatCatalogAssembly.Catalog.CreateRestore(
                header,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new SessionFormatException("corrupt session log: first line is not a session header", error);
        }

        return new JsonlHeaderRecord(FromHeaderLine(header).Meta, restore);
    }

    /// <summary>物理头 → 逻辑元数据，并把切点固定成零。</summary>
    /// <param name="line">形状已通过 <see cref="IsHeaderLine"/> 的物理行。</param>
    /// <returns>逻辑头与零切点。</returns>
    /// <remarks>
    /// <b>它算出来的切点会被调用方扔掉。</b> 保留这个返回值形状是为了让"切点不来自头"
    /// 这件事在代码里有个可见的位置；上游同样如此（<c>parseHeaderRecord</c> 只取 <c>.meta</c>）。
    /// </remarks>
    private static SessionStorageMetadata FromHeaderLine(SessionJsonObject line)
    {
        var header = new SessionHeader
        {
            Id = new SessionId(((SessionJsonString)line.Get("id")!).Value),
            CreatedAt = ((SessionJsonNumber)line.Get("createdAt")!).AsLong(),
            Cwd = ReadOptionalString(line, "cwd"),
            ParentSession = ReadOptionalString(line, "parentSession") is { } parent ? new SessionId(parent) : null,
            IsSeeded = ((SessionJsonBoolean)line.Get("isSeeded")!).Value,
            IsSubagentOrigin = line.ContainsKey("origin"),
            DelegationDepth = ((SessionJsonNumber)line.Get("delegationDepth")!).AsLong(),
            AgentPreset = ReadOptionalString(line, "agentPreset"),
        };

        return new SessionStorageMetadata(header, SessionLogOffset.Zero);
    }

    /// <summary>拒绝一份"版本不是这一份构建读的版本"的头。</summary>
    /// <param name="header">物理头候选。</param>
    /// <remarks>
    /// <b>版本不是数字时直接放行</b>（上游 <c>typeof version !== 'number'</c> 早退）——
    /// 那种头由后面的 <see cref="IsHeaderLine"/> 拒，报的是"不是会话头"而不是"去升级"。
    /// 两个函数各自少判一半，合起来才是完整判据；在这里补上"非数字也拒"会改变诊断文案。
    /// </remarks>
    private static void RefuseForeignFormatVersion(SessionJsonObject header)
    {
        if (header.Get("version") is not SessionJsonNumber version
            || version.Value == SessionFormats.Version)
        {
            return;
        }

        var id = JsString(header.Get("id"));

        throw new SessionFormatUnsupportedException(
            SessionFormatRefusals.SessionFormatVersionRefusal(id, version.Value));
    }

    /// <summary>JS 的 <c>String(value)</c>（缺席即 <c>undefined</c>）。</summary>
    /// <param name="value">值。</param>
    /// <returns>JS 会印出来的那段文本。</returns>
    /// <remarks>
    /// 上游这句话的主语写的是 <c>typeof id === 'string' ? id : String(id)</c>。
    /// 照抄它是因为一份"版本不认识 + id 也不是字符串"的坏头真的会出现，
    /// 而这句话正是用户拿去搜的那句——把对象印成 JSON 会让它搜不到。
    /// </remarks>
    private static string JsString(SessionJsonValue? value) => value switch
    {
        null => "undefined",
        SessionJsonNull => "null",
        SessionJsonBoolean flag => flag.Value ? "true" : "false",
        SessionJsonNumber number => JsNumbers.Format(number.Value),
        SessionJsonString text => text.Value,
        SessionJsonArray array => string.Join(",", array.Items.Select(JsString)),
        _ => "[object Object]",
    };

    private static string? ReadOptionalString(SessionJsonObject line, string key) =>
        line.Get(key) is SessionJsonString text ? text.Value : null;

    /// <summary>非负安全整数（<c>-0</c> 在值模型里造不出来，所以不必单独判）。</summary>
    private static bool IsNonNegativeSafeInteger(SessionJsonValue? value) =>
        value is SessionJsonNumber number
        && number.Value >= 0
        && number.Value <= SessionPositions.MaxSafeInteger
        && Math.Floor(number.Value) == number.Value;
}
