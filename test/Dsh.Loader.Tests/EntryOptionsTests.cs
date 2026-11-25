namespace Dsh.Loader.Tests;

using Dsh.Cosmokit;

/// <summary>配置声明的写回形状与三态合并。</summary>
/// <remarks>
/// 写回顺序不是审美问题：上游每次写回都重排键，于是"重排成什么样"决定了配置文件在版本控制里
/// 是否稳定。这一组把顺序钉住，改动必须是有意的。
/// </remarks>
public sealed class EntryOptionsTests
{
    [Fact]
    public void ToOrderedPairs_ShouldPutIdAndNameFirstAndConfigLast()
    {
        var options = new EntryOptions
        {
            Id = "a",
            Name = "alpha",
            Config = 1,
            Group = false,
            Disabled = true,
        };

        var keys = options.ToOrderedPairs().Select(pair => pair.Key).ToArray();

        Assert.Equal(new[] { "id", "name", "disabled", "group", "config" }, keys);
    }

    [Fact]
    public void ToOrderedPairs_ShouldSortTheRemainingKeysInvariantly()
    {
        // 其余键按键名字母序，与上游 sortKeys 的 localeCompare 对应——
        // 但用固定文化（C046），否则同一份配置在不同机器上会排成不同顺序。
        var options = new EntryOptions
        {
            Id = "a",
            Name = "alpha",
            Isolate = new Dictionary<string, object?>(StringComparer.Ordinal),
            Intercept = new Dictionary<string, object?>(StringComparer.Ordinal),
            Inject = InjectDecl.OfMap(new Dictionary<string, object?>(StringComparer.Ordinal)),
            Group = true,
            Disabled = false,
        };

        var keys = options.ToOrderedPairs().Select(pair => pair.Key).ToArray();

        Assert.Equal(
            new[] { "id", "name", "disabled", "group", "inject", "intercept", "isolate" },
            keys);
    }

    [Fact]
    public void ToOrderedPairs_WhenDisabledIsAnExpression_ShouldStillUseTheDisabledKey()
    {
        // 上游把表达式塞在 `disabled` 这个键里（类型上写 boolean，运行时可以是对象）。
        // 写回时键名必须一致，否则配置文件里会多出一个上游不认识的 `disabledExpr`。
        var options = new EntryOptions
        {
            Id = "a",
            Name = "alpha",
            DisabledExpression = "process.env.CI",
        };

        var pairs = options.ToOrderedPairs();
        var disabled = pairs.Single(pair => pair.Key == "disabled");

        var expression = Assert.IsType<JsExpression>(disabled.Value);
        Assert.Equal("process.env.CI", expression.Source);
        Assert.DoesNotContain(pairs, pair => pair.Key == "disabledExpr");
    }

    [Fact]
    public void ToOrderedPairs_ShouldOmitAbsentFieldsEntirely()
    {
        var options = new EntryOptions { Id = "a", Name = "alpha" };

        var keys = options.ToOrderedPairs().Select(pair => pair.Key).ToArray();

        Assert.Equal(new[] { "id", "name" }, keys);
    }

    [Fact]
    public void ApplyTo_WhenAFieldIsUnset_ShouldKeepTheOldValue()
    {
        var current = new EntryOptions { Id = "a", Name = "alpha", Disabled = true };

        var merged = new EntryOptionsPatch { Name = Optional<string?>.Of("beta") }.ApplyTo(current);

        Assert.Equal("beta", merged.Name);
        Assert.True(merged.Disabled);
        Assert.Equal("a", merged.Id);
    }

    [Fact]
    public void ApplyTo_WhenAFieldIsExplicitlyNull_ShouldClearIt()
    {
        var current = new EntryOptions { Id = "a", Name = "alpha", Disabled = true };

        var merged = new EntryOptionsPatch { Disabled = Optional<bool?>.Of(null) }.ApplyTo(current);

        Assert.Null(merged.Disabled);
        Assert.Equal("alpha", merged.Name);
    }

    [Fact]
    public void ApplyTo_ShouldNotMutateTheInput()
    {
        var current = new EntryOptions { Id = "a", Name = "alpha" };

        _ = new EntryOptionsPatch { Name = Optional<string?>.Of("beta") }.ApplyTo(current);

        Assert.Equal("alpha", current.Name);
    }

    [Fact]
    public void From_ShouldMentionEveryFieldSoThatCreateReplacesInsteadOfMerging()
    {
        // 上游 `create: true` 是整体替换。补丁若漏掉某个字段，旧值就会从上一个身份留到新身份上——
        // 表现是"删了又加回来的节点还带着以前的 disabled"。所以 From 必须把每个字段都说一遍。
        var options = new EntryOptions { Id = "a", Name = "alpha", Disabled = true };

        var replaced = EntryOptionsPatch.From(options).ApplyTo(
            new EntryOptions { Id = "a", Name = "zzz", Disabled = false, Config = 7 });

        Assert.Equal("alpha", replaced.Name);
        Assert.True(replaced.Disabled);
        Assert.Null(replaced.Config);
    }
}
