namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>夹具：把"造一条事件"和"把它渲染成文本"这两件事固定下来。</summary>
/// <remarks>
/// <para>
/// <b>断言用渲染出来的紧凑文本，不用对象结构。</b> 这一层要钉的恰好是**键序与键集**
/// ——用 <see cref="SessionJsonObject.DeepEquals"/> 断言会把不关心的键序一起放过，
/// 而那正是"同一段历史能否逐字节对账"的判据所在。
/// </para>
/// <para>
/// <b>序号与时间固定成 3 / 4。</b> 上游序号是 <c>log.length</c>、时间是 <c>Date.now()</c>，
/// 两条都无法在断言里复现；写死两个相邻的不同值，顺带能发现"把 time 写成了 seq"这种事。
/// </para>
/// </remarks>
internal static class Bridge
{
    /// <summary>把一条事件渲染成落盘文本。</summary>
    /// <param name="event">事件。</param>
    /// <returns>紧凑 JSON 文本。</returns>
    internal static string Text(SessionEvent @event) =>
        SessionJsonText.Render(SessionEventJson.Encode(@event));

    /// <summary>固定的序号。</summary>
    internal static readonly SessionSeq Seq = new(3);

    /// <summary>一条 <c>turn/start</c>。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="ignorable">是否可忽略。</param>
    /// <returns>事件。</returns>
    internal static TurnStartEvent TurnStart(long turn = 2, bool ignorable = false) =>
        new(turn) { Seq = Seq, Time = 4, Ignorable = ignorable };

    /// <summary>一条 <c>turn/end</c>。</summary>
    /// <param name="reason">结束原因。</param>
    /// <param name="turn">回合号。</param>
    /// <returns>事件。</returns>
    internal static TurnEndEvent TurnEnd(TurnEndReason reason, long turn = 2) =>
        new(turn, reason) { Seq = Seq, Time = 4 };

    /// <summary>一条 <c>step/start</c>。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <returns>事件。</returns>
    internal static StepStartEvent StepStart(long turn = 2, long step = 5) =>
        new(turn, step) { Seq = Seq, Time = 4 };

    /// <summary>一条 <c>step/end</c>。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <returns>事件。</returns>
    internal static StepEndEvent StepEnd(long turn = 2, long step = 5) =>
        new(turn, step) { Seq = Seq, Time = 4 };

    /// <summary>一条 <c>session/end-seed</c>。</summary>
    /// <param name="inherited">是否为 fork 子会话自有的标记。</param>
    /// <returns>事件。</returns>
    internal static SessionEndSeedEvent EndSeed(bool inherited = false) =>
        new(inherited) { Seq = Seq, Time = 4 };

    /// <summary>一条 <c>sandbox/mode</c>。</summary>
    /// <param name="mode">模式。</param>
    /// <param name="delegation">是否来自委派（<c>source: 'delegation'</c>）。</param>
    /// <returns>事件。</returns>
    internal static SandboxModeEvent SandboxModeChange(
        SandboxMode mode = SandboxMode.ReadOnly,
        bool delegation = false) =>
        new(mode, delegation) { Seq = Seq, Time = 4 };

    /// <summary>一条 <c>user/message</c>。</summary>
    /// <param name="content">内容块；省略为一个文本块。</param>
    /// <param name="sourceSeqs">引用的源事件序号。</param>
    /// <param name="op">表面操作；省略为追加。</param>
    /// <returns>事件。</returns>
    internal static UserMessageEvent UserMessage(
        IReadOnlyList<ContentBlock>? content = null,
        IReadOnlyList<SessionSeq>? sourceSeqs = null,
        SurfaceOp op = default) =>
        new(new UserMessage(
            new MessageId("mid"),
            content ?? [new TextBlock("hi")],
            new UserMessageSource()))
        {
            Seq = Seq,
            Time = 4,
            SurfaceOp = op,
            SourceEventSeqs = sourceSeqs,
        };

    /// <summary>一条 <c>developer/message</c>。</summary>
    /// <param name="headerSeq">工具新增所引用的请求头序号。</param>
    /// <returns>事件。</returns>
    internal static DeveloperMessageEvent DeveloperMessage(SessionSeq? headerSeq = null) =>
        new(
            2,
            5,
            new DeveloperMessage(
                new MessageId("dmid"),
                [new ToolRemovalBlock("bash")],
                new UserMessageSource()),
            headerSeq)
        {
            Seq = Seq,
            Time = 4,
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>一条 <c>system/message</c>。</summary>
    /// <param name="text">提示词；空串表示"不发系统提示词"（内容块列表为空）。</param>
    /// <returns>事件。</returns>
    /// <remarks>
    /// <b>不走 <c>Messages.CreateSystemMessage</c>。</b> 那个工厂会生成一个随机 UUID 身份，
    /// 而这里要断言的是整段文本——身份必须写死。
    /// </remarks>
    internal static SystemMessageEvent SystemMessage(string text = "you are dsh") =>
        new(
            2,
            5,
            new SystemMessage(
                new MessageId("smid"),
                text.Length == 0 ? [] : [new TextBlock(text)]))
        {
            Seq = Seq,
            Time = 4,
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>一条 <c>tool/call</c>。</summary>
    /// <param name="arguments">模型产出的原始参数串。</param>
    /// <returns>事件。</returns>
    internal static ToolCallEvent ToolCall(string arguments = "{\"a\":1}") =>
        new(2, 5, new ToolCallId("call-0"), "bash", arguments) { Seq = Seq, Time = 4 };

    /// <summary>一条 <c>tool/result</c>。</summary>
    /// <param name="isError">这次工具调用是否失败。</param>
    /// <param name="error">失败身份。</param>
    /// <param name="meta">工具私有载荷。</param>
    /// <returns>事件。</returns>
    internal static ToolResultEvent ToolResult(
        bool isError = false,
        ToolResultError? error = null,
        object? meta = null) =>
        new(
            2,
            5,
            new ToolResultMessage(
                new MessageId("tmid"),
                [new TextBlock("done")],
                new ToolCallId("call-0"),
                isError),
            error,
            meta)
        {
            Seq = Seq,
            Time = 4,
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>一条指定媒体参数的位图引用。</summary>
    /// <param name="name">展示名（可空）。</param>
    /// <param name="original">规范化前的输入尺寸（可空）。</param>
    /// <returns>引用。</returns>
    internal static ImageAttachmentRef Image(
        string? name = null,
        ImageDimensions? original = null) =>
        new(new AttachmentId("sha256:abc"), ImageMediaType.Png, 1234, 640, 480, name, original);

    /// <summary>一条 <c>assistant/message</c>。</summary>
    /// <param name="stream">精确流。</param>
    /// <param name="usage">token 记账。</param>
    /// <param name="interrupted">是否把交付了一半的前缀定型。</param>
    /// <returns>事件。</returns>
    internal static AssistantMessageEvent AssistantMessage(
        IReadOnlyList<AssistantStreamRecord>? stream = null,
        TokenUsage? usage = null,
        bool interrupted = false) =>
        new(
            1,
            2,
            new AssistantMessage(
                new MessageId("amid"),
                [new TextBlock("x")],
                new ModelMessageSource("deepseek", "chat")),
            stream ?? [],
            usage,
            interrupted)
        {
            Seq = Seq,
            Time = 4,
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>一条 <c>assistant/attempt</c>。</summary>
    /// <param name="stream">这次尝试的精确流。</param>
    /// <returns>事件。</returns>
    internal static AssistantAttemptEvent AssistantAttempt(
        IReadOnlyList<AssistantStreamRecord>? stream = null) =>
        new(1, 2, stream ?? []) { Seq = Seq, Time = 4 };

    /// <summary>一条压缩的文本增量段。</summary>
    /// <param name="texts">成员文本。</param>
    /// <param name="dt">相邻间隔。</param>
    /// <returns>记录。</returns>
    internal static TextChunksRecord TextChunks(
        IReadOnlyList<string>? texts = null,
        IReadOnlyList<long>? dt = null) =>
        new(100, 0, dt ?? [1, 2], texts ?? ["a", "b", "c"]);

    /// <summary>一条压缩的推理增量段。</summary>
    /// <param name="texts">成员文本。</param>
    /// <returns>记录。</returns>
    internal static ReasoningChunksRecord ReasoningChunks(IReadOnlyList<string>? texts = null) =>
        new(100, 1, [5], texts ?? ["t", "u"]);

    /// <summary>一条压缩的工具调用参数增量段。</summary>
    /// <param name="name">工具名；<see langword="null"/> 表示这条 delta 没带名字。</param>
    /// <returns>记录。</returns>
    internal static ToolCallChunksRecord ToolCallChunks(string? name = "bash") =>
        new(100, 2, [7], new ToolCallId("call-0"), name, ["{\"a\"", ":1}"]);

    /// <summary>一条原样保留的 chunk。</summary>
    /// <param name="chunk">chunk。</param>
    /// <returns>记录。</returns>
    internal static RawChunkRecord Raw(StreamChunk chunk) => new(100, chunk);

    /// <summary>一条 <c>request/header</c>。</summary>
    /// <param name="header">请求头；省略为一个只有 provider/model 的最小头。</param>
    /// <param name="reason">为什么追加这次快照。</param>
    /// <param name="startsSeries">是否开启了独立区分的消息序列。</param>
    /// <returns>事件。</returns>
    internal static RequestHeaderEvent RequestHeader(
        EpochHeader? header = null,
        RequestHeaderReason reason = RequestHeaderReason.Initial,
        bool startsSeries = false) =>
        new(header ?? Header(), reason, startsSeries) { Seq = Seq, Time = 4 };

    /// <summary>一条 <c>request/context</c>。</summary>
    /// <param name="context">路由元数据。</param>
    /// <returns>事件。</returns>
    internal static RequestContextEvent RequestContext(RequestContext? context = null) =>
        new(context ?? new RequestContext("deepseek", "chat")) { Seq = Seq, Time = 4 };

    /// <summary>一个请求头。</summary>
    /// <param name="config">调用配置；省略为 <c>deepseek/chat</c>。</param>
    /// <param name="defaults">适配器物化的默认值标记。</param>
    /// <param name="tools">工具 schema。</param>
    /// <returns>头。</returns>
    internal static EpochHeader Header(
        LlmCallConfig? config = null,
        LlmCallConfigAdapterDefaults? defaults = null,
        IReadOnlyList<ToolSchema>? tools = null) =>
        new()
        {
            Config = config ?? new LlmCallConfig { Provider = "deepseek", Model = "chat" },
            AdapterDefaults = defaults,
            Tools = tools,
        };

    /// <summary>一份填满所有可选控制项的调用配置。</summary>
    /// <returns>配置。</returns>
    internal static LlmCallConfig FullConfig() => new()
    {
        Provider = "deepseek",
        Model = "chat",
        ReasoningEffort = new ReasoningEffortId("high"),
        Temperature = 0.25,
        MaxTokens = 4096,
        Stop = ["END", "STOP"],
    };

    /// <summary>一个工具 schema。</summary>
    /// <param name="deferLoading">是否请求延迟装入上下文。</param>
    /// <returns>schema。</returns>
    internal static ToolSchema Tool(bool deferLoading = false) => new(
        "bash",
        "run a command",
        new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?> { ["cmd"] = new Dictionary<string, object?> { ["type"] = "string" } },
        },
        deferLoading);
}
