namespace Dsh.Session.Format.V2ToV3;

using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;

/// <summary>已发布 v3 的头与产物校验（上游 <c>validation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v3 的头就是 v2 的头加一个版本号。</b> 这一代没有新增字段，所以
/// <see cref="AssertReleasedV3Header"/> 是"版本号对，然后按 v2 判一遍"。
/// </para>
/// <para>
/// <b>关系校验需要一份"投影视图"。</b> C# 的冻结关系状态机认的是 v2 的名字
/// （<c>tool/code-dispatch*</c>、<c>user/message</c> 形状的 system 消息、修复 id 的旧后缀），
/// 而 v3 已经换了名。于是这里造一份只在这个函数里活着的投影，喂给它；
/// <b>返回给调用方的产物一个字都不改</b>。
/// </para>
/// <para>
/// <b>系统消息的"受保护头"是 v3 唯一新增的跨事件规则：</b> 第一条表面必须是
/// <c>system/message</c> 的 append；之后每次换提示词只能"替换恰好当前那条"；
/// 别的表面替换与压缩都不许遮住它。
/// </para>
/// </remarks>
public static class ReleasedV3Validation
{
    /// <summary>校验 v3 逻辑头。</summary>
    /// <param name="header">逻辑头。</param>
    /// <exception cref="SessionFormatException">形状不对。</exception>
    public static void AssertReleasedV3Header(SessionFormatHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (header.Get("version") is not SessionJsonNumber { Value: 3 })
        {
            throw new SessionFormatException("expected format v3 header");
        }

        ReleasedV2Validation.AssertReleasedV2Header(header.WithVersion(2));
    }

    /// <summary>校验系统归属、受保护头操作、普通关系与继承切点。</summary>
    /// <param name="artifact">脱离的 v3 产物。</param>
    /// <param name="knownEventTypes">本构建认识的事件类型。</param>
    /// <returns>同一份已校验的产物（内容不变）。</returns>
    public static SessionFormatArtifact RestoreReleasedV3Artifact(
        SessionFormatArtifact artifact,
        IReadOnlySet<string> knownEventTypes)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(knownEventTypes);
        AssertReleasedV3Header(artifact.Header);

        (SessionJsonValue? Turn, SessionJsonValue? Step)? step = null;
        long? head = null;
        var hasSurface = false;
        var projected = new List<SessionFormatEvent>(artifact.Events.Count);
        foreach (var @event in artifact.Events)
        {
            AssertV3EventAdmission(@event);
            V3Payload.AssertV3Event(@event, knownEventTypes);
            var system = @event.Type == "system/message";
            if (@event.Type == "step/start")
            {
                var data = V3Payload.Record(@event.Data, @event.Type);
                step = (data.Get("turn"), data.Get("step"));
            }
            else if (@event.Type is "step/end" or "turn/end")
            {
                step = null;
            }

            if (system)
            {
                var data = V3Payload.Record(@event.Data, "system/message");
                if (step is null
                    || !Same(step.Value.Turn, data.Get("turn"))
                    || !Same(step.Value.Step, data.Get("step")))
                {
                    throw new SessionFormatException("system/message does not match an open step");
                }

                var operation = @event.Get("surfaceOp");
                if (hasSurface && head is null)
                {
                    throw new SessionFormatException("system/message requires a protected first surface head");
                }

                if (operation is SessionJsonString { Value: "append" })
                {
                    head ??= @event.Seq;
                }
                else
                {
                    var replace = V3Payload.Record(operation, "system replacement");
                    var start = SessionFormatJson.Count(replace.Get("startSeq"), "system replacement startSeq");
                    var end = SessionFormatJson.Count(replace.Get("endSeq"), "system replacement endSeq");
                    if (start == head || end == head)
                    {
                        if (start != head || end != head)
                        {
                            throw new SessionFormatException(
                                "system/message must replace exactly the current system head");
                        }

                        head = @event.Seq;
                    }
                }
            }
            else if (V3Payload.SurfaceTypes.Contains(@event.Type)
                && @event.Get("surfaceOp") is not SessionJsonString { Value: "append" })
            {
                var replace = V3Payload.Record(@event.Get("surfaceOp"), "surface replacement");
                var start = SessionFormatJson.Count(replace.Get("startSeq"), "surface replacement startSeq");
                var end = SessionFormatJson.Count(replace.Get("endSeq"), "surface replacement endSeq");
                if (start == head || end == head)
                {
                    throw new SessionFormatException("surface replacement cannot shadow the protected system head");
                }
            }

            if (@event.Type is "compaction/prune" or "compaction/summary")
            {
                var data = V3Payload.Record(@event.Data, @event.Type);
                if (head is not null
                    && data.Get("shadowedSeqs") is SessionJsonArray seqs
                    && seqs.Items.Any(seq => seq is SessionJsonNumber { Value: var value } && (long)value == head.Value))
                {
                    throw new SessionFormatException("compaction cannot shadow the protected system head");
                }
            }

            if (V3Payload.SurfaceTypes.Contains(@event.Type))
            {
                hasSurface = true;
            }

            projected.Add(ProjectEndpoints(@event));
        }

        ReleasedV2Validation.RestoreReleasedV2Artifact(
            artifact with { Header = artifact.Header.WithVersion(2), Events = projected },
            knownEventTypes,
            relationshipHeaderVersion: 3);
        return artifact;
    }

    private static bool Same(SessionJsonValue? left, SessionJsonValue? right) =>
        left is null || right is null ? left is null && right is null : left.DeepEquals(right);

    /// <summary>拒绝必须前置、却已退役的 PTC 词（只有带 `ignorable` 才放行）。</summary>
    /// <param name="event">信封。</param>
    /// <exception cref="SessionFormatUnsupportedMigrationException">没有 `ignorable` 的退役事件。</exception>
    public static void AssertV3EventAdmission(SessionJsonObject @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var type = (@event.Get("type") as SessionJsonString)?.Value;
        if (type is "tool/code-dispatch-start" or "tool/code-dispatch"
            && @event.Get("ignorable") is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatUnsupportedMigrationException(
                "format v3 contains unknown event type " + ReleasedV0Js.JsonString(new SessionJsonString(type))
                + " at seq " + (@event.Get("seq") is SessionJsonNumber { Value: var seq } ? seq.ToString("0") : "?"));
        }
    }

    /// <summary>喂给冻结关系状态机的投影（只在这个文件里活着）。</summary>
    /// <param name="event">v3 事件。</param>
    /// <returns>v2 形状的事件。</returns>
    /// <remarks>
    /// <b>两步：先换名字，再把替换端点改回旧名字。</b> 冻结的关系层读的是
    /// <c>surfaceOp.start</c>/<c>end</c>，v3 写的是 <c>startSeq</c>/<c>endSeq</c>——
    /// 漏了第二步，关系层看到的是一条"没有端点"的替换，于是每条替换都会被判成非法。
    /// </remarks>
    private static SessionFormatEvent ProjectEndpoints(SessionFormatEvent @event)
    {
        var view = ProjectForRelationships(@event);
        if (!V3Payload.SurfaceTypes.Contains(@event.Type)
            || @event.Get("surfaceOp") is not SessionJsonObject replacement)
        {
            return view;
        }

        return view.With("surfaceOp", new SessionJsonObject(
        [
            new("op", new SessionJsonString("replace")),
            new("start", replacement.Get("startSeq")!),
            new("end", replacement.Get("endSeq")!),
        ]));
    }
    private static SessionFormatEvent ProjectForRelationships(SessionFormatEvent @event)
    {
        switch (@event.Type)
        {
            case "tool/ptc-dispatch-start":
                return @event.With("type", new SessionJsonString("tool/code-dispatch-start"));
            case "tool/ptc-dispatch":
                return @event.With("type", new SessionJsonString("tool/code-dispatch"));
            case "tool/code-dispatch-start":
            case "tool/code-dispatch":
                AssertV3EventAdmission(@event);
                // 退役但可忽略的事件不参加已发布的 PTC 生命周期校验。
                return @event.With("type", new SessionJsonString("v3/opaque-released-event"));
            case "system/message":
            {
                var systemMessage = V3Payload.Record(
                    V3Payload.Record(@event.Data, "system data").Get("message"),
                    "system message");
                // 冻结校验要的是一条"表面合法"的事件，不是一条模型可见的替代品。
                return @event
                    .With("type", new SessionJsonString("user/message"))
                    .WithData(systemMessage.With("role", new SessionJsonString("user")));
            }
        }

        if (@event.Type != "tool/result")
        {
            return @event;
        }

        var data = V3Payload.Record(@event.Data, "tool result");
        if (data.Get("error") is not SessionJsonObject error
            || (error.Get("code") as SessionJsonString)?.Value != "TOOL_NOT_STARTED")
        {
            return @event;
        }

        var message = V3Payload.Record(data.Get("message"), "tool message");
        var source = V3Payload.Record(message.Get("source"), "tool source");
        if (!V3Payload.IsRepairIdentity(message.Get("id"), source.Get("callId")))
        {
            return @event;
        }

        var callId = ((SessionJsonString)source.Get("callId")!).Value;
        // 消息身份跨代保留；只有这道私有冻结检查用目标序号。
        return @event.WithData(data.With(
            "message",
            message.With("id", new SessionJsonString(
                "interrupted-tool-result-" + callId + "-" + @event.Seq))));
    }
}
