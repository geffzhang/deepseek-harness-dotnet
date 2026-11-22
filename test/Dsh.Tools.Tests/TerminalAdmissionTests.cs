namespace Dsh.Tools.Tests;

/// <summary>
/// 终端准入规则与会话记账判据（上游 <c>controller.spec.ts</c> 里不碰宿主服务的那部分：
/// 身份／尺寸／标题校验、数量上限、关闭隔离、创建路由）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这些判断必须发生在分配之前。</b> 上游判据用 <c>spawnTerminal</c> 零调用来钉它；
/// 本片没有真 spawn，所以判据钉的是"非法输入在规则层就被拒"这个前提——
/// 规则本身不通过，调用方就走不到分配。
/// </para>
/// <para>
/// <b>⚠️ 错误文本逐字照抄上游</b>：<c>Invalid terminal identity</c>、
/// <c>Terminal dimensions exceed the configured limits</c>、
/// <c>Terminal title must contain 1–120 characters</c>（注意那个 en dash）。
/// 判据按子串匹配，所以文本一改就红。
/// </para>
/// </remarks>
public sealed class TerminalAdmissionTests
{
    private static TerminalConfig Config(int maxCols = 200, int maxRows = 100, int maxTerminals = 8) => new(
        Shell: null,
        ShellCandidates: TerminalConfig.DefaultShellCandidates,
        MaxTerminals: maxTerminals,
        MaxCols: maxCols,
        MaxRows: maxRows,
        Scrollback: 1000,
        MaxBufferedBytes: 2 * 1024 * 1024,
        MaxInputBytes: 64 * 1024,
        DisposeGraceMs: 1000,
        UnattendedTimeoutMs: 7_200_000,
        ActivityPollIntervalMs: 30_000,
        CleanupRetryMs: 60_000);

    [Theory]
    [InlineData("terminal-1")]
    [InlineData("a")]
    [InlineData("_x")]
    [InlineData("ABC_123-def")]
    public void AcceptsWellFormedIdentities(string id)
    {
        Assert.True(TerminalAdmission.IsValidIdentity(id));
        TerminalAdmission.RequireIdentity(id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../terminal")]
    [InlineData("a/b")]
    [InlineData("a b")]
    [InlineData("a.b")]
    [InlineData("终端")]
    public void RejectsMalformedIdentities(string id)
    {
        Assert.False(TerminalAdmission.IsValidIdentity(id));
        var error = Assert.Throws<ArgumentException>(() => TerminalAdmission.RequireIdentity(id));
        Assert.Equal("Invalid terminal identity", error.Message);
    }

    [Fact]
    public void RejectsIdentitiesLongerThanTheUpstreamLimit()
    {
        var allowed = new string('a', TerminalAdmission.MaxIdentityLength);
        var tooLong = new string('a', TerminalAdmission.MaxIdentityLength + 1);

        Assert.True(TerminalAdmission.IsValidIdentity(allowed));
        Assert.False(TerminalAdmission.IsValidIdentity(tooLong));
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(2, 1)]
    [InlineData(200, 100)]
    public void AcceptsDimensionsInsideTheConfiguredLimits(int cols, int rows)
    {
        TerminalAdmission.RequireDimensions(cols, rows, Config());
    }

    [Theory]
    [InlineData(1, 24)]      // 列下限是 2（一列宽没有意义）
    [InlineData(201, 24)]    // 超过 maxCols
    [InlineData(80, 0)]      // 行下限是 1
    [InlineData(80, 101)]    // 超过 maxRows
    public void RejectsDimensionsOutsideTheConfiguredLimits(int cols, int rows)
    {
        var error = Assert.Throws<ArgumentException>(() => TerminalAdmission.RequireDimensions(cols, rows, Config()));
        Assert.Equal("Terminal dimensions exceed the configured limits", error.Message);
    }

    [Fact]
    public void TrimsTheTitleButMeasuresItsLengthBeforeTrimming()
    {
        // 存的是去掉首尾空白之后的值。
        Assert.Equal("finished", TerminalAdmission.RequireTitle("  finished  "));

        // 全空白被拒（trim 后为空）。
        var blank = Assert.Throws<ArgumentException>(() => TerminalAdmission.RequireTitle("  "));
        Assert.Contains("1–120", blank.Message, StringComparison.Ordinal);

        // 长度按**原始**串算：121 个字符拒（哪怕两侧有空白可去）。
        var tooLong = Assert.Throws<ArgumentException>(
            () => TerminalAdmission.RequireTitle(" " + new string('x', 120) + " "));
        Assert.Contains("1–120", tooLong.Message, StringComparison.Ordinal);

        // 恰好 120 个字符（无空白）通过。
        Assert.Equal(new string('x', 120), TerminalAdmission.RequireTitle(new string('x', 120)));
    }

    [Fact]
    public void CountsPendingReservationsTowardTheSessionLimit()
    {
        var ledger = new OwnedSessionLedger();
        var config = Config(maxTerminals: 2);

        ledger.Reserve("a", config.MaxTerminals);
        ledger.Reserve("b", config.MaxTerminals);

        // 两个都还在"待分配"，但名额已满——只看已提交的话，这里会错误地放行第三个。
        Assert.Equal(2, ledger.Occupied);
        var error = Assert.Throws<TerminalAdmission.LimitReachedException>(
            () => ledger.Reserve("c", config.MaxTerminals));
        Assert.Equal(2, error.Limit);
        Assert.Equal("terminal/limit-reached", error.Code);
    }

    [Fact]
    public void CountsFailedAllocationsTowardTheSessionLimitUntilTheirCleanupSucceeds()
    {
        var ledger = new OwnedSessionLedger();
        var config = Config(maxTerminals: 2);

        ledger.Reserve("a", config.MaxTerminals);
        ledger.Fail("a");
        // 分配失败但清理没做完：占位仍在。
        Assert.Equal(1, ledger.Occupied);
        Assert.Single(ledger.Allocations);
        Assert.Empty(ledger.Pending);

        ledger.Reserve("b", config.MaxTerminals);
        // 再要第三个就满了。
        Assert.Throws<TerminalAdmission.LimitReachedException>(() => ledger.Reserve("c", config.MaxTerminals));

        // 清理完成才交还名额。
        ledger.Release("a");
        Assert.Equal(1, ledger.Occupied);
        ledger.Reserve("c", config.MaxTerminals);
        Assert.Equal(2, ledger.Occupied);
    }

    [Fact]
    public void KeepsClosedIdentitiesExcludedAfterTheirTerminalIsRemoved()
    {
        var ledger = new OwnedSessionLedger();
        ledger.Reserve("a", 8);
        ledger.Commit("a");

        ledger.MarkClosed("a");
        ledger.Release("a");

        // 终端已经不在已提交集合里，但关闭事实必须留下——
        // 否则这个身份能被重新创建（判据要求一直拒绝）。
        Assert.Empty(ledger.Committed);
        Assert.True(ledger.IsClosed("a"));
        var error = Assert.Throws<TerminalAdmission.UnavailableException>(() => ledger.RequireOpen("a"));
        Assert.Equal("Terminal was closed in this Session", error.Message);
        Assert.Equal("terminal/unavailable", error.Code);
    }

    [Fact]
    public void RoutesRepeatedAndConcurrentCreationWithoutReallocating()
    {
        var ledger = new OwnedSessionLedger();

        Assert.Equal(TerminalAdmissionRoute.Fresh, ledger.Route("a"));

        ledger.Reserve("a", 8);
        // 还在分配中：第二个同身份请求应当等那一个，而不是再分配一次。
        Assert.Equal(TerminalAdmissionRoute.AwaitPending, ledger.Route("a"));

        ledger.Commit("a");
        // 已提交：直接返回既有终端。
        Assert.Equal(TerminalAdmissionRoute.AlreadyCommitted, ledger.Route("a"));

        // 别的身份不受影响。
        Assert.Equal(TerminalAdmissionRoute.Fresh, ledger.Route("b"));
    }

    [Fact]
    public void AbandonsAReservationWithoutOccupyingASeat()
    {
        var ledger = new OwnedSessionLedger();
        ledger.Reserve("a", 1);
        Assert.Equal(1, ledger.Occupied);

        // 预留被放弃（例如请求在分配前被取消）：名额交还，且不算失败占位。
        ledger.Abandon("a");
        Assert.Equal(0, ledger.Occupied);
        Assert.Empty(ledger.Allocations);
        ledger.Reserve("b", 1);
        Assert.Equal(1, ledger.Occupied);
    }
}
