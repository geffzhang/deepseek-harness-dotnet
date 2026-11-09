namespace Dsh.Agent.Maf.Tests;

/// <summary>
/// §330 —— 验收 <c>03-acceptance.md:305</c>「车道能力矩阵：<c>aot</c> 仅缺模块级 HMR」
/// 的三条判据（差异账 <c>C020</c>）。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：全仓 <c>src/</c>／<c>test/</c> 里没有 <c>EnsureSupported</c>、
/// <c>DshCapabilities</c>、车道词表或 HMR 准入判据；<c>C020.test</c> 里规划的
/// <c>tests/Dsh.Boot.Tests/ConfigReloadTests.cs</c> 只覆盖**配置级**热重载，
/// 不是能力矩阵。规划路径未采用，落点改到唯一引用 MAF 的
/// <c>Dsh.Agent.Maf.Tests</c>（按实测改落点并写明原因，§328/§329 同族）。
/// </para>
/// <para>
/// ⚠️ **参考 A 的形状不能照抄实现**：<c>openclaw.net/MafCapabilities.EnsureSupported</c>
/// 是空实现（<c>_ = runtimeState;</c>），它的两条测试只断言「不抛」。
/// 本仓要的是**会红的准入**：<c>aot + ModuleHmr</c> 必须显式拒绝并点名。
/// M3 变异正是把闸门换回 A 的空实现 —— 只有 T3 会红。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**（§326–§329 教训）：T1 只钉封闭词表、T2 只钉两行矩阵逐位、
/// T3 只钉 <c>EnsureSupported</c> 准入行为；每条配成功路径正对照。
/// 能力项是**车道准入声明**，不是「部件已交付」清单；<c>C020</c> 保持 <c>gap</c>。
/// </para>
/// </remarks>
public sealed class DshCapabilitiesTests
{
    [Fact]
    public void TheLaneAndCapabilityVocabulariesAreClosed()
    {
        // 本条**只钉词表封闭**：两条车道、六项能力逐位相等，
        // 强转出来的未知值不许被静默当成「支持」。
        Assert.Equal(
            new[] { DshRuntimeLane.Jit, DshRuntimeLane.Aot },
            DshCapabilities.Lanes.ToArray());
        Assert.Equal(
            new[]
            {
                DshCapability.StreamingResponses,
                DshCapability.DerivedSessionCache,
                DshCapability.ToolOrchestration,
                DshCapability.TelemetrySideband,
                DshCapability.CustomContent,
                DshCapability.ModuleHmr,
            },
            DshCapabilities.Capabilities.ToArray());

        Assert.False(DshCapabilities.Supports((DshRuntimeLane)99, DshCapability.StreamingResponses));
        Assert.False(DshCapabilities.Supports(DshRuntimeLane.Jit, (DshCapability)99));

        // 正对照：合法组合确实被判为支持，不是「一律返回 false」的死闸门。
        Assert.True(DshCapabilities.Supports(DshRuntimeLane.Jit, DshCapability.StreamingResponses));
    }

    [Fact]
    public void TheAotLaneMissesOnlyModuleLevelHmr()
    {
        // 本条**只钉两行矩阵逐位**：属性组合 ≠ 固定单点，
        // 不能只判「aot 有 5 个 true」就完事。
        var jit = DshCapabilities.Capabilities
            .Select(capability => DshCapabilities.Supports(DshRuntimeLane.Jit, capability))
            .ToArray();
        var aot = DshCapabilities.Capabilities
            .Select(capability => DshCapabilities.Supports(DshRuntimeLane.Aot, capability))
            .ToArray();

        Assert.Equal(new[] { true, true, true, true, true, true }, jit);
        Assert.Equal(new[] { true, true, true, true, true, false }, aot);

        var missing = DshCapabilities.Capabilities
            .Where(capability => !DshCapabilities.Supports(DshRuntimeLane.Aot, capability))
            .ToArray();
        Assert.Equal(new[] { DshCapability.ModuleHmr }, missing);
    }

    [Fact]
    public void EnsureSupportedRejectsOnlyTheUnsupportedCombination()
    {
        // 本条**只钉准入闸门**：成功路径正对照 + 拒绝路径点名。
        // 参考 A 的 EnsureSupported 是空实现；照抄它就会让这条红。
        DshCapabilities.EnsureSupported(DshRuntimeLane.Jit, DshCapability.ModuleHmr);
        DshCapabilities.EnsureSupported(DshRuntimeLane.Aot, DshCapability.CustomContent);

        var error = Assert.Throws<NotSupportedException>(() =>
            DshCapabilities.EnsureSupported(DshRuntimeLane.Aot, DshCapability.ModuleHmr));

        Assert.Contains("Aot", error.Message);
        Assert.Contains("ModuleHmr", error.Message);
    }
}
