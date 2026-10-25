namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;
using Dsh.Session.Format.V2ToV3;

/// <summary>造 v2/v3 逻辑产物、跑单条边与整条链的小工具。</summary>
/// <remarks>
/// <b>构造器与上游 <c>event()</c>/<c>migrate()</c> 逐字对应：</b> 上游的事件是普通对象，
/// 这里的事件是 <see cref="SessionFormatEvent"/>——它在构造时就把
/// <c>type</c>/<c>seq</c>/<c>time</c>/<c>data</c> 判了一遍（见 `C123`）。
/// 于是上游"缺成员的事件"这一类用例在本仓**造不出来**，测试里会逐条注明。
/// </remarks>
internal static class V3
{
    /// <summary>v0 → v1 → v2 → v3 的完整目录（与真实构建的接线一致）。</summary>
    internal static ISessionFormatCatalog Catalog { get; } = SessionFormatCatalog.Create(
        new SessionFormatCatalogOptions(
            3,
            [ReleasedV0Codecs.V0, ReleasedV0Codecs.V1, ReleasedV2SessionFormatCodec.Instance, ReleasedV3SessionFormatCodec.Instance],
            [SessionFormatV0ToV1Migration.Instance, SessionFormatV1ToV2Migration.Instance, SessionFormatV2ToV3Migration.Instance],
            header =>
            {
                ReleasedV3Validation.AssertReleasedV3Header(header);
                return header;
            },
            artifact => ReleasedV3Validation.RestoreReleasedV3Artifact(artifact, new HashSet<string>(StringComparer.Ordinal)),
            artifact => ReleasedV3Validation.RestoreReleasedV3Artifact(artifact, new HashSet<string>(StringComparer.Ordinal)),
            ReleasedV3SessionFormatCodec.Instance));

    internal static SessionJsonObject Obj(params (string Key, SessionJsonValue Value)[] entries) =>
        SessionJson.Object(entries);

    internal static SessionJsonArray Arr(params SessionJsonValue[] items) => SessionJson.Array(items);

    internal static SessionJsonString Str(string value) => new(value);

    internal static SessionJsonNumber Num(long value) => SessionJsonNumber.Of(value);

    internal static SessionJsonNumber Num(double value) => SessionJsonNumber.Of(value);

    internal static SessionJsonBoolean Bool(bool value) => SessionJsonBoolean.Of(value);

    internal static SessionJsonValue Null => SessionJsonNull.Instance;

    /// <summary>一个请求头里的模型配置。</summary>
    internal static SessionJsonObject Config() => Obj(("provider", Str("mock")), ("model", Str("mock")));

    /// <summary>模型来源。</summary>
    internal static SessionJsonObject ModelSource() =>
        Obj(("kind", Str("model")), ("provider", Str("mock")), ("model", Str("mock")));

    /// <summary>一个文本块。</summary>
    internal static SessionJsonObject Text(string text = "input") => Obj(("type", Str("text")), ("text", Str(text)));

    /// <summary>一条用户消息本体。</summary>
    internal static SessionJsonObject UserMessage(string id = "user", string text = "input") =>
        Obj(
            ("id", Str(id)),
            ("role", Str("user")),
            ("content", Arr(Text(text))),
            ("source", Obj(("kind", Str("user")))));

    /// <summary>一条 <c>request/header</c> 的载荷；<paramref name="system"/> 传空表示不写这个键。</summary>
    internal static SessionJsonObject Request(string? system = null, string reason = "initial")
    {
        var header = new List<KeyValuePair<string, SessionJsonValue>> { new("config", Config()) };
        if (system is not null)
        {
            header.Add(new("system", Str(system)));
        }

        return Obj(("reason", Str(reason)), ("header", new SessionJsonObject(header)));
    }

    /// <summary>一条逻辑事件；<paramref name="extra"/> 按给出顺序追加在 <c>data</c> 之后。</summary>
    internal static SessionFormatEvent Event(
        string type,
        long seq,
        long time,
        SessionJsonValue? data,
        params (string Key, SessionJsonValue Value)[] extra)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", Str(type)),
            new("seq", Num(seq)),
            new("time", Num(time)),
            new("data", data ?? Null),
        };
        foreach (var (key, value) in extra)
        {
            entries.Add(new(key, value));
        }

        return new SessionFormatEvent(entries);
    }

    /// <summary>同上，时间取 <c>seq + 1</c>（上游 <c>time: seq + 1</c>）。</summary>
    internal static SessionFormatEvent Event(
        string type,
        long seq,
        SessionJsonValue? data,
        params (string Key, SessionJsonValue Value)[] extra) =>
        Event(type, seq, seq + 1, data, extra);

    /// <summary>表面操作：追加。</summary>
    internal static (string, SessionJsonValue) Append() => ("surfaceOp", Str("append"));

    /// <summary>v2 的替换标记（<c>start</c>/<c>end</c>）。</summary>
    internal static SessionJsonObject Replace(long start, long end, bool extra = false)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("op", Str("replace")),
            new("start", Num(start)),
            new("end", Num(end)),
        };
        if (extra)
        {
            entries.Add(new("extra", Bool(true)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>v3 的替换标记（<c>startSeq</c>/<c>endSeq</c>）。</summary>
    internal static SessionJsonObject ReplaceV3(long startSeq, long endSeq) =>
        Obj(("op", Str("replace")), ("startSeq", Num(startSeq)), ("endSeq", Num(endSeq)));

    /// <summary>按数组下标重排序号（上游 <c>dense()</c>）。</summary>
    internal static IReadOnlyList<SessionFormatEvent> Dense(params SessionFormatEvent[] events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var output = new List<SessionFormatEvent>(events.Length);
        for (var index = 0; index < events.Length; index++)
        {
            output.Add(events[index].With("seq", Num(index)));
        }

        return output;
    }

    /// <summary>一个 v2 逻辑头。</summary>
    internal static SessionFormatHeader SourceHeader(
        string id = "stage",
        long createdAt = 1,
        bool isSeeded = false,
        bool parent = false,
        string? agentPreset = null)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("version", Num(2)),
            new("id", Str(id)),
            new("createdAt", Num(createdAt)),
        };
        if (parent)
        {
            entries.Add(new("parentSession", Str("parent")));
        }

        entries.Add(new("isSeeded", Bool(isSeeded)));
        entries.Add(new("delegationDepth", Num(0)));
        if (agentPreset is not null)
        {
            entries.Add(new("agentPreset", Str(agentPreset)));
        }

        return new SessionFormatHeader(entries);
    }

    /// <summary>一个 v3 逻辑头（源头的版本号换掉）。</summary>
    internal static SessionFormatHeader TargetHeader(SessionFormatHeader source) =>
        source.WithVersion(3);

    /// <summary>一份逻辑产物。</summary>
    internal static SessionFormatArtifact Artifact(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? header = null,
        long inheritedEventCount = 0) =>
        new(header ?? TargetHeader(SourceHeader()), inheritedEventCount, events);

    /// <summary>直接拿到 v2→v3 的正文阶段与收集器。</summary>
    internal static (ISessionFormatMigrationStage Stage, SessionFormatEventCollector Collector, SessionFormatHeader Target) Start(
        SessionFormatHeader? source = null,
        long? sourceCut = 0)
    {
        var sourceHeader = source ?? SourceHeader();
        var migration = SessionFormatV2ToV3Migration.Instance;
        var target = migration.MigrateHeader(sourceHeader);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            sourceHeader,
            target,
            sourceCut is null ? Optional<long>.Unset : Optional<long>.Of(sourceCut.Value),
            SessionFormatSourceKind.Decoded));
        return (stage, new SessionFormatEventCollector(), target);
    }

    /// <summary>沿 v2→v3 一条边搬过去（不跑最终校验）。</summary>
    internal static SessionFormatArtifact Migrate(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? source = null,
        long? sourceCut = 0)
    {
        ArgumentNullException.ThrowIfNull(events);
        var sourceHeader = source ?? SourceHeader();
        var migration = SessionFormatV2ToV3Migration.Instance;
        var target = migration.MigrateHeader(sourceHeader);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            sourceHeader,
            target,
            sourceCut is null ? Optional<long>.Unset : Optional<long>.Of(sourceCut.Value),
            SessionFormatSourceKind.Decoded));
        var collector = new SessionFormatEventCollector();
        foreach (var @event in events)
        {
            stage.TransformEvent(@event, collector);
        }

        return new SessionFormatArtifact(target, stage.Finish(collector), collector.Values);
    }

    /// <summary>同上，但按数组下标重排序号（上游把 <c>{ ...row, seq }</c> 送进去的那种写法）。</summary>
    /// <param name="rows">源事件，<c>seq</c> 一律被下标覆盖。</param>
    /// <param name="source">v2 逻辑源。</param>
    /// <param name="sourceCut">源继承切点；<c>null</c> 表示"不知道"。</param>
    /// <returns>v3 产物（未过最终校验）。</returns>
    internal static SessionFormatArtifact MigrateIndexed(
        IReadOnlyList<SessionFormatEvent> rows,
        SessionFormatHeader? source = null,
        long? sourceCut = 0)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var sourceHeader = source ?? SourceHeader();
        var migration = SessionFormatV2ToV3Migration.Instance;
        var target = migration.MigrateHeader(sourceHeader);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            sourceHeader,
            target,
            sourceCut is null ? Optional<long>.Unset : Optional<long>.Of(sourceCut.Value),
            SessionFormatSourceKind.Decoded));
        var collector = new SessionFormatEventCollector();
        for (var index = 0; index < rows.Count; index++)
        {
            stage.TransformEvent(rows[index].With("seq", Num(index)), collector);
        }

        return new SessionFormatArtifact(target, stage.Finish(collector), collector.Values);
    }

    /// <summary>搬过去之后按 v3 校验一遍。</summary>
    internal static SessionFormatArtifact Restore(SessionFormatArtifact artifact, params string[] knownEventTypes)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return ReleasedV3Validation.RestoreReleasedV3Artifact(
            artifact,
            new HashSet<string>(knownEventTypes, StringComparer.Ordinal));
    }

    /// <summary>搬过去并校验（上游 migration.spec 的 <c>migrate</c> 口径）。</summary>
    internal static SessionFormatArtifact MigrateAndRestore(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? source = null,
        long? sourceCut = 0,
        params string[] knownEventTypes) =>
        Restore(Migrate(events, source, sourceCut), knownEventTypes);

    /// <summary>写出去再读回来（上游 <c>roundTrip</c> / <c>reopen</c> 的编解码器口径）。</summary>
    /// <remarks>
    /// 这条路**不走目录**：直接拿 v3 编解码器把头和每一行编码成物理记录，再解得。
    /// 判据是"迁移出来的东西能不能当 v3 的合法输入读回同一份"——所以编码器这关
    /// （<c>encodeEvent</c> 里的准入）也是被判的一部分。
    /// </remarks>
    internal static SessionFormatArtifact RoundTrip(SessionFormatArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var codec = ReleasedV3SessionFormatCodec.Instance;
        var decoder = codec.CreateDecoder(codec.EncodeHeader(artifact.Header, artifact.InheritedEventCount), SessionFormatRecovery.Strict);
        var collector = new SessionFormatEventCollector();
        foreach (var @event in artifact.Events)
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        return Restore(new SessionFormatArtifact(decoder.Header, decoder.Finish(collector), collector.Values));
    }

    /// <summary>v2 物理头。</summary>
    internal static SessionJsonObject PhysicalV2Header(
        string id = "stage",
        bool isSeeded = false,
        string? parentSession = null,
        string? agentPreset = null)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", Str("session")),
            new("version", Num(2)),
            new("id", Str(id)),
            new("createdAt", Num(1)),
        };
        if (parentSession is not null)
        {
            entries.Add(new("parentSession", Str(parentSession)));
        }

        entries.Add(new("isSeeded", Bool(isSeeded)));
        entries.Add(new("delegationDepth", Num(0)));
        if (agentPreset is not null)
        {
            entries.Add(new("agentPreset", Str(agentPreset)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>v3 物理头。</summary>
    internal static SessionJsonObject PhysicalV3Header(
        string id = "stage",
        bool isSeeded = false,
        string? parentSession = null,
        string? agentPreset = null) =>
        PhysicalV2Header(id, isSeeded, parentSession, agentPreset).With("version", Num(3));

    /// <summary>经完整目录把一段逻辑事件读成 v3 产物。</summary>
    internal static SessionFormatArtifact Reopen(
        IReadOnlyList<SessionFormatEvent> events,
        SessionJsonObject physicalHeader,
        SessionFormatValidation validation = SessionFormatValidation.Current)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(physicalHeader);
        var restore = Catalog.CreateRestore(
            physicalHeader,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));
        foreach (var @event in events)
        {
            restore.DecodeRow(@event);
        }

        return restore.Finish();
    }

    /// <summary>按表面操作重放表面，算出每个请求时刻的模型输入（上游 <c>requests()</c>）。</summary>
    /// <param name="events">一段事件。</param>
    /// <param name="version">2 表示读 <c>start/end</c> 并把提示词从 <c>header.system</c> 取出来；3 表示读 <c>startSeq/endSeq</c>。</param>
    /// <returns>每个 <c>request/header</c> 时刻的输入序列。</returns>
    /// <remarks>
    /// <b>这是这批判据的核心工具。</b> 它不关心"事件长什么样"，只回答"模型当年看到了什么"。
    /// v2→v3 把系统提示词从请求快照提成了表面事件，两边重放必须得到同一串消息。
    /// </remarks>
    internal static IReadOnlyList<IReadOnlyList<SessionJsonObject>> Requests(
        IReadOnlyList<SessionFormatEvent> events,
        long version)
    {
        ArgumentNullException.ThrowIfNull(events);
        var surface = new List<SessionFormatEvent>();
        var prompt = string.Empty;
        var result = new List<IReadOnlyList<SessionJsonObject>>();
        foreach (var @event in events)
        {
            var operation = @event.Get("surfaceOp");
            if (operation is SessionJsonString { Value: "append" })
            {
                surface.Add(@event);
            }
            else if (operation is SessionJsonObject replace)
            {
                var start = surface.FindIndex(candidate => candidate.Seq
                    == SessionFormatJson.Count(replace.Get(version == 2 ? "start" : "startSeq"), "start"));
                var end = surface.FindIndex(candidate => candidate.Seq
                    == SessionFormatJson.Count(replace.Get(version == 2 ? "end" : "endSeq"), "end"));
                surface.RemoveRange(start, Math.Max(0, end - start + 1));
                surface.Insert(start, @event);
            }

            if (@event.Type != "request/header")
            {
                continue;
            }

            var header = (SessionJsonObject)((SessionJsonObject)@event.Data).Get("header")!;
            prompt = (header.Get("system") as SessionJsonString)?.Value ?? string.Empty;
            var messages = new List<SessionJsonObject>();
            foreach (var entry in surface)
            {
                var data = (SessionJsonObject)entry.Data;
                var message = entry.Type == "user/message" ? data : (SessionJsonObject)data.Get("message")!;
                var content = (SessionJsonArray)message.Get("content")!;
                if (entry.Type == "system/message" && content.Items.Count == 0)
                {
                    continue;
                }

                messages.Add(Obj(("role", message.Get("role")!), ("content", content)));
            }

            if (version == 2 && prompt.Length > 0)
            {
                messages.Insert(0, Obj(
                    ("role", Str("system")),
                    ("content", Arr(Obj(("type", Str("text")), ("text", Str(prompt)))))));
            }

            result.Add(messages);
        }

        return result;
    }

    /// <summary>按请求序列判定：两者逐条结构相等。</summary>
    internal static void AssertSameRequests(
        IReadOnlyList<IReadOnlyList<SessionJsonObject>> expected,
        IReadOnlyList<IReadOnlyList<SessionJsonObject>> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].Count, actual[index].Count);
            for (var inner = 0; inner < expected[index].Count; inner++)
            {
                Assert.True(
                    expected[index][inner].DeepEquals(actual[index][inner]),
                    $"request {index} message {inner} differs:\nexpected {SessionJsonText.Render(expected[index][inner])}\nactual   {SessionJsonText.Render(actual[index][inner])}");
            }
        }
    }

    /// <summary>按事件判定：两者结构相等。</summary>
    internal static void AssertSame(IReadOnlyList<SessionFormatEvent> expected, IReadOnlyList<SessionFormatEvent> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.True(
                expected[index].DeepEquals(actual[index]),
                $"event {index} differs:\nexpected {SessionJsonText.Render(expected[index])}\nactual   {SessionJsonText.Render(actual[index])}");
        }
    }

    /// <summary>按产物判定：头、切点、事件三者结构相等。</summary>
    /// <remarks>
    /// <see cref="SessionFormatArtifact"/> 是 record，但它带的是一份**列表**——
    /// record 的自动相等对集合是引用比较，于是"两份形状一样的产物"会被判成不等。
    /// 上游的 <c>toEqual</c> 是深比较，这里照着补。
    /// </remarks>
    internal static void AssertSameArtifact(SessionFormatArtifact expected, SessionFormatArtifact actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        Assert.Equal(expected.InheritedEventCount, actual.InheritedEventCount);
        Assert.True(
            expected.Header.DeepEquals(actual.Header),
            $"header differs:\nexpected {SessionJsonText.Render(expected.Header)}\nactual   {SessionJsonText.Render(actual.Header)}");
        AssertSame(expected.Events, actual.Events);
    }
}
