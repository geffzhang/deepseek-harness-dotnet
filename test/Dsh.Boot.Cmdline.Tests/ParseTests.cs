namespace Dsh.Boot.Cmdline.Tests;

using Dsh.Cordis;

/// <summary><see cref="Cmdline.Parse"/>：三种结局各走哪条路。</summary>
/// <remarks>
/// <para>
/// <b>这里判的不是"参数解析对不对"</b>（那是应用自己的旗标家族的事，本仓没有 commander），
/// 而是 <c>Parse</c> 对三件事的处置：动作跑了没有、请求退出有没有交给 <c>appExit</c>、
/// 真异常有没有被吞。三条互斥，且各自能被单独弄红。
/// </para>
/// <para>
/// 上游 spec 里"行的 <c>!!js</c> 配置读到服务"那一半在本仓不可移植（`C047`：`!!js` 只解析不求值），
/// 见 `Dsh.Boot.Cmdline.Tests.csproj` 的说明与 `LoaderIntegrationTests` 里被保留的那一半。
/// </para>
/// </remarks>
[Collection(CmdlineInternalsCollection.Name)]
public sealed class ParseTests : CmdlineTestBase
{
    [Fact]
    public void AnAcceptedInvocationRunsTheActionWithTheHostsSnapshot()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host(["--port", "8080"]));
        int? port = null;
        var program = new TestProgram(DemoApp.Name, DemoApp.Body(value => port = value));

        Cmdline.Parse(ctx, program);

        Assert.Equal(8080, port);
        Assert.Empty(Exits);
        Assert.Equal(1, program.ParseCount);
        Assert.Equal(["--port", "8080"], program.Seen);
    }

    [Fact]
    public void HelpReachesTheOutputSeamAndRequestsExitZero()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host(["--help"]));
        var accepted = false;
        var program = new TestProgram(DemoApp.Name, DemoApp.Body(_ => accepted = true));

        Cmdline.Parse(ctx, program);

        // 帮助文本走的是接缝（CmdlineInternals.Out），所以这里读到的是真写出去的那段。
        Assert.Contains("Usage: demo", OutText, StringComparison.Ordinal);
        Assert.False(accepted);
        Assert.Equal([0], Exits);
        Assert.Equal(string.Empty, ErrorText);
    }

    [Fact]
    public void AnActionRejectionIsRoutedToTheLauncherExitRequest()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host(["--port", "abc"]));
        var accepted = false;
        var program = new TestProgram(DemoApp.Name, DemoApp.Body(_ => accepted = true));

        Cmdline.Parse(ctx, program);

        Assert.Contains("--port must be a number", ErrorText, StringComparison.Ordinal);
        Assert.False(accepted);
        Assert.Equal([1], Exits);
    }

    [Fact]
    public void AFailureThatIsNotAnExitRequestIsRethrown()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host([]));
        var program = new TestProgram(DemoApp.Name, _ => throw new InvalidOperationException("action exploded"));

        var error = Assert.Throws<InvalidOperationException>(() => Cmdline.Parse(ctx, program));

        Assert.Equal("action exploded", error.Message);

        // 关键的一半：真异常没有被翻译成"退出码 1"。一次崩溃长得像用法错误是最坏的处置。
        Assert.Empty(Exits);
    }

    [Fact]
    public void AProgramWithoutAnActionIsRefusedBeforeItParsesAnything()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host(["--port", "8080"]));
        var program = new TestProgram(DemoApp.Name, DemoApp.Body(_ => { }), hasAction: false);

        var error = Assert.Throws<InvalidOperationException>(() => Cmdline.Parse(ctx, program));

        Assert.Contains("no command in the program declares an action", error.Message, StringComparison.Ordinal);

        // "解析之前"不是措辞，是判据：解析过了就会跑动作，而那个动作什么都不发布，
        // 症状是依赖它的行永远停在 pending——没有异常、没有日志。
        Assert.Equal(0, program.ParseCount);
        Assert.Empty(Exits);
    }

    [Fact]
    public void ParseFailsLoudWithoutTheLauncherValues()
    {
        var ctx = new Context();
        var program = new TestProgram(DemoApp.Name, DemoApp.Body(_ => { }));

        var error = Assert.Throws<InvalidOperationException>(() => Cmdline.Parse(ctx, program));

        Assert.Contains(
            "the launcher must provide ctx.cmdlineArgs and ctx.appExit",
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal(0, program.ParseCount);
    }

    [Fact]
    public void ParseFailsLoudWhenOnlyTheArgumentSnapshotIsProvided()
    {
        // 只给参数、不给退出请求：另一个缺口，报的必须是同一句话（否则调用方会以为是参数没给）。
        var ctx = new Context();
        ctx.Provide(CmdlineServices.Args, new StubArgs(["--port", "8080"]));
        var program = new TestProgram(DemoApp.Name, DemoApp.Body(_ => { }));

        var error = Assert.Throws<InvalidOperationException>(() => Cmdline.Parse(ctx, program));

        Assert.Contains("ctx.cmdlineArgs and ctx.appExit", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, program.ParseCount);
    }

    [Fact]
    public void ParseOwnsNoServiceOfItsOwn()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host(["--port", "8080"]));
        var program = new TestProgram(DemoApp.Name, DemoApp.Body(_ => { }));

        Cmdline.Parse(ctx, program);

        // 夹具应用"本该"发布一个 demoStartup；解析器自己不发布任何东西——
        // 上游对这条的措辞是 "no Loader-row or service ownership semantics"。
        Assert.Null(ctx.GetService("demoStartup", strict: false));
    }

    [Fact]
    public void EveryParserReadsTheSameImmutableSnapshot()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host(["--port", "8080"]));
        var first = new TestProgram(DemoApp.Name, DemoApp.Body(_ => { }));
        var second = new TestProgram(DemoApp.Name, DemoApp.Body(_ => { }));

        Cmdline.Parse(ctx, first);
        Cmdline.Parse(ctx, second);

        Assert.Same(first.Seen, second.Seen);
        Assert.Equal(["--port", "8080"], second.Seen);
        Assert.Empty(Exits);
    }

    /// <summary>只为"只给参数"那条用例存在的参数实现。</summary>
    private sealed class StubArgs(params string[] args) : ICmdlineArgs
    {
        private readonly string[] _args = args;

        public IReadOnlyList<string> Get() => _args;
    }
}
