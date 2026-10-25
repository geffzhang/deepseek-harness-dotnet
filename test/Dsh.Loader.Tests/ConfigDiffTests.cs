namespace Dsh.Loader.Tests;

using Dsh.Cosmokit;
using Dsh.Schema;

/// <summary>原始配置层的差异判定：`diff.ts` 的 <c>equalExceptVolatile</c>。</summary>
/// <remarks>
/// <para>
/// <b>这一层与 <see cref="CosmoValues.DeepEqual"/> 是两个层次，不能互相代替。</b>
/// 这里比的是"磁盘上写的那份"，volatile 字段此刻还是普通对象（还没被校验成稳定引用），
/// 所以只能靠 <b>schema 上的标记</b>认出它；而 <c>DeepEqual</c> 比的是运行值，靠引用短路。
/// 两层各管一段，缺一段就有一半的配置变更走错路径。
/// </para>
/// </remarks>
public sealed class ConfigDiffTests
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

    private static SchemaNode FlatSchema() =>
        SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["live"] = SchemaNode.Number().Volatile(),
            ["fixed"] = SchemaNode.Number(),
        });

    [Fact]
    public void EqualExceptVolatile_WhenOnlyTheVolatileFieldDiffers_ShouldBeEqual()
    {
        Assert.True(ConfigDiff.EqualExceptVolatile(
            Map(("live", 1), ("fixed", 1)),
            Map(("live", 2), ("fixed", 1)),
            FlatSchema()));
    }

    [Fact]
    public void EqualExceptVolatile_WhenAnOrdinaryFieldDiffers_ShouldNotBeEqual()
    {
        Assert.False(ConfigDiff.EqualExceptVolatile(
            Map(("live", 1), ("fixed", 1)),
            Map(("live", 1), ("fixed", 2)),
            FlatSchema()));
    }

    [Fact]
    public void EqualExceptVolatile_WhenNothingDiffers_ShouldBeEqual()
    {
        Assert.True(ConfigDiff.EqualExceptVolatile(
            Map(("live", 1), ("fixed", 1)),
            Map(("live", 1), ("fixed", 1)),
            FlatSchema()));
    }

    [Fact]
    public void EqualExceptVolatile_WhenTheConfigIsAbsent_ShouldTakeTheSchemaDefault()
    {
        // **少了这一条，"删掉一个等于默认值的字段"会被当成变更。**
        // 于是用户删一行、加回来，就要重载两次——而配置里什么都没变。
        var schema = FlatSchema().Default(Map(("live", 1), ("fixed", 1)));

        Assert.True(ConfigDiff.EqualExceptVolatile(null, Map(("fixed", 1)), schema));
    }

    [Fact]
    public void EqualExceptVolatile_WhenTheSchemaHasNoDefault_ShouldCompareAgainstAnEmptyObject()
    {
        // `Schema.object()` 天生带 `{}` 作默认（C038 那一批的六条语义之一）。
        // 所以"没配置"等价于"配了空对象"，而不是"配了 null"。
        Assert.False(ConfigDiff.EqualExceptVolatile(null, Map(("fixed", 1)), FlatSchema()));

        Assert.True(ConfigDiff.EqualExceptVolatile(null, Map(), FlatSchema()));
    }

    [Fact]
    public void EqualExceptVolatile_WhenThereIsNoSchema_ShouldCompareStrictly()
    {
        // 没有 schema 就无从知道哪个字段是 volatile，此时只能整份严格比较。
        Assert.False(ConfigDiff.EqualExceptVolatile(Map(("live", 1)), Map(("live", 2)), schema: null));

        // 严格口径下"多一个值为 null 的键"也算变了——这正是 loader 判"配置有没有变"要的。
        Assert.False(ConfigDiff.EqualExceptVolatile(
            Map(("a", null)),
            Map(("a", null), ("b", null)),
            schema: null));
    }

    [Fact]
    public void EqualExceptVolatile_WhenAnUnknownFieldDiffers_ShouldNotBeEqual()
    {
        // 不认识它就不要假设它可以忽略：未知字段可能是拼错的已知字段，
        // 而那恰恰是用户最需要看到"确实变了"的时候。
        Assert.False(ConfigDiff.EqualExceptVolatile(
            Map(("extra", 1)),
            Map(("extra", 2)),
            FlatSchema()));
    }

    [Fact]
    public void EqualExceptVolatile_WhenNestedObjectsDifferOnlyInVolatile_ShouldBeEqual()
    {
        var schema = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["outer"] = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
            {
                ["live"] = SchemaNode.Number().Volatile(),
            }),
        });

        Assert.True(ConfigDiff.EqualExceptVolatile(
            Map(("outer", Map(("live", 1)))),
            Map(("outer", Map(("live", 2)))),
            schema));
    }

    [Fact]
    public void EqualExceptVolatile_WhenTheValueIsNotAPlainObject_ShouldFallBackToStrictComparison()
    {
        // 形状对不上（这里给了两个数字）就走严格比较，不去猜 schema 的字段表。
        Assert.True(ConfigDiff.EqualExceptVolatile(3, 3, FlatSchema()));
        Assert.False(ConfigDiff.EqualExceptVolatile(3, 4, FlatSchema()));
    }
}
