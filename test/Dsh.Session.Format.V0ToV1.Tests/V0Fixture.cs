namespace Dsh.Session.Format.V0ToV1.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>构造 v0 物理行、解码、迁移的小工具。</summary>
internal static class V0
{
    internal static SessionJsonObject Obj(params (string Key, SessionJsonValue Value)[] entries) =>
        SessionJson.Object(entries);

    internal static SessionJsonArray Arr(params SessionJsonValue[] items) => SessionJson.Array(items);

    /// <summary>造一份物理头；<paramref name="seed"/> 传 <c>-1</c> 表示不写 <c>seedLength</c>。</summary>
    internal static SessionJsonObject PhysicalHeader(
        long version = 0,
        string id = "s1",
        long seed = -1,
        string? cwd = null,
        bool subagent = false,
        long createdAt = 7,
        long delegationDepth = 0)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", "session"),
            new("version", version),
            new("id", id),
            new("createdAt", createdAt),
        };
        if (cwd is not null)
        {
            entries.Add(new("cwd", cwd));
        }

        if (seed >= 0)
        {
            entries.Add(new("seedLength", seed));
        }

        if (subagent)
        {
            entries.Add(new("origin", "subagent"));
        }

        entries.Add(new("delegationDepth", delegationDepth));
        return new SessionJsonObject(entries);
    }

    /// <summary>造一条物理事件行。</summary>
    internal static SessionJsonObject Row(
        string type,
        long seq,
        SessionJsonValue data,
        params (string Key, SessionJsonValue Value)[] extra)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", type),
            new("seq", SessionJsonNumber.Of(seq)),
            new("time", SessionJsonNumber.Of(1_000 + seq)),
            new("data", data),
        };
        foreach (var (key, value) in extra)
        {
            entries.Add(new(key, value));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>一条人类用户消息的载荷（v0 形状：只有 content 与 source）。</summary>
    internal static SessionJsonObject UserData(string text = "hi") =>
        Obj(
            ("content", Arr(Obj(("type", "text"), ("text", text)))),
            ("source", Obj(("kind", "user"))));

    internal static SessionFormatArtifact Decode(
        ISessionFormatCodec codec,
        SessionJsonValue header,
        params SessionJsonValue[] rows) =>
        Decode(codec, header, SessionFormatRecovery.Strict, rows);

    internal static SessionFormatArtifact Decode(
        ISessionFormatCodec codec,
        SessionJsonValue header,
        SessionFormatRecovery recovery,
        params SessionJsonValue[] rows)
    {
        var decoder = codec.CreateDecoder(header, recovery);
        var collector = new SessionFormatEventCollector();
        foreach (var row in rows)
        {
            decoder.DecodeRow(row, collector);
        }

        var inherited = decoder.Finish(collector);
        return new SessionFormatArtifact(decoder.Header, inherited, collector.Values);
    }

    /// <summary>沿唯一一条 v0→v1 边把一串物理行搬到 v1。</summary>
    internal static SessionFormatArtifact Migrate(SessionJsonValue header, params SessionJsonValue[] rows)
    {
        var migration = SessionFormatV0ToV1Migration.Instance;
        var decoder = ReleasedV0Codecs.V0.CreateDecoder(header, SessionFormatRecovery.Strict);
        var target = migration.MigrateHeader(decoder.Header);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            decoder.Header,
            target,
            decoder.HeaderInheritedEventCount,
            SessionFormatSourceKind.Decoded));
        var collector = new SessionFormatEventCollector();
        var sink = new Sink(stage, collector);
        foreach (var row in rows)
        {
            decoder.DecodeRow(row, sink);
        }

        decoder.Finish(sink);
        var inherited = stage.Finish(collector);
        return new SessionFormatArtifact(target, inherited, collector.Values);
    }

    /// <summary>把解码输出直接喂给正文阶段。</summary>
    private sealed class Sink(ISessionFormatMigrationStage stage, ISessionFormatMigrationContext output)
        : ISessionFormatMigrationContext
    {
        public void EmitEvent(SessionFormatEvent @event) => stage.TransformEvent(@event, output);

        public void EmitRun(ISessionFormatEventRun run) => stage.TransformRun(run, output);
    }
}
