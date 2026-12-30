namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk.Client;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 外部 ACP provider 的真子进程端到端判据（上游
/// <c>packages/subagent/subagent-acp/tests/subagent-acp.spec.ts</c> 的 keyless real-subprocess 族）。
/// </summary>
/// <remarks>
/// <b>每一条都起真 OS 子进程</b>：脚本化 ACP agent（上游
/// <c>packages/subagent/subagent-acp/tests/mock-acp-server.ts</c> 的无依赖 NDJSON-RPC 版，
/// Node 22 原生类型剥离直跑）经真 stdio 与 <see cref="AcpSubagentRunDriver"/> 说话。
/// 握手、会话驱动、权限自动应答、输出折叠、终局映射、取消回滚与三级拆卸全部走生产路径。无需模型与密钥。
/// </remarks>
public sealed class AcpSubagentRunDriverTests
{
    private static readonly string Fixture = Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "mock-acp-server.ts");

    [Fact]
    public async Task T3045DrivesARealSubprocessTurnEndToEndAndReapsOnDispose()
    {
        Assert.True(File.Exists(Fixture), $"missing ACP agent fixture: {Fixture}");
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string> { ["MOCK_TEXT"] = "hello from real acp child" }, errors.Add);

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        Assert.False(string.IsNullOrEmpty(run.Id.Value));

        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Null(result.Diagnostic);
        Assert.Equal("hello from real acp child", TextOf(result.Output));

        await run.DisposeAsync();
        Assert.Empty(errors);
    }

    [Fact]
    public async Task T3046ForwardsHandshakeCwdPromptAndExplicitEnvWithoutAmbientLeak()
    {
        using var dir = TempDir.Create();
        var initFile = Path.Combine(dir.Path, "init.jsonl");
        var promptFile = Path.Combine(dir.Path, "prompt.jsonl");
        var ambientName = "DSH_ACP_AMBIENT_SECRET_1192";
        var oldAmbient = Environment.GetEnvironmentVariable(ambientName);
        Environment.SetEnvironmentVariable(ambientName, "must-not-leak");
        try
        {
            var env = new Dictionary<string, string>
            {
                ["MOCK_ECHO_INIT"] = initFile,
                ["MOCK_ECHO_PROMPT"] = promptFile,
                ["MOCK_ECHO_CWD"] = "1",
                ["MOCK_ECHO_ENV"] = ambientName + ",DSH_ACP_CHILD_EXPLICIT_KEY",
                ["DSH_ACP_CHILD_EXPLICIT_KEY"] = "explicit-child-value",
                ["MOCK_TEXT"] = "ignored",
            };
            var spec = Spec(dir.Path, env) with
            {
                Args = [Fixture, "--child-arg"],
                Request = Request(dir.Path, [new TextBlock("do a turn"), new ReasoningBlock("hidden")]),
            };

            var run = await AcpSubagentRunDriver.StartAsync(spec);
            var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
            await run.DisposeAsync();

            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            var text = TextOf(result.Output);
            var lines = text.Split('\n');
            Assert.Equal(dir.Path.Replace('\\', '/'), lines[0].Replace('\\', '/'));
            Assert.Equal(dir.Path.Replace('\\', '/'), lines[1].Replace('\\', '/'));
            Assert.Contains(ambientName + "=<" + ambientName + " unset>", text);
            Assert.DoesNotContain("must-not-leak", text);
            Assert.Contains("DSH_ACP_CHILD_EXPLICIT_KEY=explicit-child-value", text);
            Assert.Contains("explicit-child-value", text);

            var init = JsonNode.Parse(File.ReadAllLines(initFile).Single())!.AsObject();
            Assert.Equal(1, init["protocolVersion"]!.GetValue<int>());
            Assert.Empty(init["clientCapabilities"]!.AsObject());

            var prompt = JsonNode.Parse(File.ReadAllLines(promptFile).Single())!.AsObject();
            Assert.Equal("mock-session", prompt["sessionId"]!.GetValue<string>());
            Assert.Equal("do a turn", prompt["prompt"]!.AsArray()[0]!["text"]!.GetValue<string>());
            Assert.Single(prompt["prompt"]!.AsArray());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ambientName, oldAmbient);
        }
    }

    [Theory]
    [InlineData("end_turn", "Completed", null)]
    [InlineData("max_tokens", "MaxTokens", null)]
    [InlineData("refusal", "Refusal", null)]
    [InlineData("cancelled", "Aborted", null)]
    [InlineData("max_turn_requests", "Error", "Subagent failure (provider: ACP; stage: prompt; category: remote-limit; stop reason: max_turn_requests)")]
    [InlineData("future_stop", "Error", "Subagent failure (provider: ACP; stage: prompt; category: unknown; stop reason: unknown)")]
    public async Task T3047MapsAcpStopReasonsToSharedStopReasonsAndSafeDiagnostics(
        string stop, string expectedStop, string? expectedDiagnostic)
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_STOP"] = stop,
            ["MOCK_TEXT"] = "partial answer",
        });

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(Enum.Parse<SubagentStopReason>(expectedStop), result.StopReason);
        Assert.Equal(expectedDiagnostic, result.Diagnostic);
        Assert.Equal("partial answer", TextOf(result.Output));
    }

    [Fact]
    public async Task T3048ConsumesNonMessageUpdatesWithoutAccumulatingTheirText()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_THOUGHT"] = "1",
            ["MOCK_TEXT"] = "final answer only",
        });

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal("final answer only", TextOf(result.Output));
    }

    [Fact]
    public async Task T3049RejectPolicyDeniesPermissionAndKeepsFixedFactDiagnostic()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_PERMISSION"] = "1",
            ["MOCK_PERMISSION_IGNORE_DECISION"] = "1",
            ["MOCK_TOOL_KIND"] = "execute",
            ["MOCK_STOP"] = "max_tokens",
            ["MOCK_TEXT"] = "answer after denial",
        }) with { Permission = AcpSubagentPermissionPolicy.Reject };

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.MaxTokens, result.StopReason);
        Assert.Equal("answer after denial", TextOf(result.Output));
        Assert.Equal(
            "ACP unattended decision (policy: reject; request: execute; decision: denied)",
            result.Diagnostic);
    }

    [Theory]
    [InlineData("read", "read")]
    [InlineData("future_tool", "unknown")]
    public async Task T3050AllowPolicySelectsFirstAllowOptionAndNormalizesToolKind(
        string toolKind, string expectedRequest)
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_PERMISSION"] = "1",
            ["MOCK_PERMISSION_IGNORE_DECISION"] = "1",
            ["MOCK_TOOL_KIND"] = toolKind,
            ["MOCK_STOP"] = "max_tokens",
            ["MOCK_TEXT"] = "answer after allow",
        }) with { Permission = AcpSubagentPermissionPolicy.Allow };

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.MaxTokens, result.StopReason);
        Assert.Equal("answer after allow", TextOf(result.Output));
        Assert.Equal(
            "ACP unattended decision (policy: allow; request: " + expectedRequest + "; decision: allowed)",
            result.Diagnostic);
    }

    [Fact]
    public async Task T3051AllowPolicyWithNoAllowOptionFallsBackToCancelledDecision()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_PERMISSION"] = "1",
            ["MOCK_NO_ALLOW"] = "1",
            ["MOCK_TOOL_KIND"] = "delete",
        }) with { Permission = AcpSubagentPermissionPolicy.Allow };

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Equal(
            "ACP unattended decision (policy: allow; request: delete; decision: denied)",
            result.Diagnostic);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task T3052StartupProcessCrashRollsBackWithFixedProcessExitFacts()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_CRASH_ON_INITIALIZE"] = "1",
            ["MOCK_STDERR"] = "C:\\secret\\initialize.log",
        }, errors.Add);

        var failure = await Assert.ThrowsAsync<AcpRunFailure>(() => AcpSubagentRunDriver.StartAsync(spec));
        Assert.Equal(AcpFailureStage.Initialize, failure.Stage);
        Assert.Equal(AcpFailureCategory.ProcessExit, failure.Category);
        Assert.Equal(11, failure.ExitCode);
        Assert.Equal(
            "Subagent failure (provider: ACP; stage: initialize; category: process-exit; exit code: 11)",
            failure.Message);
        Assert.DoesNotContain("secret", failure.Message);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task T3053MalformedSessionNewRejectsStartupAndReapsChild()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_MISSING_SESSION_ID"] = "1",
        }, errors.Add);

        var failure = await Assert.ThrowsAsync<AcpRunFailure>(() => AcpSubagentRunDriver.StartAsync(spec));
        Assert.Equal(AcpFailureStage.NewSession, failure.Stage);
        Assert.Equal(AcpFailureCategory.Protocol, failure.Category);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task T3054PreCancelledRequestNeverSpawnsAChild()
    {
        using var dir = TempDir.Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, null, errors.Add, cts.Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => AcpSubagentRunDriver.StartAsync(spec));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task T3055CancelDuringSessionNewRollsBackAndReapsChild()
    {
        // Windows 下子进程 cwd 的目录句柄在强杀后可能仍滞留数百毫秒，不写临时目录作 cwd。
        var cwd = Path.GetFullPath(Path.GetTempPath());
        var suffix = Guid.NewGuid().ToString("N");
        var ready = Path.Combine(cwd, "dsh-acp-newsession-ready-" + suffix);
        var go = Path.Combine(cwd, "dsh-acp-newsession-go-" + suffix);
        using var cts = new CancellationTokenSource();
        try
        {
            var spec = Spec(cwd, new Dictionary<string, string>
            {
                ["MOCK_NEWSESSION_READY"] = ready,
                ["MOCK_NEWSESSION_GO"] = go,
            }, null, cts.Token);

            var start = AcpSubagentRunDriver.StartAsync(spec);
            await WaitForFileAsync(ready);
            await cts.CancelAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => start);
            File.WriteAllText(go, "released");
        }
        finally
        {
            if (File.Exists(ready)) File.Delete(ready);
            if (File.Exists(go)) File.Delete(go);
        }
    }

    [Fact]
    public async Task T3056CancellingACooperativePromptSettlesAbortedAndSendsSessionCancel()
    {
        // Windows 下 .NET Process.Start(WorkingDirectory=...) 的目录句柄会短暂滞留到宿主退出，
        // 这一条不写临时文件，直接用系统临时目录作子进程 cwd。
        var cwd = Path.GetFullPath(Path.GetTempPath());
        var ready = Path.Combine(Path.GetTempPath(), "dsh-acp-ready-" + Guid.NewGuid().ToString("N"));
        using var cts = new CancellationTokenSource();
        try
        {
            var spec = Spec(cwd, new Dictionary<string, string>
            {
                ["MOCK_HANG"] = "1",
                ["MOCK_READY_FILE"] = ready,
                ["MOCK_TEXT"] = "partial before cancel",
            }, null, cts.Token);

            var run = await AcpSubagentRunDriver.StartAsync(spec);
            await WaitForFileAsync(ready);
            await cts.CancelAsync();
            var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
            await run.DisposeAsync();

            Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
            Assert.Null(result.Diagnostic);
            Assert.Equal("partial before cancel", TextOf(result.Output));
        }
        finally
        {
            if (File.Exists(ready)) File.Delete(ready);
        }
    }

    [Fact]
    public async Task T3057CancellingANonCooperativeChildSettlesAbortedAndDisposeKillsIt()
    {
        var cwd = Path.GetFullPath(Path.GetTempPath());
        var ready = Path.Combine(Path.GetTempPath(), "dsh-acp-ready-" + Guid.NewGuid().ToString("N"));
        using var cts = new CancellationTokenSource();
        ISdkRuntimeProcessFactory? factory = null;
        try
        {
            var spec = Spec(cwd, new Dictionary<string, string>
            {
                ["MOCK_HANG"] = "1",
                ["MOCK_IGNORE_CANCEL"] = "1",
                ["MOCK_READY_FILE"] = ready,
            }, null, cts.Token);
            var processBag = new List<ISdkRuntimeProcess>();
            factory = new CapturingFactory(processBag);

            var run = await AcpSubagentRunDriver.StartAsync(spec, factory);
            await WaitForFileAsync(ready);
            await cts.CancelAsync();
            var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
            await run.DisposeAsync();

            Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
            Assert.NotNull(processBag.Single().ExitCode);
        }
        finally
        {
            if (File.Exists(ready)) File.Delete(ready);
        }
    }

    [Fact]
    public async Task T3058DisposingAHungChildSettlesAbortedAndReapsIt()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_HANG"] = "1",
            ["MOCK_IGNORE_EOF"] = "1",
            ["MOCK_SIGTERM_FILE"] = Path.Combine(dir.Path, "sigterm"),
        });

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        await run.DisposeAsync();
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task T3059DisposeGivesEofQuiesceItsWindowBeforeEscalatingToSignal()
    {
        using var dir = TempDir.Create();
        var flushed = Path.Combine(dir.Path, "flushed");
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_FLUSH_ON_EOF"] = flushed,
            ["MOCK_FLUSH_DELAY_MS"] = "200",
        }) with { DisposeEofGraceMs = 3_000 };

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.True(File.Exists(flushed), "child was killed before its EOF flush completed");
    }

    [Fact]
    public async Task T3060CrashAfterChunkRetainsPartialOutputAndProcessFactsWithoutStderrTail()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_CRASH_AFTER_CHUNK"] = "1",
            ["MOCK_TEXT"] = "partial before crash",
            ["MOCK_STDERR"] = "C:\\secret\\child-crash.log",
        }, errors.Add);

        var run = await AcpSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Equal("partial before crash", TextOf(result.Output));
        Assert.StartsWith("Subagent failure (provider: ACP; stage: process; category: process-exit; exit code: 17)",
            result.Diagnostic);
        Assert.DoesNotContain("secret", result.Diagnostic);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task T3061CrashOnCancelStillSettlesAbortedWithoutRawErrorText()
    {
        var cwd = Path.GetFullPath(Path.GetTempPath());
        var ready = Path.Combine(Path.GetTempPath(), "dsh-acp-ready-" + Guid.NewGuid().ToString("N"));
        using var cts = new CancellationTokenSource();
        try
        {
            var spec = Spec(cwd, new Dictionary<string, string>
            {
                ["MOCK_HANG"] = "1",
                ["MOCK_CRASH_ON_CANCEL"] = "1",
                ["MOCK_READY_FILE"] = ready,
                ["MOCK_TEXT"] = "partial",
            }, null, cts.Token);

            var run = await AcpSubagentRunDriver.StartAsync(spec);
            await WaitForFileAsync(ready);
            await cts.CancelAsync();
            var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
            await run.DisposeAsync();

            Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
            Assert.Null(result.Diagnostic);
            Assert.Equal("partial", TextOf(result.Output));
        }
        finally
        {
            if (File.Exists(ready)) File.Delete(ready);
        }
    }

    [Fact]
    public async Task T3062ConcurrentChildrenKeepOutputAndDiagnosticsIsolated()
    {
        using var dir = TempDir.Create();
        var first = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_TEXT"] = "child-one",
            ["MOCK_STOP"] = "end_turn",
        });
        var second = Spec(dir.Path, new Dictionary<string, string>
        {
            ["MOCK_TEXT"] = "child-two",
            ["MOCK_STOP"] = "max_turn_requests",
        });

        var runA = await AcpSubagentRunDriver.StartAsync(first);
        var runB = await AcpSubagentRunDriver.StartAsync(second);
        var resultA = await runA.Result.WaitAsync(TimeSpan.FromSeconds(10));
        var resultB = await runB.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await runA.DisposeAsync();
        await runB.DisposeAsync();

        Assert.NotEqual(runA.Id, runB.Id);
        Assert.Equal(SubagentStopReason.Completed, resultA.StopReason);
        Assert.Equal("child-one", TextOf(resultA.Output));
        Assert.Null(resultA.Diagnostic);
        Assert.Equal(SubagentStopReason.Error, resultB.StopReason);
        Assert.Equal("child-two", TextOf(resultB.Output));
        Assert.Equal(
            "Subagent failure (provider: ACP; stage: prompt; category: remote-limit; stop reason: max_turn_requests)",
            resultB.Diagnostic);
    }

    [Fact]
    public void T3063ConfigValidationRejectsInvalidCommandAndTimerGraces()
    {
        Assert.Throws<ArgumentException>(() => new AcpSubagentConfig { Command = "" }.Validate());
        Assert.Throws<ArgumentException>(() => new AcpSubagentConfig { Command = "node", ProviderName = " " }.Validate());
        Assert.Throws<ArgumentException>(() => new AcpSubagentConfig
        {
            Command = "node", DisposeEofGraceMs = 0,
        }.Validate());
        Assert.Throws<ArgumentException>(() => new AcpSubagentConfig
        {
            Command = "node", DisposeGraceMs = double.PositiveInfinity,
        }.Validate());
        Assert.Throws<ArgumentException>(() => new AcpSubagentConfig
        {
            Command = "node", DisposeGraceMs = AcpSubagentConfig.MaxTimerDelayMs + 1,
        }.Validate());
        var valid = new AcpSubagentConfig { Command = Fixture }.Validate();
        Assert.Equal("acp", valid.ProviderName);
    }

    [Theory]
    [InlineData("relative/path")]
    [InlineData("C:\\nonexistent-dsh-acp-dir-1192")]
    public async Task T3064ProviderFrontDoorRejectsInvalidCwdWithFixedConfigurationFacts(string cwdOverride)
    {
        using var dir = TempDir.Create();
        var warnings = new List<Exception>();
        var provider = new AcpSubagentProvider(
            new AcpSubagentConfig
            {
                Command = "node",
                Args = [Fixture],
                Env = new Dictionary<string, string> { ["MOCK_TEXT"] = "never" },
            },
            logWarn: warnings.Add);
        var request = Request(cwdOverride, [new TextBlock("do a turn")]);

        var failure = await Assert.ThrowsAsync<AcpRunFailure>(() => provider.StartAsync(request));
        Assert.Equal("Subagent failure (provider: ACP; stage: initialize; category: configuration)", failure.Message);
        Assert.DoesNotContain(cwdOverride, failure.Message);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public async Task T3069ProviderPreCancelRejectsBeforeSpawnWithoutHostWarning()
    {
        using var dir = TempDir.Create();
        var warnings = new List<Exception>();
        var provider = new AcpSubagentProvider(
            new AcpSubagentConfig { Command = "node", Args = [Fixture] },
            logWarn: warnings.Add);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.StartAsync(Request(dir.Path, [new TextBlock("do a turn")], cts.Token)));
        Assert.Equal("subagent request was aborted before the ACP child started", error.Message);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task T3065ProviderDefaultStartWiresRealAcpSubprocess()
    {
        using var dir = TempDir.Create();
        var provider = new AcpSubagentProvider(new AcpSubagentConfig
        {
            Command = "node",
            Args = [Fixture],
            Env = new Dictionary<string, string> { ["MOCK_TEXT"] = "via provider" },
        });
        var run = await provider.StartAsync(Request(dir.Path, [new TextBlock("do a turn")]));
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal("via provider", TextOf(result.Output));
        Assert.False(provider.Capabilities.SupportsAgentOptions);
        Assert.False(provider.Capabilities.SupportsAgentPreset);
        Assert.False(provider.Capabilities.SupportsOutputSchema);
        Assert.False(provider.Capabilities.SupportsDepthLimit);
        Assert.False(provider.InheritsParentContext);
    }

    [Fact]
    public void T3066PureOutcomeHelpersCoverClosedVocabulariesAndDiagnosticShape()
    {
        Assert.Equal("unknown", AcpSubagentOutcome.PermissionRequestKind("future_kind"));
        Assert.Equal("switch_mode", AcpSubagentOutcome.PermissionRequestKind("switch_mode"));
        Assert.Equal(SubagentStopReason.Error, AcpSubagentOutcome.StopReason(null));
        Assert.Equal(
            "Subagent failure (provider: ACP; stage: teardown; category: process-exit; exit code: 9; signal: SIGKILL)",
            AcpSubagentOutcome.FailureDiagnostic(
                AcpFailureStage.Teardown, AcpFailureCategory.ProcessExit, exitCode: 9, signal: "SIGKILL"));
        Assert.Null(AcpSubagentOutcome.TerminalFailure("end_turn", null));
        Assert.Null(AcpSubagentOutcome.TerminalFailure("max_tokens", null));
        Assert.Equal(
            "ACP unattended decision (policy: reject; request: edit; decision: denied)",
            AcpSubagentOutcome.TerminalFailure(
                "max_tokens", new AcpPermissionDecision(AcpSubagentPermissionPolicy.Reject, "edit", "denied")));
    }

    [Fact]
    public void T3067PromptProjectionKeepsOnlyTextBlocks()
    {
        var blocks = AcpSubagentRunDriver.ToAcpPrompt(
            [new TextBlock("hello"), new ReasoningBlock("hidden"), new TextBlock("world")]);
        Assert.Equal(2, blocks.Count);
        Assert.Equal("hello", blocks[0]!["text"]!.GetValue<string>());
        Assert.Equal("text", blocks[0]!["type"]!.GetValue<string>());
        Assert.Equal("world", blocks[1]!["text"]!.GetValue<string>());
    }

    private static AcpRunSpec Spec(
        string cwd,
        Dictionary<string, string>? mockEnv = null,
        Action<Exception>? onError = null,
        CancellationToken cancellation = default)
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
        return new AcpRunSpec(
            "node",
            [Fixture],
            cwd,
            AcpSubagentPermissionPolicy.Reject,
            env,
            600,
            800,
            onError is null ? null : (error, _) => onError(error),
            Request(cwd, [new TextBlock("do a turn")], cancellation));
    }

    private static ResolvedSubagentStartRequest Request(
        string cwd, IReadOnlyList<ContentBlock> prompt, CancellationToken cancellation = default) => new()
    {
        // 驱动只读 Prompt 与 CancellationToken；真实激活路径由 SubagentRuntime 填 Parent。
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

    private sealed class CapturingFactory(List<ISdkRuntimeProcess> processes) : ISdkRuntimeProcessFactory
    {
        public ISdkRuntimeProcess Spawn(SdkRuntimeLaunch launch)
        {
            var process = new SystemSdkRuntimeProcessFactory().Spawn(launch);
            processes.Add(process);
            return process;
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "dsh-acp-run-tests-" + Guid.NewGuid().ToString("N"));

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
