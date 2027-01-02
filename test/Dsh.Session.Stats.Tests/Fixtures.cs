namespace Dsh.Session.Stats.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>测试用的会话、存储与投影注册表。</summary>
internal static class Harness
{
    /// <summary>整套夹具：上下文、存储、注册表与一个空会话。</summary>
    public sealed record Rig(Context Ctx, SessionStore Store, SessionProjectionRegistry Projections, Session Session);

    /// <summary>装载存储与注册表（可选同时挂 <c>session-stats</c> 插件），再建一个空会话。</summary>
    /// <param name="withStatsPlugin">是否在返回前挂上统计插件。</param>
    /// <returns>夹具。</returns>
    public static async Task<Rig> StartAsync(bool withStatsPlugin = false)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        if (withStatsPlugin)
        {
            await ctx.Plugin(SessionStatsPlugin.Plugin).AwaitAsync();
        }

        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));

        return new Rig(ctx, store, projections, store.Create());
    }

    /// <summary>读一份 JSON 值的紧凑文本（<see cref="JsonNode"/> 的相等是引用相等，判据要比文本）。</summary>
    /// <param name="node">值。</param>
    /// <returns>紧凑 JSON；<see langword="null"/> 返回 <c>null</c>。</returns>
    public static string? Text(JsonNode? node) => node?.ToJsonString();
}

/// <summary>
/// 受控时间戳的合成事件与期望值写法（上游 spec 的 <c>at</c>／<c>attemptAt</c>／<c>messageAt</c>／
/// <c>totals</c> 的逐条对应物）。
/// </summary>
/// <remarks>
/// <b>走 <see cref="ProjectionUnit.Apply"/> 直接折，不经 <c>Session.Append</c>。</b>
/// 上游 spec 的墙钟用例同样直接折导出的 definition：<c>append</c> 会把 <c>time</c> 覆写成
/// 墙上时钟，受控时间戳进不了日志——本仓的 <c>Session.Append</c> 也做同一件事。
/// </remarks>
internal static class Events
{
    /// <summary>测试用会话头。</summary>
    public static SessionHeader TestHeader() => new()
    {
        Id = new SessionId("session-stats"),
        CreatedAt = 0,
        IsSeeded = false,
    };

    /// <summary>上游 <c>totals(overrides)</c>：八格全零加覆盖项，拼成紧凑 JSON 文本。</summary>
    public static string Totals(
        long turns = 0,
        long steps = 0,
        long llmMs = 0,
        long toolMs = 0,
        long ttftMs = 0,
        long ttftSteps = 0,
        long decodeMs = 0,
        long decodeTokens = 0) =>
        $"{{\"turns\":{turns},\"steps\":{steps},\"llmMs\":{llmMs},\"toolMs\":{toolMs}," +
        $"\"ttftMs\":{ttftMs},\"ttftSteps\":{ttftSteps},\"decodeMs\":{decodeMs},\"decodeTokens\":{decodeTokens}}}";

    /// <summary>空日志的初始状态 JSON 文本（上游 <c>init()</c> 的键序）。</summary>
    public const string InitStateText =
        "{\"turns\":0,\"steps\":0,\"llmMs\":0,\"toolMs\":0,\"ttftMs\":0,\"ttftSteps\":0," +
        "\"decodeMs\":0,\"decodeTokens\":0,\"lastTurn\":null,\"openStep\":null,\"pendingCalls\":{}}";

    /// <summary>一步的开始。</summary>
    public static StepStartEvent StepStart(long time, long turn = 1, long step = 1) =>
        new(turn, step) { Seq = new SessionSeq(time), Time = time };

    /// <summary>一步的结束。</summary>
    public static StepEndEvent StepEnd(long time, long turn = 1, long step = 1) =>
        new(turn, step) { Seq = new SessionSeq(time), Time = time };

    /// <summary>回合结束。</summary>
    public static TurnEndEvent TurnEnd(long time, long turn, TurnEndReason reason) =>
        new(turn, reason) { Seq = new SessionSeq(time), Time = time };

    /// <summary>一次没有提交表面消息的模型尝试。</summary>
    public static AssistantAttemptEvent AttemptAt(
        long time,
        long turn,
        long step,
        params (long Time, StreamChunk Chunk)[] chunks) =>
        new(turn, step, StreamOf(chunks)) { Seq = new SessionSeq(time), Time = time };

    /// <summary>一条装配好的助手消息（无用量记录）。</summary>
    public static AssistantMessageEvent MessageAt(long time, params (long Time, StreamChunk Chunk)[] chunks) =>
        MessageWithUsage(time, null, chunks);

    /// <summary>一条装配好的助手消息（带用量记录）。</summary>
    public static AssistantMessageEvent MessageAt(long time, TokenUsage usage, params (long Time, StreamChunk Chunk)[] chunks) =>
        MessageWithUsage(time, usage, chunks);

    /// <summary>一次工具调用。</summary>
    public static ToolCallEvent ToolCall(long time, string callId, string name = "read", string arguments = "{}") =>
        new(1, 1, new ToolCallId(callId), name, arguments) { Seq = new SessionSeq(time), Time = time };

    /// <summary>一次工具结果（只带 callId，内容不重要）。</summary>
    public static ToolResultEvent ToolResultAt(long time, string callId) =>
        new(
            1,
            1,
            new ToolResultMessage(
                new MessageId($"m-{callId}"),
                [new TextBlock("found")],
                new ToolCallId(callId),
                isError: false))
        {
            Seq = new SessionSeq(time),
            Time = time,
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>上游 <c>createMessage</c> 的助手答案消息（内容一段文本 <c>answer</c>）。</summary>
    public static AssistantMessage AnswerMessage { get; } = new(
        new MessageId("m-answer"),
        [new TextBlock("answer")],
        new ModelMessageSource("mock", "mock"));

    /// <summary>max-tokens 的用量宿主消息：空内容、不进表面。</summary>
    public static AssistantMessage EmptyMessage { get; } = new(
        new MessageId("m-empty"),
        [],
        new ModelMessageSource("mock", "mock"));

    private static AssistantMessageEvent MessageWithUsage(
        long time,
        TokenUsage? usage,
        (long Time, StreamChunk Chunk)[] chunks) =>
        new(1, 1, AnswerMessage, StreamOf(chunks), usage)
        {
            Seq = new SessionSeq(time),
            Time = time,
            SurfaceOp = SurfaceOp.Append,
        };

    private static IReadOnlyList<AssistantStreamRecord> StreamOf((long Time, StreamChunk Chunk)[] chunks)
    {
        var stream = new List<AssistantStreamRecord>(chunks.Length);
        foreach (var (time, chunk) in chunks)
        {
            stream.Add(new RawChunkRecord(time, chunk));
        }

        return stream;
    }
}
