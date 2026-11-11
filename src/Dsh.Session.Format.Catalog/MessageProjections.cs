namespace Dsh.Session.Format.Catalog;

using Dsh.Session;

/// <summary>第一方消息解释器（上游 <c>message-projections.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这个列表在本仓暂时是空的，而这是一个缺口，不是设计（`C143`）。</b>
/// 上游只有一项：<c>imageOffloadProjection</c>（图片卸载，来自
/// <c>@deepseek-ai/dsh-compaction-image-offload/projection</c>）。那个包尚未移植，
/// 且它与 `C083`/`C092`（文件读路径与图片）是同一块能力。
/// ⚠️ **§371 时效标注**：上面三句是 §100 时点的快照，按 §337 保留作历史。
/// 逐格复核后发现那个包里需要移植的只有 <c>imageOffloadProjection</c> 这一个**纯函数**：
/// 本仓的投影接口／折叠上下文／事件类型／<c>ImageBlock.Offloaded</c> 早已齐备，
/// 缺的是函数本身，不是整包能力；已由 <see cref="ImageOffloadProjection"/> 补上并挂进下表。
/// 「依赖未移植的包」因此是时点判断，不等于「现在还不能落」。
/// </para>
/// <para>
/// <b>空的后果是可枚举的。</b> 解释器只影响两件事：恢复出来的会话在
/// <c>surface</c> 上怎么解释"图片被卸载了"，以及
/// <c>validateInstalledCurrentSessionArtifact</c> 能不能发现
/// "引用了不存在的图片下标"。前者是显示问题，后者是校验问题——**两者都不会让日志读错**，
/// 因为事件本身仍然原样穿过。所以这一项可以后补，代价是少一条校验。
/// ⚠️ **§371 时效标注**：这一段按 §337 保留作历史。补上投影之后，
/// <c>SurfaceFolding.PlanEvent</c> 遇到 <c>image/offload</c> 不再抛
/// 「requires a message projection」；当前世代的 <c>Session.FromRestore</c> 校验
/// （<c>JsonlGeneration</c> 传的正是这张表）也随之恢复得出被卸载的图片。
/// </para>
/// </remarks>
public static class MessageProjections
{
    /// <summary>已安装的解释器定义；恢复监听器由各自所属的插件单独挂载。</summary>
    /// <remarks>
    /// <para>
    /// 上游注释强调"恢复监听器另行挂载"：解释器是**纯函数**（事件 → 消息改写），
    /// 而监听器有副作用。把两者混在一个列表里，恢复一份旧日志就会触发插件的副作用。
    /// </para>
    /// <para>
    /// ⚠️ **§371 / <c>C143</c>**：这一项与上游 <c>message-projections.ts</c> 一一对应，
    /// 只有 <see cref="ImageOffloadProjection.Instance"/>。它挂在格式装配层而不是插件里，
    /// 因为恢复一份旧日志不该要求先启动插件系统（这个工程的 csproj 注释写过同一条理由）。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ISessionMessageProjection> CurrentSessionMessageProjections { get; } =
        [ImageOffloadProjection.Instance];
}
