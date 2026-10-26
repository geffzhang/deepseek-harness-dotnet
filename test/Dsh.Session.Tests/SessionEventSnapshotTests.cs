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
}
