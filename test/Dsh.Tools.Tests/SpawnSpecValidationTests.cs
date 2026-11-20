using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="SpawnSpecValidation"/> 的判据（上游 <c>spawn.spec.ts</c> 的
/// <c>rejects an invalid grace</c>／<c>throws a stable Error when already aborted</c>／
/// <c>argv validation</c>／<c>abort edge cases</c> 四族）。
/// </summary>
public sealed class SpawnSpecValidationTests
{
    private static SpawnSpecToValidate ValidSpec(double graceMs = 3000, ISpawnAbortSignal? signal = null) =>
        new(["tool.exe", "arg"], graceMs, signal);

    /// <summary>只实现 aborted/reason 两面的最小信号（对齐上游判据里的 bare signal）。</summary>
    private sealed class Signal(bool aborted, object? reason) : ISpawnAbortSignal
    {
        public bool Aborted { get; } = aborted;
        public object? Reason { get; } = reason;
    }

    /// <summary>ToString 会抛的 reason（上游 <c>Symbol.toPrimitive</c> 抛异常的等价物）。</summary>
    private sealed class ThrowingReason
    {
        public override string ToString() => throw new InvalidOperationException("reason formatting must not escape");
    }

    // ── ① 宽限期 ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(2_147_483_648.0)] // MAX + 1
    public void AnInvalidGraceIsRejectedBeforeSpawn(double graceMs)
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() => SpawnSpecValidation.Validate(ValidSpec(graceMs)));
        Assert.Equal(
            "subprocess graceMs must be a positive finite number no greater than 2147483647",
            ex.Message);
    }

    /// <summary>
    /// 常量本身要钉成字面值：若判据只用符号常量，把常量改小会让「边界值」跟着变小而全绿。
    /// </summary>
    [Fact]
    public void TheTimerCeilingIsPinnedToTheSetTimeoutLimit()
    {
        Assert.Equal(2_147_483_647, SpawnSpecValidation.MaxTimerDelayMs);
    }

    [Fact]
    public void TheExactUpperBoundIsAccepted()
    {
        SpawnSpecValidation.Validate(ValidSpec(SpawnSpecValidation.MaxTimerDelayMs));
    }

    [Fact]
    public void AGraceOfOneMillisecondIsAccepted()
    {
        SpawnSpecValidation.Validate(ValidSpec(1.0));
    }

    // ── ② 已中止的信号 ─────────────────────────────────────────────────

    [Fact]
    public void APreAbortedSignalWithAStringReasonReportsThatReason()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(ValidSpec(signal: new Signal(true, "too late"))));
        Assert.Equal("aborted before spawn: too late", ex.Message);
    }

    [Fact]
    public void APreAbortedSignalWithANullReasonUsesTheStableFallback()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(ValidSpec(signal: new Signal(true, null))));
        Assert.Equal("aborted before spawn: aborted", ex.Message);
    }

    [Fact]
    public void AReasonWhoseStringificationThrowsCannotEscapeTheStableBoundary()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(ValidSpec(signal: new Signal(true, new ThrowingReason()))));
        Assert.Equal("aborted before spawn: aborted", ex.Message);
    }

    /// <summary>上游 <c>uses a stable fallback for a reason-less pre-aborted signal</c>。</summary>
    [Fact]
    public void AReasonlessPreAbortedSignalUsesTheStableFallback()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(ValidSpec(signal: new Signal(true, reason: null))));
        Assert.Equal("aborted before spawn: aborted", ex.Message);
    }

    [Fact]
    public void ASignalThatIsNotAbortedDoesNotReject()
    {
        SpawnSpecValidation.Validate(ValidSpec(signal: new Signal(false, "ignored")));
    }

    // ── ③ argv ─────────────────────────────────────────────────────────

    [Fact]
    public void AnEmptyArgvIsRejected()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(new SpawnSpecToValidate([], 3000)));
        Assert.Contains("non-empty program name", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyProgramNameIsRejected()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(new SpawnSpecToValidate([""], 3000)));
        Assert.Contains("non-empty program name", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AValidSpecPassesAllThreeChecks()
    {
        SpawnSpecValidation.Validate(ValidSpec());
    }

    // ── ④ 三条规则的顺序 ───────────────────────────────────────────────

    [Fact]
    public void GraceIsCheckedBeforeAnAbortedSignal()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(new SpawnSpecToValidate([], 0, new Signal(true, "late"))));
        Assert.StartsWith("subprocess graceMs", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAbortedSignalIsCheckedBeforeArgv()
    {
        var ex = Assert.Throws<SpawnSpecValidationException>(() =>
            SpawnSpecValidation.Validate(new SpawnSpecToValidate([], 3000, new Signal(true, "late"))));
        Assert.Equal("aborted before spawn: late", ex.Message);
    }
}
