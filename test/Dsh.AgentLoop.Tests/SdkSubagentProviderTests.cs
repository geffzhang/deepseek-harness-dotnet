namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// 外部 SDK 子代理 provider 的配置准入、能力广告、路由解析与启动前门
/// （上游 <c>subagent-dsh-sdk/src/index.ts</c> 与 <c>tests/subagent-dsh-sdk.spec.ts</c> 的加载/路由/前门族）。
/// </summary>
public sealed class SdkSubagentProviderTests
{
    private static readonly string ParentOrigin = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "dsh-sdk-origin"));

    [Fact]
    public void T2625RejectsNonPositiveTimingBoundsInvalidMaxTokensAndRelativeDshHomeAtLoad()
    {
        var home = Path.GetFullPath(Path.GetTempPath());
        foreach (var bad in new[]
                 {
                     Config(home) with { ShutdownTimeoutMs = 0 },
                     Config(home) with { DisposeEofGraceMs = -1 },
                     Config(home) with { DisposeGraceMs = double.NaN },
                 })
        {
            var error = Assert.Throws<ArgumentException>(() => bad.Validate());
            Assert.Contains("must be a positive finite number", error.Message);
        }

        foreach (var maxTokens in new int?[] { 0, -1 })
        {
            var error = Assert.Throws<ArgumentException>(() => (Config(home) with { MaxTokens = maxTokens }).Validate());
            Assert.Contains("maxTokens must be a positive safe integer", error.Message);
        }

        var relative = Assert.Throws<ArgumentException>(() => Config("./personal-home").Validate());
        Assert.Contains("dshHome must be an absolute path", relative.Message);
    }

    [Fact]
    public void T2626ResolvesRelativeLaunchFilesAndForwardsAbsolutePaths()
    {
        using var dir = TempDir.Create();
        var bin = Path.Combine(dir.Path, "dsh-bin");
        var patch = Path.Combine(dir.Path, "patch.yml");
        File.WriteAllText(bin, "bin");
        File.WriteAllText(patch, "patch");

        var relativeBin = Path.GetRelativePath(Environment.CurrentDirectory, bin);
        var relativePatch = Path.GetRelativePath(Environment.CurrentDirectory, patch);
        var resolved = (Config(dir.Path) with { DshBin = relativeBin, Patches = [relativePatch] }).Validate();

        Assert.Equal(bin, resolved.DshBin);
        Assert.Equal([patch], resolved.Patches);

        var absolute = (Config(dir.Path) with { DshBin = bin, Patches = [patch] }).Validate();
        Assert.Equal(bin, absolute.DshBin);
        Assert.Equal([patch], absolute.Patches);
        Assert.Equal(dir.Path, absolute.DshHome);

        Assert.Contains("dshBin must name an existing file",
            Assert.Throws<ArgumentException>(() => (Config(dir.Path) with { DshBin = Path.Combine(dir.Path, "missing") }).Validate()).Message);
        Assert.Contains("dshBin must name an existing file",
            Assert.Throws<ArgumentException>(() => (Config(dir.Path) with { DshBin = dir.Path }).Validate()).Message);
        Assert.Contains("patches[0] must name an existing file",
            Assert.Throws<ArgumentException>(() => (Config(dir.Path) with { Patches = [Path.Combine(dir.Path, "missing.yml")] }).Validate()).Message);
    }

    [Fact]
    public async Task T2627AdvertisesOnlyAgentOptionsAndRegistersUnderConfiguredNameUntilFiberDispose()
    {
        var (ctx, _, _) = SubagentWaiterTests.CreateRegistry();
        var config = Config(ParentOrigin) with
        {
            ProviderName = "sdk-hmr",
            Provider = "custom-provider",
            Model = "custom-model",
        };
        var runtime = new SubagentRuntime(ctx);
        var handle = SdkSubagentProvider.Install(ctx, config, _ => throw new InvalidOperationException("must not spawn"));
        var provider = runtime.FindProvider("sdk-hmr");

        Assert.NotNull(provider);
        Assert.Equal("sdk-hmr", provider.Name);
        Assert.False(provider.InheritsParentContext);
        Assert.False(provider.Capabilities.SupportsAgentPreset);
        Assert.False(provider.Capabilities.SupportsOutputSchema);
        Assert.False(provider.Capabilities.SupportsDepthLimit);
        Assert.True(provider.Capabilities.SupportsAgentOptions);
        Assert.Equal(new SubagentRouteDefaults("custom-provider", "custom-model"), provider.AgentRouteDefaults);

        await handle.DisposeAsync();
        Assert.Null(runtime.FindProvider("sdk-hmr"));
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2628PreservesInstanceDefaultsAroundAPartialRequestRouteOverride()
    {
        var (ctx, _, _) = SubagentWaiterTests.CreateRegistry();
        var config = Config(ParentOrigin) with
        {
            Provider = "instance-provider",
            Model = "instance-model",
            MaxTokens = 4096,
        };
        var captured = new List<SdkRunSpec>();
        var provider = new SdkSubagentProvider(config, spec =>
        {
            captured.Add(spec);
            return Task.FromResult(CompletedRun());
        });

        await provider.StartAsync(Request(ctx, new AgentOptions { ReasoningEffort = new ReasoningEffortId("high") }));

        var spec = Assert.Single(captured);
        Assert.Equal("instance-provider", spec.Route.Provider);
        Assert.Equal("instance-model", spec.Route.Model);
        Assert.Equal(4096, spec.Route.MaxTokens);
        Assert.Equal(new ReasoningEffortId("high"), spec.Route.ReasoningEffort);
        Assert.Equal("instance-provider", provider.AgentRouteDefaults.Provider);
        Assert.Equal("instance-model", provider.AgentRouteDefaults.Model);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2629IsolatesCompletePerRunRouteOverridesAcrossConcurrentStarts()
    {
        var (ctx, _, _) = SubagentWaiterTests.CreateRegistry();
        var config = Config(ParentOrigin) with
        {
            Provider = "instance-provider",
            Model = "instance-model",
            MaxTokens = 4096,
        };
        var captured = new List<SdkRunSpec>();
        var provider = new SdkSubagentProvider(config, spec =>
        {
            lock (captured) captured.Add(spec);
            return Task.FromResult(CompletedRun());
        });

        await Task.WhenAll(
            provider.StartAsync(Request(ctx, new AgentOptions
            {
                Provider = "provider-a",
                Model = "model-a",
                ReasoningEffort = new ReasoningEffortId("high"),
                MaxTokens = 111,
            })),
            provider.StartAsync(Request(ctx, new AgentOptions
            {
                Provider = "provider-b",
                Model = "model-b",
                ReasoningEffort = new ReasoningEffortId("max"),
                MaxTokens = 222,
            })));

        var routes = captured.Select(spec => spec.Route).OrderBy(route => route.Provider).ToArray();
        Assert.Equal(2, routes.Length);
        Assert.Equal("provider-a", routes[0].Provider);
        Assert.Equal("model-a", routes[0].Model);
        Assert.Equal(new ReasoningEffortId("high"), routes[0].ReasoningEffort);
        Assert.Equal(111, routes[0].MaxTokens);
        Assert.Equal("provider-b", routes[1].Provider);
        Assert.Equal("model-b", routes[1].Model);
        Assert.Equal(new ReasoningEffortId("max"), routes[1].ReasoningEffort);
        Assert.Equal(222, routes[1].MaxTokens);
        Assert.Equal("instance-provider", config.Provider);
        Assert.Equal("instance-model", config.Model);
        Assert.Equal(4096, config.MaxTokens);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2630ScrubsAmbientCredentialsButForwardsExplicitConfigEnv()
    {
        var (ctx, _, _) = SubagentWaiterTests.CreateRegistry();
        var config = Config(ParentOrigin) with
        {
            Env = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DEEPSEEK_API_KEY"] = "explicit-child-key",
            },
        };
        SdkRunSpec? captured = null;
        var parentEnv = new Dictionary<string, string?>
        {
            ["PATH"] = "/usr/bin",
            ["DSH_TEST_AMBIENT_SECRET_KEY"] = "leak-me-not",
            ["DSH_HARNESS_INTERNAL"] = "also-hidden",
        };
        var provider = new SdkSubagentProvider(config, spec =>
        {
            captured = spec;
            return Task.FromResult(CompletedRun());
        }, parentEnvironment: () => parentEnv);

        await provider.StartAsync(Request(ctx));

        Assert.NotNull(captured);
        Assert.Equal("/usr/bin", captured.Env["PATH"]);
        Assert.False(captured.Env.ContainsKey("DSH_TEST_AMBIENT_SECRET_KEY"));
        Assert.False(captured.Env.ContainsKey("DSH_HARNESS_INTERNAL"));
        Assert.Equal("explicit-child-key", captured.Env["DEEPSEEK_API_KEY"]);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2631RejectsPreCancelledRequestsWithoutSpawningBeforeResolvingCwd()
    {
        var (ctx, _, _) = SubagentWaiterTests.CreateRegistry();
        var spawns = 0;
        var provider = new SdkSubagentProvider(Config(ParentOrigin), _ =>
        {
            spawns++;
            return Task.FromResult(CompletedRun());
        });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var request = Request(ctx) with { Cwd = "/definitely/not/a/directory", CancellationToken = cts.Token };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.StartAsync(request));
        Assert.Contains("aborted before the SDK child started", error.Message);
        Assert.Equal(0, spawns);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2632ConvertsRemovedChildCwdIntoSafeConfigurationDiagnosticWithoutSpawning()
    {
        var (ctx, _, _) = SubagentWaiterTests.CreateRegistry();
        using var dir = TempDir.Create();
        var removed = Path.Combine(dir.Path, "gone");
        Directory.CreateDirectory(removed);
        var spawns = 0;
        var warnings = new List<Exception>();
        var provider = new SdkSubagentProvider(Config(ParentOrigin), _ =>
        {
            spawns++;
            return Task.FromResult(CompletedRun());
        }, logWarn: warnings.Add);

        Directory.Delete(removed);
        var error = await Assert.ThrowsAsync<SdkSubagentFailure>(() =>
            provider.StartAsync(Request(ctx) with { Cwd = removed }));

        Assert.Equal(SdkFailureStage.Initialize, error.Stage);
        Assert.Equal(SdkFailureCategory.Configuration, error.Category);
        Assert.Equal(
            "subagent-dsh-sdk: Subagent failure (provider: DSH SDK; stage: initialize; category: configuration)",
            error.Message);
        Assert.DoesNotContain(removed, error.Message);
        Assert.IsType<ArgumentException>(error.InnerException);
        Assert.Contains(removed, Assert.Single(warnings).Message);
        Assert.Equal(0, spawns);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2633SeparatesExplicitChildCwdFromParentOriginDirectory()
    {
        var (ctx, _, _) = SubagentWaiterTests.CreateRegistry();
        _ = new SessionProjectionRegistry(ctx);
        using var child = TempDir.Create();
        var session = Session.Create(new SessionId("parent"), header: new SessionHeader
        {
            Id = new SessionId("parent"),
            CreatedAt = 10,
            Cwd = ParentOrigin,
            IsSeeded = false,
        });
        var parent = new SubagentWaiterTests.FakeAgent("parent", ctx, session);
        var captured = new List<SdkRunSpec>();
        var provider = new SdkSubagentProvider(Config(ParentOrigin), spec =>
        {
            captured.Add(spec);
            return Task.FromResult(CompletedRun());
        });

        await provider.StartAsync(Request(ctx) with { Parent = parent, Cwd = child.Path });

        var explicitCwd = Assert.Single(captured);
        Assert.Equal(child.Path, explicitCwd.Cwd);
        Assert.Equal(ParentOrigin, explicitCwd.OriginCwd);

        var originless = new SubagentWaiterTests.FakeAgent("parent", ctx);
        await provider.StartAsync(Request(ctx) with { Parent = originless, Cwd = child.Path });
        Assert.Null(captured[1].OriginCwd);
        await ctx.Fiber.DisposeAsync();
    }

    private static SdkSubagentConfig Config(string home) => new() { DshHome = home };

    private static ResolvedSubagentStartRequest Request(Context ctx, AgentOptions? options = null) => new()
    {
        Parent = new SubagentWaiterTests.FakeAgent("parent", ctx),
        Prompt = [new TextBlock("do X")],
        Cwd = Path.GetFullPath(Path.GetTempPath()),
        AgentOptions = options,
    };

    private static SubagentRun CompletedRun() => new(
        new SessionId("sdk-child"),
        Task.FromResult(new SubagentResult([], SubagentStopReason.Completed)),
        () => ValueTask.CompletedTask);

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "dsh-sdk-provider-tests-" + Guid.NewGuid().ToString("N"));

        public static TempDir Create()
        {
            var dir = new TempDir();
            Directory.CreateDirectory(dir.Path);
            return dir;
        }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
