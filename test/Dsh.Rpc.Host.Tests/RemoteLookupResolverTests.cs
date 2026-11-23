namespace Dsh.Rpc.Host.Tests;

using Dsh.Rpc;

/// <summary>
/// lookup 参数解析的判据（上游准入流水第 9 步：<c>resolveParameter</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据是这段代码存在的理由。</b> 本仓三个真实 descriptor 都没有 lookup 参数，
/// 也没有任何 provider 注册者——所以这里判的不是"某个真实方法能跑"，
/// 而是"<b>解析规则有确定的语义</b>"：五种失败可分辨、顺序按 descriptor、JSON 参数原样透传。
/// </para>
/// <para>
/// <b>⚠️ 五种失败必须分别报，不能合并成"解析失败"。</b> 它们的修法完全不同：
/// 改 descriptor／补注册／改 wire 名／查 provider 自己的逻辑／查数据本身。
/// </para>
/// </remarks>
public sealed class RemoteLookupResolverTests
{
    private const string Endpoint = "session/getMessages";

    /// <summary>一个可编程的 provider。</summary>
    private sealed class ProbeProvider(string wire, Func<object?, object?> resolve) : ILookupProvider
    {
        public string Wire { get; } = wire;

        public Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default) =>
            Task.FromResult(resolve(wireIdentity));
    }

    /// <summary>一个可编程的注册表。</summary>
    private sealed class ProbeRegistry(params (string Key, ILookupProvider Provider)[] entries) : ILookupRegistry
    {
        public ILookupProvider? Get(string key) =>
            entries.FirstOrDefault(entry => entry.Key == key).Provider;
    }

    private static RemoteParameterDescriptor Lookup(string wire, string? key) => new()
    {
        Name = wire,
        Source = RemoteParameterSource.Lookup,
        LookupKey = key,
    };

    private static RemoteParameterDescriptor Json(string wire) => new() { Name = wire };

    private static RemoteMethodDescriptor Descriptor(params RemoteParameterDescriptor[] parameters) => new()
    {
        Service = "session",
        Method = "GetMessages",
        Parameters = parameters,
    };

    private static Dictionary<string, object?> Validated(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return map;
    }

    [Fact]
    public async Task ResolvesALookupParameterThroughItsProvider()
    {
        var registry = new ProbeRegistry(("session", new ProbeProvider("session", id => $"host:{id}")));

        var resolved = await RemoteLookupResolver.ResolveAsync(
            Descriptor(Lookup("session", "session")),
            Validated(("session", "s1")),
            registry,
            Endpoint);

        Assert.Equal(["host:s1"], resolved);
    }

    [Fact]
    public async Task PassesJsonParametersThroughUntouched()
    {
        // JSON 参数已过参数准入，这里不重复校验——再查一遍会让"校验失败"有两个出处。
        var registry = new ProbeRegistry();
        var payload = new object();

        var resolved = await RemoteLookupResolver.ResolveAsync(
            Descriptor(Json("request")),
            Validated(("request", payload)),
            registry,
            Endpoint);

        Assert.Same(payload, Assert.Single(resolved));
    }

    [Fact]
    public async Task ReportsMissingKey()
    {
        var error = await Assert.ThrowsAsync<RemoteLookupException>(() =>
            RemoteLookupResolver.ResolveAsync(
                Descriptor(Lookup("session", key: null)),
                Validated(("session", "s1")),
                new ProbeRegistry(),
                Endpoint));

        Assert.Equal(RemoteLookupFailure.MissingKey, error.Failure);
        Assert.Equal("session", error.Field);
    }

    [Fact]
    public async Task ReportsMissingProvider()
    {
        var error = await Assert.ThrowsAsync<RemoteLookupException>(() =>
            RemoteLookupResolver.ResolveAsync(
                Descriptor(Lookup("session", "absent")),
                Validated(("session", "s1")),
                new ProbeRegistry(),
                Endpoint));

        Assert.Equal(RemoteLookupFailure.MissingProvider, error.Failure);
    }

    [Fact]
    public async Task ReportsWireMismatch()
    {
        // provider 说它管 "other"，而参数叫 "session"——注册挂错了。
        var registry = new ProbeRegistry(("session", new ProbeProvider("other", id => id)));

        var error = await Assert.ThrowsAsync<RemoteLookupException>(() =>
            RemoteLookupResolver.ResolveAsync(
                Descriptor(Lookup("session", "session")),
                Validated(("session", "s1")),
                registry,
                Endpoint));

        Assert.Equal(RemoteLookupFailure.WireMismatch, error.Failure);
        Assert.Contains("other", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsAProviderFailure()
    {
        var registry = new ProbeRegistry(("session", new ProbeProvider("session", _ => throw new InvalidOperationException("db down"))));

        var error = await Assert.ThrowsAsync<RemoteLookupException>(() =>
            RemoteLookupResolver.ResolveAsync(
                Descriptor(Lookup("session", "session")),
                Validated(("session", "s1")),
                registry,
                Endpoint));

        Assert.Equal(RemoteLookupFailure.Failed, error.Failure);
        Assert.NotNull(error.InnerException);
    }

    [Fact]
    public async Task ReportsANotFoundIdentity()
    {
        var registry = new ProbeRegistry(("session", new ProbeProvider("session", _ => null)));

        var error = await Assert.ThrowsAsync<RemoteLookupException>(() =>
            RemoteLookupResolver.ResolveAsync(
                Descriptor(Lookup("session", "session")),
                Validated(("session", "gone")),
                registry,
                Endpoint));

        Assert.Equal(RemoteLookupFailure.NotFound, error.Failure);
    }

    [Fact]
    public async Task LetsCancellationThroughUntouched()
    {
        // 取消不是"查找失败"——照原样抛，让载具的取消路径接住。
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var registry = new ProbeRegistry(("session", new CancellingProvider()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RemoteLookupResolver.ResolveAsync(
                Descriptor(Lookup("session", "session")),
                Validated(("session", "s1")),
                registry,
                Endpoint,
                cts.Token));
    }

    [Fact]
    public async Task KeepsDescriptorOrderAcrossMixedParameters()
    {
        // ⚠️ 顺序按 descriptor。实参最终要塞进方法的参数列表，顺序错位等于类型串台。
        var registry = new ProbeRegistry(("session", new ProbeProvider("session", id => $"host:{id}")));

        var resolved = await RemoteLookupResolver.ResolveAsync(
            Descriptor(Lookup("session", "session"), Json("request"), Json("options")),
            Validated(("options", "o"), ("request", "r"), ("session", "s1")),
            registry,
            Endpoint);

        Assert.Equal(["host:s1", "r", "o"], resolved);
    }

    [Fact]
    public async Task SkipsAnAbsentJsonParameter()
    {
        // 缺席的 JSON 参数不出现在结果里（`AcceptsUndefined` 的情形）。
        var resolved = await RemoteLookupResolver.ResolveAsync(
            Descriptor(Json("present"), new RemoteParameterDescriptor { Name = "absent", AcceptsUndefined = true }),
            Validated(("present", "p")),
            new ProbeRegistry(),
            Endpoint);

        Assert.Equal(["p"], resolved);
    }

    [Fact]
    public async Task ResolvesEachLookupParameterWithItsOwnProvider()
    {
        var registry = new ProbeRegistry(
            ("session", new ProbeProvider("session", id => $"s:{id}")),
            ("agent", new ProbeProvider("agent", id => $"a:{id}")));

        var resolved = await RemoteLookupResolver.ResolveAsync(
            Descriptor(Lookup("session", "session"), Lookup("agent", "agent")),
            Validated(("session", "1"), ("agent", "2")),
            registry,
            Endpoint);

        Assert.Equal(["s:1", "a:2"], resolved);
    }

    /// <summary>一个在取消时抛的 provider。</summary>
    private sealed class CancellingProvider : ILookupProvider
    {
        public string Wire => "session";

        public Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default)
        {
            signal.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(null);
        }
    }
}
