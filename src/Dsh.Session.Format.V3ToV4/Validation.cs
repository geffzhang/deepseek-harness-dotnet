namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>v4 的头、产物与交付标记校验（上游 <c>validation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v4 的头第一次有了"白名单"。</b> v3 及以前只要求"必填的都在"，多出来的键原样带走；
/// v4 反而**只允许七个键**（五个必填 + <c>cwd</c>/<c>parentSession</c>/<c>origin</c>/<c>agentPreset</c>，
/// 共九个）。这是"写出方就是读者"的代价：从这一代起头是严格闭合的形状，
/// 多一个键就意味着"这份日志是别的什么东西写的"。
/// </para>
/// <para>
/// <b>两套判据方向相反，这是本文件最容易读错的地方。</b>
/// <see cref="RestoreReleasedV4Artifact"/> 是**迁入侧**：遇到不认识的事件类型只有两条路
/// ——带 <c>ignorable</c> 的放着，不带的拒收。<see cref="ReleasedV4SessionFormatCodec"/>
/// 的编码路径是**迁出侧**：那是写出前的最后一关，所以它认扩展内容、却拒空的可选项。
/// 同一份事件在两处的诊断文案也不同（<c>format v4 …</c> 是写出侧口径）。
/// </para>
/// <para>
/// <b>继承切点要"双向自证"。</b> 播种的会话里，最后一条 <c>inherited: true</c> 的
/// <c>session/end-seed</c> 的下标必须**恰好**等于声明的前缀长度；未播种的会话里
/// 一条都不许有。这不是冗余——它是"前缀长度"这个数唯一能被正文反驳的地方。
/// </para>
/// </remarks>
public static class ReleasedV4Validation
{
    /// <summary>校验 v4 的逻辑头。</summary>
    /// <param name="header">解码出来的或别处来的头候选。</param>
    /// <exception cref="SessionFormatException">形状不对。</exception>
    public static void AssertReleasedV4Header(SessionJsonValue? header)
    {
        if (header is not SessionJsonObject record || record.Get("version") is not SessionJsonNumber { Value: 4 })
        {
            throw new SessionFormatException("expected format v4 header");
        }

        string[] required = ["version", "id", "createdAt", "isSeeded", "delegationDepth"];
        var allowed = new HashSet<string>(required.Concat(["cwd", "parentSession", "origin", "agentPreset"]), StringComparer.Ordinal);
        var missing = required.FirstOrDefault(key => !record.ContainsKey(key));
        var unexpected = record.Entries.Select(entry => entry.Key).FirstOrDefault(key => !allowed.Contains(key));
        if (missing is not null)
        {
            throw new SessionFormatException($"format v4 header lacks required field {missing}");
        }

        if (unexpected is not null)
        {
            throw new SessionFormatException($"format v4 header has unexpected field {unexpected}");
        }

        if (record.Get("id") is not SessionJsonString)
        {
            throw new SessionFormatException("format v4 header id must be a string");
        }

        SessionFormatJson.Count(record.Get("createdAt"), "format v4 header createdAt");
        SessionFormatJson.Count(record.Get("delegationDepth"), "format v4 header delegationDepth");
        if (record.Get("isSeeded") is not SessionJsonBoolean)
        {
            throw new SessionFormatException("format v4 header isSeeded must be boolean");
        }

        if (record.Get("cwd") is not null
            && (record.Get("cwd") is not SessionJsonString cwd || !SessionFormatPaths.IsAbsolute(cwd.Value)))
        {
            throw new SessionFormatException("format v4 header cwd must be absolute");
        }

        foreach (var key in new[] { "parentSession", "agentPreset" })
        {
            if (record.Get(key) is not null && record.Get(key) is not SessionJsonString)
            {
                throw new SessionFormatException($"format v4 header {key} must be a string");
            }
        }

        if (record.Get("origin") is not null && record.Get("origin") is not SessionJsonString { Value: "subagent" })
        {
            throw new SessionFormatException("format v4 header origin must be \"subagent\"");
        }
    }

    /// <summary>校验继承、词表、原生消息准入与全部归属关系。</summary>
    /// <param name="artifact">脱离的 v4 产物。</param>
    /// <param name="knownEventTypes">本构建认识的事件类型。</param>
    /// <returns>同一份已校验的产物与事件对象。</returns>
    /// <exception cref="SessionFormatException">信封或关系不成立。</exception>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了本构建不认识的必需事件。</exception>
    public static SessionFormatArtifact RestoreReleasedV4Artifact(
        SessionFormatArtifact artifact,
        IReadOnlySet<string> knownEventTypes)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(knownEventTypes);
        AssertReleasedV4Header(artifact.Header);
        var cut = SessionFormatJson.Count(artifact.InheritedEventCount, "format v4 inherited event count");
        if (cut > artifact.Events.Count)
        {
            throw new SessionFormatException("format v4 inherited event count exceeds its events");
        }

        if (!artifact.Header.IsSeeded && cut != 0)
        {
            throw new SessionFormatException("unseeded format v4 Session has inherited events");
        }

        long? lastInheritedMarker = null;
        for (var index = 0; index < artifact.Events.Count; index++)
        {
            var @event = artifact.Events[index];
            if (!knownEventTypes.Contains(@event.Type)
                && @event.Get("ignorable") is not SessionJsonBoolean { Value: true })
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"format v4 contains unknown event type {ReleasedV0Js.JsonString(new SessionJsonString(@event.Type))} at seq {index}");
            }

            if (@event.Seq != index)
            {
                throw new SessionFormatException($"format v4 event {index} is not dense");
            }

            if (!knownEventTypes.Contains(@event.Type))
            {
                continue;
            }

            V4RetiredSyntax.AssertV4RetiredSyntax(@event);
            V4SystemMessage.AssertV4SystemMessageFields(@event);
            V4ToolRole.AssertV4ToolResultMessage(@event);
            V4ForkResult.AssertV4ForkResult(@event);
            if (@event.Type == "session/end-seed"
                && @event.Data is SessionJsonObject data
                && data.Get("inherited") is SessionJsonBoolean { Value: true })
            {
                lastInheritedMarker = index;
            }
        }

        if (artifact.Header.IsSeeded && lastInheritedMarker != cut)
        {
            throw new SessionFormatException(
                "format v4 seeded header disagrees with its last inherited end-seed marker");
        }

        if (!artifact.Header.IsSeeded && lastInheritedMarker is not null)
        {
            throw new SessionFormatException("format v4 unseeded Session contains an inherited end-seed marker");
        }

        AssertReleasedV4Relationships(artifact, knownEventTypes);
        return artifact;
    }

    /// <summary>在评估归属之前校验交付代次与当前代坐标。</summary>
    /// <param name="event">可能带交付载荷的事件。</param>
    /// <param name="currentVersion">当前活跃代次。</param>
    /// <returns>当前代交付的非空会话 id；其他事件与其他代次为空。</returns>
    /// <exception cref="SessionFormatException">交付载荷不合法。</exception>
    public static string? ValidateDeliveryAccepted(SessionFormatEvent @event, long currentVersion)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.Type != "session-log-deepseek/delivery-accepted")
        {
            return null;
        }

        if (@event.Data is not SessionJsonObject data)
        {
            throw new SessionFormatException("delivery-accepted data must be an object");
        }

        var version = SessionFormatJson.Count(
            data.Get("sessionFormatVersion") ?? SessionJsonNumber.Of(0),
            "delivery sessionFormatVersion");
        if (version != currentVersion)
        {
            return null;
        }

        var throughSeq = SessionFormatJson.Count(data.Get("throughSeq"), "delivery throughSeq");
        if (throughSeq >= @event.Seq)
        {
            throw new SessionFormatException("delivery throughSeq must precede its marker");
        }

        if (data.Get("sessionId") is not SessionJsonString { Value.Length: > 0 } id)
        {
            throw new SessionFormatException("delivery requires a nonempty Session id");
        }

        return id.Value;
    }

    /// <summary>校验 developer 字段、消息来源、生命周期、catalog 与交付归属。</summary>
    /// <param name="artifact">带最终继承切点的产物。</param>
    /// <param name="knownEventTypes">本读者解释载荷的事件类型。</param>
    /// <exception cref="SessionFormatException">归属不成立。</exception>
    public static void AssertReleasedV4Relationships(
        SessionFormatArtifact artifact,
        IReadOnlySet<string> knownEventTypes)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(knownEventTypes);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var @event in artifact.Events)
        {
            if (!knownEventTypes.Contains(@event.Type))
            {
                continue;
            }

            V4Developer.AssertV4DeveloperData(@event);
            V4MessageSources.AssertV4MessageSources(@event);
            var deliveryId = ValidateDeliveryAccepted(@event, 4);
            if (deliveryId is not null
                && !(artifact.Header.ParentSession.HasValue && @event.Seq < artifact.InheritedEventCount)
                && !string.Equals(deliveryId, artifact.Header.Id, StringComparison.Ordinal))
            {
                throw new SessionFormatException("current-generation delivery marker names the wrong Session");
            }

            if (@event.Type == "subagent/catalog" && @event.Seq >= artifact.InheritedEventCount)
            {
                var fact = V4Facts.CatalogFact(@event.Data);
                var id = ((SessionJsonString)fact.Get("childId")!).Value;
                if (!ids.Add(id))
                {
                    throw new SessionFormatException($"duplicate catalog child {id}");
                }
            }
        }

        V4Relationships.AssertV4LifecycleRelationships(artifact, knownEventTypes);
    }
}
