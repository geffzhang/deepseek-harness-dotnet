namespace Dsh.Tools;

using System.ComponentModel;
using System.Diagnostics;

/// <summary>真 OS 子进程的启动输入（上游 <c>SubprocessSpawnSpec</c> 的 PTC 控制面）。</summary>
/// <param name="Argv">完整 argv，首项为可执行文件。</param>
/// <param name="Cwd">执行世界里的绝对工作目录。</param>
/// <param name="Environment">继承环境表；值为 <see langword="null"/> 的键不写进子进程环境。</param>
/// <param name="KillEntireProcessTree"><see cref="Terminate"/> 是否连同后代一起终止。</param>
/// <param name="UseNamedPipeControl">
/// 使用全双工命名管道控制通道（真 Node <c>persistent-process.js</c> 的 fd 7 单管等价物）；
/// 缺省为 .NET 子进程用的可继承匿名管道对。
/// </param>
public sealed record PtcOsProcessOptions(
    IReadOnlyList<string> Argv,
    string Cwd,
    IReadOnlyDictionary<string, string?> Environment,
    bool KillEntireProcessTree = true,
    bool UseNamedPipeControl = false);

/// <summary>
/// <see cref="System.Diagnostics.Process"/> 支撑的真 <see cref="IPtcHostProcess"/>
/// （上游 <c>subprocess-local</c> 的 <c>SubprocessHandle</c> 接线面）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三条独立管道：</b>控制帧走一对可继承匿名管道（<see cref="PtcOsControlChannel"/>），
/// stdout／stderr 各走一条重定向管，与上游 <c>stdio: {stdin:'ignore', stdout:'pipe',
/// stderr:'pipe', control:'pipe'}</c> 一一对应；原生输出不会混进长度前缀帧。
/// </para>
/// <para>
/// <b>拆卸语义：</b><see cref="Terminate"/> 幂等且不抛"进程已退出"竞态；
/// <see cref="Done"/> 在进程退出时结算，输出泵在进程存活期间遇到致命 I/O 错误时带原始消息失败；
/// <see cref="WaitForExitAsync"/> 向外传播等待失败（上游 <c>waitForExit</c>）。
/// </para>
/// </remarks>
public sealed class PtcOsProcess : IPtcHostProcess, IDisposable
{
    private readonly Process _process;
    private readonly PtcOsControlHandles _handles;
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _killEntireProcessTree;
    private readonly Lock _gate = new();
    private int? _exitCode;
    private bool _terminated;
    private bool _disposed;

    private PtcOsProcess(
        Process process,
        PtcOsControlHandles handles,
        PtcOsControlTransport control,
        PtcOsRawOutputStream stdout,
        PtcOsRawOutputStream stderr,
        bool killEntireProcessTree)
    {
        _process = process;
        _handles = handles;
        _killEntireProcessTree = killEntireProcessTree;
        Control = control;
        Stdout = stdout;
        Stderr = stderr;
        stdout.Error += FailedFromPump;
        stderr.Error += FailedFromPump;
        _process.Exited += OnExited;
        if (_process.HasExited) OnExited(this, EventArgs.Empty);
    }

    public IJsonChannelTransport Control { get; }

    public IManagedRawOutputStream? Stdout { get; }

    public IManagedRawOutputStream? Stderr { get; }

    private event Action<byte[]>? _stdoutData;

    private event Action<byte[]>? _stderrData;

    public event Action<byte[]>? StdoutData
    {
        add
        {
            _stdoutData += value;
            if (value is not null) ((PtcOsRawOutputStream)Stdout!).StartPump();
        }
        remove => _stdoutData -= value;
    }

    public event Action<byte[]>? StderrData
    {
        add
        {
            _stderrData += value;
            if (value is not null) ((PtcOsRawOutputStream)Stderr!).StartPump();
        }
        remove => _stderrData -= value;
    }

    public Task Done => _done.Task;

    public int? ExitCode
    {
        get
        {
            lock (_gate)
            {
                if (_exitCode is { } cached) return cached;
                if (_disposed) return null;
                try
                {
                    return _process.HasExited ? _process.ExitCode : null;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }
    }

    /// <summary>启动真子进程；控制句柄与环境由本方法装配，调用方不接触私有 env。</summary>
    /// <exception cref="InvalidOperationException">argv 或 cwd 不合法。</exception>
    public static PtcOsProcess Start(PtcOsProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Argv.Count == 0 || string.IsNullOrEmpty(options.Argv[0]))
        {
            throw new InvalidOperationException("subprocess argv must name an executable");
        }
        if (!Path.IsPathFullyQualified(options.Cwd))
        {
            throw new InvalidOperationException("subprocess cwd must be absolute");
        }

        var handles = options.UseNamedPipeControl
            ? PtcOsControlChannel.CreateNamedPipe(options.Environment)
            : PtcOsControlChannel.Create(options.Environment);
        var startInfo = new ProcessStartInfo
        {
            FileName = options.Argv[0],
            WorkingDirectory = options.Cwd,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        for (var i = 1; i < options.Argv.Count; i++)
        {
            startInfo.ArgumentList.Add(options.Argv[i]);
        }
        startInfo.Environment.Clear();
        var childEnvironment = new Dictionary<string, string?>(handles.ChildEnvironment, StringComparer.Ordinal);
        if (options.UseNamedPipeControl)
        {
            // 真 node 原生启动需要系统路径变量；与上游 STARTUP_ENVIRONMENT_NAMES 一致，
            // 且只补启动路径名，不继承任何宿主凭据。程序侧 env 随后由 Node bundle 清空。
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string key && entry.Value is string value &&
                    PtcChildProcess.StartupEnvironmentNames.Contains(key.ToUpperInvariant(), StringComparer.Ordinal) &&
                    !childEnvironment.ContainsKey(key))
                {
                    childEnvironment[key] = value;
                }
            }
        }

        foreach (var entry in childEnvironment)
        {
            if (entry.Value is not null) startInfo.Environment[entry.Key] = entry.Value;
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        Process? started = null;
        try
        {
            if (!process.Start())
            {
                throw new IOException("failed to start subprocess");
            }
            started = process;
            var transport = new PtcOsControlTransport(handles);
            PtcOsProcess? owner = null;
            var stdout = new PtcOsRawOutputStream(process.StandardOutput.BaseStream, chunk => owner?._stdoutData?.Invoke(chunk));
            var stderr = new PtcOsRawOutputStream(process.StandardError.BaseStream, chunk => owner?._stderrData?.Invoke(chunk));
            owner = new PtcOsProcess(process, handles, transport, stdout, stderr, options.KillEntireProcessTree);
            return owner;
        }
        catch
        {
            if (started is not null)
            {
                try
                {
                    if (!started.HasExited) started.Kill(options.KillEntireProcessTree);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                started.Dispose();
            }
            else
            {
                process.Dispose();
            }
            handles.Dispose();
            throw;
        }
    }

    public void Terminate()
    {
        lock (_gate)
        {
            if (_disposed || _terminated) return;
            _terminated = true;
        }

        try
        {
            if (!_process.HasExited) _process.Kill(_killEntireProcessTree);
        }
        catch (InvalidOperationException)
        {
            // 竞态：进程刚好自行退出。
        }
        catch (Win32Exception)
        {
            // 竞态：进程已退出或句柄已失效。
        }
    }

    public Task WaitForExitAsync() => _process.WaitForExitAsync();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _process.Exited -= OnExited;
        (Stdout as PtcOsRawOutputStream)?.Dispose();
        (Stderr as PtcOsRawOutputStream)?.Dispose();
        ((PtcOsControlTransport)Control).Destroy();
        _handles.Dispose();
        _process.Dispose();
    }

    private void OnExited(object? sender, EventArgs e)
    {
        // 子进程已退出，此时释放父进程持有的客户端句柄副本，让控制通道 EOF 能到达。
        _handles.ReleaseLocalClientHandles();
        lock (_gate)
        {
            try
            {
                if (_process.HasExited) _exitCode = _process.ExitCode;
            }
            catch (InvalidOperationException) { }
        }
        _ = QuiesceAsync();
    }

    private async Task QuiesceAsync()
    {
        // 与上游 setImmediate 让路一致：先让已缓冲的 control/stdout/stderr 帧泵收敛，
        // 再发布进程退出通知；有界等待避免孙进程占住管道时永久挂起。
        try
        {
            await Task.WhenAll(
                ((PtcOsControlTransport)Control).ReadLoop,
                ((PtcOsRawOutputStream)Stdout!).Pump,
                ((PtcOsRawOutputStream)Stderr!).Pump)
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            // 泵失败或超时不改退出码分类，只保证退出通知不丢。
        }
        _done.TrySetResult();
    }

    private void FailedFromPump(Exception error)
    {
        lock (_gate)
        {
            if (_disposed) return;
        }
        _done.TrySetException(error);
    }
}

/// <summary>真 OS 进程的一条原始输出流；数据经 <see cref="Data"/> 上抛，拆卸面对齐 <c>Readable</c>。</summary>
internal sealed class PtcOsRawOutputStream : IManagedRawOutputStream
{
    private readonly Stream _stream;
    private readonly Action<byte[]> _onData;
    private readonly Lock _gate = new();
    private Task? _pump;
    private bool _destroyed;
    private bool _readableEnded;

    public PtcOsRawOutputStream(Stream stream, Action<byte[]> onData)
    {
        _stream = stream;
        _onData = onData;
    }

    internal Task Pump => _pump ?? Task.CompletedTask;

    public bool ReadableEnded => _readableEnded;

    public bool Destroyed => _destroyed;

    public event Action? End;

    public event Action? Close;

    public event Action<Exception>? Error;

    internal void StartPump()
    {
        lock (_gate)
        {
            if (_destroyed || _pump is not null) return;
            _pump = Task.Run(ReadLoopAsync);
        }
    }

    public void Resume() => StartPump();

    public void Destroy() => Dispose();

    public void Dispose()
    {
        if (_destroyed) return;
        _destroyed = true;
        try
        {
            _stream.Dispose();
        }
        catch (IOException) { }
        Close?.Invoke();
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var read = await _stream.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                {
                    _readableEnded = true;
                    End?.Invoke();
                    return;
                }
                var chunk = new byte[read];
                buffer.AsSpan(0, read).CopyTo(chunk);
                _onData(chunk);
            }
        }
        catch (Exception error) when (!_destroyed)
        {
            _destroyed = true;
            Error?.Invoke(error);
            Close?.Invoke();
        }
        catch
        {
            // 主动销毁后的读取取消不改变结算。
        }
    }
}
