namespace Dsh.Session.Format.V1ToV2;

using System.Collections.Frozen;
using Dsh.Session.Format.V0ToV1;

/// <summary>v2 产物的两种校验口径（上游 <c>'current' | 'physical'</c>）。</summary>
internal enum ReleasedV2ValidationMode
{
    /// <summary>当前格式：认事件词表、认载荷成员，并跑跨事件关系。</summary>
    Current,

    /// <summary>物理口径：不解释事件词表，只判信封自洽。</summary>
    Physical,
}

/// <summary>已发布 v2 的头、产物与信封校验（上游 <c>validation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它与 v1 的差别是三处，而且三处都会改变判定结果。</b>
/// ① 头多一个必填 <c>isSeeded</c>、少一个 <c>seedLength</c>；
/// ② <c>cwd</c> 必须是绝对路径——v1 只要求"是字符串"，因为 v1 的 <c>cwd</c> 可能是相对的（`C129`）；
/// ③ 继承切点不再来自头，而是从**最后一条** <c>inherited:true</c> 的 <c>session/end-seed</c> 推出来，
/// 并反过来要求头与它一致。
/// </para>
/// <para>
/// <b>成员名单的判定顺序与文案都与 v1 相反。</b> v1 的是"先查多、再查少"且文案用
/// <c>unexpected member</c> / <c>lacks required member</c>；v2 是"先查少、再查多"，文案用
/// <c>lacks required field</c> / <c>has unexpected field</c>。这不是笔误也不是风格：
/// 两者是**两个已发布版本的诊断契约**，日志工具会按文案分支。照抄 v1 会让 v2 的报错读起来像 v1。
/// </para>
/// </remarks>
public static class ReleasedV2Validation
{
    private static readonly string[] HeaderRequired = ["version", "id", "createdAt", "isSeeded", "delegationDepth"];
    private static readonly string[] HeaderOptional = ["cwd", "parentSession", "origin", "agentPreset"];
    private static readonly string[] EventRequired = ["type", "seq", "time", "data"];
    private static readonly string[] SurfaceOptional = ["ignorable", "sourceEventSeqs", "surfaceOp"];
    private static readonly string[] LogOptional = ["ignorable"];

    private static readonly FrozenSet<string> SurfaceEventTypes =
        new[] { "user/message", "assistant/message", "tool/result" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>v2 复用 v1 的关系状态机时补进来的两个角色。</summary>
    /// <remarks>
    /// <c>assistant/attempt</c> 是"必须落在打开的 step 之内"的事件家族里的新成员；
    /// 标题请求的模型输入在重编号之后已经由源侧校验过原文，所以 v2 不再重算它。
    /// </remarks>
    internal static ReleasedRelationshipExtensions RelationshipExtensions { get; } =
        new(StepEvents: new[] { "assistant/attempt" }.ToFrozenSet(StringComparer.Ordinal),
            PreservedSourceTitleRequestText: true);

    /// <summary>校验 v2 写下过的那个逻辑头。</summary>
    /// <param name="header">逻辑头（也可以是一个还没通过头构造校验的普通对象）。</param>
    /// <exception cref="SessionFormatException">形状不对。</exception>
    /// <remarks>
    /// 参数类型是 <see cref="SessionJsonValue"/> 而不是 <see cref="SessionFormatHeader"/>：
    /// 本函数**逐成员从原始 JSON 读**，因此它同时是"这份头合法吗"的唯一定义。
    /// 上游的 <c>SessionFormatHeader</c> 只是一个结构化断言，可以塞进任何值；
    /// 本仓的 <see cref="SessionFormatHeader"/> 在构造期就校验，所以这里另开这条原始入口，
    /// 让"一个还没成型的头"也能被判（`C132`）。
    /// </remarks>
    public static void AssertReleasedV2Header(SessionJsonValue header)
    {
        ArgumentNullException.ThrowIfNull(header);
        const string Label = "format v2 header";
        var record = ReleasedV2Record(header, Label);
        AssertReleasedV2Keys(record, HeaderRequired, HeaderOptional, Label);
        if (record.Get("version") is not SessionJsonNumber { Value: 2 })
        {
            throw new SessionFormatException("expected format v2 header");
        }

        if (record.Get("id") is not SessionJsonString)
        {
            throw new SessionFormatException($"{Label} id must be a string");
        }

        SessionFormatJson.Count(record.Get("createdAt"), $"{Label} createdAt");
        SessionFormatJson.Count(record.Get("delegationDepth"), $"{Label} delegationDepth");
        if (record.Get("isSeeded") is not SessionJsonBoolean)
        {
            throw new SessionFormatException($"{Label} isSeeded must be boolean");
        }

        if (record.Get("cwd") is not null
            && (record.Get("cwd") is not SessionJsonString cwd || !SessionFormatPaths.IsAbsolute(cwd.Value)))
        {
            throw new SessionFormatException($"{Label} cwd must be absolute");
        }

        foreach (var key in (string[])["parentSession", "agentPreset"])
        {
            if (record.Get(key) is not null and not SessionJsonString)
            {
                throw new SessionFormatException($"{Label} {key} must be a string");
            }
        }

        if (record.Get("origin") is not null && record.Get("origin") is not SessionJsonString { Value: "subagent" })
        {
            throw new SessionFormatException($"{Label} origin must be \"subagent\"");
        }
    }

    /// <summary>要求一个普通 JSON 对象。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>这个对象。</returns>
    /// <exception cref="SessionFormatException">不是对象。</exception>
    public static SessionJsonObject ReleasedV2Record(SessionJsonValue? value, string label) =>
        value as SessionJsonObject ?? throw new SessionFormatException($"{label} must be an object");

    /// <summary>要求名单内的每个成员都在，且没有名单外的成员。</summary>
    /// <param name="value">候选对象。</param>
    /// <param name="required">必须存在的成员。</param>
    /// <param name="optional">额外允许的成员。</param>
    /// <param name="label">诊断主语。</param>
    /// <exception cref="SessionFormatException">少了一个必填成员，或多了成员。</exception>
    /// <remarks>
    /// <b>先查少、再查多——与 v1 相反。</b> v1 的注释解释了"先查多"的理由（截断误判），
    /// v2 选了另一头：一个"少了一个键"的对象更像被未来的版本删掉了语义，报"少了"更贴切。
    /// 两个方向都是已发布的诊断，不能统一。
    /// </remarks>
    public static void AssertReleasedV2Keys(
        SessionJsonObject value,
        IReadOnlyList<string> required,
        IReadOnlyList<string> optional,
        string label)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var key in required)
        {
            if (!value.ContainsKey(key))
            {
                throw new SessionFormatException($"{label} lacks required field {key}");
            }
        }

        var allowed = new HashSet<string>(required, StringComparer.Ordinal);
        foreach (var key in optional)
        {
            allowed.Add(key);
        }

        foreach (var (key, _) in value.Entries)
        {
            if (!allowed.Contains(key))
            {
                throw new SessionFormatException($"{label} has unexpected field {key}");
            }
        }
    }

    /// <summary>还原并校验一份 v2 产物（当前格式口径）。</summary>
    /// <param name="artifact">词汇还原后的产物。</param>
    /// <param name="knownEventTypes">本构建认识的事件类型。</param>
    /// <param name="relationshipHeaderVersion">关系校验按哪一代解释版本敏感规则；缺省用产物自己的。</param>
    /// <returns>同一份已校验的产物。</returns>
    public static SessionFormatArtifact RestoreReleasedV2Artifact(
        SessionFormatArtifact artifact,
        IReadOnlySet<string> knownEventTypes,
        long? relationshipHeaderVersion = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(knownEventTypes);
        Validate(artifact, ReleasedV2ValidationMode.Current, knownEventTypes,
            relationshipHeaderVersion ?? artifact.Header.Version);
        return artifact;
    }

    /// <summary>不解释事件词表地校验一份 v2 物理产物。</summary>
    /// <param name="artifact">v2 物理产物。</param>
    public static void AssertReleasedV2PhysicalArtifact(SessionFormatArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        Validate(artifact, ReleasedV2ValidationMode.Physical, null, artifact.Header.Version);
    }

    private static void Validate(
        SessionFormatArtifact artifact,
        ReleasedV2ValidationMode mode,
        IReadOnlySet<string>? knownEventTypes,
        long relationshipHeaderVersion)
    {
        AssertReleasedV2Header(artifact.Header);
        var cut = SessionFormatJson.Count(artifact.InheritedEventCount, "format v2 inherited event count");
        if (cut > artifact.Events.Count)
        {
            throw new SessionFormatException("format v2 inherited event count exceeds its events");
        }

        if (!artifact.Header.IsSeeded && cut != 0)
        {
            throw new SessionFormatException("unseeded format v2 Session has inherited events");
        }

        long? lastInheritedMarker = null;
        for (var index = 0; index < artifact.Events.Count; index++)
        {
            var @event = artifact.Events[index];
            var type = @event.Type;
            ReleasedV2EventDispositions.All.TryGetValue(type, out var disposition);
            var installed = knownEventTypes?.Contains(type) == true;
            var ignorableUnknown = disposition is null && @event.Get("ignorable") is SessionJsonBoolean { Value: true };
            if (mode == ReleasedV2ValidationMode.Current && disposition is null && !installed && !ignorableUnknown)
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"format v2 contains unknown event type {ReleasedV0Js.JsonString(new SessionJsonString(type))} at seq {index}");
            }

            var surface = disposition is not null && SurfaceEventTypes.Contains(type);
            var optional = mode == ReleasedV2ValidationMode.Physical || disposition is null
                ? SurfaceOptional
                : surface ? SurfaceOptional : LogOptional;
            AssertReleasedV2Keys(@event, EventRequired, optional, $"format v2 event {index}");
            if (@event.Seq != index)
            {
                throw new SessionFormatException($"format v2 event {index} is not dense");
            }

            SessionFormatJson.SafeInteger(@event.Get("time"), $"format v2 event {index} time");
            if (@event.Get("ignorable") is not null && @event.Get("ignorable") is not SessionJsonBoolean { Value: true })
            {
                throw new SessionFormatException($"format v2 event {index} ignorable must be true when present");
            }

            if (type == "session/end-seed")
            {
                var data = ReleasedV2Record(@event.Data, $"session/end-seed {index} data");
                if (data.Get("inherited") is SessionJsonBoolean { Value: true })
                {
                    lastInheritedMarker = index;
                }
            }
        }

        if (artifact.Header.IsSeeded && lastInheritedMarker != cut)
        {
            throw new SessionFormatException(
                "format v2 seeded header disagrees with its last inherited end-seed marker");
        }

        if (!artifact.Header.IsSeeded && lastInheritedMarker is not null)
        {
            throw new SessionFormatException("format v2 unseeded Session contains an inherited end-seed marker");
        }

        if (mode == ReleasedV2ValidationMode.Current)
        {
            ReleasedV0Relationships.AssertReleasedArtifactRelationships(
                artifact with { Header = artifact.Header.WithVersion(relationshipHeaderVersion) },
                RelationshipExtensions);
        }
    }
}
