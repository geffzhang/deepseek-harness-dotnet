namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.Session.Format;
using Dsh.TestSupport.SessionFormatFixtures;
using static CatalogFixture;

/// <summary>`C169` 的 tripwire：**活会话重建读不了**两类消息来源，而格式层认为它们合法。</summary>
/// <remarks>
/// <para>
/// <b>这是 §131 修好目录接线之后露出来的真缺陷，不是新引入的。</b> 在此之前
/// `SessionFormatCatalogAssembly.Options` 的第 5/6 个位置参数接反，于是
/// `validation: 'current'` 走的一直是"已发布校验"那条，**活会话重建从来没跑过**——
/// 迁移语料因此一直绿着。接线一对，六份 v0/v1/v2 语料立刻报
/// <c>message source kind "..." is not bridged</c>。
/// </para>
/// <para>
/// <b>两类来源，两种缺法。</b> <c>runtime-context</c> 是**核心自己**产出的 kind，
/// 带上游 <c>ContextFormed</c> 那一整套 <c>form</c> 面（<c>instructions</c>/<c>catalog</c>/
/// <c>snapshot</c>+<c>sections</c>/<c>notice</c>+<c>summary</c>/<c>relay</c>/<c>recall</c>），
/// 本仓的 <see cref="Dsh.Ai.MessageSource"/> 按 §15 只做了 <c>kind</c>、没做 <c>form</c>；
/// <c>ptc-mode</c> 是**插件**用上游开放的 <c>MessageSourceMap</c> 声明的私有 kind，
/// 本仓把它建模成封闭层次，所以只能拒。
/// </para>
/// <para>
/// <b>为什么这条用例是绿的而不是 <c>Skip</c>。</b> 它断言的是"现在确实读不回来，而且拒在
/// 哪一个 kind 上"——一个真观测，不是把缺陷当预期。桥一落地它就会**红**，届时把它翻成
/// "放行"并把 `C169` 从 `gap` 改成 `resolved`。这就是 tripwire 的用法：红的那天是好消息。
/// </para>
/// </remarks>
public sealed class UnbridgedSourceTests
{
    [Theory]
    [InlineData("""{"kind":"runtime-context","form":"snapshot","sections":[]}""", "runtime-context")]
    [InlineData("""{"kind":"ptc-mode"}""", "ptc-mode")]
    public void TheLiveRebuildRefusesASourceKindTheBridgeHasNotPorted(string source, string kind)
    {
        var rows = Rows(source);
        var header = V4.Physical(V4.Header(id: "unbridged"));

        // ① 格式层放行：这两个 kind 在上游都是合法的，`form` 面也过已发布校验。
        var artifact = Restore(SessionFormatCatalogAssembly.Catalog, header, rows, SessionFormatValidation.Transformed);
        Assert.Equal(2, artifact.Events.Count);

        // ② 活会话重建按名字拒——桥不猜形状。
        var failure = Assert.Throws<NotSupportedException>(
            () => Restore(SessionFormatCatalogAssembly.Catalog, header, rows, SessionFormatValidation.Current));
        Assert.Contains(
            Text("""message source kind "@kind@" is not bridged""", ("kind", kind)),
            failure.Message,
            StringComparison.Ordinal);
    }

    private static IReadOnlyList<SessionJsonValue> Rows(string source) =>
    [
        E("""{"type":"turn/start","seq":0,"time":10,"data":{"turn":1}}"""),
        E(Text(
            """{"type":"user/message","seq":1,"time":11,"data":{"id":"m","role":"user","source":@source@,"content":[{"type":"text","text":"hi"}]},"surfaceOp":"append"}""",
            ("source", source))),
    ];
}
