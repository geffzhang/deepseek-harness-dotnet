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
/// <b>⚠️ 这一半目前没有"有牙齿"的用例，原因写在这里，而不是留一个假绿。</b>
/// 要证明它承重，需要一个「**格式层接受、活会话拒绝**」的产物。试过两种，都被格式层先拒了：
/// </para>
/// <list type="bullet">
/// <item>序号不从 0 起 → <c>released v2 row 0 has seq gap (expected 0, got 7)</c>；</item>
/// <item>消息 id 为空串 → <c>format v4 message requires a producer-owned source</c>。</item>
/// </list>
/// <para>
/// 也就是说**两层的判据在这几个维度上是重叠的**（格式解码器自己就查序号连续与消息来源）。
/// 想找到真正的差集，得先弄清"哪些约束只有活会话有"（例如表面折叠的跨事件约束、
/// 继承切点与种子的关系），那是一件独立的调查，不该用猜测填。
/// </para>
/// <para>
/// 在此之前，下面这条用例只能证明"好产物走 <c>Current</c> 这条路不会挂"——
/// **它证明不了"没有这半校验也一样"**。这条差别必须留着，不然下一个人会以为已经验过了。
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
