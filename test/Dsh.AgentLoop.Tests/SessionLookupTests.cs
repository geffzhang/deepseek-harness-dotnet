namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Rpc;
using Dsh.Rpc.Host;
using Dsh.Session;

/// <summary>
/// C119：上游 <c>ctx.typert.lookups.register('session', …)</c> 的生产等价物。
/// </summary>
/// <remarks>
/// <b>判的是真注册表，不是测试桩。</b> 上游 spec 直接读 <c>ctx.typert.lookups.get('session')</c>
/// 并要求 <c>resolve(id) === session</c>；本仓走同一个生产 registry 与同一个插件挂载路径，
/// 否则"写得出的 provider"与"真装得上的 provider"是两件事。
///</remarks>
public sealed class SessionLookupTests
{
    [Fact]
    public async Task T2440TheRegisteredLookupResolvesALiveSessionById()
    {
        var (ctx, registry) = await MountAsync();
        try
        {
            var lookup = registry.Get(SessionLookupProvider.LookupKey);
            Assert.NotNull(lookup);
            Assert.Equal("sessionId", lookup.Wire);

            var session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: new SessionId("s-live"), options: null);
            Assert.Same(session, await lookup.ResolveAsync(session.Id.Value));
            Assert.Null(await lookup.ResolveAsync("s-missing"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2441AWireIdentityOfTheWrongShapeFailsLoudly()
    {
        var (ctx, registry) = await MountAsync();
        try
        {
            var lookup = registry.Get(SessionLookupProvider.LookupKey)!;

            await Assert.ThrowsAsync<ArgumentException>(() => lookup.ResolveAsync(42));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public void T2442TheRegistryRefusesDuplicateKeysAndDeclarationDrift()
    {
        var ctx = new Context();
        var registry = LookupRegistry.Install(ctx);
        var first = registry.Register(ctx, "a", new StubProvider("one"));

        var duplicate = Assert.Throws<InvalidOperationException>(
            () => registry.Register(ctx, "a", new StubProvider("one")));
        Assert.Equal("typert: lookup \"a\" is already registered", duplicate.Message);

        first.Dispose();
        Assert.Null(registry.Get("a"));

        var drift = Assert.Throws<InvalidOperationException>(
            () => registry.Register(ctx, "a", new StubProvider("two")));
        Assert.Equal(
            "typert: lookup \"a\" changed its wire declaration during this registry lifetime",
            drift.Message);
    }

    [Fact]
    public async Task T2443ConfigureReplacesOnlyTheResolveAndCannotBeRepeated()
    {
        var (ctx, registry) = await MountAsync();
        try
        {
            var replacement = new object();
            registry.Configure(SessionLookupProvider.LookupKey, (_, _) => Task.FromResult<object?>(replacement));

            var configured = registry.Get(SessionLookupProvider.LookupKey)!;
            Assert.Equal("sessionId", configured.Wire);
            Assert.Same(replacement, await configured.ResolveAsync("anything"));

            var duplicate = Assert.Throws<InvalidOperationException>(
                () => registry.Configure(SessionLookupProvider.LookupKey,
                    (_, _) => Task.FromResult<object?>(new object())));
            Assert.Equal(
                "typert: lookup \"session\" resolver is already configured",
                duplicate.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2444TheAdmissionPipelineSwapsTheLookupWireFieldForTheLiveSession()
    {
        var (ctx, registry) = await MountAsync();
        try
        {
            var session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: new SessionId("s-admit"), options: null);
            var descriptor = new RemoteMethodDescriptor
            {
                Service = "session",
                Method = "getMessages",
                ExportName = "getMessages",
                Parameters =
                [
                    new RemoteParameterDescriptor
                    {
                        Name = "session",
                        Wire = "sessionId",
                        Source = RemoteParameterSource.Lookup,
                        LookupKey = "session",
                    },
                ],
            };
            var args = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["sessionId"] = session.Id.Value,
            };

            var prepared = await RemoteLookupResolver.ResolveArgumentsAsync(
                descriptor, args, registry, "session/getMessages");

            Assert.Same(session, prepared["session"]);
            Assert.False(prepared.ContainsKey("sessionId"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static async Task<(Context Ctx, LookupRegistry Registry)> MountAsync()
    {
        var ctx = new Context();
        var registry = LookupRegistry.Install(ctx);
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionLookupRegistration.Plugin).AwaitAsync();
        return (ctx, registry);
    }

    private sealed class StubProvider(string wire) : ILookupProvider
    {
        public string Wire { get; } = wire;

        public Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default) =>
            Task.FromResult<object?>(wireIdentity);
    }
}
