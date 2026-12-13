namespace Dsh.Sdk.Client;

using System.Runtime.InteropServices;

/// <summary>
/// 上游 <c>child.kill('SIGTERM' | 'SIGKILL')</c> 的两个具体信号名与信号号。
/// </summary>
/// <remarks>
/// .NET 的 <see cref="System.Diagnostics.Process.Kill(bool)"/> 不区分两者；要闭合
/// N040 最后一格，POSIX 必须把名字解析成 libc <c>kill(2)</c> 的数字信号。
/// </remarks>
public static class SdkSignals
{
    public const string Term = "SIGTERM";
    public const string Kill = "SIGKILL";

    public const int TermNumber = 15;
    public const int KillNumber = 9;

    /// <summary>逐字解析上游会发的两个名字；其他名字一律拒绝，不猜、不别名。</summary>
    public static bool TryResolveNumber(string? signal, out int number)
    {
        if (string.Equals(signal, Term, StringComparison.Ordinal))
        {
            number = TermNumber;
            return true;
        }
        if (string.Equals(signal, Kill, StringComparison.Ordinal))
        {
            number = KillNumber;
            return true;
        }
        number = 0;
        return false;
    }
}

/// <summary>发信号的接缝：生产是 libc <c>kill(2)</c>，判据用记录替身。</summary>
public interface ISdkPosixSignalSender
{
    /// <summary>把 <paramref name="signal"/> 发给 <paramref name="pid"/>；返回 OS 是否接受。</summary>
    bool Send(int pid, string signal);
}

/// <summary>POSIX 上真正调用 libc <c>kill(pid, sig)</c> 的发送器。</summary>
/// <remarks>
/// Windows 没有 libc，也不发 POSIX 信号：直接返回 false，让阶梯按上游的
/// Windows 语义走强制终止。未知信号在 P/Invoke 之前被拒，不触碰 OS。
/// </remarks>
public sealed class LibcSdkPosixSignalSender : ISdkPosixSignalSender
{
    public bool Send(int pid, string signal)
    {
        if (OperatingSystem.IsWindows()) return false;
        if (!SdkSignals.TryResolveNumber(signal, out var number)) return false;
        return Kill(pid, number) == 0;
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int sig);
}

/// <summary>
/// 一次 <c>child.kill(signal)</c> 的平台决策：POSIX 用具体信号，Windows 两个名字都
/// 映射到 <c>TerminateProcess</c>（上游 Node 的语义），其余名字返回 accepted=false。
/// </summary>
/// <remarks>
/// 抽成公开接缝是为了让判据能钉住 pid、信号名、平台分支与强杀兜底，而不是靠
/// 反射去摸 <see cref="System.Diagnostics.Process"/> 的私有实现。
/// </remarks>
public sealed class SdkProcessKiller
{
    private readonly int _pid;
    private readonly ISdkPosixSignalSender _sender;
    private readonly Action _killTree;
    private readonly bool _isWindows;

    public SdkProcessKiller(
        int pid,
        ISdkPosixSignalSender sender,
        Action killTree,
        bool? isWindows = null)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(killTree);
        _pid = pid;
        _sender = sender;
        _killTree = killTree;
        _isWindows = isWindows ?? OperatingSystem.IsWindows();
    }

    /// <summary>对齐 <c>child.kill(sig)</c> 的布尔返回值；异常也算 refused。</summary>
    public bool Kill(string signal)
    {
        try
        {
            if (_isWindows)
            {
                if (signal is not (SdkSignals.Term or SdkSignals.Kill)) return false;
                _killTree();
                return true;
            }
            return _sender.Send(_pid, signal);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
