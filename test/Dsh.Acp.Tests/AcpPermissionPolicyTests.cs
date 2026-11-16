namespace Dsh.Acp.Tests;

using Dsh.Ai;
using Dsh.Session;

using AcpPermissionOutcome = Dsh.Acp.AcpPermissionPolicy.AcpPermissionOutcome;

/// <summary>
/// ACP 桥的机器权限策略面（上游 <c>packages/acp/acp/src/index.ts:159-177</c>；
/// 对应 <c>packages/acp/acp/tests/approval.spec.ts</c> 的 5 条 <c>it</c>；
/// <c>Dsh.Acp</c> 第十三格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §442 只读探针逐格量了上游 <c>session.ts</c>（566 行）/
/// <c>index.ts</c>（540 行）里剩下的函数：<c>AcpSession</c> 类本体与 <c>index.ts</c>
/// 桥本体都依赖 cordis／agent／mcp-client／token-meter 四包叠加 ⇒ 缺依赖、须先补；
/// <c>sameDirectory</c> 虽零新增依赖，但上游<b>没有直接判据</b>（只能经
/// <c>resumeSession</c> 间接覆盖），且它的物理身份半边在本机造不出符号链接
/// ⇒ 判据无牙齿；<c>agentOptions</c>／<c>initialSelection</c> 的输入是本仓还没有的
/// <c>AcpConfig</c> 类型，且上游零判据 ⇒ 落了是孤岛。
/// 而这一格（<c>index.ts:159-177</c> 的权限应答映射）**零新增依赖**——它的输入
/// 只有 <c>ToolCallId?</c>／<c>SessionId</c>／客户端回的两个选项 id，全部落在本仓
/// 已有类型上（<c>Dsh.Ai.ToolCallId</c>／<c>Dsh.Session.SessionId</c>／
/// <c>Dsh.Session.ApprovalOutcome</c>）⇒ 本片只落它。
/// </para>
/// <para>
/// <b>⚠️ 判重（关键）：与本仓 <c>Dsh.Approval</c> 不是同一观察面。</b>
/// 那层判「链内派发」——应答者抛异常／非词表返回值／信号竞速，结果一律归成
/// <c>unavailable</c>（失败关闭）；本条判「<b>客户端</b>选了什么」——未知选项 id
/// 归成 <c>rejected</c>（拒绝），而<em>不是</em>失败关闭。上游那句注释写死了：
/// 「never infers a durable grant from an unknown client response」。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 每个「应当拒绝／应当失败关闭」的档都配
/// 一条「应当放行／应当取消」的对照档（同一夹具、同一委托形状）。
/// </para>
/// <para>
/// <b>⚠️ 不落的上游判据：</b> 上游 <c>approval.spec.ts:68</c> 那条「同 id 冒充者
/// 不得接管这次提问」依赖桥本体的会话注册表（<c>sessions.get</c> ＋
/// <c>record.owns(agent)</c> 的引用相等判断）⇒ 本片落不了，留白不假装成功。
/// </para>
/// </remarks>
public sealed class AcpPermissionPolicyTests
{
    private static readonly SessionId Session = new("sess-perm");

    private static AcpPermissionPolicy.AcpPermissionAnswer Selected(string? optionId) =>
        new(AcpPermissionOutcome.Selected, optionId);

    private static AcpPermissionPolicy.AcpPermissionAnswer Cancelled() =>
        new(AcpPermissionOutcome.Cancelled);

    /// <summary>
    /// 一比一 <c>approval.spec.ts:29</c>：广告那两个一次性选项，并把两个选择
    /// 分别映射成放行与拒绝。
    /// </summary>
    [Fact]
    public async Task MapsTheTwoAdvertisedOneShotChoices()
    {
        var options = AcpPermissionPolicy.AdvertisedOptions();

        Assert.Equal(2, options.Count);
        Assert.Equal("allow-once", options[0].OptionId);
        Assert.Equal("Allow once", options[0].Name);
        Assert.Equal("allow_once", options[0].Kind);
        Assert.Equal("reject-once", options[1].OptionId);
        Assert.Equal("Reject", options[1].Name);
        Assert.Equal("reject_once", options[1].Kind);

        // 放行档。
        var allowed = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ => Task.FromResult(Selected("allow-once")));
        Assert.Equal(ApprovalOutcome.AllowedOnce, allowed);

        // 拒绝档（同一夹具、同一形状）。
        var rejected = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ => Task.FromResult(Selected("reject-once")));
        Assert.Equal(ApprovalOutcome.Rejected, rejected);
    }

    /// <summary>
    /// 一比一 <c>approval.spec.ts:53</c>：取消与未知选择都不得放行。
    /// </summary>
    [Fact]
    public async Task MapsCancellationAndUnknownChoicesWithoutGrantingAccess()
    {
        // 取消 ⇒ 取消（不是拒绝）：客户端没答 ≠ 客户端答了不行。
        var cancelled = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ => Task.FromResult(Cancelled()));
        Assert.Equal(ApprovalOutcome.Cancelled, cancelled);

        // ⚠️ 未知选项 id ⇒ **拒绝**，不是失败关闭、更不是放行。
        // 上游那句注释：never infers a durable grant from an unknown client response。
        var unknown = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ => Task.FromResult(Selected("unknown-grant")));
        Assert.Equal(ApprovalOutcome.Rejected, unknown);

        // 正对照：同一个未知 id 在这里被拒，而在"广告过的放行 id"上确实放行。
        var allowed = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ => Task.FromResult(Selected("allow-once")));
        Assert.Equal(ApprovalOutcome.AllowedOnce, allowed);
    }

    /// <summary>
    /// 一比一 <c>approval.spec.ts:61</c>：客户端报错 ⇒ 失败关闭，不放行。
    /// </summary>
    [Fact]
    public async Task FailsClosedWhenTheClientErrorsThePermissionRequest()
    {
        var outcome = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ => throw new InvalidOperationException("client gone"));

        Assert.Equal(ApprovalOutcome.Unavailable, outcome);

        // 正对照：同一个委托形状，只是答得上来 ⇒ 放行。
        var allowed = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ => Task.FromResult(Selected("allow-once")));
        Assert.Equal(ApprovalOutcome.AllowedOnce, allowed);
    }

    /// <summary>
    /// 一比一 <c>approval.spec.ts:86</c>：没有协议工具调用身份 ⇒ 不发起权限请求，
    /// 而且不放行。
    /// </summary>
    [Fact]
    public async Task DelegatesRequestsThatHaveNoProtocolToolCallIdentity()
    {
        var asked = false;

        var outcome = await AcpPermissionPolicy.RequestAsync(
            Session,
            callId: null,
            _ =>
            {
                asked = true;
                return Task.FromResult(Selected("allow-once"));
            });

        // 关键：客户端**根本没被问**。
        Assert.False(asked);

        // 而且不放行——「没有工具调用身份」不是「客户端答了放行」。
        Assert.Equal(ApprovalOutcome.Unavailable, outcome);

        // 正对照：有身份 ⇒ 客户端被问、且答什么算什么。
        var allowed = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            _ =>
            {
                asked = true;
                return Task.FromResult(Selected("allow-once"));
            });
        Assert.True(asked);
        Assert.Equal(ApprovalOutcome.AllowedOnce, allowed);
    }

    /// <summary>
    /// 提问请求带着会话 id 与工具调用 id，两个选项广告不变。
    /// </summary>
    /// <remarks>
    /// 上游 <c>index.ts:164-171</c> 那段把 <c>sessionId</c> 与
    /// <c>toolCall</c> 一起发给客户端——客户端要靠工具调用 id 把这次许可
    /// 绑到**那一次**调用上。
    /// </remarks>
    [Fact]
    public async Task SendsTheSessionAndTheToolCallIdentityWithTheAdvertisedOptions()
    {
        AcpPermissionPolicy.AcpPermissionRequest? seen = null;

        var outcome = await AcpPermissionPolicy.RequestAsync(
            Session,
            new ToolCallId("call-9"),
            request =>
            {
                seen = request;
                return Task.FromResult(Selected("allow-once"));
            });

        Assert.Equal(ApprovalOutcome.AllowedOnce, outcome);
        Assert.NotNull(seen);
        Assert.Equal(Session, seen!.SessionId);
        Assert.Equal(new ToolCallId("call-9"), seen.ToolCallId);
        Assert.Equal(2, seen.Options.Count);
        Assert.Equal("allow-once", seen.Options[0].OptionId);
        Assert.Equal("reject-once", seen.Options[1].OptionId);
    }
}
