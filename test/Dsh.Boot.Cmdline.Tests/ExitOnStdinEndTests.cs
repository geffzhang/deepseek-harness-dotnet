namespace Dsh.Boot.Cmdline.Tests;

using System.Text;
using Dsh.Cordis;

/// <summary><see cref="Cmdline.ExitOnStdinEnd"/>：EOF 与"启动成功"的先后关系。</summary>
/// <remarks>
/// <para>
/// <b>这一组判的只有一件事：谁先到谁说话。</b> EOF 先到不能立刻退（那会把正在失败的启动
/// 改写成"正常退出 0"）；拆卸先到不能让排队中的检查生效；已经结束的流要在绑定之后补一次检查。
/// 三条都是"不做也不报错，只是退出码不对"的类型。
/// </para>
/// <para>
/// 与上游的一处结构差异：<c>queueMicrotask</c> 在 C# 没有对应物，所以它是接缝
/// （<see cref="CmdlineInternals.Schedule"/>）。用例把它换成自己的队列，于是
/// "绑定 → 拆卸 → 再跑那次检查"这个顺序能被<b>确定地</b>摆出来，而不是靠 sleep 赌。
/// </para>
/// </remarks>
[Collection(CmdlineInternalsCollection.Name)]
public sealed class ExitOnStdinEndTests : CmdlineTestBase
{
    [Fact]
    public async Task EofRequestsExitZeroAndDisposalStopsListening()
    {
        var ctx = new Context();
        var stdin = new FakeStdin();
        CmdlineInternals.Stdin = stdin;
        Cmdline.Provide(ctx, Host([], new ImmediateReady()));

        Cmdline.ExitOnStdinEnd(ctx, "test.stdin");
        Assert.Equal(1, stdin.Listeners);

        stdin.End();
        Assert.Equal([0], Exits);

        await ctx.Fiber.DisposeAsync();

        // 拆卸之后既不再挂监听，也不会因为流又报一次 EOF 而再退一遍。
        Assert.Equal(0, stdin.Listeners);
        Assert.Equal(1, stdin.Removals);
        stdin.End();
        Assert.Equal([0], Exits);
    }

    [Fact]
    public void AnAlreadyEndedStreamIsCaughtByTheDeferredCheck()
    {
        var ctx = new Context();
        var stdin = new FakeStdin { ReadableEnded = true };
        CmdlineInternals.Stdin = stdin;
        Action? deferred = null;
        CmdlineInternals.Schedule = action => deferred = action;
        Cmdline.Provide(ctx, Host([], new ImmediateReady()));

        Cmdline.ExitOnStdinEnd(ctx, "test.stdin");

        // 关键的一半：EOF 事件不会再来第二次，所以结局只能来自那次延迟检查——
        // 而它必须还没跑（否则"先到先说话"就没有意义）。
        Assert.NotNull(deferred);
        Assert.Empty(Exits);

        deferred!();
        Assert.Equal([0], Exits);
    }

    [Fact]
    public async Task DisposalBeforeTheDeferredCheckWins()
    {
        var ctx = new Context();
        var stdin = new FakeStdin { ReadableEnded = true };
        CmdlineInternals.Stdin = stdin;
        Action? deferred = null;
        CmdlineInternals.Schedule = action => deferred = action;
        Cmdline.Provide(ctx, Host([], new ImmediateReady()));

        Cmdline.ExitOnStdinEnd(ctx, "test.stdin");
        await ctx.Fiber.DisposeAsync();

        // 检查照跑，但此时已经拆了：一次"刚绑上就被拆掉"的启动不该留下退出请求。
        deferred!();
        Assert.Empty(Exits);
    }

    [Fact]
    public void TheBindingLeavesBufferedInputForTheTransport()
    {
        // 上游用 `readableFlowing !== true` 证明寿命绑定没把流打开；本仓的接缝在类型上就读不了，
        // 所以判据换成更硬的一条：EOF 之前的字节一个都没少，事后由"传输"读走还是原样。
        var ctx = new Context();
        var stdin = new FakeStdin();
        var frame = Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}\n");
        stdin.Buffered.Write(frame);
        CmdlineInternals.Stdin = stdin;
        Cmdline.Provide(ctx, Host([], new ImmediateReady()));

        Cmdline.ExitOnStdinEnd(ctx, "test.stdin");
        stdin.End();

        Assert.Equal([0], Exits);
        Assert.Equal(frame.Length, stdin.Buffered.Length);
        Assert.Equal(frame, stdin.Buffered.ToArray());
    }

    [Fact]
    public void ExitWaitsForTheLauncherToCommitStartup()
    {
        var ctx = new Context();
        var stdin = new FakeStdin();
        var ready = new ControlledReady();
        CmdlineInternals.Stdin = stdin;
        Cmdline.Provide(ctx, Host([], ready));

        Cmdline.ExitOnStdinEnd(ctx, "test.stdin");
        stdin.End();

        // 到这里只挂了一个"就绪后退出"的回调；启动还没提交，所以一次都不该退。
        Assert.Empty(Exits);
        Assert.Equal(1, ready.Pending);

        ready.Commit();
        Assert.Equal([0], Exits);
    }

    [Fact]
    public void ASingleEofRequestsExitOnlyOnce()
    {
        var ctx = new Context();
        var stdin = new FakeStdin();
        var ready = new ControlledReady();
        CmdlineInternals.Stdin = stdin;
        Cmdline.Provide(ctx, Host([], ready));

        Cmdline.ExitOnStdinEnd(ctx, "test.stdin");

        // 有的流会把同一个监听器连报两次；第二次不该再挂一个就绪回调（否则启动成功后会退两次）。
        // ⚠️ 必须用 EndTwice：FakeStdin.End 先摘再调，用它会变成"在测夹具的 once 语义"，
        // 实测那条版本对"去掉 ended 闸"的变异是全绿的。
        stdin.EndTwice();
        Assert.Equal(1, ready.Pending);

        ready.Commit();
        Assert.Equal([0], Exits);
    }

    [Fact]
    public void AnEndAndTheDeferredCheckOnTheSameStreamRegisterOnlyOnce()
    {
        // `ended` 真正挡的是这条路：绑定之前 EOF 就已经发生过（readableEnded 已真），
        // 于是补了一次延迟检查；而 `once('end')` 的监听器也会被调到。两条路都过 OnEnd，
        // 后到的那个必须什么都不做——否则一次 EOF 会换来两次退出请求。
        var ctx = new Context();
        var stdin = new FakeStdin { ReadableEnded = true };
        Action? deferred = null;
        var ready = new ControlledReady();
        CmdlineInternals.Stdin = stdin;
        CmdlineInternals.Schedule = action => deferred = action;
        Cmdline.Provide(ctx, Host([], ready));

        Cmdline.ExitOnStdinEnd(ctx, "test.stdin");

        stdin.End();
        Assert.Equal(1, ready.Pending);

        deferred!();
        Assert.Equal(1, ready.Pending);

        ready.Commit();
        Assert.Equal([0], Exits);
    }

    [Fact]
    public void FailsLoudWithoutTheLauncherExitRequest()
    {
        CmdlineInternals.Stdin = new FakeStdin();

        var error = Assert.Throws<InvalidOperationException>(
            () => Cmdline.ExitOnStdinEnd(new Context(), "test.stdin"));

        Assert.Contains(
            "the launcher must provide ctx.appExit and ctx.appReady",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FailsLoudWithoutStartupReadiness()
    {
        CmdlineInternals.Stdin = new FakeStdin();
        var ctx = new Context();
        Cmdline.Provide(ctx, Host([]));

        var error = Assert.Throws<InvalidOperationException>(
            () => Cmdline.ExitOnStdinEnd(ctx, "test.stdin"));

        Assert.Contains("ctx.appExit and ctx.appReady", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FailsLoudWithoutAStdinSeam()
    {
        // 没有 stdin 接缝是最容易漏配的一项：上游默认 process.stdin，本仓默认空
        // （没有"不读就能等到 EOF"的实现，见 CmdlineInternals 的说明）。
        var ctx = new Context();
        Cmdline.Provide(ctx, Host([], new ImmediateReady()));

        var error = Assert.Throws<InvalidOperationException>(
            () => Cmdline.ExitOnStdinEnd(ctx, "test.stdin"));

        Assert.Contains("no stdin seam is installed", error.Message, StringComparison.Ordinal);
    }
}
