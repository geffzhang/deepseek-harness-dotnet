namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.Session.Format;

/// <summary>
/// `RestoreCurrent` 与 `RestoreTransformedCurrent` 的分工（`C143` 第二半）。
/// </summary>
/// <remarks>
/// <para>
/// <b>区别只有一处：</b> 前者在还原之后**再用当前安装的 Session 重建一遍**
/// （上游 `validateInstalledCurrentSessionArtifact` 只做 <c>Session.fromRestore(...)</c> 然后丢掉结果），
/// 后者只还原。
/// </para>
/// <para>
/// <b>⚠️ 这段备注曾停在 §75，现在已被 §131 推翻——别拿它当选片依据。</b>
/// 「格式层接受、活会话拒绝」的差集**已经造出来了**：
/// <see cref="ToolResultReplacementParityTests.TheLiveRebuildRejectsAToolResultReplacementTheFormatLayerAccepted"/>
/// 用一份跨两个表面节点替换 `tool/result` 的 v4 日志，让 `ReleasedV4Validation` 放行 4 条、
/// 而 `Session.FromRestore` 拒在
/// <c>tool/result surface replacement must rewrite exactly one current node</c>；
/// 另一条 `TheTransformedValidationDoesNotRebuildTheLiveSession` 是正对照。
/// 差集的来源是结构性的：`V3ToV4/Relationships.Tool` 对非 append 的 `tool/result` 提前返回，
/// 只查「有开着的轮次」，而活会话 `SurfaceFolding.AssertToolResultRewrite` 查三条规则。
/// §131 还记了两次变异（换回接反的接线 / 拆掉那句断言）各红一次。
/// </para>
/// <para>
/// 下面两条只判「格式层在这几个维度上与活会话重叠」（序号连续性由解码器自己查）与
/// 「好产物走 <c>Current</c> 不会挂」——它们是护栏，**不是这半校验承重的证据**；
/// 证据在 §131 那两条。保留这两条是为了把「两层在序号维度上重叠」钉成可执行记录。
/// </para>
/// </remarks>
public sealed class CurrentSessionValidationTests
{
    private const string HeaderJson =
        "{\"type\":\"session\",\"version\":4,\"id\":\"s\",\"createdAt\":1,\"cwd\":\"/work\","
        + "\"isSeeded\":false,\"delegationDepth\":0}";

    [Fact]
    public void AcceptsAContiguousCurrentArtifact()
    {
        // 两条事件、序号从 0 起连续；`Current` 这条路会额外跑一遍活会话重建。
        var artifact = CatalogFixture.Restore(
            SessionFormatCatalogAssembly.Catalog,
            CatalogFixture.J(HeaderJson),
            [
                CatalogFixture.J("{\"type\":\"turn/start\",\"seq\":0,\"time\":1,\"data\":{\"turn\":1}}"),
                CatalogFixture.J(
                    "{\"type\":\"turn/end\",\"seq\":1,\"time\":2,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}"),
            ]);

        Assert.Equal(2, artifact.Events.Count);
        Assert.Equal(0, artifact.InheritedEventCount);
    }

    [Fact]
    public void RefusesASeqGapAtTheFormatLayerAlready()
    {
        // 这条**不是**活会话校验的证据：它死在格式解码器上（序号连续性是那一层的判据）。
        // 留着它是为了把"两层在这里重叠"这个事实钉成可执行的记录。
        var failure = Assert.ThrowsAny<Exception>(
            () => CatalogFixture.Restore(
                SessionFormatCatalogAssembly.Catalog,
                CatalogFixture.J(HeaderJson),
                [CatalogFixture.J("{\"type\":\"turn/start\",\"seq\":7,\"time\":1,\"data\":{\"turn\":1}}")]));

        Assert.Contains("seq gap", failure.Message, StringComparison.Ordinal);
    }
}
