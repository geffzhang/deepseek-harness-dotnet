namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// <c>C143</c> 的第一半：<c>imageOffloadProjection</c> 现在装进
/// <see cref="MessageProjections.CurrentSessionMessageProjections"/>，
/// <c>image/offload</c> 事件不再让折叠器抛「缺解释器」。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游
/// <c>packages/compaction/compaction-image-offload/tests/projection.spec.ts</c></b>：
/// 合法档逐位标记图片、畸形输入在 append／replay／fold 三条路都拒且无部分应用、
/// 恢复／fork 后标记保真。本仓四条全部走 <see cref="SurfaceFolding.Fold"/> 真入口
/// （<c>Session.FromRestore</c> 与 <c>JsonlGeneration</c> 用的同一个折叠器）。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305）</b>：落码前从真入口实测，空表与当前表都抛
/// <c>session event "image/offload" requires a message projection</c>；
/// 落码后当前表走进算法（<c>image index 1 does not exist</c>），差集成立。
/// </para>
/// <para>
/// <b>夹具只造算法真正读到的那一格。</b> 投影只判 <c>block is ImageBlock</c> 与
/// <c>Offloaded</c>，完全不读 <c>Attachment</c>，所以这里用 <c>null!</c> 作附件引用
/// 而不是去搭一份完整的 <c>ImageAttachmentRef</c>；这样判据钉的是「按深度优先下标标记」，
/// 不会被附件的字节／尺寸／媒体类型分散。
/// </para>
/// </remarks>
public sealed class ImageOffloadProjectionTests
{
    private static ImageBlock Picture(bool offloaded = false) => new(null!, offloaded);

    private static UserMessageEvent User(long seq, params ContentBlock[] content) =>
        new(Messages.CreateUserMessage(content))
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = SurfaceOp.Append,
        };

    private static UnknownSessionEvent Offload(long seq, object? data) =>
        new("image/offload", data)
        {
            Seq = new SessionSeq(seq),
            Time = seq,
        };

    private static IDictionary<string, object?> Targets(params object?[] targets) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["targets"] = targets,
        };

    private static IDictionary<string, object?> Target(long seq, params object?[] indexes) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["seq"] = seq,
            ["imageIndexes"] = indexes,
        };

    private static IReadOnlyList<SessionEvent> Events(UserMessageEvent user, object? data) =>
        [user, Offload(1, data)];

    private static bool[] Marked(Message message) =>
        message.Content.OfType<ImageBlock>().Select(image => image.Offloaded).ToArray();

    /// <summary>选中的那一张被标成 offloaded，其余逐位不变；身份与未选中的块实例都保住。</summary>
    /// <remarks>
    /// <b>断言写在动作后果上。</b> 只判「有一条改写」时，「把三张全标上」也全绿；
    /// <c>Assert.Same</c> 钉的是上游 <c>toBe</c>（未被选中的内容块不换实例），
    /// 原事件仍不带 offloaded 钉的是「日志本身原样穿过」。
    /// </remarks>
    [Fact]
    public void OnlyTheSelectedImageOccurrenceIsMarkedAndTheSourceStaysUntouched()
    {
        var before = new TextBlock("before");
        var first = Picture();
        var second = Picture();
        var third = Picture();
        var after = new TextBlock("after");
        var user = User(0, before, first, second, third, after);

        var result = SurfaceFolding.Fold(
            Events(user, Targets(Target(0, 1L))),
            MessageProjections.CurrentSessionMessageProjections);

        var projected = result.ProjectedMessages[new SessionSeq(0)];
        Assert.Equal(new[] { false, true, false }, Marked(projected));
        Assert.Equal(user.Message.Id, projected.Id);
        Assert.Same(before, projected.Content[0]);
        Assert.Same(first, projected.Content[1]);
        Assert.Same(third, projected.Content[3]);
        Assert.Same(after, projected.Content[4]);

        // 原始事件一点没被改写：日志本身原样穿过，只有派生消息换了内容列表。
        Assert.False(second.Offloaded);
        Assert.Same(second, user.Message.Content[2]);
        Assert.NotSame(user.Message.Content, projected.Content);
    }

    /// <summary>两档不同的下标各自跑完并逐位对比（属性组合 ≠ 固定单点）。</summary>
    /// <remarks>
    /// 只判「选 [1]」这一档时，「一律标第一张」或「一律全标」都可能全绿；
    /// 第二档选 [0,2] 让两档的期望值逐位不同。
    /// </remarks>
    [Fact]
    public void DifferentIndexSelectionsProduceDifferentMarkedVectors()
    {
        var actual = new List<bool[]>();
        foreach (var (data, expected) in new (object? Data, bool[] Expected)[]
        {
            (Targets(Target(0, 1L)), new[] { false, true, false }),
            (Targets(Target(0, 0L, 2L)), new[] { true, false, true }),
        })
        {
            var user = User(0, Picture(), Picture(), Picture());
            var result = SurfaceFolding.Fold(
                Events(user, data),
                MessageProjections.CurrentSessionMessageProjections);
            actual.Add(Marked(result.ProjectedMessages[new SessionSeq(0)]));
            Assert.Equal(expected, actual[^1]);
        }

        Assert.Equal(new[] { false, true, false }, actual[0]);
        Assert.Equal(new[] { true, false, true }, actual[1]);
    }

    /// <summary>上游 17 档畸形输入在折叠真入口全部被拒，且没有部分应用。</summary>
    /// <remarks>
    /// <b>否定断言必配成功路径正对照</b>：末尾同一份日志换合法载荷必须成功并真的标上。
    /// 少了它，「把整条投影废掉」也全绿。所有档位都断言异常文案含
    /// <c>image/offload</c>，于是「被别处一句无关异常挡住」不会冒充通过。
    /// </remarks>
    [Fact]
    public void MalformedSelectionsAreRejectedBeforeAnyMessageIsRewritten()
    {
        var cases = new (string Name, object? Data)[]
        {
            ("null data", null),
            ("empty data", new Dictionary<string, object?>(StringComparer.Ordinal)),
            ("empty targets", Targets()),
            ("targets not a list", new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["targets"] = "bad",
            }),
            ("null target", Targets((object?)null)),
            ("missing imageIndexes", new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["seq"] = 0L,
            }),
            ("extra target key", new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["seq"] = 0L,
                ["imageIndexes"] = new object?[] { 0L },
                ["extra"] = true,
            }),
            ("negative seq", Targets(Target(-1, 0L))),
            ("negative index", Targets(Target(0, -1L))),
            ("fractional index", Targets(Target(0, 0.5d))),
            ("string index", Targets(Target(0, "0"))),
            ("descending indexes", Targets(Target(0, 1L, 0L))),
            ("duplicate indexes", Targets(Target(0, 0L, 0L))),
            ("duplicate target seq", Targets(Target(0, 0L), Target(0, 1L))),
            ("seq not a surface node", Targets(Target(1, 0L))),
            ("index beyond image count", Targets(Target(0, 2L))),
            ("already offloaded", Targets(Target(0, 0L))),
        };

        foreach (var (name, data) in cases)
        {
            var user = User(0, Picture(offloaded: name == "already offloaded"), Picture());
            var error = Assert.Throws<InvalidOperationException>(
                () => SurfaceFolding.Fold(
                    Events(user, data),
                    MessageProjections.CurrentSessionMessageProjections));
            Assert.Contains("image/offload", error.Message, StringComparison.Ordinal);
        }

        // 正对照：同一份日志换合法载荷，折叠成功且真的标上，不是「整条路都走不通」。
        var healthy = User(0, Picture(), Picture());
        var result = SurfaceFolding.Fold(
            Events(healthy, Targets(Target(0, 1L))),
            MessageProjections.CurrentSessionMessageProjections);
        Assert.Equal(new[] { false, true }, Marked(result.ProjectedMessages[new SessionSeq(0)]));
    }

    /// <summary>当前表恰好一项、用上游字面量按类型命中；空表与当前表构成差集。</summary>
    /// <remarks>
    /// <b>按 §370 教训，前三条都用常量/表名读，改错类型名会跟着一起改全绿</b> ⇒
    /// 这条用上游字面量 <c>"image/offload"</c> 钉住。差集是 <c>C143</c> 的核心后果：
    /// 空表折叠会抛「requires a message projection」，装了表就恢复得出改写。
    /// </remarks>
    [Fact]
    public void TheCurrentTableIsTheOnlyProjectionAndBeatsTheEmptyTable()
    {
        var table = MessageProjections.CurrentSessionMessageProjections;
        var projection = Assert.Single(table);
        Assert.Equal("image/offload", projection.Type);
        Assert.Same(ImageOffloadProjection.Instance, projection);

        var user = User(0, Picture(), Picture());
        var events = Events(user, Targets(Target(0, 1L)));

        var missing = Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(events, []));
        Assert.Contains("requires a message projection", missing.Message, StringComparison.Ordinal);

        var folded = SurfaceFolding.Fold(events, table);
        Assert.Equal(new[] { false, true }, Marked(folded.ProjectedMessages[new SessionSeq(0)]));

        // 正对照：没有卸载决策的健康日志一条改写都不该产生。
        var plain = SurfaceFolding.Fold([User(0, Picture(), Picture())], table);
        Assert.Empty(plain.ProjectedMessages);
        Assert.Equal(new[] { new SessionSeq(0) }, plain.Nodes);
    }
}
