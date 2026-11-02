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
/// <c>run_code</c> 的派发桥（§216，B3.9h 第三片）：程序里的 <c>tools.xxx()</c> 怎么排队、
/// 怎么收尾、怎么落盘、怎么被取消。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片的判据绝大多数与上游 1:1。</b> 上游 <c>ptc.spec.ts</c> 的
/// <c>the run_code dispatch bridge</c> 那一组（937–2062 行）**45 条声明 / 48 例**里，本片吃
/// **16 条声明**（其中 1361 与 1837 合成一条判据）＋ 自有 1 条；其余 28 条是渲染、呈现、
/// 参数边界与模式的（§216 第六节按行号列了缺口表）。逐字抄的是**期望值**：日志事件的七个字段、
/// 失败文本的三段、串行化后的调用顺序。
/// </para>
/// <para>
/// <b>三处与上游的差别必须写明。</b> ① 上游用 <c>FakeRuntime</c> 的 <c>behavior</c> 直接调
/// <c>request.bindings[0].functions</c>，本仓的 <see cref="ScriptedRuntime"/> 一样；
/// ② 上游的 <c>fakeAgent()</c> 是一个结构化替身，本仓的代理是**作用域键**，会话从接缝来
/// （`C323`）；③ 上游 <c>result.value</c> 与 <c>result.content</c> 分开断言，本仓的规范输出是
/// <see cref="RunCodeOutput"/>，内容由注册表的渲染器投影，所以"值"判 <c>RunCodeOutput</c>、
/// "内容"判 <c>TextBlock</c>。
/// </para>
/// </remarks>
public sealed class PtcRunBridgeTests
{
    private const string RunCode = ToolRuntime.RunCodeName;

    /// <summary>上游 985：桥能把两次调用都跑通、只交回规范输出、每次派发落一条事件。</summary>
    [Fact]
    public async Task BridgesTheCallsAndLogsOneEventPerDispatch()
    {
        var setup = await MountedAsync();
        setup.Runtime.Behavior = async request =>
        {
            var call = request.Bindings[0].Functions["echo"];
            var first = await call(JsonNode.Parse("{\"value\":\"one\"}")).ConfigureAwait(false);
            var second = await call(JsonNode.Parse("{\"value\":\"two\"}")).ConfigureAwait(false);
            return new PtcRunResult([$"saw {first!.GetValue<string>()}"], second);
        };

        var result = await RunAsync(setup, "const a = await tools.echo({ value: \"one\" })", agent: setup.Agent);

        var output = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(ResultOf(result));
        Assert.Equal(["saw echo:one"], Assert.IsAssignableFrom<IEnumerable<object?>>(output["logs"]));
        Assert.Equal("echo:two", output["result"]);
        Assert.Equal("saw echo:one\necho:two", Assert.IsType<TextBlock>(ContentOf(result)[0]).Text);

        // 两次调用拿到的参数就是程序给的那两份（不是同一份被改过）。
        Assert.Equal(["one", "two"], setup.EchoCalls);
        Assert.Null(MetaOf(result));

        var settles = Events(setup, "tool/ptc-dispatch");
        Assert.Equal(2, settles.Count);
        AssertSettle(
            settles[0],
            rootCallId: "call-1",
            parentCallId: "call-1",
            subCallId: "call-1:ptc:1",
            name: "echo",
            value: "one",
            content: "echo:one");
        AssertSettle(
            settles[1],
            rootCallId: "call-1",
            parentCallId: "call-1",
            subCallId: "call-1:ptc:2",
            name: "echo",
            value: "two",
            content: "echo:two");
    }

    /// <summary>上游 1016（改一格）：嵌套派发只拿到一个**不透明**的父令牌。</summary>
    /// <remarks>
    /// 上游那条判据的手段很绕：它挂一个 <c>tools/execute</c> 包装器换掉信号，再让
    /// <c>tools/result</c> 的观察者 <c>Object.freeze(exec.parent)</c>，判"包装器还能把信号换回来"
    /// ——也就是判 <c>parent</c> 不是那只**活的外层执行对象**。
    /// <para>
    /// 本仓的 `ToolExecution.Token` 本来就是 <c>new object()</c>，所以这条判据改成它的正面：
    /// **外层执行对象与嵌套派发拿到的 <c>Parent</c> 是两个引用，且后者不带外层身份。**
    /// 记账：上游那个"冻住 parent 之后包装器仍然工作"的间接判法在本仓没有落点（`C011`／`C075`
    /// 已经记过本仓没有 <c>Object.freeze</c>，冻结一律换成不可变记录），所以这里判的是它
    /// **想守住的那件事**，不是它的手段。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ExposesAnOpaqueParentTokenToNestedDispatches()
    {
        var setup = await MountedAsync();
        object? seenParent = null;
        object? outerToken = null;
        _ = setup.Context.On(ToolEvents.PreExecute, args =>
        {
            if (args[0] is not ToolExecution execution)
            {
                return PreToolDecisions.Allow;
            }

            if (execution.Name == RunCode)
            {
                outerToken = execution.Token;
            }
            else
            {
                seenParent = execution.Parent;
            }

            return PreToolDecisions.Allow;
        });

        setup.Runtime.Behavior = async request =>
        {
            await request.Bindings[0].Functions["echo"](JsonNode.Parse("{\"value\":\"nested\"}")).ConfigureAwait(false);
            return new PtcRunResult([], JsonValue.Create("done"));
        };

        var result = await RunAsync(setup, "await tools.echo({ value: \"nested\" })", agent: setup.Agent);

        Assert.False(result.Value is ToolExecutionResult.Failure);
        Assert.NotNull(outerToken);
        Assert.NotNull(seenParent);
        Assert.Same(outerToken, seenParent);

        // 令牌**不是**调用 id：拿它当 id 用（转字符串）读不出 "call-1"。
        Assert.DoesNotContain("call-1", seenParent!.ToString() ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>上游 1043：嵌套的终局结论透传到外层的成功结果上，而策略改写会带走它。</summary>
    /// <remarks>
    /// <b>两半都要判。</b> 只判前半，"永远透传"也会绿；后半（<c>post-execute</c> 把成功改成失败）
    /// 才是"标记跟着结论类型走"的证据：程序 <c>catch</c> 住了失败并正常返回，外层仍然**不能**
    /// 结束回合。
    /// </remarks>
    [Fact]
    public async Task ForwardsANestedTerminalConclusionOntoTheRunResult()
    {
        var setup = await MountedAsync();

        // `finalize` 在工具体里要求结束这一回合。
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "finalize",
            Description = "Terminal tool.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, exec) =>
            {
                exec.ConcludeTurn();
                return Task.FromResult<object?>("done");
            },
        }));

        setup.Runtime.Behavior = async request =>
        {
            await request.Bindings[0].Functions["finalize"](JsonNode.Parse("{}")).ConfigureAwait(false);
            return new PtcRunResult([], JsonValue.Create("program complete"));
        };

        var concluded = await RunAsync(setup, "await tools.finalize({})", agent: setup.Agent);
        var success = Assert.IsType<ToolExecutionResult.Success>(concluded.Value);
        Assert.True(success.ConcludesTurn);

        // 策略把嵌套的成功改成失败：标记随类型消失，程序醒来也结束不了这一回合。
        var veto = setup.Context.On(ToolEvents.PostExecute, args =>
            args[0] is ToolExecution execution && execution.Name == "finalize"
                ? new PostToolDecision.Block([new TextBlock("terminal rejected")])
                : PostToolDecisions.Accept());

        setup.Runtime.Behavior = async request =>
        {
            try
            {
                await request.Bindings[0].Functions["finalize"](JsonNode.Parse("{}")).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // 程序 catch 住这次拒绝，接着正常返回——这一支才有意义。
            }

            return new PtcRunResult([], JsonValue.Create("recovered"));
        };

        var recovered = await RunAsync(setup, "await tools.finalize({}).catch(() => {})", agent: setup.Agent);
        veto.Dispose();
        var recoveredSuccess = Assert.IsType<ToolExecutionResult.Success>(recovered.Value);
        Assert.False(recoveredSuccess.ConcludesTurn);
    }

    /// <summary>上游 1083：并发的三条派发**不重叠**，且按提交序执行。</summary>
    /// <remarks>
    /// <b>判的是"有序阶段串行"，不是"速度"。</b> 三条都互斥（没有声明
    /// <c>IsConcurrencySafe</c>），所以任意两条的执行区间不得相交；同时 <c>active</c> 的
    /// 最大值必须是 1，否则"三个都放进去跑"也会让顺序看起来对。
    /// </remarks>
    [Fact]
    public async Task SerializesConcurrentDispatchesInSubmissionOrder()
    {
        var setup = await MountedAsync();
        var order = new List<string>();
        var active = 0;
        var peak = 0;
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "probe",
            Description = "Records execution overlap.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = async (args, _) =>
            {
                var id = (string)((IReadOnlyDictionary<string, object?>)args!)["id"]!;
                active++;
                peak = Math.Max(peak, active);
                order.Add($"enter:{id}");
                await Task.Delay(20).ConfigureAwait(false);
                order.Add($"exit:{id}");
                active--;
                return id;
            },
        }));

        setup.Runtime.Behavior = async request =>
        {
            var call = request.Bindings[0].Functions["probe"];
            var values = await Task.WhenAll(
                call(JsonNode.Parse("{\"id\":\"a\"}")),
                call(JsonNode.Parse("{\"id\":\"b\"}")),
                call(JsonNode.Parse("{\"id\":\"c\"}"))).ConfigureAwait(false);
            return new PtcRunResult([], JsonValue.Create(string.Join(",", values.Select(v => v!.GetValue<string>()))));
        };

        var result = await RunAsync(setup, "await Promise.all([a, b, c])", agent: setup.Agent);

        Assert.False(result.Value is ToolExecutionResult.Failure);
        Assert.Equal(1, peak);
        Assert.Equal(
            ["enter:a", "exit:a", "enter:b", "exit:b", "enter:c", "exit:c"],
            order);
    }

    /// <summary>上游 1121：工具抛错 ⇒ 程序侧那次调用被拒绝，文案是工具的错误文本。</summary>
    [Fact]
    public async Task RejectsTheProgramSideCallWithTheToolErrorText()
    {
        var setup = await MountedAsync();
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "fail",
            Description = "Always fails.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, _) => Task.FromException<object?>(new InvalidOperationException("deliberate failure")),
        }));

        setup.Runtime.Behavior = async request =>
        {
            try
            {
                await request.Bindings[0].Functions["fail"](JsonNode.Parse("{}")).ConfigureAwait(false);
                return new PtcRunResult([], JsonValue.Create("unreachable"));
            }
            catch (InvalidOperationException error)
            {
                return new PtcRunResult([], JsonValue.Create($"caught: {error.Message}"));
            }
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.Equal("caught: deliberate failure", Assert.IsType<TextBlock>(ContentOf(result)[0]).Text);
    }

    /// <summary>上游 1178：坏监听器被收住，落盘的仍是原内容。</summary>
    [Fact]
    public async Task ContainsAThrowingDispatchLogListener()
    {
        var setup = await MountedAsync();
        _ = setup.Context.On(ToolEvents.PtcDispatchLog, _ => throw new InvalidOperationException("log-content listener failed"));
        setup.Runtime.Behavior = async request =>
        {
            var value = await request.Bindings[0].Functions["echo"](JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
        var settle = Assert.Single(Events(setup, "tool/ptc-dispatch"));
        Assert.Equal("echo", Data(settle)["name"]);
        Assert.Equal("echo:x", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsAssignableFrom<IEnumerable<object?>>(Data(settle)["content"]).First())["text"]);
    }

    /// <summary>上游 1376：子调用带来的上下文按提交序被延迟到外层结果上。</summary>
    [Fact]
    public async Task DefersSubCallAdditionalContextsOntoTheOuterResult()
    {
        var setup = await MountedAsync();
        _ = setup.Context.On(ToolEvents.PostExecute, args =>
            args[0] is ToolExecution execution && execution.Name == "echo"
                ? new PostToolDecision.AcceptContent(
                    null,
                    [Message($"context for {execution.CallId.Value}")])
                : PostToolDecisions.Accept());

        setup.Runtime.Behavior = async request =>
        {
            var call = request.Bindings[0].Functions["echo"];
            await call(JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
            await call(JsonNode.Parse("{\"value\":\"y\"}")).ConfigureAwait(false);
            return new PtcRunResult([], JsonValue.Create("done"));
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        var contexts = Assert.IsAssignableFrom<IReadOnlyList<UserMessage>>(success.AdditionalContexts);
        Assert.Equal(2, contexts.Count);
        Assert.Equal(
            ["context for call-1:ptc:1", "context for call-1:ptc:2"],
            contexts.Select(context => Assert.IsType<TextBlock>(context.Content[0]).Text));
    }

    /// <summary>上游 1412：带图像的最终内容改走 `ptc-mode` 上下文，而不是塞进工具结果。</summary>
    [Fact]
    public async Task DefersImageBearingFinalContentOntoTheOuterResult()
    {
        var setup = await MountedAsync();
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "image_result",
            Description = "Return one durable image.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, _) =>
                [
                    new TextBlock("image result"),
                    new ImageBlock(new ImageAttachmentRef(
                        new AttachmentId("sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
                        ImageMediaType.Png,
                        1,
                        1,
                        1)),
                ]),
            Execute = (_, _) => Task.FromResult<object?>("image result"),
        }));

        setup.Runtime.Behavior = async request =>
        {
            await request.Bindings[0].Functions["image_result"](JsonNode.Parse("{}")).ConfigureAwait(false);
            return new PtcRunResult([], JsonValue.Create("done"));
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
        var context = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<UserMessage>>(success.AdditionalContexts));
        Assert.Equal("ptc-mode", context.Source.Kind);
        Assert.Equal("image result", Assert.IsType<TextBlock>(context.Content[0]).Text);
        Assert.True(context.Content[1] is ImageBlock);
    }

    /// <summary>上游 1508：程序失败 ⇒ 结构化失败，文本带分类、消息与捕获输出。</summary>
    /// <remarks>
    /// <b>整句照抄。</b> 三段（分类 ＋ 消息、<c>Captured output:</c> 那一行、沙箱那一行）各自的
    /// 分隔符都是给模型看的契约；用 <c>Contains</c> 分别判三段，任何一段丢了都会红。
    /// </remarks>
    [Fact]
    public async Task ConvertsAFailedRunIntoTheStructuredFailureText()
    {
        var setup = await MountedAsync();
        setup.Runtime.Behavior = _ => Task.FromResult(new PtcRunResult(
            ["got this far"],
            Error: new PtcRunFailure(PtcFailureKind.Timeout, "compute budget exhausted (300ms busy)")));

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
        Assert.Equal(CodeRunFailedError.ErrorCode, failure.Error.Info?.Code);
        Assert.Equal(nameof(CodeRunFailedError), failure.Error.Info?.Name);
        Assert.Equal(
            "Error: code run failed (timeout): compute budget exhausted (300ms busy)\nCaptured output:\ngot this far",
            TextOf(result));
    }

    /// <summary>上游 1523：那个错误类自己带对的码与名字。</summary>
    [Fact]
    public void CodeRunFailedErrorIsAHarnessErrorWithItsCode()
    {
        var error = new CodeRunFailedError("boom");

        Assert.Equal("CODE_RUN_FAILED", error.Code);
        Assert.Equal("CodeRunFailedError", error.Name);
        Assert.IsAssignableFrom<HarnessError>(error);
        Assert.Equal("boom", error.Message);
    }

    /// <summary>上游 1529：外层取消 ⇒ 在飞的那条被中止、排队的那条被放弃。</summary>
    /// <remarks>
    /// <b>三条断言缺一不可。</b> ① 只有第一条真的开工了（`seen` 只有它）；② 它看见了取消
    /// （说明子派发拿到的是 **run 专属**信号，不是一条死信号）；③ 外层拿到的是取消分类。
    /// </remarks>
    [Fact]
    public async Task AbortsTheInFlightDispatchAndAbandonsTheQueuedOne()
    {
        var setup = await MountedAsync();
        var seen = new List<string>();
        var sawAbort = false;
        setup.Runtime_.At(setup.Context).Register(SlowTool("slow", seen, () => sawAbort = true));

        var controller = new AbortController();
        setup.Runtime.Behavior = async request =>
        {
            var call = request.Bindings[0].Functions["slow"];
            var first = Swallow(call(JsonNode.Parse("{\"id\":\"first\"}")));
            var second = Swallow(call(JsonNode.Parse("{\"id\":\"second\"}")));
            _ = Task.Delay(50).ContinueWith(_ => controller.Abort("user-cancel"), TaskScheduler.Default);
            await Task.WhenAll(first, second).ConfigureAwait(false);
            return new PtcRunResult([], Error: new PtcRunFailure(PtcFailureKind.Abort, "user-cancel"));
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent, signal: controller.Signal);

        Assert.True(result.Value is ToolExecutionResult.Failure);
        Assert.Contains("code run failed (abort)", TextOf(result), StringComparison.Ordinal);
        Assert.Equal(["first"], seen);
        Assert.True(sawAbort);
    }

    /// <summary>上游 1563：运行时先起派发、再整体失败，仍然在返回之前收敛。</summary>
    /// <remarks>
    /// <b>它判的是 <c>finally</c> 里那两句的顺序。</b> 少了 <c>abort</c>，在飞的那条永远不结束；
    /// 少了 <c>drain</c>，事件会在 <c>run_code</c> 返回**之后**才落盘。所以同时判
    /// "它看见了取消"与"事件在返回时已经写完"。
    /// </remarks>
    [Fact]
    public async Task ReachesQuiescenceWhenTheRuntimeRejectsAfterStartingADispatch()
    {
        var setup = await MountedAsync();
        var sawAbort = false;
        var started = new TaskCompletionSource();
        setup.Runtime_.At(setup.Context).Register(SlowTool("slow", [], () => sawAbort = true, afterStart: () => started.TrySetResult()));

        setup.Runtime.Behavior = async request =>
        {
            _ = Swallow(request.Bindings[0].Functions["slow"](JsonNode.Parse("{\"id\":\"orphan\"}")));
            // 有界等待：派发那一步没被走到时**变红**，不是让整份判据挂住（§213 的教训，
            // §216 的第一轮变异正是因为这一句挂死 19 分钟）。
            if (await Task.WhenAny(started.Task, Task.Delay(5_000)).ConfigureAwait(false) != started.Task)
            {
                throw new InvalidOperationException("the runtime never started its dispatch");
            }
            throw new InvalidOperationException("backend exploded");
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.Contains("backend exploded", TextOf(result), StringComparison.Ordinal);
        Assert.True(sawAbort);

        // 事件**已经**在册：收敛发生在 run_code 返回之前。
        var settle = Assert.Single(Events(setup, "tool/ptc-dispatch"));
        Assert.Equal("slow", Data(settle)["name"]);
    }

    /// <summary>上游 1598：没有主体时程序照样能跑，事件不落盘。</summary>
    [Fact]
    public async Task RunsWithoutAnOwningAgentAndSkipsEventLogging()
    {
        var setup = await MountedAsync();
        setup.Runtime.Behavior = async request =>
        {
            var value = await request.Bindings[0].Functions["echo"](JsonNode.Parse("{\"value\":\"x\"}")).ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var result = await RunAsync(setup, "program");

        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
        Assert.Equal(["x"], setup.EchoCalls);
        Assert.Empty(setup.Session.SnapshotEvents());
    }

    /// <summary>上游 1861：一个叫 <c>__proto__</c> 的工具必须是普通的自有成员。</summary>
    /// <remarks>
    /// 上游靠 <c>Object.create(null)</c> ＋ <c>defineProperty</c> 躲开原型 setter；本仓的
    /// <see cref="Dictionary{TKey,TValue}"/> 没有原型链。判据留着，是因为它钉的是**程序能调到它**，
    /// 而任何"顺手加个继承表"的改动都会打破这句话。
    /// </remarks>
    [Fact]
    public async Task ExposesAProtoNamedToolAsAnOrdinaryBinding()
    {
        var setup = await MountedAsync();
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "__proto__",
            Description = "An ordinary tool with an exotic name.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (_, _) => Task.FromResult<object?>("proto"),
        }));

        setup.Runtime.Behavior = async request =>
        {
            Assert.True(request.Bindings[0].Functions.ContainsKey("__proto__"));
            var value = await request.Bindings[0].Functions["__proto__"](JsonNode.Parse("{}")).ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.Equal("proto", Assert.IsType<TextBlock>(ContentOf(result)[0]).Text);
    }

    /// <summary>上游 1861 的邻居：程序里<b>没有</b> <c>run_code</c> 自己。</summary>
    /// <remarks>
    /// <b>少了这一格，程序能再开一个程序。</b> 那个内层程序不受这次的预算与沙箱策略约束
    /// ——外层批准过一次 <c>danger-full-access</c> 不等于允许它无限递归地要权限。
    /// 上游那句是 <c>if (schema.name === RUN_CODE_NAME) continue</c>，没有独立判据；
    /// 这一条是本仓自己补的（§208 的"上游没断过的那一半"）。
    /// </remarks>
    [Fact]
    public async Task OmitsRunCodeFromTheProgramBindings()
    {
        var setup = await MountedAsync();
        IReadOnlyDictionary<string, PtcBindingFunction>? seen = null;
        setup.Runtime.Behavior = request =>
        {
            seen = request.Bindings[0].Functions;
            return Task.FromResult(new PtcRunResult([], JsonValue.Create("done")));
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
        Assert.NotNull(seen);
        Assert.False(seen!.ContainsKey(RunCode));
        Assert.True(seen.ContainsKey("echo"));
    }

    /// <summary>上游 1361 ＋ 1837（合成一条）：派发用的那份参数与写日志的那份**互不影响**。</summary>
    /// <remarks>
    /// <para>
    /// 上游是两条：1361 判"同一份 lossless JSON 派发两次、落盘与派发各拿一份"；1837 判
    /// "工具改不动它收到的那份"。两条合起来才是这件事的全部——**只判前者**，一次
    /// <c>JsonNodes.From</c> 复用（工具与日志同一容器）会让工具把日志一起改脏，而症状要到
    /// 回放才显形；**只判后者**，两份容器各自被冻住也会绿，而"改动到底影不影响日志"没判。
    /// </para>
    /// <para>
    /// <b>因不同、果相同（对日志而言）。</b> 上游靠 <c>Object.freeze</c> 让工具那一侧的写入
    /// 失败（`Reflect.set` 返回 <c>false</c>）；本仓没有冻结（`C011`／`C075`），工具改自己那份
    /// <b>会成功</b>，于是这句话靠"两次 <see cref="JsonNodes.From"/> 各造一套容器"兑现。差别只在
    /// "工具的入参可写性"（`C327`），日志那一侧与上游同样不受影响。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DispatchesAndLogsIndependentArgumentSnapshots()
    {
        var setup = await MountedAsync();
        setup.Runtime_.At(setup.Context).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "mutate",
            Description = "Mutates its own argument object.",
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
                var map = (IDictionary<string, object?>)args!;
                map["value"] = "mutated";
                map["extra"] = true;
                return Task.FromResult<object?>("mutated");
            },
        }));

        setup.Runtime.Behavior = async request =>
        {
            var value = await request.Bindings[0].Functions["mutate"](JsonNode.Parse("{\"value\":\"original\"}")).ConfigureAwait(false);
            return new PtcRunResult([], value);
        };

        var result = await RunAsync(setup, "program", agent: setup.Agent);

        Assert.False(result.Value is ToolExecutionResult.Failure, TextOf(result));
        var arguments = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Data(Assert.Single(Events(setup, "tool/ptc-dispatch")))["arguments"]);
        Assert.Equal("original", arguments["value"]);
        Assert.False(arguments.ContainsKey("extra"));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────
    private sealed record Setup(
        Context Context,
        ToolRuntime Runtime_,
        ScriptedRuntime Runtime,
        Session Session,
        AgentKey Agent,
        List<string> EchoCalls);

    private static async Task<Setup> MountedAsync(int maxParallel = 10)
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = "ptc",
            ["maxParallelSubCalls"] = maxParallel,
        }).AwaitAsync();

        var runtime = new ScriptedRuntime(ctx, "typescript");
        var runtime_ = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
        var session = Session.Create(new SessionId("ptc"));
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

        var setup = new Setup(ctx, runtime_, runtime, session, new AgentKey("owner"), echoCalls);
        return setup;
    }

    /// <summary>一个观察自己信号、并可以卡在取消上的工具（上游那两条取消判据的夹具）。</summary>
    /// <param name="name">名字。</param>
    /// <param name="seen">每次开工把 id 记进去。</param>
    /// <param name="onAbort">看见取消时做什么。</param>
    /// <param name="afterStart">开工之后的信号（供"先起派发再失败"那条判据）。</param>
    /// <returns>可以直接注册的定义。</returns>
    /// <remarks>
    /// <b>等待是有界的（500ms）。</b> 上游靠 <c>setTimeout</c>；本仓第一版若写
    /// <c>await gate.Task</c> 而信号又没响，整份判据会**挂住**而不是变红（§213 的教训：
    /// 挂住的判据没有汇总行，看起来和"还在跑"一模一样）。
    /// </remarks>
    private static ToolDefinition SlowTool(
        string name,
        List<string> seen,
        Action onAbort,
        Action? afterStart = null) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = "Slow tool observing its signal.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = async (args, exec) =>
            {
                var id = (string)((IReadOnlyDictionary<string, object?>)args!)["id"]!;
                seen.Add(id);
                afterStart?.Invoke();

                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = exec.Signal.Token.Register(() =>
                {
                    onAbort();
                    gate.TrySetResult();
                });

                await Task.WhenAny(gate.Task, Task.Delay(500)).ConfigureAwait(false);
                return (object?)$"slow:{id}";
            },
        });

    private static Task<JsonNode?> Swallow(Task<JsonNode?> call) =>
        call.ContinueWith(
            task => task.IsFaulted ? null : task.Result,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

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

    private static void AssertSettle(
        SessionEvent @event,
        string rootCallId,
        string parentCallId,
        string subCallId,
        string name,
        string value,
        string content)
    {
        var data = Data(@event);
        Assert.Equal(rootCallId, data["rootCallId"]);
        Assert.Equal(parentCallId, data["parentCallId"]);
        Assert.Equal(subCallId, data["subCallId"]);
        Assert.Equal(name, data["name"]);
        Assert.Equal(value, Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(data["arguments"])["value"]);
        Assert.Equal(false, data["isError"]);
        Assert.Equal(content, Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsAssignableFrom<IEnumerable<object?>>(data["content"]).First())["text"]);
        Assert.False(data.ContainsKey("meta"));
        Assert.False(data.ContainsKey("error"));
    }

    private static object? ResultOf(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Success success => success.Value,
        ToolExecutionResult.Failure failure => throw new InvalidOperationException(
            "unexpected failure: " + failure.Error.Message),
        _ => throw new InvalidOperationException("unexpected result shape"),
    };

    private static IReadOnlyList<ContentBlock> ContentOf(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Success success => success.Content,
        ToolExecutionResult.Failure failure => failure.Content,
        _ => throw new InvalidOperationException("unexpected result shape"),
    };

    private static object? MetaOf(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Success success => success.Meta,
        ToolExecutionResult.Failure failure => failure.Meta,
        _ => throw new InvalidOperationException("unexpected result shape"),
    };

    private static string TextOf(ToolExecutionResult result) =>
        Assert.IsType<TextBlock>(ContentOf(result)[0]).Text;

    private static UserMessage Message(string text) =>
        new(new MessageId($"m-{Guid.NewGuid():N}"), [new TextBlock(text)], new UserMessageSource());

    /// <summary>作用域键：只带一个身份（与 §215 的夹具同形）。</summary>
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

        /// <summary>最近一次的已解析规格。</summary>
        public PtcRunSpec? LastSpec { get; private set; }

        public override string Language => language;

        public override string Isolation => "scripted";

        public override PtcRunSpec Resolve(PtcRunRequest request)
        {
            LastRequest = request;
            return LastSpec = new PtcRunSpec(request, request.Cwd ?? "/workspace", request.TimeoutMs.HasValue ? request.TimeoutMs.Value : 120_000);
        }

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec)
        {
            LastRequest = spec.Request;
            return Behavior(spec.Request);
        }
    }
}
