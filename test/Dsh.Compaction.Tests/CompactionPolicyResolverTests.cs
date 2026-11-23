namespace Dsh.Compaction.Tests;

/// <summary>
/// 压缩策略解析与预算换算的判据（上游 <c>compaction-basic/config.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组的重点是五道容量约束。</b> 一个错的预算在运行期**看不出因果**：
/// 它表现为"压缩没触发"或"压缩后还是超"，而这两种现象都可能来自别的原因。
/// </para>
/// <para>
/// <b>⚠️ 第 4、5 条尤其隐蔽。</b> 压力预算不足以至算出"阈值比保留量还小"时，每次判定都是
/// "还没到阈值"，而实际上下文一直在涨——那看起来像"策略太保守"，很难追到配置上。
/// </para>
/// </remarks>
public sealed class CompactionPolicyResolverTests
{
    private const string Provider = "test";
    private const string Model = "model-a";

    private static ResolvedCompactionConfig Defaults() => new();

    private static ResolvedTargetPolicy Policy(
        double thresholdRatio = CompactionPolicyResolver.DefaultThresholdRatio,
        long headroomTokens = 1_000,
        Retention? retention = null,
        long maxTokens = 1_000) => new()
        {
            Target = new CompactionTarget(Provider, Model),
            ThresholdRatio = thresholdRatio,
            HeadroomTokens = headroomTokens,
            Retention = retention ?? Retention.ByRatio(CompactionPolicyResolver.DefaultRetainRatio),
            SummarizationProvider = string.Empty,
            SummarizationModel = string.Empty,
            MaxTokens = maxTokens,
            CompactionRetries = 1,
            MaxOverflowRetries = 1,
        };

    [Fact]
    public void AppliesDocumentedDefaultsWhenNothingIsConfigured()
    {
        var resolved = CompactionPolicyResolver.ResolveTargetPolicy(Defaults(), Provider, Model);

        Assert.Equal(CompactionPolicyResolver.DefaultThresholdRatio, resolved.ThresholdRatio);
        Assert.Equal(CompactionPolicyResolver.DefaultHeadroomTokens, resolved.HeadroomTokens);
        Assert.Equal(CompactionPolicyResolver.DefaultRetainRatio, resolved.Retention.Ratio);
        Assert.Equal(CompactionPolicyResolver.DefaultCompactionRetries, resolved.CompactionRetries);
        Assert.Equal(CompactionPolicyResolver.DefaultMaxOverflowRetries, resolved.MaxOverflowRetries);
    }

    [Fact]
    public void LetsAnExactOverrideBeatTheTopLevel()
    {
        var config = Defaults() with
        {
            ModelPolicies =
            [
                new ModelCompactPolicy { Provider = Provider, Model = Model, ThresholdRatio = 0.5 },
            ],
        };

        var resolved = CompactionPolicyResolver.ResolveTargetPolicy(config, Provider, Model);

        Assert.Equal(0.5, resolved.ThresholdRatio);
    }

    [Fact]
    public void InheritsTheTopLevelForFieldsTheOverrideOmits()
    {
        // ⚠️ 覆盖是稀疏的：只写想改的那几个，其余继承顶层。
        var config = Defaults() with
        {
            HeadroomTokens = 4_000,
            ModelPolicies =
            [
                new ModelCompactPolicy { Provider = Provider, Model = Model, ThresholdRatio = 0.5 },
            ],
        };

        var resolved = CompactionPolicyResolver.ResolveTargetPolicy(config, Provider, Model);

        Assert.Equal(0.5, resolved.ThresholdRatio);
        Assert.Equal(4_000, resolved.HeadroomTokens);
    }

    [Fact]
    public void MatchesOnlyAnExactProviderAndModelPair()
    {
        // ⚠️ 精确匹配，不做通配。覆盖的后果太重——一个通配规则会悄悄改掉所有模型的预算。
        var config = Defaults() with
        {
            ModelPolicies =
            [
                new ModelCompactPolicy { Provider = Provider, Model = "other-model", ThresholdRatio = 0.5 },
                new ModelCompactPolicy { Provider = "other-provider", Model = Model, ThresholdRatio = 0.6 },
            ],
        };

        var resolved = CompactionPolicyResolver.ResolveTargetPolicy(config, Provider, Model);

        Assert.Equal(CompactionPolicyResolver.DefaultThresholdRatio, resolved.ThresholdRatio);
    }

    [Fact]
    public void PrefersExplicitRetainTokensOverARatioAtTheTopLevel()
    {
        var config = Defaults() with { RetainTokens = 5_000, RetainRatio = 0.3 };

        var resolved = CompactionPolicyResolver.ResolveTargetPolicy(config, Provider, Model);

        Assert.Equal(5_000, resolved.Retention.Tokens);
        Assert.Null(resolved.Retention.Ratio);
    }

    [Fact]
    public void LetsAnOverrideRetainRatioReplaceTheTopLevelTokenCount()
    {
        // ⚠️ 覆盖项只写 retainRatio 时，顶层显式给的 retainTokens **会被丢掉**——
        //    两种形式互斥，混写无意义（上游 resolveRetention 的行为）。
        var config = Defaults() with
        {
            RetainTokens = 5_000,
            ModelPolicies =
            [
                new ModelCompactPolicy { Provider = Provider, Model = Model, RetainRatio = 0.2 },
            ],
        };

        var resolved = CompactionPolicyResolver.ResolveTargetPolicy(config, Provider, Model);

        Assert.Null(resolved.Retention.Tokens);
        Assert.Equal(0.2, resolved.Retention.Ratio);
    }

    [Fact]
    public void ComputesThresholdAsTheSmallerOfWindowFractionAndPressureBudget()
    {
        // 窗口 100_000、阈值比例 0.5 ⇒ 窗口比例给 50_000；
        // 压力预算 = 100_000 - 10_000(预留) - 20_000(留白) = 70_000。
        // 取较小者 ⇒ 50_000。
        var policy = Policy(thresholdRatio: 0.5, headroomTokens: 20_000);

        var spec = CompactionPolicyResolver.ResolveCompactSpec(policy, contextWindow: 100_000, reservedCompletionTokens: 10_000);

        Assert.Equal(50_000, spec.ThresholdTokens);
    }

    [Fact]
    public void LetsThePressureBudgetCapTheThresholdWhenItIsTheBottleneck()
    {
        // 窗口 100_000、比例 0.9 ⇒ 90_000；但压力预算只有 60_000 ⇒ 取 60_000。
        // ⚠️ 两者都可能成为瓶颈，取小的才保证压缩在真正撑爆之前触发。
        var policy = Policy(thresholdRatio: 0.9, headroomTokens: 30_000);

        var spec = CompactionPolicyResolver.ResolveCompactSpec(policy, contextWindow: 100_000, reservedCompletionTokens: 10_000);

        Assert.Equal(60_000, spec.ThresholdTokens);
    }

    [Fact]
    public void ScalesRetentionFromTheMessageBudgetNotTheWindow()
    {
        // ⚠️ 保留量按**消息预算**算，不是按整个窗口：预留的输出 token 里不该有保留的份额。
        //    消息预算 = 100_000 - 20_000 = 80_000；比例 0.1 ⇒ 8_000。
        var policy = Policy(headroomTokens: 1_000, retention: Retention.ByRatio(0.1));

        var spec = CompactionPolicyResolver.ResolveCompactSpec(policy, contextWindow: 100_000, reservedCompletionTokens: 20_000);

        Assert.Equal(8_000, spec.RetainTokens);
    }

    [Fact]
    public void UsesAnExplicitRetainTokenCountVerbatim()
    {
        var policy = Policy(headroomTokens: 1_000, retention: Retention.ByTokens(12_345));

        var spec = CompactionPolicyResolver.ResolveCompactSpec(policy, contextWindow: 100_000, reservedCompletionTokens: 0);

        Assert.Equal(12_345, spec.RetainTokens);
    }

    [Fact]
    public void RejectsANonPositiveContextWindow()
    {
        var error = Assert.Throws<CompactionConfigException>(() =>
            CompactionPolicyResolver.ResolveCompactSpec(Policy(), contextWindow: 0, reservedCompletionTokens: 0));

        Assert.Contains("contextWindow", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsANegativeCompletionReservation()
    {
        var error = Assert.Throws<CompactionConfigException>(() =>
            CompactionPolicyResolver.ResolveCompactSpec(Policy(), contextWindow: 100_000, reservedCompletionTokens: -1));

        Assert.Contains("reservedCompletionTokens", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAWindowThatTheReservationConsumesEntirely()
    {
        // 预留输出吃掉整个窗口 ⇒ 连一条消息都放不下。
        var error = Assert.Throws<CompactionConfigException>(() =>
            CompactionPolicyResolver.ResolveCompactSpec(
                Policy(), contextWindow: 10_000, reservedCompletionTokens: 10_000));

        Assert.Contains("no message budget", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsHeadroomThatConsumesTheRemainingMessageBudget()
    {
        // 消息预算够、但留白吃掉之后没有压力预算 ⇒ 压缩永远不会触发。
        var error = Assert.Throws<CompactionConfigException>(() =>
            CompactionPolicyResolver.ResolveCompactSpec(
                Policy(headroomTokens: 90_000), contextWindow: 100_000, reservedCompletionTokens: 10_000));

        Assert.Contains("no pressure budget", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsRetentionThatMeetsOrExceedsTheThreshold()
    {
        // ⚠️ 这一格最隐蔽："该压缩了"与"要保留这么多"自相矛盾。
        //    窗口 100_000、比例 0.1 ⇒ 阈值 10_000；保留 10_000 ⇒ 不小于阈值 ⇒ 必须拒。
        var policy = Policy(thresholdRatio: 0.1, headroomTokens: 1_000, retention: Retention.ByTokens(10_000));

        var error = Assert.Throws<CompactionConfigException>(() =>
            CompactionPolicyResolver.ResolveCompactSpec(policy, contextWindow: 100_000, reservedCompletionTokens: 0));

        Assert.Contains("must be less than threshold tokens", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void NamesTheTargetInEveryFailure()
    {
        // 诊断必须带路由键——一个多模型的部署里，"哪个模型配错了"是第一条要问的信息。
        var error = Assert.Throws<CompactionConfigException>(() =>
            CompactionPolicyResolver.ResolveCompactSpec(Policy(), contextWindow: 0, reservedCompletionTokens: 0));

        Assert.Equal($"{Provider}/{Model}", error.Target);
    }

    [Fact]
    public void CarriesTheSummarizationRouteIntoTheSpec()
    {
        var config = Defaults() with
        {
            SummarizationProvider = "sum-provider",
            SummarizationModel = "sum-model",
            ModelPolicies =
            [
                new ModelCompactPolicy
                {
                    Provider = Provider,
                    Model = Model,
                    SummarizationProvider = "override-provider",
                    SummarizationModel = "override-model",
                },
            ],
        };

        var policy = CompactionPolicyResolver.ResolveTargetPolicy(config, Provider, Model);
        var spec = CompactionPolicyResolver.ResolveCompactSpec(policy, contextWindow: 100_000, reservedCompletionTokens: 0);

        Assert.Equal("override-provider", spec.SummarizationProvider);
        Assert.Equal("override-model", spec.SummarizationModel);
    }
}
