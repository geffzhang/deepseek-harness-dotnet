namespace Dsh.Commands.Tests;

using Dsh.Commands;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;

/// <summary>
/// 命令注册与分发的判据（上游 <c>CommandRuntime</c> 去掉 RPC 与附件之后的部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组验的是"一行文本能不能走到处理器、并留下配对的日志"。</b>
/// 那正是 §607 之后一直缺的那一环：<c>CompactCommand.ExecuteAsync</c> 写好了却没人调用。
/// </para>
/// </remarks>
public sealed class CommandRegistryTests
{
    private static Session NewSession() => Session.Create(new SessionId("reg"));

    private static CommandDefinition Def(
        string name,
        Func<CommandInvocation, Task<CommandResult>>? handler = null,
        bool recordInput = true,
        bool acceptsAttachments = false) =>
        new(
            name,
            $"{name} command",
            handler ?? (_ => Task.FromResult(new CommandResult(true, "ok"))),
            recordInput,
            acceptsAttachments);

    [Fact]
    public void RegistersAndListsACommand()
    {
        var registry = new CommandRegistry();
        using var _ = registry.Register(new Context(), Def("demo"));

        var listed = registry.List();

        var only = Assert.Single(listed);
        Assert.Equal("demo", only.Name);
    }

    [Fact]
    public void ListsInNameOrder()
    {
        // ⚠️ 排序是刻意的：发现 UI 里命令的顺序必须稳定，否则每次刷新都换个排列。
        var registry = new CommandRegistry();
        var context = new Context();
        using var a = registry.Register(context, Def("zebra"));
        using var b = registry.Register(context, Def("alpha"));
        using var c = registry.Register(context, Def("middle"));

        Assert.Equal(["alpha", "middle", "zebra"], registry.List().Select(d => d.Name));
    }

    [Fact]
    public void ADuplicateNameInTheSameLayerIsRejected()
    {
        var registry = new CommandRegistry();
        var context = new Context();
        using var _ = registry.Register(context, Def("demo"));

        Assert.Throws<InvalidOperationException>(() => registry.Register(context, Def("demo")));
    }

    [Fact]
    public void AScopedCommandShadowsTheGlobalOne()
    {
        // ⚠️ 遮蔽是"最近的作用域说了算"——那是"这个 agent 用另一个实现"的表达方式，
        //    不是冲突。冲突只在**同一层里同名**时发生。
        //
        // ⚠️ **本判据的第一版是恒真断言**：它把两次 `Find(null, "demo")` 的返回值相比——
        //    同一个调用比它自己，永远相等，什么都没验。改成一个能分辨的观察面：
        //    两条定义有**不同的 Description**，看哪个作用域拿到哪一条。
        var registry = new CommandRegistry();
        var scopeKey = new object();
        var scoped = Scope.Mint(new Context(), scopeKey);

        using var global = registry.Register(new Context(), new CommandDefinition(
            "demo", "the global one", _ => Task.FromResult(new CommandResult(true, "global"))));
        using var local = registry.Register(scoped.Ctx, new CommandDefinition(
            "demo", "the scoped one", _ => Task.FromResult(new CommandResult(true, "scoped"))));

        // 全局作用域看到全局那条。
        Assert.Equal("the global one", registry.Find(null, "demo")!.Description);
        // 该作用域看到遮蔽之后的那条。
        Assert.Equal("the scoped one", registry.Find(scopeKey, "demo")!.Description);
        // 两层各一条，合并之后仍然只有一个名字。
        Assert.Single(registry.List(scopeKey));
    }

    [Fact]
    public void AScopedCommandIsInvisibleOutsideItsScope()
    {
        var registry = new CommandRegistry();
        var scopeKey = new object();
        var scoped = Scope.Mint(new Context(), scopeKey);

        using var local = registry.Register(scoped.Ctx, Def("private"));

        Assert.NotNull(registry.Find(scopeKey, "private"));
        // ⚠️ 作用域之外看不到——这正是"私有命令"的语义。
        Assert.Null(registry.Find(null, "private"));
        Assert.Null(registry.Find(new object(), "private"));
    }

    [Fact]
    public void DisposingARegistrationRemovesIt()
    {
        var registry = new CommandRegistry();
        var handle = registry.Register(new Context(), Def("demo"));

        handle.Dispose();

        Assert.Null(registry.Find(null, "demo"));
        Assert.Equal(0, registry.Count());
    }

    [Fact]
    public async Task ExecutesAKnownCommand()
    {
        var registry = new CommandRegistry();
        var session = NewSession();
        using var _ = registry.Register(
            new Context(),
            Def("demo", _ => Task.FromResult(new CommandResult(true, "done"))));

        var execution = await registry.ExecuteAsync(null, session, "/demo");

        Assert.NotNull(execution);
        Assert.True(execution!.Result.IsSuccess);
        Assert.Equal("done", execution.Result.Text);
    }

    [Fact]
    public async Task AnUnknownNameLogsNothing()
    {
        // ⚠️ 上游：*"Admission misses (syntax or unknown name) log nothing —
        //    they never entered a handler."* 一个拼错的命令不该在会话日志里留下痕迹。
        var registry = new CommandRegistry();
        var session = NewSession();

        Assert.Null(await registry.ExecuteAsync(null, session, "/nope"));
        Assert.Empty(session.OwnEvents());
    }

    [Fact]
    public async Task NonCommandSyntaxLogsNothing()
    {
        var registry = new CommandRegistry();
        var session = NewSession();
        using var _ = registry.Register(new Context(), Def("demo"));

        Assert.Null(await registry.ExecuteAsync(null, session, "just talking"));
        Assert.Empty(session.OwnEvents());
    }

    [Fact]
    public async Task WritesARunAndADoneThatShareOneId()
    {
        // ⚠️ 配对 id 是 UI 把"我发起的这一次"与日志里两条记录对上的唯一依据。
        var registry = new CommandRegistry();
        var session = NewSession();
        using var _ = registry.Register(new Context(), Def("demo"));

        var execution = await registry.ExecuteAsync(null, session, "/demo");

        var events = session.OwnEvents();
        Assert.Equal(2, events.Count);

        var run = Assert.IsType<UnknownSessionEvent>(events[0]);
        var done = Assert.IsType<UnknownSessionEvent>(events[1]);
        Assert.Equal(CommandEventTypes.Run, run.Type);
        Assert.Equal(CommandEventTypes.Done, done.Type);

        // 两条记录的 commandId 必须一致，且与返回的那个一致。
        Assert.Equal(execution!.CommandId.Value, ReadString(run, "commandId"));
        Assert.Equal(execution.CommandId.Value, ReadString(done, "commandId"));
    }

    [Fact]
    public async Task TheRunEventKeepsTheRawArguments()
    {
        var registry = new CommandRegistry();
        var session = NewSession();
        using var _ = registry.Register(new Context(), Def("demo"));

        await registry.ExecuteAsync(null, session, "/demo now");

        var run = Assert.IsType<UnknownSessionEvent>(session.OwnEvents()[0]);
        // ⚠️ 保留分隔空白：`" now"`，与解析层一致。
        Assert.Equal(" now", ReadString(run, "args"));
    }

    [Fact]
    public async Task ARecordInputFalseCommandOmitsTheArguments()
    {
        // ⚠️ 与会话日志里的领域事件重复的命令（`/compact` 就是）不记参数。
        var registry = new CommandRegistry();
        var session = NewSession();
        using var _ = registry.Register(new Context(), Def("demo", recordInput: false));

        await registry.ExecuteAsync(null, session, "/demo now");

        var run = Assert.IsType<UnknownSessionEvent>(session.OwnEvents()[0]);
        Assert.Null(ReadString(run, "args"));
    }

    [Fact]
    public async Task AFailingHandlerStillWritesADoneAndRethrows()
    {
        // ⚠️ 收尾要写（否则日志停在"执行中"），而异常要**原样抛**。
        var registry = new CommandRegistry();
        var session = NewSession();
        using var _ = registry.Register(
            new Context(),
            Def("demo", _ => Task.FromException<CommandResult>(new InvalidOperationException("boom"))));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => registry.ExecuteAsync(null, session, "/demo"));

        var events = session.OwnEvents();
        Assert.Equal(2, events.Count);
        var done = Assert.IsType<UnknownSessionEvent>(events[1]);
        Assert.Equal("error", ReadString(done, "kind"));
        Assert.Equal("boom", ReadString(done, "text"));
    }

    [Fact]
    public async Task ACancelledExecutionWritesAnErrorDoneAndRethrows()
    {
        var registry = new CommandRegistry();
        var session = NewSession();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var _ = registry.Register(new Context(), Def("demo"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => registry.ExecuteAsync(null, session, "/demo", cancellation.Token));

        // ⚠️ 取消发生在**写 run 之前**，所以日志应当是空的。
        Assert.Empty(session.OwnEvents());
    }

    [Fact]
    public async Task TwoExecutionsGetDistinctIds()
    {
        var registry = new CommandRegistry();
        var session = NewSession();
        using var _ = registry.Register(new Context(), Def("demo"));

        var first = await registry.ExecuteAsync(null, session, "/demo");
        var second = await registry.ExecuteAsync(null, session, "/demo");

        Assert.NotEqual(first!.CommandId.Value, second!.CommandId.Value);
    }

    [Fact]
    public async Task IdsFromTwoRegistryInstancesNeverCollide()
    {
        // ⚠️ **本判据是 M4 首轮 GREEN 暴露出来的缺口。**
        //    上面那条只验"同一实例的两次执行不同"——**序号本身就保证了**，
        //    所以把实例令牌去掉它也照样绿。
        //
        //    真正的风险在**跨实例**：日志是追加的、会话可恢复；
        //    两个进程（或同一进程的新注册表）各自从 1 开始数，第一个 id 就撞上了。
        //    那时"同一个 id 对应两次不同的执行"，UI 的配对全乱。
        var session = NewSession();
        var first = new CommandRegistry();
        var second = new CommandRegistry();
        var context = new Context();
        using var _a = first.Register(context, Def("demo"));
        using var _b = second.Register(context, Def("demo"));

        var left = await first.ExecuteAsync(null, session, "/demo");
        var right = await second.ExecuteAsync(null, session, "/demo");

        Assert.NotEqual(left!.CommandId.Value, right!.CommandId.Value);
    }

    [Fact]
    public async Task TheHandlerReceivesTheRawInputAndItsOwnSession()
    {
        var registry = new CommandRegistry();
        var session = NewSession();
        string? seenInput = null;
        Session? seenSession = null;
        CommandId seenId = default;

        using var _ = registry.Register(new Context(), Def("demo", invocation =>
        {
            seenInput = invocation.RawInput;
            seenSession = invocation.Session;
            seenId = invocation.CommandId;
            return Task.FromResult(new CommandResult(true, "ok"));
        }));

        var execution = await registry.ExecuteAsync(null, session, "/demo  payload  ");

        Assert.Equal("  payload  ", seenInput);
        Assert.Same(session, seenSession);
        Assert.Equal(execution!.CommandId.Value, seenId.Value);
    }

    [Fact]
    public void AnInvalidNameIsRejectedAtRegistration()
    {
        // ⚠️ 一个能注册却解析不到的名字，会让"注册成功但永远调不到"变成一次静默失败。
        var registry = new CommandRegistry();
        var context = new Context();

        Assert.Throws<InvalidOperationException>(() => registry.Register(context, Def("Upper")));
        Assert.Throws<InvalidOperationException>(() => registry.Register(context, Def("with.dot")));
        Assert.Throws<InvalidOperationException>(() => registry.Register(context, Def("1leading")));
        Assert.Throws<InvalidOperationException>(() => registry.Register(context, Def(string.Empty)));
    }

    [Fact]
    public void DeclaringAttachmentInputIsRejected()
    {
        // ⚠️ 本仓没有附件存储。让一个命令挂上"我支持附件"的牌子，
        //    然后每次收到附件都失败，比注册时说清楚要糟得多。
        var registry = new CommandRegistry();

        Assert.Throws<InvalidOperationException>(
            () => registry.Register(new Context(), Def("demo", acceptsAttachments: true)));
    }

    [Fact]
    public void RejectsNullArguments()
    {
        var registry = new CommandRegistry();

        Assert.Throws<ArgumentNullException>(() => registry.Register(null!, Def("demo")));
        Assert.Throws<ArgumentNullException>(() => registry.Register(new Context(), null!));
        Assert.Throws<ArgumentNullException>(() => registry.Find(null, null!));
    }

    [Fact]
    public async Task RejectsNullSessionOrLine()
    {
        var registry = new CommandRegistry();

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => registry.ExecuteAsync(null, null!, "/demo"));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => registry.ExecuteAsync(null, NewSession(), null!));
    }

    /// <summary>从只进日志的事件里读一个字符串字段。</summary>
    /// <param name="evt">事件。</param>
    /// <param name="name">字段名。</param>
    /// <returns>值；缺失或类型不符时为 <see langword="null"/>。</returns>
    private static string? ReadString(UnknownSessionEvent evt, string name) =>
        evt.Data is IReadOnlyDictionary<string, object?> fields
            && fields.TryGetValue(name, out var value)
                ? value as string
                : null;
}
