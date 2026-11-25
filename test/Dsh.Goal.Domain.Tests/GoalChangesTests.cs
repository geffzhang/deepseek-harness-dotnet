namespace Dsh.Goal.Domain.Tests;

/// <summary>
/// 严格解码器的判据（上游 <c>packages/goal/goal/tests/goal.spec.ts:554</c>
/// <c>describe('goal replay validation')</c> 的 <c>decodeGoalChange</c> 部分）。
/// </summary>
/// <remarks>
/// <b>⚠️ 按上游判据反推，不按本仓实现写。</b> 每条例外都来自上游源码里的一个
/// <c>expect(...).toThrow(...)</c> 或 <c>toBeUndefined()</c>；实现先写完也没关系，
/// 判据只认上游钉住的那句话。
/// </remarks>
public sealed class GoalChangesTests
{
    /// <summary>一条规范快照变更（上游 <c>snapshotChange()</c> 的默认形状）。</summary>
    private static Dictionary<string, object?> SnapshotChange() => new(StringComparer.Ordinal)
    {
        ["kind"] = "goal/change",
        ["version"] = 1,
        ["operation"] = "create",
        ["goal"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "goal-1",
            ["revision"] = 1,
            ["objective"] = "ship it",
            ["phase"] = "active",
            ["maxGoalRounds"] = 3,
        },
        ["roundsStarted"] = 0,
        ["createdAt"] = 10,
        ["updatedAt"] = 12,
    };

    // ── ① 无关数据 ⇒ null（上游第一行） ────────────────────────────────────

    [Fact]
    public void IgnoresUnrelatedMetadata()
    {
        Assert.Null(GoalChanges.Decode(null));
        Assert.Null(GoalChanges.Decode("not a record"));
        Assert.Null(GoalChanges.Decode(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "other",
        }));
    }

    // ── ② 版本 / 操作 / 多余字段 ────────────────────────────────────────────

    [Fact]
    public void RejectsUnsupportedVersions()
    {
        var value = SnapshotChange();
        value["version"] = 2;

        var failure = Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
        Assert.Contains("unsupported goal change version", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsInvalidOperations()
    {
        var value = SnapshotChange();
        value["operation"] = "explode";

        var failure = Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
        Assert.Contains("operation is invalid", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsExtraTopLevelFields()
    {
        var value = SnapshotChange();
        value["extra"] = true;

        var failure = Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
        Assert.Contains("must be exactly", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsExtraFieldsOnAClearChange()
    {
        var failure = Assert.Throws<FormatException>(() => GoalChanges.Decode(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["kind"] = "goal/change",
                ["version"] = 1,
                ["operation"] = "clear",
                ["cleared"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = "x",
                    ["revision"] = 2,
                },
                ["clearedAt"] = 1,
                ["extra"] = true,
            }));

        Assert.Contains("must be exactly", failure.Message, StringComparison.Ordinal);
    }

    // ── ③ 时间顺序与整数边界 ────────────────────────────────────────────────

    [Fact]
    public void RejectsUpdatedAtBeforeCreatedAt()
    {
        var value = SnapshotChange();
        value["updatedAt"] = 9;

        var failure = Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
        Assert.Contains("updatedAt cannot precede createdAt", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("maxGoalRounds")]
    [InlineData("roundsStarted")]
    [InlineData("createdAt")]
    [InlineData("updatedAt")]
    public void RejectsWrongIntegerShapes(string field)
    {
        var value = SnapshotChange();
        if (field == "roundsStarted" || field == "createdAt" || field == "updatedAt")
        {
            value[field] = -1;
        }
        else
        {
            var goal = (Dictionary<string, object?>)value["goal"]!;
            goal[field] = field == "revision" ? 0 : -3;
        }

        Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
    }

    // ── ④ 快照字段与 blocker 形状 ───────────────────────────────────────────

    [Fact]
    public void RejectsUnnormalizedObjective()
    {
        var value = SnapshotChange();
        var goal = (Dictionary<string, object?>)value["goal"]!;
        goal["objective"] = "  ship it  ";

        var failure = Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
        Assert.Contains("non-empty and normalized", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsABlockedSnapshotWithoutABlockReason()
    {
        var value = SnapshotChange();
        var goal = (Dictionary<string, object?>)value["goal"]!;
        goal["phase"] = "blocked";

        Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
    }

    [Theory]
    [InlineData("Nope")]
    [InlineData("-lower")]
    [InlineData("a--b")]
    [InlineData("Upper-Case")]
    public void RejectsNonLowerKebabBlockerCode(string code)
    {
        var value = SnapshotChange();
        var goal = (Dictionary<string, object?>)value["goal"]!;
        goal["phase"] = "blocked";
        goal["blockedReason"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = code,
            ["message"] = "needs input",
        };

        var failure = Assert.Throws<FormatException>(() => GoalChanges.Decode(value));
        Assert.Contains("lower-kebab-case", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsAValidBlockedSnapshot()
    {
        var value = SnapshotChange();
        var goal = (Dictionary<string, object?>)value["goal"]!;
        goal["phase"] = "blocked";
        goal["blockedReason"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = "needs-input",
            ["message"] = "awaiting approval",
        };

        var decoded = Assert.IsType<GoalChange.Snapshot>(GoalChanges.Decode(value));
        Assert.Equal(GoalPhase.Blocked, decoded.Value.Goal.Phase);
        Assert.Equal("needs-input", decoded.Value.Goal.BlockedReason?.Code);
        Assert.Equal("awaiting approval", decoded.Value.Goal.BlockedReason?.Message);
    }

    // ── ⑤ clear 墓碑 ────────────────────────────────────────────────────────

    [Fact]
    public void DecodesAClearTombstone()
    {
        var decoded = Assert.IsType<GoalChange.Clear>(GoalChanges.Decode(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["kind"] = "goal/change",
                ["version"] = 1,
                ["operation"] = "clear",
                ["cleared"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = "goal-1",
                    ["revision"] = 2,
                },
                ["clearedAt"] = 12,
            }));

        Assert.Equal("goal-1", decoded.Value.Cleared.Id.Value);
        Assert.Equal(2, decoded.Value.Cleared.Revision);
        Assert.Equal(12, decoded.Value.ClearedAt);
    }

    [Theory]
    [InlineData("revision", 0)]
    [InlineData("clearedAt", -1)]
    public void RejectsInvalidTombstoneIntegers(string field, int value)
    {
        var change = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "goal/change",
            ["version"] = 1,
            ["operation"] = "clear",
            ["cleared"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "goal-1",
                ["revision"] = 2,
            },
            ["clearedAt"] = 12,
        };

        if (field == "clearedAt")
        {
            change[field] = value;
        }
        else
        {
            ((Dictionary<string, object?>)change["cleared"]!)[field] = value;
        }

        Assert.Throws<FormatException>(() => GoalChanges.Decode(change));
    }

    // ── ⑥ 正对照：规范输入能解 ──────────────────────────────────────────────

    [Fact]
    public void DecodesACanonicalSnapshotChange()
    {
        var decoded = Assert.IsType<GoalChange.Snapshot>(GoalChanges.Decode(SnapshotChange()));

        Assert.Equal("create", decoded.Value.Operation);
        Assert.Equal("goal-1", decoded.Value.Goal.Id.Value);
        Assert.Equal(1, decoded.Value.Goal.Revision);
        Assert.Equal("ship it", decoded.Value.Goal.Objective);
        Assert.Equal(GoalPhase.Active, decoded.Value.Goal.Phase);
        Assert.Equal(3, decoded.Value.Goal.MaxGoalRounds);
        Assert.Equal(0, decoded.Value.RoundsStarted);
        Assert.Equal(10, decoded.Value.CreatedAt);
        Assert.Equal(12, decoded.Value.UpdatedAt);
    }
}
