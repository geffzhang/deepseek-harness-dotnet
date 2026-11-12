namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;
using Dsh.Session.Projection;

/// <summary>`inbox` 判据用的夹具：一整套服务、消息工厂、以及"拿什么比"的约定。</summary>
/// <remarks>
/// <para>
/// <b>消息相等性在这里不能直接用 <c>Assert.Equal</c>。</b> <see cref="Message"/> 对
/// <see cref="Message.Content"/> 是<b>引用</b>比较（刻意的，见 <c>Messages.cs</c>），
/// 而投影里读回来的是**另一份解出来的**消息 —— 直接比对象永远假红。
/// 有意义的问题是"读回来的那条与写进去的那条是不是同一条消息"，所以判据落在
/// **渲染出来的落盘文本**上：它同时钉住了身份、内容、来源与键序。
/// </para>
/// <para>
/// <b>装配顺序是判据的一部分。</b> 上游那份 spec 里有两处专门把注册放在**写之后**：
/// 重建（<c>reconstructPersistedInbox</c>）就是那样，因为"写坏了的日志"只有在**读**的时候
/// 才该被发现。夹具把这件事固定成 <see cref="ReconstructAsync"/>，免得每个用例自己摆顺序。
/// </para>
/// </remarks>
internal static class Harness
{
    /// <summary>装好的三个服务。</summary>
    /// <param name="Ctx">上下文（通知经它分发）。</param>
    /// <param name="Store">会话存储。</param>
    /// <param name="Projections">投影注册表。</param>
    public sealed record Stack(
        Context Ctx,
        SessionStore Store,
        SessionProjectionRegistry Projections,
        IAgent Agent)
    {
        /// <summary>注册 <c>inbox</c> 单元；返回撤销动作。</summary>
        /// <returns>撤销注册。</returns>
        public Action RegisterInbox() => Projections.Register(InboxProjectionUnit.Instance);

        /// <summary>造一个门面（每次一个新的出口，共享同一份投影）。</summary>
        /// <remarks>
        /// 【§381】<see cref="Agent"/> 是这批通知的主体：门面本身不认识代理，
        /// 主体由 <c>AgentEventDispatch</c> 盖进载荷（<c>C250</c> 的纪律）。
        /// 判据用 <c>Assert.Same(stack.Agent, payload.Agent)</c> 钉住它。
        /// </remarks>
        /// <param name="session">会话。</param>
        /// <returns>门面。</returns>
        public ReactLoopInbox InboxFor(Session session) =>
            new(Projections, session, new AgentEventDispatch(Ctx, Agent));

        /// <summary>建一个空会话。</summary>
        /// <param name="rawId">会话 id 的原始字符串。</param>
        /// <returns>会话。</returns>
        public Session NewSession(string rawId) => Store.Create(id: new SessionId(rawId));
    }

    /// <summary>装载存储与注册表（不注册任何单元 —— 由用例决定何时注册）。</summary>
    /// <returns>装配好的服务。</returns>
    public static async Task<Stack> StartAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));

        return new Stack(ctx, store, projections, new TestAgent("inbox-fixture", ctx));
    }

    /// <summary>
    /// 造一份"先写日志、后注册"的会话，然后**读一次**并把那次读的异常交回来。
    /// </summary>
    /// <param name="rawId">会话 id 的原始字符串。</param>
    /// <param name="populate">往日志里写事件（可以直接手写坐标，绕过门面的归一化）。</param>
    /// <returns>读 <c>nextTurn</c> 时抛出的异常。</returns>
    /// <remarks>
    /// <b>注册必须在写之后。</b> 先注册的话活驱动会在 <c>Append</c> 的时候就折一遍，
    /// 于是"读的时候才发现日志坏了"这条语义根本走不到；而真实场景正是
    /// "进程重启后重新注册、第一次读就炸"。
    /// </remarks>
    public static async Task<InvalidOperationException> ReconstructAsync(
        string rawId,
        Action<Session> populate)
    {
        ArgumentNullException.ThrowIfNull(populate);

        var stack = await StartAsync();
        var session = stack.NewSession(rawId);
        populate(session);
        _ = stack.RegisterInbox();
        var inbox = stack.InboxFor(session);

        return Assert.Throws<InvalidOperationException>(() => { _ = inbox.NextTurn; });
    }

    /// <summary>造一条用户消息。</summary>
    /// <param name="text">唯一一个文本块的内容。</param>
    /// <returns>带全新身份的消息。</returns>
    public static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>一条消息的落盘文本（判据比它，不比对对象的引用）。</summary>
    /// <param name="message">消息。</param>
    /// <returns>紧凑 JSON。</returns>
    public static string Text(Message message) => SessionMessageNode.Encode(message).ToJsonString();

    /// <summary>一份 JSON 值的紧凑文本。</summary>
    /// <param name="node">值。</param>
    /// <returns>紧凑 JSON；<see langword="null"/> 返回 <see langword="null"/>。</returns>
    public static string? Text(System.Text.Json.Nodes.JsonNode? node) => node?.ToJsonString();

    /// <summary>一条事件的 <c>data</c> 落盘文本（钉键序与可选键的缺席）。</summary>
    /// <param name="sessionEvent">事件。</param>
    /// <returns>紧凑 JSON。</returns>
    public static string Data(SessionEvent sessionEvent) =>
        SessionJsonText.Render(SessionEventJson.Encode(sessionEvent).Data);

    /// <summary>一条 <c>agent/inbox/spliced</c> 的 <c>data</c> 文本。</summary>
    /// <param name="target">被改动的列表。</param>
    /// <param name="start">归一化后的起点。</param>
    /// <param name="removedCount">删掉几条；<see langword="null"/> 表示这个键不该出现。</param>
    /// <param name="inserted">插入的消息。</param>
    /// <param name="canceled">是否是一次取消。</param>
    /// <returns>紧凑 JSON。</returns>
    public static string SpliceData(
        InboxTarget target,
        long start,
        long? removedCount,
        IReadOnlyList<UserMessage> inserted,
        bool canceled)
    {
        var text = "{\"target\":\"" + target.Value + "\",\"start\":" + start.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        if (removedCount is { } count)
        {
            text += ",\"removedCount\":" + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        text += ",\"inserted\":[" + string.Join(',', inserted.Select(Text)) + "]";
        if (canceled)
        {
            text += ",\"outcome\":\"" + InboxSpliceOutcomes.Canceled + "\"";
        }

        return text + "}";
    }

    /// <summary>投影状态的落盘文本（<c>{"next-turn":[...],"next-step":[...]}</c>）。</summary>
    /// <param name="nextTurn">排队回合。</param>
    /// <param name="nextStep">步内输入。</param>
    /// <returns>紧凑 JSON。</returns>
    public static string State(
        IEnumerable<UserMessage> nextTurn,
        IEnumerable<UserMessage> nextStep) =>
        "{\"next-turn\":[" + string.Join(',', nextTurn.Select(Text))
        + "],\"next-step\":[" + string.Join(',', nextStep.Select(Text)) + "]}";

    /// <summary>逐条比较两条消息序列的落盘文本。</summary>
    /// <param name="expected">期望。</param>
    /// <param name="actual">实际。</param>
    public static void MessagesAre(
        IEnumerable<UserMessage> expected,
        IEnumerable<UserMessage> actual) =>
        Assert.Equal(expected.Select(Text).ToArray(), actual.Select(Text).ToArray());

    /// <summary>重复身份的报错文案（上游字面量，含那对引号）。</summary>
    /// <param name="message">被判为重复的那条。</param>
    /// <returns>完整的异常消息。</returns>
    public static string AlreadyPending(UserMessage message) =>
        $"message \"{message.Id.Value}\" is already pending";
}
