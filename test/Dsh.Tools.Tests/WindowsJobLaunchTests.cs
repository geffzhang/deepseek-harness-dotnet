using System.Text.Json.Nodes;
using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="WindowsJobLaunch"/> 的判据（上游 <c>windows-job.spec.ts</c> 的
/// <c>Windows parent runner contract</c> 里那 20 余条：本片落**事件编排**，用
/// <see cref="FakeProcess"/> 驱动，零真 IPC、零真进程）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这次开事件面是自然的（§489 判过「为测试开缝」不可接受）。</b> §489 的结论针对的是
/// 「把整个 <c>ChildProcess</c> 抄成接口」；§507 换个切法——只抽象 <c>launchWindowsJob</c>
/// **真的订阅的那五类事件 ＋ 真的读的那四个成员**。§507 逐行数过 <c>windows-job.ts:125–247</c>，
/// 一个不多、一个不少。于是「在真实调用点自然成立」这条前置有**可验证的检查方式**：
/// 列出上游用法清单，看接口有没有多也没少。
/// </para>
/// <para>
/// <b>⚠️ 一次 vs 多次订阅是契约。</b> <c>message</c> 用 <c>on</c>（可多次），其余四类用 <c>once</c>。
/// 假进程把两者分开记，判据才能钉「重复的 <c>exit</c> 不该再触发一次」。
/// </para>
/// </remarks>
public sealed class WindowsJobLaunchTests
{
    /// <summary>可编程的假 runner 进程：事件由判据手动触发。</summary>
    private sealed class FakeProcess : IWindowsJobProcess
    {
        public bool Connected { get; set; } = true;
        public Dictionary<int, object?> Stdio { get; } = [];
        public List<object> Sent { get; } = [];
        public List<string> Killed { get; } = [];

        private Action<object?>? _message;
        private Action? _spawn;
        private Action<Exception>? _error;
        private Action<int?, string?>? _exit;
        private Action? _disconnect;

        public bool ThrowOnSend { get; set; }
        public Exception? SendError { get; set; }

        public object? GetStdio(int descriptor) => Stdio.GetValueOrDefault(descriptor);

        public void Send(object message, Action<Exception?> callback)
        {
            if (ThrowOnSend)
            {
                throw new InvalidOperationException("send threw");
            }

            Sent.Add(message);
            callback(SendError);
        }

        public void OnMessage(Action<object?> handler) => _message = handler;

        public void OnSpawn(Action handler) => _spawn = handler;

        public void OnError(Action<Exception> handler) => _error = handler;

        public void OnExit(Action<int?, string?> handler) => _exit = handler;

        public void OnDisconnect(Action handler) => _disconnect = handler;

        public void Kill(string signal) => Killed.Add(signal);

        // ── 驱动 ───────────────────────────────────────────────────────
        public void EmitSpawn() => _spawn?.Invoke();

        public void EmitMessage(JsonNode? value) => _message?.Invoke(value);

        public void EmitError(Exception error) => _error?.Invoke(error);

        public void EmitExit(int? code, string? signal) => _exit?.Invoke(code, signal);

        public void EmitDisconnect() => _disconnect?.Invoke();

        /// <summary>上游 <c>FakeChild.exit()</c>：先 exit 再 disconnect，并把 connected 置 false。</summary>
        public void Exit(int? code, string? signal)
        {
            EmitExit(code, signal);
            Connected = false;
            EmitDisconnect();
        }
    }

    /// <summary>
    /// 有界地等一个任务「以失败告终」，2 秒内没结算就判失败——**不让挂死变成整轮超时**。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条辅助是变异实测逼出来的（§507）。</b> 最初所有失败路径判据都直接
    /// <c>await Assert.ThrowsAnyAsync(...)</c>，而有一类变异会让 <c>rangeExit</c> **永不结算**
    /// （比如「spawn 之后的 error 只拒 direct、不拒 range」）——那时 <c>await</c> 就永远挂着，
    /// 判据既不红也不绿，整轮跑成一个 TIMEOUT。**「挂死」不是判别性证据**：它证明不了判据在
    /// 正常路径上的分辨力，只是把测试变成一次超时。所以失败路径一律走这个有界等待，
    /// 挂住就当场判「没按预期失败」。
    /// </remarks>
    private static async Task<Exception> FailsWithin(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.True(ReferenceEquals(winner, task), "任务在 2 秒内没有结算（预期它失败）");
        return await Assert.ThrowsAnyAsync<Exception>(() => task);
    }

    private static WindowsJobLaunchSpec Spec(bool stdinIsIgnore = false, bool control = false) =>
        new("C:\\target", stdinIsIgnore, control);

    private static IReadOnlyDictionary<string, string> Env() =>
        new Dictionary<string, string>(StringComparer.Ordinal) { ["TARGET"] = "yes" };

    private static JsonNode TargetExit(long exitCode) =>
        new JsonObject { ["type"] = "target-exit", ["exitCode"] = exitCode };

    private static JsonNode StartFailure(string name, string message, string? code = null)
    {
        var error = new JsonObject { ["name"] = name, ["message"] = message };
        if (code is not null)
        {
            error["code"] = code;
        }

        return new JsonObject { ["type"] = "error", ["error"] = error };
    }

    // ── 正常路径 ───────────────────────────────────────────────────────

    /// <summary>上游：maps target-exit to direct outcome and clean close to range quiescence。</summary>
    [Fact]
    public async Task ATargetExitResolvesDirectAndACleanCloseSettlesTheRange()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        process.EmitMessage(TargetExit(7));
        var outcome = await launch.Direct;
        Assert.Equal(new SubprocessOutcome(7, null), outcome);

        process.Exit(0, null);
        await launch.Owner.WaitForExitAsync();
    }

    /// <summary>上游：accepts a private result delivered after process exit without waiting for stdio close。</summary>
    [Fact]
    public async Task ADirectResultMayArriveAfterTheProcessExits()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        // 先 exit（0，正常），此时还没结果 ⇒ 不许结算。
        process.EmitExit(0, null);
        Assert.False(launch.Owner.WaitForExitAsync().IsCompleted);

        // 结果随后到 ⇒ 两条都完成。
        process.EmitMessage(TargetExit(0));
        Assert.Equal(new SubprocessOutcome(0, null), await launch.Direct);
        await launch.Owner.WaitForExitAsync();
    }

    /// <summary>上游：rejects a clean exit when private IPC disconnects without a result。</summary>
    [Fact]
    public async Task ACleanExitWithADisconnectButNoResultIsAFailure()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        process.EmitDisconnect();
        process.EmitExit(0, null);

        var failure = await FailsWithin(launch.Owner.WaitForExitAsync());
        Assert.Contains("before proving its managed range empty", failure.Message, StringComparison.Ordinal);
    }

    // ── 退出状态三种写法 ───────────────────────────────────────────────

    [Theory]
    [InlineData(127, null, "exit code 127")]
    [InlineData(null, "SIGKILL", "signal SIGKILL")]
    [InlineData(null, null, "without an exit status")]
    public async Task AnAbnormalRunnerExitNamesItsStatus(int? exitCode, string? signal, string expected)
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        process.EmitExit(exitCode, signal);

        var failure = await FailsWithin(launch.Owner.WaitForExitAsync());
        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
    }

    /// <summary>上游：latches target-exit while stdio drains and leaves later runner failure to waitForExit。</summary>
    [Fact]
    public async Task ALatchedTargetExitKeepsItsOutcomeEvenWhenTheRunnerThenFails()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        process.EmitMessage(TargetExit(7));
        Assert.Equal(new SubprocessOutcome(7, null), await launch.Direct);

        // runner 以 127 退出：direct 已经落定，不受影响；但排空失败。
        process.EmitExit(127, null);
        var failure = await FailsWithin(launch.Owner.WaitForExitAsync());
        Assert.Contains("exit code 127", failure.Message, StringComparison.Ordinal);
    }

    // ── 启动失败与取消还原 ─────────────────────────────────────────────

    /// <summary>上游：maps errors and restores raw start-cancellation reasons from the parent latch。</summary>
    [Fact]
    public async Task AStartCancellationIsRestoredToTheOriginalReason()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        var reason = new InvalidOperationException("caller aborted");
        launch.Owner.Signal("SIGTERM", reason);

        process.EmitMessage(StartFailure("Error", "subprocess target start was cancelled"));

        var failure = await FailsWithin(launch.Direct);
        Assert.Same(reason, failure);
    }

    /// <summary>上游：preserves a strict provider error after a termination request。</summary>
    [Fact]
    public async Task AStrictProviderErrorIsNotReplacedByTheCancellationReason()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        launch.Owner.Signal("SIGTERM", new InvalidOperationException("reason"));
        process.EmitMessage(StartFailure("Error", "missing", "ENOENT"));

        var failure = await FailsWithin(launch.Direct);
        Assert.NotEqual("reason", failure.Message);
    }

    /// <summary>上游：fails closed on malformed/duplicate result。</summary>
    [Fact]
    public async Task ADuplicateDirectResultFailsClosedAndKillsTheRunner()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        process.EmitMessage(TargetExit(0));
        process.EmitMessage(TargetExit(0));

        await FailsWithin(launch.Owner.WaitForExitAsync());
        Assert.Equal(["SIGKILL"], process.Killed);
    }

    /// <summary>上游：fails closed on a malformed result（<c>exitCode: -1</c>）。</summary>
    [Fact]
    public async Task AMalformedDirectResultFailsClosed()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        process.EmitMessage(TargetExit(-1));

        var failure = await FailsWithin(launch.Direct);
        Assert.Contains("target-exit", failure.Message, StringComparison.Ordinal);
        Assert.Equal(["SIGKILL"], process.Killed);
    }

    // ── error 的两种时机 ───────────────────────────────────────────────

    /// <summary>上游：fails closed on runner spawn error——<c>spawn</c> 之前的 <c>error</c> 只拒 direct。</summary>
    [Fact]
    public async Task AnErrorBeforeSpawnRejectsOnlyTheDirectResult()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());

        var spawnError = new IOException("runner executable missing");
        process.EmitError(spawnError);

        Assert.Same(spawnError, await FailsWithin(launch.Direct));
        // 没有范围要等 ⇒ 直接结算。
        await launch.Owner.WaitForExitAsync();
    }

    /// <summary><c>spawn</c> 之后的 <c>error</c> 两条都拒。</summary>
    [Fact]
    public async Task AnErrorAfterSpawnRejectsBothDirectAndRange()
    {
        var process = new FakeProcess();
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());
        process.EmitSpawn();

        var error = new IOException("runner failed after spawn");
        process.EmitError(error);

        Assert.Same(error, await FailsWithin(launch.Direct));
        Assert.Same(error, await FailsWithin(launch.Owner.WaitForExitAsync()));
    }

    // ── start 消息 ─────────────────────────────────────────────────────

    /// <summary>上游：isolates runner stdio、carries target stdio on fd 4 through fd 6、sends cwd/env。</summary>
    [Fact]
    public void ASpawnSendsTheStartMessageWithCwdAndEnvironment()
    {
        var process = new FakeProcess();
        _ = WindowsJobLaunch.Launch(process, Spec(), Env());

        process.EmitSpawn();

        var start = Assert.IsType<WindowsStartRequest>(Assert.Single(process.Sent));
        Assert.Equal("C:\\target", start.Cwd);
        Assert.Equal("yes", start.Env["TARGET"]);
        Assert.Null(start.Control);
    }

    [Fact]
    public void AControlRequestIsCarriedIntoTheStartMessage()
    {
        var process = new FakeProcess();
        _ = WindowsJobLaunch.Launch(process, Spec(control: true), Env());

        process.EmitSpawn();

        var start = Assert.IsType<WindowsStartRequest>(Assert.Single(process.Sent));
        Assert.Equal("pipe", start.Control);
    }

    /// <summary>上游：fails closed on start-send error。</summary>
    [Fact]
    public async Task AStartSendFailureFailsBothAndKillsTheRunner()
    {
        var process = new FakeProcess { SendError = new IOException("IPC send failed") };
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());

        process.EmitSpawn();

        await FailsWithin(launch.Direct);
        await FailsWithin(launch.Owner.WaitForExitAsync());
        Assert.Equal(["SIGKILL"], process.Killed);
    }

    [Fact]
    public async Task AThrownStartSendFailsBothAndKillsTheRunner()
    {
        var process = new FakeProcess { ThrowOnSend = true };
        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());

        process.EmitSpawn();

        await FailsWithin(launch.Direct);
        Assert.Equal(["SIGKILL"], process.Killed);
    }

    // ── 目标流与 stdin ─────────────────────────────────────────────────

    /// <summary>上游：carries a null-device fd 4 for ignored stdin。</summary>
    [Fact]
    public void AnIgnoredStdinYieldsNoStdinHandle()
    {
        var process = new FakeProcess();
        process.Stdio[4] = "the-carrier";
        process.Stdio[5] = "out";
        process.Stdio[6] = "err";

        var launch = WindowsJobLaunch.Launch(process, Spec(stdinIsIgnore: true), Env());

        Assert.Null(launch.Stdin);
        Assert.Equal("out", launch.Stdout);
        Assert.Equal("err", launch.Stderr);
    }

    [Fact]
    public void APipedStdinYieldsTheFdFourHandle()
    {
        var process = new FakeProcess();
        process.Stdio[4] = "the-carrier";

        var launch = WindowsJobLaunch.Launch(process, Spec(), Env());

        Assert.Equal("the-carrier", launch.Stdin);
    }
}
