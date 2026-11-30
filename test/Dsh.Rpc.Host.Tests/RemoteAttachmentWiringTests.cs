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
    public async Task T2509StreamExitHandsAttachmentsToTheSideChannel()
    {
        var ctx = new Context();
        var bytes = new byte[] { 1, 2, 3 };
        ctx.Provide("bytes", new BytesService(bytes));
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
            "s-1",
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

        var item = Assert.IsType<DownlinkItemFrame>(frames[0]);
        Assert.IsType<DownlinkEndFrame>(frames[1]);
        Assert.Equal("{\"content\":null}", item.ValueJson);
        Assert.Equal("bytes-0", Assert.Single(attachments).Reference.Id);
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

        public BytesService(byte[] bytes)
        {
            _bytes = bytes;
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
            object? value = new Dictionary<string, object?> { ["content"] = _bytes };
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
