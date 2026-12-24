namespace Dsh.Tools;

using System.IO.Pipes;

/// <summary>子进程侧继承到的双向控制通道（上游 <c>openInheritedControlChannel</c> 的 .NET 等价物）。</summary>
/// <remarks>
/// <b>形状差：</b>上游在 Node 里用单个 fd 7 的 <c>overlapped</c> 管承载全双工控制帧；
/// .NET 的匿名管道是单向的，本仓用两条带 <see cref="HandleInheritability.Inheritable"/>
/// 的匿名管道组成全双工对，句柄字符串经私有环境变量传给子进程。两条管与 stdout/stderr
/// 完全分离，因此原生输出不会污染长度前缀帧流。
/// </remarks>
public sealed record PtcOsInheritedControl(Stream ToParent, Stream FromParent) : IDisposable
{
    public void Dispose()
    {
        ToParent.Dispose();
        FromParent.Dispose();
    }
}

/// <summary>宿主侧为一次启动创建的可继承控制管道与子环境（上游 <c>controlEnvironment</c>／<c>controlPipe</c>）。</summary>
public sealed class PtcOsControlHandles : IDisposable
{
    private readonly AnonymousPipeServerStream _toChild;
    private readonly AnonymousPipeServerStream _fromChild;
    private bool _localClientHandlesReleased;

    public PtcOsControlHandles(
        AnonymousPipeServerStream toChild,
        AnonymousPipeServerStream fromChild,
        IReadOnlyDictionary<string, string?> childEnvironment)
    {
        _toChild = toChild;
        _fromChild = fromChild;
        ChildEnvironment = childEnvironment;
    }

    public IReadOnlyDictionary<string, string?> ChildEnvironment { get; }

    public AnonymousPipeServerStream ToChild => _toChild;

    public AnonymousPipeServerStream FromChild => _fromChild;

    /// <summary>子进程起来后释放父进程持有的客户端句柄副本，避免 EOF 永不到达。</summary>
    public void ReleaseLocalClientHandles()
    {
        if (_localClientHandlesReleased) return;
        _localClientHandlesReleased = true;
        _toChild.DisposeLocalCopyOfClientHandle();
        _fromChild.DisposeLocalCopyOfClientHandle();
    }

    public void Dispose()
    {
        _toChild.Dispose();
        _fromChild.Dispose();
    }
}

/// <summary>宿主侧与子进程侧共享的继承控制通道环境变量与开关。</summary>
public static class PtcOsControlChannel
{
    public const string MarkerEnv = "DSH_SUBPROCESS_CONTROL";
    public const string MarkerValue = "pipe";
    public const string ToChildEnv = "DSH_PTC_CONTROL_TO_CHILD";
    public const string ToParentEnv = "DSH_PTC_CONTROL_TO_PARENT";

    private static readonly string[] Reserved = [MarkerEnv, ToChildEnv, ToParentEnv];

    /// <summary>创建一对可继承控制管道，并把私有标记与两个句柄写进一张新的子环境表。</summary>
    /// <exception cref="InvalidOperationException">调用方试图覆盖保留的私有控制变量。</exception>
    public static PtcOsControlHandles Create(IReadOnlyDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        foreach (var key in Reserved)
        {
            foreach (var entry in environment)
            {
                if (string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase) && entry.Value is not null)
                {
                    throw new InvalidOperationException($"{key} is reserved for subprocess control-channel setup");
                }
            }
        }

        var toChild = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        AnonymousPipeServerStream fromChild;
        try
        {
            fromChild = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        }
        catch
        {
            toChild.Dispose();
            throw;
        }

        var childEnv = new Dictionary<string, string?>(environment, StringComparer.Ordinal)
        {
            [MarkerEnv] = MarkerValue,
            [ToChildEnv] = toChild.GetClientHandleAsString(),
            [ToParentEnv] = fromChild.GetClientHandleAsString(),
        };
        return new PtcOsControlHandles(toChild, fromChild, childEnv);
    }

    /// <summary>子进程消费私有启动标记并打开继承到的控制通道；标记只消费一次。</summary>
    /// <exception cref="InvalidOperationException">标记缺失/无效，或继承句柄缺席。</exception>
    public static PtcOsInheritedControl OpenInherited(IReadOnlyDictionary<string, string?>? environment = null)
    {
        var env = environment ?? ToDictionary(Environment.GetEnvironmentVariables());
        if (env.TryGetValue(MarkerEnv, out var marker))
        {
            Environment.SetEnvironmentVariable(MarkerEnv, null);
        }
        if (!string.Equals(marker, MarkerValue, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("subprocess control channel was not inherited");
        }

        if (!env.TryGetValue(ToParentEnv, out var toParentHandle) || string.IsNullOrEmpty(toParentHandle) ||
            !env.TryGetValue(ToChildEnv, out var fromParentHandle) || string.IsNullOrEmpty(fromParentHandle))
        {
            throw new InvalidOperationException("subprocess control channel handles are missing");
        }

        return new PtcOsInheritedControl(
            new AnonymousPipeClientStream(PipeDirection.Out, toParentHandle),
            new AnonymousPipeClientStream(PipeDirection.In, fromParentHandle));
    }

    private static Dictionary<string, string?> ToDictionary(System.Collections.IDictionary variables)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in variables)
        {
            if (entry.Key is string key)
            {
                result[key] = entry.Value as string;
            }
        }
        return result;
    }
}

/// <summary>把一对宿主侧控制管道接到 <see cref="JsonChannel"/> 的 <see cref="IJsonChannelTransport"/>。</summary>
public sealed class PtcOsControlTransport : IJsonChannelTransport
{
    private readonly PtcOsControlHandles _handles;
    private readonly AnonymousPipeServerStream _toChild;
    private readonly AnonymousPipeServerStream _fromChild;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private Task? _readPump;
    private IJsonChannelSink? _sink;
    private bool _destroyed;

    public PtcOsControlTransport(PtcOsControlHandles handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        _handles = handles;
        _toChild = handles.ToChild;
        _fromChild = handles.FromChild;
    }

    /// <summary>等待控制通道读取泵结束（供测试与拆卸观察）。</summary>
    public Task ReadLoop => _readPump ?? Task.CompletedTask;

    public void Attach(IJsonChannelSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (_destroyed) throw new ObjectDisposedException(nameof(PtcOsControlTransport));
        _sink = sink;
        // 与 Node paused 流一致：监听挂上后才读管道，避免早期帧被丢弃。
        _readPump ??= Task.Run(ReadLoopAsync);
    }

    public void Detach() => _sink = null;

    public async Task WriteAsync(ReadOnlyMemory<byte> frame)
    {
        if (_destroyed) throw new ObjectDisposedException(nameof(PtcOsControlTransport));
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_destroyed) throw new ObjectDisposedException(nameof(PtcOsControlTransport));
            await _toChild.WriteAsync(frame).ConfigureAwait(false);
            await _toChild.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public void Destroy()
    {
        if (_destroyed) return;
        _destroyed = true;
        var sink = _sink;
        _sink = null;
        sink?.OnClose();
        _handles.ReleaseLocalClientHandles();
        _toChild.Dispose();
        _fromChild.Dispose();
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var read = await _fromChild.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                {
                    _handles.ReleaseLocalClientHandles();
                    _sink?.OnEnd();
                    return;
                }
                // 子进程已写出首帧，证明它已打开继承句柄，父进程可以释放客户端句柄副本。
                _handles.ReleaseLocalClientHandles();
                _sink?.OnData(buffer.AsSpan(0, read));
            }
        }
        catch (Exception error) when (!_destroyed)
        {
            _sink?.OnError(error);
        }
        catch
        {
            // 主动 Destroy 后的读取取消/对象释放不改变结算。
        }
    }
}
