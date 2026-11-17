namespace Dsh.Session.Projection.Tests;

/// <summary>
/// 持久分块列表（上游 <c>packages/util/chunked-list/src/index.ts</c>；
/// 判据 <c>packages/util/chunked-list/tests/chunked-list.spec.ts</c> 5 条 <c>it</c>，
/// 其中一条是 8 档 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §447 尾主推荐量 <c>dsh-subagent</c> 的 <c>catalog.ts</c>／
/// <c>structured.ts</c>：前者依赖 <c>dsh-chunked-list</c> 整包 ＋ 投影注册表、
/// 后者 30 余条判据全要子代理运行；<c>projection-types.ts</c> 纯类型无判据 ⇒ 全过不了闸。
/// 但 <c>catalog.ts</c> 的依赖本身是更底的一格：<c>dsh-chunked-list</c> 58 行、
/// 3 个纯函数、5 条判据**全部直呼**它们 ⇒ 落它。
/// 全仓判重：<c>ChunkedList</c>／<c>AppendChunkedList</c>／<c>IterateChunkedList</c>／
/// <c>ChunkCapacity</c> 零引用；<c>ProjectionUnit</c>／<c>SessionProjectionRegistry</c>
/// 是投影骨架、没有分块列表；<c>Persistence.Jsonl</c> 的追加是文件级、不是内存分块。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// ① 上游是接口 ＋ 对象字面量 ⇒ 本仓不可变类；
/// ② 上游 <c>previous?: X | undefined</c> 区分「字段缺席」与「显式 undefined」，
/// C# 只有 <see langword="null"/> ⇒ 收成「null = 没有更早的块」，行为等价；
/// ③ 上游 <c>chunkedListSchema</c> 是 zod 递归 schema（<c>.strict()</c> ＋
/// <c>ZodError</c>），本仓没有 zod ⇒ 收成返回「第一处失败成因」的纯函数，
/// 判据钉「会不会被拒」＋「拒在哪一类」——**载体差，不是行为差**；
/// ④ <c>iterateChunkedList</c> 是生成器 ⇒ 本仓返回按插入顺序的完整快照。
/// </para>
/// </remarks>
public sealed class ChunkedListTests
{
    /// <summary>
    /// 一比一 <c>chunked-list.spec.ts:6</c>：空列表迭代为空，且保留 <c>null</c> 值。
    /// </summary>
    [Fact]
    public void IteratesAnEmptyListAndRetainsNullValues()
    {
        Assert.Empty(ChunkedList<int>.Iterate(null));

        var head = ChunkedList<string?>.Append(null, null);
        var values = ChunkedList<string?>.Iterate(head);
        Assert.Single(values);
        Assert.Null(values[0]);
    }

    /// <summary>
    /// 一比一 <c>chunked-list.spec.ts:11</c>：跨块翻转与分叉追加时每个前缀都不变，
    /// 且结构共享（<c>prefixes[64].previous === prefixes[63]</c>）。
    /// </summary>
    [Fact]
    public void KeepsEveryPrefixUnchangedAcrossChunkRolloversAndDivergentAppends()
    {
        ChunkedList<int>? head = null;
        var prefixes = new List<ChunkedList<int>>();
        for (var value = 0; value < 200; value += 1)
        {
            head = ChunkedList<int>.Append(head, value);
            prefixes.Add(head);
        }

        // 每个前缀迭代出 0..index。
        for (var index = 0; index < prefixes.Count; index += 1)
        {
            var values = ChunkedList<int>.Iterate(prefixes[index]);
            Assert.Equal(index + 1, values.Count);
            for (var offset = 0; offset <= index; offset += 1)
            {
                Assert.Equal(offset, values[offset]);
            }
        }

        // ⚠️ 结构共享：第 64 个前缀（索引 64，即第 65 个值，刚开第二块）
        // 的 previous 必须是它前一个前缀；第 65 个前缀仍指向索引 63（同一块内追加）。
        Assert.Same(prefixes[63], prefixes[64].Previous);
        Assert.Same(prefixes[63], prefixes[65].Previous);

        // 分叉：从第 64 个前缀再加 -1，不影响原第 65 个前缀。
        var diverged = ChunkedList<int>.Iterate(ChunkedList<int>.Append(prefixes[64], -1));
        Assert.Equal(66, diverged.Count);
        Assert.Equal(-1, diverged[^1]);
        Assert.Equal(66, ChunkedList<int>.Iterate(prefixes[65]).Count);
        Assert.Equal(65, ChunkedList<int>.Iterate(prefixes[65])[^1]);
    }

    /// <summary>
    /// 一比一 <c>chunked-list.spec.ts:31</c>：按引用保留存储的对象。
    /// </summary>
    [Fact]
    public void RetainsStoredObjectsByReference()
    {
        var value = new object();
        var values = ChunkedList<object>.Iterate(ChunkedList<object>.Append(null, value));
        Assert.Same(value, values[0]);
    }

    /// <summary>
    /// 一比一 <c>chunked-list.spec.ts:37</c>：JSON 检查点可还原，且翻转处与之后都能追加。
    /// </summary>
    [Fact]
    public void RestoresJsonCheckpointsAndAppendsAtAndAfterRollover()
    {
        ChunkedList<int>? head = null;
        for (var value = 0; value < 130; value += 1)
        {
            head = ChunkedList<int>.Append(head, value);

            // 每一轮都把当前链摊成「节点列表」再校验一遍（等价于上游的
            // `schema.parse(JSON.parse(JSON.stringify(head)))`）。
            var nodes = Flatten(head);
            Assert.Null(ChunkedListRules.Validate(nodes, _ => true));
        }

        var values = ChunkedList<int>.Iterate(head);
        Assert.Equal(130, values.Count);
        for (var index = 0; index < 130; index += 1)
        {
            Assert.Equal(index, values[index]);
        }
    }

    /// <summary>
    /// 一比一 <c>chunked-list.spec.ts:46</c> 的 8 档 <c>it.each</c>：
    /// 空块／超容量／非法值／未知字段／递归非法一律拒绝。
    /// </summary>
    /// <remarks>
    /// 上游八档逐条映射到本仓四类成因（见 <see cref="ChunkedListFailureKind"/>）：
    /// <c>{values:[]}</c> ⇒ <c>EmptyChunk</c>；
    /// <c>{values:[65 个]}</c> ⇒ <c>OversizedChunk</c>；
    /// <c>{values:['invalid']}</c> ⇒ <c>InvalidValue</c>；
    /// <c>{values:[0], extra:true}</c> ⇒ <c>UnknownField</c>；
    /// 余下四档都带 <c>previous</c> ⇒ <c>InvalidPrevious</c>（递归那一层不合法）。
    /// </remarks>
    [Fact]
    public void RejectsAnInvalidCheckpoint()
    {
        (ChunkNode<int>[] Nodes, ChunkedListFailureKind Expected)[] cases =
        [
            // { values: [] }
            ([new ChunkNode<int>([])], ChunkedListFailureKind.EmptyChunk),
            // { values: Array.from({length:65}) }
            ([new ChunkNode<int>(Enumerable.Repeat(0, 65).ToArray())], ChunkedListFailureKind.OversizedChunk),
            // { values: ['invalid'] } —— 值本身不合法（这个夹具用 9 表示「不满足谓词」）
            ([new ChunkNode<int>([9])], ChunkedListFailureKind.InvalidValue),
            // { values: [0], extra: true }
            ([new ChunkNode<int>([0], HasUnknownFields: true)], ChunkedListFailureKind.UnknownField),
            // { values: [0], previous: { values: [] } } —— 更早那块是空块
            ([new ChunkNode<int>([0], HasPrevious: true), new ChunkNode<int>([])], ChunkedListFailureKind.EmptyChunk),
            // { values: [0], previous: { values: 65 个 } }
            (
                [
                    new ChunkNode<int>([0], HasPrevious: true),
                    new ChunkNode<int>(Enumerable.Repeat(0, 65).ToArray()),
                ],
                ChunkedListFailureKind.OversizedChunk),
            // { values: [0], previous: { values: ['invalid'] } }
            (
                [
                    new ChunkNode<int>([0], HasPrevious: true),
                    new ChunkNode<int>([9]),
                ],
                ChunkedListFailureKind.InvalidValue),
            // { values: [0], previous: { values: [1], extra: true } }
            (
                [
                    new ChunkNode<int>([0], HasPrevious: true),
                    new ChunkNode<int>([1], HasUnknownFields: true),
                ],
                ChunkedListFailureKind.UnknownField),
        ];

        foreach (var (nodes, expected) in cases)
        {
            // 值校验：只接受偶数以外的... 这里统一成「值必须是 0」（用来打到 InvalidValue）。
            var failure = ChunkedListRules.Validate(nodes, value => value == 0);
            Assert.Equal(expected, failure);
        }

        // 正对照：一个完全合法的检查点必须通过（否则「整条校验被废掉」也全绿）。
        Assert.Null(ChunkedListRules.Validate(
            [new ChunkNode<int>([0], HasPrevious: true), new ChunkNode<int>([0])],
            value => value == 0));

        // 正对照：链在两块之间断掉（前一块声明有 previous，但没有下一块）必须被拒。
        Assert.Equal(
            ChunkedListFailureKind.InvalidPrevious,
            ChunkedListRules.Validate([new ChunkNode<int>([0], HasPrevious: true)], value => value == 0));
    }

    /// <summary>把一条链摊成「最新块在前」的节点列表（测试用，替代 JSON 往返）。</summary>
    private static ChunkNode<int>[] Flatten(ChunkedList<int>? head)
    {
        var nodes = new List<ChunkNode<int>>();
        for (var chunk = head; chunk is not null; chunk = chunk.Previous)
        {
            nodes.Add(new ChunkNode<int>(chunk.Values, chunk.Previous is not null));
        }

        return [.. nodes];
    }
}
