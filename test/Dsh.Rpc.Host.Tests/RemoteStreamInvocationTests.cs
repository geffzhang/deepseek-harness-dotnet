namespace Dsh.Rpc.Host.Tests;

using System.Runtime.CompilerServices;
using System.Text.Json;
using Dsh.Cordis;
using Dsh.RemoteAccess;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// 服务端流的 Host 出口：准入与一元调用共用门，失败经错误信封折成终点帧。
/// </summary>
public sealed class RemoteStreamInvocationTests
{
    [Fact]
    public async Task T2465AStreamWritesItemsThenExactlyOneEndFrame()
    {
        var (ctx, peer, _) = await FixtureAsync(Values("a", "b"));
        await using var peerGuard = peer;

        var frames = await CollectAsync(Stream(ctx, peer, Descriptor(stream: true)));

        Assert.Equal(
            ["a", "b", "<end>"],
            frames.Select(f => f is DownlinkItemFrame item ? item.ValueJson : "<end>"));
        Assert.IsType<DownlinkEndFrame>(frames[^1]);
    }

    [Fact]
    public async Task T2466AMidStreamFailureBecomesAnErrorFrameWithTheEnvelopeCode()
    {
        var (ctx, peer, _) = await FixtureAsync(Failing());
        await using var peerGuard = peer;

        var frames = await CollectAsync(Stream(ctx, peer, Descriptor(stream: true)));

        Assert.IsType<DownlinkItemFrame>(frames[0]);
        var error = Assert.IsType<DownlinkErrorFrame>(frames[^1]);
        Assert.Equal("gateway/custom", error.Code);
        Assert.Equal(2, frames.Count);
    }

    [Fact]
    public async Task T2467ANonStreamDescriptorIsRejectedBeforeTheCall()
    {
        var (ctx, peer, service) = await FixtureAsync(Values("a"));
        await using var peerGuard = peer;

        await Assert.ThrowsAsync<RemoteInvocationException>(async () =>
        {
            await foreach (var _ in Stream(ctx, peer, Descriptor(stream: false)))
            {
            }
        });
        Assert.Empty(service.SeenMethods);
    }

    private static async IAsyncEnumerable<RemoteFrame> Stream(
        Context ctx,
        Peer peer,
        RemoteMethodDescriptor descriptor,
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        await foreach (var frame in RemoteStreamInvocation.StreamAsync(
            ctx,
            peer,
            new RemoteMethodCatalog([descriptor]),
            new EmptyRegistry(),
            _ => RemoteAccessDecision.Allow,
            "s-1",
            RemoteMethodCatalog.EndpointOf(descriptor),
            new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            value => (string)value!,
            signal: signal).ConfigureAwait(false))
        {
            yield return frame;
        }
    }

    private static async Task<List<RemoteFrame>> CollectAsync(IAsyncEnumerable<RemoteFrame> frames)
    {
        var result = new List<RemoteFrame>();
        await foreach (var frame in frames)
        {
            result.Add(frame);
        }

        return result;
    }

    private static RemoteMethodDescriptor Descriptor(bool stream) => new()
    {
        Service = "llm",
        Method = "StreamAsync",
        ExportName = "stream",
        IsStream = stream,
    };

    private static async IAsyncEnumerable<object?> Values(params string[] values)
    {
        foreach (var value in values)
        {
            await Task.Yield();
            yield return value;
        }
    }

    private static async IAsyncEnumerable<object?> Failing()
    {
        yield return "first";
        await Task.Yield();
        throw new RemoteInvocationException("llm/stream", "gateway/custom", "boom");
    }

    private static async Task<(Context Ctx, Peer Peer, ProbeService Service)> FixtureAsync(
        IAsyncEnumerable<object?> values)
    {
        var ctx = new Context();
        var service = new ProbeService(values);
        ctx.Provide("llm", service);
        var peer = Peer.Create(ctx, new PeerId("p"), PrincipalKind.Owner);
        await Task.CompletedTask;
        return (ctx, peer, service);
    }

    private sealed class ProbeService : IRemoteBoundService, IRemoteMethodInvoker
    {
        private readonly IAsyncEnumerable<object?> _values;

        public ProbeService(IAsyncEnumerable<object?> values)
        {
            _values = values;
            RemoteBinding = new RemoteServiceBinding
            {
                Service = this,
                ServiceKey = "llm",
                Namespace = "llm",
            };
        }

        public RemoteServiceBinding RemoteBinding { get; }

        public List<string> SeenMethods { get; } = [];

        public Task<object?> InvokeAsync(
            RemoteMethodDescriptor descriptor,
            IReadOnlyDictionary<string, object?> arguments,
            CancellationToken signal = default)
        {
            SeenMethods.Add(descriptor.Method);
            return Task.FromResult<object?>(_values);
        }
    }

    private sealed class EmptyRegistry : ILookupRegistry
    {
        public ILookupProvider? Get(string key) => null;
    }
}
