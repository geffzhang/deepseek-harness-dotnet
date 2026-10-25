namespace Dsh.Session.Format.Catalog;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;
using Dsh.Session.Format.V2ToV3;
using Dsh.Session.Format.V3ToV4;

/// <summary>历史目录：v0–v3，只用来取证，永远不补全父目录（上游 <c>historical.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它存在的理由是"证据不能递归"。</b> 补全一个父会话的 <c>subagent/catalog</c> 需要它的
/// 子会话 id 与创建时刻；那些子会话本身可能又是 v3 日志。若用**当前**目录去读它们，
/// 每条 v3 子日志都会再要求"它自己的子会话证据"，无限递归下去。
/// 历史目录把链截到 v3 就停：读子会话只需要它的头与继承切点，不需要补它的目录。
/// </para>
/// <para>
/// <b>词表也不同，而且这一条是硬要求。</b> 历史目录用
/// <see cref="V4ExtensionIdentities.ReleasedV3EventTypes"/>（v3 读者认识的那 57 个名字），
/// 于是"当年还不认识、后来才被认识的"事件在历史路径上**保持原名**；而当前目录用的是
/// 今天的词表，同一个事件会被命名空间化成 <c>plugin:…</c>。两边对同一份日志给出不同的
/// 事件类型，这不是 bug——这是"当时的读者看到的"与"今天的读者看到的"的差别。
/// </para>
/// </remarks>
public static class HistoricalCatalog
{
    /// <summary>历史目录的选项。</summary>
    public static SessionFormatCatalogOptions Options { get; } = new(
        CurrentVersion: 3,
        Codecs: [ReleasedV0Codecs.V0, ReleasedV0Codecs.V1, ReleasedV2SessionFormatCodec.Instance, ReleasedV3SessionFormatCodec.Instance],
        Migrations:
        [
            SessionFormatV0ToV1Migration.Instance,
            SessionFormatV1ToV2Migration.Instance,
            SessionFormatV2ToV3Migration.Instance,
        ],
        RestoreCurrentHeader: header =>
        {
            ReleasedV3Validation.AssertReleasedV3Header(header);
            return header;
        },
        RestoreCurrent: RestoreV3,
        RestoreTransformedCurrent: RestoreV3,
        CurrentEncoder: ReleasedV3SessionFormatCodec.Instance);

    /// <summary>v0–v3 的解码，用于历史子会话身份；从不发布或补全父目录（上游 <c>historicalSessionFormatCatalog</c>）。</summary>
    public static ISessionFormatCatalog Catalog { get; } = SessionFormatCatalog.Create(Options);

    /// <summary>用 v3 词表校验一份 v3 产物。</summary>
    /// <param name="artifact">产物。</param>
    /// <returns>同一个产物。</returns>
    private static SessionFormatArtifact RestoreV3(SessionFormatArtifact artifact) =>
        ReleasedV3Validation.RestoreReleasedV3Artifact(artifact, V4ExtensionIdentities.ReleasedV3EventTypes);
}

/// <summary>把"一个父会话的历史子会话证据"绑进静态目录（上游 <c>children.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么必须显式绑定，而不是"自己去找"。</b> 子会话证据在磁盘的另一处，
/// 父会话的日志里没有。上游因此让 v3→v4 的边**只有两种形态**：声明（只有头，
/// 读正文就抛）与绑定（带证据）。本仓照做，见 `C136`。
/// </para>
/// <para>
/// <b>空数组是一次声明，不是"没声明"。</b> <c>[]</c> 说的是"这个父会话没有子会话"，
/// 于是 v3→v4 可以放心地写一条空的 <c>subagent/catalog</c>；而"不知道它有没有"只能拒。
/// 这两种状态在类型上都是"一个数组"，区别只在于调用方**调了没调**
/// <see cref="Create"/>——所以静态目录的 v3→v4 边是声明形态。
/// </para>
/// <para>
/// <b>每次 <see cref="Create"/> 都建一份新目录。</b> 上游用引用相等把新的 v3→v4 边换进
/// 迁移表，其余边原样复用；本仓也一样，因为"每条边各自持有还原状态"这条约束意味着
/// 目录之间不能共享正在使用中的边实例。
/// </para>
/// </remarks>
public static class ChildrenCatalog
{
    /// <summary>组一份目录，其中 v3→v4 边已知某个父会话的历史子会话。</summary>
    /// <param name="children">完整子会话证据；空数组表示"没有子会话"。</param>
    /// <returns>一份目录：每份产物有独立的还原状态，当前格式的读取方不变。</returns>
    public static ISessionFormatCatalog Create(IReadOnlyList<SessionJsonValue> children)
    {
        ArgumentNullException.ThrowIfNull(children);

        var bound = SessionFormatV3ToV4Migration.Create(children);
        var options = SessionFormatCatalogAssembly.Options;

        // 只换那一条边，其余原样——上游写的是 edge === sessionFormatV3ToV4 ? migration : edge。
        // 这里的"同一条边"靠目标版本识别（v3→v4 只有一条），不靠引用相等：
        // 本仓的静态边是 ISessionFormatMigration 实例，而 Create 返回的也是实例，
        // 两者没有共享的标识可用。
        var migrations = options.Migrations
            .Select(edge => edge.FromVersion == 3 && edge.ToVersion == 4 ? bound : edge)
            .ToArray();

        return SessionFormatCatalog.Create(options with { Migrations = migrations });
    }
}
