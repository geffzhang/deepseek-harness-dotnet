namespace Dsh.Tools.Tests;

/// <summary>
/// terminal-bash 配置判据（上游 <c>terminal-bash/tests/config.spec.ts</c>，86 行全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 错误文案逐字抄上游。</b> 校验的报错信息是配置面唯一可观察的契约，
/// 差一个词就是另一种诊断。
/// <para>
/// <b>⚠️ 检查顺序也是判据。</b> 一次给多个错时命中哪条由上游的检查顺序决定，
/// 所以「先 backendType 后 shellPath」「数值字段在组合界之前」都要有正对照。
/// </para>
/// </remarks>
public sealed class TerminalBashConfigTests
{
    // init-only 属性不能在对象构造后改，改用「带 override 的工厂」。
    private static TerminalBashConfig Make(
        string? backendType = "shell",
        TerminalShellDialect? dialect = TerminalShellDialect.Bash,
        string? shellPath = "/bin/bash",
        IReadOnlyList<string>? shellArgs = null,
        double? rows = 40,
        double? cols = 160,
        double? scrollbackLines = 100,
        double? scrollbackMaxBytes = 1024,
        double? maxReadBytes = 512,
        double? pollIntervalMs = 10,
        double? exactProbeAfterMs = 20,
        double? idleSilenceMs = 100,
        double? handoffGraceMs = 50,
        double? promptTailGraceMs = 0,
        double? timeoutMs = 1000,
        double? disposeGraceMs = 100) => new()
    {
        BackendType = backendType,
        ShellDialect = dialect,
        ShellPath = shellPath,
        ShellArgs = shellArgs ?? [],
        Rows = rows,
        Cols = cols,
        ScrollbackLines = scrollbackLines,
        ScrollbackMaxBytes = scrollbackMaxBytes,
        MaxReadBytes = maxReadBytes,
        PollIntervalMs = pollIntervalMs,
        ExactProbeAfterMs = exactProbeAfterMs,
        IdleSilenceMs = idleSilenceMs,
        HandoffGraceMs = handoffGraceMs,
        PromptTailGraceMs = promptTailGraceMs,
        TimeoutMs = timeoutMs,
        DisposeGraceMs = disposeGraceMs,
    };

    // ── validateConfig ────────────────────────────────────────────────

    [Fact]
    public void AcceptsResolvedPositiveBounds()
    {
        TerminalBashConfigRules.Validate(Make());
    }

    [Fact]
    public void RejectsEmptyNamesInvalidNumbersAndAReadCapAboveRetention()
    {
        var backend = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(backendType: "")));
        Assert.Contains("backendType", backend.Message, StringComparison.Ordinal);

        var path = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(shellPath: "")));
        Assert.Contains("shellPath", path.Message, StringComparison.Ordinal);

        var zero = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(rows: 0)));
        Assert.Contains("rows", zero.Message, StringComparison.Ordinal);
        Assert.Contains("must be a positive safe integer", zero.Message, StringComparison.Ordinal);

        var fractional = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(rows: 1.5)));
        Assert.Contains("rows", fractional.Message, StringComparison.Ordinal);

        var cap = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(maxReadBytes: 2048)));
        Assert.Contains("must not exceed", cap.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAHandoffGraceShorterThanOneReadinessPoll()
    {
        var shortGrace = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(handoffGraceMs: 9, pollIntervalMs: 10)));
        Assert.Contains("handoffGraceMs must be at least pollIntervalMs", shortGrace.Message, StringComparison.Ordinal);

        // 恰好等于一个轮询就收。
        TerminalBashConfigRules.Validate(Make(handoffGraceMs: 10, pollIntervalMs: 10));
    }

    [Fact]
    public void AcceptsPromptTailGraceAtZeroButRejectsNegativeOrFractional()
    {
        TerminalBashConfigRules.Validate(Make(promptTailGraceMs: 0));
        TerminalBashConfigRules.Validate(Make(promptTailGraceMs: 2000, pollIntervalMs: 10));

        var negative = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(promptTailGraceMs: -1)));
        Assert.Contains("promptTailGraceMs must be a non-negative safe integer", negative.Message, StringComparison.Ordinal);

        var fractional = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(promptTailGraceMs: 1.5)));
        Assert.Contains("promptTailGraceMs must be a non-negative safe integer", fractional.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsPromptTailGraceAtZeroOrAtLeastOneReadinessPoll()
    {
        var tooShort = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(promptTailGraceMs: 5, pollIntervalMs: 10)));
        Assert.Contains("promptTailGraceMs must be zero or at least pollIntervalMs", tooShort.Message, StringComparison.Ordinal);

        TerminalBashConfigRules.Validate(Make(promptTailGraceMs: 10, pollIntervalMs: 10));
        TerminalBashConfigRules.Validate(Make(promptTailGraceMs: 0, pollIntervalMs: 10));
    }

    [Fact]
    public void RejectsAValueBeyondTheSafeIntegerUpperBound()
    {
        // 上游 `Number.isSafeInteger`：2^53 是整数但不是**安全**整数（JS 无法精确表示）。
        // 若去掉 `Math.Abs(value) <= MaxSafeInteger` 这一格，这里会被误收。
        var failure = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(rows: 9007199254740992d)));
        Assert.Contains("rows", failure.Message, StringComparison.Ordinal);
        Assert.Contains("must be a positive safe integer", failure.Message, StringComparison.Ordinal);

        // 恰好 2^53−1 收（正对照，证明卡的是上界而不是"很大"）。
        TerminalBashConfigRules.Validate(Make(rows: 9007199254740991d,
            scrollbackMaxBytes: 2048, maxReadBytes: 1024));
    }

    [Fact]
    public void RejectsNegativeValues()
    {
        // 上游判 `value <= 0`；放宽成 `value != 0` 会让负数蒙混过关。
        var failure = Assert.Throws<ArgumentException>(
            () => TerminalBashConfigRules.Validate(Make(rows: -1)));
        Assert.Contains("rows", failure.Message, StringComparison.Ordinal);
        Assert.Contains("must be a positive safe integer", failure.Message, StringComparison.Ordinal);
    }

    // ── resolveConfig ─────────────────────────────────────────────────

    [Fact]
    public void DefaultsBashArgvToTheInteractiveProfileFreeForm()
    {
        var resolved = TerminalBashConfigRules.Resolve(new TerminalBashConfig
        {
            BackendType = "shell",
            Rows = 24,
            Cols = 80,
        });

        Assert.Equal(TerminalShellDialect.Bash, resolved.ShellDialect);
        Assert.Equal(TerminalBashConfigRules.DefaultBashShell, resolved.ShellPath);
        Assert.Equal(new[] { "--noprofile", "--norc", "-i" }, resolved.ShellArgs);
    }

    [Fact]
    public void DefaultsPwshArgvAndUsesTheInjectedExecutableResolver()
    {
        // 本仓不 spawn PowerShell ⇒ 路径解析必须注入（默认缝抛 NotSupportedException）。
        var resolved = TerminalBashConfigRules.Resolve(
            new TerminalBashConfig
            {
                BackendType = "shell",
                ShellDialect = TerminalShellDialect.Pwsh,
                Rows = 24,
                Cols = 80,
            },
            () => "/resolved/pwsh");

        Assert.Equal(TerminalShellDialect.Pwsh, resolved.ShellDialect);
        Assert.Equal("/resolved/pwsh", resolved.ShellPath);
        Assert.Equal(new[] { "-NoLogo", "-NoProfile" }, resolved.ShellArgs);
    }

    [Fact]
    public void AnExplicitShellSpecificationWinsOverDialectDefaults()
    {
        var resolved = TerminalBashConfigRules.Resolve(
            new TerminalBashConfig
            {
                BackendType = "shell",
                ShellDialect = TerminalShellDialect.Pwsh,
                ShellPath = "/custom/pwsh",
                ShellArgs = ["-NoProfile"],
                Rows = 24,
                Cols = 80,
            },
            () => "/resolved/pwsh");

        Assert.Equal("/custom/pwsh", resolved.ShellPath);
        Assert.Equal(new[] { "-NoProfile" }, resolved.ShellArgs);
    }

    [Fact]
    public void EmptyShellValuesAreUnsetSoDialectDefaultsSurviveMaterialization()
    {
        // Schemastery 把缺席的可选数组 materialize 成 []；空串/空数组都必须当未设。
        var resolved = TerminalBashConfigRules.Resolve(new TerminalBashConfig
        {
            BackendType = "shell",
            ShellDialect = TerminalShellDialect.Bash,
            ShellPath = "",
            ShellArgs = [],
            Rows = 24,
            Cols = 80,
        });

        Assert.Equal(TerminalBashConfigRules.DefaultBashShell, resolved.ShellPath);
        Assert.Equal(new[] { "--noprofile", "--norc", "-i" }, resolved.ShellArgs);
    }

    [Fact]
    public void ValidatesTheEffectiveShellPathNotOnlyTheRawOne()
    {
        // resolve 填出 /bin/bash 后应能通过完整校验（raw 的 shellPath 是缺席的）。
        TerminalBashConfigRules.Validate(TerminalBashConfigRules.Resolve(
            Make(shellPath: null, rows: 24, cols: 80)));

        // 方言解析出的路径也必须是非空的：默认缝抛、注入空串则校验拒。
        Assert.Throws<NotSupportedException>(() => TerminalBashConfigRules.Resolve(
            Make(shellPath: null, dialect: TerminalShellDialect.Pwsh, rows: 24, cols: 80)));

        var emptyResolved = TerminalBashConfigRules.Resolve(
            Make(shellPath: null, dialect: TerminalShellDialect.Pwsh, rows: 24, cols: 80),
            () => "");
        Assert.Throws<ArgumentException>(() => TerminalBashConfigRules.Validate(emptyResolved));
    }
}
