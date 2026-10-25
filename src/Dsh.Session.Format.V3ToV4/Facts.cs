namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>历史子会话能被父目录使用的那几个字段（上游 <c>facts.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>catalog 事实有三个版本，判据是"版本与模式必须互相对上"：</b> v0 只描述可续跑的子会话
/// （所以不许 <c>unknown</c>）；v1 加了 <c>unknown</c>（"不知道"）；v2 表示外部子会话，
/// 因此 <b>v2 当且仅当 <c>mode==='external'</c></b>。这条"当且仅当"是唯一一处
/// 双向约束——它同时挡住"v2 说自己是 one-shot"和"别的版本说自己是 external"。
/// </para>
/// <para>
/// <b>"不知道"要能表达。</b> 父会话的 catalog 里可能有一条子会话记录，而子会话自己
/// 没有描述符（或有多条、或版本不认识）。这些情况不该让整份日志读不出来，所以有一个
/// <c>mode: 'unknown'</c> 的 v1 事实——**但它只在父会话要补一条时才用**，
/// 已有的事实一个字节都不改。
/// </para>
/// <para>
/// <b>供应商字段是"认识才解释"。</b> 描述符版本 1/2/3 才被解释；版本 1 没有模式字段，
/// 它的语义是"那时只有可续跑的子会话"，所以一律读成 <c>continuable</c>。
/// 不认识的版本不拒收，只让事实退化成 <c>unknown</c>。
/// </para>
/// </remarks>
public static class V4Facts
{
    /// <summary>从一份历史子会话产物里收集它自己的描述符证据。</summary>
    /// <param name="artifact">已校验的历史子会话产物。</param>
    /// <returns>紧凑的子会话身份与描述符证据。</returns>
    /// <exception cref="SessionFormatUnsupportedMigrationException">不是有直接父会话的子代理。</exception>
    /// <exception cref="SessionFormatException">描述符的发现字段不合法。</exception>
    public static SessionJsonObject HistoricalChildCatalogSource(SessionFormatArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var header = artifact.Header;
        if (!header.Origin.HasValue || header.Origin.Value != "subagent" || !header.ParentSession.HasValue)
        {
            throw new SessionFormatUnsupportedMigrationException(
                "catalog migration requires a subagent child with a direct parent");
        }

        var descriptors = artifact.Events
            .Where(@event => @event.Type == "subagent/descriptor" && @event.Seq >= artifact.InheritedEventCount)
            .ToList();
        var source = new SessionJsonObject(
        [
            new("childId", new SessionJsonString(header.Id)),
            new("childCreatedAt", SessionJsonNumber.Of(header.CreatedAt)),
            new("descriptorCount", SessionJsonNumber.Of(descriptors.Count)),
            new("descriptor", descriptors.Count == 0 ? SessionJsonNull.Instance : descriptors[0].Data),
        ]);
        ChildCatalogFact(source);
        return source;
    }

    /// <summary>校验外部传进来的补充子会话证据。</summary>
    /// <param name="value">子会话身份与可选描述符。</param>
    /// <returns>校验过的证据。</returns>
    /// <exception cref="SessionFormatUnsupportedMigrationException">缺身份或缺 <c>descriptor</c> 成员。</exception>
    /// <exception cref="SessionFormatException">计数不是非负安全整数。</exception>
    public static SessionJsonObject ChildCatalogSource(SessionJsonValue? value)
    {
        if (value is not SessionJsonObject source
            || source.Get("childId") is not SessionJsonString
            || !source.ContainsKey("descriptor"))
        {
            throw new SessionFormatUnsupportedMigrationException(
                "catalog migration requires historical child identity and descriptor evidence");
        }

        SessionFormatJson.Count(source.Get("childCreatedAt"), "catalog child creation time");
        SessionFormatJson.Count(source.Get("descriptorCount"), "child descriptor count");
        return source;
    }

    /// <summary>只解释已知历史描述符的发现字段。</summary>
    /// <param name="source">校验过的子会话证据。</param>
    /// <returns>一条 catalog 事实；没有恰好一个受支持的自有描述符时为空。</returns>
    /// <exception cref="SessionFormatUnsupportedMigrationException">描述符的供应商或模式不合法。</exception>
    public static SessionJsonObject? ChildCatalogFact(SessionJsonObject source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var id = (source.Get("childId") as SessionJsonString)!.Value;
        var descriptor = source.Get("descriptor");
        var count = SessionFormatJson.Count(source.Get("descriptorCount"), "child descriptor count");
        var known = descriptor is SessionJsonObject candidate
            && candidate.Get("version") is SessionJsonNumber version
            && version.Value is 1 or 2 or 3;
        if (count != 1 || !known)
        {
            return null;
        }

        var body = (SessionJsonObject)descriptor!;
        var descriptorVersion = (SessionJsonNumber)body.Get("version")!;
        if (body.Get("provider") is not SessionJsonString)
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"{ChildCatalogSubject(source)} has an invalid subagent descriptor provider");
        }

        if (descriptorVersion.Value != 1
            && body.Get("mode") is not SessionJsonString { Value: "continuable" or "one-shot" })
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"{ChildCatalogSubject(source)} has an invalid subagent descriptor mode");
        }

        var entries = new List<KeyValuePair<string, SessionJsonValue>>(5)
        {
            new("version", SessionJsonNumber.Of(0)),
            new("childId", new SessionJsonString(id)),
            new("childCreatedAt", source.Get("childCreatedAt")!),
            // v1 只描述可续跑的子会话，且没有 mode 字段。
            new("mode", new SessionJsonString(descriptorVersion.Value == 1
                ? "continuable"
                : ((SessionJsonString)body.Get("mode")!).Value)),
        };
        if (body.Get("label") is not null)
        {
            entries.Add(new("label", body.Get("label")!));
        }

        return CatalogFact(new SessionJsonObject(entries), ChildCatalogSubject(source));
    }

    /// <summary>只校验 catalog 成员关系用到的历史字段，不解释扩展。</summary>
    /// <param name="value">catalog 载荷或准备好的历史发现事实。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>同一份已校验的载荷。</returns>
    /// <exception cref="SessionFormatException">不是受支持的版本化 catalog 事实。</exception>
    public static SessionJsonObject CatalogFact(SessionJsonValue? value, string subject = "subagent/catalog")
    {
        if (value is not SessionJsonObject fact
            || fact.Get("version") is not SessionJsonNumber version
            || version.Value is not (0 or 1 or 2)
            || fact.Get("childId") is not SessionJsonString
            || fact.Get("mode") is not SessionJsonString mode
            || mode.Value is not ("continuable" or "one-shot" or "external" or "unknown")
            || (version.Value == 2) != (mode.Value == "external")
            || (version.Value == 0 && mode.Value == "unknown")
            || (mode.Value == "continuable" && fact.Get("label") is not SessionJsonString)
            || (fact.Get("label") is not null && fact.Get("label") is not SessionJsonString))
        {
            throw new SessionFormatException($"{subject} requires a supported versioned catalog fact");
        }

        SessionFormatJson.Count(fact.Get("childCreatedAt"), "catalog child creation time");
        return fact;
    }

    /// <summary>在诊断里点名子会话以及它可选的存储位置。</summary>
    /// <param name="source">校验过的补充子会话证据。</param>
    /// <returns>子会话身份，必要时带来源路径。</returns>
    public static string ChildCatalogSubject(SessionJsonObject source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var id = (source.Get("childId") as SessionJsonString)?.Value ?? string.Empty;
        return source.Get("sourcePath") is SessionJsonString path
            ? $"Session {id} (raw log: {path.Value})"
            : $"Session {id}";
    }
}
