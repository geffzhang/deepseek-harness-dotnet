namespace Dsh.Cosmokit.Tests;

using System.Collections.ObjectModel;

/// <summary>稳定引用（`C021` 的后半）。</summary>
/// <remarks>
/// <para>
/// 这一组要证明的不是"有个 <c>Get()</c>"，而是三件容易做丢的事：
/// </para>
/// <list type="number">
/// <item><description><b>快照是冻结的</b>：拿到引用的人改不动它。改得动就等于配置可以在运行时被就地篡改，
/// 而"重载后的配置与磁盘一致"这个前提就没了；</description></item>
/// <item><description><b>换快照不换引用</b>：插件早就把引用存进字段了，重载必须让它看见新值。
/// 新建一个引用传下去，老引用会永远停在旧配置上；</description></item>
/// <item><description><b>装不进来的东西要在创建时就拒绝</b>：函数、环、非普通对象。
/// 这三条各自有原文消息，晚一步发现都是运行期的怪事。</description></item>
/// </list>
/// </remarks>
public sealed class VolatileRefTests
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
    public void Create_WhenValueIsScalar_ShouldExposeItThroughGet()
    {
        var reference = VolatileRef.Create(5);

        Assert.Equal(5, reference.Get());
    }

    [Fact]
    public void Create_WhenValueIsNull_ShouldStillBeAReference()
    {
        // 上游明确允许值缺失（`get()` 返回 undefined）。**"引用存在但值为空"与"没有引用"是两件事**：
        // 前者可以让插件在配置补齐后看到值，后者只能等重启。
        var reference = VolatileRef.Create(null);

        Assert.True(VolatileRef.Is(reference));
        Assert.Null(reference.Get());
    }

    [Fact]
    public void Create_WhenValueIsNested_ShouldFreezeEveryLevel()
    {
        var reference = VolatileRef.Create(Map(("server", Map(("ports", new List<object?> { 80, 443 })))));

        var root = Assert.IsAssignableFrom<IDictionary<string, object?>>(reference.Get());
        var server = Assert.IsAssignableFrom<IDictionary<string, object?>>(root["server"]);
        var ports = Assert.IsAssignableFrom<IList<object?>>(server["ports"]);

        Assert.Throws<NotSupportedException>(() => root["extra"] = 1);
        Assert.Throws<NotSupportedException>(() => server["host"] = "x");
        Assert.Throws<NotSupportedException>(() => ports.Add(8080));
        Assert.Throws<NotSupportedException>(() => ports[0] = 1);
    }

    [Fact]
    public void Create_WhenSourceIsMutatedAfterwards_ShouldNotSeeTheChange()
    {
        // 冻结的另一半是"拷进来"：快照与来源不共享存储，源对象之后怎么改都无关。
        var source = Map(("threshold", 5));
        var reference = VolatileRef.Create(source);

        source["threshold"] = 99;

        Assert.Equal(5, Assert.IsAssignableFrom<IDictionary<string, object?>>(reference.Get())["threshold"]);
    }

    [Fact]
    public void Get_WhenCalledTwice_ShouldReturnTheSameInstance()
    {
        // JS 里 get() 返回的是同一个被冻结对象，所以 `a.get() === a.get()`。
        // 若每次返回新拷贝，调用方就不能靠引用相等做"配置没变"的快速判断了。
        var reference = VolatileRef.Create(Map(("a", 1)));

        Assert.Same(reference.Get(), reference.Get());
    }

    [Fact]
    public void Update_WhenGivenANewerReference_ShouldReplaceTheSnapshotInPlace()
    {
        // 这条是整件事的重点：update 换的是**快照**，不是引用。
        var target = VolatileRef.Create(Map(("threshold", 5)));
        var holder = target;

        VolatileRef.Update(target, VolatileRef.Create(Map(("threshold", 9))));

        Assert.Same(holder, target);
        Assert.Equal(9, Assert.IsAssignableFrom<IDictionary<string, object?>>(holder.Get())["threshold"]);
    }

    [Fact]
    public void Create_WhenValueContainsADelegate_ShouldRefuse()
    {
        var error = Assert.Throws<VolatileException>(() => VolatileRef.Create(Map(("onChange", new Action(() => { })))));

        Assert.Equal("volatile config cannot contain functions", error.Message);
    }

    [Fact]
    public void Create_WhenValueContainsACycle_ShouldRefuse()
    {
        var loop = Map();
        loop["self"] = loop;

        var error = Assert.Throws<VolatileException>(() => VolatileRef.Create(loop));

        Assert.Equal("volatile config cannot contain cycles", error.Message);
    }

    [Fact]
    public void Create_WhenValueIsNotAPlainObject_ShouldRefuse()
    {
        var error = Assert.Throws<VolatileException>(() => VolatileRef.Create(Map(("when", DateTime.UnixEpoch))));

        Assert.Equal("volatile config objects must be plain objects or arrays", error.Message);
    }

    [Fact]
    public void Create_WhenBothADelegateAndACycleArePresent_ShouldReportTheDelegateFirst()
    {
        // 判定顺序是契约：上游先查函数再查环。顺序反过来，同一个坏值会给出不同的消息。
        var loop = Map(("handler", new Action(() => { })));
        loop["self"] = loop;

        Assert.Equal(
            "volatile config cannot contain functions",
            Assert.Throws<VolatileException>(() => VolatileRef.Create(loop)).Message);
    }

    [Fact]
    public void Is_WhenValueIsAPlainDictionary_ShouldBeFalse()
    {
        Assert.False(VolatileRef.Is(Map(("a", 1))));
        Assert.False(VolatileRef.Is(null));
        Assert.True(VolatileRef.Is(VolatileRef.Create(1)));
    }

    [Fact]
    public void Entries_WhenReferencesAreNested_ShouldReportTheirPaths()
    {
        var config = Map(
            ("fixed", 1),
            ("live", VolatileRef.Create("a")),
            ("nested", Map(("deep", VolatileRef.Create("b")))));

        var entries = VolatileRef.Entries(config);

        Assert.Equal(2, entries.Count);
        Assert.Equal(new[] { "live" }, entries[0].Path);
        Assert.Equal(new[] { "nested", "deep" }, entries[1].Path);
    }

    [Fact]
    public void Entries_WhenReferenceIsInsideAnArray_ShouldUseStringIndexes()
    {
        // 路径段是字符串 "0"，因为上游走的是 Object.entries——键永远是字符串。
        var config = Map(("rows", new List<object?> { VolatileRef.Create(1), VolatileRef.Create(2) }));

        var entries = VolatileRef.Entries(config);

        Assert.Equal(new[] { "rows", "0" }, entries[0].Path);
        Assert.Equal(new[] { "rows", "1" }, entries[1].Path);
    }

    [Fact]
    public void Entries_WhenReferenceHoldsNestedReferences_ShouldNotDescendIntoItsSnapshot()
    {
        // 引用自己是终点：它的快照里就算有引用形状的东西也只是普通数据。
        // 路径是引用在**配置里**的位置，所以是 ["live"]；空路径只在根本身就是引用时出现
        // （见下一条）。这两件事容易混，混了会让 loader 把快照当成配置再收集一遍。
        var config = Map(("live", VolatileRef.Create(Map(("inner", Map(("x", 1)))))));

        var entries = VolatileRef.Entries(config);

        Assert.Single(entries);
        Assert.Equal(new[] { "live" }, entries[0].Path);
        Assert.Same(config["live"], entries[0].Reference);
    }

    [Fact]
    public void Entries_WhenRootIsAReference_ShouldReportAnEmptyPath()
    {
        // 根就是引用：没有任何路径段可写，重载时对应的是"整个配置"这一个位置。
        // 空路径是一个合法结果，不是"没找到"——两者的区别在 Path 上有/无，
        // 而不在记录条数上，所以这里必须正面锁住。
        var reference = VolatileRef.Create("a");

        var entries = VolatileRef.Entries(reference);

        Assert.Single(entries);
        Assert.Empty(entries[0].Path);
        Assert.Same(reference, entries[0].Reference);
    }

    [Fact]
    public void Entries_WhenConfigHasNoReferences_ShouldReturnEmpty()
    {
        Assert.Empty(VolatileRef.Entries(Map(("a", Map(("b", new List<object?> { 1 }))))));
        Assert.Empty(VolatileRef.Entries(null));
        Assert.Empty(VolatileRef.Entries("scalar"));
    }

    [Fact]
    public void Entries_WhenTheSameReferenceAppearsTwice_ShouldBeReportedTwice()
    {
        // 同一个引用出现在两个配置位置时是两条记录：那确实是两个位置，
        // 重载时要各写一次，而不是"已经处理过就跳过"。
        var shared = VolatileRef.Create("x");
        var config = Map(("a", shared), ("b", shared));

        var entries = VolatileRef.Entries(config);

        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Same(shared, entry.Reference));
    }

    [Fact]
    public void Create_WhenValueIsAlreadyReadOnly_ShouldStillCopy()
    {
        // 传入一个只读包装不应被当成"已经冻结好了"：来源仍是可变对象时，
        // 复用它的存储就等于把冻结建立在别人的自觉上。
        var source = new ReadOnlyDictionary<string, object?>(Map(("a", 1)));

        var reference = VolatileRef.Create(source);

        Assert.NotSame(source, reference.Get());
        Assert.Equal(1, Assert.IsAssignableFrom<IDictionary<string, object?>>(reference.Get())["a"]);
    }
}
