namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>解码方向（<c>JSON → SessionEvent</c>）的判据。</summary>
/// <remarks>
/// <para>
/// <b>三组断言，分别钉三件事。</b> ①往返：写出去能原样读回来（用渲染文本比，
/// 理由见 <see cref="Rows"/>）；②"装不下"的形态当场拒——这些是构造之后就看不出第二份事实的地方；
/// ③字面量对齐：读一侧必须写死 <c>kind</c>/<c>type</c> 字符串，而写一侧取的是实例属性，
/// 两处的对齐没有任何编译期保证，只能靠用例钉住。
/// </para>
/// <para>
/// <b>第三组看着琐碎，但它挡的是这一层最隐蔽的一类错误。</b> 一个拼错的
/// <c>"reasoning-delta"</c> 会让**所有**真实日志在自己的构建里读不回来，
/// 而手搓的夹具用同一份错拼写造数据，测试照样全绿。
/// </para>
/// </remarks>
public sealed class SessionEventReaderTests
{
    /// <summary>16 种已移植事件各一条，覆盖各自的可选字段。</summary>
    /// <returns>事件列表。</returns>
    private static IReadOnlyList<SessionEvent> EveryBridgedEvent() =>
    [
        Bridge.TurnStart(turn: 7),
        Bridge.TurnEnd(new CompletedTurnEnd()),
        Bridge.TurnEnd(new AbortedTurnEnd(new HookAgentCancel("stop that"))),
        Bridge.TurnEnd(new ErrorTurnEnd(new LlmFailure("boom", "UNKNOWN", 500, 250.5, new ProviderRequestId("req-1"), 2))),
        Bridge.StepStart(),
        Bridge.StepEnd(),
        Bridge.EndSeed(inherited: true),
        Bridge.EndSeed(),
        Bridge.SandboxModeChange(),
        Bridge.SandboxModeChange(SandboxMode.DangerFullAccess, delegation: true),
        Bridge.UserMessage(content: [new TextBlock("hi"), new ReasoningBlock("hmm"), new ImageBlock(Bridge.Image("a.png", new ImageDimensions(1280, 960)), Offloaded: true)]),
        Bridge.DeveloperMessage(headerSeq: new SessionSeq(1)),
        Bridge.SystemMessage(),
        Bridge.SystemMessage(string.Empty),
        Bridge.ToolCall(),
        Bridge.ToolResult(isError: true, error: new ToolResultError("Boom", "TOOL_BOOM", "it broke"), meta: Meta()),
        Bridge.AssistantMessage([Bridge.TextChunks(), Bridge.ReasoningChunks(), Bridge.ToolCallChunks(), Bridge.ToolCallChunks(name: null), Bridge.Raw(Finish())], new TokenUsage(1, 2, 3, 4, 5, 6), interrupted: true),
        Bridge.AssistantAttempt([Bridge.TextChunks(["only"], [])]),
        Bridge.RequestHeader(reason: RequestHeaderReason.Series, startsSeries: true),
        Bridge.RequestHeader(Bridge.Header(Bridge.FullConfig(), new LlmCallConfigAdapterDefaults { ReasoningEffort = true }, [Bridge.Tool(deferLoading: true)])),
        Bridge.RequestContext(new RequestContext("deepseek", "chat", 65_536, SystemPromptUpdate.InHistory)),
    ];

    /// <summary>每一份固定载荷都能原样读回来。</summary>
    [Fact]
    public void EveryFixtureEventSurvivesARoundTrip()
    {
        foreach (var @event in EveryBridgedEvent())
        {
            var written = Bridge.Text(@event);
            var actual = Bridge.Text(Rows.RoundTrip(@event));

            Assert.True(
                string.Equals(written, actual, StringComparison.Ordinal),
                $"{@event.Type} did not round-trip\n  written: {written}\n  read back and re-encoded: {actual}");
        }
    }

    /// <summary><c>sandbox/mode</c>：认不出的模式与认不出的来源各拒一次。</summary>
    /// <remarks>
    /// <b>两处都必须抛，不能落回默认值。</b> 落回 <c>read-only</c> 会把"日志里有第四种模式"
    /// 这件事故静默改写成"它是只读"——重放出来的会话看起来完全正常，而它跑出来的东西不一样。
    /// 两条判据各钉一个分支：只有模式那一支会被"用一个已知模式"绕过，只有来源那一支会被
    /// "省略 source"绕过。
    /// </remarks>
    [Fact]
    public void UnknownSandboxModeAndSourceAreRefused()
    {
        var modeRow = Rows.Raw(
            ("type", "sandbox/mode"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(("mode", new SessionJsonString("invented")))));

        var modeError = Assert.Throws<SessionFormatException>(() => Rows.Decode(modeRow));
        Assert.Equal(
            "session event at seq 3 sandbox mode \"invented\" is not a known mode",
            modeError.Message);

        var sourceRow = Rows.Raw(
            ("type", "sandbox/mode"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(
                ("mode", new SessionJsonString("read-only")),
                ("source", new SessionJsonString("operator")))));

        var sourceError = Assert.Throws<SessionFormatException>(() => Rows.Decode(sourceRow));
        Assert.Equal(
            "session event at seq 3 sandbox mode source \"operator\" is not a known source",
            sourceError.Message);
    }

    /// <summary>信封上的三项原样搬到事件上。</summary>
    [Fact]
    public void EnvelopeFieldsReachTheEvent()
    {
        var decoded = Assert.IsType<TurnStartEvent>(Rows.RoundTrip(Bridge.TurnStart(turn: 7, ignorable: true)));

        Assert.Equal(7, decoded.Turn);
        Assert.Equal(3, decoded.Seq.Value);
        Assert.Equal(4, decoded.Time);
        Assert.True(decoded.Ignorable);
    }

    /// <summary>可跳过标记只在为真时被认出；缺席即假。</summary>
    /// <param name="written">记录里有没有那个键。</param>
    /// <param name="expected">期望值。</param>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void IgnorableIsOnlyTrueWhenPresentAndTrue(bool written, bool expected)
    {
        var row = Rows.Of(Bridge.TurnStart());
        if (written)
        {
            row = row.With("ignorable", SessionJsonBoolean.True);
        }

        Assert.Equal(expected, Rows.Decode(row).Ignorable);
    }

    /// <summary>追加与替换两种表面操作都读得回来。</summary>
    [Fact]
    public void SurfaceOpsRoundTrip()
    {
        var appended = Assert.IsAssignableFrom<SurfaceSessionEvent>(Rows.RoundTrip(Bridge.UserMessage()));
        Assert.False(appended.SurfaceOp.IsReplace);

        var replaced = Assert.IsAssignableFrom<CitingSurfaceSessionEvent>(
            Rows.RoundTrip(Bridge.UserMessage(
                op: SurfaceOp.Replace(new SessionSeq(1), new SessionSeq(2)),
                sourceSeqs: [new SessionSeq(1), new SessionSeq(2)])));

        Assert.True(replaced.SurfaceOp.IsReplace);
        Assert.Equal(1, replaced.SurfaceOp.StartSeq.Value);
        Assert.Equal(2, replaced.SurfaceOp.EndSeq.Value);
        Assert.Equal(2, replaced.SourceEventSeqs!.Count);
    }

    /// <summary>空的 <c>sourceEventSeqs</c> 能被读进来——判"不能为空"的是校验层。</summary>
    /// <remarks>
    /// <b>这条用例钉的是分工，不是宽容。</b> 空数组能被
    /// <see cref="CitingSurfaceSessionEvent.SourceEventSeqs"/> 原样装下，所以读取器不该
    /// 替 <see cref="SessionEventValidation.AssertSourceEventReferences"/> 判——
    /// 两处各判一遍，迟早有一处被改而另一处没改。这里的"读得进来"意味着
    /// 校验层那条 <c>must not be empty</c> 仍然是**唯一的**抛出点。
    /// </remarks>
    [Fact]
    public void EmptySourceEventSeqsIsReadable()
    {
        var decoded = Assert.IsAssignableFrom<CitingSurfaceSessionEvent>(
            Rows.RoundTrip(Bridge.UserMessage(sourceSeqs: [])));

        Assert.Empty(decoded.SourceEventSeqs!);
    }

    /// <summary>退役的 <c>"fallback"</c> 当场拒，文案逐字照抄上游。</summary>
    /// <remarks>
    /// <b>这是 `C149` 的落地。</b> 宽容地落到 <see cref="RequestHeaderReason.Initial"/>
    /// 会把一份退役的 pre-release 日志读成一份语义不同的当代日志，
    /// 而且读出来的东西看起来完全正常——那正是最难查的一类。
    /// </remarks>
    [Fact]
    public void RetiredFallbackReasonIsRefused()
    {
        var error = Assert.Throws<SessionEventUnsupportedException>(() => Rows.Decode(HeaderRow("fallback")));

        Assert.Equal(
            "session \"fixture\" contains a request/header event (seq 3) with the unsupported legacy reason \"fallback\"; refusing to interpret the log — it was written by a retired pre-release harness",
            error.Message);
    }

    /// <summary>四个已知原因读得回来。</summary>
    /// <param name="written">日志里的字面量。</param>
    /// <param name="expected">期望成员。</param>
    [Theory]
    [InlineData("initial", RequestHeaderReason.Initial)]
    [InlineData("resume", RequestHeaderReason.Resume)]
    [InlineData("change", RequestHeaderReason.Change)]
    [InlineData("series", RequestHeaderReason.Series)]
    public void KnownHeaderReasonsAreRead(string written, RequestHeaderReason expected)
    {
        Assert.Equal(expected, Assert.IsType<RequestHeaderEvent>(Rows.Decode(HeaderRow(written))).Reason);
    }

    /// <summary>四个已知字面量之外的取值拒收，并且说清是哪一条。</summary>
    [Fact]
    public void UnknownHeaderReasonIsRefused()
    {
        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(HeaderRow("invented")));

        Assert.Equal("request/header at seq 3 has an invalid reason \"invented\"", error.Message);
    }

    /// <summary>请求头里出现 <c>system</c> 键就拒——那个位置永远不该有值。</summary>
    [Fact]
    public void HeaderSystemKeyIsRefused()
    {
        var encoded = Rows.Of(Bridge.RequestHeader());
        var data = (SessionJsonObject)encoded.Data;
        var header = data.Require("header", "data");
        var polluted = ((SessionJsonObject)header).With("system", new SessionJsonString("you are dsh"));

        var error = Assert.Throws<SessionFormatException>(() =>
            Rows.Decode(Rows.WithData(encoded, data.With("header", polluted))));

        Assert.Equal("session event at seq 3 must omit header.system; use system/message", error.Message);
    }

    /// <summary>"存在即真"的标记：读到 <c>false</c> 等同于没写。</summary>
    /// <remarks>
    /// <b>这条规则一次管七处。</b> 上游那几个字段的类型都是字面量 <c>true</c>，
    /// 所以 <c>false</c> 从来不会被写出来；而 <c>canonicalHeader</c> 保留
    /// <c>adapterDefaults</c> 的条件是"某一项为 <c>true</c>"，也就是说 <c>false</c> 与缺席
    /// 在规范化之后本来就同义。读一侧按"只有 true 才算真"处理，两边的结论一致。
    /// </remarks>
    [Fact]
    public void FalseMarkersReadAsAbsent()
    {
        var encoded = Rows.Of(Bridge.RequestHeader());
        var data = (SessionJsonObject)encoded.Data;
        var header = (SessionJsonObject)data.Require("header", "data");

        var decoded = Assert.IsType<RequestHeaderEvent>(Rows.Decode(Rows.WithData(encoded, data.With(
            "header",
            header.With("adapterDefaults", SessionJson.Object(
                ("reasoningEffort", SessionJsonBoolean.False),
                ("maxTokens", SessionJsonBoolean.False)))))));

        Assert.NotNull(decoded.Header.AdapterDefaults);
        Assert.False(decoded.Header.AdapterDefaults!.ReasoningEffort);
        Assert.False(decoded.Header.AdapterDefaults!.MaxTokens);
    }

    // ── 信封上的表面元数据：装不下的形态当场拒 ───────────────────────────────

    /// <summary>消息类事件少了 <c>surfaceOp</c> 就拒。</summary>
    /// <remarks>
    /// <b><see cref="SurfaceOp"/> 是 <c>required</c> 的，所以这一条不能靠"留空"绕过。</b>
    /// 硬塞一个 <c>default</c>（也就是 <see cref="SurfaceOp.Append"/>）等于把"日志没说"
    /// 读成"追加在表尾"——症状是重建出来的表面多了一个本不存在的节点。
    /// </remarks>
    [Fact]
    public void MissingSurfaceOpIsRefused()
    {
        var encoded = Rows.Of(Bridge.UserMessage());
        var row = Rows.Raw(("type", "user/message"), ("seq", 3L), ("time", 4L), ("data", encoded.Data));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal(
            "session event \"user/message\" is surface-eligible and requires a surfaceOp marker",
            error.Message);
    }

    /// <summary>非表面事件带上 <c>surfaceOp</c> 就拒。</summary>
    [Fact]
    public void SurfaceOpOnIneligibleTypeIsRefused()
    {
        var row = Rows.Of(Bridge.TurnStart()).With("surfaceOp", new SessionJsonString("append"));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal(
            "session event \"turn/start\" is not surface-eligible and cannot carry surfaceOp",
            error.Message);
    }

    /// <summary>非表面事件带上 <c>sourceEventSeqs</c> 就拒。</summary>
    [Fact]
    public void SourceEventSeqsOnIneligibleTypeIsRefused()
    {
        var row = Rows.Of(Bridge.TurnStart()).With("sourceEventSeqs", SessionJson.Array(1L));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal(
            "session event \"turn/start\" is not surface-eligible and cannot carry sourceEventSeqs",
            error.Message);
    }

    /// <summary>助手消息带上 <c>sourceEventSeqs</c> 就拒——它内嵌了自己的源流。</summary>
    [Fact]
    public void SourceEventSeqsOnAssistantMessageIsRefused()
    {
        var row = Rows.Of(Bridge.AssistantMessage()).With("sourceEventSeqs", SessionJson.Array(1L));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal("assistant/message embeds its source stream and cannot carry sourceEventSeqs", error.Message);
    }

    /// <summary>非数组的 <c>sourceEventSeqs</c> 拒收。</summary>
    [Fact]
    public void NonArraySourceEventSeqsIsRefused()
    {
        var row = Rows.Of(Bridge.UserMessage()).With("sourceEventSeqs", new SessionJsonString("1"));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal("sourceEventSeqs on event at seq 3 must be an array when present", error.Message);
    }

    /// <summary>负序号、小数、文本都拒收。</summary>
    /// <param name="value">写进数组里的值。</param>
    [Theory]
    [InlineData(-1L)]
    [InlineData(1.5)]
    public void InvalidSourceEventSeqElementIsRefused(double value)
    {
        var row = Rows.Of(Bridge.UserMessage()).With("sourceEventSeqs", SessionJson.Array(SessionJsonNumber.Of(value)));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal(
            "session event \"user/message\" sourceEventSeqs must densely contain non-negative safe integers",
            error.Message);
    }

    /// <summary><c>surfaceOp</c> 只认两种形态。</summary>
    /// <param name="shape">哪一种畸形。</param>
    [Theory]
    [InlineData("scalar")]
    [InlineData("unknown-marker")]
    [InlineData("extra-key")]
    [InlineData("wrong-op")]
    public void InvalidSurfaceOpShapesAreRefused(string shape)
    {
        SessionJsonValue op = shape switch
        {
            "scalar" => SessionJsonNull.Instance,
            "unknown-marker" => new SessionJsonString("prepend"),
            "extra-key" => SessionJson.Object(
                ("op", new SessionJsonString("replace")),
                ("startSeq", 1L),
                ("endSeq", 2L),
                ("note", new SessionJsonString("nope"))),
            _ => SessionJson.Object(
                ("op", new SessionJsonString("swap")),
                ("startSeq", 1L),
                ("endSeq", 2L)),
        };

        var row = Rows.Of(Bridge.UserMessage()).With("surfaceOp", op);
        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));

        Assert.Equal(
            shape is "extra-key" or "wrong-op"
                ? "session event \"user/message\" carries an invalid replace surfaceOp"
                : "session event \"user/message\" carries an invalid surfaceOp",
            error.Message);
    }

    // ── 认不出的类型：读得出来就该读出来，"要不要用"是上一层的事 ──────────────

    /// <summary>认不出的类型原样读成 <see cref="UnknownSessionEvent"/>。</summary>
    [Fact]
    public void UnknownTypeKeepsItsPayload()
    {
        var decoded = Assert.IsType<UnknownSessionEvent>(Rows.Decode(Rows.Raw(
            ("type", "llm/retry"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(("attempt", 2L), ("delayMs", 250.5))))));

        Assert.Equal("llm/retry", decoded.Type);
        var payload = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(decoded.Data);
        Assert.Equal(2L, payload["attempt"]);
        Assert.Equal(250.5, payload["delayMs"]);
    }

    /// <summary>认不出且带可跳过标记时，连表面元数据都不读。</summary>
    /// <remarks>
    /// <b>这是"跳过包括不读元数据"的唯一可观察后果。</b> 一份更新的 harness 写下的插件记录
    /// 可能带着本构建还不认识的表面标记（比如将来的第三种 <c>surfaceOp</c>）；
    /// 只要它标了可忽略，就不该因为那个标记而整份日志读不进来。
    /// </remarks>
    [Fact]
    public void UnknownIgnorableTypeSkipsSurfaceMetadata()
    {
        var decoded = Rows.Decode(Rows.Raw(
            ("type", "plugin/x"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object()),
            ("ignorable", SessionJsonBoolean.True),
            ("surfaceOp", new SessionJsonString("prepend"))));

        Assert.IsType<UnknownSessionEvent>(decoded);
        Assert.True(decoded.Ignorable);
    }

    /// <summary>认不出的类型**没**标可跳过时，表面元数据照判。</summary>
    [Fact]
    public void UnknownRequiredTypeStillChecksSurfaceMetadata()
    {
        var row = Rows.Raw(
            ("type", "plugin/x"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object()),
            ("surfaceOp", new SessionJsonString("append")));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal(
            "session event \"plugin/x\" is not surface-eligible and cannot carry surfaceOp",
            error.Message);
    }

    // ── 消息家族：两份事实只在一个地方同时看得见 ───────────────────────────────

    /// <summary>角色与事件类型不配套就拒。</summary>
    [Fact]
    public void MismatchedRoleIsRefused()
    {
        var message = new SessionJsonObject(
        [
            new("content", SessionJson.Array()),
            new("source", SessionJson.Object(("kind", new SessionJsonString("user")))),
            new("role", new SessionJsonString("developer")),
            new("id", new SessionJsonString("mid")),
        ]);

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(MessageRow("user/message", message)));
        Assert.Equal("session event at seq 3 message must have role \"user\"", error.Message);
    }

    /// <summary>系统消息的来源必须是 <c>system-prompt</c>。</summary>
    [Fact]
    public void SystemMessageWithForeignSourceIsRefused()
    {
        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(MessageRow("system/message", Message(
            "system",
            "user",
            "smid"))));

        Assert.Equal("session event at seq 3 message must have system-prompt source", error.Message);
    }

    /// <summary>助手消息的来源必须是 <c>model</c>。</summary>
    [Fact]
    public void AssistantMessageWithForeignSourceIsRefused()
    {
        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(MessageRow("assistant/message", Message(
            "assistant",
            "user",
            "amid"))));

        Assert.Equal("session event at seq 3 message must have model source", error.Message);
    }

    /// <summary>工具结果消息的两个调用 id 不一致就拒。</summary>
    /// <remarks>
    /// <b>本仓只留一个 id，所以判据必须在这里。</b>
    /// <see cref="ToolResultMessage"/> 从 <c>toolCallId</c> 造来源，构造完之后
    /// <c>source.callId</c> 就没地方放了——等到校验层再发现时，第二份事实已经不存在。
    /// </remarks>
    [Fact]
    public void MismatchedToolCallIdsAreRefused()
    {
        var message = new SessionJsonObject(
        [
            new("role", new SessionJsonString("tool")),
            new("source", SessionJson.Object(
                ("kind", new SessionJsonString("tool")),
                ("callId", new SessionJsonString("call-1")))),
            new("toolCallId", new SessionJsonString("call-0")),
            new("content", SessionJson.Array()),
            new("isError", SessionJsonBoolean.False),
            new("id", new SessionJsonString("tmid")),
        ]);

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(MessageRow("tool/result", message)));
        Assert.Equal("session event at seq 3 message has mismatched tool call ids", error.Message);
    }

    /// <summary>工具结果消息的 <c>isError</c> 是必填键。</summary>
    [Fact]
    public void MissingIsErrorIsRefused()
    {
        var message = new SessionJsonObject(
        [
            new("role", new SessionJsonString("tool")),
            new("source", SessionJson.Object(
                ("kind", new SessionJsonString("tool")),
                ("callId", new SessionJsonString("call-0")))),
            new("toolCallId", new SessionJsonString("call-0")),
            new("content", SessionJson.Array()),
            new("id", new SessionJsonString("tmid")),
        ]);

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(MessageRow("tool/result", message)));
        Assert.Contains("isError", error.Message, StringComparison.Ordinal);
    }

    /// <summary><c>tool-addition</c> 带上内联定义就拒。</summary>
    [Fact]
    public void InlineToolDefinitionIsRefused()
    {
        var block = SessionJson.Object(
            ("type", new SessionJsonString("tool-addition")),
            ("toolName", new SessionJsonString("bash")),
            ("tool", SessionJson.Object(("name", new SessionJsonString("bash")))));

        var error = Assert.Throws<SessionFormatException>(() =>
            Rows.Decode(MessageRow("developer/message", Message("developer", "user", "dmid", block))));

        Assert.Equal("session event at seq 3 tool-addition must omit inline tool definitions", error.Message);
    }

    /// <summary>认不出的内容块类型当场抛，不猜形状。</summary>
    [Fact]
    public void UnknownContentBlockIsRefused()
    {
        var block = SessionJson.Object(("type", new SessionJsonString("audio")));

        Assert.Throws<NotSupportedException>(() =>
            Rows.Decode(MessageRow("user/message", Message("user", "user", "mid", block))));
    }

    /// <summary>位图的展示名与规范化前尺寸缺席时不写键，读回来仍是缺席。</summary>
    [Fact]
    public void ImageAttachmentOptionalsRoundTrip()
    {
        var withOptionals = ReadImage(Bridge.Image("a.png", new ImageDimensions(1280, 960)));
        Assert.Equal("a.png", withOptionals.Name);
        Assert.Equal(1280, withOptionals.OriginalDimensions!.Value.Width);

        var withoutOptionals = ReadImage(Bridge.Image());
        Assert.Null(withoutOptionals.Name);
        Assert.Null(withoutOptionals.OriginalDimensions);
    }

    // ── 小联合与流：认不出的判别值一律拒 ───────────────────────────────────────

    /// <summary>认不出的结束原因不落到任何默认成员上。</summary>
    [Fact]
    public void UnknownTurnEndKindIsRefused()
    {
        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(Rows.Raw(
            ("type", "turn/end"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(("turn", 1L), ("reason", SessionJson.Object(("kind", new SessionJsonString("vibes")))))))));

        Assert.Equal(
            "turn end reason kind \"vibes\" is not bridged; refusing to guess whether the turn succeeded",
            error.Message);
    }

    /// <summary>认不出的取消原因拒收，而不是当成用户中断。</summary>
    [Fact]
    public void UnknownCancelCauseIsRefused()
    {
        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(Rows.Raw(
            ("type", "turn/end"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(
                ("turn", 1L),
                ("reason", SessionJson.Object(
                    ("kind", new SessionJsonString("aborted")),
                    ("reason", SessionJson.Object(("kind", new SessionJsonString("stray")))))))))));

        Assert.Equal(
            "cancel cause kind \"stray\" is not bridged; refusing to guess why the agent stopped",
            error.Message);
    }

    /// <summary><c>finish</c> 的失败载荷字段叫 <c>failure</c>，不是 <c>error</c>。</summary>
    [Fact]
    public void FinishFailureFieldIsNamedFailure()
    {
        var chunk = Assert.IsType<FinishChunk>(ReadChunk(SessionJson.Object(
            ("type", new SessionJsonString("finish")),
            ("reason", SessionJson.Object(
                ("kind", new SessionJsonString("error")),
                ("failure", SessionJson.Object(("message", new SessionJsonString("boom")), ("code", new SessionJsonString("X")))))))));

        var reason = Assert.IsType<ErrorFinish>(chunk.Reason);
        Assert.Equal("boom", reason.Failure.Message);

        // 用 error 而不是 failure 是 turn/end 的写法，这里缺键必须拒。
        Assert.Throws<SessionFormatException>(() => ReadChunk(SessionJson.Object(
            ("type", new SessionJsonString("finish")),
            ("reason", SessionJson.Object(
                ("kind", new SessionJsonString("error")),
                ("error", SessionJson.Object(("message", new SessionJsonString("boom")), ("code", new SessionJsonString("X")))))))));
    }

    /// <summary><c>tool-call-chunks</c> 的 <c>name</c> 缺席与空串不同义。</summary>
    /// <param name="name">写进记录的 <c>name</c>；<see langword="null"/> 表示不写。</param>
    /// <param name="expected">读回来的值。</param>
    [Theory]
    [InlineData("bash", "bash")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void ToolCallChunksNameKeepsItsThreeStates(string? name, string? expected)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString("tool-call-chunks")),
            new("time0", 100L),
            new("index", 0L),
            new("dt", SessionJson.Array()),
            new("id", new SessionJsonString("call-0")),
            new("args", SessionJson.Array()),
        };

        if (name is not null)
        {
            entries.Add(new("name", new SessionJsonString(name)));
        }

        var record = Assert.IsType<ToolCallChunksRecord>(
            StreamReader.ReadRecord(new SessionJsonObject(entries), "subject"));

        Assert.Equal(expected, record.Name);
    }

    /// <summary>认不出的记录与 chunk 类型都拒收。</summary>
    [Fact]
    public void UnknownStreamShapesAreRefused()
    {
        Assert.Throws<SessionFormatException>(() =>
            StreamReader.ReadRecord(SessionJson.Object(("type", new SessionJsonString("nope"))), "subject"));

        Assert.Throws<SessionFormatException>(() =>
            StreamReader.ReadChunk(SessionJson.Object(("type", new SessionJsonString("nope"))), "subject"));
    }

    /// <summary><c>replayState.blocks</c> 缺席与空数组不同义。</summary>
    [Fact]
    public void ReplayBlocksDistinguishesAbsentFromEmpty()
    {
        var absent = StreamReader.ReadEnvelope(SessionJson.Object(("response", SessionJsonNull.Instance)), "subject");
        Assert.Null(absent.Blocks);

        var empty = StreamReader.ReadEnvelope(
            SessionJson.Object(("response", SessionJsonNull.Instance), ("blocks", SessionJson.Array())),
            "subject");
        Assert.NotNull(empty.Blocks);
        Assert.Empty(empty.Blocks!);
    }

    /// <summary>用量的四个可选计数缺席时读成 <see langword="null"/>，不是零。</summary>
    [Fact]
    public void UsageOptionalsStayNull()
    {
        var usage = StreamReader.ReadUsage(
            SessionJson.Object(("inputTokens", 1L), ("outputTokens", 2L)),
            "subject");

        Assert.Equal(1, usage.InputTokens);
        Assert.Equal(2, usage.OutputTokens);
        Assert.Null(usage.TotalTokens);
        Assert.Null(usage.ReasoningTokens);
    }

    // ── 不透明载荷：读回来再写出去必须逐字节相同 ───────────────────────────────

    /// <summary>嵌套对象、超安全整数的数字、<c>null</c> 都能原样往返。</summary>
    [Fact]
    public void OpaquePayloadSurvivesARoundTrip()
    {
        var payload = new Dictionary<string, object?>
        {
            ["zeta"] = new Dictionary<string, object?> { ["b"] = 2L, ["a"] = 1L },
            ["alpha"] = new List<object?> { null, true, "s", 1e20, 4L },
        };

        var written = Bridge.Text(Bridge.ToolResult(meta: payload));
        var again = Bridge.Text(Rows.RoundTrip(Bridge.ToolResult(meta: payload)));

        Assert.Equal(written, again);
        Assert.Contains("\"zeta\":{\"b\":2,\"a\":1}", again, StringComparison.Ordinal);
    }

    /// <summary>插件事件里 <c>data</c> 是 JSON <c>null</c> 时读成 <see langword="null"/>。</summary>
    [Fact]
    public void PluginDataNullReadsAsNull()
    {
        var decoded = Assert.IsType<UnknownSessionEvent>(Rows.Decode(Rows.Raw(
            ("type", "plugin/x"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJsonNull.Instance))));

        Assert.Null(decoded.Data);
    }

    // ── 字面量对齐：读一侧写死的字符串必须与写一侧的实例属性逐字相等 ────────────

    /// <summary>四种消息来源的 <c>Kind</c> 与读取器里的四个字面量一致。</summary>
    [Fact]
    public void SourceKindLiteralsMatchTheModel()
    {
        var kinds = new[]
        {
            UserMessageSource.Instance.Kind,
            SystemPromptMessageSource.Instance.Kind,
            new ToolMessageSource(new ToolCallId("c")).Kind,
            new ModelMessageSource("p", "m").Kind,
        };

        Assert.Equal(["user", "system-prompt", "tool", "model"], kinds);
    }

    /// <summary>七种回合结束原因的 <c>Kind</c> 与读取器里的字面量一致。</summary>
    [Fact]
    public void TurnEndKindLiteralsMatchTheModel()
    {
        TurnEndReason[] reasons =
        [
            new CompletedTurnEnd(),
            new AbortedTurnEnd(new UserAgentCancel()),
            new BlockedTurnEnd(),
            new ErrorTurnEnd(new LlmFailure("m", "c")),
            new MaxTokensTurnEnd(),
            new InterruptedTurnEnd(),
            new ForkedTurnEnd(),
        ];

        Assert.Equal(
            ["completed", "aborted", "blocked", "error", "max-tokens", "interrupted", "forked"],
            reasons.Select(reason => reason.Kind));
    }

    /// <summary>五种取消原因的 <c>Kind</c> 与读取器里的字面量一致。</summary>
    [Fact]
    public void CancelKindLiteralsMatchTheModel()
    {
        AgentCancelCause[] causes =
        [
            new UserAgentCancel(),
            new ParentAgentCancel(),
            new HookAgentCancel("r"),
            new DisposedAgentCancel(),
            new LegacyAgentCancel(),
        ];

        Assert.Equal(["user", "parent", "hook", "disposed", "legacy"], causes.Select(cause => cause.Kind));
    }

    /// <summary>七种 chunk 的 <c>Type</c> 与读取器里的字面量一致。</summary>
    [Fact]
    public void ChunkTypeLiteralsMatchTheModel()
    {
        StreamChunk[] chunks =
        [
            new BlockStartChunk(0, ContentBlockTypes.Text),
            new TextDeltaChunk(0, "t"),
            new ReasoningDeltaChunk(0, "t"),
            new ToolCallDeltaChunk(0, new ToolCallId("c"), null, "{}"),
            new BlockEndChunk(0, new TextBlock("t")),
            new UsageChunk(new TokenUsage(1, 2)),
            new FinishChunk(StopFinish.Instance),
        ];

        Assert.Equal(
            ["block-start", "text-delta", "reasoning-delta", "tool-call-delta", "block-end", "usage", "finish"],
            chunks.Select(chunk => chunk.Type));
    }

    /// <summary>七种内容块的 <c>Type</c> 与读取器里 <see cref="ContentBlockTypes"/> 的取值一致。</summary>
    [Fact]
    public void ContentBlockTypeLiteralsMatchTheModel()
    {
        ContentBlock[] blocks =
        [
            new TextBlock("t"),
            new ReasoningBlock("t"),
            new ImageBlock(Bridge.Image()),
            new FileBlock(new FileAttachmentRef(new AttachmentId("a"), "n", 1)),
            new ToolCallBlock(new ToolCallId("c"), "n", "{}"),
            new ToolAdditionBlock("t"),
            new ToolRemovalBlock("t"),
        ];

        Assert.Equal(
            ["text", "reasoning", "image", "file", "tool-call", "tool-addition", "tool-removal"],
            blocks.Select(block => block.Type));
    }

    // ── 夹具 ───────────────────────────────────────────────────────────────────

    /// <summary>一条带指定 <c>reason</c> 的 <c>request/header</c> 记录。</summary>
    /// <param name="reason">日志里写的字面量。</param>
    /// <returns>记录。</returns>
    private static SessionFormatEvent HeaderRow(string reason)
    {
        var encoded = Rows.Of(Bridge.RequestHeader());
        var data = (SessionJsonObject)encoded.Data;

        return Rows.WithData(encoded, data.With("reason", new SessionJsonString(reason)));
    }

    /// <summary>一条消息类事件的记录，载荷是给定的消息对象。</summary>
    /// <param name="type">事件类型。</param>
    /// <param name="message">消息对象。</param>
    /// <returns>记录。</returns>
    /// <remarks>
    /// <b>按事件类型换一层外壳。</b> <c>user/message</c> 的 <c>data</c> **就是**消息本身，
    /// 其余四种是 <c>{ turn, step, message }</c>——照"都包一层"的直觉写会得到一份读不回来的记录。
    /// </remarks>
    private static SessionFormatEvent MessageRow(string type, SessionJsonObject message)
    {
        var data = string.Equals(type, "user/message", StringComparison.Ordinal)
            ? (SessionJsonValue)message
            : SessionJson.Object(
                ("turn", 1L),
                ("step", 2L),
                ("message", message));

        return Rows.Raw(
            ("type", type),
            ("seq", 3L),
            ("time", 4L),
            ("data", data),
            ("surfaceOp", new SessionJsonString("append")));
    }

    /// <summary>造一条消息对象。</summary>
    /// <param name="role">角色。</param>
    /// <param name="sourceKind">来源 <c>kind</c>。</param>
    /// <param name="id">消息 id。</param>
    /// <param name="blocks">内容块。</param>
    /// <returns>消息对象。</returns>
    private static SessionJsonObject Message(string role, string sourceKind, string id, params SessionJsonValue[] blocks) =>
        new(
        [
            new("role", new SessionJsonString(role)),
            new("source", SessionJson.Object(("kind", new SessionJsonString(sourceKind)))),
            new("content", new SessionJsonArray(blocks)),
            new("id", new SessionJsonString(id)),
        ]);

    /// <summary>把一条 <c>image</c> 块读回它的附件引用。</summary>
    /// <param name="attachment">附件引用。</param>
    /// <returns>读回来的附件引用。</returns>
    private static ImageAttachmentRef ReadImage(ImageAttachmentRef attachment)
    {
        var block = Assert.IsType<ImageBlock>(MessageReader.ReadBlock(
            MessageJson.EncodeBlock(new ImageBlock(attachment)),
            "subject"));

        return block.Attachment;
    }

    /// <summary>读一个 chunk。</summary>
    /// <param name="value">JSON 值。</param>
    /// <returns>chunk。</returns>
    private static StreamChunk ReadChunk(SessionJsonValue value) => StreamReader.ReadChunk(value, "subject");

    /// <summary>一份工具私有载荷。</summary>
    /// <returns>载荷。</returns>
    private static Dictionary<string, object?> Meta() => new()
    {
        ["card"] = new Dictionary<string, object?> { ["kind"] = "diff", ["lines"] = 12L },
    };

    /// <summary>一条带重放信封的终态 chunk。</summary>
    /// <returns>chunk。</returns>
    private static FinishChunk Finish() => new(
        StopFinish.Instance,
        new ReplayEnvelope(
            new Dictionary<string, object?> { ["id"] = "resp-1", ["stopReason"] = "end_turn" },
            [new Dictionary<string, object?> { ["block"] = 0L }]));
}
