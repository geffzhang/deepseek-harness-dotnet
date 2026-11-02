namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// `run_code` 里一次嵌套派发的**派发前决定**（§218）：策略层说"拒"、说"取消"、或者干脆抛错时，
/// 程序那一侧到底看见什么，日志那一侧又留下什么。
/// </summary>
/// <remarks>
/// <para>
/// <b>五条判据全部 1:1 抄上游 <c>ptc.spec.ts</c>：</b>
/// <c>keeps each concurrent run bound to its own immutable schema snapshot</c>（938）、
/// <c>a throwing tools/pre-execute listener settles the sub-call without post-execute</c>（1193）、
/// <c>a tools/pre-execute deny reaches the program as a binding rejection</c>（1224）、
/// <c>an uncaught tools/pre-execute deny fails the program without changing the inner error identity</c>
/// （1280）、<c>maps a PTC pre-execute cancellation to the canonical binding rejection</c>（1315）。
/// 期望值一律抄**字面量**：拒绝理由是整句 <c>not on my watch</c>、取消文案是整句
/// <c>tool call aborted before dispatch</c>、错误身份是 <c>AutoReviewDeniedError</c> /
/// <c>AUTO_REVIEW_DENIED</c> / <c>AbortError</c> / <c>ABORTED_BEFORE_DISPATCH</c>。
/// </para>
/// <para>
/// <b>这一片顺手补了桥漏掉的一格。</b> 上游 <c>ToolExecutionInput.schema</c> 是"PTC 内层派发
/// 的绑定期声明、永不落盘"；§216 移植桥时没带，于是 938 与 1224 两条判据在最关键的观察面上
/// 无从落笔。补它只改了三个落点：<see cref="ToolExecutionInput"/>、<see cref="ToolExecution"/>
/// 的转发、以及桥里那一句 <c>Schema: schema</c>。**判据先于实现写不出来这件事本身，就是缺口。**
/// </para>
/// <para>
/// <b>上游那两处 <c>Object.isFrozen</c> 在本仓没有落点</b>（`C011`／`C075`：没有冻结，一律换成
/// 不可变记录）。它想守住的是"监听器读到的声明之后改不动"，本仓由两件事兑现：
/// <see cref="ToolSchema"/> 是 <c>sealed record</c>（换不掉字段），
/// <c>Schemas()</c> 投影时把参数树**detach** 一份（<c>JsonValues.Snapshot</c>）。
/// 后者正好是第一条判据的观察面，所以"冻结"这件事在这里是**可判的**。
/// </para>
/// </remarks>
public sealed class RunCodePreExecuteTests
{
    private const string RunCode = ToolRuntime.RunCodeName;

    /// <summary>上游 938：两条并发运行各自绑定**自己那一份**声明快照。</summary>
    /// <remarks>
    /// <para>
    /// <b>判的是"绑定时刻"，不是"派发时刻"。</b> 夹具先让第一条运行开跑（绑定已完成、派发还没发），
    /// 立刻换掉工具的描述与参数，再让第二条运行跑完；最后放开第一条。于是
    /// <c>seen</c> 的顺序是**倒的**：先看见替换后的那一份（第二条），再看见原始那一份（第一条）。
    /// 一个"派发时才读注册表"的实现会让两条都读到替换后的值，这正是上游要钉的反面。
    /// </para>
    /// <para>
    /// <b>参数树那一格更硬。</b> 两条运行拿到的 <c>Parameters</c> 里，内层那个
    /// <c>description</c> 必须是 <c>original value</c>——只判外层描述，一个"描述跟着快照、
    /// 参数跟着注册表"的半吊子实现照样绿。
    /// </para>
    /// </remarks>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task KeepsEachConcurrentRunBoundToItsOwnImmutableSchemaSnapshot()
    {
        var setup = await MountedAsync();

        var description = "original description";
        var parameters = ParameterSchema("original value");
        var definition = DefineTool.Create(new DefineToolOptions
        {
            Name = "probe",
            Description = description,

            // 作者面这里只给属性表（`DefineTool` 会把它编译成一个隐式开放的对象根）；
            // 真正被投影出去的是下面 `EmitSchema` 每次重算的那一份——所以给个占位就够。
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, _) => Task.FromResult<object?>("done"),
        }) with
        {
            // 上游用的是两个 getter（`get description()` / `get parameters()`）：每次投影重算。
            // 本仓的落点是 `EmitSchema`（`C317`），这里刻意让闭包读外面的变量。
            EmitSchema = () => new ToolSchema("probe", description, parameters),
        };
        setup.Runtime_.At(setup.Context).Register(definition);

        var seen = new List<ToolSchema>();
        _ = setup.Context.On(ToolEvents.PreExecute, args =>
        {
            if (args[0] is ToolExecution execution && execution.Name == "probe")
            {
                // 内层派发**必须**带声明；模型直呼（外层 run_code）不带。
                Assert.NotNull(execution.Schema);
                seen.Add(execution.Schema);
            }

            return PreToolDecisions.Allow;
        });

        var firstBound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Runtime.Behavior = async request =>
        {
            if (request.Program == "first")
            {
                firstBound.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }

            var value = await request.Bindings[0].Functions["probe"](
                JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var first = RunAsync(setup, "first", agent: setup.Agent, callId: "call-first");
        try
        {
            await Within(firstBound.Task, "the first run's binding");

            description = "replacement description";
            parameters = ParameterSchema("replacement value");

            var second = await RunAsync(setup, "second", agent: setup.Agent, callId: "call-second");
            Assert.False(second.Value is ToolExecutionResult.Failure, TextOf(second));
        }
        finally
        {
            releaseFirst.TrySetResult();
        }

        var firstResult = await first;
        Assert.False(firstResult.Value is ToolExecutionResult.Failure, TextOf(firstResult));

        Assert.Equal(
            ["replacement description", "original description"],
            seen.Select(schema => schema.Description));

        // 第二条拿到替换后的参数树，第一条仍是它绑定时那一份。
        Assert.Equal("replacement value", InnerDescription(seen[0]));
        Assert.Equal("original value", InnerDescription(seen[1]));
    }

    /// <summary>自有一条：绑定的那一份和工具的声明**不共享容器**（改就地也动不了它）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这不是上游那条。</b> 上游 938 用的是"把变量重新赋值"（<c>parameters = {...}</c>），
    /// 它只证明"绑定在派发之前"；一个把声明**原对象**交出去的实现照样绿。上游真正挡住
    /// 就地改写的是 <c>Object.freeze</c>，而本仓没有冻结（`C011`／`C075`）——于是这件事
    /// 改由 <c>Schemas()</c> 投影时的 detach（<c>JsonValues.Snapshot</c>）兑现，也就需要一条
    /// 自己的判据：**就地改描述，已绑定的那次运行看不到**。
    /// </para>
    /// <para>
    /// 两条一起才有牙齿：只留前一条，<c>detach: false</c> 一路绿（§216 第五节记过的
    /// "语义等价不算覆盖"）；只留这一条，"派发时才读注册表"一路绿。
    /// </para>
    /// </remarks>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task KeepsTheBoundSnapshotDetachedFromTheToolDeclaration()
    {
        var setup = await MountedAsync();

        var parameters = ParameterSchema("original value");
        var definition = DefineTool.Create(new DefineToolOptions
        {
            Name = "probe",
            Description = "original description",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, _) => Task.FromResult<object?>("done"),
        }) with
        {
            EmitSchema = () => new ToolSchema("probe", "original description", parameters),
        };
        setup.Runtime_.At(setup.Context).Register(definition);

        var seen = new List<ToolSchema>();
        _ = setup.Context.On(ToolEvents.PreExecute, args =>
        {
            if (args[0] is ToolExecution execution && execution.Name == "probe")
            {
                seen.Add(execution.Schema!);
            }

            return PreToolDecisions.Allow;
        });

        var firstBound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Runtime.Behavior = async request =>
        {
            if (request.Program == "first")
            {
                firstBound.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }

            var value = await request.Bindings[0].Functions["probe"](
                JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var first = RunAsync(setup, "first", agent: setup.Agent, callId: "call-first");
        try
        {
            await Within(firstBound.Task, "the first run's binding");

            // 就地改：同一个容器，换掉内层那个描述。
            var properties = Assert.IsAssignableFrom<IDictionary<string, object?>>(parameters["properties"]);
            var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(properties["value"]);
            value["description"] = "mutated in place";

            var second = await RunAsync(setup, "second", agent: setup.Agent, callId: "call-second");
            Assert.False(second.Value is ToolExecutionResult.Failure, TextOf(second));
        }
        finally
        {
            releaseFirst.TrySetResult();
        }

        var firstResult = await first;
        Assert.False(firstResult.Value is ToolExecutionResult.Failure, TextOf(firstResult));

        Assert.Equal("mutated in place", InnerDescription(seen[0]));
        Assert.Equal("original value", InnerDescription(seen[1]));
    }

    /// <summary>上游 1193：`pre-execute` 监听器抛错 ⇒ 这条子调用照样结算，且**跳过** `post-execute`。</summary>
    /// <remarks>
    /// <b>三格缺一不可。</b> ① 程序拿到的是那句异常消息（说明失败真的回到了程序那一侧）；
    /// ② 工具体一次都没跑；③ `post-execute` 一次都没被问——瀑布自己抛的是**管线失败**，
    /// 不是派发结论，所以策略没有第二次机会去看它。
    /// </remarks>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task SettlesTheSubCallWhenAPreExecuteListenerThrows()
    {
        var setup = await MountedAsync();
        var postExecuted = new List<string>();
        _ = setup.Context.On(ToolEvents.PreExecute, args =>
        {
            if (args[0] is ToolExecution execution && execution.Name == "echo")
            {
                throw new InvalidOperationException("gate exploded");
            }

            return PreToolDecisions.Allow;
        });
        _ = setup.Context.On(ToolEvents.PostExecute, args =>
        {
            if (args[0] is ToolExecution execution && execution.Name == "echo")
            {
                postExecuted.Add(execution.Name);
            }

            return PostToolDecisions.Accept();
        });

        setup.Runtime.Behavior = async request =>
        {
            try
            {
                await request.Bindings[0].Functions["echo"](
                    JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
                return new PtcRunResult([], JsonValue.Create("resolved"));
            }
            catch (InvalidOperationException error)
            {
                return new PtcRunResult([], JsonValue.Create(error.Message));
            }
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.Equal("gate exploded", TextOf(result));
        Assert.Empty(setup.EchoCalls);
        Assert.Empty(postExecuted);

        var settle = Assert.Single(Events(setup, "tool/ptc-dispatch"));
        Assert.Equal("echo", Data(settle)["name"]);
        Assert.True(Assert.IsType<bool>(Data(settle)["isError"]));
    }

    /// <summary>上游 1224：`pre-execute` 的拒绝以**绑定拒绝**的形式回到程序，日志带原始错误身份。</summary>
    /// <remarks>
    /// <b>程序与日志拿到的不是同一样东西。</b> 程序拿到的是那句理由（一条被拒的 Promise）；
    /// 日志那一条带的是 <c>AutoReviewDeniedError</c> ／ <c>AUTO_REVIEW_DENIED</c> ／ 原样的
    /// <c>reason</c>（含前后空格与换行——它就是靠这个证明"字符串没被归一化"）。
    /// 同时这两个事件都**不得**带 <c>schema</c>／<c>description</c>／<c>parameters</c>：
    /// 声明是调用方的可见集，写进日志会让回放看到当时不存在的工具面。
    /// </remarks>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task DeliversAPreExecuteDenyAsABindingRejection()
    {
        var setup = await MountedAsync();
        var schemas = new List<ToolSchema>();
        var denial = new ToolErrorInfo("AutoReviewDeniedError", "AUTO_REVIEW_DENIED", " raw\nreason ");
        _ = setup.Context.On(ToolEvents.PreExecute, args =>
        {
            if (args[0] is ToolExecution execution && execution.Name == "echo")
            {
                schemas.Add(execution.Schema!);
                return PreToolDecisions.Deny("not on my watch", denial);
            }

            return PreToolDecisions.Allow;
        });

        setup.Runtime.Behavior = async request =>
        {
            try
            {
                await request.Bindings[0].Functions["echo"](
                    JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
                return new PtcRunResult([], JsonValue.Create("unreachable"));
            }
            catch (InvalidOperationException error)
            {
                return new PtcRunResult([], JsonValue.Create($"denied: {error.Message}"));
            }
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        // 策略层看到的是这条子调用**绑定时**那一份声明（参数是那个隐式开放的对象根）。
        var seen = Assert.Single(schemas);
        Assert.Equal("echo", seen.Name);
        Assert.True(
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(seen.Parameters["properties"])
                .ContainsKey("value"));

        Assert.Equal("denied: not on my watch", TextOf(result));
        Assert.Empty(setup.EchoCalls);

        var start = Assert.Single(Events(setup, "tool/ptc-dispatch-start"));
        Assert.Equal("echo", Data(start)["name"]);
        Assert.Equal(
            "x",
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Data(start)["arguments"])["value"]);

        var settle = Assert.Single(Events(setup, "tool/ptc-dispatch"));
        Assert.Equal("echo", Data(settle)["name"]);
        Assert.True(Assert.IsType<bool>(Data(settle)["isError"]));
        var info = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Data(settle)["error"]);
        Assert.Equal("AutoReviewDeniedError", info["name"]);
        Assert.Equal("AUTO_REVIEW_DENIED", info["code"]);
        Assert.Equal(" raw\nreason ", info["reason"]);

        foreach (var @event in new[] { start, settle })
        {
            var fields = Data(@event);
            Assert.False(fields.ContainsKey("description"));
            Assert.False(fields.ContainsKey("parameters"));
            Assert.False(fields.ContainsKey("schema"));
        }
    }

    /// <summary>上游 1280：程序不接这个拒绝 ⇒ 运行失败，但**外层的错误身份不是那个拒绝**。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条判的是"身份没被冒名顶替"。</b> 拒绝带着 <c>AUTO_REVIEW_DENIED</c>，而外层
    /// 失败的是**程序**（它自己没接住），所以外层 <c>info?.code</c> 不得等于那个码——
    /// 否则一次"策略拒绝"会被上层误会成"策略拒绝了这次 run_code"。
    /// </para>
    /// <para>
    /// 日志那一侧相反：它记的是**子调用**，身份原样保留。两处合起来才是完整的语义。
    /// </para>
    /// </remarks>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task FailsTheProgramOnAnUncaughtPreExecuteDeny()
    {
        var setup = await MountedAsync();
        var denial = new ToolErrorInfo("AutoReviewDeniedError", "AUTO_REVIEW_DENIED", "exact denial");
        _ = setup.Context.On(ToolEvents.PreExecute, args =>
            args[0] is ToolExecution execution && execution.Name == "echo"
                ? PreToolDecisions.Deny("not on my watch", denial)
                : PreToolDecisions.Allow);

        setup.Runtime.Behavior = async request =>
        {
            await request.Bindings[0].Functions["echo"](
                JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
            return new PtcRunResult([], JsonValue.Create("unreachable"));
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Contains("not on my watch", TextOf(result), StringComparison.Ordinal);
        Assert.NotEqual("AUTO_REVIEW_DENIED", failure.Error.Info?.Code);
        Assert.Empty(setup.EchoCalls);

        // 子调用那一条日志仍然带着原始身份。
        var settle = Assert.Single(Events(setup, "tool/ptc-dispatch"));
        var info = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Data(settle)["error"]);
        Assert.Equal("AutoReviewDeniedError", info["name"]);
        Assert.Equal("AUTO_REVIEW_DENIED", info["code"]);
        Assert.Equal("exact denial", info["reason"]);
    }

    /// <summary>上游 1315：`pre-execute` 的 **cancel** 走的是规范取消结局，不是一条策略拒绝。</summary>
    /// <remarks>
    /// 三处一起判：程序收到的是那句**固定文案**（不是策略给的理由，取消没有理由）、
    /// 工具体没跑、日志里的身份是 <c>AbortError</c> ＋ <c>ABORTED_BEFORE_DISPATCH</c>。
    /// 把 <c>Cancel</c> 折成 <c>Deny</c> 会让文案与身份两处同时变，这一条就红。
    /// </remarks>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task MapsAPreExecuteCancellationToTheCanonicalBindingRejection()
    {
        var setup = await MountedAsync();
        _ = setup.Context.On(ToolEvents.PreExecute, args =>
            args[0] is ToolExecution execution && execution.Name == "echo"
                ? PreToolDecisions.Cancel
                : PreToolDecisions.Allow);

        setup.Runtime.Behavior = async request =>
        {
            try
            {
                await request.Bindings[0].Functions["echo"](
                    JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
                return new PtcRunResult([], JsonValue.Create("unreachable"));
            }
            catch (InvalidOperationException error)
            {
                return new PtcRunResult([], JsonValue.Create(error.Message));
            }
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.Equal("tool call aborted before dispatch", TextOf(result));
        Assert.Empty(setup.EchoCalls);

        var settle = Assert.Single(Events(setup, "tool/ptc-dispatch"));
        Assert.Equal("echo", Data(settle)["name"]);
        Assert.True(Assert.IsType<bool>(Data(settle)["isError"]));
        var info = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Data(settle)["error"]);
        Assert.Equal(ToolOutcomes.AbortedName, info["name"]);
        Assert.Equal(ToolOutcomes.AbortedBeforeDispatchCode, info["code"]);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private sealed record Setup(
        Context Context,
        ToolRuntime Runtime_,
        ScriptedRuntime Runtime,
        Session Session,
        AgentKey Agent,
        List<string> EchoCalls);

    /// <summary>装一份 `mode: 'ptc'` 的注册表；会话、目录、一只会记账的 <c>echo</c> 都在。</summary>
    /// <returns>装配好的服务。</returns>
    private static async Task<Setup> MountedAsync()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = "ptc",
        }).AwaitAsync();

        var runtime = new ScriptedRuntime(ctx, "typescript");
        var runtime_ = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
        var session = Session.Create(new SessionId("ptc-pre-execute"));
        _ = ctx.Provide(ToolRuntime.AgentSessionServiceName, new RecordingSession(session));
        _ = ctx.Provide(ToolRuntime.WorkingDirectoryServiceName, new FixedDirectory("/workspace"));

        var echoCalls = new List<string>();
        runtime_.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "echo",
            Description = "Echo tool.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (args, _) =>
            {
                var value = (string)((IReadOnlyDictionary<string, object?>)args!)["value"]!;
                echoCalls.Add(value);
                return Task.FromResult<object?>($"echo:{value}");
            },
        }));

        return new Setup(ctx, runtime_, runtime, session, new AgentKey("owner"), echoCalls);
    }

    /// <summary>上游那条判据里那张参数树：外层一个对象根，内层一个带描述的字符串。</summary>
    /// <param name="inner">内层 <c>description</c> 的值。</param>
    /// <returns>新造的一份（每次调用都独立，好让"替换"真的是替换）。</returns>
    private static IReadOnlyDictionary<string, object?> ParameterSchema(string inner) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["description"] = inner,
                },
            },
        };

    private static object? InnerDescription(ToolSchema schema) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(schema.Parameters["properties"])["value"])["description"];

    /// <summary>有界等待：超时就**变红**，不是让整份判据挂住（§213 的教训）。</summary>
    /// <param name="task">在等的那个事件。</param>
    /// <param name="what">等的是什么（写进失败消息）。</param>
    /// <returns>那个事件。</returns>
    private static async Task Within(Task task, string what)
    {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != task)
        {
            throw new InvalidOperationException($"timed out waiting for {what}");
        }

        await task.ConfigureAwait(false);
    }

    private static Task<ToolExecutionResult> RunAsync(
        Setup setup,
        string code,
        object? agent = null,
        AbortSignal? signal = null,
        string callId = "call-1")
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = code,
            ["description"] = "Run the test program",
        };

        return setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId(callId),
            RunCode,
            arguments,
            signal ?? new AbortController().Signal,
            Agent: agent));
    }

    private static IReadOnlyList<SessionEvent> Events(Setup setup, string type) =>
        [.. setup.Session.SnapshotEvents().Where(@event => @event.Type == type)];

    private static IReadOnlyDictionary<string, object?> Data(SessionEvent @event) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsType<UnknownSessionEvent>(@event).Data);

    private static IReadOnlyList<ContentBlock> ContentOf(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Success success => success.Content,
        ToolExecutionResult.Failure failure => failure.Content,
        _ => throw new InvalidOperationException("unexpected result shape"),
    };

    private static string TextOf(ToolExecutionResult result) =>
        Assert.IsType<TextBlock>(ContentOf(result)[0]).Text;

    /// <summary>作用域键：只带一个身份（与 §215／§216 的夹具同形）。</summary>
    private sealed record AgentKey(string Id);

    /// <summary>会话接缝的替身：一个真会话，谁问都给这一份。</summary>
    private sealed class RecordingSession(Session session) : IAgentSessionSeam
    {
        public Session SessionOf(object agent) => session;
    }

    /// <summary>目录接缝的替身：一个固定目录（有代理的 <c>run_code</c> 必须问得到它）。</summary>
    private sealed class FixedDirectory(string directory) : IWorkingDirectorySeam
    {
        public Task<string> EnsureAsync(object agent, AbortSignal signal) => Task.FromResult(directory);
    }

    /// <summary>可编程的运行时：<c>Behavior</c> 决定这次程序做什么。</summary>
    private sealed class ScriptedRuntime(Context ctx, string language) : PtcRuntime(ctx)
    {
        /// <summary>这次运行的行为；省略等于"什么都不做、空日志"。</summary>
        public Func<PtcRunRequest, Task<PtcRunResult>> Behavior { get; set; } =
            _ => Task.FromResult(new PtcRunResult([]));

        /// <summary>最近一次的请求（"没派发"的唯一证据）。</summary>
        public PtcRunRequest? LastRequest { get; private set; }

        public override string Language => language;

        public override string Isolation => "scripted";

        public override PtcRunSpec Resolve(PtcRunRequest request)
        {
            LastRequest = request;
            return new PtcRunSpec(
                request,
                request.Cwd ?? "/workspace",
                request.TimeoutMs.HasValue ? request.TimeoutMs.Value : 120_000);
        }

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec)
        {
            LastRequest = spec.Request;
            return Behavior(spec.Request);
        }
    }
}
