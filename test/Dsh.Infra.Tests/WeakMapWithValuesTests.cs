namespace Dsh.Infra.Tests;

/// <summary>
/// 弱键、强值、可迭代的表（上游 <c>packages/util/values/src/index.ts</c> 的
/// <c>WeakMapWithValues</c>；判据
/// <c>packages/util/values/tests/weak-map-with-values.spec.ts</c> 3 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §453 尾主推荐量 <c>util/values</c>。<c>index.ts</c> 里
/// <c>snapshotJsonValue</c>／<c>isJsonValue</c>／<c>deepEqualJson</c>／<c>deepFreeze</c>／
/// <c>assertNever</c> **一条直接判据都没有** ⇒ 过不了「直呼判据」闸；
/// <c>partial-json.ts</c>（666 行／64 条）是独立大格、留后。
/// 只有 <c>WeakMapWithValues</c> 有 3 条直呼判据、零外部依赖 ⇒ 落它。
/// </para>
/// <para>
/// <b>⚠️ 判重（关键）：</b> 本仓有 9 处 <c>ConditionalWeakTable</c> 用法，但**全是
/// 「弱键 → 值」的单向表**，**没有**本类那条语义：另外维护一个按插入序的强引用
/// 值集合、并能在键被回收后仍迭代到值。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉：</b> <c>WeakMap</c> → <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey,TValue}"/>；
/// 后者要求值是引用类型，而上游 <c>TValue</c> 无约束（判据里就有 <c>string</c>）⇒
/// 表里存 <c>object?</c>、取回时强转（值类型走一次装箱）。**不给本类加
/// <c>where TValue : class</c>**，否则「链式 set 一个 string」这条上游判据在类型上就写不出来。
/// </para>
/// </remarks>
public sealed class WeakMapWithValuesTests
{
    private sealed class Named(string name)
    {
        public string Name { get; } = name;
    }

    /// <summary>
    /// 一比一 <c>:5</c>：弱键查得、强保留值按插入序迭代。
    /// </summary>
    [Fact]
    public void LooksUpWeakKeysWhileIteratingStronglyRetainedValuesInInsertionOrder()
    {
        var firstKey = new object();
        var secondKey = new object();
        var firstValue = new Named("first");
        var secondValue = new Named("second");
        var values = new WeakMapWithValues<object, Named>();

        Assert.Null(values.Get(firstKey));
        Assert.False(values.Has(firstKey));

        // 链式 set 返回本容器（上游 `expect(values.set(...)).toBe(values)`）。
        Assert.Same(values, values.Set(firstKey, firstValue));
        values.Set(secondKey, secondValue);

        Assert.Same(firstValue, values.Get(firstKey));
        Assert.True(values.Has(secondKey));
        Assert.Equal([firstValue, secondValue], values.Values);

        // ⚠️ **必须钉活引用**：`Values` 是内部集合的视图，不是快照。
        // 先取一次引用、再 set，旧引用必须能看到新值——否则「迭代到**当前**值」
        // 这条语义会静默失效（与 §438 的 `SessionStore.MessageProjections` 同类）。
        var live = values.Values;
        var thirdKey = new object();
        var thirdValue = new Named("third");
        values.Set(thirdKey, thirdValue);
        Assert.Contains(thirdValue, live);
        Assert.Equal([firstValue, secondValue, thirdValue], live);
    }

    /// <summary>
    /// 一比一 <c>:24</c>：同一关联保持不动；换成不同值会替换掉旧值。
    /// </summary>
    /// <remarks>
    /// 这条钉<b>两个方向</b>：① 同一个值再 <c>set</c> 一次 ⇒ 集合里仍只有一条、
    /// 插入序不变；② 换一个**不同**的值 ⇒ 旧值必须从集合里消失（否则它被强引用
    /// 拽住、并在迭代里出现两次）。
    /// </remarks>
    [Fact]
    public void KeepsAnIdenticalAssociationAndReplacesItsPriorRetainedValue()
    {
        var key = new object();
        var firstValue = new Named("first");
        var replacement = new Named("replacement");
        var values = new WeakMapWithValues<object, Named>();

        values.Set(key, firstValue);
        values.Set(key, firstValue);
        Assert.Equal([firstValue], values.Values);

        values.Set(key, replacement);
        Assert.Same(replacement, values.Get(key));
        Assert.Equal([replacement], values.Values);
    }

    /// <summary>
    /// 一比一 <c>:37</c>：删一条关联会同时清掉查得与强保留的值；<c>Clear</c> 之后仍可用。
    /// </summary>
    [Fact]
    public void DeletesOneAssociationAndClearsEveryLookupAndRetainedValue()
    {
        var firstKey = new object();
        var secondKey = new object();
        var values = new WeakMapWithValues<object, string>();
        values.Set(firstKey, "first").Set(secondKey, "second");

        // 从未出现过的键 ⇒ false，且不动集合。
        Assert.False(values.Delete(new object()));

        Assert.True(values.Delete(firstKey));
        Assert.False(values.Has(firstKey));
        Assert.Equal(["second"], values.Values);

        values.Clear();
        Assert.Null(values.Get(secondKey));
        Assert.False(values.Has(secondKey));
        Assert.Empty(values.Values);

        // Clear 之后仍可用。
        values.Set(firstKey, "again");
        Assert.Equal("again", values.Get(firstKey));
        Assert.Equal(["again"], values.Values);
    }
}
