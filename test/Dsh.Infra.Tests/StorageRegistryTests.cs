namespace Dsh.Infra.Tests;

/// <summary>
/// 存储后端注册表（上游 <c>packages/storage/storage/src/registry.ts</c> 的
/// <c>BackendRegistry</c>、<c>error.ts</c> 的 <c>StorageError</c>、
/// <c>index.ts</c> 的 <c>storageBackendServiceKey</c>、<c>backend.ts</c> 的 <c>UNIT_NAME_RE</c>；
/// 判据 <c>tests/registry.spec.ts</c> 的 3 条纯类档）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落 3 条判据。</b> 同文件另 2 条（<c>mounts on the context and exposes
/// registry plus form mounting</c>、<c>ignores a stale disposer after dispose and
/// re-mount / re-register</c>）依赖 <c>Context</c> ＋ <c>Storage</c> 服务本体
/// ⇒ **随服务本体留后，本片不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 形状差（§198）：</b> 上游 <c>toThrowMatchingObject({ code: 'duplicate-backend' })</c>
/// → 本仓断言 <see cref="StorageError.Code"/> 等于 <see cref="StorageErrorCode.DuplicateBackend"/>；
/// <c>fakeBackend()</c> → 最小派生 <c>FakeBackend</c>。
/// </para>
/// </remarks>
public sealed class StorageRegistryTests
{
    /// <summary>一个只实现 close 的最小后端（等价于上游 <c>fakeBackend()</c>）。</summary>
    private sealed class FakeBackend : StorageBackend
    {
        /// <summary>被关闭的次数。</summary>
        public int CloseCount { get; private set; }

        /// <inheritdoc/>
        public override Task CloseAsync()
        {
            CloseCount += 1;
            return Task.CompletedTask;
        }
    }

    /// <summary>一比一 <c>:9</c>：注册、解析、摘名；找不到时是 <c>backend-not-found</c>。</summary>
    [Fact]
    public void RegistersResolvesAndDisposesNames()
    {
        var registry = new BackendRegistry();
        var backend = new FakeBackend();

        var dispose = registry.Register("json", backend);

        Assert.Same(backend, registry.Get("json"));
        Assert.Equal(["json"], registry.Names());

        dispose();

        Assert.Empty(registry.Names());
        var error = Assert.Throws<StorageError>(() => registry.Get("json"));
        Assert.Equal(StorageErrorCode.BackendNotFound, error.Code);
    }

    /// <summary>一比一 <c>:20</c>：拒绝重复的名字。</summary>
    [Fact]
    public void RejectsDuplicateNames()
    {
        var registry = new BackendRegistry();
        registry.Register("json", new FakeBackend());

        var error = Assert.Throws<StorageError>(() => registry.Register("json", new FakeBackend()));
        Assert.Equal(StorageErrorCode.DuplicateBackend, error.Code);
    }

    /// <summary>一比一 <c>:28</c>：为具名后端派生稳定的生命周期服务键。</summary>
    [Fact]
    public void DerivesStableLifecycleServiceKeysForNamedBackends()
    {
        Assert.Equal("storage.backend.json", StorageContract.StorageBackendServiceKey("json"));
        Assert.Equal("storage.backend.tenant-a", StorageContract.StorageBackendServiceKey("tenant-a"));
    }

    /// <summary>
    /// 甲：dispose 只摘自己那一份——陈旧的 disposer 再触发一次不得删掉继任者。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条钉的是实现里的守卫，但上游那条判据**不在 3 条纯类档里**</b>
    /// （它是依赖 Context 的第 5 条）。这里落地它是因为：注册表的 disposer 语义
    /// 是 <see cref="BackendRegistry.Register"/> 自己的契约，**不需要 <c>Context</c> 就能观察**
    /// ——上游把它写在 Context 判据里只是因为顺手用了真实服务，不是因为它必须有 Context。
    /// </remarks>
    [Fact]
    public void StaleDisposerDoesNotRemoveItsSuccessor()
    {
        var registry = new BackendRegistry();
        var first = new FakeBackend();
        var second = new FakeBackend();

        var stale = registry.Register("json", first);
        stale();
        registry.Register("json", second);

        // 陈旧的 disposer 再触发一次。
        stale();

        Assert.Same(second, registry.Get("json"));
    }

    /// <summary>
    /// 乙：注册表的 dispose **不关闭**后端——拥有它的插件在摘名之后自己关。
    /// </summary>
    /// <remarks>
    /// <b>这条是上游注释里的契约，上游没有判据钉它。</b> 本片落地它是因为
    /// 「注册／关闭分离」正是这个类最容易写错的地方：一旦在 disposer 里顺手
    /// <c>CloseAsync()</c>，重新注册会拿到一个已关闭的后端。
    /// </remarks>
    [Fact]
    public void UnregisteringDoesNotCloseTheBackend()
    {
        var registry = new BackendRegistry();
        var backend = new FakeBackend();

        var dispose = registry.Register("json", backend);
        dispose();

        Assert.Equal(0, backend.CloseCount);
    }

    /// <summary>
    /// 丙：<c>UNIT_NAME_RE</c> 只接受「小写字母开头、其后小写字母／数字／下划线」，
    /// <b>且末尾的换行不算通过</b>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 后半句是本仓必须显式钉的跨语言差异。</b> 上游 <c>/^[a-z][a-z0-9_]*$/</c>
    /// 在 JS（无 <c>m</c> 标志）里 <c>$</c> 只匹配真正的末尾；而在 .NET 里
    /// <c>$</c> 还会匹配「末尾换行之前」⇒ <c>"abc\n"</c> 会被静默放过。
    /// 所以本仓的常量必须用 <c>\A…\z</c>。
    /// </remarks>
    [Fact]
    public void UnitNamePatternRejectsTrailingNewlineAndNonLowerCaseStarts()
    {
        foreach (var accepted in new[] { "a", "abc", "a1", "a_b", "tenant_a1" })
        {
            Assert.Matches(StorageContract.UnitNamePattern, accepted);
        }

        foreach (var rejected in new[]
        {
            string.Empty, "A", "1a", "_a", "a-b", "a b", "a\n", "a\r\n", "abc\n", "a\t",
        })
        {
            Assert.DoesNotMatch(StorageContract.UnitNamePattern, rejected);
        }
    }
}
