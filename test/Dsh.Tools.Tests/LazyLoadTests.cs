namespace Dsh.Tools.Tests;

/// <summary>
/// 惰性加载判据（上游 <c>util/lazy-require/tests</c> 的 2 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这里的核心不是"懒"，是"失败不缓存"。</b> 判据只有两条，但它们钉的正是
/// 与 .NET <see cref="Lazy{T}"/> 相反的那条语义：
/// </para>
/// <list type="number">
/// <item>成功之后**不再加载**，且返回**同一个实例**；</item>
/// <item>失败之后**还能重试**——修好依赖再调必须成功。</item>
/// </list>
/// <para>
/// 第二条是这条判据存在的全部理由：若改用 <see cref="Lazy{T}"/>，它会在第一次失败后
/// 永久抛同一个异常，用户装上依赖也必须重启进程。
/// </para>
/// </remarks>
public sealed class LazyLoadTests
{
    private sealed class Module(string value)
    {
        public string Value { get; } = value;
    }

    [Fact]
    public void CachesTheSuccessfulValueAndReturnsTheSameInstance()
    {
        var loads = 0;
        var lazy = new LazyLoad<Module>(() =>
        {
            loads += 1;
            return new Module("value");
        });

        // 构造之后、取值之前不该发生任何加载。
        Assert.False(lazy.IsLoaded);
        Assert.Equal(0, loads);

        var first = lazy.Value;
        Assert.Equal("value", first.Value);

        var second = lazy.Value;
        // 同一个实例，不是"等价的新对象"——缓存复用要能被观测出来。
        Assert.Same(first, second);
        Assert.Equal(1, loads);
        Assert.True(lazy.IsLoaded);
    }

    [Fact]
    public void DoesNotCacheAFailedLoad()
    {
        var attempts = 0;
        var lazy = new LazyLoad<Module>(() =>
        {
            attempts += 1;
            if (attempts == 1) throw new FileNotFoundException("missing.cjs");
            return new Module("recovered");
        });

        // 第一次失败：异常原样抛出（消息里带依赖名，便于排查）。
        var error = Assert.Throws<FileNotFoundException>(() => _ = lazy.Value);
        Assert.Contains("missing.cjs", error.Message, StringComparison.Ordinal);
        Assert.False(lazy.IsLoaded);

        // ⚠️ 第二次必须真的再试一次并且成功——这正是 `Lazy<T>` 做不到的事。
        Assert.Equal("recovered", lazy.Value.Value);
        Assert.Equal(2, attempts);
        Assert.True(lazy.IsLoaded);

        // 成功之后才固化：第三次不再加载。
        Assert.Equal("recovered", lazy.Value.Value);
        Assert.Equal(2, attempts);
    }
}
