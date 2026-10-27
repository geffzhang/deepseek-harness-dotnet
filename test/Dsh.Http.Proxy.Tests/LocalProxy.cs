namespace Dsh.Http.Proxy.Tests;

using System.Net;
using System.Net.Sockets;
using System.Text;

/// <summary>把自己限制在"一次连接"上的假 HTTP 代理。</summary>
/// <remarks>
/// <para>
/// <b>它存在的理由是"判据要能分两侧"。</b> 目标主机用保留域 <c>probe.invalid</c>——它永远解析不到，
/// 于是"请求成功拿到 <c>hello</c>"只可能是**经过代理**这一条路，"抛 <see cref="HttpRequestException"/>"
/// 只可能是**直连**那一条。用 <c>127.0.0.1</c> 当目标就分不开了：直连也能连上。
/// </para>
/// <para>
/// 只应答一次：这些用例每次只发一个请求。收尾靠 <see cref="Dispose"/> 先停监听器，
/// 挂着的 accept 会立刻抛出来，不会让用例等超时。
/// </para>
/// </remarks>
internal sealed class LocalProxy : IDisposable
{
    private readonly TcpListener _listener;
    private readonly TaskCompletionSource<string> _requestLine = new();
    private readonly Task _accepting;

    internal LocalProxy()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync();
    }

    internal int Port { get; }

    /// <summary>收到的请求行（整个请求头，便于断言 absolute-URI 形式）。</summary>
    internal string RequestLine => _requestLine.Task.IsCompletedSuccessfully
        ? _requestLine.Task.Result
        : string.Empty;

    public void Dispose()
    {
        _listener.Stop();
        try
        {
            _accepting.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // 监听器停掉时 accept 会抛；收尾失败不参与判据。
        }
    }

    private async Task AcceptAsync()
    {
        using var client = await _listener.AcceptTcpClientAsync();
        using var stream = client.GetStream();
        var buffer = new byte[4096];
        var read = await stream.ReadAsync(buffer);
        _requestLine.TrySetResult(Encoding.ASCII.GetString(buffer, 0, read));

        const string Body = "hello";
        var response = $"HTTP/1.1 200 OK\r\nContent-Length: {Body.Length}\r\nConnection: close\r\n\r\n{Body}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
    }
}
