namespace Dsh.Session.Format.Catalog;

using Dsh.Session;

/// <summary>第一方消息解释器（上游 <c>message-projections.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这个列表在本仓暂时是空的，而这是一个缺口，不是设计（`C143`）。</b>
/// 上游只有一项：<c>imageOffloadProjection</c>（图片卸载，来自
/// <c>@deepseek-ai/dsh-compaction-image-offload/projection</c>）。那个包尚未移植，
/// 且它与 `C083`/`C092`（文件读路径与图片）是同一块能力。
/// </para>
/// <para>
/// <b>空的后果是可枚举的。</b> 解释器只影响两件事：恢复出来的会话在
/// <c>surface</c> 上怎么解释"图片被卸载了"，以及
/// <c>validateInstalledCurrentSessionArtifact</c> 能不能发现
/// "引用了不存在的图片下标"。前者是显示问题，后者是校验问题——**两者都不会让日志读错**，
/// 因为事件本身仍然原样穿过。所以这一项可以后补，代价是少一条校验。
/// </para>
/// </remarks>
public static class MessageProjections
{
    /// <summary>已安装的解释器定义；恢复监听器由各自所属的插件单独挂载。</summary>
    /// <remarks>
    /// 上游注释强调"恢复监听器另行挂载"：解释器是**纯函数**（事件 → 消息改写），
    /// 而监听器有副作用。把两者混在一个列表里，恢复一份旧日志就会触发插件的副作用。
    /// </remarks>
    public static IReadOnlyList<ISessionMessageProjection> CurrentSessionMessageProjections { get; } = [];
}
