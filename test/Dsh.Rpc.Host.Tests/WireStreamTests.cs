namespace Dsh.Rpc.Host.Tests;

using Dsh.Cordis;
using Dsh.Rpc;

/// <summary>
/// 流适配器入口的判据（上游 <c>TypertGatewayService.wireStream</c> 的 <c>open</c> 路由与 <c>failure</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据的核心是守卫的**顺序**。</b> 一个已释放的 Peer 若先撞上"你不允许转发事件"，
/// 得到的是个误导性诊断——它的问题不是权限，是它已经走了。
/// </para>
/// </remarks>
public sealed class WireStreamTests
{
    private static Peer LivePeer(PeerInteractions interactions = PeerInteractions.None) =>
        Peer.Create(new Context(), new PeerId("p1"), PrincipalKind.Owner, interactions);

    [Fact]
    public void RoutesAPlainEndpointToTheCallPath()
    {
        var peer = LivePeer();

        Assert.Equal(WireStreamRoute.Call, WireStream.Route("llm/discoverModels", peer));
    }

    [Fact]
    public void RoutesTheGatewayOwnedEndpointToTheEventStream()
    {
        // $events 是网关自己拥有的端点，不来自任何 descriptor。
        var peer = LivePeer(PeerInteractions.Answer);

        Assert.Equal(WireStreamRoute.EventStream, WireStream.Route(WireStream.EventStreamEndpoint, peer));
    }

    [Fact]
    public void RequiresInteractionsForTheEventStreamOnly()
    {
        // ⚠️ 事件流绕开了服务准入，所以"允许转发事件"必须在这里判；
        //    普通流不看这一条（它的准入在另一条链上）。
        var peer = LivePeer(PeerInteractions.None);

        var error = Assert.Throws<WireStreamException>(() =>
            WireStream.Route(WireStream.EventStreamEndpoint, peer));

        Assert.Equal(WireStreamFailure.InteractionsForbidden, error.Failure);

        // 正对照：同一個 Peer 走普通端点不受这条影响。
        Assert.Equal(WireStreamRoute.Call, WireStream.Route("llm/discoverModels", peer));
    }

    [Fact]
    public async Task RejectsADisposedPeerOnEveryRoute()
    {
        var peer = LivePeer(PeerInteractions.Answer);
        await peer.DisposeAsync();

        Assert.Equal(
            WireStreamFailure.PeerDisposed,
            Assert.Throws<WireStreamException>(() => WireStream.Route("llm/discoverModels", peer)).Failure);
        Assert.Equal(
            WireStreamFailure.PeerDisposed,
            Assert.Throws<WireStreamException>(() => WireStream.Route(WireStream.EventStreamEndpoint, peer)).Failure);
    }

    [Fact]
    public async Task ReportsPeerDisposedBeforeInteractionsForbidden()
    {
        // ⚠️ **这一条钉守卫顺序。** 一个已释放、且本来也不允许转发事件的 Peer，
        //    两条守卫都会失败——但报出来的必须是"已释放"。
        //    反过来的话，诊断会把"它已经走了"说成"它没权限"，那是误导。
        var peer = LivePeer(PeerInteractions.None);
        await peer.DisposeAsync();

        var error = Assert.Throws<WireStreamException>(() =>
            WireStream.Route(WireStream.EventStreamEndpoint, peer));

        Assert.Equal(WireStreamFailure.PeerDisposed, error.Failure);
    }

    [Fact]
    public void CarriesStableWireCodes()
    {
        // 这两个码是协议的一部分，调用方按它分支。
        var disposed = new WireStreamException("e", WireStreamFailure.PeerDisposed, "p");
        var forbidden = new WireStreamException("e", WireStreamFailure.InteractionsForbidden, "p");

        Assert.Equal("gateway/peer-disposed", disposed.Code);
        Assert.Equal("gateway/interactions-forbidden", forbidden.Code);
    }

    [Fact]
    public void PassesAKnownFailureThroughWithItsOwnCode()
    {
        // 第一级分叉：已经是可上线的错误 ⇒ 原样透传。
        var original = new WireStreamException("llm/x", WireStreamFailure.InteractionsForbidden, "nope");

        var folded = WireStream.Failure(original);

        Assert.Equal("gateway/interactions-forbidden", folded.Code);
        Assert.Equal(original.Message, folded.Message);
        Assert.Equal("llm/x", folded.Details["endpoint"]);
    }

    [Fact]
    public void FoldsAnUnknownFailureToInternalWithoutLeakingDetails()
    {
        // 第二级分叉：其余一切都折成 gateway/internal。
        // ⚠️ 只透传 Message——异常类型名、栈、内部字段都是本地诊断信息，跨到线上等于泄漏实现细节。
        var folded = WireStream.Failure(new InvalidOperationException("db down"));

        Assert.Equal(WireStream.InternalCode, folded.Code);
        Assert.Equal("db down", folded.Message);
        Assert.Empty(folded.Details);
    }

    [Fact]
    public void DoesNotLeakTheExceptionTypeName()
    {
        // 与上一条同源，但单独钉一次：类型名不能出现在消息里
        //（`InvalidOperationException: db down` 这种是常见的"顺手格式化"）。
        var folded = WireStream.Failure(new InvalidOperationException("db down"));

        Assert.DoesNotContain("InvalidOperationException", folded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsANullPeer()
    {
        Assert.Throws<ArgumentNullException>(() => WireStream.Route("llm/x", null!));
    }
}
