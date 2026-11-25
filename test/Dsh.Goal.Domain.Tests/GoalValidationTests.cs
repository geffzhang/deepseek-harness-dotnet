namespace Dsh.Goal.Domain.Tests;

using Dsh.Ai;

/// <summary>
/// goal 域调用方输入校验的判据（上游 <c>packages/goal/goal/tests/goal.spec.ts</c>
/// <c>describe('goal creation')</c> 与 <c>describe('goal lifecycle')</c> 里钉住的那几句）。
/// </summary>
/// <remarks>
/// <b>判据照上游反推，不照本仓实现写。</b> 每一条都对应上游一个
/// <c>toThrow(expect.objectContaining({ code: 'GOAL_*' }))</c> 或一个
/// <c>toMatchObject({ ... })</c>；特别是 <c>1.5</c> 与 <c>MAX_SAFE_INTEGER + 1</c>
/// 必须能被拒绝——所以容量参数的签名不能收窄成 <see cref="int"/>。
/// </remarks>
public sealed class GoalValidationTests
{
    // ── 默认值与创建请求 ──────────────────────────────────────────────────

    [Fact]
    public void UsesUpstreamDefaultOf256()
    {
        Assert.Equal(256, GoalValidation.ResolveDefaultMaxGoalRounds(null));
        Assert.Equal(256, GoalValidation.ResolveCreateGoal("x", null, 256).MaxGoalRounds);
    }

    [Fact]
    public void AppliesConfiguredDefaultAndTrimsObjective()
    {
        // 上游 goal.spec.ts 用 harness({ defaultMaxGoalRounds: 17 }) 造的那一例。
        var resolved = GoalValidation.ResolveCreateGoal("  finish the feature  ", null, 17);
        Assert.Equal("finish the feature", resolved.Objective);
        Assert.Equal(17, resolved.MaxGoalRounds);
        Assert.Equal(17, GoalValidation.ResolveDefaultMaxGoalRounds(17));
    }

    [Fact]
    public void RequestCapOverridesConfiguredDefault()
    {
        var resolved = GoalValidation.ResolveCreateGoal("bounded", 9, 17);
        Assert.Equal(9, resolved.MaxGoalRounds);
    }

    [Fact]
    public void RejectsBlankObjective()
    {
        // 上游 goal.spec.ts：`create(agent, { objective: '   ' })` ⇒ GOAL_INVALID_OBJECTIVE。
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveCreateGoal("   ", null, 256));
        Assert.Equal(GoalErrorCodes.InvalidObjective, error.Code);
    }

    [Fact]
    public void RejectsNonStringObjective()
    {
        // 上游 resolveObjective 先判 typeof value !== 'string'。
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveObjective(42));
        Assert.Equal(GoalErrorCodes.InvalidObjective, error.Code);
    }

    // ── 回合上限的三种非法形状 ────────────────────────────────────────────

    [Fact]
    public void RejectsNonPositiveMaxRounds()
    {
        foreach (var value in new double[] { 0, -1 })
        {
            var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveCreateGoal("x", value, 256));
            Assert.Equal(GoalErrorCodes.InvalidMaxRounds, error.Code);
        }
    }

    [Fact]
    public void RejectsFractionalMaxRounds()
    {
        // 上游同一句连断两条：toThrow(GoalError) 与 toThrow(HarnessError)。
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveCreateGoal("x", 1.5, 256));
        Assert.Equal(GoalErrorCodes.InvalidMaxRounds, error.Code);
        Assert.IsAssignableFrom<HarnessError>(error);
    }

    [Fact]
    public void RejectsBeyondSafeIntegerMaxRounds()
    {
        // Number.MAX_SAFE_INTEGER + 1 —— 上游 goal.spec.ts 里钉的那一个值。
        var beyond = 9007199254740992d;
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveCreateGoal("x", beyond, 256));
        Assert.Equal(GoalErrorCodes.InvalidMaxRounds, error.Code);
    }

    [Fact]
    public void RejectsInvalidDirectConfiguration()
    {
        // 上游 `ctx.plugin(GoalService, { defaultMaxGoalRounds: -1 })` 的拒绝。
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveDefaultMaxGoalRounds(-1));
        Assert.Equal(GoalErrorCodes.InvalidMaxRounds, error.Code);
    }

    // ── 阻断理由 ──────────────────────────────────────────────────────────

    [Fact]
    public void AcceptsBlockReasonAndTrimsMessage()
    {
        // 上游：`{ code: 'round-limit', message: '  Goal round limit reached.  ' }`
        // ⇒ `{ code: 'round-limit', message: 'Goal round limit reached.' }`。
        var reason = Reason("round-limit", "  Goal round limit reached.  ");
        var resolved = GoalValidation.ResolveBlockReason(reason);
        Assert.Equal("round-limit", resolved.Code);
        Assert.Equal("Goal round limit reached.", resolved.Message);
    }

    [Fact]
    public void RejectsNonObjectBlockReason()
    {
        foreach (object? reason in new object?[] { null, new string[] { "blocked" } })
        {
            var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveBlockReason(reason));
            Assert.Equal(GoalErrorCodes.InvalidBlockReason, error.Code);
        }
    }

    [Fact]
    public void RejectsNonStringBlockReasonFields()
    {
        // 上游四条畸形理由里的两条：{ code: 1, ... } 与 { code: 'round-limit', message: 1 }。
        foreach (var reason in new object?[]
        {
            new Dictionary<string, object?> { ["code"] = 1, ["message"] = "invalid code" },
            Reason("round-limit"),
        })
        {
            var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveBlockReason(reason));
            Assert.Equal(GoalErrorCodes.InvalidBlockReason, error.Code);
        }
    }

    [Fact]
    public void RejectsNonCanonicalBlockerCode()
    {
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveBlockReason(
            Reason("Not Canonical", "invalid code")));
        Assert.Equal(GoalErrorCodes.InvalidBlockReason, error.Code);
    }

    [Fact]
    public void RejectsBlankBlockerMessage()
    {
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveBlockReason(
            Reason("round-limit", "   ")));
        Assert.Equal(GoalErrorCodes.InvalidBlockReason, error.Code);
    }

    // ── 错误类型本身 ──────────────────────────────────────────────────────

    [Fact]
    public void GoalErrorCarriesMachineCodeAndIsHarnessError()
    {
        var error = Assert.Throws<GoalError>(() => GoalValidation.ResolveObjective(" "));
        Assert.IsAssignableFrom<HarnessError>(error);
        Assert.Equal(GoalErrorCodes.InvalidObjective, error.Code);
        Assert.Equal("GOAL_INVALID_OBJECTIVE", error.Code);
        Assert.Equal("goal objective must be a non-empty string", error.Message);
        Assert.Equal("GoalError", error.Name);
    }

    private static Dictionary<string, object?> Reason(string code, object? message) =>
        new(StringComparer.Ordinal) { ["code"] = code, ["message"] = message };

    private static Dictionary<string, object?> Reason(string code) =>
        new(StringComparer.Ordinal) { ["code"] = code, ["message"] = 1 };
}
