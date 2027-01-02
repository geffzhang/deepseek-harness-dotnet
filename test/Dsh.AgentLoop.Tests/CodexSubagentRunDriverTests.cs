namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Client;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 外部 Codex provider 的真子进程端到端判据（上游
/// <c>packages/subagent/subagent-codex/tests/subagent-codex.spec.ts</c> 的 keyless real-subprocess 族）。
/// </summary>
/// <remarks>
/// <b>每一条都起真 OS 子进程</b>：脚本化 Codex app-server（Node 22 原生类型剥离直跑）经真 stdio
/// 与 <see cref="CodexSubagentRunDriver"/> 说话。initialize/initialized 握手、瞬时线程、回合驱动、
/// 五类无人值守审批、输出相位选择、失败分类、取消回滚与三级拆卸全部走生产路径。无需模型与密钥。
/// </remarks>
public sealed class CodexSubagentRunDriverTests
{
    private static readonly string Fixture = Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "mock-codex-app-server.ts");

    [Fact]
    public async Task T3070DrivesARealSubprocessTurnEndToEndAndReapsOnDispose()
    {
        Assert.True(File.Exists(Fixture), $"missing Codex app-server fixture: {Fixture}");
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string> { ["MOCK_TEXT"] = "hello from real codex child" }, errors.Add);

        var run = await CodexSubagentRunDriver.StartAsync(spec);
        Assert.False(string.IsNullOrEmpty(run.Id.Value));

        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Null(result.Diagnostic);
        Assert.Equal("hello from real codex child", TextOf(result.Output));

        await run.DisposeAsync();
        Assert.Empty(errors);
    }

    [Fact]
    public async Task T3071ForwardsHandshakeThreadTurnCwdAndExplicitEnvWithoutAmbientLeak()
    {
        using var dir = TempDir.Create();
        var initFile = Path.Combine(dir.Path, "init.json");
        var threadFile = Path.Combine(dir.Path, "thread.json");
        var turnFile = Path.Combine(dir.Path, "turn.json");
        var ambientName = "DSH_CODEX_AMBIENT_SECRET_1193";
        var oldAmbient = Environment.GetEnvironmentVariable(ambientName);
        Environment.SetEnvironmentVariable(ambientName, "must-not-leak");
        try
        {
            var env = new Dictionary<string, string>
            {
                ["MOCK_ECHO_INIT"] = initFile,
                ["MOCK_ECHO_THREAD"] = threadFile,
                ["MOCK_ECHO_TURN"] = turnFile,
                ["MOCK_ECHO_CWD"] = "1",
                ["MOCK_ECHO_ENV"] = ambientName + ",DSH_CODEX_CHILD_EXPLICIT_KEY",
                ["DSH_CODEX_CHILD_EXPLICIT_KEY"] = "explicit-value",
            };
            var spec = Spec(dir.Path, env, model: "gpt-test-model");
            var run = await CodexSubagentRunDriver.StartAsync(spec);
            var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
            await run.DisposeAsync();

            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            var text = TextOf(result.Output);
            Assert.Equal(dir.Path.Replace('\\', '/'), text.Split('\n')[0].Replace('\\', '/'));
            Assert.Equal(dir.Path.Replace('\\', '/'), text.Split('\n')[1].Replace('\\', '/'));
            Assert.Contains(ambientName + "=<" + ambientName + " unset>", text);
            Assert.Contains("DSH_CODEX_CHILD_EXPLICIT_KEY=explicit-value", text);
            Assert.DoesNotContain("must-not-leak", text);

            var init = JsonNode.Parse(File.ReadAllText(initFile))!.AsObject();
            Assert.Equal("deepseek-harness", init["clientInfo"]!["name"]!.GetValue<string>());
            Assert.False(init["capabilities"]!["experimentalApi"]!.GetValue<bool>());
            Assert.False(init["capabilities"]!["requestAttestation"]!.GetValue<bool>());

            var thread = JsonNode.Parse(File.ReadAllText(threadFile))!.AsObject();
            Assert.Equal(dir.Path, thread["cwd"]!.GetValue<string>());
            Assert.True(thread["ephemeral"]!.GetValue<bool>());
            Assert.Equal("gpt-test-model", thread["model"]!.GetValue<string>());
            Assert.Equal("never", thread["approvalPolicy"]!.GetValue<string>());

            var turn = JsonNode.Parse(File.ReadAllText(turnFile))!.AsObject();
            Assert.Equal("thread-1", turn["threadId"]!.GetValue<string>());
            var input = turn["input"]!.AsArray();
            Assert.Single(input);
            Assert.Equal("text", input[0]!["type"]!.GetValue<string>());
            Assert.Equal("do a turn", input[0]!["text"]!.GetValue<string>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ambientName, oldAmbient);
        }
    }

    [Theory]
    [InlineData(CodexSubagentPermissionMode.Never, "never", null, null)]
    [InlineData(CodexSubagentPermissionMode.ApproveForMe, "on-request", "auto_review", "workspace-write")]
    [InlineData(CodexSubagentPermissionMode.DangerouslyBypassApprovalsAndSandbox, "never", null, "danger-full-access")]
    public void T3072PermissionModesMapToNativeThreadStartFields(
        CodexSubagentPermissionMode mode, string approval, string? reviewer, string? sandbox)
    {
        var fields = CodexSubagentOutcome.ThreadPermissionParams(mode);
        Assert.Equal(approval, fields["approvalPolicy"]!.GetValue<string>());
        Assert.Equal(reviewer, fields["approvalsReviewer"]?.GetValue<string>());
        Assert.Equal(sandbox, fields["sandbox"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("completed", null, "Completed", null)]
    [InlineData("failed", "contextWindowExceeded", "MaxTokens", "category: limit")]
    [InlineData("failed", "usageLimitExceeded", "Error", "category: limit")]
    [InlineData("failed", "serverOverloaded", "Error", "category: service")]
    [InlineData("failed", "cyberPolicy", "Error", "category: access-policy")]
    [InlineData("failed", "sandboxError", "Error", "request: sandbox execution; decision: failed")]
    [InlineData("interrupted", null, "Error", "category: unknown")]
    public async Task T3073TerminalTurnStatusAndErrorInfoMapToFixedSafeFacts(
        string stop, string? errorInfo, string expectedReason, string? expectedFact)
    {
        using var dir = TempDir.Create();
        var env = new Dictionary<string, string> { ["MOCK_STOP"] = stop };
        if (errorInfo is not null) env["MOCK_ERROR_INFO"] = errorInfo;

        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, env));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(Enum.Parse<SubagentStopReason>(expectedReason), result.StopReason);
        if (expectedFact is null)
        {
            Assert.Null(result.Diagnostic);
        }
        else
        {
            Assert.NotNull(result.Diagnostic);
            Assert.Contains("Product subagent failure (product: Codex; stage: turn;", result.Diagnostic);
            Assert.Contains(expectedFact, result.Diagnostic);
        }
    }

    [Fact]
    public async Task T3074ObjectFailureInfoMapsHttpStatusCodeToTransportCategory()
    {
        using var dir = TempDir.Create();
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_STOP"] = "failed",
            ["MOCK_HTTP_STATUS"] = "429",
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains("category: transport; HTTP status: 429", result.Diagnostic);
    }

    [Theory]
    [InlineData("final_answer", "final answer")]
    [InlineData("partial_answer", "final answer")]
    [InlineData("null", "final answer")]
    [InlineData("commentary", "")]
    public async Task T3075AgentMessagePhaseSelectsBestAnswerAndRejectsEmptyResult(string phase, string expected)
    {
        using var dir = TempDir.Create();
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_PHASE"] = phase,
            ["MOCK_TEXT"] = "final answer",
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(expected, TextOf(result.Output));
        if (phase == "commentary")
        {
            Assert.Equal(SubagentStopReason.Error, result.StopReason);
            Assert.Contains("category: invalid-result", result.Diagnostic);
        }
        else
        {
            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            Assert.Null(result.Diagnostic);
        }
    }

    [Fact]
    public async Task T3076UnattendedApprovalRequestsReceiveSafeDecisionsAndDiagnostics()
    {
        using var dir = TempDir.Create();
        var decisionFile = Path.Combine(dir.Path, "decisions.jsonl");
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_APPROVAL"] = "command,file,permissions,user_input,elicitation",
            ["MOCK_APPROVAL_DECISIONS"] = "cancel,decline",
            ["MOCK_ECHO_DECISION"] = decisionFile,
            ["MOCK_STOP"] = "failed",
            ["MOCK_ERROR_INFO"] = "badRequest",
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(15));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.NotNull(result.Diagnostic);
        // 上游 wire.collectDiagnostic() 只保留最近一次无人值守决策事实。
        Assert.Contains("Codex unattended decision (mode: never; request: MCP elicitation; decision: declined)", result.Diagnostic);

        var lines = File.ReadAllLines(decisionFile);
        Assert.Equal(5, lines.Length);
        Assert.Equal("cancel", JsonNode.Parse(lines[0])!.AsObject()["response"]!["decision"]!.GetValue<string>());
        Assert.Equal("cancel", JsonNode.Parse(lines[1])!.AsObject()["response"]!["decision"]!.GetValue<string>());
        var first = JsonNode.Parse(lines[0])!.AsObject();
        Assert.Equal("item/commandExecution/requestApproval", first["method"]!.GetValue<string>());
        Assert.Equal("cancel", first["response"]!["decision"]!.GetValue<string>());
        var elicitation = JsonNode.Parse(lines[4])!.AsObject();
        Assert.Equal("mcpServer/elicitation/request", elicitation["method"]!.GetValue<string>());
        Assert.Equal("decline", elicitation["response"]!["action"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("commandExecution", "command execution")]
    [InlineData("fileChange", "file change")]
    public async Task T3077DeclinedItemsProduceFixedSafeDiagnostic(string itemType, string label)
    {
        using var dir = TempDir.Create();
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_DECLINED_ITEM"] = itemType,
            ["MOCK_STOP"] = "failed",
            ["MOCK_ERROR_INFO"] = "badRequest",
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains(
            "Codex unattended decision (mode: never; request: " + label + "; decision: declined)",
            result.Diagnostic);
    }

    [Fact]
    public async Task T3078InitializeCrashRollsBackWithFixedStartupFacts()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var failure = await Assert.ThrowsAsync<CodexRunFailure>(
            () => CodexSubagentRunDriver.StartAsync(Spec(dir.Path,
                new Dictionary<string, string> { ["MOCK_CRASH_ON_INITIALIZE"] = "1" }, errors.Add)));

        Assert.Equal(CodexFailureStage.Initialize, failure.Stage);
        Assert.Equal(CodexFailureCategory.Unknown, failure.Category);
        Assert.Contains("exit code: 9", failure.Message);
        Assert.Single(errors);
    }

    [Fact]
    public async Task T3079ThreadStartCrashRollsBackWithThreadStartStage()
    {
        using var dir = TempDir.Create();
        var failure = await Assert.ThrowsAsync<CodexRunFailure>(
            () => CodexSubagentRunDriver.StartAsync(Spec(dir.Path,
                new Dictionary<string, string> { ["MOCK_CRASH_ON_THREAD"] = "1" })));

        Assert.Equal(CodexFailureStage.ThreadStart, failure.Stage);
        Assert.Contains("exit code: 13", failure.Message);
    }

    [Fact]
    public async Task T3080MissingThreadIdRollsBackBeforePublication()
    {
        using var dir = TempDir.Create();
        var failure = await Assert.ThrowsAsync<CodexRunFailure>(
            () => CodexSubagentRunDriver.StartAsync(Spec(dir.Path,
                new Dictionary<string, string> { ["MOCK_NO_THREAD_ID"] = "1" })));

        Assert.Equal(CodexFailureStage.ThreadStart, failure.Stage);
        Assert.Contains("Product subagent failure (product: Codex; stage: thread-start; category: unknown)", failure.Message);
    }

    [Fact]
    public async Task T3081PreCanceledSpecNeverSpawnsAChild()
    {
        using var dir = TempDir.Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CodexSubagentRunDriver.StartAsync(Spec(dir.Path, cancellation: cts.Token)));
    }

    [Fact]
    public async Task T3082CancellationDuringThreadStartGateRollsBackAndReapsChild()
    {
        using var dir = TempDir.Create();
        var ready = Path.Combine(dir.Path, "thread.ready");
        using var cts = new CancellationTokenSource();
        var pending = CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_NEWSESSION_READY"] = ready,
            ["MOCK_NEWSESSION_GO"] = Path.Combine(dir.Path, "thread.go"),
        }, cancellation: cts.Token));

        await WaitForFileAsync(ready);
        cts.Cancel();
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
    }

    [Fact]
    public async Task T3083CancellationDuringTurnGateAbortsAndSendsInterrupt()
    {
        using var dir = TempDir.Create();
        var hold = Path.Combine(dir.Path, "turn.hold");
        using var cts = new CancellationTokenSource();
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_PROMPT_HOLD"] = hold,
        }, cancellation: cts.Token));

        cts.Cancel();
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        File.WriteAllText(hold, "go");
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
    }

    [Fact]
    public async Task T3084NonCooperativeHangingChildIsForceTerminatedWithinBound()
    {
        using var dir = TempDir.Create();
        using var cts = new CancellationTokenSource();
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_HANG"] = "1",
            ["MOCK_IGNORE_CANCEL"] = "1",
            ["MOCK_IGNORE_EOF"] = "1",
        }, cancellation: cts.Token));

        cts.Cancel();
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
    }

    [Fact]
    public async Task T3085DisposeClosesWireAndReapsEofCooperativeChild()
    {
        using var dir = TempDir.Create();
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_HANG"] = "1",
        }));
        var settled = run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var result = await settled;

        // §1215 改判：上游 subprocessRunHandle 的 dispose 先 requestCancel 结算本地取消
        // （不假设孩子配合），仍在飞的结算由共享 fold 折叠为 aborted——与 ACP 侧
        // T3058 同一口径；不再等 wire 断开后的错误分类（Error）。
        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Null(result.Diagnostic);
    }

    [Fact]
    public async Task T3086CrashAfterChunkPreservesPartialOutputAndHidesStderr()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var run = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_CRASH_AFTER_CHUNK"] = "1",
            ["MOCK_STDERR"] = "RAW_STDERR_SECRET_1193",
        }, errors.Add));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Equal("mock codex answer", TextOf(result.Output));
        Assert.Contains("exit code: 19", result.Diagnostic);
        Assert.DoesNotContain("RAW_STDERR_SECRET_1193", result.Diagnostic);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task T3087ConcurrentChildrenKeepOutputsAndDiagnosticsIsolated()
    {
        using var dir = TempDir.Create();
        var first = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { ["MOCK_TEXT"] = "answer-one", ["MOCK_STOP"] = "failed", ["MOCK_ERROR_INFO"] = "badRequest" }));
        var second = await CodexSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { ["MOCK_TEXT"] = "answer-two" }));
        var results = await Task.WhenAll(first.Result.WaitAsync(TimeSpan.FromSeconds(10)), second.Result.WaitAsync(TimeSpan.FromSeconds(10)));
        await Task.WhenAll(first.DisposeAsync().AsTask(), second.DisposeAsync().AsTask());

        Assert.Equal("answer-one", TextOf(results[0].Output));
        Assert.Equal(SubagentStopReason.Error, results[0].StopReason);
        Assert.Contains("category: product-error", results[0].Diagnostic);
        Assert.Equal("answer-two", TextOf(results[1].Output));
        Assert.Equal(SubagentStopReason.Completed, results[1].StopReason);
        Assert.Null(results[1].Diagnostic);
    }

    [Fact]
    public void T3088ConfigValidationEnforcesProviderCommandAndTimerBounds()
    {
        Assert.Throws<ArgumentException>(() => new CodexSubagentConfig { ProviderName = " " }.Validate());
        Assert.Throws<ArgumentException>(() => new CodexSubagentConfig { Command = " " }.Validate());
        Assert.Throws<ArgumentException>(() => new CodexSubagentConfig { Model = "" }.Validate());
        Assert.Throws<ArgumentException>(() => new CodexSubagentConfig { DisposeGraceMs = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new CodexSubagentConfig { DisposeGraceMs = double.NaN }.Validate());
        Assert.Throws<ArgumentException>(() => new CodexSubagentConfig
        {
            DisposeEofGraceMs = CodexSubagentConfig.MaxTimerDelayMs + 1,
        }.Validate());
        Assert.Equal("codex", new CodexSubagentConfig().Validate().ProviderName);
        Assert.Equal("codex", new CodexSubagentConfig().Validate().Command);
        Assert.Equal(new[] { "app-server", "--stdio" }, new CodexSubagentConfig().Validate().Args);
    }

    [Fact]
    public async Task T3089InvalidCwdAndPreCanceledProviderProduceFixedStartupContract()
    {
        var warnings = new List<Exception>();
        var provider = new CodexSubagentProvider(new CodexSubagentConfig
        {
            Command = "node",
            Args = [Fixture],
        }, logWarn: warnings.Add);
        var invalid = await Assert.ThrowsAsync<CodexRunFailure>(
            () => provider.StartAsync(Request(Path.Combine(Path.GetTempPath(), "missing-codex-cwd-" + Guid.NewGuid().ToString("N")),
                [new TextBlock("do a turn")])));
        Assert.Equal(CodexFailureStage.Initialize, invalid.Stage);
        Assert.Single(warnings);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var dir = TempDir.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.StartAsync(Request(dir.Path, [new TextBlock("do a turn")], cts.Token)));
        Assert.Single(warnings);
    }

    [Fact]
    public async Task T3090ProviderDefaultStartWiresRealCodexSubprocess()
    {
        using var dir = TempDir.Create();
        var provider = new CodexSubagentProvider(new CodexSubagentConfig
        {
            Command = "node",
            Args = [Fixture],
            Env = new Dictionary<string, string> { ["MOCK_TEXT"] = "via codex provider" },
        });
        var run = await provider.StartAsync(Request(dir.Path, [new TextBlock("do a turn")]));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal("via codex provider", TextOf(result.Output));
        Assert.False(provider.Capabilities.SupportsAgentOptions);
        Assert.False(provider.Capabilities.SupportsAgentPreset);
        Assert.False(provider.Capabilities.SupportsOutputSchema);
        Assert.False(provider.Capabilities.SupportsDepthLimit);
        Assert.False(provider.InheritsParentContext);
    }

    [Fact]
    public void T3091PureOutcomeHelpersCoverFailureInfoAndClosedVocabularies()
    {
        var info = CodexSubagentOutcome.FailureInfo(new JsonObject
        {
            ["status"] = "failed",
            ["error"] = new JsonObject { ["codexErrorInfo"] = "contextWindowExceeded" },
        });
        Assert.Equal(CodexFailureCategory.Limit, info.Category);
        Assert.True(info.MaxTokens);

        Assert.Equal("decline", CodexSubagentOutcome.UnattendedDecision(new JsonObject()));
        Assert.Equal("cancel", CodexSubagentOutcome.UnattendedDecision(new JsonObject
        {
            ["availableDecisions"] = new JsonArray("cancel", "decline"),
        }));
        Assert.Throws<InvalidOperationException>(() => CodexSubagentOutcome.UnattendedDecision(new JsonObject
        {
            ["availableDecisions"] = new JsonArray("approve"),
        }));

        Assert.Equal(
            "Product subagent failure (product: Codex; stage: teardown; category: process; HTTP status: 502; exit code: 9; signal: SIGKILL)",
            CodexSubagentOutcome.FailureDiagnostic(
                CodexFailureStage.Teardown, CodexFailureCategory.ProcessExit, 502, 9, "SIGKILL"));
        Assert.Equal(
            "Codex unattended decision (mode: approve-for-me; request: command approval; decision: declined): reason",
            CodexSubagentOutcome.UnattendedDiagnostic(
                CodexSubagentPermissionMode.ApproveForMe, "command approval", "declined", "reason"));
    }

    [Fact]
    public void T3092TextTaskValidatesOnlyNonEmptyTextBlocks()
    {
        Assert.Equal(new[] { "a", "b" }, CodexSubagentRunDriver.TextTask([new TextBlock("a"), new TextBlock("b")]));
        Assert.Throws<ArgumentException>(() => CodexSubagentRunDriver.TextTask([]));
        Assert.Throws<ArgumentException>(() => CodexSubagentRunDriver.TextTask([new TextBlock("a"), new ReasoningBlock("b")]));
        Assert.Throws<ArgumentException>(() => CodexSubagentRunDriver.TextTask([new TextBlock("  ")]));
    }

    private static CodexRunSpec Spec(
        string cwd,
        Dictionary<string, string>? mockEnv = null,
        Action<Exception>? onError = null,
        CancellationToken cancellation = default,
        CodexSubagentPermissionMode mode = CodexSubagentPermissionMode.Never,
        string? model = null,
        double disposeEofGraceMs = 600)
    {
        var parent = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            parent[(string)entry.Key] = (string?)entry.Value;
        }
        var env = new Dictionary<string, string>(ScrubbedEnvironment.Scrub(parent), StringComparer.Ordinal);
        if (mockEnv is not null)
        {
            foreach (var (key, value) in mockEnv) env[key] = value;
        }
        return new CodexRunSpec(
            "node",
            [Fixture],
            cwd,
            model,
            mode,
            env,
            disposeEofGraceMs,
            800,
            onError is null ? null : (error, _) => onError(error),
            Request(cwd, [new TextBlock("do a turn")], cancellation));
    }

    private static ResolvedSubagentStartRequest Request(
        string cwd, IReadOnlyList<ContentBlock> prompt, CancellationToken cancellation = default) => new()
    {
        Parent = null!,
        Prompt = prompt,
        Cwd = cwd,
        CancellationToken = cancellation,
    };

    private static string TextOf(IReadOnlyList<ContentBlock> blocks) =>
        string.Concat(blocks.OfType<TextBlock>().Select(block => block.Text));

    private static async Task WaitForFileAsync(string path)
    {
        for (var attempt = 0; attempt < 400 && !File.Exists(path); attempt++)
        {
            await Task.Delay(10);
        }
        Assert.True(File.Exists(path), $"fixture never reached ready state: {path}");
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "dsh-codex-run-tests-" + Guid.NewGuid().ToString("N"));

        public static TempDir Create()
        {
            var dir = new TempDir();
            Directory.CreateDirectory(dir.Path);
            return dir;
        }

        public void Dispose()
        {
            for (var attempt = 0; attempt < 80 && Directory.Exists(Path); attempt++)
            {
                try
                {
                    Directory.Delete(Path, recursive: true);
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(50);
                }
            }
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
