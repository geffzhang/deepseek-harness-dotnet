namespace Dsh.Tools.Tests;

/// <summary>
/// owned-value 判据（上游 <c>typert/protocol/tests/owned-value.spec.ts</c>，27 行全落 ＋ 自建边界）。
/// </summary>
/// <remarks>
/// <b>⚠️ 「跨 bundle 共享」在 C# 里的等价物是接口，不是具体类型。</b> 上游
/// <c>Symbol.for('dsh.typert.owned-value')</c> 让独立打包的 provider 与 gateway 拿到同一个符号；
/// 判据专门验「另一个 bundle 造的对象也认」。本仓用一个<bold>不同类</bold>实现同一接口来验证
/// 判别走的是接口，不是 <see cref="OwnedValue{T}"/> 这个具体类。
/// </remarks>
public sealed class TypertOwnedValueTests
{
    /// <summary>模拟「另一个 bundle」的等价实现：不同类、同一接口、标记 true。</summary>
    private sealed class SiblingBundleOwned : ITypertOwnedValue
    {
        public bool OwnedValueMarker => true;
        public object Value => new object();
        public void Dispose() { }
    }

    /// <summary>只实现接口但标记 false —— 上游 `{ [MARKER]: false }` 的等价。</summary>
    private sealed class FalseMarker : ITypertOwnedValue
    {
        public bool OwnedValueMarker => false;
        public object Value => new object();
        public void Dispose() { }
    }

    [Fact]
    public void PreservesItsValueAndReleasesOnceAcrossExplicitAndScopedDisposal()
    {
        var value = new object();
        var releases = 0;
        var owned = new OwnedValue<object>(value, () => releases += 1);

        Assert.Same(value, owned.Value);
        Assert.True(TypertOwnedValues.IsOwned(owned));

        owned.Dispose();
        owned.Dispose(); // 显式第二次
        Assert.Equal(1, releases);

        using (owned) { } // using 作用域再 dispose 一次
        Assert.Equal(1, releases);
    }

    [Fact]
    public void RecognizesASeparatelyProducedOwnedValueAcrossBundles()
    {
        Assert.True(TypertOwnedValues.IsOwned(new SiblingBundleOwned()));
        Assert.Equal("dsh.typert.owned-value", TypertOwnedValues.MarkerName);
    }

    [Fact]
    public void RejectsFalseMarkersAndBorrowedValues()
    {
        foreach (var value in new object?[]
        {
            null,
            1,
            new object(),
            new FalseMarker(),
            "owned",
        })
        {
            Assert.False(TypertOwnedValues.IsOwned(value));
        }
    }

    [Fact]
    public void ADisposedValueStillIdentifiesAsOwned()
    {
        // 释放后身份不变（下游仍可按 owned 判别做病理诊断），只是不再触发 release。
        var owned = new OwnedValue<string>("x", () => { });
        owned.Dispose();
        Assert.True(TypertOwnedValues.IsOwned(owned));
    }

    [Fact]
    public void TheReleaseIsCalledEvenWhenThePayloadIsNull()
    {
        var releases = 0;
        var owned = new OwnedValue<object?>(null, () => releases += 1);
        Assert.Null(owned.Value);
        owned.Dispose();
        Assert.Equal(1, releases);
    }
}
