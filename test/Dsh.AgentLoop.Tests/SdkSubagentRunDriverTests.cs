namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Sdk.Client;
using Dsh.Tools;

/// <summary>
/// 外部 SDK provider 的真子进程端到端判据（上游
/// <c>packages/subagent/subagent-dsh-sdk/tests/subagent-dsh-sdk.spec.ts</c> 的
/// keyless real-subprocess 族）。
/// </summary>
/// <remarks>
/// <b>每一条都起真 OS 子进程</b>：脚本化 SDK runtime（上游
/// <c>packages/sdk/client/tests/fake-runtime.ts</c>，Node 22 原生类型剥离直跑）经真 stdio
/// NDJSON-RPC 与 <see cref="SdkSubagentRunDriver"/> 说话。握手、会话驱动、输出折叠、终局映射、
/// 取消回滚与三级拆卸全部走生产路径，不注入假 client。无需模型与密钥。
/// </remarks>
public sealed class SdkSubagentRunDriverTests
{
    private static readonly string Fixture = Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "fake-runtime.ts");

    [Fact]
    public async Task T3030DrivesARealSubprocessTurnEndToEndAndReapsOnDispose()
    {
        Assert.True(File.Exists(Fixture), $"missing SDK runtime fixture: {Fixture}");
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string> { ["FAKE_TEXT"] = "hello from real child" }, errors.Add);

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        Assert.False(string.IsNullOrEmpty(run.Id.Value));

        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Null(result.Diagnostic);
        Assert.Equal("hello from real child", TextOf(result.Output));

        await run.DisposeAsync();
        Assert.Empty(errors);
    }

    [Fact]
    public async Task T3031ForwardsHandshakeRouteChildCwdAndExplicitEnvWithoutAmbientLeak()
    {
        using var dir = TempDir.Create();
        var initFile = Path.Combine(dir.Path, "init.jsonl");
        var ambientName = "DSH_AMBIENT_SECRET_1191";
        var oldAmbient = Environment.GetEnvironmentVariable(ambientName);
        Environment.SetEnvironmentVariable(ambientName, "must-not-leak");
        try
        {
            var env = new Dictionary<string, string>
            {
                ["FAKE_RECORD_INIT"] = initFile,
                ["FAKE_ECHO_CWD"] = "1",
                ["FAKE_ECHO_ENV"] = "DSH_CHILD_EXPLICIT_KEY," + ambientName,
                ["DSH_CHILD_EXPLICIT_KEY"] = "explicit-child-value",
                ["FAKE_TEXT"] = "route-ok",
            };
            var spec = Spec(dir.Path, env) with
            {
                Route = new SdkSubagentRoute(
                    "route-provider",
                    "route-model",
                    new ReasoningEffortId("high"),
                    4096),
                OriginCwd = Path.GetFullPath(Path.GetTempPath()),
            };

            var run = await SdkSubagentRunDriver.StartAsync(spec);
            var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
            await run.DisposeAsync();

            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            Assert.Contains("cwd=" + dir.Path.Replace('\\', '/'), result.Output.OfType<TextBlock>().First().Text.Replace('\\', '/'));
            Assert.Contains("DSH_CHILD_EXPLICIT_KEY=explicit-child-value", TextOf(result.Output));
            Assert.Contains(ambientName + "=", TextOf(result.Output));
            Assert.DoesNotContain("must-not-leak", TextOf(result.Output));

            var init = JsonNode.Parse(File.ReadAllLines(initFile).Single())!.AsObject();
            Assert.Equal(dir.Path, init["cwd"]!.GetValue<string>());
            Assert.Equal("route-provider", init["provider"]!.GetValue<string>());
            Assert.Equal("route-model", init["model"]!.GetValue<string>());
            Assert.Equal("high", init["reasoningEffort"]!.GetValue<string>());
            Assert.Equal(4096, init["maxTokens"]!.GetValue<long>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ambientName, oldAmbient);
        }
    }

    [Theory]
    [InlineData("completed", "completed", null)]
    [InlineData("max-tokens", "MaxTokens", null)]
    [InlineData("error", "error", "Subagent failure (provider: DSH SDK; stage: session-run; category: child-error)")]
    [InlineData("blocked", "refusal", null)]
    [InlineData("none", "error", "Subagent failure (provider: DSH SDK; stage: session-run; category: missing-terminal)")]
    public async Task T3032MapsChildTurnEndReasonsToSharedStopReasonsAndSafeDiagnostics(
        string reasonKind, string expectedStop, string? expectedDiagnostic)
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_REASON_KIND"] = reasonKind,
            ["FAKE_TEXT"] = "partial answer",
        });

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(Enum.Parse<SubagentStopReason>(expectedStop, ignoreCase: true), result.StopReason);
        Assert.Equal(expectedDiagnostic, result.Diagnostic);
        Assert.Equal("partial answer", TextOf(result.Output));
    }

    [Fact]
    public async Task T3033MapsDisposedChildAbortToAbortedWithChildDisposedDiagnostic()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_REASON_KIND"] = "aborted",
            ["FAKE_ABORT_REASON_KIND"] = "disposed",
        });

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: child-disposed)",
            result.Diagnostic);
    }

    [Theory]
    [InlineData("aborted")]
    [InlineData("abort-unknown")]
    [InlineData("hook")]
    [InlineData("not-a-reason")]
    [InlineData("no-data")]
    public async Task T3034MalformedTurnEndReasonBecomesProtocolFailureWithoutRawText(string malformed)
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_MALFORMED_REASON"] = malformed,
            ["FAKE_STDERR"] = "C:\\secret\\credential.txt",
        });

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: protocol)",
            result.Diagnostic);
        Assert.DoesNotContain("secret", result.Diagnostic ?? string.Empty);
    }

    [Fact]
    public async Task T3035EmptyFinalMessageFallsBackToAttemptStreamText()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_EMPTY_MESSAGE"] = "1",
            ["FAKE_TEXT"] = "streamed from attempt",
        });

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal("streamed from attempt", TextOf(result.Output));
    }

    [Theory]
    [InlineData("FAKE_INIT_ERROR")]
    [InlineData("FAKE_MALFORMED")]
    public async Task T3036InitializeFailureReapsChildAndReportsOnlySafeFacts(string knob)
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            [knob] = "1",
            ["FAKE_STDERR"] = "C:\\secret\\secret-key=abc123",
        }, errors.Add);

        var error = await Assert.ThrowsAsync<SdkSubagentFailure>(
            () => SdkSubagentRunDriver.StartAsync(spec));

        Assert.Equal(SdkFailureStage.Initialize, error.Stage);
        Assert.Equal(SdkFailureCategory.Protocol, error.Category);
        Assert.Equal("subagent-dsh-sdk: " + SdkSubagentFailure.FailureDiagnostic(error.Stage, error.Category), error.Message);
        Assert.DoesNotContain("secret", error.Message);
        Assert.DoesNotContain("scripted", error.Message);
        var reported = Assert.Single(errors);
        Assert.Same(error.InnerException, reported);
    }

    [Fact]
    public async Task T3037PreAbortedRequestRejectsWithoutSpawningAnyChild()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path) with
        {
            DshBin = Path.Combine(dir.Path, "definitely-missing-runtime.ts"),
            Request = Request(dir.Path, cts.Token),
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SdkSubagentRunDriver.StartAsync(spec));
        Assert.Contains("aborted before the SDK child started", error.Message);
    }

    [Fact]
    public async Task T3038CancellationDuringHandshakeReapsChildAndRejectsStart()
    {
        using var dir = TempDir.Create();
        using var cts = new CancellationTokenSource();
        var ready = Path.Combine(dir.Path, "init.ready");
        var go = Path.Combine(dir.Path, "init.go");
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_INIT_READY"] = ready,
            ["FAKE_INIT_GO"] = go,
        }) with { Request = Request(dir.Path, cts.Token) };

        var start = SdkSubagentRunDriver.StartAsync(spec);
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (!File.Exists(ready) && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(File.Exists(ready), "child never reached initialize");

        await cts.CancelAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => start.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.Contains("aborted before the SDK child started", error.Message);
        Assert.False(File.Exists(go), "reaped child must not complete the handshake");
    }

    [Fact]
    public async Task T3039CancellationDuringHungPromptSettlesAbortedWithPartialOutput()
    {
        // Windows 下 .NET Process.Start(WorkingDirectory=...) 的目录句柄会短暂滞留到宿主退出，
        // 这一条不写临时文件，直接用系统临时目录作子进程 cwd。
        var cwd = Path.GetFullPath(Path.GetTempPath());
        using var cts = new CancellationTokenSource();
        var spec = Spec(cwd, new Dictionary<string, string>
        {
            ["FAKE_HANG_PROMPT"] = "1",
        }) with { Request = Request(cwd, cts.Token) };

        SdkHarnessClient? client = null;
        var run = await SdkSubagentRunDriver.StartAsync(spec, s =>
            client = SdkSubagentRunDriver.CreateProductionClient(s));
        await cts.CancelAsync();
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(8));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.NotNull(client?.Process);
        Assert.True(client.Process.ExitCode is not null, "cancelled child was not reaped");
    }

    [Fact]
    public async Task T3040DisposingAHungChildSettlesAbortedAndReapsIt()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_HANG_PROMPT"] = "1",
            ["FAKE_IGNORE_EOF"] = "1",
            ["FAKE_SIGTERM_FILE"] = Path.Combine(dir.Path, "sigterm"),
        });

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        await run.DisposeAsync();
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task T3041MalformedPromptAcceptanceDoesNotAttributeStreamedAttemptText()
    {
        using var dir = TempDir.Create();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_STREAM_THEN_MALFORMED"] = "1",
        });

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: protocol)",
            result.Diagnostic);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task T3042TransportDeathRetainsPartialOutputAndHidesStderrTail()
    {
        using var dir = TempDir.Create();
        var errors = new List<Exception>();
        var spec = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_EXIT_DURING_PROMPT"] = "1",
            ["FAKE_TEXT"] = "partial before exit",
            ["FAKE_STDERR"] = "C:\\secret\\child-crash.log",
        }, errors.Add);

        var run = await SdkSubagentRunDriver.StartAsync(spec);
        var result = await run.Result.WaitAsync(TimeSpan.FromSeconds(10));
        await run.DisposeAsync();

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Equal("partial before exit", TextOf(result.Output));
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: transport)",
            result.Diagnostic);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task T3043ConcurrentChildrenKeepRoutesAndDiagnosticsIsolated()
    {
        using var dir = TempDir.Create();
        var first = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_TEXT"] = "child-one",
            ["FAKE_REASON_KIND"] = "completed",
        }) with { Route = new SdkSubagentRoute("provider-a", "model-a", null, 100) };
        var second = Spec(dir.Path, new Dictionary<string, string>
        {
            ["FAKE_TEXT"] = "child-two",
            ["FAKE_REASON_KIND"] = "error",
        }) with { Route = new SdkSubagentRoute("provider-b", "model-b", null, 200) };

        var runA = await SdkSubagentRunDriver.StartAsync(first);
        var runB = await SdkSubagentRunDriver.StartAsync(second);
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
            "Subagent failure (provider: DSH SDK; stage: session-run; category: child-error)",
            resultB.Diagnostic);
    }

    [Fact]
    public void T3044WireChildOutcomeHandlesUnknownShapeAndAbsentReason()
    {
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: missing-terminal)",
            SdkSubagentOutcome.WireChildOutcome((JsonObject?)null).Diagnostic);
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: child-unknown)",
            SdkSubagentOutcome.WireChildOutcome(new JsonObject { ["kind"] = "future-kind" }).Diagnostic);
        Assert.Equal(SubagentStopReason.Error,
            SdkSubagentOutcome.WireChildOutcome(new JsonObject { ["kind"] = "future-kind" }).StopReason);
    }

    private static SdkRunSpec Spec(
        string cwd,
        Dictionary<string, string>? fakeEnv = null,
        Action<Exception>? onError = null,
        CancellationToken cancellation = default)
    {
        // 与 SdkSubagentProvider.BuildSpec 同一口径：先脱敏父环境，再叠显式条目。
        var parent = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            parent[(string)entry.Key] = (string?)entry.Value;
        }
        var env = new Dictionary<string, string>(ScrubbedEnvironment.Scrub(parent), StringComparer.Ordinal);
        env["DSH_HOME"] = cwd;
        if (fakeEnv is not null)
        {
            foreach (var (key, value) in fakeEnv) env[key] = value;
        }
        return new SdkRunSpec(
            Fixture,
            "sdk",
            [],
            cwd,
            cwd,
            null,
            new SdkSubagentRoute("fake-provider", "fake-model", null, null),
            env,
            1_000,
            3_000,
            2_000,
            onError is null ? null : (error, _) => onError(error),
            Request(cwd, cancellation));
    }

    private static ResolvedSubagentStartRequest Request(string cwd, CancellationToken cancellation) => new()
    {
        // 驱动只读 Prompt 与 CancellationToken；真实激活路径由 SubagentRuntime 填 Parent。
        Parent = null!,
        Prompt = [new TextBlock("do a turn")],
        Cwd = cwd,
        CancellationToken = cancellation,
    };

    private static string TextOf(IReadOnlyList<ContentBlock> blocks) =>
        string.Concat(blocks.OfType<TextBlock>().Select(block => block.Text));

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "dsh-sdk-run-tests-" + Guid.NewGuid().ToString("N"));

        public static TempDir Create()
        {
            var dir = new TempDir();
            Directory.CreateDirectory(dir.Path);
            return dir;
        }

        public void Dispose()
        {
            // Windows 上子进程 cwd 的目录句柄在退出后可能晚几毫秒释放。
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
