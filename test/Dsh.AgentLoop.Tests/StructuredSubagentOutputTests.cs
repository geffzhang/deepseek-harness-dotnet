namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.Tools;
using PromptService = Dsh.SystemPrompt.SystemPrompt;

public sealed class StructuredSubagentOutputTests
{
    private const string Name = "structured_output";
    private static JsonObject Schema => JsonNode.Parse("""
        {"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}
        """)!.AsObject();
    private static Dictionary<string, object?> Answer => new() { ["answer"] = "hi" };

    [Fact]
    public async Task ModelSubmissionClosesOnlyItsOwnActivation()
    {
        await using var stack = await Stack.StartAsync();
        var parent = await stack.Create("parent");
        var options = Options("child").WithStructuredOutput(Schema);
        var activation = await new SubagentRuntime(stack.Ctx).StartLocalAsync(
            stack.Ctx, parent.Agent, options, Messages.CreateUserMessage([new TextBlock("answer")]));
        try
        {
            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            Assert.Equal("hi", Assert.IsType<JsonObject>(result.Structured)["answer"]!.GetValue<string>());
            var attachment = StructuredSubagentOutput.For(activation.Handle.Agent)!;
            Assert.False(attachment.AcceptsInput);
            Assert.Equal("hi", attachment.Captured!["answer"]!.GetValue<string>());
            Assert.Null(StructuredSubagentOutput.For(parent.Agent));
            Assert.Null(stack.Tools.Get(Name, parent.Agent));
        }
        finally
        {
            await activation.DisposeAsync();
        }
    }

    [Fact]
    public async Task CompletedTextWithoutRequiredStructuredCaptureBecomesError()
    {
        await using var stack = await Stack.StartAsync(submit: false);
        var parent = await stack.Create("parent");
        await using var activation = await new SubagentRuntime(stack.Ctx).StartLocalAsync(
            stack.Ctx, parent.Agent, Options("child").WithStructuredOutput(Schema),
            Messages.CreateUserMessage([new TextBlock("answer")]));
        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.Equal("plain answer", Assert.IsType<TextBlock>(Assert.Single(result.Output)).Text);
        Assert.Null(result.Structured);
        Assert.Equal(SubagentStopReason.Error, result.StopReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedSubmissionWaitsForExactTransportVerdict(bool veto)
    {
        await using var stack = await Stack.StartAsync();
        var child = await stack.Create("child", structured: true);
        var state = StructuredSubagentOutput.For(child.Agent)!;
        bool? stagedAccepts = null;
        bool? pendingAccepts = null;
        JsonObject? prematureCapture = null;
        var admissions = 0;
        Assert.True(state.TryAcceptInput(() => admissions++));
        _ = child.Agent.Ctx.On(ToolEvents.PostExecute, args =>
        {
            if (((ToolExecution)args[0]!).Name == Name)
            {
                stagedAccepts = state.AcceptsInput;
                state.TryAcceptInput(() => admissions++);
            }
            return PostToolDecisions.Accept();
        });
        _ = stack.Tools.At(child.Agent.Ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "transport",
            Description = "Run a nested tool",
            Parameters = new Dictionary<string, object?>(),
            Output = new ToolOutputSpec(new Dictionary<string, object?> { ["type"] = "boolean" }, (_, _) => []),
            Execute = async (_, run) =>
            {
                var inner = await stack.Tools.ExecuteAsync(Call(child.Agent, Name, Answer, run.Execution.Token));
                if (inner is not ToolExecutionResult.Success)
                {
                    throw new InvalidOperationException("nested submission failed");
                }
                // An unrelated result with the same call ID cannot commit the pending value.
                _ = await stack.Tools.ExecuteAsync(Call(child.Agent, "unrelated", Answer));
                pendingAccepts = state.AcceptsInput;
                state.TryAcceptInput(() => admissions++);
                prematureCapture = state.Captured;
                return veto ? throw new InvalidOperationException("transport failed") : true;
            },
        }));
        var outer = await stack.Tools.ExecuteAsync(Call(child.Agent, "transport", new Dictionary<string, object?>()));
        Assert.Equal(veto, outer is ToolExecutionResult.Failure);
        Assert.False(stagedAccepts);
        Assert.False(pendingAccepts);
        Assert.Null(prematureCapture);
        Assert.Equal(veto, state.AcceptsInput);
        Assert.Equal(1, admissions);
        Assert.Equal(veto, state.TryAcceptInput(() => admissions++));
        Assert.Equal(veto ? null : "hi", state.Captured?["answer"]?.GetValue<string>());
    }

    [Fact]
    public async Task SendMessageRefusesStagedAndCapturedInputBeforeChildDisposal()
    {
        await using var stack = await Stack.StartAsync();
        var parent = (await stack.Create("parent")).Agent;
        var runtime = new SubagentRuntime(stack.Ctx);
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = Options("child") with
        {
            ContinuationDescriptor = new(Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: "structured child"),
            Setup = AgentSetups.Sync((ctx, _) =>
            {
                ctx.On(ToolEvents.PostExecute, _ => HoldVerdictAsync());
                ctx.On(AgentEventNames.TurnStopping, _ =>
                {
                    stopping.TrySetResult();
                    return finish.Task;
                });
            }),
        };
        var activation = await runtime.StartLocalAsync(stack.Ctx, parent, options.WithStructuredOutput(Schema),
            Messages.CreateUserMessage([new TextBlock("submit")]));
        try
        {
            await staged.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var child = activation.Handle.Agent;
            var state = StructuredSubagentOutput.For(child)!;
            Assert.Null(state.Captured);
            await AssertRefused();
            release.TrySetResult();
            await stopping.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("hi", state.Captured!["answer"]!.GetValue<string>());
            await AssertRefused();
            Assert.False(child.Inbox.HasPending);
        }
        finally
        {
            release.TrySetResult();
            finish.TrySetResult();
            await activation.DisposeAsync();
        }

        async Task<object?> HoldVerdictAsync()
        {
            staged.TrySetResult();
            await release.Task;
            return PostToolDecisions.Accept();
        }

        async Task AssertRefused()
        {
            Assert.False(activation.IsClosing);
            var error = await Assert.ThrowsAsync<SubagentError>(() =>
                runtime.SendMessageAsync(parent, activation.ChildId, [new TextBlock("too late")]));
            Assert.Equal("INPUT_CLOSED", error.Code);
            var work = Assert.Throws<SubagentError>(() =>
            {
                using var unexpected = stack.Registry.SubagentLifecycle.BeginMaterialization(activation.Handle.Agent);
            });
            Assert.Equal("INPUT_CLOSED", work.Code);
        }
    }

    [Fact]
    public async Task InFlightInputRefusesStagingWithoutLockingDeliveryAndThrowingCallbackReleasesReservation()
    {
        await using var stack = await Stack.StartAsync();
        var child = (await stack.Create("child", structured: true)).Agent;
        var state = StructuredSubagentOutput.For(child)!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var delivery = Task.Run(() => state.TryAcceptInput(() =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException();
            throw new InvalidOperationException("delivery failure");
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var attempted = Task.Run(() => stack.Tools.ExecuteAsync(Call(child, Name, Answer)));
            Assert.True(await attempted.WaitAsync(TimeSpan.FromSeconds(3)) is ToolExecutionResult.Failure);
        }
        finally
        {
            release.Set();
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => delivery);
            Assert.Equal("delivery failure", failure.Message);
        }
        Assert.True(await stack.Tools.ExecuteAsync(Call(child, Name, Answer)) is ToolExecutionResult.Success);
    }

    [Fact]
    public async Task ValidationAndAuthoritativeFailurePermitRetryButSuccessDeniesLaterCalls()
    {
        await using var stack = await Stack.StartAsync();
        var child = await stack.Create("child", structured: true);
        var state = StructuredSubagentOutput.For(child.Agent)!;
        var invalid = await stack.Tools.ExecuteAsync(Call(child.Agent, Name, new Dictionary<string, object?>()));
        Assert.True(invalid is ToolExecutionResult.Failure { Error.Info.Code: "INVALID_ARGS" });
        Assert.True(state.AcceptsInput);
        var veto = child.Agent.Ctx.On(ToolEvents.PostExecute, _ => PostToolDecisions.Block([new TextBlock("veto")]));
        var rejected = await stack.Tools.ExecuteAsync(Call(child.Agent, Name, Answer));
        Assert.True(rejected is ToolExecutionResult.Failure);
        Assert.True(state.AcceptsInput);
        Assert.Null(state.Captured);
        await veto.DisposeAsync();
        var accepted = await stack.Tools.ExecuteAsync(Call(child.Agent, Name, Answer));
        Assert.True(accepted is ToolExecutionResult.Success { ConcludesTurn: true });
        Assert.False(state.AcceptsInput);
        var repeated = await stack.Tools.ExecuteAsync(Call(child.Agent, Name, Answer));
        Assert.True(repeated is ToolExecutionResult.Failure);
    }

    private static ToolExecutionInput Call(IAgent child, string name, object args, object? parent = null) =>
        new(new ToolCallId("same"), name, args, new AbortController().Signal, Agent: child, Parent: parent);

    [Fact]
    public async Task AcceptedInboxInputAndStartingDelegatedWorkPreventCapture()
    {
        await using var stack = await Stack.StartAsync();
        var child = (await stack.Create("child", structured: true)).Agent;
        var state = StructuredSubagentOutput.For(child)!;
        using (stack.Registry.SubagentLifecycle.BeginMaterialization(child))
        {
            var blocked = await stack.Tools.ExecuteAsync(Call(child, Name, Answer));
            Assert.True(blocked is ToolExecutionResult.Failure);
            Assert.True(state.AcceptsInput);
        }
        Assert.True(state.TryAcceptInput(() =>
            child.Send(Messages.CreateUserMessage([new TextBlock("still queued")]), InboxTarget.NextTurn, wakeup: false)));
        var refused = await stack.Tools.ExecuteAsync(Call(child, Name, Answer));
        Assert.True(refused is ToolExecutionResult.Failure);
        Assert.True(state.AcceptsInput);
        Assert.Null(state.Captured);
    }

    [Fact]
    public async Task MaterializationAfterEmptySnapshotInvalidatesTheStageCommit()
    {
        await using var stack = await Stack.StartAsync();
        var child = (await stack.Create("child", structured: true)).Agent;
        var state = StructuredSubagentOutput.For(child)!;
        var lifecycle = stack.Registry.SubagentLifecycle;
        var empty = lifecycle.CaptureDescendants(child);
        using (lifecycle.BeginMaterialization(child))
        {
            var call = Call(child, Name, Answer);
            var exec = new ToolExecution(call.CallId, call.CallId, Name, call.Arguments, call.Signal, child);
            Assert.False(lifecycle.TryStageStructuredOutput(empty.Version, state, 0, exec, new JsonObject()));
            Assert.True(state.AcceptsInput);
        }
        Assert.True(await stack.Tools.ExecuteAsync(Call(child, Name, Answer)) is ToolExecutionResult.Success);
    }

    [Fact]
    public async Task RejectingOneOfTwoStagedExecutionsWithSameCallIdDoesNotReopenInput()
    {
        await using var stack = await Stack.StartAsync();
        var child = (await stack.Create("child", structured: true)).Agent;
        var state = StructuredSubagentOutput.For(child)!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        _ = child.Ctx.On(ToolEvents.PostExecute, _ => VetoAsync());
        var first = stack.Tools.ExecuteAsync(Call(child, Name, Answer));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(await stack.Tools.ExecuteAsync(Call(child, Name, Answer)) is ToolExecutionResult.Failure);
            Assert.False(state.AcceptsInput);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.True(await first is ToolExecutionResult.Failure);
        Assert.True(state.AcceptsInput);

        async Task<object?> VetoAsync()
        {
            if (Interlocked.Increment(ref count) == 1)
            {
                entered.TrySetResult();
                await release.Task;
            }
            return PostToolDecisions.Block([new TextBlock("veto")]);
        }
    }

    private static CreateAgentOptions Options(string id) => new()
    {
        SessionId = new SessionId(id),
        AgentOptions = new AgentOptions { Provider = "mock", Model = "mock" },
    };

    private sealed record Stack(Context Ctx, AgentRegistry Registry, AgentLoop Loop, ToolRuntime Tools) : IAsyncDisposable
    {
        public static async Task<Stack> StartAsync(bool submit = true)
        {
            var ctx = new Context();
            await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
            await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
            var registry = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var prompt = new PromptService(ctx, new SystemPrompt.SystemPromptConfig());
            var tools = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: ToolPresentationMode.Native));
            var llm = new LlmRuntime(ctx);
            _ = llm.RegisterAdapter(["mock"], new SubmissionAdapter(submit));
            var loop = new AgentLoop(ctx, new AgentLoopConfig(), ctx.Get<SessionStore>(SessionStore.ServiceName)!,
                registry, ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!, llm, prompt);
            return new(ctx, registry, loop, tools);
        }

        public Task<AgentHandle> Create(string id, bool structured = false) =>
            Registry.CreateAsync(Ctx, structured ? Options(id).WithStructuredOutput(Schema) : Options(id));

        public async ValueTask DisposeAsync()
        {
            await Loop.DisposeAsync();
            await Ctx.Fiber.DisposeAsync();
        }
    }

    private sealed class SubmissionAdapter(bool submit) : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            // 子代理结算会 Followup 唤醒父代理（SubagentRuntime.NotifySettlement）。
            // 父代理没有 structured_output 工具，若也回放"提交工具调用"这条固定流，
            // 驱动器会在同一回合里不断重试同一个不存在的工具（实测 step 到 16537）。
            // 本夹具只关心子代理的提交，所以父代理给一条终止文本，让结算真的收口。
            if (string.Equals(options.SessionId, "parent", StringComparison.Ordinal))
            {
                yield return new BlockStartChunk(0, "text");
                yield return new TextDeltaChunk(0, "parent settled");
                yield return new BlockEndChunk(0, new TextBlock("parent settled"));
                yield return new FinishChunk(StopFinish.Instance);
                yield break;
            }

            if (!submit)
            {
                yield return new BlockStartChunk(0, "text");
                yield return new TextDeltaChunk(0, "plain answer");
                yield return new BlockEndChunk(0, new TextBlock("plain answer"));
                yield return new FinishChunk(StopFinish.Instance);
                yield break;
            }

            const string json = """{"answer":"hi"}""";
            var id = new ToolCallId("model");
            yield return new BlockStartChunk(0, "tool-call");
            yield return new ToolCallDeltaChunk(0, id, Name, json);
            yield return new BlockEndChunk(0, new ToolCallBlock(id, Name, json));
            yield return new FinishChunk(ToolCallsFinish.Instance);
            await Task.CompletedTask;
        }
    }
}
