namespace Dsh.Cosmokit.Tests;

/// <summary>值语义工具：深比较、深拷贝、字典映射、空值判定。</summary>
/// <remarks>
/// 这几件看起来是"随便写写都对"的工具函数，实际是<b>契约的落点</b>：
/// schemastery 的 <c>const</c> 靠 <see cref="CosmoValues.DeepEqual"/> 判等、
/// loader 靠它判"配置有没有变"、默认值靠 <see cref="CosmoValues.Clone"/> 隔离。
/// 任何一处错都会表现为"配置看起来没变却被重载"或"两个插件共享同一个默认对象"。
/// </remarks>
public sealed class CosmoValuesTests
{
    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    [Fact]
    public void IsNullable_WhenValueIsNull_ShouldBeTrue()
    {
        Assert.True(CosmoValues.IsNullable(null));
        Assert.False(CosmoValues.IsNullable(0));
        Assert.False(CosmoValues.IsNullable(string.Empty));
        Assert.False(CosmoValues.IsNullable(false));
        Assert.True(CosmoValues.IsNonNullable(1));
    }

    [Fact]
    public void IsPlainObject_WhenValueIsList_ShouldBeFalse()
    {
        Assert.True(CosmoValues.IsPlainObject(Map(("a", 1))));
        Assert.False(CosmoValues.IsPlainObject(new List<object?> { 1 }));
        Assert.False(CosmoValues.IsPlainObject(null));
        Assert.False(CosmoValues.IsPlainObject("text"));
    }

    [Fact]
    public void DeepEqual_WhenNumbersDifferInClrType_ShouldStillBeEqual()
    {
        // JS 只有一种 number。`1` 与 `1.0` 在配置里是同一个值，
        // 若在这里因为 Int32 与 Double 不等而判不同，热重载会永远认为"配置变了"。
        Assert.True(CosmoValues.DeepEqual(1, 1.0));
        Assert.True(CosmoValues.DeepEqual(1L, (byte)1));
        Assert.False(CosmoValues.DeepEqual(1, 2));
    }

    [Fact]
    public void DeepEqual_WhenTypesDiffer_ShouldBeFalse()
    {
        // JS 里 `typeof a !== typeof b` 直接返回 false，所以 1 与 "1" 不等。
        Assert.False(CosmoValues.DeepEqual(1, "1"));
        Assert.False(CosmoValues.DeepEqual(true, "true"));
        Assert.False(CosmoValues.DeepEqual(null, 0));
    }

    [Fact]
    public void DeepEqual_WhenObjectsHaveSamePairsInDifferentOrder_ShouldBeEqual()
    {
        // 上游比的是键并集，不看键序。配置里字段顺序变一下不该触发重载。
        Assert.True(CosmoValues.DeepEqual(Map(("a", 1), ("b", 2)), Map(("b", 2), ("a", 1))));
    }

    [Fact]
    public void DeepEqual_WhenNestedListsDifferInLength_ShouldBeFalse()
    {
        Assert.False(CosmoValues.DeepEqual(
            new List<object?> { 1, 2 },
            new List<object?> { 1, 2, 3 }));
    }

    [Fact]
    public void DeepEqual_WhenObjectHasFewerKeys_ShouldBeFalse()
    {
        Assert.False(CosmoValues.DeepEqual(Map(("a", 1)), Map(("a", 1), ("b", 2))));
    }

    [Fact]
    public void DeepEqual_WhenOneSideHasAnExtraNullKey_ShouldBeEqualWithoutStrict()
    {
        // 上游比的是键并集：多出来那个键在另一侧取出是 undefined，与 null 等价。
        Assert.True(CosmoValues.DeepEqual(Map(("a", null)), Map(("a", null), ("b", null))));
        Assert.True(CosmoValues.DeepEqual(Map(), Map(("a", null))));

        // 但多出来那个键有真值时就不等了。
        Assert.False(CosmoValues.DeepEqual(Map(("a", null)), Map(("a", null), ("b", 2))));
    }

    [Fact]
    public void DeepEqual_WhenKeySetsDifferUnderStrict_ShouldBeFalse()
    {
        // loader 判"配置有没有变"用的正是 strict。少了这一条，
        // "删掉一个值为 null 的字段"会被当成没变，重载就不会发生。
        Assert.False(CosmoValues.DeepEqual(Map(("a", null)), Map(("a", null), ("b", null)), strict: true));
        Assert.True(CosmoValues.DeepEqual(Map(("a", null)), Map(("a", null)), strict: true));
    }

    [Fact]
    public void DeepEqual_WhenOneSideIsAStableReference_ShouldNeverLookInside()
    {
        // **两个引用恒等，不看内容。** 这条是 loader 判"配置有没有变"的前提：
        // volatile 字段走自己的换值通道，若让它参与内容比较，重载时新造的引用
        // 必然与旧引用"不等" → 判定配置变了 → 再重载 → 再造一个，循环停不下来。
        var older = VolatileRef.Create("a");
        var newer = VolatileRef.Create("b");

        Assert.True(CosmoValues.DeepEqual(older, newer));
        Assert.True(CosmoValues.DeepEqual(older, older));
        Assert.True(CosmoValues.DeepEqual(older, newer, strict: true));

        // 一边是引用、一边是普通值就是不等——引用不是"能被看穿的值"。
        Assert.False(CosmoValues.DeepEqual(older, "a"));
        Assert.False(CosmoValues.DeepEqual("a", older));
        Assert.False(CosmoValues.DeepEqual(older, Map(("x", 1))));
    }

    [Fact]
    public void DeepEqual_WhenOneSideIsAMapAndTheOtherAList_ShouldBeFalse()
    {
        // 字典也实现了 IEnumerable。少了显式的形状判定，{a: 1} 会掉进序列分支，
        // 于是结果取决于 Dictionary<,> 的枚举器吐出什么——那是巧合，不是语义。
        Assert.False(CosmoValues.DeepEqual(Map(("a", 1)), new List<object?> { 1 }));
        Assert.False(CosmoValues.DeepEqual(new List<object?> { 1 }, Map(("a", 1))));
    }

    [Fact]
    public void DeepEqual_WhenBothSidesAreCyclic_ShouldBeFalseInsteadOfOverflowing()
    {
        // 上游明确"distinct cyclic structures unequal"。本仓照做，
        // 且必须是返回 false 而不是把栈打穿——栈溢出是不可捕获的进程终止。
        var left = Map(("a", 1));
        left["self"] = left;

        var right = Map(("a", 1));
        right["self"] = right;

        Assert.False(CosmoValues.DeepEqual(left, right));
    }

    [Fact]
    public void Clone_WhenValueIsNested_ShouldNotShareStorage()
    {        var source = Map(("list", new List<object?> { 1 }), ("inner", Map(("a", 1))));

        var copy = Assert.IsAssignableFrom<IDictionary<string, object?>>(CosmoValues.Clone(source));
        ((IList<object?>)copy["list"]!).Add(2);
        ((IDictionary<string, object?>)copy["inner"]!)["a"] = 9;

        Assert.Single((IList<object?>)source["list"]!);
        Assert.Equal(1, ((IDictionary<string, object?>)source["inner"]!)["a"]);
    }

    [Fact]
    public void Clone_WhenValueIsScalar_ShouldReturnItUnchanged()
    {
        Assert.Equal(5, CosmoValues.Clone(5));
        Assert.Equal("x", CosmoValues.Clone("x"));
        Assert.Null(CosmoValues.Clone(null));
    }

    [Fact]
    public void ValueMap_WhenTransformingValues_ShouldPreserveKeysAndPassTheKey()
    {
        var source = Map(("a", 1), ("b", 2));

        var mapped = CosmoValues.ValueMap(source, (value, key) => $"{key}={value}");

        Assert.Equal(new[] { "a", "b" }, mapped.Keys);
        Assert.Equal("a=1", mapped["a"]);
        Assert.Equal("b=2", mapped["b"]);
    }
}
