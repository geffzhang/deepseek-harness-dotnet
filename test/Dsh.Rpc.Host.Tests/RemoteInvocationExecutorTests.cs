namespace Dsh.Rpc.Host.Tests;

using System.Text.Json;
using Dsh.Cordis;
using Dsh.RemoteAccess;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// 准入流水第 7–10 步：receiver 解析、绑定校验、取方法、调用。
/// </summary>
/// <remarks>
/// <b>显式接口代替反射。</b> 判据不检查"方法名字符串能不能 Reflection 到"，
/// 而是检查"一个没有声明 invoker 的服务会不会被调用"——后者才是 AOT 下真正会出事的那一格。
///</remarks>
public sealed class RemoteInvocationExecutorTests
{
    [Fact]
    public async Task ConcurrentUnaryCallsGetOnlyTheirAdmittedPeerIdentity()
    {
        var ctx = new Context();
        var service = new IdentityService(expected: 3);
        ctx.Provide("example.remote", service);
        await using var a = Peer.CreateGuest(ctx, new PeerId("1"), new GuestPrincipal("a"));
        await using var b = Peer.CreateGuest(ctx, new PeerId("2"), new GuestPrincipal("b"));
        await using var owner = Peer.Create(ctx, new PeerId("3"), PrincipalKind.Owner);
        var descriptor = Descriptor("example", "call") with
        {
            Parameters = [new() { Name = "request" }],
        };
        var catalog = new RemoteMethodCatalog([descriptor]);
        var args = new Dictionary<string, JsonElement>
        {
            ["request"] = JsonElement.Parse("""{"principal":{"kind":"owner"}}"""),
        };

        async Task<object?> Invoke(Peer peer)
        {
            var prepared = await RemoteInvocationGate.PrepareAsync(catalog, peer, "example/call", args,
                new EmptyRegistry(), request =>
                {
                    Assert.Equal(peer.Principal, request.Principal);
                    Assert.Equal(peer.Guest, request.Guest);
                    return RemoteAccessDecision.Allow;
                });
            return await RemoteInvocationExecutor.InvokeAsync(ctx, prepared);
        }

        var results = await Task.WhenAll(Invoke(a), Invoke(b), Invoke(owner)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("""{"kind":"guest","guest":"a"}""", results[0]);
        Assert.Equal("""{"kind":"guest","guest":"b"}""", results[1]);
        Assert.Null(results[2]);

        var denied = await Assert.ThrowsAsync<RemoteInvocationException>(() =>
            RemoteInvocationGate.PrepareAsync(catalog, a, "example/call", args, new EmptyRegistry(),
                new RemoteAccessDecider().Decide));
        Assert.Equal("remote-access/denied", denied.Code);
    }

    [Fact]
    public async Task ContextualInvokerRejectsHandMadeAndCopiedPreparedCalls()
    {
        var ctx = new Context();
        ctx.Provide("example.remote", new IdentityService(expected: 1));
        var descriptor = Descriptor("example", "call");
        var admitted = await PrepareAsync(descriptor, new RemoteMethodCatalog([descriptor]));
        foreach (var untrusted in new[] { new RemotePreparedInvocation(descriptor, admitted.Arguments), admitted with { } })
        {
            var failure = await Assert.ThrowsAsync<RemoteInvocationException>(
                () => RemoteInvocationExecutor.InvokeAsync(ctx, untrusted));
            Assert.Equal("remote-access/denied", failure.Code);
        }
    }

    private sealed class IdentityService(int expected) : IRemoteBoundService, IRemoteContextualMethodInvoker
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _remaining = expected;
        public RemoteServiceBinding RemoteBinding => new() { Service = this, ServiceKey = "example", Namespace = "example" };

        public async Task<object?> InvokeAsync(RemoteMethodDescriptor descriptor,
            IReadOnlyDictionary<string, object?> arguments, RemoteInvocationContext context, CancellationToken signal = default)
        {
            if (Interlocked.Decrement(ref _remaining) == 0) _ready.SetResult();
            await _ready.Task.WaitAsync(signal);
            return context.Principal?.GetRawText();
        }
    }

    [Fact]
    public async Task T2451AGatePreparedCallReachesTheDeclaredInvoker()
    {
        var (ctx, peer, service) = await FixtureAsync("llm", "llm");
        await using var peerGuard = peer;

        var prepared = await PrepareAsync("llm/listProviders");
        var result = await RemoteInvocationExecutor.InvokeAsync(ctx, prepared);

        Assert.Equal("providers", result);
        Assert.Equal(["ListProviders"], service.SeenMethods);
    }

    [Fact]
    public async Task T2452ABindingCopiedFromAnotherInstanceIsRejected()
    {
        var (ctx, peer, _) = await FixtureAsync("llm", "llm", register: false);
        var owner = new ProbeService("llm", "llm");
        await using var peerGuard = peer;
        var copied = new ProbeService("llm", "llm")
        {
            RemoteBinding = owner.RemoteBinding,
        };
        ctx.Provide("llm", copied);
        var prepared = await PrepareAsync("llm/listProviders");

        await Assert.ThrowsAsync<RemoteBindingException>(
            () => RemoteInvocationExecutor.InvokeAsync(ctx, prepared));
    }

    [Fact]
    public async Task T2453AMissingServiceFailsLoudly()
    {
        var (ctx, peer, _) = await FixtureAsync("llm", "llm", register: false);
        await using var peerGuard = peer;
        var prepared = await PrepareAsync("llm/listProviders");

        var failure = await Assert.ThrowsAsync<RemoteServiceUnavailableException>(
            () => RemoteInvocationExecutor.InvokeAsync(ctx, prepared));
        Assert.Equal("llm", failure.Service);
    }

    [Fact]
    public async Task T2454ANamespaceMismatchIsRejectedBeforeTheCall()
    {
        var (ctx, peer, service) = await FixtureAsync("llm", "llm");
        await using var peerGuard = peer;
        var descriptor = Descriptor("llm", "listProviders", "other");
        var prepared = await PrepareAsync(
            descriptor,
            new RemoteMethodCatalog([descriptor]));

        await Assert.ThrowsAsync<RemoteBindingException>(
            () => RemoteInvocationExecutor.InvokeAsync(ctx, prepared));
        Assert.Empty(service.SeenMethods);
    }

    [Fact]
    public async Task T2455AServiceWithoutAnInvokerCannotBeCalledByName()
    {
        var (ctx, peer, _) = await FixtureAsync("llm", "llm", register: false);
        await using var peerGuard = peer;
        ctx.Provide("llm", new BoundOnlyService("llm", "llm"));
        var prepared = await PrepareAsync("llm/listProviders");

        var failure = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => RemoteInvocationExecutor.InvokeAsync(ctx, prepared));
        Assert.Equal("gateway/method-unavailable", failure.Code);
    }

    [Fact]
    public async Task T2456TheExplicitRemoteServiceWinsOverThePlainOne()
    {
        var ctx = new Context();
        var plain = new ProbeService("llm", "llm");
        var remote = new ProbeService("llm", "llm");
        ctx.Provide("llm", plain);
        ctx.Provide("llm" + RemoteInvocationExecutor.RemoteServiceSuffix, remote);
        var peer = Peer.Create(ctx, new PeerId("p"), PrincipalKind.Owner);
        await using var peerGuard = peer;

        var prepared = await RemoteInvocationGate.PrepareAsync(
            new RemoteMethodCatalog([Descriptor("llm", "listProviders")]),
            peer,
            "llm/listProviders",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            new EmptyRegistry(),
            _ => RemoteAccessDecision.Allow);
        _ = await RemoteInvocationExecutor.InvokeAsync(ctx, prepared);

        Assert.Empty(plain.SeenMethods);
        Assert.Equal(["ListProviders"], remote.SeenMethods);
    }

    private static RemoteMethodDescriptor Descriptor(string service, string method, string? ns = null) => new()
    {
        Service = service,
        Namespace = ns,
        Method = "ListProviders",
        ExportName = method,
    };

    [Fact]
    public async Task T2487AnUplinkAwareInvokerReceivesTheWindow()
    {
        var ctx = new Context();
        var service = new UplinkService();
        ctx.Provide("llm", service);
        var peer = Peer.Create(ctx, new PeerId("p"), PrincipalKind.Owner);
        await using var peerGuard = peer;
        var descriptor = new RemoteMethodDescriptor
        {
            Service = "llm",
            Method = "StreamAsync",
            ExportName = "stream",
            IsStream = true,
        };
        var prepared = await PrepareAsync(descriptor, new RemoteMethodCatalog([descriptor]));

        var result = await RemoteInvocationExecutor.InvokeAsync(
            ctx, prepared, default, Values("a", "b"));

        Assert.Equal("ok", result);
        Assert.Equal(["a", "b"], service.Seen);
    }

    private static async IAsyncEnumerable<string> Values(params string[] values)
    {
        foreach (var value in values)
        {
            await Task.Yield();
            yield return value;
        }
    }

    private static async Task<RemotePreparedInvocation> PrepareAsync(
        string endpoint,
        RemoteMethodCatalog? catalog = null)
    {
        var descriptor = Descriptor("llm", "listProviders");
        return await PrepareAsync(descriptor, catalog ?? new RemoteMethodCatalog([descriptor]));
    }

    private static async Task<RemotePreparedInvocation> PrepareAsync(
        RemoteMethodDescriptor descriptor,
        RemoteMethodCatalog catalog)
    {
        var peer = Peer.Create(new Context(), new PeerId("p"), PrincipalKind.Owner);
        await using var _ = peer;
        return await RemoteInvocationGate.PrepareAsync(
            catalog,
            peer,
            RemoteMethodCatalog.EndpointOf(descriptor),
            new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            new EmptyRegistry(),
            _ => RemoteAccessDecision.Allow);
    }

    private static async Task<(Context Ctx, Peer Peer, ProbeService Service)> FixtureAsync(
        string serviceKey,
        string ns,
        bool register = true)
    {
        var ctx = new Context();
        var service = new ProbeService(serviceKey, ns);
        if (register)
        {
            ctx.Provide(serviceKey, service);
        }
        var peer = Peer.Create(ctx, new PeerId("p"), PrincipalKind.Owner);
        await Task.CompletedTask;
        return (ctx, peer, service);
    }

    private sealed class ProbeService : IRemoteBoundService, IRemoteMethodInvoker
    {
        public ProbeService(string serviceKey, string ns)
        {
            RemoteBinding = new RemoteServiceBinding
            {
                Service = this,
                ServiceKey = serviceKey,
                Namespace = ns,
            };
        }

        public RemoteServiceBinding RemoteBinding { get; init; }

        public List<string> SeenMethods { get; } = [];

        public Task<object?> InvokeAsync(
            RemoteMethodDescriptor descriptor,
            IReadOnlyDictionary<string, object?> arguments,
            CancellationToken signal = default)
        {
            SeenMethods.Add(descriptor.Method);
            return Task.FromResult<object?>("providers");
        }
    }

    private sealed class UplinkService : IRemoteBoundService, IRemoteStreamMethodInvoker
    {
        public UplinkService()
        {
            RemoteBinding = new RemoteServiceBinding
            {
                Service = this,
                ServiceKey = "llm",
                Namespace = "llm",
            };
        }

        public RemoteServiceBinding RemoteBinding { get; }

        public List<string> Seen { get; } = [];

        public Task<object?> InvokeAsync(
            RemoteMethodDescriptor descriptor,
            IReadOnlyDictionary<string, object?> arguments,
            CancellationToken signal = default) =>
            throw new InvalidOperationException("stream method must use the uplink overload");

        public async Task<object?> InvokeStreamAsync(
            RemoteMethodDescriptor descriptor,
            IReadOnlyDictionary<string, object?> arguments,
            IAsyncEnumerable<string> uplink,
            CancellationToken signal = default)
        {
            await foreach (var value in uplink)
            {
                Seen.Add(value);
            }

            return "ok";
        }
    }

    private sealed class BoundOnlyService : IRemoteBoundService
    {
        public BoundOnlyService(string serviceKey, string ns)
        {
            RemoteBinding = new RemoteServiceBinding
            {
                Service = this,
                ServiceKey = serviceKey,
                Namespace = ns,
            };
        }

        public RemoteServiceBinding RemoteBinding { get; }
    }

    private sealed class EmptyRegistry : ILookupRegistry
    {
        public ILookupProvider? Get(string key) => null;
    }
}
