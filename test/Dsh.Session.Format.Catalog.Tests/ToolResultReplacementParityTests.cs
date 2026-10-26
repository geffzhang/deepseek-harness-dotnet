namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format.V3ToV4;
using Dsh.Session.Json;
using Dsh.TestSupport.SessionFormatFixtures;

/// <summary>`RestoreCurrent` 的活会话重建**终于有牙齿**：格式层漏掉的那三条工具结果替换规则（`C143`/§131）。</summary>
/// <remarks>
/// <para>
/// <b>这一条回答了 §100 留下的问题："有没有一份产物是格式层接受、活会话拒绝的？"</b>
/// 有，而且原因是结构性的、写在格式层自己的代码里：`V3ToV4/Relationships.cs` 的
/// `Tool(...)` 开头对**非 append 的 `tool/result`** 提前返回——
/// <code>
/// if (@event.Type == "tool/result" &amp;&amp; surfaceOp != "append") { RequireTurn(...); return; }
/// </code>
/// 于是"工具结果的替换"在格式层只查"此刻有开着的轮次"，而活会话的表层实现
/// （`SurfaceFolding.PlanEvent`）对同一件事查三条：**必须只替换一个节点**、**被替换的必须是工具结果**、
/// **除内容之外不许改**。这三条在格式层没有任何对应判据（`grep "only content"` 全仓只命中 `Dsh.Session`）。
/// </para>
/// <para>
/// <b>为什么这条差集能造出来、而"序号空洞"那条造不出来。</b> 序号空洞由 v4 编解码器复用 v2 的行扫描器
/// 就地拒掉（实测：`released v2 row 1 has seq gap (expected 1, got 2)`，两层报的是同一句）；
/// 而工具结果替换的那三条**只存在于活会话**，所以跨着两个表面节点的替换能一路走到重建。
/// </para>
/// <para>
/// <b>两侧都断言，缺一半就不成立。</b> 只说"`Current` 抛了"证明不了活会话是唯一的裁判
/// ——格式层可能也抛、只是先抛。所以同一条产物必须再用 `Transformed` 跑一遍并**成功**：
/// 那一遍是"已发布校验放行了它"的直接证据。
/// </para>
/// <para>
/// <b>夹具由编码器生成。</b> 行不是手写的：`SessionEventJson.Encode` 把 C# 事件编成当前格式的行，
/// 于是 source/消息/表面操作的形状永远与产品一致（§128 的教训：手写 v4 行四次全错）。
/// 手写的只有"那份**磁盘上**的产物"该有的样子——一份跨两节点替换工具结果的日志。
/// </para>
/// </remarks>
public sealed class ToolResultReplacementParityTests
{
    private static readonly SessionId Sid = new("parity");

    private static SessionFormatEvent Row(SessionEvent @event) => SessionEventJson.Encode(@event);

    private static UserMessageEvent User(long seq, string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)]))
        {
            SurfaceOp = SurfaceOp.Append,
            Seq = new SessionSeq(seq),
            Time = seq,
        };

    /// <summary>一份**跨两个表面节点**替换工具结果的当前格式日志。</summary>
    /// <remarks>
    /// 表面走到这里长这样：`[0: turn/start(不是表面节点)] 1: 用户a  2: 用户b`，
    /// 第四条把 1..2 一起换成一个工具结果。格式层只要求"有开着的轮次"就放行；
    /// 活会话要求"恰好一个节点"，于是拒。
    /// </remarks>
    private static IReadOnlyList<SessionFormatEvent> Rows() =>
    [
        Row(new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 0 }),
        Row(User(1, "a")),
        Row(User(2, "b")),
        Row(new ToolResultEvent(
            1,
            1,
            Messages.CreateToolResultMessage(new ToolCallId("call-1"), [new TextBlock("ok")], isError: false))
        {
            SurfaceOp = SurfaceOp.Replace(new SessionSeq(1), new SessionSeq(2)),
            SourceEventSeqs = [new SessionSeq(1), new SessionSeq(2)],
            Seq = new SessionSeq(3),
            Time = 3,
        }),
    ];

    private static SessionFormatArtifact Restore(SessionFormatValidation validation)
    {
        var restore = SessionFormatCatalogAssembly.Catalog.CreateRestore(
            V4.Physical(V4.Header(id: "parity")),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));
        foreach (var row in Rows())
        {
            restore.DecodeRow(row);
        }

        return restore.Finish();
    }

    [Fact]
    public void TheLiveRebuildRejectsAToolResultReplacementTheFormatLayerAccepted()
    {
        // ① 格式层（已发布校验）**看过**这份产物并且放行——这是"活会话不是重复劳动"的前提。
        //    直接调校验器而不是靠 Catalog 的 Transformed 路径：对 v4 产物那条路径是 identity
        //    （`Catalog.CreateRestore` 在 storedVersion == Current 时给 IdentityArtifact），
        //    拿它当"格式层接受"的证据等于什么都没断言。
        var artifact = Restore(SessionFormatValidation.Transformed);
        var formatLayer = ReleasedV4Validation.RestoreReleasedV4Artifact(
            artifact,
            KnownSessionEventTypes.All);
        Assert.Equal(4, formatLayer.Events.Count);

        // ② 当前安装的 Session 拒绝它，而且拒在**那三条格式层没有的规则**上。
        var failure = Assert.Throws<InvalidOperationException>(
            () => Restore(SessionFormatValidation.Current));

        // 断言到规则本身，不是"抛了就行"：位置性的、靠包含某个词命中的断言都曾骗过人（§103）。
        Assert.Contains(
            "tool/result surface replacement must rewrite exactly one current node",
            failure.Message,
            StringComparison.Ordinal);
    }

    /// <summary>`Transformed` 这一侧不重建——用它当对照物才说明"差别在那一步重建上"。</summary>
    /// <remarks>
    /// 没有这一条，上面那条只能证明"`Current` 抛了"；而 `Current` 抛的可能根本不是重建那一步
    /// （比如已发布校验也抛、只是先抛）。两侧都断才闭合。
    /// </remarks>
    [Fact]
    public void TheTransformedValidationDoesNotRebuildTheLiveSession()
    {
        var artifact = Restore(SessionFormatValidation.Transformed);
        Assert.Equal(4, artifact.Events.Count);
    }
}
