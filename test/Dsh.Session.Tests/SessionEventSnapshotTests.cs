namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>进日志的值与调用方的可变态脱钩（`C115` 的另一半）。</summary>
/// <remarks>
/// <para>
/// <b>判据只有一条方向：日志不能跟着调用方走。</b> 上游 <c>Session.append</c> 用
/// <c>snapshotJsonValue</c> 做一次无损 JSON 往返，于是"事件进日志之后再改调用方那个对象"
/// 与日志无关。本仓的载荷是具名 record，值语义是浅的——列表仍是调用方那个实例。
/// </para>
/// <para>
/// <b>为什么每条用例都先 append 再改。</b> 改在前、append 在后，证明的是"复制了"；
/// 改在后、断言日志，证明的是"**脱钩**"。后者才是上游那句注释承诺的东西，
/// 也是唯一能观察到的方向——先改后写的话，一份正确的实现与一份共享引用的实现都会
/// 把新内容写进日志。
/// </para>
/// <para>
/// <b>断言落在日志上，不落在返回值上。</b> <see cref="Session.Append{T}(T)"/> 返回的
/// 本来就是脱钩后的那一份，而"日志里那份"才是持久化会写出去的东西。
/// </para>
/// </remarks>
public sealed class SessionEventSnapshotTests
{
    private static SessionId Sid(string value) => new(value);

    private static Session NewSession(string id) => Session.Create(Sid(id));

    private static UserMessageEvent UserMessage(IReadOnlyList<ContentBlock> content) =>
        new(Messages.CreateUserMessage(content)) { SurfaceOp = SurfaceOp.Append };

    private static ToolResultEvent ToolResult(object? meta) =>
        new(
            1,
            1,
            Messages.CreateToolResultMessage(new ToolCallId("call-1"), [new TextBlock("ok")], isError: false),
            Meta: meta)
        { SurfaceOp = SurfaceOp.Append };

    [Fact]
    public void MutatingTheCallersContentListAfterAppendDoesNotChangeTheLog()
    {
        var session = NewSession("detach-content");
        var blocks = new List<ContentBlock> { new TextBlock("a") };

        session.Append(UserMessage(blocks));

        // 事件已经在日志里了，调用方再动自己那个列表。
        blocks.Add(new TextBlock("b"));

        var logged = Assert.IsType<UserMessageEvent>(session.SnapshotEvents()[^1]);
        Assert.Equal("a", Assert.IsType<TextBlock>(Assert.Single(logged.Message.Content)).Text);
    }

    /// <summary>`form: snapshot` 的 sections 也是调用方列表——`ContextFormed` 面同样要脱钩。</summary>
    /// <remarks>
    /// 这一条是 `C115` 那一族的**第四次**：容器换了、容器里装着列表的地方没换。
    /// 现场是 `RuntimeContextMessageSource` 的 `SnapshotMessageSourceForm.Sections`——
    /// 它不像 `content` 那样一眼可见（它藏在来源里），所以更容易漏。
    /// </remarks>
    [Fact]
    public void MutatingTheCallersSnapshotSectionsAfterAppendDoesNotChangeTheLog()
    {
        var session = NewSession("detach-sections");
        var sections = new List<ContextSnapshotSection> { new("time", "2026-10-26") };
        var message = Messages.CreateUserMessage(
            [new TextBlock("ctx")],
            new RuntimeContextMessageSource { Form = new SnapshotMessageSourceForm(sections) });

        session.Append(new UserMessageEvent(message) { SurfaceOp = SurfaceOp.Append });

        sections.Add(new ContextSnapshotSection("cwd", "/later"));

        var logged = Assert.IsType<UserMessageEvent>(session.SnapshotEvents()[^1]);
        var form = Assert.IsType<SnapshotMessageSourceForm>(
            Assert.IsType<RuntimeContextMessageSource>(logged.Message.Source).Form);
        Assert.Equal("time", Assert.Single(form.Sections).Name);
    }

    [Fact]
    public void MutatingTheCallersMetaTreeAfterAppendDoesNotChangeTheLog()
    {
        var session = NewSession("detach-meta");
        var meta = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["path"] = "/work/a.txt",
        };

        session.Append(ToolResult(meta));

        meta["extra"] = 1;
        meta["path"] = "/work/moved.txt";

        var logged = Assert.IsType<ToolResultEvent>(session.SnapshotEvents()[^1]);
        var captured = Assert.IsType<Dictionary<string, object?>>(logged.Meta);
        Assert.False(captured.ContainsKey("extra"));
        Assert.Equal("/work/a.txt", captured["path"]);
    }

    [Fact]
    public void MutatingTheCallersStreamListAfterAppendDoesNotChangeTheLog()
    {
        var session = NewSession("detach-stream");
        var stream = new List<AssistantStreamRecord>();

        session.Append(new AssistantAttemptEvent(1, 1, stream));

        stream.Add(new RawChunkRecord(0, new TextDeltaChunk(0, "late")));

        var logged = Assert.IsType<AssistantAttemptEvent>(session.SnapshotEvents()[^1]);
        Assert.Empty(logged.Stream);
    }

    /// <summary>`ReplayEnvelope` 的两半是适配器私有的 JSON 树，日志那一份不许跟着适配器走。</summary>
    /// <remarks>
    /// 上一版只把 <c>Blocks</c> 换成新数组，元素还是调用方那个字典——症状与"没换"一模一样。
    /// 所以断言落在**字典里的那个键**上，而不是"列表长度没变"。
    /// </remarks>
    [Fact]
    public void MutatingTheCallersReplayEnvelopeAfterAppendDoesNotChangeTheLog()
    {
        var session = NewSession("detach-replay");
        var response = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "resp_1" };
        var block = new Dictionary<string, object?>(StringComparer.Ordinal) { ["signature"] = "sig" };
        var blocks = new List<object?> { block };
        var message = new AssistantMessage(
            new MessageId("m-1"),
            [new TextBlock("hi")],
            new ModelMessageSource("mock", "mock", new ReplayEnvelope(response, blocks)));

        session.Append(new AssistantMessageEvent(1, 1, message, []) { SurfaceOp = SurfaceOp.Append });

        response["id"] = "resp_2";
        block["signature"] = "tampered";
        blocks.Add(new Dictionary<string, object?>(StringComparer.Ordinal));

        var logged = Assert.IsType<AssistantMessageEvent>(session.SnapshotEvents()[^1]);
        var envelope = Assert.IsType<ReplayEnvelope>(logged.Message.Source.ReplayState);
        Assert.Equal(
            "resp_1",
            Assert.IsType<Dictionary<string, object?>>(envelope.Response)["id"]);

        // 断言落在 blocks 里那个字典的键上；集合的**运行时类型**不是判据
        // （`IReadOnlyList` 的目标类型让它变成一个只读包装，上一版在这里
        // 写成 `List<object?>` 才红——那是期望值按直觉写，不是产品错）。
        Assert.Equal(
            "sig",
            Assert.IsType<Dictionary<string, object?>>(Assert.Single(envelope.Blocks!))["signature"]);
    }

    /// <summary>工具 schema 的 `parameters` 是注册表手里的字典，同样不许共享。</summary>
    /// <remarks>
    /// 这条同时钉两层：顶层 <c>parameters</c> 换新，**嵌套的 <c>properties</c> 也换新**。
    /// 只断言顶层的话，"复制一层"与"复制两层"都绿。
    /// </remarks>
    [Fact]
    public void MutatingTheCallersToolSchemaAfterAppendDoesNotChangeTheLog()
    {
        var session = NewSession("detach-tools");
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = "string" };
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        var tools = new List<ToolSchema> { new("read", "read a file", parameters) };

        session.Append(new RequestHeaderEvent(
            new EpochHeader
            {
                Config = new LlmCallConfig { Provider = "mock", Model = "mock" },
                Tools = tools,
            },
            RequestHeaderReason.Initial));

        parameters["type"] = "tampered";
        properties["extra"] = "number";

        var logged = Assert.IsType<RequestHeaderEvent>(session.SnapshotEvents()[^1]);
        var tool = Assert.Single(logged.Header.Tools!);
        Assert.Equal("object", tool.Parameters["type"]);
        Assert.False(
            Assert.IsType<Dictionary<string, object?>>(tool.Parameters["properties"]).ContainsKey("extra"));
    }

    /// <summary>紧凑流记录的成员列表与 `finish` chunk 里的重放信封都要换新。</summary>
    /// <remarks>
    /// <b>三种记录子类各走一条分支</b>（压缩段三条、原始 chunk 一条），而 <c>finish</c> 里的
    /// 信封只能从 <see cref="RawChunkRecord"/> 那条够到——所以这一条用例同时是
    /// "记录分支接上了"与"chunk 分支接上了"的证据。
    /// </remarks>
    [Fact]
    public void MutatingTheCallersStreamRecordsAfterAppendDoesNotChangeTheLog()
    {
        var session = NewSession("detach-stream-records");
        var dt = new List<long> { 5 };
        var texts = new List<string> { "a", "b" };
        var replay = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "resp_1" };
        var args = new List<string> { "{" };
        var stream = new List<AssistantStreamRecord>
        {
            new TextChunksRecord(0, 0, dt, texts),
            new ToolCallChunksRecord(0, 1, [], new ToolCallId("call-1"), "read", args),
            new RawChunkRecord(0, new FinishChunk(StopFinish.Instance, new ReplayEnvelope(replay))),
        };

        session.Append(new AssistantAttemptEvent(1, 1, stream));

        texts.Add("late");
        dt.Add(99);
        args.Add("}");
        replay["id"] = "resp_2";

        var logged = Assert.IsType<AssistantAttemptEvent>(session.SnapshotEvents()[^1]);
        Assert.Equal(2, Assert.IsType<TextChunksRecord>(logged.Stream[0]).Texts.Count);
        Assert.Single(Assert.IsType<TextChunksRecord>(logged.Stream[0]).Dt);
        Assert.Single(Assert.IsType<ToolCallChunksRecord>(logged.Stream[1]).Args);

        var finish = Assert.IsType<FinishChunk>(
            Assert.IsType<RawChunkRecord>(logged.Stream[2]).Chunk);
        Assert.Equal(
            "resp_1",
            Assert.IsType<Dictionary<string, object?>>(finish.ReplayState!.Response)["id"]);
    }

    [Fact]
    public void ASeedIsDetachedFromTheCallersListsToo()
    {
        // 种子是"借来的"（fork / 重放），上游对它做的是同一个 `snapshotJsonValue`。
        var blocks = new List<ContentBlock> { new TextBlock("a") };
        SessionEvent[] seed =
        [
            new UserMessageEvent(Messages.CreateUserMessage(blocks))
            {
                SurfaceOp = SurfaceOp.Append,
                Seq = new SessionSeq(0),
                Time = 0,
            },
        ];

        var session = Session.Create(Sid("detach-seed"), seed);

        blocks.Add(new TextBlock("b"));

        var logged = Assert.IsType<UserMessageEvent>(session.SnapshotEvents()[0]);
        Assert.Equal("a", Assert.IsType<TextBlock>(Assert.Single(logged.Message.Content)).Text);
    }

    [Fact]
    public void EveryEventTypeIsEitherDetachedOrExplicitlyDeclaredImmutable()
    {
        // 脱钩判据面是一张清单（AOT + trim 下不反射遍历）。这张清单最容易腐化的方式是
        // "新增一种事件、没人判断它有没有可变面"——那时脱钩会**静默失效且没有用例会红**。
        // 这条用例就是那个守卫：任何新的具体事件类型都必须进两个登记表之一。
        var concrete = typeof(Session).Assembly.GetTypes()
            .Where(type => typeof(SessionEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(concrete);

        var detached = SessionEventSnapshot.DetachedTypes;
        var immutable = SessionEventSnapshot.ImmutableSurfaceTypes;
        var registered = detached.Concat(immutable).ToHashSet();

        var unregistered = concrete.Where(type => !registered.Contains(type)).ToArray();
        Assert.True(
            unregistered.Length == 0,
            "events without a snapshot decision: "
            + string.Join(", ", unregistered.Select(type => type.Name)));

        // 两边都登记也不算数：`Capture` 会先复制再判"没有可变面"，重叠意味着规则分叉。
        Assert.Empty(detached.Intersect(immutable));

        // 反向也查一遍：登记表里不该有过期的名字（删掉一种事件后留下的孤儿）。
        var stale = registered.Where(type => !concrete.Contains(type)).ToArray();
        Assert.True(stale.Length == 0, "stale snapshot registrations: "
            + string.Join(", ", stale.Select(type => type.Name)));
    }

    /// <summary>`BlockEndChunk.Block` 是 `C115` 里**唯一保留**的共享面，靠这张清单看守。</summary>
    /// <remarks>
    /// <para>
    /// 脱钩时 <see cref="BlockEndChunk.Block"/> 与调用方共享同一个 <see cref="ContentBlock"/>——
    /// 判过的理由是"七个具体子类的字段全是标量或标量记录"。理由会腐化：有人加一个带
    /// <c>IReadOnlyList</c> 的子类，那条共享就变成漏洞，而**没有任何用例会红**。
    /// </para>
    /// <para>
    /// <b>为什么是清单而不是反射遍历字段。</b> 要判"一个 record 的字段是不是标量"得递归反射，
    /// 那在 AOT + trim 下要么告警要么靠猜；而"子类型集合变了"是个精确、便宜、不会误报的信号。
    /// 红了就去重新判断，别直接改这里的期望。
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryContentBlockSubtypeIsOneTheLogShares()
    {
        var concrete = typeof(ContentBlock).Assembly.GetTypes()
            .Where(type => typeof(ContentBlock).IsAssignableFrom(type) && !type.IsAbstract)
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        string[] expected =
        [
            "FileBlock",
            "ImageBlock",
            "ReasoningBlock",
            "TextBlock",
            "ToolAdditionBlock",
            "ToolCallBlock",
            "ToolRemovalBlock",
        ];

        Assert.True(
            concrete.SequenceEqual(expected),
            "ContentBlock subtypes changed; re-judge the one surface C115 still shares "
            + "(BlockEndChunk.Block). Now: " + string.Join(", ", concrete));
    }
}
