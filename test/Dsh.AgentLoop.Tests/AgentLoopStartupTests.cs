namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 配置启动失败的上报（上游 <c>agent-loop/index.ts</c> 的 <c>reportConfiguredStartupFailure</c>
/// 与 <c>declare module</c> 里那条事件）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片能在造出代理之前立住。</b> 上游那条路径的输入只有四样：配置标签、动作
/// （<c>restore</c> / <c>resume</c>）、精确身份、失败原因；其余全是"写一句日志 + 派发一次
/// 事件"。判据因此不需要 <c>ReactLoopAgent</c>，而它防的三件事都是**静默**的：
/// 名字拼错没人收、所有权关了还照报、一条坏监听器把别的监听器和调用方一起拖下水。
/// </para>
/// <para>
/// <b>上游没有一条用例只判它。</b> 它经由 <c>config-session-id.spec.ts</c> 的端到端用例
/// 间接观察（"失败的启动会通知按身份等的消费者"），而那些用例要真代理。按 §179 的理由
/// 本仓自己立判据：上游没有能红的用例时，本仓补一条。
/// </para>
/// </remarks>
public sealed class AgentLoopStartupTests
{
    private static (Context Ctx, WarningSink Warnings, FactoryOwnership Ownership, ConfiguredStartupFailureReporter Reporter) Start()
    {
        var ctx = new Context();
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);
        var ownership = new FactoryOwnership(ctx.Fiber);
        return (ctx, warnings, ownership, new ConfiguredStartupFailureReporter(ctx, ownership));
    }

    [Fact]
    public void UsesTheUpstreamEventName()
    {
        // 订阅方按字面量订阅；这里拼错一个字谁都不报错，只是永远没人收到。
        Assert.Equal("agent-loop/config-start-failed", AgentLoopEventNames.ConfigStartFailed);
    }

    [Fact]
    public void ReportsTheFailureWithTheUpstreamWording()
    {
        var (_, warnings, _, reporter) = Start();

        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));

        Assert.Equal("agent \"main\": config-driven restore of \"s-1\" failed: boom", Assert.Single(warnings.Messages));
    }

    [Fact]
    public void ReportsAResumeActionWithItsOwnName()
    {
        // 与上一条是一对：把两个动作名写成同一个常量，只有其中一条会红。
        var (_, warnings, _, reporter) = Start();

        reporter.Report("worker", ConfiguredStartupAction.Resume, new SessionId("s-2"), new InvalidOperationException("boom"));

        Assert.Equal("agent \"worker\": config-driven resume of \"s-2\" failed: boom", Assert.Single(warnings.Messages));
    }

    [Fact]
    public async Task AnInactiveOwnershipSuppressesBothTheLogAndTheEvent()
    {
        var (ctx, warnings, ownership, reporter) = Start();
        var heard = new List<ConfigStartFailedPayload>();
        ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
        {
            heard.Add((ConfigStartFailedPayload)args[0]!);
            return null;
        });

        // 拆解期间被取消的启动尝试必须安静：报出去会把正常停机读成一串故障。
        var fiber = ctx.Plugin(new Plugin((_, _) => Effect.None.Instance, name: "owner"));
        var disowned = new ConfiguredStartupFailureReporter(ctx, new FactoryOwnership(fiber));
        await fiber.DisposeAsync();

        disowned.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));

        Assert.Empty(warnings.Messages);
        Assert.Empty(heard);
        // 正对照：同一个上报器换一份还活着所有权时两样都会发生。
        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));
        Assert.Single(warnings.Messages);
        Assert.Single(heard);
        Assert.True(ownership.IsActive());
    }

    [Fact]
    public void TheEventCarriesTheExactIdentityAndTheOriginalError()
    {
        var (ctx, _, _, reporter) = Start();
        var error = new InvalidOperationException("persist failed");
        var heard = new List<ConfigStartFailedPayload>();
        ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
        {
            heard.Add((ConfigStartFailedPayload)args[0]!);
            return null;
        });

        reporter.Report("main", ConfiguredStartupAction.Resume, new SessionId("s-9"), error);

        var payload = Assert.Single(heard);
        Assert.Equal(new SessionId("s-9"), payload.SessionId);
        Assert.Same(error, payload.Error);
    }

    [Fact]
    public void ANullErrorIsReportedAsUndefinedLikeTheUpstreamString()
    {
        // 上游是 String(undefined) === 'undefined'；本仓的 RenderChain(null) 会给 'null'。
        // 这句话是日志里唯一能区分"没带原因"与"原因就是字符串 null"的地方。
        var (_, warnings, _, reporter) = Start();

        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), error: null);

        Assert.Equal("agent \"main\": config-driven restore of \"s-1\" failed: undefined", Assert.Single(warnings.Messages));
    }

    [Fact]
    public void AThrowingListenerIsContainedAndDoesNotStarveLaterListeners()
    {
        var (ctx, warnings, _, reporter) = Start();
        var heard = new List<string>();
        ctx.On(AgentLoopEventNames.ConfigStartFailed, _ => throw new InvalidOperationException("sync listener"));
        ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
        {
            heard.Add(((ConfigStartFailedPayload)args[0]!).SessionId.Value);
            return null;
        });

        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));

        Assert.Equal(["s-1"], heard);
        Assert.Contains(
            warnings.Messages,
            message => message == "agent \"main\": config-start-failed listener threw: sync listener");
    }

    [Fact]
    public void ARejectedListenerTaskIsLoggedAsRejectedNotThrown()
    {
        var (ctx, warnings, _, reporter) = Start();
        // 不用 RunContinuationsAsynchronously：接了它，续体落在别的线程上，
        // 断言就可能与那条日志并发——红的是测试自己的竞态，不是实现。
        var rejection = new TaskCompletionSource();
        ctx.On(AgentLoopEventNames.ConfigStartFailed, _ => rejection.Task);

        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));
        rejection.SetException(new InvalidOperationException("async listener"));

        Assert.Contains(
            warnings.Messages,
            message => message == "agent \"main\": config-start-failed listener rejected: async listener");
        Assert.DoesNotContain(warnings.Messages, message => message.Contains("listener threw", StringComparison.Ordinal));
    }

    [Fact]
    public void TheFailureWarningComesBeforeTheListenerWarnings()
    {
        var (ctx, warnings, _, reporter) = Start();
        ctx.On(AgentLoopEventNames.ConfigStartFailed, _ => throw new InvalidOperationException("sync listener"));

        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));

        Assert.Collection(
            warnings.Messages,
            first => Assert.Equal("agent \"main\": config-driven restore of \"s-1\" failed: boom", first),
            second => Assert.Equal("agent \"main\": config-start-failed listener threw: sync listener", second));
    }

    [Fact]
    public void AListenerRegisteredDuringDispatchDoesNotHearThisReport()
    {
        var (ctx, _, _, reporter) = Start();
        var late = new List<string>();
        ctx.On(AgentLoopEventNames.ConfigStartFailed, _ =>
        {
            ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
            {
                late.Add(((ConfigStartFailedPayload)args[0]!).SessionId.Value);
                return null;
            });
            return null;
        });

        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));

        Assert.Empty(late);

        // 正对照：下一次派发它就在了——否则"没听见"可能只是那条注册根本没生效。
        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));
        Assert.Equal(["s-1"], late);
    }

    [Fact]
    public void AHostileErrorRendersWithoutEscapingTheReport()
    {
        var (_, warnings, _, reporter) = Start();

        reporter.Report("main", ConfiguredStartupAction.Restore, new SessionId("s-1"), new HostileValue());

        // 本函数喂日志，任何东西都不许逃出去；塌掉的只有那一帧。
        Assert.Contains(
            warnings.Messages,
            message => message.EndsWith("<unrenderable value>", StringComparison.Ordinal));
    }

    [Fact]
    public void ListenerFailuresKeepTheConfigLabelSoTheEntryCanBeFound()
    {
        // 两条监听器警告都要带 `agent "<id>": ` 前缀：丢一边就够让日志里那条线索断掉。
        var (ctx, warnings, _, reporter) = Start();
        ctx.On(AgentLoopEventNames.ConfigStartFailed, _ => throw new InvalidOperationException("sync listener"));

        reporter.Report("nightly", ConfiguredStartupAction.Restore, new SessionId("s-1"), new InvalidOperationException("boom"));

        Assert.All(warnings.Messages, message => Assert.StartsWith("agent \"nightly\": ", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReportsCanBeSentSynchronouslyFromAnyThread()
    {
        // 上报是启动期收尾路径上的一步，会在工作线程上跑：它不许对上下文有线程亲和的假设。
        var (_, warnings, _, reporter) = Start();

        await Task.Run(() => reporter.Report(
            "main",
            ConfiguredStartupAction.Restore,
            new SessionId("s-1"),
            new InvalidOperationException("boom")));

        Assert.Single(warnings.Messages);
    }

    /// <summary>一个连 <see cref="object.ToString"/> 都会抛的捕获值（上游那种 hostile value）。</summary>
    private sealed class HostileValue
    {
        public override string ToString() => throw new InvalidOperationException("hostile");
    }
}
