namespace Dsh.Rpc.Host.Tests;

using System.Runtime.CompilerServices;
using System.Text.Json;
using Dsh.Cordis;
using Dsh.RemoteAccess;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// 附件通道接进一元与流出口：先投影字节再写 JSON，附件包走旁路。
/// </summary>
public sealed class RemoteAttachmentWiringTests
{
    [Fact]
    public async Task T2508UnaryExitProjectsBytesInsteadOfSerializingThem()
    {
        var ctx = new Context();
        var bytes = new byte[] { 137, 80, 78, 71 };
        var service = new BytesService(bytes);
        ctx.Provide("bytes", service);
        var descriptor = Descriptor(stream: false);
        var prepared = new RemotePreparedInvocation(
            descriptor,
            new Dictionary<string, object?>(StringComparer.Ordinal));

        var encoded = await RemoteInvocationExecutor.InvokeEncodedAsync(ctx, prepared);

        Assert.Equal("{\"content\":null}", encoded.ValueJson);
        var envelope = Assert.Single(encoded.Attachments);
        Assert.Equal("bytes-0", envelope.Reference.Id);
        Assert.True(encoded.Store.TryTake(envelope.Reference, out var taken));
        Assert.Equal(bytes, taken);
    }

    [Fact]
    public async Task T2509StreamExitRejectsBinaryItems()
    {
        var ctx = new Context();
        ctx.Provide("bytes", new BytesService(new byte[] { 1, 2, 3 }));
        var peer = Peer.Create(ctx, new PeerId("p"), PrincipalKind.Owner);
        await using var peerGuard = peer;
        var descriptor = Descriptor(stream: true);
        var attachments = new List<RemoteAttachmentEnvelope>();

        var failure = await Assert.ThrowsAsync<RemoteAttachmentException>(async () =>
        {
            await foreach (var _ in RemoteStreamInvocation.StreamAsync(
                ctx,
                peer,
                new RemoteMethodCatalog([descriptor]),
                new EmptyRegistry(),
                _ => RemoteAccessDecision.Allow,
                "s-1",
                "bytes/stream",
                new Dictionary<string, JsonElement>(StringComparer.Ordinal),
                serialize: null,
                signal: default,
                uplink: null,
                onUplinkClose: null,
                onAttachment: attachments.Add))
            {
            }
        });

        Assert.Contains("unary results", failure.Message, StringComparison.Ordinal);
        Assert.Empty(attachments);
    }

    [Fact]
    public async Task T2527AJsonStreamItemUsesTheDefaultSerializer()
    {
        var ctx = new Context();
        ctx.Provide("bytes", new BytesService(new byte[] { 1, 2, 3 }, valueInsteadOfBytes: "plain"));
        var peer = Peer.Create(ctx, new PeerId("p"), PrincipalKind.Owner);
        await using var peerGuard = peer;
        var descriptor = Descriptor(stream: true);
        var attachments = new List<RemoteAttachmentEnvelope>();

        var frames = new List<RemoteFrame>();
        await foreach (var frame in RemoteStreamInvocation.StreamAsync(
            ctx,
            peer,
            new RemoteMethodCatalog([descriptor]),
            new EmptyRegistry(),
            _ => RemoteAccessDecision.Allow,
            "s-2",
            "bytes/stream",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            serialize: null,
            signal: default,
            uplink: null,
            onUplinkClose: null,
            onAttachment: attachments.Add))
        {
            frames.Add(frame);
        }

        Assert.Equal("{\"content\":\"plain\"}", Assert.IsType<DownlinkItemFrame>(frames[0]).ValueJson);
        Assert.Empty(attachments);
    }

    private static RemoteMethodDescriptor Descriptor(bool stream) => new()
    {
        Service = "bytes",
        Method = "GetAsync",
        ExportName = stream ? "stream" : "get",
        IsStream = stream,
    };

    private sealed class BytesService : IRemoteBoundService, IRemoteMethodInvoker
    {
        private readonly byte[] _bytes;
        private readonly string? _valueInsteadOfBytes;

        public BytesService(byte[] bytes, string? valueInsteadOfBytes = null)
        {
            _bytes = bytes;
            _valueInsteadOfBytes = valueInsteadOfBytes;
            RemoteBinding = new RemoteServiceBinding
            {
                Service = this,
                ServiceKey = "bytes",
                Namespace = "bytes",
            };
        }

        public RemoteServiceBinding RemoteBinding { get; }

        public Task<object?> InvokeAsync(
            RemoteMethodDescriptor descriptor,
            IReadOnlyDictionary<string, object?> arguments,
            CancellationToken signal = default)
        {
            object? value = new Dictionary<string, object?>
            {
                ["content"] = _valueInsteadOfBytes is null ? _bytes : _valueInsteadOfBytes,
            };
            if (descriptor.IsStream)
            {
                value = Values(value);
            }

            return Task.FromResult<object?>(value);
        }

        private static async IAsyncEnumerable<object?> Values(
            object? value,
            [EnumeratorCancellation] CancellationToken signal = default)
        {
            await Task.Yield();
            yield return value;
        }
    }

    private sealed class EmptyRegistry : ILookupRegistry
    {
        public ILookupProvider? Get(string key) => null;
    }
}
