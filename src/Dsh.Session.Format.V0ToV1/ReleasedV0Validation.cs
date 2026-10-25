namespace Dsh.Session.Format.V0ToV1;

using System.Collections.Frozen;

/// <summary>已发布 v0/v1 的逻辑坐标与载荷校验（上游 <c>validation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>三层校验，失败语义不同。</b> 头与坐标是"形状"（能读不能读）；载荷是"语义"
/// （读得懂，但内容自相矛盾）；跨事件关系在 <see cref="ReleasedV0Relationships"/>。
/// 三层分开是因为调用方要的选择不同：读头只跑第一层，物理解码跑第二层，
/// 构造会话前跑第三层。
/// </para>
/// <para>
/// <b>词汇策略是显式参数，不是隐含的。</b> 同一份坐标校验要在四种场景下工作：
/// v0 源产物（认 51 个历史类型 + <c>steering/message</c>）、v1 逻辑产物（认本构建的
/// 词表）、物理层（不认识任何词表、只认形状）、以及测试（知道确切集合）。
/// 于是"哪些类型算已知"必须由调用方说清楚，而不是这个函数自己去查某张全局表。
/// </para>
/// </remarks>
public static class ReleasedV0Validation
{
    private static readonly string[] HeaderRequired = ["version", "id", "createdAt", "isSeeded", "delegationDepth"];
    private static readonly string[] HeaderOptional = ["cwd", "parentSession", "origin", "agentPreset"];
    private static readonly string[] EventRequired = ["type", "seq", "time", "data"];
    private static readonly string[] SurfaceOptional = ["ignorable", "sourceEventSeqs", "surfaceOp"];
    private static readonly string[] LogOptional = ["ignorable"];

    private static readonly FrozenSet<string> SurfaceEventTypes =
        new[] { "user/message", "assistant/message", "tool/result" }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> LegacySourceTypes = new[]
    {
        "steering/message",
        "request/header-delta",
        "mode/set",
        "compact/start",
        "compact/summary",
        "compact/end",
        "compact/prune",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>校验 v0 与 v1 共用的那个逻辑头。</summary>
    /// <param name="header">逻辑头。</param>
    /// <param name="version">确切期望的代数。</param>
    /// <exception cref="SessionFormatException">形状不对。</exception>
    public static void AssertReleasedSessionFormatHeader(SessionFormatHeader header, long version)
    {
        ArgumentNullException.ThrowIfNull(header);
        var label = $"format v{version} header";
        ReleasedV0Keys.Assert(header, HeaderRequired, HeaderOptional, label);
        if (header.Get("version") is not SessionJsonNumber stored || stored.Value != version)
        {
            throw new SessionFormatException($"expected format v{version} header");
        }

        if (header.Get("id") is not SessionJsonString)
        {
            throw new SessionFormatException($"format v{version} header id must be a string");
        }

        SessionFormatJson.Count(header.Get("createdAt"), $"{label} createdAt");
        if (header.Get("isSeeded") is not SessionJsonBoolean)
        {
            throw new SessionFormatException($"format v{version} header isSeeded must be a boolean");
        }

        SessionFormatJson.Count(header.Get("delegationDepth"), $"{label} delegationDepth");
        foreach (var key in (string[])["cwd", "parentSession", "agentPreset"])
        {
            if (header.Get(key) is not null and not SessionJsonString)
            {
                throw new SessionFormatException($"format v{version} header {key} must be a string");
            }
        }

        if (header.Get("cwd") is SessionJsonString cwd && !SessionFormatPaths.IsAbsolute(cwd.Value))
        {
            throw new SessionFormatException($"format v{version} header cwd must be absolute");
        }

        if (header.Get("origin") is not null && header.Get("origin") is not SessionJsonString { Value: "subagent" })
        {
            throw new SessionFormatException($"format v{version} header origin must be \"subagent\"");
        }
    }

    /// <summary>校验一份 v1 逻辑头。</summary>
    /// <param name="header">逻辑头。</param>
    public static void AssertReleasedV1Header(SessionFormatHeader header) =>
        AssertReleasedSessionFormatHeader(header, 1);

    /// <summary>按本构建的普通事件词表还原 v1，但不冻结载荷成员。</summary>
    /// <param name="artifact">词汇中立的已发布 v1 物理解码产物。</param>
    /// <param name="knownEventTypes">本构建认识的事件类型。</param>
    /// <returns>同一份已校验的产物。</returns>
    /// <remarks>
    /// <b>"不冻结载荷成员"是刻意的。</b> 迁移产物来自一个更早的构建：它可以带
    /// 今天的代码不认识的事件载荷成员，而那些成员必须原样带走。这里只判
    /// "事件类型认不认得"与"坐标自洽不自洽"，成员白名单留给各自的版本包。
    /// </remarks>
    public static SessionFormatArtifact RestoreReleasedV1Artifact(
        SessionFormatArtifact artifact,
        IReadOnlySet<string> knownEventTypes)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(knownEventTypes);
        AssertReleasedV1Header(artifact.Header);
        AssertReleasedArtifactCoordinates(artifact, allowLegacySteering: false, knownEventTypes);
        return artifact;
    }

    /// <summary>在显式的词汇策略下校验一份产物的坐标。</summary>
    /// <param name="artifact">产物。</param>
    /// <param name="allowLegacySteering">是否接受已退役的 <c>steering/message</c> 事件名。</param>
    /// <param name="knownEventTypes">本构建的事件词表；词汇中立时为空。</param>
    /// <param name="vocabularyNeutral">未知事件类型是否保持不透明。</param>
    /// <param name="frozenEnvelope">事件信封是否必须已经是冻结形状。</param>
    /// <exception cref="SessionFormatException">坐标不自洽。</exception>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了这个构建读不懂的事件类型。</exception>
    public static void AssertReleasedArtifactCoordinates(
        SessionFormatArtifact artifact,
        bool allowLegacySteering,
        IReadOnlySet<string>? knownEventTypes = null,
        bool vocabularyNeutral = false,
        bool frozenEnvelope = false)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var inheritedEventCount = SessionFormatJson.Count(
            SessionJsonNumber.Of(artifact.InheritedEventCount),
            "Session inheritedEventCount");
        if (inheritedEventCount > artifact.Events.Count)
        {
            throw new SessionFormatException("Session inheritedEventCount exceeds its event count");
        }

        if (!artifact.Header.IsSeeded && inheritedEventCount != 0)
        {
            throw new SessionFormatException("unseeded Session inheritedEventCount must be 0");
        }

        for (var index = 0; index < artifact.Events.Count; index++)
        {
            var @event = artifact.Events[index];
            var label = $"Session event {index}";
            var type = @event.Type;
            var known = ReleasedV0EventDispositions.All.ContainsKey(type);
            var legacy = allowLegacySteering && LegacySourceTypes.Contains(type);
            var currentKnown = knownEventTypes?.Contains(type) == true;

            // `ignorable` 只在"读得懂今天词表"的那条路径上救一条未知事件。迁移路径**不认它**：
            // 一份 v0 日志里出现未知历史事件，说明它是被某个更早的分支写下的，
            // 静默跳过会让表面少一块，而少的那块没人会发现。
            var ignorableCurrent = !allowLegacySteering && !currentKnown && @event.Get("ignorable") is SessionJsonBoolean { Value: true };
            if (!currentKnown && !legacy && !ignorableCurrent && !vocabularyNeutral)
            {
                if (allowLegacySteering)
                {
                    throw new SessionFormatUnsupportedMigrationException(
                        $"format v0 contains unknown historical event type {ReleasedV0Js.JsonString(new SessionJsonString(type))} at seq {index}; migration refuses unknown historical events even when ignorable");
                }

                throw new SessionFormatUnsupportedMigrationException(
                    $"format v1 contains unknown required event type {ReleasedV0Js.JsonString(new SessionJsonString(type))} at seq {index}");
            }

            var surface = known
                ? SurfaceEventTypes.Contains(type)
                : type == "steering/message";
            var optional = frozenEnvelope
                ? surface ? SurfaceOptional : LogOptional
                : SurfaceOptional;
            ReleasedV0Keys.Assert(@event, EventRequired, optional, label);
            if (@event.Get("seq") is not SessionJsonNumber seq || seq.Value != index)
            {
                throw new SessionFormatException(
                    $"{label} has non-dense seq {ReleasedV0Js.JsonString(@event.Get("seq"))}");
            }

            SessionFormatJson.SafeInteger(@event.Get("time"), $"{label} time");
            if (@event.Get("ignorable") is not null && @event.Get("ignorable") is not SessionJsonBoolean { Value: true })
            {
                throw new SessionFormatException($"{label} ignorable must be true when present");
            }

            if (frozenEnvelope && surface)
            {
                AssertReleasedSurfaceMetadata(@event, index, type, allowEmptyAssistantSources: true);
            }
        }
    }

    /// <summary>校验一代已发布格式的表面引用。</summary>
    /// <param name="record">确切的事件信封。</param>
    /// <param name="seq">用于"必须更早"判定的事件位置。</param>
    /// <param name="type">用于诊断的表面事件类型。</param>
    /// <param name="allowEmptyAssistantSources">这一代是否允许 <c>assistant/message</c> 带空引用数组。</param>
    /// <exception cref="SessionFormatException">引用不自洽。</exception>
    public static void AssertReleasedSurfaceMetadata(
        SessionJsonObject record,
        long seq,
        string type,
        bool allowEmptyAssistantSources)
    {
        ArgumentNullException.ThrowIfNull(record);
        var sources = record.Get("sourceEventSeqs");
        if (type == "assistant/message" && sources is not null && !allowEmptyAssistantSources)
        {
            throw new SessionFormatException($"assistant/message {seq} retains obsolete chunk references");
        }

        if (sources is not null)
        {
            if (sources is not SessionJsonArray array)
            {
                throw new SessionFormatException($"{type} {seq} sourceEventSeqs must be an array");
            }

            var seen = new HashSet<long>();
            foreach (var source in array.Items)
            {
                var current = SessionFormatJson.Count(source, $"{type} {seq} sourceEventSeqs member");
                if (current >= seq || !seen.Add(current))
                {
                    throw new SessionFormatException($"{type} {seq} sourceEventSeqs must be unique earlier seqs");
                }
            }

            if (array.Items.Count == 0 && type != "assistant/message")
            {
                throw new SessionFormatException($"{type} {seq} sourceEventSeqs must be non-empty");
            }
        }

        var operation = record.Get("surfaceOp");
        if (operation is null || operation is SessionJsonString { Value: "append" })
        {
            return;
        }

        var replacement = ReleasedV0Keys.Record(operation, $"{type} {seq} surfaceOp");
        ReleasedV0Keys.Assert(replacement, ["op", "start", "end"], [], $"{type} {seq} surfaceOp");
        if (replacement.Get("op") is not SessionJsonString { Value: "replace" })
        {
            throw new SessionFormatException($"{type} {seq} surfaceOp must replace");
        }

        var start = SessionFormatJson.Count(replacement.Get("start"), $"{type} {seq} surface start");
        var end = SessionFormatJson.Count(replacement.Get("end"), $"{type} {seq} surface end");
        if (start >= seq || end >= seq)
        {
            throw new SessionFormatException($"{type} {seq} has an invalid surface replacement");
        }
    }

    /// <summary>校验一条已知事件在归一化之后的载荷。</summary>
    /// <param name="event">已归一化的已知事件。</param>
    /// <param name="version">控制版本化成员的载荷代数。</param>
    /// <exception cref="SessionFormatException">载荷不自洽。</exception>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了这个构建不接受的历史形状。</exception>
    public static void AssertReleasedEventPayload(SessionFormatEvent @event, long version)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (!ReleasedV0EventDispositions.All.TryGetValue(@event.Type, out var disposition))
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"format v0 contains unknown historical event type {ReleasedV0Js.JsonString(new SessionJsonString(@event.Type))} at seq {@event.Seq}; migration refuses unknown historical events even when ignorable");
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
        if (@event.Type == "subagent/descriptor"
            && (@event.Data as SessionJsonObject)?.Get("version") is not SessionJsonNumber { Value: 3 })
        {
            var descriptorVersion = SessionFormatJson.Count(
                data.Get("version"),
                $"{@event.Type} {@event.Seq} version");
            if (version == 0)
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"{@event.Type} {@event.Seq} uses unsupported descriptor version {descriptorVersion}");
            }

            return;
        }

        IReadOnlyList<string> optional = version == 1 && @event.Type == "session-log-deepseek/delivery-accepted"
            ? [.. disposition.Optional, "sessionFormatVersion"]
            : disposition.Optional;
        ReleasedV0Keys.Assert(data, disposition.Required, optional, $"{@event.Type} {@event.Seq} data");

        // 上游在这里对每个 opaque 成员跑 `isJsonValue`。本仓的值模型是闭类型：
        // 一个 SessionJsonValue 在构造期就已经无损，这条检查永远为真，于是整段不移植（C123）。
        ReleasedV0PayloadValidation.AssertReleasedPayloadSemantics(@event, version);
    }
}
