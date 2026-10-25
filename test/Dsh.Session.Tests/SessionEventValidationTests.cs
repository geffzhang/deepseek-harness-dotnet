namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>事件级校验：开发者块、请求头、工具失败元数据、表面元数据、以及头引用的回查。</summary>
/// <remarks>
/// <para>
/// 上游这几段判定散在 <c>surface.ts</c>（<c>validateSessionEventData</c> /
/// <c>validateSurfaceMetadata</c> / <c>assertDeveloperHeader</c>）与
/// <c>index.ts</c>（<c>assertMessageEventShape</c>）里，各自由 <c>surface.spec.ts</c> 的
/// 若干用例覆盖。本文件把**折叠器负责的那部分**逐条对上；<c>index.ts</c> 那一半随 B3.1d。
/// </para>
/// <para>
/// <b>断言用的是错误文案的子串，不是"抛了就好"。</b> 这些字符串跨语言照抄，
/// 一条被改写的文案意味着"同一个坏日志在两边给出不同线索"——那正是排查时最费时间的差异。
/// </para>
/// </remarks>
public sealed class SessionEventValidationTests
{
    private const string Subject = "session event at seq 0";

    private static SessionSeq S(int value) => new(value);

    private static LlmCallConfig Config() => new() { Provider = "test", Model = "test" };

    private static ToolSchema Tool(string name, string? description = "Search") =>
        new(name!, description!, new Dictionary<string, object?>(StringComparer.Ordinal));

    private static RequestHeaderEvent Header(int seq, params ToolSchema[] tools) =>
        new(
            new EpochHeader { Config = Config(), Tools = tools.Length == 0 ? null : tools },
            RequestHeaderReason.Initial)
        {
            Seq = new SessionSeq(seq),
            Time = seq,
        };

    private static RequestHeaderEvent HeaderWithTools(int seq, params ToolSchema[] tools) =>
        new(new EpochHeader { Config = Config(), Tools = tools }, RequestHeaderReason.Initial)
        {
            Seq = new SessionSeq(seq),
            Time = seq,
        };

    private static UserMessageEvent User(int seq, params ContentBlock[] blocks) =>
        new(Messages.CreateUserMessage(blocks))
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = SurfaceOp.Append,
        };

    private static DeveloperMessageEvent Developer(
        int seq,
        SessionSeq? headerSeq,
        params ContentBlock[] blocks) =>
        new(1, 1, Messages.CreateDeveloperMessage(blocks), headerSeq)
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = SurfaceOp.Append,
        };

    private static ToolResultEvent Result(int seq, bool isError, ToolResultError? error = null) =>
        new(
            1,
            1,
            new ToolResultMessage(new MessageId("m" + seq), [new TextBlock("r")], new ToolCallId("c"), isError),
            error)
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = SurfaceOp.Append,
        };

    [Fact]
    public void RejectsToolChangeBlocksOutsideDeveloperMessages()
    {
        var fromUser = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(
                User(0, new ToolAdditionBlock("search")),
                Subject));
        Assert.Equal($"{Subject} tool-change blocks require developer role", fromUser.Message);

        var fromResult = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(
                new ToolResultEvent(
                    1,
                    1,
                    new ToolResultMessage(
                        new MessageId("m"),
                        [new ToolRemovalBlock("search")],
                        new ToolCallId("c"),
                        false))
                {
                    Seq = new SessionSeq(0),
                    Time = 0,
                    SurfaceOp = SurfaceOp.Append,
                },
                Subject));
        Assert.Equal($"{Subject} tool-change blocks require developer role", fromResult.Message);
    }

    [Fact]
    public void RequiresHeaderSeqExactlyWhenToolAdditionsArePresent()
    {
        // 有新增、没头序号：工具的定义没有出处。
        Assert.Equal(
            $"{Subject} requires headerSeq exactly when tool additions are present",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateEventData(
                    Developer(0, null, new ToolAdditionBlock("search")),
                    Subject)).Message);

        // 没有新增、却给了头序号：这份引用没有消费者，写成"有"只会让人以为有出处。
        Assert.Equal(
            $"{Subject} requires headerSeq exactly when tool additions are present",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateEventData(
                    Developer(0, S(3), new ToolRemovalBlock("search")),
                    Subject)).Message);

        // 移除不需要定义来源，所以不带头序号是合法的。
        SessionEventValidation.ValidateEventData(Developer(0, null, new ToolRemovalBlock("search")), Subject);

        // 没有工具变更的消息当然也不需要头序号。
        SessionEventValidation.ValidateEventData(Developer(0, null, new TextBlock("x")), Subject);
    }

    [Fact]
    public void RequiresANonEmptyToolNameOnEveryToolChangeBlock()
    {
        Assert.Equal(
            $"{Subject} tool-addition requires a nonempty toolName",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateEventData(
                    Developer(0, S(0), new ToolAdditionBlock(string.Empty)),
                    Subject)).Message);

        Assert.Equal(
            $"{Subject} tool-removal requires a nonempty toolName",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateEventData(
                    Developer(0, null, new ToolRemovalBlock(string.Empty)),
                    Subject)).Message);
    }

    [Fact]
    public void RequiresIsErrorForToolFailureMetadata()
    {
        Assert.Equal(
            $"{Subject} error requires message.isError === true",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateEventData(
                    Result(0, false, new ToolResultError("ToolOutcomeUnknownError", "TOOL_OUTCOME_UNKNOWN")),
                    Subject)).Message);

        // 失败元数据配上 isError 才自洽。
        SessionEventValidation.ValidateEventData(
            Result(0, true, new ToolResultError("ToolOutcomeUnknownError", "TOOL_OUTCOME_UNKNOWN")),
            Subject);

        // 没有失败元数据时 isError 可以是任意值（工具自己报告的失败不强制带元数据）。
        SessionEventValidation.ValidateEventData(Result(0, true), Subject);
    }

    [Fact]
    public void RejectsEmptyToolListsAndEmptyAdapterDefaultsInRequestHeaders()
    {
        Assert.Equal(
            $"{Subject} must omit empty tools",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateEventData(HeaderWithTools(0), Subject)).Message);

        Assert.Equal(
            $"{Subject} must omit empty adapterDefaults",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateEventData(
                    new RequestHeaderEvent(
                        new EpochHeader
                        {
                            Config = Config(),
                            AdapterDefaults = new LlmCallConfigAdapterDefaults(),
                        },
                        RequestHeaderReason.Initial)
                    {
                        Seq = new SessionSeq(0),
                        Time = 0,
                    },
                    Subject)).Message);

        // 至少一项来自适配器默认时才值得写下来。
        SessionEventValidation.ValidateEventData(
            new RequestHeaderEvent(
                new EpochHeader
                {
                    Config = Config(),
                    AdapterDefaults = new LlmCallConfigAdapterDefaults { MaxTokens = true },
                },
                RequestHeaderReason.Initial)
            {
                Seq = new SessionSeq(0),
                Time = 0,
            },
            Subject);

        // 没有工具与没有 adapterDefaults 都是合法头。
        SessionEventValidation.ValidateEventData(Header(0), Subject);
    }

    [Fact]
    public void ResolvesToolAdditionsAgainstTheCitedRequestHeader()
    {
        var tool = Tool("search");
        var events = new SessionEvent[]
        {
            Header(0, tool),
            Developer(1, S(0), new ToolAdditionBlock("search")),
        };

        // 头里恰好一份完整定义 → 通过。
        SessionEventValidation.AssertDeveloperHeader(events[1], events, SessionLogOffset.Zero);

        // 头里没有这个工具 → 拒（并点名是哪个头）。
        Assert.Equal(
            "developer/message tool-addition \"fetch\" must name exactly one tool in headerSeq 0",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.AssertDeveloperHeader(
                    Developer(1, S(0), new ToolAdditionBlock("fetch")),
                    [Header(0, tool)],
                    SessionLogOffset.Zero)).Message);

        // 同名两份 → 也拒：随便挑一个会让重放依赖一个不确定的选择。
        Assert.Equal(
            "developer/message tool-addition \"search\" must name exactly one tool in headerSeq 0",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.AssertDeveloperHeader(
                    Developer(1, S(0), new ToolAdditionBlock("search")),
                    [Header(0, tool, Tool("search", "Other"))],
                    SessionLogOffset.Zero)).Message);

        // 定义不完整（描述缺席）→ 拒。
        Assert.Equal(
            "developer/message tool-addition \"search\" requires a complete tool definition in headerSeq 0",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.AssertDeveloperHeader(
                    Developer(1, S(0), new ToolAdditionBlock("search")),
                    [Header(0, Tool("search", null))],
                    SessionLogOffset.Zero)).Message);
    }

    [Fact]
    public void RejectsHeaderSeqThatDoesNotPointBackToAnEarlierRequestHeader()
    {
        // 指向未来（或自己）：这段历史还没被写过。
        Assert.Equal(
            "developer/message headerSeq must reference an earlier request/header",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.AssertDeveloperHeader(
                    Developer(1, S(1), new ToolAdditionBlock("search")),
                    [Header(0, Tool("search")), Developer(1, S(1), new ToolAdditionBlock("search"))],
                    SessionLogOffset.Zero)).Message);

        // 指向一条不是请求头的事件。
        Assert.Equal(
            "developer/message headerSeq must reference an earlier request/header",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.AssertDeveloperHeader(
                    Developer(1, S(0), new ToolAdditionBlock("search")),
                    [User(0, new TextBlock("x"))],
                    SessionLogOffset.Zero)).Message);
    }

    [Fact]
    public void SurfaceMetadataReturnsTheDeclaredOperation()
    {
        var appended = SessionEventValidation.ValidateSurfaceMetadata(User(0, new TextBlock("x")));
        Assert.True(appended.HasValue);
        Assert.False(appended.Value.IsReplace);

        var replacement = new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("x")]))
        {
            Seq = new SessionSeq(2),
            Time = 2,
            SurfaceOp = SurfaceOp.Replace(new SessionSeq(0), new SessionSeq(1)),
            SourceEventSeqs = [new SessionSeq(0), new SessionSeq(1)],
        };
        var op = SessionEventValidation.ValidateSurfaceMetadata(replacement);
        Assert.True(op.HasValue);
        Assert.True(op.Value.IsReplace);
        Assert.Equal(new SessionSeq(0), op.Value.StartSeq);
        Assert.Equal(new SessionSeq(1), op.Value.EndSeq);

        // log-only 事件没有表面操作。
        Assert.Null(SessionEventValidation.ValidateSurfaceMetadata(
            new TurnStartEvent(1) { Seq = new SessionSeq(3), Time = 3 }));
    }

    [Fact]
    public void SurfaceMetadataRejectsAReplacementRangeThatIsNotStrictlyEarlier()
    {
        var replacement = new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("x")]))
        {
            Seq = new SessionSeq(2),
            Time = 2,
            SurfaceOp = SurfaceOp.Replace(new SessionSeq(0), new SessionSeq(2)),
        };

        Assert.Equal(
            "surface replace at seq 2: startSeq and endSeq must reference earlier events",
            Assert.Throws<InvalidOperationException>(
                () => SessionEventValidation.ValidateSurfaceMetadata(replacement)).Message);
    }

    [Fact]
    public void SurfaceMetadataLeavesUnknownIgnorableRecordsAlone()
    {
        // 更新的 harness 写下的插件记录：本构建不认识，但标了可跳过，于是连元数据都不读。
        var future = new UnknownSessionEvent("future/thing", null)
        {
            Seq = new SessionSeq(0),
            Time = 0,
            Ignorable = true,
        };
        Assert.Null(SessionEventValidation.ValidateSurfaceMetadata(future));

        // 同一个类型没标可跳过 → 仍然是"没有表面标记"，不是错误（错误留到读取方决定是否拒绝）。
        var unmarked = new UnknownSessionEvent("future/thing", null)
        {
            Seq = new SessionSeq(0),
            Time = 0,
        };
        Assert.Null(SessionEventValidation.ValidateSurfaceMetadata(unmarked));
    }
}
