namespace Dsh.AgentLoop.Tests;

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Client;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 外部 Claude Code provider 的真子进程端到端判据（上游
/// <c>packages/subagent/subagent-claude-code/tests/subagent-claude-code.spec.ts</c> 与
/// <c>real-product.spec.ts</c> 的 keyless real-CLI 族）。
/// </summary>
/// <remarks>
/// <b>每一条都起真 OS 子进程</b>：脚本化 Claude Code CLI（Node 22 原生类型剥离直跑）经真 stdio
/// stream-json 与 <see cref="ClaudeCodeSubagentRunDriver"/> 说话；T3113 另直接驱动本机真实
/// <c>claude</c> CLI 对本地 Messages SSE fixture 完成一次闭环。无需模型与密钥。
/// </remarks>
public sealed class ClaudeCodeSubagentRunDriverTests
{
    private static readonly string Fixture = Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "mock-claude-cli.ts");

    [Fact]
    public async Task T3093DrivesARealSubprocessTurnEndToEndAndReapsOnDispose()
    {
        Assert.True(File.Exists(Fixture), $"missing Claude Code CLI fixture: {Fixture}");
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string> { ["MOCK_TEXT"] = "hello from real claude child" }, errors.Add);

        var run = await ClaudeCodeSubagentRunDriver.StartAsync(spec);
        Assert.False(string.IsNullOrEmpty(run.Id.Value));

        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Null(result.Diagnostic);
        Assert.Equal("hello from real claude child", TextOf(result.Output));

        await run.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task T3094ForwardsCliArgsPromptCwdAndExplicitEnvWithoutAmbientLeak()
    {
        using var dir = TempDir.Create();
        var promptFile = Path.Combine(dir.Path, "prompt.jsonl");
        var argsFile = Path.Combine(dir.Path, "args.json");
        var ambientName = "DSH_CLAUDE_AMBIENT_SECRET_1194";
        var oldAmbient = Environment.GetEnvironmentVariable(ambientName);
        Environment.SetEnvironmentVariable(ambientName, "must-not-leak");
        try
        {
            var env = new Dictionary<string, string>
            {
                ["MOCK_ECHO_PROMPT"] = promptFile,
                ["MOCK_ECHO_ARGS"] = argsFile,
                ["MOCK_ECHO_CWD"] = "1",
                ["MOCK_ECHO_ENV"] = ambientName + ",DSH_CLAUDE_CHILD_EXPLICIT_KEY",
                ["DSH_CLAUDE_CHILD_EXPLICIT_KEY"] = "explicit-value",
            };
            var spec = Spec(dir.Path, env,
                mode: ClaudeCodeSubagentPermissionMode.Plan, model: "claude-test-model");
            var run = await ClaudeCodeSubagentRunDriver.StartAsync(spec);
            var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
            await run.DisposeAsync();

            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            var text = TextOf(result.Output);
            Assert.Equal(dir.Path.Replace('\\', '/'), text.Split('\n')[0].Replace('\\', '/'));
            Assert.Contains(ambientName + "=<" + ambientName + " unset>", text);
            Assert.Contains("DSH_CLAUDE_CHILD_EXPLICIT_KEY=explicit-value", text);
            Assert.DoesNotContain("must-not-leak", text);

            var args = JsonNode.Parse(File.ReadAllText(argsFile))!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
            Assert.Contains("-p", args);
            Assert.Contains("stream-json", args);
            Assert.Contains("--verbose", args);
            Assert.Contains("plan", args);
            Assert.Contains("AskUserQuestion,ExitPlanMode", args);
            Assert.Contains("claude-test-model", args);

            var prompt = JsonNode.Parse(File.ReadAllLines(promptFile)[0])!.AsObject();
            Assert.Equal("user", prompt["type"]!.GetValue<string>());
            Assert.Equal("user", prompt["message"]!["role"]!.GetValue<string>());
            Assert.Equal("do a turn", prompt["message"]!["content"]!.GetValue<string>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ambientName, oldAmbient);
        }
    }

    [Theory]
    [InlineData(ClaudeCodeSubagentPermissionMode.DontAsk, "dontAsk")]
    [InlineData(ClaudeCodeSubagentPermissionMode.AcceptEdits, "acceptEdits")]
    [InlineData(ClaudeCodeSubagentPermissionMode.Auto, "auto")]
    [InlineData(ClaudeCodeSubagentPermissionMode.Plan, "plan")]
    [InlineData(ClaudeCodeSubagentPermissionMode.BypassPermissions, "bypassPermissions")]
    public async Task T3095PermissionModesMapToNativeCliFlag(ClaudeCodeSubagentPermissionMode mode, string flag)
    {
        using var dir = TempDir.Create();
        var argsFile = Path.Combine(dir.Path, "args.json");
        var spec = Spec(dir.Path, new Dictionary<string, string> { ["MOCK_ECHO_ARGS"] = argsFile }, mode: mode);
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        var args = JsonNode.Parse(File.ReadAllText(argsFile))!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
        var index = Array.IndexOf(args, "--permission-mode");
        Assert.True(index >= 0 && index + 1 < args.Length && args[index + 1] == flag);
    }

    [Theory]
    [InlineData("error_max_turns", "category: limit")]
    [InlineData("error_max_budget_usd", "category: limit")]
    [InlineData("error_max_structured_output_retries", "category: limit")]
    [InlineData("error_during_execution", "category: product-error")]
    [InlineData("future_error_subtype", "category: unknown")]
    public async Task T3096ResultErrorSubtypesMapToFixedSafeCategories(string subtype, string expectedFact)
    {
        using var dir = TempDir.Create();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_RESULT_SUBTYPE"] = subtype,
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains("Product subagent failure (product: Claude Code; stage: query-run;", result.Diagnostic);
        Assert.Contains(expectedFact, result.Diagnostic);
        Assert.DoesNotContain("fixture failure", result.Diagnostic);
    }

    [Theory]
    [InlineData("1", "final text", "invalid-result")]
    [InlineData("0", "   ", "invalid-result")]
    public async Task T3097StrictSuccessRejectsIsErrorAndBlankResult(string isError, string text, string expectedFact)
    {
        using var dir = TempDir.Create();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_IS_ERROR"] = isError,
            ["MOCK_TEXT"] = text,
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains(expectedFact, result.Diagnostic);
    }

    [Fact]
    public async Task T3098StreamWithoutResultFailsClosedWithInvalidResult()
    {
        using var dir = TempDir.Create();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_NO_RESULT"] = "1",
            ["MOCK_NO_ASSISTANT"] = "1",
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains("category: invalid-result", result.Diagnostic);
    }

    [Fact]
    public async Task T3099PermissionDeniedProducesFixedDiagnosticWithoutToolDetails()
    {
        using var dir = TempDir.Create();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_PERMISSION_DENIED"] = "1",
            ["MOCK_RESULT_SUBTYPE"] = "error_max_turns",
        }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains("category: limit", result.Diagnostic);
        Assert.Contains(
            "Claude Code unattended decision (mode: dontAsk; request: tool permission; decision: denied): "
            + "Claude Code denied the request before an interactive prompt",
            result.Diagnostic);
        Assert.DoesNotContain("SECRET_TOKEN", result.Diagnostic);
        Assert.DoesNotContain("Bash", result.Diagnostic);
    }

    [Fact]
    public async Task T3100CrashOnInitRollsBackWithFixedStartupFacts()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var failure = await Assert.ThrowsAsync<ClaudeCodeRunFailure>(
            () => ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path,
                new Dictionary<string, string> { ["MOCK_CRASH_ON_INIT"] = "1" }, errors.Add)));

        Assert.Equal(ClaudeCodeFailureStage.QueryStart, failure.Facts.Stage);
        Assert.Equal(ClaudeCodeFailureCategory.Unknown, failure.Facts.Category);
        Assert.Contains("exit code: 9", failure.Message);
        Assert.Single(errors);
    }

    [Theory]
    [InlineData("MOCK_CRASH_AFTER_INIT", "11")]
    [InlineData("MOCK_CRASH_AFTER_ASSISTANT", "19")]
    public async Task T3101PostHandshakeCrashSettlesErrorWithProcessFacts(string flag, string exitCode)
    {
        using var dir = TempDir.Create();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { [flag] = "1" }));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains("stage: process; category: process; exit code: " + exitCode, result.Diagnostic);
    }

    [Fact]
    public async Task T3102PreCanceledSpecNeverSpawnsAChild()
    {
        using var dir = TempDir.Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var spawned = new List<ISdkRuntimeProcess>();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ClaudeCodeSubagentRunDriver.StartAsync(
                Spec(dir.Path, cancellation: cts.Token), new CapturingFactory(spawned)));
        Assert.Empty(spawned);
    }

    [Fact]
    public async Task T3103CancellationDuringInitGateRollsBackAndReapsChild()
    {
        using var dir = TempDir.Create();
        var hold = Path.Combine(dir.Path, "init.hold");
        using var cts = new CancellationTokenSource();
        var pending = ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { ["MOCK_INIT_HOLD"] = hold }, cancellation: cts.Token));

        await Task.Delay(300);
        cts.Cancel();
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        File.WriteAllText(hold, "go");
    }

    [Fact]
    public async Task T3104CancellationWhileWaitingForResultAbortsAndReapsChild()
    {
        using var dir = TempDir.Create();
        using var cts = new CancellationTokenSource();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { ["MOCK_HANG"] = "1", ["MOCK_IGNORE_EOF"] = "1" },
            cancellation: cts.Token));

        cts.Cancel();
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
    }

    [Fact]
    public async Task T3105NonCooperativeHangingChildIsForceTerminatedWithinBound()
    {
        using var dir = TempDir.Create();
        using var cts = new CancellationTokenSource();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { ["MOCK_HANG"] = "1", ["MOCK_IGNORE_EOF"] = "1" },
            cancellation: cts.Token));

        cts.Cancel();
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
    }

    [Fact]
    public async Task T3106EofFlushDuringDisposeStillSettlesResultWithoutEarlyClose()
    {
        using var dir = TempDir.Create();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_FLUSH_ON_EOF"] = "1",
            ["MOCK_IGNORE_EOF"] = "1",
            ["MOCK_TEXT"] = "flushed on stdin eof",
        }));
        var settled = run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var result = await settled;

        // §1215 改判：上游 subprocessRunHandle 的 dispose 先 requestCancel 结算本地取消，
        // 仍在飞的结算不再折叠为 Error。一次性任务在启动时即收到 stdin EOF，mock 的 flush
        // 与 dispose 的本地取消存在固有竞态（上游同样存在且不钉死）：flush 先落地 ⇒
        // Completed＋答案；本地取消先结算 ⇒ Aborted。不变量是**永不 Error**——拆卸阶梯
        // 不许早关 wire 把 flush 变成传输错误。
        Assert.True(
            result.StopReason is SubagentStopReason.Aborted or SubagentStopReason.Completed,
            $"expected aborted or completed, got {result.StopReason}");
        if (result.StopReason == SubagentStopReason.Completed)
        {
            Assert.Equal("flushed on stdin eof", TextOf(result.Output));
        }
        else
        {
            Assert.Null(result.Diagnostic);
        }
    }

    [Fact]
    public async Task T3107StderrNeverLeaksIntoModelVisibleDiagnostic()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var run = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_STDERR"] = "RAW_STDERR_SECRET_1194",
            ["MOCK_RESULT_SUBTYPE"] = "error_during_execution",
        }, errors.Add));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains("category: product-error", result.Diagnostic);
        Assert.DoesNotContain("RAW_STDERR_SECRET_1194", result.Diagnostic);
    }

    [Fact]
    public async Task T3108ConcurrentChildrenKeepOutputsAndDiagnosticsIsolated()
    {
        using var dir = TempDir.Create();
        var first = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { ["MOCK_TEXT"] = "answer-one", ["MOCK_RESULT_SUBTYPE"] = "error_max_turns" }));
        var second = await ClaudeCodeSubagentRunDriver.StartAsync(Spec(dir.Path,
            new Dictionary<string, string> { ["MOCK_TEXT"] = "answer-two" }));
        var results = await Task.WhenAll(first.Result.WaitAsync(TimeSpan.FromSeconds(10)), second.Result.WaitAsync(TimeSpan.FromSeconds(10)));
        await Task.WhenAll(first.DisposeAsync().AsTask(), second.DisposeAsync().AsTask());

        Assert.Equal(SubagentStopReason.Error, results[0].StopReason);
        Assert.Contains("category: limit", results[0].Diagnostic);
        Assert.Equal(SubagentStopReason.Completed, results[1].StopReason);
        Assert.Equal("answer-two", TextOf(results[1].Output));
        Assert.Null(results[1].Diagnostic);
    }

    [Fact]
    public void T3109ConfigValidationEnforcesModeAndTimerBounds()
    {
        Assert.Throws<ArgumentException>(() => new ClaudeCodeSubagentConfig { ProviderName = " " }.Validate());
        Assert.Throws<ArgumentException>(() => new ClaudeCodeSubagentConfig { Command = " " }.Validate());
        Assert.Throws<ArgumentException>(() => new ClaudeCodeSubagentConfig { Model = "" }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ClaudeCodeSubagentConfig
        {
            PermissionMode = (ClaudeCodeSubagentPermissionMode)99,
        }.Validate());
        Assert.Throws<ArgumentException>(() => new ClaudeCodeSubagentConfig { DisposeGraceMs = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new ClaudeCodeSubagentConfig { DisposeGraceMs = double.NaN }.Validate());
        Assert.Throws<ArgumentException>(() => new ClaudeCodeSubagentConfig
        {
            DisposeEofGraceMs = ClaudeCodeSubagentConfig.MaxTimerDelayMs + 1,
        }.Validate());
        Assert.Equal("claude-code", new ClaudeCodeSubagentConfig().Validate().ProviderName);
        Assert.Equal(ClaudeCodeSubagentPermissionMode.DontAsk, new ClaudeCodeSubagentConfig().Validate().PermissionMode);
    }

    [Fact]
    public async Task T3110InvalidCwdAndPreCanceledProviderProduceFixedStartupContract()
    {
        var warnings = new List<Exception>();
        var provider = new ClaudeCodeSubagentProvider(new ClaudeCodeSubagentConfig
        {
            Command = "node",
        }, logWarn: warnings.Add);
        var invalid = await Assert.ThrowsAsync<ClaudeCodeRunFailure>(
            () => provider.StartAsync(Request(Path.Combine(Path.GetTempPath(), "missing-claude-cwd-" + Guid.NewGuid().ToString("N")),
                [new TextBlock("do a turn")])));
        Assert.Equal(ClaudeCodeFailureStage.QueryStart, invalid.Facts.Stage);
        Assert.Single(warnings);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var dir = TempDir.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.StartAsync(Request(dir.Path, [new TextBlock("do a turn")], cts.Token)));
        Assert.Single(warnings);
    }

    [Fact]
    public async Task T3111ProviderDefaultStartWiresRealClaudeCliSubprocess()
    {
        using var dir = TempDir.Create();
        var provider = new ClaudeCodeSubagentProvider(new ClaudeCodeSubagentConfig
        {
            Command = "node",
            Args = [Fixture],
            Env = new Dictionary<string, string> { ["MOCK_TEXT"] = "via claude provider" },
        });
        var run = await provider.StartAsync(Request(dir.Path, [new TextBlock("do a turn")]));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal("via claude provider", TextOf(result.Output));
        Assert.False(provider.Capabilities.SupportsAgentOptions);
        Assert.False(provider.Capabilities.SupportsAgentPreset);
        Assert.False(provider.Capabilities.SupportsOutputSchema);
        Assert.False(provider.Capabilities.SupportsDepthLimit);
        Assert.False(provider.InheritsParentContext);
    }

    [Fact]
    public void T3112PureOutcomeHelpersCoverStrictSuccessAndClosedVocabularies()
    {
        Assert.Equal("ab", ClaudeCodeSubagentOutcome.TextTask([new TextBlock("a"), new TextBlock("b")]));
        Assert.Throws<ArgumentException>(() => ClaudeCodeSubagentOutcome.TextTask([]));
        Assert.Throws<ArgumentException>(() => ClaudeCodeSubagentOutcome.TextTask([new TextBlock("a"), new ReasoningBlock("b")]));
        Assert.Throws<ArgumentException>(() => ClaudeCodeSubagentOutcome.TextTask([new TextBlock("  ")]));

        Assert.Equal(
            "final",
            ClaudeCodeSubagentOutcome.SuccessfulResult(new JsonObject
            {
                ["subtype"] = "success", ["is_error"] = false, ["result"] = "final",
            }));
        Assert.Equal(ClaudeCodeFailureCategory.Limit, ClaudeCodeSubagentOutcome.SdkFailureCategory("error_max_turns"));
        Assert.Equal(ClaudeCodeFailureCategory.ProductError, ClaudeCodeSubagentOutcome.SdkFailureCategory("error_during_execution"));
        Assert.Equal(ClaudeCodeFailureCategory.Unknown, ClaudeCodeSubagentOutcome.SdkFailureCategory("future"));
        Assert.Throws<ClaudeCodeRunFailure>(() => ClaudeCodeSubagentOutcome.SuccessfulResult(new JsonObject
        {
            ["subtype"] = "success", ["is_error"] = true, ["result"] = "bad",
        }));

        Assert.Equal(
            "Product subagent failure (product: Claude Code; stage: teardown; category: unknown; exit code: 9; signal: SIGKILL)",
            ClaudeCodeSubagentOutcome.FailureDiagnostic(
                new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.Teardown, ClaudeCodeFailureCategory.Unknown, 9, "SIGKILL")));
        Assert.Equal(
            "Claude Code unattended decision (mode: auto; request: tool permission; decision: denied): reason",
            ClaudeCodeSubagentOutcome.UnattendedDiagnostic(
                ClaudeCodeSubagentPermissionMode.Auto, "tool permission", "denied", "reason"));
    }

    [Fact]
    public async Task T3113RealClaudeCliDrivesOneShotAgainstLocalMessagesFixture()
    {
        var bin = FindClaudeCli();
        if (bin is null)
        {
            Assert.Skip("no Claude Code CLI executable found on this machine");
        }
        // 真 Claude CLI 会短暂持有其配置目录下的辅助进程句柄，不强制同步删除临时目录。
        using var dir = TempDir.Create(cleanup: false);
        using var server = new MessagesSseServer("hello from local fixture");
        var env = new Dictionary<string, string>
        {
            ["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "",
            ["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot") ?? "",
            ["TEMP"] = Environment.GetEnvironmentVariable("TEMP") ?? "",
            ["TMP"] = Environment.GetEnvironmentVariable("TMP") ?? "",
            ["ANTHROPIC_API_KEY"] = "dsh-fake-key",
            ["ANTHROPIC_BASE_URL"] = server.BaseUrl,
            ["CLAUDE_CONFIG_DIR"] = dir.Path,
            ["HOME"] = dir.Path,
            ["XDG_CONFIG_HOME"] = dir.Path,
            ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
            ["CLAUDE_CODE_DISABLE_OFFICIAL_MARKETPLACE_AUTOINSTALL"] = "1",
            ["DISABLE_TELEMETRY"] = "1",
            ["DISABLE_ERROR_REPORTING"] = "1",
            ["HTTP_PROXY"] = "",
            ["HTTPS_PROXY"] = "",
            ["ALL_PROXY"] = "",
            ["NO_PROXY"] = "127.0.0.1,localhost",
        };
        var spec = new ClaudeRunSpec(
            bin, [], dir.Path, "fixture-model", ClaudeCodeSubagentPermissionMode.DontAsk,
            env, 600, 800, null, Request(dir.Path, [new TextBlock("say hello")]));

        var run = await ClaudeCodeSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(60));
        await run.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(
            result.StopReason == SubagentStopReason.Completed,
            $"reason={result.StopReason}, diag={result.Diagnostic}, requests={server.Requests}");
        Assert.Equal("hello from local fixture", TextOf(result.Output));
        Assert.True(server.Requests > 0);
    }

    private static string? FindClaudeCli()
    {
        var configured = Environment.GetEnvironmentVariable("DSH_CLAUDE_BIN");
        if (configured is not null && File.Exists(configured)) return configured;
        var known = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe");
        if (File.Exists(known)) return known;
        return null;
    }

    private static ClaudeRunSpec Spec(
        string cwd,
        Dictionary<string, string>? mockEnv = null,
        Action<Exception>? onError = null,
        CancellationToken cancellation = default,
        ClaudeCodeSubagentPermissionMode mode = ClaudeCodeSubagentPermissionMode.DontAsk,
        string? model = null)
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
        return new ClaudeRunSpec(
            "node",
            [Fixture],
            cwd,
            model,
            mode,
            env,
            600,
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

    private sealed class CapturingFactory(List<ISdkRuntimeProcess> processes) : ISdkRuntimeProcessFactory
    {
        public ISdkRuntimeProcess Spawn(SdkRuntimeLaunch launch)
        {
            var process = new SystemSdkRuntimeProcessFactory().Spawn(launch);
            processes.Add(process);
            return process;
        }
    }

    /// <summary>本机环回 Anthropic Messages SSE fixture（T3113 真 CLI 集成判据用）。</summary>
    private sealed class MessagesSseServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private readonly string _answer;
        private int _requests;

        public string BaseUrl => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        public int Requests => Volatile.Read(ref _requests);

        public MessagesSseServer(string answer)
        {
            _answer = answer;
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        private async Task ServeAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (SocketException) { return; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    // Content-Length 是字节数；必须按原始字节累积再一次性 UTF-8 解码，
                    // 否则请求体含非 ASCII 字符时字符数小于字节数，fixture 会永远等不到完整 body。
                    var received = new List<byte>();
                    var chunk = new byte[4096];
                    var headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        var read = await stream.ReadAsync(chunk, _cts.Token).ConfigureAwait(false);
                        if (read == 0) return;
                        received.AddRange(chunk.AsSpan(0, read).ToArray());
                        headerEnd = IndexOfHeaderEnd(received);
                    }
                    var headerText = Encoding.ASCII.GetString(received.ToArray(), 0, headerEnd);
                    var contentLength = 0;
                    foreach (var line in headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(line["Content-Length:".Length..].Trim(), out var length))
                        {
                            contentLength = length;
                        }
                    }
                    var bodyStart = headerEnd + 4;
                    while (received.Count - bodyStart < contentLength)
                    {
                        var read = await stream.ReadAsync(chunk, _cts.Token).ConfigureAwait(false);
                        if (read == 0) break;
                        received.AddRange(chunk.AsSpan(0, read).ToArray());
                    }
                    Interlocked.Increment(ref _requests);
                    var model = "fixture-model";
                    if (received.Count - bodyStart >= contentLength && contentLength > 0)
                    {
                        try
                        {
                            var body = JsonNode.Parse(Encoding.UTF8.GetString(received.ToArray(), bodyStart, contentLength));
                            if (body?["model"] is JsonValue value && value.TryGetValue<string>(out var asked))
                            {
                                model = asked;
                            }
                        }
                        catch (System.Text.Json.JsonException) { }
                    }
                    var sse = BuildSse(model, _answer);
                    var head = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n";
                    var bytes = Encoding.UTF8.GetBytes(head + sse);
                    await stream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // 环回 fixture 是观察通道，不把客户端断开冒泡成测试失败。
            }
        }

        private static int IndexOfHeaderEnd(List<byte> bytes)
        {
            for (var i = 0; i + 3 < bytes.Count; i++)
            {
                if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
                {
                    return i;
                }
            }
            return -1;
        }

        private static string BuildSse(string model, string answer)
        {
            var events = new (string Type, string Json)[]
            {
                ("message_start", "{\"type\":\"message_start\",\"message\":{\"id\":\"msg_dsh_fixture\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"" + model + "\",\"content\":[],\"stop_reason\":null,\"stop_sequence\":null,\"usage\":{\"input_tokens\":7,\"output_tokens\":0}}}"),
                ("content_block_start", "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}"),
                ("content_block_delta", "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"" + answer + "\"}}"),
                ("content_block_stop", "{\"type\":\"content_block_stop\",\"index\":0}"),
                ("message_delta", "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\",\"stop_sequence\":null},\"usage\":{\"output_tokens\":1}}"),
                ("message_stop", "{\"type\":\"message_stop\"}"),
            };
            var sb = new StringBuilder();
            foreach (var (type, json) in events)
            {
                sb.Append("event: ").Append(type).Append("\ndata: ").Append(json).Append("\n\n");
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch (SocketException) { }
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            _cts.Dispose();
        }
    }

    private sealed class TempDir(bool cleanup = true) : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "dsh-claude-run-tests-" + Guid.NewGuid().ToString("N"));

        public static TempDir Create(bool cleanup = true)
        {
            var dir = new TempDir(cleanup);
            Directory.CreateDirectory(dir.Path);
            return dir;
        }

        public void Dispose()
        {
            if (!cleanup) return;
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
