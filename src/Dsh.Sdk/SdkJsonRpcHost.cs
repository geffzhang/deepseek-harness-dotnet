namespace Dsh.Sdk;

using System.Text.Json.Nodes;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;

public sealed class SdkJsonRpcHost : IDisposable
{
    private readonly JsonRpcLineTransport _transport;
    private bool _started;
    private bool _disposed;

    /// <summary>Creates an SDK JSON-RPC endpoint over caller-owned input and output.</summary>
    public SdkJsonRpcHost(
        Context context,
        IJsonRpcInput input,
        IJsonRpcOutput output,
        ISdkImageStore? imageStore = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        _transport = new JsonRpcLineTransport(input, output);
        var dispatcher = new SdkRequestDispatcher(SdkServer.CreateHandlers(context, imageStore));
        _transport.OnRequest(dispatcher.HandleAsync);
        NotificationSink = new HostNotificationSink(this, new JsonRpcNotificationSink(_transport));
    }

    /// <summary>Notification output that throws <see cref="ObjectDisposedException"/> after disposal.</summary>
    public ISdkNotificationSink NotificationSink { get; }

    /// <summary>Starts receiving JSON-RPC frames. Repeated calls are harmless.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;

        _transport.Start();
        _started = true;
    }

    /// <summary>Closes this host's transport without disposing caller-owned resources.</summary>
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        _transport.Close();
    }

    private sealed class HostNotificationSink(
        SdkJsonRpcHost host,
        ISdkNotificationSink inner) : ISdkNotificationSink
    {
        public void Notify(string method, JsonObject parameters)
        {
            ObjectDisposedException.ThrowIf(host._disposed, host);
            inner.Notify(method, parameters);
        }
    }
}
