namespace Dsh.Session.TurnOutline.Tests;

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

    /// <summary>装载存储与注册表（可选同时挂 <c>session-turn-outline</c> 插件），再建一个空会话。</summary>
    /// <param name="withOutlinePlugin">是否在返回前挂上纲目插件。</param>
    /// <returns>夹具。</returns>
    public static async Task<Rig> StartAsync(bool withOutlinePlugin = false)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        if (withOutlinePlugin)
        {
            await ctx.Plugin(TurnOutlinePlugin.Plugin).AwaitAsync();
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

    /// <summary>读当前快照里的 <c>turnOutline</c> 视图。</summary>
    /// <param name="rig">夹具。</param>
    /// <returns>视图数组。</returns>
    public static JsonNode? OutlineOf(Rig rig) => rig.Projections.Snapshot(rig.Session).Values["turnOutline"];

    /// <summary>读当前快照里的 <c>turnOutline</c> 视图文本。</summary>
    /// <param name="rig">夹具。</param>
    /// <returns>紧凑 JSON。</returns>
    public static string? OutlineText(Rig rig) => Text(OutlineOf(rig));
}

/// <summary>上游 spec 的 <c>test-injector</c> 来源：<c>kind</c> 不是 <c>user</c>。</summary>
internal sealed record TestInjectorSource : MessageSource
{
    /// <inheritdoc />
    public override string Kind => "test-injector";
}

/// <summary>会话事件与消息构造夹具（上游 spec 的 <c>appendPrompt</c>／<c>appendAssistant</c>／<c>endTurn</c>）。</summary>
internal static class Events
{
    /// <summary>测试用会话头。</summary>
    public static SessionHeader TestHeader() => new()
    {
        Id = new SessionId("turn-outline"),
        CreatedAt = 0,
        IsSeeded = false,
    };

    /// <summary>追加一条人类提示，返回它的序号。</summary>
    /// <param name="session">会话。</param>
    /// <param name="text">提示文本。</param>
    /// <returns>事件序号。</returns>
    public static SessionSeq AppendPrompt(Session session, string text)
    {
        ArgumentNullException.ThrowIfNull(session);
        var message = new UserMessage(
            new MessageId($"m-prompt-{session.Seq.Value}"),
            [new TextBlock(text)],
            UserMessageSource.Instance);
        return session.Append(new UserMessageEvent(message) { SurfaceOp = SurfaceOp.Append }).Seq;
    }

    /// <summary>追加一条单一文本块的装配助手消息。</summary>
    /// <param name="session">会话。</param>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="text">助手文本。</param>
    /// <returns>事件序号。</returns>
    public static SessionSeq AppendAssistant(Session session, long turn, long step, string text)
    {
        ArgumentNullException.ThrowIfNull(session);
        var message = new AssistantMessage(
            new MessageId($"m-assistant-{session.Seq.Value}"),
            [new TextBlock(text)],
            new ModelMessageSource("deepseek-official", "deepseek-v4-flash"));
        return session.Append(new AssistantMessageEvent(turn, step, message, []) { SurfaceOp = SurfaceOp.Append }).Seq;
    }

    /// <summary>结束一个回合。</summary>
    /// <param name="session">会话。</param>
    /// <param name="turn">回合号。</param>
    /// <returns>事件序号。</returns>
    public static SessionSeq EndTurn(Session session, long turn)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Append(new TurnEndEvent(turn, new CompletedTurnEnd())).Seq;
    }

    /// <summary>合成一个受控序号的 <c>turn/start</c>（不经追加，序号可任意指定）。</summary>
    /// <param name="seq">事件序号。</param>
    /// <param name="turn">回合号。</param>
    /// <returns>事件。</returns>
    public static TurnStartEvent TurnStartAt(long seq, long turn) =>
        new(turn) { Seq = new SessionSeq(seq), Time = seq };

    /// <summary>合成一个受控序号的 <c>turn/end</c>。</summary>
    /// <param name="seq">事件序号。</param>
    /// <param name="turn">回合号。</param>
    /// <returns>事件。</returns>
    public static TurnEndEvent TurnEndAt(long seq, long turn) =>
        new(turn, new CompletedTurnEnd()) { Seq = new SessionSeq(seq), Time = seq };

    /// <summary>合成一个受控序号、带给定内容块的助手消息事件。</summary>
    /// <param name="seq">事件序号。</param>
    /// <param name="content">内容块。</param>
    /// <returns>事件。</returns>
    public static AssistantMessageEvent AssistantAt(long seq, params ContentBlock[] content) =>
        new(
            1,
            1,
            new AssistantMessage(
                new MessageId($"m-fabricated-{seq}"),
                content,
                new ModelMessageSource("mock", "mock")),
            [])
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>合成一个受控序号、带给定来源的 user 消息事件。</summary>
    /// <param name="seq">事件序号。</param>
    /// <param name="text">消息文本。</param>
    /// <param name="source">来源。</param>
    /// <returns>事件。</returns>
    public static UserMessageEvent PromptAt(long seq, string text, MessageSource? source = null) =>
        new(new UserMessage(
            new MessageId($"m-user-{seq}"),
            [new TextBlock(text)],
            source ?? UserMessageSource.Instance))
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = SurfaceOp.Append,
        };
}
