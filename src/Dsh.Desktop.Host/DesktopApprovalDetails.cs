namespace Dsh.Desktop.Host;

/// <summary>
/// 审批卡片的待决明细接缝（§1216，上游 <c>conversation.approval.detail</c> 子槽的对应物；
/// §1217 落定提供者＝聊天侧的 <see cref="DesktopApprovalCommand"/>，由 <see cref="DesktopSession"/> 实现）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游是 slot registry 里 kind single／scope session 的子槽</b>：聊天侧注册
/// <c>ApprovalCommand</c>，用当前聊天快照解析与 <c>callId</c> 关联的运行中工具调用命令；
/// 待决卡片在正文里按 <c>callId</c> 渲染它。本仓把它收成一个纯值接缝：视图层不认识
/// <c>Context</c>，只按 <see cref="DetailFor"/> 取明细（构造注入优先，否则取当前会话）。
/// </para>
/// <para>
/// <b>明细是工具写的呈现细节，不是诊断。</b> 上游把它渲染在 headline 之下（<c>css.command</c>），
/// 语义是"这次调用是什么"——所以按 <c>callId</c> 关联，而不是按工具名（多张待决可以是同一个
/// 工具的两次调用，明细各说各的）。
/// </para>
/// </remarks>
public interface IDesktopApprovalDetails
{
    /// <summary>接缝的服务名（§1216 保留的装配名；§1217 起明细由当前会话提供）。</summary>
    public const string ServiceName = "desktopApprovalDetails";

    /// <summary>取一次待决的工具自有明细；这个调用没有登记明细时为 <see langword="null"/>。</summary>
    /// <param name="callId">与待决票据关联的工具调用标识。</param>
    /// <returns>工具自有明细文案；没有时为 <see langword="null"/>（明细区不显示）。</returns>
    string? DetailFor(string callId);
}
