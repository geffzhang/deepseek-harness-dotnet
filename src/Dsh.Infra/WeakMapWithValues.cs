namespace Dsh.Infra;

using System.Runtime.CompilerServices;

/// <summary>
/// 弱键、强值、可迭代的表（上游 <c>packages/util/values/src/index.ts</c> 的
/// <c>WeakMapWithValues</c> 类，约 60 行；判据
/// <c>packages/util/values/tests/weak-map-with-values.spec.ts</c> 3 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §453 尾主推荐量 <c>util/values</c>（<c>index.ts</c> 308 行 ＋
/// <c>partial-json.ts</c> 666 行）。<c>index.ts</c> 里 <c>snapshotJsonValue</c>／
/// <c>isJsonValue</c>／<c>deepEqualJson</c>／<c>deepFreeze</c>／<c>assertNever</c>
/// **一条直接判据都没有**（只有 <c>partial-json.spec.ts</c> 的 64 条与
/// <c>weak-map-with-values.spec.ts</c> 的 3 条）⇒ 按 §446 的闸过不了；
/// <c>partial-json.ts</c>（666 行、64 条判据）是独立的一大格，留后。
/// 本片只落 <c>WeakMapWithValues</c>：3 条判据**全部直呼**、零外部依赖。
/// </para>
/// <para>
/// <b>⚠️ 判重（关键）：</b> 本仓有 9 处 <c>ConditionalWeakTable</c> 用法
/// （<c>CallConfig</c>／<c>Entry</c>／<c>ScopedCarrier</c>／<c>ScopeGraph</c>／
/// <c>SessionStore</c>／<c>SessionProjectionRegistry</c>／<c>ToolRuntime</c> 等），
/// 但它们**全是「弱键 → 值」的单向表**，**没有**本类那条语义：
/// **另外维护一个按插入序的强引用值集合，并能在键被回收后仍迭代到值**。
/// 那不是同一观察点。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>WeakMap</c> → <see cref="ConditionalWeakTable{TKey,TValue}"/>。
/// 两者都按**引用**持有键、都不阻止键被回收；区别是
/// <see cref="ConditionalWeakTable{TKey,TValue}"/> 用 <c>AddOrUpdate</c> 表达
/// 「覆盖」，且**没有** <c>delete</c>（要 <c>Remove</c>）与 <c>clear</c>
/// （整个表的语义在 C# 是「换一个新表」）。
/// </item>
/// <item>
/// 上游 <c>readonly values: ReadonlySet&lt;Value&gt;</c> 暴露的是那个
/// <see cref="HashSet{T}"/> 的**活引用**；本仓同样暴露 <see cref="Values"/> 为
/// <see cref="IReadOnlySet{T}"/>，指向内部那个集合——**不是快照**。
/// 这一点必须在这里写明：一个 <c>[.. set]</c> 复制会让「迭代到当前值」这条
/// 语义静默失效，与 §438 那处 <c>SessionStore.MessageProjections</c> 同类。
/// </item>
/// <item>
/// 上游 <c>Value</c> 无约束；本仓 <see cref="HashSet{T}"/> 用默认比较器 ⇒
/// <b>值必须是「同一性可判」的</b>（引用类型默认引用相等、<c>record</c> 是值相等）。
/// 上游注释说「caller-unique value」（一个值只属于一个键），
/// 本仓把这条写进 <see cref="Set"/> 的注释而不是类型约束——**值相等语义由调用方选**。
/// </item>
/// <item>
/// 上游 <c>delete</c> 返回 <c>boolean</c>；本仓 <see cref="Delete"/> 同名同义。
/// </item>
/// </list>
/// </remarks>
/// <typeparam name="TKey">弱持有的查找键（引用类型）。</typeparam>
/// <typeparam name="TValue">强保留的值。</typeparam>
public sealed class WeakMapWithValues<TKey, TValue>
    where TKey : class
{
    // ⚠️ `ConditionalWeakTable<TKey,TValue>` 要求 TValue 是**引用类型**，
    // 而上游的 `TValue` 没有约束（判据里就有 `Value = string`）。
    // 按 §198 改钉：表里存 `object`（值类型在这里装箱），取回时强转。
    // 代价是值类型走一次装箱；收益是不必给本类加 `where TValue : class`，
    // 否则「链式 set 一个 string」这条上游判据在类型上就写不出来。
    private ConditionalWeakTable<TKey, object?> _keys = new();
    private readonly HashSet<TValue> _valueSet = [];

    /// <summary>当前**强保留**的值，按插入顺序（上游 <c>values</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 这是内部集合的活引用，不是快照。</b> 上游暴露的也是
    /// <c>ReadonlySet&lt;Value&gt;</c>（同一个 <c>Set</c> 的只读视图）。
    /// 写成 <c>[.. _valueSet]</c> 会让「迭代到当前值」这条语义静默失效。
    /// </remarks>
    public IReadOnlySet<TValue> Values => _valueSet;

    /// <summary>读一个键关联的值（上游 <c>get</c>）。</summary>
    /// <param name="key">弱持有的查找键。</param>
    /// <returns>关联的值；没有关联时是 <see langword="default"/>。</returns>
    public TValue? Get(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _keys.TryGetValue(key, out var value) ? (TValue?)value : default;
    }

    /// <summary>测试一个键是否有过关联（上游 <c>has</c>）。</summary>
    /// <param name="key">弱持有的查找键。</param>
    /// <returns>键是否在场。</returns>
    public bool Has(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _keys.TryGetValue(key, out _);
    }

    /// <summary>把一个键关联到一个**调用方唯一**的值（上游 <c>set</c>）。</summary>
    /// <param name="key">弱持有的查找键。</param>
    /// <param name="value">强保留、且不属于任何其他键的值。</param>
    /// <returns>本容器（可链式）。</returns>
    /// <remarks>
    /// <para>
    /// <b>三条分支，顺序是契约：</b>
    /// ① 键已有值且**同一个值** ⇒ 立刻返回（不重排插入序、不动集合）；
    /// ② 键已有**不同**值 ⇒ 先把旧值从强保留集合里删掉；
    /// ③ 写入新值并加进集合。
    /// </para>
    /// <para>
    /// <b>少了 ① 会让重复 set 把值挪到集合末尾</b>（<c>HashSet</c> 的
    /// <c>Add</c> 对已在集合里的元素是空操作，但若先 <c>Remove</c> 再 <c>Add</c>
    /// 就变成「移动到末尾」）——而判据里那条
    /// <c>keeps an identical association and replaces its prior retained value</c>
    /// 正是钉「同一个值时插入序不变」。
    /// </para>
    /// <para>
    /// <b>少了 ② 会让旧值永远留在集合里</b>（被强引用拽住、并在迭代里出现两次）。
    /// </para>
    /// </remarks>
    public WeakMapWithValues<TKey, TValue> Set(TKey key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (_keys.TryGetValue(key, out var previousBoxed))
        {
            var previous = (TValue?)previousBoxed;
            if (EqualityComparer<TValue>.Default.Equals(previous!, value))
            {
                return this;
            }

            _valueSet.Remove(previous!);
        }

        _keys.AddOrUpdate(key, value);
        _valueSet.Add(value);
        return this;
    }

    /// <summary>移除一个关联及它强保留的值（上游 <c>delete</c>）。</summary>
    /// <param name="key">弱持有的查找键。</param>
    /// <returns>是否移除了一条关联。</returns>
    /// <remarks>
    /// <b>键不在场时必须返回 <see langword="false"/> 且不动集合</b>——
    /// 上游判据用 <c>values.delete({})</c>（一个从未出现过的键）钉这一点。
    /// </remarks>
    public bool Delete(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!_keys.TryGetValue(key, out var valueBoxed))
        {
            return false;
        }

        _keys.Remove(key);
        _valueSet.Remove((TValue)valueBoxed!);
        return true;
    }

    /// <summary>移除全部关联与强保留的值（上游 <c>clear</c>）。</summary>
    /// <remarks>
    /// <b>键表整个换新</b>（<see cref="ConditionalWeakTable{TKey,TValue}"/> 没有 clear 语义，
    /// 换一个实例才是「清空」），值集合就地 <c>Clear</c>。
    /// </remarks>
    public void Clear()
    {
        _keys = new ConditionalWeakTable<TKey, object?>();
        _valueSet.Clear();
    }
}
