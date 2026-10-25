namespace Dsh.Session.Format.V1ToV2.Tests;

using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;

/// <summary>构造 v1/v2 物理行、逻辑产物、跑整条链与单条边的小工具。</summary>
internal static class V2
{
    /// <summary>v0 → v1 → v2 的完整目录（与真实构建的接线一致）。</summary>
    internal static ISessionFormatCatalog Catalog { get; } = SessionFormatCatalog.Create(
        new SessionFormatCatalogOptions(
            2,
            [ReleasedV0Codecs.V0, ReleasedV0Codecs.V1, ReleasedV2SessionFormatCodec.Instance],
            [SessionFormatV0ToV1Migration.Instance, SessionFormatV1ToV2Migration.Instance],
            V2TestValidation.AssertReleasedV2Header,
            V2TestValidation.AssertReleasedV2Artifact,
            V2TestValidation.AssertReleasedV2Artifact,
            ReleasedV2SessionFormatCodec.Instance));

    internal static SessionJsonObject Obj(params (string Key, SessionJsonValue Value)[] entries) =>
        SessionJson.Object(entries);

    internal static SessionJsonArray Arr(params SessionJsonValue[] items) => SessionJson.Array(items);

    /// <summary>v2 物理头；可选项按写出顺序插入。</summary>
    internal static SessionJsonObject PhysicalV2Header(
        string id = "codec",
        long createdAt = 1,
        bool isSeeded = false,
        string? cwd = null,
        string? parentSession = null,
        string? origin = null,
        string? agentPreset = null,
        long delegationDepth = 0)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString("session")),
            new("version", SessionJsonNumber.Of(2)),
            new("id", new SessionJsonString(id)),
            new("createdAt", SessionJsonNumber.Of(createdAt)),
        };
        Append(entries, "cwd", cwd);
        Append(entries, "parentSession", parentSession);
        entries.Add(new("isSeeded", SessionJsonBoolean.Of(isSeeded)));
        Append(entries, "origin", origin);
        entries.Add(new("delegationDepth", SessionJsonNumber.Of(delegationDepth)));
        Append(entries, "agentPreset", agentPreset);
        return new SessionJsonObject(entries);
    }

    /// <summary>v1 物理头；<paramref name="seedLength"/> 传空表示不写这个键。</summary>
    internal static SessionJsonObject PhysicalV1Header(
        SessionFormatHeader header,
        long inheritedEventCount)
    {
        ArgumentNullException.ThrowIfNull(header);
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString("session")),
            new("version", SessionJsonNumber.Of(1)),
            new("id", new SessionJsonString(header.Id)),
            new("createdAt", SessionJsonNumber.Of(header.CreatedAt)),
        };
        if (header.Cwd.HasValue)
        {
            entries.Add(new("cwd", new SessionJsonString(header.Cwd.Value)));
        }

        if (header.ParentSession.HasValue)
        {
            entries.Add(new("parentSession", new SessionJsonString(header.ParentSession.Value)));
        }

        if (header.IsSeeded)
        {
            entries.Add(new("seedLength", SessionJsonNumber.Of(inheritedEventCount)));
        }

        if (header.Origin.HasValue)
        {
            entries.Add(new("origin", new SessionJsonString(header.Origin.Value)));
        }

        entries.Add(new("delegationDepth", SessionJsonNumber.Of(header.DelegationDepth)));
        if (header.AgentPreset.HasValue)
        {
            entries.Add(new("agentPreset", new SessionJsonString(header.AgentPreset.Value)));
        }

        return new SessionJsonObject(entries);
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
            new("type", new SessionJsonString(type)),
            new("seq", SessionJsonNumber.Of(seq)),
            new("time", SessionJsonNumber.Of(time)),
            new("data", data ?? SessionJsonNull.Instance),
        };
        foreach (var (key, value) in extra)
        {
            entries.Add(new(key, value));
        }

        return new SessionFormatEvent(entries);
    }

    internal static SessionFormatEvent Event(
        string type,
        long seq,
        SessionJsonValue? data,
        params (string Key, SessionJsonValue Value)[] extra) =>
        Event(type, seq, 1_000 + seq, data, extra);

    /// <summary>一条带流（不带流）的助手消息载荷。</summary>
    internal static SessionJsonObject AssistantData(
        SessionJsonValue? content = null,
        SessionJsonValue? stream = null,
        SessionJsonValue? usage = null,
        SessionJsonValue? replayState = null,
        bool interrupted = false,
        long turn = 1,
        long step = 1)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("turn", SessionJsonNumber.Of(turn)),
            new("step", SessionJsonNumber.Of(step)),
            new("message", Message(content, replayState)),
            new("stream", stream ?? Arr()),
        };
        if (usage is not null)
        {
            entries.Add(new("usage", usage));
        }

        if (interrupted)
        {
            entries.Add(new("interrupted", SessionJsonBoolean.True));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>一条助手消息本体。</summary>
    internal static SessionJsonObject Message(
        SessionJsonValue? content = null,
        SessionJsonValue? replayState = null,
        string id = "assistant-1")
    {
        var source = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("kind", new SessionJsonString("model")),
            new("provider", new SessionJsonString("mock")),
            new("model", new SessionJsonString("mock")),
        };
        if (replayState is not null)
        {
            source.Add(new("replayState", replayState));
        }

        return Obj(
            ("id", new SessionJsonString(id)),
            ("role", new SessionJsonString("assistant")),
            ("content", content ?? Arr(Obj(("type", new SessionJsonString("text")), ("text", new SessionJsonString("hello"))))),
            ("source", new SessionJsonObject(source)));
    }

    /// <summary>一条用户消息本体。</summary>
    internal static SessionJsonObject UserMessage(string id = "user-1", string text = "question") =>
        Obj(
            ("id", new SessionJsonString(id)),
            ("role", new SessionJsonString("user")),
            ("content", Arr(Obj(("type", new SessionJsonString("text")), ("text", new SessionJsonString(text))))),
            ("source", Obj(("kind", new SessionJsonString("user")))));

    internal static SessionFormatArtifact Artifact(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? header = null,
        long inheritedEventCount = 0) =>
        new(header ?? V1Header(), inheritedEventCount, events);

    /// <summary>一个最小的 v1 逻辑头。</summary>
    internal static SessionFormatHeader V1Header(
        string id = "stage",
        long createdAt = 1,
        bool isSeeded = false,
        bool parent = false,
        long delegationDepth = 0) =>
        new(
        [
            new("version", SessionJsonNumber.Of(1)),
            new("id", new SessionJsonString(id)),
            new("createdAt", SessionJsonNumber.Of(createdAt)),
            .. parent ? [new KeyValuePair<string, SessionJsonValue>("parentSession", new SessionJsonString("parent"))] : Array.Empty<KeyValuePair<string, SessionJsonValue>>(),
            new("isSeeded", SessionJsonBoolean.Of(isSeeded)),
            new("delegationDepth", SessionJsonNumber.Of(delegationDepth)),
        ]);

    /// <summary>沿 v1→v2 一条边把逻辑产物搬过去（经完整目录，含物理解码）。</summary>
    internal static SessionFormatArtifact Migrate(SessionFormatArtifact source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var restore = Catalog.CreateRestore(
            PhysicalV1Header(source.Header, source.InheritedEventCount),
            SessionFormatRestoreOptions.Strict);
        foreach (var @event in source.Events)
        {
            restore.DecodeRow(@event);
        }

        return restore.Finish();
    }

    /// <summary>直接拿到 v1→v2 的正文阶段（不经目录，便于单独喂事件与串）。</summary>
    internal static (ISessionFormatMigrationStage Stage, SessionFormatEventCollector Output) Harness(
        string id = "stage",
        bool seeded = false,
        long sourceCut = 0,
        SessionFormatSourceKind kind = SessionFormatSourceKind.Decoded)
    {
        var sourceHeader = V1Header(id, parent: seeded, isSeeded: seeded);
        var migration = SessionFormatV1ToV2Migration.Instance;
        var target = migration.MigrateHeader(sourceHeader);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            sourceHeader,
            target,
            Optional<long>.Of(sourceCut),
            kind));
        return (stage, new SessionFormatEventCollector());
    }

    /// <summary>造一段"已经压好的"v1 串。</summary>
    internal static ReleasedAssistantChunkRun PackedRun(
        long firstSeq,
        SessionJsonObject stream,
        long lastTime,
        long turn = 1,
        long step = 1,
        long? eventCount = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var kind = (stream.Get("type") as SessionJsonString)?.Value
            ?? throw new ArgumentException("stream type missing", nameof(stream));
        var run = ReleasedAssistantChunkRun.FromPackedStream(kind, firstSeq, turn, step, stream, lastTime);
        if (eventCount is not null && eventCount != run.EventCount)
        {
            throw new ArgumentException("eventCount must agree with the packed payload", nameof(eventCount));
        }

        return run;
    }

    private static void Append(
        List<KeyValuePair<string, SessionJsonValue>> entries,
        string key,
        string? value)
    {
        if (value is not null)
        {
            entries.Add(new(key, new SessionJsonString(value)));
        }
    }
}
