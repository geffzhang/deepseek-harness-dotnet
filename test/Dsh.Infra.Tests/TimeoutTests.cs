namespace Dsh.Infra.Tests;

using Dsh.TestSupport.Time;

/// <summary>
/// 共享超时算术的判据。对应上游 `packages/util/timeout/tests/timeout.spec.ts` 的
/// **21 个 `it`**（`TimeoutReason` 1 ＋ `clampTimeout` 6 ＋ `deadline` 三组 10 ＋
/// `timeoutOf` 3 ＋ 嵌套死线 1），另补 4 条自有。
/// </summary>
/// <remarks>
/// <para>
/// <b>"还没到点"由夹具提供，不由真实时间提供。</b> 上游用 <c>vi.useFakeTimers()</c>；
/// 本仓用 <see cref="ManualTime"/>——一个能手动拨的 <see cref="TimeProvider"/>。
/// 用 <c>Task.Delay(100)</c> 判"100 毫秒后中止"是在赌调度器，而这里的每一条判据
/// 都要判两侧（到点前**没有**中止、到点后**已经**中止），赌一次会连"提前中止"这个
/// 缺陷一起放过：如果实现错误地在 1 毫秒就中止，`await Task.Delay(200)` 之后读到的
/// 仍然是"已中止"。
/// </para>
/// <para>
/// <b>每一次拨表都分成"差一毫秒"与"整点"两步。</b> 这不是啰嗦：`Advance(99ms)` 之后
/// 判"还没中止"是唯一能抓住"武装得太早"的时刻。
/// </para>
/// </remarks>
public sealed class TimeoutTests
{
    // ── TimeoutReason（上游 1 条）───────────────────────────────────────────────

    [Fact]
    public void CarriesTheCodeTheElapsedMsAndTheUpstreamMessage()
    {
        var reason = new TimeoutReason("BASH_TIMEOUT", 100);

        Assert.IsAssignableFrom<Exception>(reason);
        Assert.Equal("BASH_TIMEOUT", reason.Code);
        Assert.Equal(100L, reason.TimeoutMs);
        // 文案逐字照抄上游：`expect(reason.message).toBe('BASH_TIMEOUT after 100ms')`。
        Assert.Equal("BASH_TIMEOUT after 100ms", reason.Message);
    }

    // ── clampTimeout（上游 6 条）───────────────────────────────────────────────

    [Fact]
    public void FillsTheDefaultWhenTheHintIsAbsent()
    {
        Assert.Equal(120_000L, Timeouts.ClampTimeout(null, 120_000, 600_000));
    }

    [Fact]
    public void CapsTheHintAtMax()
    {
        Assert.Equal(600_000L, Timeouts.ClampTimeout(999_999, 120_000, 600_000));
    }

    [Fact]
    public void KeepsAValidHintUnderTheCap()
    {
        Assert.Equal(5_000L, Timeouts.ClampTimeout(5_000, 120_000, 600_000));
    }

    [Fact]
    public void CapsTheDefaultItselfWhenTheDefaultExceedsMax()
    {
        // 上游注释的原话：`min(def, max)` 对"没有提示"这一支同样生效——
        // 配错了的后端默认值也不许突破自己的上界。写成 `hint is null ? def : Min(hint, max)`
        // 在这一条上会给出 900000，而在其他四条上完全一样。
        Assert.Equal(600_000L, Timeouts.ClampTimeout(null, 900_000, 600_000));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void RejectsANonPositiveHintWithTheCallerProvidedName(long hint)
    {
        var named = Assert.Throws<ArgumentOutOfRangeException>(
            () => Timeouts.ClampTimeout(hint, 100, 200, "bash-local: request.timeoutMs"));

        // ⚠️ .NET 的 Argument* 会把 `(Parameter 'x')` 缀在文案后面 ⇒ 判前缀不判整句。
        Assert.StartsWith(
            "bash-local: request.timeoutMs must be a positive finite number",
            named.Message,
            StringComparison.Ordinal);

        var unnamed = Assert.Throws<ArgumentOutOfRangeException>(
            () => Timeouts.ClampTimeout(hint, 100, 200));
        Assert.StartsWith("timeoutMs must be a positive finite number", unnamed.Message, StringComparison.Ordinal);
    }

    // ── deadline · 超时臂（上游 3 条）──────────────────────────────────────────

    [Fact]
    public void AbortsOnTimeoutWithATimeoutReasonAfterTheElapsedMs()
    {
        var time = new ManualTime();
        using var deadline = Timeouts.Deadline(null, 100, "BASH_TIMEOUT", time);

        Assert.False(deadline.Signal.IsAborted);
        time.Advance(TimeSpan.FromMilliseconds(99));
        Assert.False(deadline.Signal.IsAborted);

        time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.True(deadline.Signal.IsAborted);
        var reason = Timeouts.TimeoutOf(deadline.Signal);
        Assert.NotNull(reason);
        Assert.Equal("BASH_TIMEOUT", reason.Code);
        Assert.Equal(100L, reason.TimeoutMs);
    }

    [Fact]
    public void DisposeClearsTheTimerSoNoAbortFiresAfterwards()
    {
        var time = new ManualTime();
        var deadline = Timeouts.Deadline(null, 100, "BASH_TIMEOUT", time);

        deadline.Dispose();
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.False(deadline.Signal.IsAborted);
        Assert.Null(Timeouts.TimeoutOf(deadline.Signal));
    }

    [Fact]
    public void RejectsDelaysThatNodeWouldClampToOneMillisecond()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => Timeouts.Deadline(null, Timeouts.MaxTimerDelayMs + 1, "BASH_TIMEOUT"));

        Assert.StartsWith(
            $"deadline timeoutMs must be a positive finite number no greater than {Timeouts.MaxTimerDelayMs}",
            error.Message,
            StringComparison.Ordinal);
    }

    // ── deadline · 与上游融合（上游 4 条）──────────────────────────────────────

    [Fact]
    public void AbortsOnUpstreamCancellationClassifiedAsNotATimeout()
    {
        var time = new ManualTime();
        var upstream = new AbortController();
        using var deadline = Timeouts.Deadline(upstream.Signal, 60_000, "BASH_TIMEOUT", time);

        upstream.Abort("user cancelled");

        Assert.True(deadline.Signal.IsAborted);
        Assert.Null(Timeouts.TimeoutOf(deadline.Signal));
    }

    [Fact]
    public void CancelWinsWhenItFiresBeforeTheTimeout()
    {
        var time = new ManualTime();
        var upstream = new AbortController();
        using var deadline = Timeouts.Deadline(upstream.Signal, 100, "BASH_TIMEOUT", time);

        upstream.Abort("user cancelled");
        time.Advance(TimeSpan.FromMilliseconds(200));

        Assert.True(deadline.Signal.IsAborted);
        // 合成信号只认**先到**的那一个原因：取消赢了，于是即使计时器后来响了，
        // 也读不到 TimeoutReason。
        Assert.Null(Timeouts.TimeoutOf(deadline.Signal));
        Assert.Equal("user cancelled", deadline.Signal.Reason);
    }

    [Fact]
    public void TimeoutWinsWhenItFiresBeforeUpstreamCancellation()
    {
        var time = new ManualTime();
        var upstream = new AbortController();
        using var deadline = Timeouts.Deadline(upstream.Signal, 100, "WEB_FETCH_TIMEOUT", time);

        time.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal("WEB_FETCH_TIMEOUT", Timeouts.TimeoutOf(deadline.Signal)?.Code);

        // 迟到的上游中止在已经中止的合成信号上是空操作——第一个原因保留。
        upstream.Abort("too late");
        Assert.Equal("WEB_FETCH_TIMEOUT", Timeouts.TimeoutOf(deadline.Signal)?.Code);
    }

    [Fact]
    public void ForwardsAPreAbortedUpstreamSignalImmediately()
    {
        var time = new ManualTime();
        var upstream = new AbortController();
        upstream.Abort("already gone");

        using var deadline = Timeouts.Deadline(upstream.Signal, 60_000, "BASH_TIMEOUT", time);

        Assert.True(deadline.Signal.IsAborted);
        Assert.Null(Timeouts.TimeoutOf(deadline.Signal));
    }

    // ── deadline · timeoutMs <= 0（上游 3 条）──────────────────────────────────

    [Fact]
    public void ArmsNoTimerAndForwardsOnlyTheUpstreamSignal()
    {
        var time = new ManualTime();
        var upstream = new AbortController();
        using var deadline = Timeouts.Deadline(upstream.Signal, 0, "BASH_TIMEOUT", time);

        time.Advance(TimeSpan.FromMilliseconds(1_000_000));
        Assert.False(deadline.Signal.IsAborted);

        upstream.Abort("kill");
        Assert.True(deadline.Signal.IsAborted);
        Assert.Null(Timeouts.TimeoutOf(deadline.Signal));
    }

    [Fact]
    public void ForwardsTheUpstreamSignalItselfOnTheNoTimeoutPath()
    {
        // 上游 `return { signal: upstream ?? … }` 交回的是**同一个**信号，不是包一层。
        // 包一层在行为上几乎一样，但它让"这条路径上没有计时器"变成不可观测。
        var time = new ManualTime();
        var upstream = new AbortController();
        using var deadline = Timeouts.Deadline(upstream.Signal, -5, "BASH_TIMEOUT", time);

        Assert.Same(upstream.Signal, deadline.Signal);
    }

    [Fact]
    public void DisposeDoesNotCancelTheUpstreamSignalOnTheNoTimeoutPath()
    {
        var upstream = new AbortController();
        var deadline = Timeouts.Deadline(upstream.Signal, 0, "BASH_TIMEOUT", new ManualTime());

        deadline.Dispose();

        Assert.False(upstream.Signal.IsAborted);
    }

    [Fact]
    public void ReturnsANeverAbortingSignalWithANoOpDisposerWhenThereIsNoUpstream()
    {
        var time = new ManualTime();
        var deadline = Timeouts.Deadline(null, 0, "BASH_TIMEOUT", time);

        deadline.Dispose();
        time.Advance(TimeSpan.FromMilliseconds(1_000_000));

        Assert.False(deadline.Signal.IsAborted);
        Assert.Null(Timeouts.TimeoutOf(deadline.Signal));
    }

    [Fact]
    public void TreatsANegativeTimeoutTheSameAsZero()
    {
        var time = new ManualTime();
        var deadline = Timeouts.Deadline(null, -5, "BASH_TIMEOUT", time);

        Assert.False(deadline.Signal.IsAborted);
        time.Advance(TimeSpan.FromMilliseconds(1_000_000));
        Assert.False(deadline.Signal.IsAborted);

        deadline.Dispose();
    }

    // ── timeoutOf（上游 3 条）──────────────────────────────────────────────────

    [Fact]
    public void ClassifiesABareReasonCarrierThatHoldsATimeoutReason()
    {
        // 上游 `timeoutOf({ reason })` 收的是任何带 `reason` 字段的载体（多用在被 catch 到的
        // 异常上）。C# 没有鸭子类型 ⇒ 拆成 `TimeoutOf(signal)` 与 `TimeoutOfReason(reason)`
        // 两个名字，语义只有后者一份。
        var reason = new TimeoutReason("WEB_FETCH_TIMEOUT", 50);

        object caught = reason;

        Assert.Same(reason, Timeouts.TimeoutOfReason(caught));
        Assert.Same(reason, Timeouts.TimeoutOfReason(new AggregateException(reason).InnerException));
    }

    [Fact]
    public void ReturnsNullForANonTimeoutReason()
    {
        Assert.Null(Timeouts.TimeoutOfReason(new InvalidOperationException("other")));
        Assert.Null(Timeouts.TimeoutOfReason("user cancelled"));
        Assert.Null(Timeouts.TimeoutOfReason(null));
        Assert.Null(Timeouts.TimeoutOf(null));
    }

    [Fact]
    public void MatchesOnlyTheRequestedCodeWhenOneIsGiven()
    {
        var reason = new TimeoutReason("BASH_TIMEOUT", 100);

        Assert.Same(reason, Timeouts.TimeoutOfReason(reason, "BASH_TIMEOUT"));
        Assert.Null(Timeouts.TimeoutOfReason(reason, "WEB_FETCH_TIMEOUT"));
        Assert.Same(reason, Timeouts.TimeoutOfReason(reason));

        // ⚠️ 上面三条走的是**内部**入口。`TimeoutOf(signal, code)` 那一层是薄壳，
        // 但它才是调用方会用的那一个——不在这里走一遍，把壳上的 `code` 参数吞掉
        // 一条判据都不会红（§197 的 M13 第一次跑正是如此：只红了嵌套死线那一条）。
        var time = new ManualTime();
        using var deadline = Timeouts.Deadline(null, 100, "BASH_TIMEOUT", time);
        time.Advance(TimeSpan.FromMilliseconds(100));

        Assert.Same(Timeouts.TimeoutOf(deadline.Signal), Timeouts.TimeoutOf(deadline.Signal, "BASH_TIMEOUT"));
        Assert.Null(Timeouts.TimeoutOf(deadline.Signal, "WEB_FETCH_TIMEOUT"));
    }

    // ── 嵌套死线（上游 1 条）───────────────────────────────────────────────────

    [Fact]
    public void DoesNotMisclassifyAnOuterDeadlineTimeoutAsTheInnerCode()
    {
        // 传给内层的上游信号**本身就是一条已经超时的死线**。合成信号会保留那个原因，
        // 但按内层自己的码去问必须问不到东西（于是走普通取消路径）。
        var time = new ManualTime();
        var outer = new AbortController();
        outer.Abort(new TimeoutReason("OUTER_TIMEOUT", 30));

        using var inner = Timeouts.Deadline(outer.Signal, 60_000, "BASH_TIMEOUT", time);

        Assert.True(inner.Signal.IsAborted);
        Assert.Null(Timeouts.TimeoutOf(inner.Signal, "BASH_TIMEOUT"));
        Assert.Equal("OUTER_TIMEOUT", Timeouts.TimeoutOf(inner.Signal)?.Code);
    }

    // ── 自有判据 ──────────────────────────────────────────────────────────────

    [Fact]
    public void SharesOneReasonTypeWithTheIdleWatchdog()
    {
        // 上游两半（`deadline` 与 `idleWatchdog`）盖的是同一个 `TimeoutReason`，
        // `timeoutOf` 的一个 `instanceof` 就是靠这条成立。本仓原先把看门狗那一半
        // 叫 `IdleTimeoutException`——若有人再引一个类型，这一条会红。
        Assert.IsAssignableFrom<Exception>(new TimeoutReason("IDLE", 1));
        Assert.Equal("TimeoutReason", typeof(TimeoutReason).Name);

        var time = new ManualTime();
        using var deadline = Timeouts.Deadline(null, 100, "SHARED_CODE", time);
        time.Advance(TimeSpan.FromMilliseconds(100));

        Assert.IsType<TimeoutReason>(Timeouts.TimeoutOf(deadline.Signal));
    }
}