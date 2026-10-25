namespace Dsh.Session.Format.Tests;

using Dsh.Cosmokit;

/// <summary>测试用的会话头 / 事件 / 迁移边 / 编解码器。</summary>
/// <remarks>
/// 这些替身照上游 <c>chain.spec.ts</c> 与 <c>catalog.spec.ts</c> 里的本地工厂写：
/// 它们的价值不在"模拟得真"，而在**只实现被测代码会调用的那些方法**，
/// 于是任何一次"多调了一次"都会立刻显形（例如 current 输入不该建阶段）。
/// </remarks>
internal static class FormatFixtures
{
    internal static SessionJsonObject Object(params (string Key, SessionJsonValue Value)[] entries) =>
        SessionJson.Object(entries);

    internal static SessionFormatHeader Header(long version = 1, string id = "session-1") =>
        new(
        [
            new KeyValuePair<string, SessionJsonValue>("version", SessionJsonNumber.Of(version)),
            new KeyValuePair<string, SessionJsonValue>("id", new SessionJsonString(id)),
            new KeyValuePair<string, SessionJsonValue>("createdAt", SessionJsonNumber.Of(1L)),
            new KeyValuePair<string, SessionJsonValue>("isSeeded", SessionJsonBoolean.False),
            new KeyValuePair<string, SessionJsonValue>("delegationDepth", SessionJsonNumber.Of(0L)),
        ]);

    internal static SessionFormatEvent Event(string type = "turn/start", long seq = 0, long time = 2) =>
        new(
        [
            new KeyValuePair<string, SessionJsonValue>("type", new SessionJsonString(type)),
            new KeyValuePair<string, SessionJsonValue>("seq", SessionJsonNumber.Of(seq)),
            new KeyValuePair<string, SessionJsonValue>("time", SessionJsonNumber.Of(time)),
            new KeyValuePair<string, SessionJsonValue>("data", Object(("turn", 1))),
        ]);

    internal static SessionFormatChainOptions ChainOptions(
        ISessionFormatMigration migration,
        long currentVersion = 1,
        Func<SessionFormatHeader, SessionFormatHeader>? restoreCurrentHeader = null) =>
        new(currentVersion, [migration], restoreCurrentHeader ?? (header => header));

    internal static ISessionFormatChain Chain(
        ISessionFormatMigration? migration = null,
        long currentVersion = 1) =>
        SessionFormatChain.Create(ChainOptions(migration ?? Migration(), currentVersion));

    internal static StubMigration Migration(
        string name = "@test/v0-to-v1",
        long fromVersion = 0,
        long toVersion = 1) =>
        new() { Name = name, FromVersion = fromVersion, ToVersion = toVersion };
}

/// <summary>一条可编程的相邻边。</summary>
internal sealed record StubMigration : ISessionFormatMigration
{
    internal StubMigration()
    {
    }

    public string Name { get; init; } = "@test/v0-to-v1";

    public long FromVersion { get; init; }

    public long ToVersion { get; init; } = 1;

    internal Func<SessionFormatHeader, SessionFormatHeader>? HeaderMigrator { get; init; }

    internal Func<SessionFormatMigrationStageInput, ISessionFormatMigrationStage>? StageFactory { get; init; }

    internal Action<SessionFormatHeader>? TargetValidator { get; init; }

    internal int StageFactoryCalls { get; private set; }

    internal int TargetValidatorCalls { get; private set; }

    public SessionFormatHeader MigrateHeader(SessionFormatHeader header) =>
        HeaderMigrator is null ? header.WithVersion(ToVersion) : HeaderMigrator(header);

    public ISessionFormatMigrationStage CreateStage(SessionFormatMigrationStageInput input)
    {
        StageFactoryCalls++;
        return StageFactory is null
            ? new StubStage { HeaderInheritedEventCount = input.SourceInheritedEventCount }
            : StageFactory(input);
    }

    public void ValidateTargetHeader(SessionFormatHeader header)
    {
        TargetValidatorCalls++;
        TargetValidator?.Invoke(header);
    }
}

/// <summary>一条可编程的正文阶段。</summary>
/// <remarks>
/// 默认行为是恒等转发，且"声明了切点就守住它"——上游的 <c>identityStage</c> 就是这样，
/// 它让"哪一条边把切点搞错了"在测试里只表现为<b>一条</b>断言失败。
/// </remarks>
internal sealed class StubStage : ISessionFormatMigrationStage
{
    public Optional<long> HeaderInheritedEventCount { get; init; }

    /// <summary>声明过切点时 <see cref="Finish"/> 的返回值；未声明时用它。</summary>
    public long FinishCut { get; init; }

    internal Action<SessionFormatEvent, ISessionFormatMigrationContext>? OnEvent { get; init; }

    internal Action<ISessionFormatEventRun, ISessionFormatMigrationContext>? OnRun { get; init; }

    internal Func<ISessionFormatMigrationContext, long>? OnFinish { get; init; }

    internal int EventCalls { get; private set; }

    internal int RunCalls { get; private set; }

    public void TransformEvent(SessionFormatEvent @event, ISessionFormatMigrationContext context)
    {
        EventCalls++;
        if (OnEvent is null)
        {
            context.EmitEvent(@event);
            return;
        }

        OnEvent(@event, context);
    }

    public void TransformRun(ISessionFormatEventRun run, ISessionFormatMigrationContext context)
    {
        RunCalls++;
        if (OnRun is null)
        {
            context.EmitRun(run);
            return;
        }

        OnRun(run, context);
    }

    public long Finish(ISessionFormatMigrationContext context) =>
        OnFinish is null
            ? (HeaderInheritedEventCount.HasValue ? HeaderInheritedEventCount.Value : FinishCut)
            : OnFinish(context);
}

/// <summary>一段紧凑事件串。</summary>
/// <param name="runType">串类型。</param>
/// <param name="events">展开出来的事件。</param>
internal sealed class StubRun(string runType, params SessionFormatEvent[] events) : ISessionFormatEventRun
{
    public string RunType { get; } = runType;

    public long FirstSeq => events.Length == 0 ? 0 : events[0].Seq;

    public long EventCount => events.Length;

    public IEnumerable<SessionFormatEvent> Expand() => events;
}

/// <summary>一个可编程的编解码器，同时充当当前格式的写出方。</summary>
internal sealed class StubCodec : ISessionFormatCodec, ISessionFormatCurrentEncoder
{
    internal StubCodec(long version, long inheritedEventCount = 0)
    {
        Version = version;
        InheritedEventCount = inheritedEventCount;
    }

    public long Version { get; }

    internal long InheritedEventCount { get; init; }

    /// <summary>解码行时走哪条出口：事件或紧凑串。</summary>
    internal ISessionFormatEventRun? Run { get; init; }

    /// <summary>解码器声明的切点是否可省略（默认格式可能在文件末尾才算）。</summary>
    internal bool DeclaresCut { get; init; } = true;

    /// <summary>解码器 <c>Finish</c> 实际返回的切点；空则返回声明的那个。</summary>
    internal long? FinishOverride { get; init; }

    internal Func<SessionJsonValue, SessionFormatHeader>? HeaderDecoder { get; init; }

    internal Func<SessionJsonValue, SessionFormatRecovery, ISessionFormatArtifactDecoder>? DecoderFactory { get; init; }

    internal Func<SessionFormatHeader, long, SessionJsonObject>? HeaderEncoder { get; init; }

    public SessionFormatHeader DecodeHeader(SessionJsonValue headerValue) =>
        HeaderDecoder is null ? (SessionFormatHeader)headerValue : HeaderDecoder(headerValue);

    public ISessionFormatArtifactDecoder CreateDecoder(SessionJsonValue headerValue, SessionFormatRecovery recovery) =>
        DecoderFactory is null
            ? new StubDecoder(
                (SessionFormatHeader)headerValue,
                DeclaresCut ? Optional<long>.Of(InheritedEventCount) : Optional<long>.Unset,
                Run,
                FinishOverride ?? InheritedEventCount)
            : DecoderFactory(headerValue, recovery);

    public SessionJsonObject EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
        HeaderEncoder is null ? header : HeaderEncoder(header, inheritedEventCount);

    public SessionJsonObject EncodeEvent(SessionFormatEvent @event) => @event;
}

/// <summary>一个可编程的物理行解码器。</summary>
internal sealed class StubDecoder(
    SessionFormatHeader header,
    Optional<long> declaredCut,
    ISessionFormatEventRun? run,
    long finishCut) : ISessionFormatArtifactDecoder
{
    public SessionFormatHeader Header { get; } = header;

    public Optional<long> HeaderInheritedEventCount { get; } = declaredCut;

    public void DecodeRow(SessionJsonValue rowValue, ISessionFormatMigrationContext context)
    {
        if (run is not null)
        {
            context.EmitRun(run);
            return;
        }

        context.EmitEvent((SessionFormatEvent)rowValue);
    }

    public long Finish(ISessionFormatMigrationContext context) => finishCut;
}
