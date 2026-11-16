namespace Dsh.Acp;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// ACP 桥的机器权限策略面：向客户端广告两个一次性选项，并把客户端的应答
/// 映射成封闭结局（上游 <c>packages/acp/acp/src/index.ts:159-177</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（按纯函数面切格，不按类切格）：</b> 上游 <c>index.ts</c> 共
/// 540 行，主体是完整 JSON-RPC 桥（<c>apply()</c>、八个方法处理器、cordis 事件
/// 接线、stdio 传输），依赖 <c>cordis</c>／<c>agent</c>／<c>session-persistence</c>
/// 四个包叠加。本片只落其中<strong>这一组权限应答映射</strong>——它的输入只有
/// 客户端回的那两个选项 id 与「这次提问有没有协议层的工具调用身份」，
/// 零新增依赖。桥本体<b>不提供方法、不假装成功</b>，余账如实写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 上游的三段形状，本仓合成一个纯函数：</b> 上游 <c>ctx.on('approval/request')</c>
/// 那段是「① ownedRecord 门 → ② 造两个选项发给客户端 → ③ 映射 outcome」三步串在
/// 一个监听器里；其中第 ③ 步（映射）是本片落的，第 ① 步（谁拥有这个代理）与
/// 第 ② 步（发请求）需要桥本体的会话注册表与 JSON-RPC 连接 ⇒ 留白。
/// </para>
/// <para>
/// <b>⚠️ 判重（关键）：本仓 <c>Dsh.Approval</c> 也在处理审批结局，但那是
/// <b>另一个观察面</b>。</b> 那层判的是「链内派发」——应答者抛异常、非词表返回值、
/// 信号竞速，结果一律归一成 <see cref="ApprovalOutcome.Unavailable"/>（失败关闭）；
/// 本条判的是「<b>客户端</b>选了什么」——同一个应答联合里，<c>cancelled</c> 归取消、
/// <c>allow-once</c> 归放行、<c>reject-once</c> 归拒绝，而**任何别的选项 id
/// 归拒绝而不是归失败关闭**。上游那句注释把它写死了：「the bridge offers one-shot
/// choices only and never infers a durable grant from an unknown client response」。
/// 两层的失败方向也相反：那层失败关闭（<c>unavailable</c>），这层未知选项是
/// <b>拒绝</b>（<c>rejected</c>）——前者说"没人应答"，后者说"客户端明确选了别的"。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游应答联合是
/// <c>{ outcome: { outcome: 'selected', optionId } }</c> 或
/// <c>{ outcome: { outcome: 'cancelled' } }</c>；本仓收成两态封闭枚举
/// <see cref="AcpPermissionOutcome"/>（<see cref="AcpPermissionOutcome.Selected"/>／
/// <see cref="AcpPermissionOutcome.Cancelled"/>）＋ 一条可选的选项 id。
/// 上游那层「客户端报错 ⇒ 请求失败 ⇒ 捕获 ⇒ 返回 <c>unavailable</c>」在本仓是
/// 调用方给的委托抛异常——本片把「客户端报错」收成一条**显式的**失败关闭出口
/// （<see cref="AcpPermissionPolicy.RequestAsync"/> 的委托抛异常 ⇒ 失败关闭），
/// 因为上游那条失败路径的可观察后果就是「不放行」。
/// </para>
/// <para>
/// <b>⚠️ 上游 <c>optionId</c> 是客户端自定义的字符串，不是封闭词表：</b> 上游只认
/// <c>'allow-once'</c> 一个（<c>outcome.optionId === 'allow-once' ? 'allowed-once' : 'rejected'</c>），
/// 其余一律 <c>rejected</c>。本仓因此保留选项 id 为<strong>自由字符串</strong>，
/// 不造枚举——枚举会把「客户端随便回了个 id」这件事变成非法值，而那正是这条门要防的渗入。
/// </para>
/// </remarks>
public static class AcpPermissionPolicy
{
    /// <summary>上游字面量：一次性放行选项的 id。</summary>
    public const string AllowOnceOptionId = "allow-once";

    /// <summary>上游字面量：一次性拒绝选项的 id。</summary>
    public const string RejectOnceOptionId = "reject-once";

    /// <summary>上游字面量：放行选项的名字。</summary>
    public const string AllowOnceOptionName = "Allow once";

    /// <summary>上游字面量：拒绝选项的名字。</summary>
    public const string RejectOnceOptionName = "Reject";

    /// <summary>上游字面量：放行选项的 kind。</summary>
    public const string AllowOnceOptionKind = "allow_once";

    /// <summary>上游字面量：拒绝选项的 kind。</summary>
    public const string RejectOnceOptionKind = "reject_once";

    /// <summary>
    /// 客户端应答的两种结局（上游那个应答联合）。
    /// </summary>
    public enum AcpPermissionOutcome
    {
        /// <summary>客户端选了一个选项（上游 <c>'selected'</c>）。</summary>
        Selected,

        /// <summary>客户端取消了这次提问（上游 <c>'cancelled'</c>）。</summary>
        Cancelled,
    }

    /// <summary>
    /// 一次面向客户端的权限提问（上游 <c>RequestPermissionRequest</c>）。
    /// </summary>
    /// <param name="SessionId">这次提问归属的会话 id。</param>
    /// <param name="ToolCallId">这次提问指向的工具调用 id。</param>
    /// <param name="Options">广告给客户端的那两个一次性选项。</param>
    public sealed record AcpPermissionRequest(
        SessionId SessionId,
        ToolCallId ToolCallId,
        IReadOnlyList<AcpPermissionOption> Options);

    /// <summary>
    /// 广告给客户端的一个一次性选项（上游 <c>RequestPermissionOption</c>）。
    /// </summary>
    /// <param name="OptionId">选项 id。</param>
    /// <param name="Name">人读名字。</param>
    /// <param name="Kind">选项类别（<c>allow_once</c>／<c>reject_once</c>）。</param>
    public sealed record AcpPermissionOption(string OptionId, string Name, string Kind);

    /// <summary>
    /// 客户端的一次应答（上游 <c>RequestPermissionResponse</c> 的应答面）。
    /// </summary>
    /// <param name="Outcome">客户端的结局。</param>
    /// <param name="OptionId">客户端选中的选项 id；可为 <see langword="null"/>。</param>
    public sealed record AcpPermissionAnswer(
        AcpPermissionOutcome Outcome,
        string? OptionId = null);

    /// <summary>
    /// 向客户端广告的那两个一次性选项（上游 <c>index.ts:167-170</c>）。
    /// </summary>
    /// <returns>两个选项，顺序与上游一致（先放行、后拒绝）。</returns>
    /// <remarks>
    /// <b>永远只有两个，而且都是"一次性"的。</b> 上游不广告"总是允许"：ACP 客户端
    /// 是机器，长期放行是部署策略而不是一次应答能兑现的东西。
    /// </remarks>
    public static IReadOnlyList<AcpPermissionOption> AdvertisedOptions() =>
    [
        new AcpPermissionOption(
            AllowOnceOptionId,
            AllowOnceOptionName,
            AllowOnceOptionKind),
        new AcpPermissionOption(
            RejectOnceOptionId,
            RejectOnceOptionName,
            RejectOnceOptionKind),
    ];

    /// <summary>
    /// 把客户端的应答映射成封闭结局（上游 <c>index.ts:173-176</c>）。
    /// </summary>
    /// <param name="answer">客户端的应答。</param>
    /// <returns>封闭结局。</returns>
    /// <remarks>
    /// <para>
    /// 上游是三行：
    /// </para>
    /// <code>
    /// if (outcome.outcome === 'cancelled') return 'cancelled'
    /// return outcome.optionId === 'allow-once' ? 'allowed-once' : 'rejected'
    /// </code>
    /// <para>
    /// <b>只有 <c>allow-once</c> 能放行，其余一切都是拒绝。</b> 上游那句注释：
    /// 「never infers a durable grant from an unknown client response」——客户端回了
    /// 一个没广告过的选项 id，桥**不**把它当成放行。上游 <c>approval.spec.ts:57</c>
    /// 那条判据专门用 <c>'unknown-grant'</c> 钉死这一格。
    /// </para>
    /// <para>
    /// <b>取消不是拒绝。</b> 上游把 <c>'cancelled'</c> 单独分出来，因为客户端取消
    /// 与客户端明确拒绝在语义上不同（前者是"没答"，后者是"答了不行"）；本仓的
    /// <see cref="ApprovalOutcome"/> 也是四值封闭词表，能分得开。
    /// </para>
    /// </remarks>
    public static ApprovalOutcome Map(AcpPermissionAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        if (answer.Outcome == AcpPermissionOutcome.Cancelled)
        {
            return ApprovalOutcome.Cancelled;
        }

        return string.Equals(answer.OptionId, AllowOnceOptionId, StringComparison.Ordinal)
            ? ApprovalOutcome.AllowedOnce
            : ApprovalOutcome.Rejected;
    }

    /// <summary>
    /// 向客户端发一次权限提问并把应答映射成封闭结局
    /// （上游 <c>index.ts:162-176</c> 的整段）。
    /// </summary>
    /// <param name="sessionId">这次提问归属的会话 id。</param>
    /// <param name="callId">
    /// 这次提问指向的工具调用 id；<see langword="null"/> 表示提问方没有给出
    /// 协议层的工具调用身份。
    /// </param>
    /// <param name="ask">
    /// 真正的提问动作：收到这次提问（两个选项 ＋ 会话 id ＋ 工具调用 id），
    /// 返回客户端的应答。委托抛异常即"客户端报错"。
    /// </param>
    /// <returns>封闭结局。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 没有协议工具调用身份 ⇒ 失败关闭（不提问）。</b> 上游
    /// <c>index.ts:161</c>：<c>if (record === undefined || request.callId === undefined) return next()</c>
    /// ——没有 <c>callId</c> 的提问**不进入 ACP 通道**，而是交回给链上的下一个应答者。
    /// 本仓把"交回下一个应答者"收成一条显式的
    /// <see cref="ApprovalOutcome.Unavailable"/>：<b>没有工具调用身份就没有"这次批准的是
    /// 哪一次调用"，无法问、也不该被当成拒绝</b>——上游那条判据
    /// （<c>approval.spec.ts:86</c>）要的是「不发起权限请求」，而本仓的等价后果是
    /// 「不发起权限请求 ＋ 不放行」。
    /// </para>
    /// <para>
    /// <b>⚠️ 客户端报错 ⇒ 失败关闭，不放行。</b> 上游 <c>index.ts:163-176</c> 那条
    /// <c>.then(({ outcome }) => ...)</c> 链没有 catch，于是客户端报错会**顺着
    /// <c>ctx.on('approval/request')</c> 的返回路径冒泡**，由审批服务那层接住并归一成
    /// <c>'unavailable'</c>（上游 <c>user-approval/src/index.ts:291</c>：
    /// 「A throwing answerer must fail the QUESTION closed」）。本仓把那条容纳显式化：
    /// 委托抛异常 ⇒ <see cref="ApprovalOutcome.Unavailable"/>。
    /// </para>
    /// <para>
    /// <b>⚠️ "谁拥有这个代理"那道门本片不落：</b> 上游第一道门是
    /// <c>ownedRecord(request.agent)</c>——同 id 的冒充者（另一个代理拿着同一个
    /// 会话 id）不得接管这次提问。那道门需要桥本体的会话注册表（<c>sessions.get</c>
    /// ＋ <c>record.owns(agent)</c> 的引用相等判断），本片落不了 ⇒ 留白，
    /// 如实写进 <c>N008</c>。<b>本片的调用方必须自己保证传入的代理是桥拥有的那个。</b>
    /// </para>
    /// </remarks>
    public static async Task<ApprovalOutcome> RequestAsync(
        SessionId sessionId,
        ToolCallId? callId,
        Func<AcpPermissionRequest, Task<AcpPermissionAnswer>> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        // 没有协议工具调用身份 ⇒ 失败关闭（上游不发起权限请求）。
        if (callId is null)
        {
            return ApprovalOutcome.Unavailable;
        }

        AcpPermissionAnswer answer;
        try
        {
            answer = await ask(
                new AcpPermissionRequest(sessionId, callId.Value, AdvertisedOptions())).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 客户端报错 ⇒ 失败关闭（上游那条判据：fails closed when the client errors）。
            return ApprovalOutcome.Unavailable;
        }

        return Map(answer);
    }
}
