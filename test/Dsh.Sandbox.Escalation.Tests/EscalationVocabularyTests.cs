namespace Dsh.Sandbox.Escalation.Tests;

using Dsh.Session;

/// <summary>
/// 升级词表：严格更宽的阶梯、封闭的目标词表、配对校验、三段给模型看的文案。
/// 上游 <c>escalation.spec.ts</c> 的四个 <c>describe</c> 里前三个（7 个 <c>it</c>）。
/// </summary>
public sealed class EscalationVocabularyTests
{
    [Fact]
    public void ReadOnlyEscalatesToEitherWiderModeWhileWorkspaceWriteOnlyReachesFullAccess()
    {
        // 阶梯的形状就是契约：只读能走两步，工作区可写只剩一步。
        Assert.Equal(
            [SandboxMode.WorkspaceWrite, SandboxMode.DangerFullAccess],
            EscalationRules.WiderModes(SandboxMode.ReadOnly));

        Assert.Equal(
            [SandboxMode.DangerFullAccess],
            EscalationRules.WiderModes(SandboxMode.WorkspaceWrite));

        // 最宽的模式**没有**更宽的模式。上游断言的是 `toBeUndefined`，本仓是 null——
        // 写成空列表会让"阶梯到顶"与"这一步一个目标都不给"同形。
        Assert.Null(EscalationRules.WiderModes(SandboxMode.DangerFullAccess));
    }

    [Fact]
    public void TheTargetEnumIsTheClosedSetEverySessionCouldEscalateTo()
    {
        // 两个值，顺序也照上游。只读是地板——它不在这张表里，而 B3.9g 的 `run_code`
        // 参数表曾经从 `SandboxModes.All` 投影，于是把只读也公告成了一个可请求的目标。
        Assert.Equal([SandboxMode.WorkspaceWrite, SandboxMode.DangerFullAccess], EscalationRules.Targets);
    }

    [Fact]
    public void ReportsNoWiderModeForAValueOutsideTheVocabulary()
    {
        // 自有判据：C# 的枚举一个转型就能造出词表外的值（JS 里那张表只是"没有这个键"）。
        // 它必须和"阶梯到顶"走同一条路——不认识的模式没有任何更宽的模式，
        // 而不是落回只读、也不是抛。
        var outside = (SandboxMode)7;
        Assert.Null(EscalationRules.WiderModes(outside));
        Assert.DoesNotContain(outside, EscalationRules.Targets);
    }

    [Fact]
    public void AcceptsNeitherFieldOrBothWithANonEmptyJustification()
    {
        EscalationRules.ValidateArguments(null, null);
        EscalationRules.ValidateArguments("workspace-write", "because the workspace needs it");
    }

    [Fact]
    public void RejectsOneFieldWithoutTheOtherAndABlankJustification()
    {
        // 三句整句逐字，不判片段：上游这三条用的是 `toThrow(/…/)`，
        // 于是前缀写错或尾巴多加一句它们照样绿。
        Assert.Equal(
            "invalid escalation: sandbox_permissions requires a justification",
            Assert.Throws<InvalidOperationException>(
                () => EscalationRules.ValidateArguments("workspace-write", null)).Message);

        Assert.Equal(
            "invalid escalation: justification is only valid together with sandbox_permissions",
            Assert.Throws<InvalidOperationException>(
                () => EscalationRules.ValidateArguments(null, "orphan reason")).Message);

        Assert.Equal(
            "invalid justification: expected a non-empty sentence",
            Assert.Throws<InvalidOperationException>(
                () => EscalationRules.ValidateArguments("workspace-write", "   ")).Message);
    }

    [Fact]
    public void TreatsOnlyABomJustificationAsBlank()
    {
        // 自有判据：上游的"空白"是 JS 的 `trim()`，而 JS 认为 U+FEFF 是空白、.NET 的
        // `string.Trim()` 不认。一句话里只有一个 BOM 时，两个实现给出相反答案——
        // 换成 `justification.Trim()` 这句就会变成"非空理由"，而它是一句什么都没说的理由。
        Assert.Equal(
            "invalid justification: expected a non-empty sentence",
            Assert.Throws<InvalidOperationException>(
                () => EscalationRules.ValidateArguments("workspace-write", "\ufeff")).Message);

        // 反方向的对照：NEL（U+0085）是 .NET 的空白、**不是** JS 的，所以它算一句理由。
        EscalationRules.ValidateArguments("workspace-write", "\u0085");
    }

    [Fact]
    public void TheDenialMarkerNamesTheMode()
    {
        Assert.Equal(
            "[sandbox: file access denied under read-only mode]",
            EscalationRules.DenialMarker(SandboxMode.ReadOnly));

        Assert.Equal(
            "[sandbox: file access denied under workspace-write mode]",
            EscalationRules.DenialMarker(SandboxMode.WorkspaceWrite));
    }

    [Fact]
    public void ThePermissionsDescriptionNamesTheFamilySubject()
    {
        Assert.Equal(
            "The narrowest wider sandbox mode for a one-shot retry of the exact command"
            + " the sandbox just denied; the retry asks the user for approval.",
            EscalationRules.PermissionsDescription("command"));

        Assert.Equal(
            "The narrowest wider sandbox mode for a one-shot retry of the exact operation"
            + " the sandbox just denied; the retry asks the user for approval.",
            EscalationRules.PermissionsDescription("operation"));
    }

    [Fact]
    public void TheHintMarkerNamesTheFamilySubject()
    {
        // 上游这两条只判 `toContain('retry this exact command once with sandbox_permissions')`；
        // 这里判整句（含那个长破折号与末尾那句"审批会问用户"），因为它是模型看到的那一行。
        Assert.Equal(
            "[sandbox: escalation available — retry this exact command once with sandbox_permissions"
            + " (the narrowest wider mode that suffices) + justification;"
            + " the approval prompt asks the user]",
            EscalationRules.HintMarker("command"));

        Assert.Contains(
            "retry this exact operation once with sandbox_permissions",
            EscalationRules.HintMarker("operation"),
            StringComparison.Ordinal);
    }
}
