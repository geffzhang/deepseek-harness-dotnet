namespace Dsh.Cli.Tests;

using Dsh.Boot.Cmdline;
using Dsh.Cordis;
using Dsh.LaunchEnvironment;

/// <summary>
/// <c>@deepseek-ai/dsh-acp-app</c> 的启动准入判据：帮助不占 stdio、接受才发布就绪。
/// </summary>
/// <remarks>
/// <b>判据钉的是「谁被允许碰 stdin」。</b> 只检查退出码会漏掉最坏的一种实现：
/// 帮助也把 EOF 监听装上，于是用户问一次帮助就悄悄绑定了协议输入。
/// </remarks>
[Collection("CliConsole")]
public sealed class AcpAppStartupTests : IDisposable
{
    private const string Version = "9.8.7";
    private const string Anchor = "C:/dsh/package.json";

    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();
    private readonly List<int> _exits = [];
    private readonly FakeStdin _stdin = new();

    public AcpAppStartupTests()
    {
        CmdlineInternals.Out = _out;
        CmdlineInternals.Error = _error;
        CmdlineInternals.Stdin = _stdin;
    }

    public void Dispose() => CmdlineInternals.Reset();

    [Fact]
    public void EmptyArgsAreAcceptedWithoutWritingAnything()
    {
        var decision = AcpAppStartup.Decide([]);

        Assert.True(decision.Accepted);
        Assert.Equal(0, decision.ExitCode);
        Assert.Equal(string.Empty, decision.Text);
        Assert.False(decision.IsError);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void HelpWinsEvenWhenAnotherTokenFollowsIt(string help)
    {
        var decision = AcpAppStartup.Decide([help, "--bogus"]);

        Assert.False(decision.Accepted);
        Assert.Equal(0, decision.ExitCode);
        Assert.False(decision.IsError);
        Assert.Contains(AcpAppStartup.CommandName, decision.Text, StringComparison.Ordinal);
        Assert.Contains("serve ACP until the client disconnects", decision.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownOptionGoesToStderrWithExitOne()
    {
        var decision = AcpAppStartup.Decide(["--bogus"]);

        Assert.False(decision.Accepted);
        Assert.Equal(1, decision.ExitCode);
        Assert.True(decision.IsError);
        Assert.Equal("error: unknown option '--bogus'\n", decision.Text);
    }

    [Fact]
    public async Task AcceptedInvocationPublishesReadinessAndBindsStdinEof()
    {
        var ctx = MakeContext([]);

        var effect = AcpAppStartup.Apply(ctx, null);

        Assert.Equal(Effect.None.Instance, effect);
        var readiness = ctx.Get<AcpAppStartupAccepted>(AcpAppStartup.ServiceName, strict: false);
        Assert.NotNull(readiness);
        Assert.True(readiness.Accepted);
        Assert.Equal(1, _stdin.Listeners);

        _stdin.End();
        Assert.Equal([0], _exits);

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task HelpInvocationPublishesNothingAndNeverBindsStdin()
    {
        var ctx = MakeContext(["--help"]);

        var effect = AcpAppStartup.Apply(ctx, null);

        Assert.Equal(Effect.None.Instance, effect);
        Assert.Null(ctx.Get<AcpAppStartupAccepted>(AcpAppStartup.ServiceName, strict: false));
        Assert.Equal(0, _stdin.Listeners);
        Assert.Equal([0], _exits);
        Assert.Contains(AcpAppStartup.CommandName, _out.ToString(), StringComparison.Ordinal);

        // 上游 spec 的最后一刀：帮助之后再 EOF，也不能多出一次退出请求。
        _stdin.End();
        Assert.Equal([0], _exits);

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task CliDispatchesHelpBeforeProfileBootAndWithoutClaimingStdin()
    {
        var enteredProfileBoot = false;
        var enteredAcpHost = false;

        var code = await DshCli.RunAsync(
            ["--profile", "acp", "--help"],
            Options(),
            new DshCliSeams
            {
                Profile = (_, _) =>
                {
                    enteredProfileBoot = true;
                    return Task.FromResult(42);
                },
                Acp = _ =>
                {
                    enteredAcpHost = true;
                    return Task.FromResult(42);
                },
            });

        Assert.Equal(0, code);
        Assert.False(enteredProfileBoot);
        Assert.False(enteredAcpHost);
        Assert.Equal(0, _stdin.Listeners);
        Assert.Contains(AcpAppStartup.CommandName, _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliDispatchesUnknownOptionToStderrBeforeProfileBoot()
    {
        var enteredProfileBoot = false;
        var enteredAcpHost = false;

        var code = await DshCli.RunAsync(
            ["--profile", "acp", "--bogus"],
            Options(),
            new DshCliSeams
            {
                Profile = (_, _) =>
                {
                    enteredProfileBoot = true;
                    return Task.FromResult(42);
                },
                Acp = _ =>
                {
                    enteredAcpHost = true;
                    return Task.FromResult(42);
                },
            });

        Assert.Equal(1, code);
        Assert.False(enteredProfileBoot);
        Assert.False(enteredAcpHost);
        Assert.Equal(0, _stdin.Listeners);
        Assert.Equal("error: unknown option '--bogus'\n", _error.ToString());
    }

    [Fact]
    public async Task CliPassesAcceptedAcpInvocationToTheAcpHost()
    {
        var enteredProfileBoot = false;
        AcpCliInvocation? observed = null;

        var code = await DshCli.RunAsync(
            ["--profile", "acp"],
            Options(),
            new DshCliSeams
            {
                Profile = (_, _) =>
                {
                    enteredProfileBoot = true;
                    return Task.FromResult(42);
                },
                Acp = invocation =>
                {
                    observed = invocation;
                    return Task.FromResult(7);
                },
            });

        Assert.Equal(7, code);
        Assert.False(enteredProfileBoot);
        Assert.NotNull(observed);
        Assert.Equal("acp", observed!.Profile);
        Assert.Empty(observed.Args);
        Assert.Equal(0, _stdin.Listeners);
    }

    private Context MakeContext(IReadOnlyList<string> args)
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, new CmdlineHost(args, code => _exits.Add(code), new ImmediateReady()));
        return ctx;
    }

    private static DshCliOptions Options(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(
            static pair => pair.Name,
            static pair => pair.Value,
            StringComparer.Ordinal);
        map[InstallAnchorSource.VariableName] = Anchor;

        return new DshCliOptions(
            Version,
            LaunchEnvironmentSnapshot.Create(
                [new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, map)]));
    }

    private sealed class ImmediateReady : IAppReady
    {
        public IDisposable OnReady(Action listener)
        {
            listener();
            return new Noop();
        }

        private sealed class Noop : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class FakeStdin : IAppStdin
    {
        private readonly List<Action> _listeners = [];

        public bool ReadableEnded { get; private set; }

        public int Listeners => _listeners.Count;

        public void OnceEnd(Action listener) => _listeners.Add(listener);

        public void OffEnd(Action listener) => _listeners.Remove(listener);

        public void End()
        {
            ReadableEnded = true;
            foreach (var listener in _listeners.ToArray())
            {
                _listeners.Remove(listener);
                listener();
            }
        }
    }
}
