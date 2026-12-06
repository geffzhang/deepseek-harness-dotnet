namespace Dsh.Rpc.Host.Tests;

using System.Text.Json;
using Dsh.Cordis;
using Dsh.RemoteAccess;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// 一元准入流水前半段（上游 <c>prepareInvocation</c> 第 1–9 步）。
/// </summary>
/// <remarks>
/// <b>判的是顺序，不是各步自己。</b> 定义解析、参数守卫与 lookup 解析各有单测；
/// 这里把三者串起来，专门钉住两件换序后各自单测仍全绿的事：参数没过不许碰 lookup，
/// 访问被拒也不许碰 lookup（被拒的调用不能激活资源）。
///</remarks>
public sealed class RemoteInvocationGateTests
{
    private const string Endpoint = "session/getMessages";

    [Fact]
    public async Task GuestMethodWithoutALookupStillRequiresAGlobalBinding()
    {
        await using var peer = Peer.CreateGuest(new Context(), new PeerId("p"), new GuestPrincipal("g"));
        var descriptor = new RemoteMethodDescriptor { Service = "example", Method = "read" };
        var policy = new RemoteAccessDecider();
        policy.Register(new RemoteAccessPolicy { PrincipalKind = PrincipalKind.Guest, Bindings = () => [] });
        var error = await Assert.ThrowsAsync<RemoteInvocationException>(() => RemoteInvocationGate.PrepareAsync(
            new RemoteMethodCatalog([descriptor]), peer, "example/read", new Dictionary<string, JsonElement>(),
            new ProbeRegistry(new ProbeProvider()), policy.Decide));
        Assert.Equal("remote-access/denied", error.Code);
    }

    [Fact]
    public async Task InvalidGuestLookupCannotBeAuthorizedAsAGlobalCall()
    {
        await using var peer = Peer.CreateGuest(new Context(), new PeerId("p"), new GuestPrincipal("g"));
        var provider = new ProbeProvider();
        var error = await Assert.ThrowsAsync<RemoteInvocationException>(() => RemoteInvocationGate.PrepareAsync(
            Catalog(), peer, Endpoint, new Dictionary<string, JsonElement> { ["sessionId"] = JsonElement.Parse("[]") },
            new ProbeRegistry(provider), _ => RemoteAccessDecision.Allow));
        Assert.Equal("remote-access/denied", error.Code);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task T2446TheGateResolvesTheLookupAndDropsTheWireField()
    {
        var (peer, registry, provider) = await FixtureAsync();
        await using var peerGuard = peer;
        var hostSession = new object();
        provider.Result = hostSession;
        RemoteAccessRequest? seen = null;

        var prepared = await RemoteInvocationGate.PrepareAsync(
            Catalog(),
            peer,
            Endpoint,
            Args("s-live"),
            registry,
            request =>
            {
                seen = request;
                return RemoteAccessDecision.Allow;
            });

        Assert.Same(hostSession, prepared.Arguments["session"]);
        Assert.False(prepared.Arguments.ContainsKey("sessionId"));
        Assert.Equal(["session"], prepared.Arguments.Keys);
        Assert.Equal(1, provider.Calls);
        Assert.NotNull(seen);
        Assert.Equal(Endpoint, seen!.Action);
    }

    [Fact]
    public async Task T2447BadArgumentsStopBeforeAccessAndLookup()
    {
        var (peer, registry, provider) = await FixtureAsync();
        await using var peerGuard = peer;
        var decided = false;

        using var doc = JsonDocument.Parse("{\"sessionId\":\"s-live\",\"extra\":1}");
        var args = doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);

        await Assert.ThrowsAsync<RemoteArgumentsException>(() => RemoteInvocationGate.PrepareAsync(
            Catalog(),
            peer,
            Endpoint,
            args,
            registry,
            _ =>
            {
                decided = true;
                return RemoteAccessDecision.Allow;
            }));

        Assert.False(decided);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task T2448ADeniedCallNeverActivatesTheLookup()
    {
        var (peer, registry, provider) = await FixtureAsync();
        await using var peerGuard = peer;

        var failure = await Assert.ThrowsAsync<RemoteInvocationException>(() =>
            RemoteInvocationGate.PrepareAsync(
                Catalog(),
                peer,
                Endpoint,
                Args("s-live"),
                registry,
                _ => RemoteAccessDecision.Deny("no-allow")));

        Assert.Equal("remote-access/denied", failure.Code);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task T2449AMissingDefinitionFailsBeforeArgumentsAndAccess()
    {
        var (peer, registry, provider) = await FixtureAsync();
        await using var peerGuard = peer;
        var decided = false;

        var failure = await Assert.ThrowsAsync<RemoteInvocationException>(() =>
            RemoteInvocationGate.PrepareAsync(
                new RemoteMethodCatalog([]),
                peer,
                Endpoint,
                Args("s-live"),
                registry,
                _ =>
                {
                    decided = true;
                    return RemoteAccessDecision.Allow;
                }));

        Assert.Equal("gateway/definition-unavailable", failure.Code);
        Assert.False(decided);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task T2450AccessSeesTheWireIdentityBeforeTheHostObject()
    {
        var (peer, registry, provider) = await FixtureAsync();
        await using var peerGuard = peer;
        provider.Result = new object();
        string? seenIdentity = null;

        _ = await RemoteInvocationGate.PrepareAsync(
            Catalog(),
            peer,
            Endpoint,
            Args("s-raw"),
            registry,
            request =>
            {
                seenIdentity = Assert.Single(request.Resources!).Id;
                return RemoteAccessDecision.Allow;
            });

        Assert.Equal("s-raw", seenIdentity);
        Assert.Equal("s-raw", provider.LastIdentity);
    }

    private static IReadOnlyDictionary<string, JsonElement> Args(string id)
    {
        using var doc = JsonDocument.Parse(
            "{\"sessionId\":" + JsonSerializer.Serialize(id) + "}");
        return doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
    }

    private static RemoteMethodCatalog Catalog() => new(
    [
        new RemoteMethodDescriptor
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
        },
    ]);

    private static async Task<(Peer Peer, ProbeRegistry Registry, ProbeProvider Provider)> FixtureAsync()
    {
        var ctx = new Context();
        var peer = Peer.Create(ctx, new PeerId("p"), PrincipalKind.Owner);
        var provider = new ProbeProvider();
        var registry = new ProbeRegistry(provider);
        await Task.CompletedTask;
        return (peer, registry, provider);
    }

    private sealed class ProbeProvider : ILookupProvider
    {
        public string Wire => "sessionId";

        public object? Result { get; set; }

        public int Calls { get; private set; }

        public string? LastIdentity { get; private set; }

        public Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default)
        {
            Calls++;
            LastIdentity = wireIdentity as string;
            return Task.FromResult(Result);
        }
    }

    private sealed class ProbeRegistry(ILookupProvider provider) : ILookupRegistry
    {
        public ILookupProvider? Get(string key) =>
            string.Equals(key, "session", StringComparison.Ordinal) ? provider : null;
    }
}
