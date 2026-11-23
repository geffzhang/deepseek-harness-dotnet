namespace Dsh.Compaction.Tests;

/// <summary>
/// 「该不该压缩」的判定判据（上游 <c>compactIfNeeded</c> 的判定部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 核心是两种触发器的语义差异：</b>
/// <c>pressure</c> 必须真的超阈值；<c>context-overflow</c> **无条件要压**。
/// 把两者混成一个"是否超阈值"的判断，会让溢出恢复**永远不触发**——
/// 因为溢出恰恰可能发生在阈值之下（那个阈值数就是错的，provider 已经拒了）。
/// </para>
/// </remarks>
public sealed class CompactionGateTests
{
    /// <summary>阈值固定为 1000 的预算。</summary>
    private static ResolvedCompactSpec Spec(long threshold = 1_000) => new()
    {
        Target = new CompactionTarget("test", "model-a"),
        ContextWindow = 10_000,
        ThresholdRatio = 0.1,
        ThresholdTokens = threshold,
        RetainTokens = 100,
        SummarizationProvider = string.Empty,
        SummarizationModel = string.Empty,
        MaxTokens = 100,
        CompactionRetries = 1,
        MaxOverflowRetries = 1,
    };

    [Fact]
    public void CompactsOnPressureOnceTheThresholdIsReached()
    {
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 1_000, Spec()));
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 1_500, Spec()));
    }

    [Fact]
    public void DoesNothingOnPressureBelowTheThreshold()
    {
        Assert.False(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 999, Spec()));
        Assert.False(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 0, Spec()));
    }

    [Fact]
    public void TheThresholdIsInclusive()
    {
        // ⚠️ 边界：恰好等于阈值要压（上游是 `if (total < threshold) return null`）。
        //    写成 `<=` 会让一个正好卡在阈值的会话永远不压，而它每次请求都刚好超一点。
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 1_000, Spec(threshold: 1_000)));
        Assert.False(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 999, Spec(threshold: 1_000)));
    }

    [Fact]
    public void AlwaysCompactsOnContextOverflow()
    {
        // ⚠️ 本片最要紧的一格：溢出**不看阈值**。
        //    provider 已经拒了这次请求——那个阈值数就是错的，拿它做判断会让恢复永不触发。
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.ContextOverflow, 0, Spec()));
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.ContextOverflow, 1, Spec()));
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.ContextOverflow, 999_999, Spec()));
    }

    [Fact]
    public void SkipsWhenPruningAlreadyBroughtItUnderTheThreshold()
    {
        // ⚠️ 第二个判断点：压力超阈值 ⇒ 先跑免模型的裁剪 ⇒ 裁剪后已降到阈值以下 ⇒ 不必再压。
        //    这个二次比较不是冗余——它省掉的是一次真实的模型调用。
        var pruned = false;

        var should = CompactionGate.ShouldCompact(
            CompactionTrigger.Pressure,
            totalTokens: 1_200,
            Spec(),
            remeasureAfterPrune: () =>
            {
                pruned = true;
                return 800;
            });

        Assert.False(should);
        Assert.True(pruned, "the remeasure hook must have been consulted");
    }

    [Fact]
    public void StillCompactsWhenPruningDidNotBringItUnderTheThreshold()
    {
        // 裁剪之后仍然超阈值 ⇒ 继续压。
        var should = CompactionGate.ShouldCompact(
            CompactionTrigger.Pressure,
            totalTokens: 1_200,
            Spec(),
            remeasureAfterPrune: () => 1_100);

        Assert.True(should);
    }

    [Fact]
    public void DoesNotEvenAskAboutPruningWhenAlreadyBelowTheThreshold()
    {
        // ⚠️ 第一次比较不过就直接返回——不该调用裁剪钩子。
        //    否则每次空闲步骤都会跑一遍无用的裁剪（那会写会话，是持久的副作用）。
        var consulted = false;

        var should = CompactionGate.ShouldCompact(
            CompactionTrigger.Pressure,
            totalTokens: 10,
            Spec(),
            remeasureAfterPrune: () =>
            {
                consulted = true;
                return 5;
            });

        Assert.False(should);
        Assert.False(consulted, "the remeasure hook must not run when the first check already fails");
    }

    [Fact]
    public void DoesNotAskAboutPruningOnContextOverflow()
    {
        // 溢出无条件要压 ⇒ 没有"再看一眼"的必要。
        var consulted = false;

        var should = CompactionGate.ShouldCompact(
            CompactionTrigger.ContextOverflow,
            totalTokens: 10,
            Spec(),
            remeasureAfterPrune: () =>
            {
                consulted = true;
                return 1;
            });

        Assert.True(should);
        Assert.False(consulted, "context overflow must not depend on a remeasurement");
    }

    [Fact]
    public void WorksWithoutTheRemeasureHook()
    {
        // 钩子是可选的（上游的裁剪器本身是可组合的可选组件）。
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 1_500, Spec()));
        Assert.False(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 500, Spec()));
    }

    [Fact]
    public void RejectsANullSpec()
    {
        Assert.Throws<ArgumentNullException>(
            () => CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 0, null!));
    }

    [Fact]
    public void HonorsAThresholdThatIsSmallerThanTheRetention()
    {
        // ⚠️ 一个"阈值比保留量还小"的预算本该在配置阶段被 §580 拒绝。
        //    但若它真的流到这里，判定仍按阈值算——**不在这一层再判一次**。
        //    理由：配置校验是 §580 的职责；这里重复判会让两处的诊断打架，
        //    而"哪一处该报错"必须只有一个答案。
        var spec = Spec(threshold: 50);

        Assert.False(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 40, spec));
        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, 50, spec));
    }
}
