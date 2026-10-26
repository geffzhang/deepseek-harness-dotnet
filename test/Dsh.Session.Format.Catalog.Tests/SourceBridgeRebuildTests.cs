namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;
using Dsh.TestSupport.SessionFormatFixtures;
using static CatalogFixture;

/// <summary>桥补上之后，**活会话重建**读得回迁移语料里的那两类来源（`C169` 的收尾判据）。</summary>
/// <remarks>
/// <para>
/// <b>这个文件上一轮的职责正好相反。</b> §131 修好目录接线之前，它是"现在确实读不回来"的
/// tripwire（`message source kind "..." is not bridged`）。桥补上之后 tripwire 就该红——
/// 这一轮把它翻成"读得回来"，判据从**否认**变成**断言**：
/// 同一条日志既过格式层、也过活会话重建。
/// </para>
/// <para>
/// <b>两类来源、两条不同的读法。</b> <c>runtime-context</c> 是核心自己产出的 kind，建模成
/// <see cref="RuntimeContextMessageSource"/>（`form` 面齐全）；<c>ptc-mode</c> 是插件用上游
/// 开放的 <c>MessageSourceMap</c> 声明的私有 kind，本仓不建模——整段原样留在
/// <see cref="OpaqueMessageSource"/> 里。两者都必须能过重建，否则"读旧日志"这件事就有一个失败面。
/// </para>
/// </remarks>
public sealed class SourceBridgeRebuildTests
{
    [Theory]
    [InlineData("""{"kind":"runtime-context","form":"snapshot","sections":[]}""", "runtime-context")]
    [InlineData("""{"kind":"ptc-mode"}""", "ptc-mode")]
    public void TheLiveRebuildReadsASourceKindTheBridgeHasPorted(string source, string kind)
    {
        var rows = Rows(source);
        var header = V4.Physical(V4.Header(id: "bridged"));

        // ① 格式层放行。
        var accepted = Restore(SessionFormatCatalogAssembly.Catalog, header, rows, SessionFormatValidation.Transformed);
        Assert.Equal(2, accepted.Events.Count);

        // ② 活会话重建也放行——这正是 `C169` 之前不成立的那一半。
        var rebuilt = Restore(SessionFormatCatalogAssembly.Catalog, header, rows, SessionFormatValidation.Current);
        var message = (UserMessageEvent)SessionEventReader.Decode(rebuilt.Events[1], new SessionId("bridged"));
        Assert.Equal(kind, message.Message.Source.Kind);
    }

    /// <summary>`runtime-context` 是建模的，`form` 要从重建出来的事件上读得到。</summary>
    [Fact]
    public void TheRebuiltEventCarriesTheContextForm()
    {
        var rebuilt = Restore(
            SessionFormatCatalogAssembly.Catalog,
            V4.Physical(V4.Header(id: "form")),
            Rows("""{"kind":"runtime-context","form":"notice","summary":"two tools failed"}"""),
            SessionFormatValidation.Current);

        var message = (UserMessageEvent)SessionEventReader.Decode(rebuilt.Events[1], new SessionId("form"));
        var runtime = Assert.IsType<RuntimeContextMessageSource>(message.Message.Source);
        Assert.Equal("two tools failed", Assert.IsType<NoticeMessageSourceForm>(runtime.Form).Summary);
    }

    private static IReadOnlyList<SessionJsonValue> Rows(string source) =>
    [
        E("""{"type":"turn/start","seq":0,"time":10,"data":{"turn":1}}"""),
        E(Text(
            """{"type":"user/message","seq":1,"time":11,"data":{"id":"m","role":"user","source":@source@,"content":[{"type":"text","text":"hi"}]},"surfaceOp":"append"}""",
            ("source", source))),
    ];
}
