namespace Dsh.Session.Projection;

/// <summary>
/// 持久化的只增列表：有界复制、JSON 检查点校验（上游
/// <c>packages/util/chunked-list/src/index.ts</c>，58 行 3 个纯函数；
/// 判据 <c>packages/util/chunked-list/tests/chunked-list.spec.ts</c> 5 条 <c>it</c>，
/// 其中一条是 8 档 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §447 尾主推荐量 <c>dsh-subagent</c> 的 <c>catalog.ts</c>／
/// <c>structured.ts</c>：前者的 <c>subagentCatalogProjectionDefinition</c> 与
/// <c>fold(events)</c> 依赖 <c>dsh-chunked-list</c> 整包 ＋ 投影注册表，
/// 后者的 30 余条判据全要子代理运行（<c>run_code</c>／post-execute 包装／PTC 模式）；
/// <c>projection-types.ts</c> 纯类型无判据 ⇒ 都过不了「零新增依赖 ＋ 直呼判据」闸。
/// 但 <c>catalog.ts</c> 的依赖本身是一格更底的东西：<c>dsh-chunked-list</c> 只有
/// 58 行、3 个纯函数、5 条判据**全部直呼**它们 ⇒ 本片落它。上游 <c>catalog.ts</c>
/// 与其余文件仍<b>不提供方法、不假装成功</b>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>ChunkedList</c>／
/// <c>AppendChunkedList</c>／<c>IterateChunkedList</c>／<c>ChunkCapacity</c> 零引用；
/// <c>Dsh.Session.Projection</c> 自己的 <c>ProjectionUnit</c>／
/// <c>SessionProjectionRegistry</c> 是投影注册与解释器骨架，**没有**分块列表；
/// <c>Dsh.Session.Persistence.Jsonl</c> 的日志追加是文件级的、不是内存分块。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>ChunkedList&lt;T&gt;</c> 是**接口**（<c>readonly values</c> ＋
/// <c>readonly previous?</c>），对象字面量构造；本仓用 <see cref="ChunkedList{T}"/>
/// 类（不可变、构造即冻结值数组），观察面一致。
/// </item>
/// <item>
/// 上游 <c>previous?: ChunkedList&lt;T&gt; | undefined</c> 与「字段缺席」是两回事
/// （<c>{ values: [v] }</c> vs <c>{ values: [v], previous: undefined }</c>）；
/// C# 只有 <see langword="null"/> 一个表达 ⇒ 落成 `<see langword="null"/> = 没有上一块`，
/// 与上游的**行为**等价（<c>iterate</c> 与 <c>append</c> 都不区分这两种）。
/// </item>
/// <item>
/// 上游 <c>chunkedListSchema(valueSchema)</c> 是递归 zod schema（<c>z.lazy</c> ＋
/// <c>.strict()</c>）；本仓没有 zod ⇒ 收成
/// <see cref="ChunkedListRules.Validate{T}"/>，返回**第一处**失败原因
/// （空块／超容量／未知字段／递归非法四类），判据钉的是「会不会拒」而不是
/// 「zod 的哪种错误类型」。这是**载体差**：zod 的 <c>ZodError</c> 在本仓没有等价物，
/// 但「非法检查点必须被拒」这条后果逐档保留。
/// </item>
/// <item>
/// 上游 <c>iterateChunkedList</c> 是生成器；本仓返回
/// <see cref="IReadOnlyList{T}"/>（按插入顺序的完整快照）。上游注释写明
/// 「O(N) time and O(N / 64) scratch space」——本仓的实现同样只用一个链栈，
/// 空间量级相同。
/// </item>
/// </list>
/// </remarks>
public static class ChunkedLists
{
    /// <summary>一块最多装多少个值（上游 <c>CHUNK_CAPACITY</c>）。</summary>
    public const int ChunkCapacity = 64;
}

/// <summary>
/// 一个不可变的只增分块列表（上游 <c>ChunkedList&lt;T&gt;</c> 接口）。
/// </summary>
/// <typeparam name="T">元素类型。</typeparam>
/// <param name="values">最新一块的值，按插入顺序。</param>
/// <param name="previous">更早的块；没有更早的块时为 <see langword="null"/>。</param>
/// <remarks>
/// <b>调用方把节点、数组与存储的值都当作不可变。</b> 操作共享值与更早的块——
/// 这是「有界复制」的全部意义：追加最多复制一块（64 个值），其余块按引用共享。
/// </remarks>
public sealed class ChunkedList<T>(IReadOnlyList<T> values, ChunkedList<T>? previous = null)
{
    /// <summary>最新一块的值，按插入顺序。</summary>
    public IReadOnlyList<T> Values { get; } = values;

    /// <summary>更早的块；没有更早的块时为 <see langword="null"/>。</summary>
    public ChunkedList<T>? Previous { get; } = previous;

    /// <summary>
    /// 追加一个值而不修改输入，最多复制一块 64 个值（上游 <c>appendChunkedList</c>）。
    /// </summary>
    /// <param name="head">当前列表；空列表为 <see langword="null"/>。</param>
    /// <param name="value">要按引用保留的值。</param>
    /// <returns>共享未变更早块的新列表。</returns>
    /// <remarks>
    /// <b>两块的分界只有一个谓词：<c>head.values.length === CHUNK_CAPACITY</c>。</b>
    /// 满了就开新块（新块只有这一个值、<c>previous</c> 指向旧头）；没满就在当前块尾部
    /// 追加（**只复制这一块**，更早的块仍共享）。写成「总是开新块」会让 200 次追加
    /// 变成 200 块、<c>prefixes[64].previous</c> 那条判据立刻红。
    /// </remarks>
    public static ChunkedList<T> Append(ChunkedList<T>? head, T value)
    {
        if (head is null || head.Values.Count >= ChunkedLists.ChunkCapacity)
        {
            return new ChunkedList<T>([value], head);
        }

        var extended = new T[head.Values.Count + 1];
        for (var index = 0; index < head.Values.Count; index += 1)
        {
            extended[index] = head.Values[index];
        }

        extended[^1] = value;
        return new ChunkedList<T>(extended, head.Previous);
    }

    /// <summary>
    /// 按插入顺序访问全部值（上游 <c>iterateChunkedList</c>）。
    /// </summary>
    /// <param name="head">当前列表；空列表为 <see langword="null"/>。</param>
    /// <returns>按插入顺序的完整快照，按引用保留存储的值。</returns>
    /// <remarks>
    /// <b>先把链收集进栈、再反向展开。</b> 这样时间 O(N)、辅助空间 O(N / 64)，
    /// 且不递归——链长可以到「值个数 / 64」，递归写法在长列表上会爆栈。
    /// <b><see langword="default"/>（<c>null</c>）值必须原样保留</b>：
    /// 上游判据第一条就用它钉这一点。
    /// </remarks>
    public static IReadOnlyList<T> Iterate(ChunkedList<T>? head)
    {
        var chunks = new List<ChunkedList<T>>();
        for (var chunk = head; chunk is not null; chunk = chunk.Previous)
        {
            chunks.Add(chunk);
        }

        var total = 0;
        foreach (var chunk in chunks)
        {
            total += chunk.Values.Count;
        }

        var values = new T[total];
        var cursor = 0;
        for (var index = chunks.Count - 1; index >= 0; index -= 1)
        {
            var chunk = chunks[index];
            for (var offset = 0; offset < chunk.Values.Count; offset += 1)
            {
                values[cursor] = chunk.Values[offset];
                cursor += 1;
            }
        }

        return values;
    }
}

/// <summary>
/// 检查点校验的失败成因（上游 <c>chunkedListSchema</c> 那四类拒绝的等价物）。
/// </summary>
public enum ChunkedListFailureKind
{
    /// <summary>块的 <c>values</c> 为空（上游 <c>.min(1)</c>）。</summary>
    EmptyChunk,

    /// <summary>块的值超过 64 个（上游 <c>.max(CHUNK_CAPACITY)</c>）。</summary>
    OversizedChunk,

    /// <summary>出现了 schema 之外的字段（上游 <c>.strict()</c>）。</summary>
    UnknownField,

    /// <summary>某个值本身不合法（上游逐值 <c>valueSchema</c>）。</summary>
    InvalidValue,

    /// <summary>递归的 <c>previous</c> 块本身不合法。</summary>
    InvalidPrevious,
}

/// <summary>
/// 分块列表检查点的校验规则（上游 <c>chunkedListSchema</c> ＋ <c>.strict()</c> 的等价物）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是载体差（§198），不是行为差。</b> 上游返回一个 zod 递归 schema，
/// 校验失败抛 <c>ZodError</c>；本仓没有 zod，收成「返回第一处失败原因」的纯函数。
/// 判据钉的仍是「这个检查点会不会被拒」以及**拒在哪一类**——
/// 上游那 8 档 <c>it.each</c> 逐档对应本仓四类成因（见判据文件）。
/// </para>
/// <para>
/// <b>「未知字段」这一档必须真的判。</b> 上游用 <c>.strict()</c>：一个多出来的
/// <c>extra: true</c> 会让整个检查点被拒。这正是「JSON 检查点不是任意 JSON」的
/// 具体落点——少了它，一份被别的版本写坏的数据会被静默接受。
/// </para>
/// </remarks>
public static class ChunkedListRules
{
    /// <summary>校验一个检查点。</summary>
    /// <typeparam name="T">元素类型（已由调用方解析）。</typeparam>
    /// <param name="nodes">按块给出的 <c>(values, hasPrevious)</c>，从最新块到最旧块。</param>
    /// <param name="isValidValue">逐值校验；省略表示不校验值本身。</param>
    /// <returns>成功为 <see langword="null"/>；失败为第一处成因。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="nodes"/> 为 <see langword="null"/>。</exception>
    public static ChunkedListFailureKind? Validate<T>(
        IReadOnlyList<ChunkNode<T>> nodes,
        Func<T, bool>? isValidValue = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        if (nodes.Count == 0)
        {
            // 没有节点 = 「空列表」是合法的检查点（上游 `previous` 可选）；
            // 真正的空块由下面的每块判定负责。
            return null;
        }

        for (var index = 0; index < nodes.Count; index += 1)
        {
            var node = nodes[index];
            if (node.Values.Count == 0)
            {
                return ChunkedListFailureKind.EmptyChunk;
            }

            if (node.Values.Count > ChunkedLists.ChunkCapacity)
            {
                return ChunkedListFailureKind.OversizedChunk;
            }

            if (node.HasUnknownFields)
            {
                return ChunkedListFailureKind.UnknownField;
            }

            if (isValidValue is not null)
            {
                foreach (var value in node.Values)
                {
                    if (!isValidValue(value))
                    {
                        return ChunkedListFailureKind.InvalidValue;
                    }
                }
            }

            // 链的完整性两个方向都要判：
            // ① 最后一块**之外**的每一块都必须声明「还有更早的块」（否则链在中间断了）；
            // ② **最后一块**必须声明「没有更早的块」——它声明了却拿不出下一块，
            //    同样是链断了（这份检查点缺了更旧的那截）。
            var isLast = index == nodes.Count - 1;
            if (isLast == node.HasPrevious)
            {
                return ChunkedListFailureKind.InvalidPrevious;
            }
        }

        return null;
    }
}

/// <summary>
/// 检查点里的一个块（上游 <c>{ values, previous? }</c> 的扁平化表示）。
/// </summary>
/// <typeparam name="T">元素类型。</typeparam>
/// <param name="Values">这一块的值。</param>
/// <param name="HasPrevious">这一块是否声明了更早的块。</param>
/// <param name="HasUnknownFields">这一块是否带了 schema 之外的字段（上游 <c>.strict()</c> 的观察面）。</param>
public sealed record ChunkNode<T>(
    IReadOnlyList<T> Values,
    bool HasPrevious = false,
    bool HasUnknownFields = false);
