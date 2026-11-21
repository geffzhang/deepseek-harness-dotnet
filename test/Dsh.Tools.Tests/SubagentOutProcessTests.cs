namespace Dsh.Tools.Tests;

/// <summary>
/// 跨进程后端的纯逻辑判据（上游 <c>subagent/tests/out-of-process.spec.ts</c> 的
/// <c>NO_START_CAPABILITIES</c> 与 <c>assertPositiveFinite</c> 两组）。
/// </summary>
/// <remarks>
/// <b>⚠️ 形状差。</b> 上游用 <c>Object.isFrozen</c> 表达不可变；本仓用只有 <c>init</c> 访问器的
/// record（编译期挡住改写），判据改为「共享实例 + 四项全 false + 值相等」，不伪造运行时冻结。
/// </remarks>
public sealed class SubagentOutProcessTests
{
    [Fact]
    public void AdvertisesNothing()
    {
        var capabilities = NoStartCapabilities.Shared;

        Assert.False(capabilities.AgentOptions);
        Assert.False(capabilities.AgentPreset);
        Assert.False(capabilities.OutputSchema);
        Assert.False(capabilities.DepthLimit);
    }

    [Fact]
    public void IsASharedImmutableInstance()
    {
        // 共享实例是同一个引用（不是每次 new 一个等价物），且属性不可在构造后改写。
        Assert.Same(NoStartCapabilities.Shared, NoStartCapabilities.Shared);
        Assert.Equal(NoStartCapabilities.Shared, new NoStartCapabilities());
    }

    [Fact]
    public void AcceptsPositiveFiniteBoundsAndRejectsTheRest()
    {
        SubagentOutProcess.AssertPositiveFinite("p", "graceMs", 1);
        SubagentOutProcess.AssertPositiveFinite("p", "graceMs", 0.0001);

        foreach (var bad in new[] { 0d, -5d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var failure = Assert.Throws<ArgumentException>(
                () => SubagentOutProcess.AssertPositiveFinite("p", "graceMs", bad));
            Assert.Contains("p: graceMs must be a positive finite number", failure.Message, StringComparison.Ordinal);
        }
    }
}
