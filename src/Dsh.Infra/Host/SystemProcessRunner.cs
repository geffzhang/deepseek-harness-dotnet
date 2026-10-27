namespace Dsh.Infra.Host;

/// <inheritdoc />
/// <remarks>
/// 只做"启动、喂 stdin、收 stdout/stderr、等退出"这四件事。
/// 区分两种失败是这里的核心纪律：启动失败抛 <see cref="ProcessStartException"/>，
/// 跑完但退出码非零则<b>正常返回</b>——它的输出是要被读的证据。
/// </remarks>
public sealed class SystemProcessRunner : IProcessRunner
{
    /// <summary>共享实例。执行器没有状态，共享是安全的。</summary>
    public static SystemProcessRunner Instance { get; } = new();

    /// <inheritdoc />
    public async Task<ProcessResult> RunAsync(
        ProcessRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = request.FileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = request.StandardInput is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (request.WorkingDirectory is { } workingDirectory)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        if (request.Environment is { } environment)
        {
            foreach (var (name, value) in environment)
            {
                // `ProcessStartInfo.Environment` 的索引器就是"设值/删除"两用：值给 null 表示
                // 让子进程看不见这个名字。所以这里不需要分支——分支反而会把"删除"悄悄变成"设成空串"。
                startInfo.Environment[name] = value;
            }
        }

        using var process = new System.Diagnostics.Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new ProcessStartException(request.FileName);
        }

        try
        {
            if (request.StandardInput is { } input)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }

            // 两个流必须同时读：只读一个会把另一个的管道缓冲写满，两边一起卡死。
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            return new ProcessResult(process.ExitCode, stdoutTask.Result, stderrTask.Result);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private static void TryKill(System.Diagnostics.Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // 进程已经自己退出了：没有要杀的，也没有要报的。
        }
    }
}
